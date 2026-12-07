using System.Security.Cryptography;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions;

namespace GraphIntake;

public enum IntakeStatus { Filed, Recovered, AlreadyIndexed, Rejected }

public sealed record IntakeResult(string Attachment, IntakeStatus Status, string Detail);

public sealed class IntakeRunner(GraphMailbox graph, NoticeStore store, string folderId)
{
    public async IAsyncEnumerable<IntakeResult> RunAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var attachment in graph.ListPdfsAsync(folderId, cancellationToken))
            yield return await ProcessAsync(attachment, cancellationToken);
    }

    private async Task<IntakeResult> ProcessAsync(MailAttachment attachment, CancellationToken cancellationToken)
    {
        byte[] bytes;
        PriceNotice notice;
        try
        {
            bytes = await graph.ReadAttachmentAsync(attachment, cancellationToken);
            notice = NoticeParser.Parse(bytes);
        }
        catch (InvalidDataException error)
        {
            return new IntakeResult(attachment.Name, IntakeStatus.Rejected, error.Message);
        }

        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (await store.ContainsAsync(digest, cancellationToken))
            return new IntakeResult(attachment.Name, IntakeStatus.AlreadyIndexed, "Existing document and index entry retained.");

        var fileName = $"notice-{digest}.pdf";
        var (item, status) = await FileAsync(fileName, digest, bytes, cancellationToken);
        var id = RequireItemId(item);
        if (!Uri.TryCreate(item.WebUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new InvalidDataException("Graph returned no usable document URL.");

        var source = new UriBuilder(url) { Fragment = $"page={notice.Page}" }.Uri;
        await store.SaveAsync(new FiledNotice(digest, notice, graph.DriveId, id, source), cancellationToken);
        var detail = status == IntakeStatus.Recovered
            ? "Found matching bytes at the destination after an earlier upload."
            : "Stored and indexed the notice.";
        return new IntakeResult(attachment.Name, status, detail);
    }

    private async Task<(DriveItem Item, IntakeStatus Status)> FileAsync(
        string fileName, string digest, byte[] bytes, CancellationToken cancellationToken)
    {
        var existing = await FindMatchingFileAsync(fileName, digest, cancellationToken);
        if (existing is not null)
            return (existing, IntakeStatus.Recovered);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return (await graph.UploadAsync(fileName, bytes, cancellationToken), IntakeStatus.Filed);
            }
            catch (Exception error) when (NeedsDestinationCheck(error, cancellationToken))
            {
                existing = await FindMatchingFileAsync(fileName, digest, cancellationToken);
                if (existing is not null)
                    return (existing, IntakeStatus.Recovered);
                if (attempt == 1)
                    throw;
            }
        }
    }

    private async Task<DriveItem?> FindMatchingFileAsync(string name, string digest, CancellationToken cancellationToken)
    {
        var item = await graph.FindAsync(name, cancellationToken);
        if (item is null)
            return null;

        var content = await graph.ReadDocumentAsync(RequireItemId(item), cancellationToken);
        if (Convert.ToHexStringLower(SHA256.HashData(content)) != digest)
            throw new InvalidDataException("Destination already contains different bytes. The file was not replaced.");
        return item;
    }

    private static string RequireItemId(DriveItem item) =>
        item.Id ?? throw new InvalidDataException("Graph returned a document without an item ID.");

    private static bool NeedsDestinationCheck(Exception error, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested &&
        error is HttpRequestException or OperationCanceledException or
            ApiException { ResponseStatusCode: 408 or 409 or 500 or 502 or 503 or 504 };
}
