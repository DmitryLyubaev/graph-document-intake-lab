using GraphIntake;
using Npgsql;

const string productCode = "PX-1042";
var useClaude = args is ["query", "--as", "reader" or "visitor", "--product", _, "--answer", "claude"];
var validQuery = useClaude || args is ["query", "--as", "reader" or "visitor", "--product", _];
if (args is not ["demo"] and not ["ingest"] && !validQuery)
{
    Console.Error.WriteLine("Usage: demo | ingest | query --as reader|visitor --product PX-1042 [--answer claude]");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Cancel();
};
var cancellationToken = stop.Token;

const string drive = "fixture-drive";
const string folder = "fixture-inbox";
var databaseString = Environment.GetEnvironmentVariable("INTAKE_DB")
    ?? "Host=127.0.0.1;Database=intake;Username=intake;Password=intake";

try
{
    await using var database = NpgsqlDataSource.Create(databaseString);
    var store = new NoticeStore(database);
    await store.InitializeAsync(drive, cancellationToken);

    var query = new PriceQuery(store, Console.Out);
    if (validQuery)
    {
        await query.WriteAsync(args[2], args[4], cancellationToken, useClaude ? TryClaudeAsync : null);
        return 0;
    }

    var endpoint = new Uri(Environment.GetEnvironmentVariable("GRAPH_URL") ?? "http://127.0.0.1:8087");
    using var transport = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };
    using var graph = new GraphMailbox(endpoint, transport, drive);
    var intake = new IntakeRunner(graph, store, folder);
    Console.WriteLine("Intake");
    await PrintIntakeAsync(intake, cancellationToken);

    if (args is ["demo"])
    {
        Console.WriteLine("Replay");
        await PrintIntakeAsync(intake, cancellationToken);
        await query.WriteAsync("reader", productCode, cancellationToken);
        await query.WriteAsync("visitor", productCode, cancellationToken);
    }
}
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
{
    return 130;
}
catch (Exception error) when (error is not OutOfMemoryException)
{
    Console.Error.WriteLine($"Demo failed. {error.Message}");
    return 1;
}

return 0;

static async Task PrintIntakeAsync(IntakeRunner intake, CancellationToken cancellationToken)
{
    await foreach (var result in intake.RunAsync(cancellationToken))
        Console.WriteLine($"  {result.Status} | {result.Attachment} | {result.Detail}");
}

static async Task<bool> TryClaudeAsync(PriceNotice evidence, CancellationToken cancellationToken)
{
    var key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    var model = Environment.GetEnvironmentVariable("ANTHROPIC_MODEL");
    if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) || string.IsNullOrWhiteSpace(model))
        return false;

    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 64 * 1024,
    };
    return await new ClaudePriceClient(http, key, model).TryAnswerAsync(evidence, cancellationToken);
}
