using GraphIntake;
using Npgsql;

const string productCode = "PX-1042";
var validQuery = args is ["query", "--as", "reader" or "visitor", "--product", _];
if (args is not ["demo"] and not ["ingest"] && !validQuery)
{
    Console.Error.WriteLine("Usage: demo | ingest | query --as reader|visitor --product PX-1042");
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

    if (validQuery)
    {
        await PrintQueryAsync(store, args[2], args[4], cancellationToken);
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
        await PrintQueryAsync(store, "reader", productCode, cancellationToken);
        await PrintQueryAsync(store, "visitor", productCode, cancellationToken);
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

static async Task PrintQueryAsync(NoticeStore store, string user, string product, CancellationToken cancellationToken)
{
    var entry = await store.FindVisibleAsync(user, product, cancellationToken);
    Console.WriteLine($"Query | {user} | {product}");
    if (entry is null)
    {
        Console.WriteLine("  No accessible notice.");
        return;
    }

    var notice = entry.Notice;
    Console.WriteLine(FormattableString.Invariant($"  A${notice.Amount:F2} effective {notice.EffectiveDate:yyyy-MM-dd}"));
    Console.WriteLine($"  Source (page {notice.Page}) {entry.Source.AbsoluteUri}");
}
