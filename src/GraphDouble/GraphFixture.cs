using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace GraphDouble;

public enum UploadFault { None, BeforeSave, AfterSave, ConflictingFile }

public sealed record GraphRequest(string Method, string Path, bool HasAuthorization);

public sealed class GraphFixture(string directory, UploadFault uploadFault = UploadFault.None, string? viewBase = null)
{
    public const string Folder = "fixture-inbox";
    public const string Drive = "fixture-drive";
    public const string ValidName = "synthetic-price-notice.pdf";
    public const string InvalidName = "synthetic-invalid-date.pdf";
    public ConcurrentQueue<GraphRequest> Requests { get; } = new();

    private int _uploadCount;

    public static WebApplication Build(GraphFixture fixture)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var app = builder.Build();

        fixture.EnsureDirectory();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/v1.0"))
                fixture.Requests.Enqueue(new GraphRequest(
                    context.Request.Method, context.Request.Path.Value!, context.Request.Headers.ContainsKey("Authorization")));
            await next(context);
        });

        app.MapGet("/health", () => Results.Ok());
        app.MapGet("/v1.0/me/mailFolders/{folder}/messages", (string folder) =>
            folder == Folder
                ? Results.Json(new { value = new[] { Message("valid"), Message("invalid") } })
                : Missing());
        app.MapGet("/v1.0/me/messages/{message}/attachments", (string message) =>
            AttachmentBytes(message) is { } bytes
                ? Results.Json(new { value = new[] { Attachment(message, bytes.Length) } })
                : Missing());
        app.MapGet("/v1.0/me/messages/{message}/attachments/{attachment}/$value", (string message, string attachment) =>
            attachment == $"{message}-pdf" && AttachmentBytes(message) is { } bytes
                ? Results.Bytes(bytes, "application/pdf")
                : Missing());

        app.MapMethods("/v1.0/drives/{drive}/root:/{**itemPath}", ["GET", "PUT"], fixture.DocumentByPathAsync);
        app.MapGet("/v1.0/drives/{drive}/items/{item}/content", (string drive, string item) =>
            drive == Drive ? fixture.PdfFile($"{item}.pdf") : Missing());
        app.MapGet("/documents/{fileName}", fixture.PdfFile);

        return app;
    }

    private async Task<IResult> DocumentByPathAsync(HttpRequest request, string drive, string itemPath)
    {
        if (drive != Drive)
            return Missing();

        if (HttpMethods.IsGet(request.Method))
            return FileExists(itemPath) ? Metadata(request, itemPath) : Missing();

        const string contentSuffix = ":/content";
        if (!itemPath.EndsWith(contentSuffix, StringComparison.Ordinal) || !IsFileName(itemPath[..^contentSuffix.Length]))
            return Missing();
        if (request.Query["@microsoft.graph.conflictBehavior"] != "fail")
            return GraphError(400, "invalidRequest", "Expected create-only conflict behavior.");
        if (request.ContentType != "application/pdf")
            return GraphError(400, "invalidRequest", "Expected a PDF upload.");

        var fileName = itemPath[..^contentSuffix.Length];
        var fault = Interlocked.Increment(ref _uploadCount) == 1 ? uploadFault : UploadFault.None;
        if (fault == UploadFault.BeforeSave)
            return UploadInterrupted();

        var destination = Path.Combine(directory, fileName);
        if (fault == UploadFault.ConflictingFile)
            await File.WriteAllBytesAsync(destination, FixturePdf.Invalid, request.HttpContext.RequestAborted);

        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.upload");
        try
        {
            await using (var output = File.Create(temporaryPath))
                await request.Body.CopyToAsync(output, request.HttpContext.RequestAborted);
            File.Move(temporaryPath, destination);
        }
        catch (IOException) when (File.Exists(destination))
        {
            return GraphError(409, "nameAlreadyExists", "The destination file already exists.");
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return fault == UploadFault.AfterSave ? UploadInterrupted() : Metadata(request, fileName, 201);
    }

    private void EnsureDirectory() => Directory.CreateDirectory(directory);

    private bool FileExists(string fileName) => IsFileName(fileName) && File.Exists(Path.Combine(directory, fileName));

    private IResult PdfFile(string fileName) =>
        FileExists(fileName) ? Results.File(Path.Combine(directory, fileName), "application/pdf") : Missing();

    private IResult Metadata(HttpRequest request, string fileName, int status = 200)
    {
        var origin = viewBase?.TrimEnd('/') ?? $"{request.Scheme}://{request.Host}";
        return Results.Json(new
        {
            id = Path.GetFileNameWithoutExtension(fileName),
            name = fileName,
            webUrl = $"{origin}/documents/{fileName}",
        }, statusCode: status);
    }

    private static object Message(string id) => new { id, hasAttachments = true };

    private static Dictionary<string, object> Attachment(string id, int size) => new()
    {
        ["@odata.type"] = "#microsoft.graph.fileAttachment",
        ["id"] = $"{id}-pdf",
        ["name"] = id == "valid" ? ValidName : InvalidName,
        ["contentType"] = "application/pdf",
        ["size"] = size,
    };

    private static byte[]? AttachmentBytes(string id) => id switch
    {
        "valid" => FixturePdf.Valid,
        "invalid" => FixturePdf.Invalid,
        _ => null,
    };

    private static bool IsFileName(string fileName) => Regex.IsMatch(fileName, @"\Anotice-[0-9a-f]{64}\.pdf\z");

    private static IResult Missing() => GraphError(404, "itemNotFound", "The fixture item was not found.");
    private static IResult UploadInterrupted() => GraphError(504, "timeout", "The fixture interrupted the upload.");
    private static IResult GraphError(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);
}
