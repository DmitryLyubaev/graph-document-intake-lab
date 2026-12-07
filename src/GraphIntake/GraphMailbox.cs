using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;

namespace GraphIntake;

public sealed record MailAttachment(string MessageId, string Id, string Name, int? Size);

public sealed class GraphMailbox : IDisposable
{
    private const int MaximumPdfSize = 1024 * 1024;
    private readonly Uri _baseUrl;
    private readonly GraphServiceClient _client;
    private static readonly Dictionary<string, ParsableFactory<IParsable>> ErrorMapping = new()
    {
        ["4XX"] = ODataError.CreateFromDiscriminatorValue,
        ["5XX"] = ODataError.CreateFromDiscriminatorValue,
    };

    public GraphMailbox(Uri endpoint, HttpClient transport, string driveId)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttp || endpoint.AbsolutePath != "/" ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.UserInfo.Length != 0 ||
            (!endpoint.IsLoopback && endpoint.Host != "graph"))
            throw new ArgumentException("The offline Graph endpoint must be local.", nameof(endpoint));

        DriveId = driveId;
        _baseUrl = new Uri(endpoint, "v1.0/");
        _client = new GraphServiceClient(transport, baseUrl: _baseUrl.AbsoluteUri.TrimEnd('/'));
    }

    public string DriveId { get; }

    public async IAsyncEnumerable<MailAttachment> ListPdfsAsync(
        string folderId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var messages = _client.Me.MailFolders[folderId].Messages;
        var page = await messages.GetAsync(cancellationToken: cancellationToken);
        while (page is not null)
        {
            foreach (var message in page.Value ?? [])
            {
                if (message.Id is not { } messageId || message.HasAttachments != true)
                    continue;
                var attachments = _client.Me.Messages[messageId].Attachments;
                var attachmentPage = await attachments.GetAsync(cancellationToken: cancellationToken);
                while (attachmentPage is not null)
                {
                    foreach (var attachment in attachmentPage.Value ?? [])
                    {
                        if (attachment is FileAttachment { Id: { } id, Name: { } name }
                            && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                            yield return new MailAttachment(messageId, id, name, attachment.Size);
                    }

                    attachmentPage = attachmentPage.OdataNextLink is { } nextAttachments
                        ? await attachments.WithUrl(ValidateNextLink(nextAttachments)).GetAsync(cancellationToken: cancellationToken)
                        : null;
                }
            }

            page = page.OdataNextLink is { } nextMessages
                ? await messages.WithUrl(ValidateNextLink(nextMessages)).GetAsync(cancellationToken: cancellationToken)
                : null;
        }
    }

    public Task<byte[]> ReadAttachmentAsync(MailAttachment input, CancellationToken cancellationToken)
    {
        if (input.Size is > MaximumPdfSize)
            throw new InvalidDataException("The PDF exceeds the 1 MiB attachment limit.");
        return ReadBytesAsync($"me/messages/{Escape(input.MessageId)}/attachments/{Escape(input.Id)}/$value", cancellationToken);
    }

    public async Task<DriveItem?> FindAsync(string fileName, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.RequestAdapter.SendAsync(
                Request(Method.GET, ItemPath(fileName)), DriveItem.CreateFromDiscriminatorValue, ErrorMapping, cancellationToken)
                ?? throw new InvalidDataException("Graph returned an empty response for the destination.");
        }
        catch (ApiException error) when (error.ResponseStatusCode == 404)
        {
            return null;
        }
    }

    public async Task<DriveItem> UploadAsync(string fileName, byte[] bytes, CancellationToken cancellationToken)
    {
        var request = Request(Method.PUT, $"{ItemPath(fileName)}:/content?@microsoft.graph.conflictBehavior=fail");
        using var stream = new MemoryStream(bytes, writable: false);
        request.SetStreamContent(stream, "application/pdf");
        return await _client.RequestAdapter.SendAsync(
            request, DriveItem.CreateFromDiscriminatorValue, ErrorMapping, cancellationToken)
            ?? throw new InvalidDataException("Graph returned no document metadata.");
    }

    public Task<byte[]> ReadDocumentAsync(string itemId, CancellationToken cancellationToken) =>
        ReadBytesAsync($"drives/{Escape(DriveId)}/items/{Escape(itemId)}/content", cancellationToken);

    private async Task<byte[]> ReadBytesAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = await _client.RequestAdapter.SendPrimitiveAsync<Stream>(
            Request(Method.GET, path), ErrorMapping, cancellationToken)
            ?? throw new InvalidDataException("Graph returned no PDF content.");

        using var result = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (result.Length + count > MaximumPdfSize)
                throw new InvalidDataException("The PDF exceeds the 1 MiB attachment limit.");
            await result.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        return result.ToArray();
    }

    private string ItemPath(string name) => $"drives/{Escape(DriveId)}/root:/{Escape(name)}";

    private RequestInformation Request(Method method, string path) =>
        new() { HttpMethod = method, URI = new Uri(_baseUrl, path) };

    private string ValidateNextLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !_baseUrl.IsBaseOf(uri) || uri.UserInfo.Length != 0)
            throw new InvalidDataException("Graph returned a continuation URL outside the local API.");
        return uri.AbsoluteUri;
    }

    private static string Escape(string segment) => Uri.EscapeDataString(segment);

    public void Dispose() => _client.Dispose();
}
