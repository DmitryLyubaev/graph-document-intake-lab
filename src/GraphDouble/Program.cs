using GraphDouble;

var storage = Environment.GetEnvironmentVariable("GRAPH_STORAGE") ?? Path.Combine(AppContext.BaseDirectory, "documents");
var viewBase = Environment.GetEnvironmentVariable("GRAPH_VIEW_BASE");
var faultValue = Environment.GetEnvironmentVariable("GRAPH_UPLOAD_FAULT") ?? nameof(UploadFault.None);
if (!Enum.TryParse<UploadFault>(faultValue, ignoreCase: true, out var fault) || !Enum.IsDefined(fault))
    throw new InvalidOperationException($"Unknown fixture upload fault '{faultValue}'.");

var app = GraphFixture.Build(new GraphFixture(Path.GetFullPath(storage), fault, viewBase));
await app.RunAsync();
