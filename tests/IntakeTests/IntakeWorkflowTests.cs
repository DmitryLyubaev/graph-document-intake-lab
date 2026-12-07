using System.Security.Cryptography;
using GraphDouble;
using GraphIntake;
using Npgsql;
using Xunit;

namespace IntakeTests;

public sealed class IntakeWorkflowTests
{
    private static readonly string Digest = Convert.ToHexStringLower(SHA256.HashData(FixturePdf.Valid));
    private static readonly string Name = $"notice-{Digest}.pdf";
    private static readonly string Destination = $"/v1.0/drives/{GraphFixture.Drive}/root:/{Name}";
    private static readonly string Upload = $"{Destination}:/content";
    private static readonly string Download = $"/v1.0/drives/{GraphFixture.Drive}/items/notice-{Digest}/content";

    [Fact]
    public async Task FilesValidNoticeRejectsInvalidOneAndKeepsOneDocumentOnReplay()
    {
        await using var lab = await Lab.StartAsync(UploadFault.None);
        var report = await lab.RunAsync();

        Assert.Collection(report,
            filed => Assert.Equal(IntakeStatus.Filed, filed.Status),
            rejected =>
            {
                Assert.Equal(IntakeStatus.Rejected, rejected.Status);
                Assert.Equal(GraphFixture.InvalidName, rejected.Attachment);
                Assert.Contains("effective date", rejected.Detail);
            });

        var requests = lab.Requests();
        Assert.Contains(("GET", $"/v1.0/me/mailFolders/{GraphFixture.Folder}/messages"), requests);
        Assert.Contains(("GET", "/v1.0/me/messages/valid/attachments"), requests);
        Assert.Contains(("GET", "/v1.0/me/messages/valid/attachments/valid-pdf/$value"), requests);
        Assert.Contains(("GET", "/v1.0/me/messages/invalid/attachments/invalid-pdf/$value"), requests);

        var replay = await lab.RunAsync();
        Assert.Equal(new[] { IntakeStatus.AlreadyIndexed, IntakeStatus.Rejected }, replay.Select(entry => entry.Status));
        Assert.Single(lab.Requests(), request => request == ("PUT", Upload));
        Assert.Single(Directory.GetFiles(lab.Folder));
        Assert.Equal(1L, await lab.CountNoticesAsync());

        var visible = Assert.IsType<FiledNotice>(await lab.QueryAsync("reader", "PX-1042"));
        Assert.Equal(new PriceNotice("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1), visible.Notice);
        Assert.Equal("#page=1", visible.Source.Fragment);
        Assert.Equal($"/documents/{Name}", visible.Source.AbsolutePath);
        Assert.Equal(FixturePdf.Valid, await lab.Transport.GetByteArrayAsync(visible.Source));
        Assert.Null(await lab.QueryAsync("visitor", "PX-1042"));
        Assert.Null(await lab.QueryAsync("reader", "PX-9999"));
        Assert.All(lab.Fixture.Requests, request => Assert.False(request.HasAuthorization));
    }

    [Theory]
    [InlineData(UploadFault.BeforeSave, IntakeStatus.Filed)]
    [InlineData(UploadFault.AfterSave, IntakeStatus.Recovered)]
    public async Task ProbesDestinationBeforeRetryingAnInterruptedUpload(UploadFault fault, IntakeStatus outcome)
    {
        await using var lab = await Lab.StartAsync(fault);

        Assert.Equal(outcome, (await lab.RunAsync())[0].Status);

        var fileRequests = lab.Requests().Where(request => request.Path.Contains("/drives/")).ToArray();
        (string, string)[] expected = fault == UploadFault.BeforeSave
            ? [("GET", Destination), ("PUT", Upload), ("GET", Destination), ("PUT", Upload)]
            : [("GET", Destination), ("PUT", Upload), ("GET", Destination), ("GET", Download)];
        Assert.Equal(expected, fileRequests);
        Assert.Single(Directory.GetFiles(lab.Folder));
        Assert.Equal(1L, await lab.CountNoticesAsync());
        var result = Assert.IsType<FiledNotice>(await lab.QueryAsync("reader", "PX-1042"));
        Assert.Equal(FixturePdf.Valid, await lab.Transport.GetByteArrayAsync(result.Source));
    }

    [Fact]
    public async Task RefusesToReplaceDifferentBytesAtAnExistingDestination()
    {
        await using var lab = await Lab.StartAsync(UploadFault.None);
        var path = Path.Combine(lab.Folder, Name);
        await File.WriteAllBytesAsync(path, FixturePdf.Invalid);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => lab.RunAsync());

        Assert.Contains("different bytes", error.Message);
        Assert.DoesNotContain(lab.Requests(), request => request.Method == "PUT");
        Assert.Equal(FixturePdf.Invalid, await File.ReadAllBytesAsync(path));
        Assert.Equal(0L, await lab.CountNoticesAsync());
    }

    [Fact]
    public async Task RefusesToReplaceAFileCreatedBetweenLookupAndUpload()
    {
        await using var lab = await Lab.StartAsync(UploadFault.ConflictingFile);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => lab.RunAsync());

        Assert.Contains("different bytes", error.Message);
        Assert.Equal(
            new[] { ("GET", Destination), ("PUT", Upload), ("GET", Destination), ("GET", Download) },
            lab.Requests().Where(request => request.Path.Contains("/drives/")));
        Assert.Equal(FixturePdf.Invalid, await File.ReadAllBytesAsync(Path.Combine(lab.Folder, Name)));
        Assert.Equal(0L, await lab.CountNoticesAsync());
    }

    [Fact]
    public async Task ClaudeModeUsesOnlyAnAuthorizedFixtureAndKeepsTheOriginalCitation()
    {
        await using var lab = await Lab.StartAsync(UploadFault.None);
        await lab.RunAsync();
        var calls = 0;
        Task<bool> ComposeAnswer(PriceNotice notice, CancellationToken cancellationToken)
        {
            calls++;
            Assert.Equal(new PriceNotice("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1), notice);
            return Task.FromResult(true);
        }

        var offline = await lab.RenderQueryAsync("reader", "PX-1042");
        Assert.Contains("A$12.40 effective 2027-01-01", offline);
        Assert.DoesNotContain("Claude", offline);

        Assert.Contains("No accessible notice.", await lab.RenderQueryAsync("visitor", "PX-1042", ComposeAnswer));
        Assert.Contains("No accessible notice.", await lab.RenderQueryAsync("reader", "PX-9999", ComposeAnswer));
        Assert.Equal(0, calls);

        var answer = await lab.RenderQueryAsync("reader", "PX-1042", ComposeAnswer);
        Assert.Equal(1, calls);
        Assert.Contains("Claude-assisted | PX-1042 is A$12.40 effective 2027-01-01.", answer);
        var citation = Assert.IsType<FiledNotice>(await lab.QueryAsync("reader", "PX-1042"));
        Assert.Contains($"Source (page 1) {citation.Source.AbsoluteUri}", answer);

        var fallback = await lab.RenderQueryAsync("reader", "PX-1042", (_, _) => Task.FromResult(false));
        Assert.Contains("Claude answer unavailable. Showing offline lookup.", fallback);
        Assert.Contains($"Source (page 1) {citation.Source.AbsoluteUri}", fallback);
    }

    [Fact]
    public async Task ClaudeModeKeepsOtherAuthorizedRecordsLocal()
    {
        await using var lab = await Lab.StartAsync(UploadFault.None);
        await lab.RunAsync();
        await lab.AddOtherNoticeAsync();

        var rendered = await lab.RenderQueryAsync("reader", "PX-1042",
            (_, _) => throw new InvalidOperationException("Only the known fixture can go to the model."));

        Assert.Contains("Claude mode is available for the bundled fixture only.", rendered);
        Assert.Contains("A$12.40 effective 2027-01-01", rendered);
        Assert.Contains("http://127.0.0.1:8087/documents/other.pdf#page=1", rendered);
    }

    private sealed class Lab : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _database;
        private readonly NpgsqlDataSource _admin;
        private readonly string _schema;
        private readonly Microsoft.AspNetCore.Builder.WebApplication _app;
        private GraphMailbox? _mailbox;
        private readonly NoticeStore _store;

        private Lab(string connectionString, UploadFault fault)
        {
            _schema = $"case_{Guid.NewGuid():N}";
            _admin = NpgsqlDataSource.Create(connectionString);
            _database = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = _schema,
            }.ConnectionString);
            _store = new NoticeStore(_database);
            Folder = Directory.CreateTempSubdirectory("graph-intake-").FullName;
            Fixture = new GraphFixture(Folder, fault);
            _app = GraphFixture.Build(Fixture);
            _app.Urls.Add("http://127.0.0.1:0");
            Transport = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        }

        public string Folder { get; }
        public HttpClient Transport { get; }
        public GraphFixture Fixture { get; }

        public static async Task<Lab> StartAsync(UploadFault fault)
        {
            var dsn = Environment.GetEnvironmentVariable("INTAKE_DB")
                ?? throw new InvalidOperationException("Set INTAKE_DB to the local fixture PostgreSQL or run docker compose run --rm tests.");
            var lab = new Lab(dsn, fault);
            try
            {
                await using var create = lab._admin.CreateCommand($"CREATE SCHEMA {lab._schema}");
                await create.ExecuteNonQueryAsync();
                await lab._store.InitializeAsync(GraphFixture.Drive, CancellationToken.None);
                await lab._app.StartAsync();
                lab._mailbox = new GraphMailbox(new Uri(lab._app.Urls.Single()), lab.Transport, GraphFixture.Drive);
                return lab;
            }
            catch
            {
                await lab.DisposeAsync();
                throw;
            }
        }

        public async Task<List<IntakeResult>> RunAsync()
        {
            var runner = new IntakeRunner(_mailbox!, _store, GraphFixture.Folder);
            var results = new List<IntakeResult>();
            await foreach (var result in runner.RunAsync(CancellationToken.None))
                results.Add(result);
            return results;
        }

        public (string Method, string Path)[] Requests() =>
            Fixture.Requests.Select(request => (request.Method, request.Path)).ToArray();

        public Task<FiledNotice?> QueryAsync(string user, string code) =>
            _store.FindVisibleAsync(user, code, CancellationToken.None);

        public async Task<string> RenderQueryAsync(string user, string code,
            Func<PriceNotice, CancellationToken, Task<bool>>? answer = null)
        {
            using var output = new StringWriter();
            await new PriceQuery(_store, output).WriteAsync(user, code, CancellationToken.None, answer);
            return output.ToString();
        }

        public Task AddOtherNoticeAsync() =>
            _store.SaveAsync(new FiledNotice(
                new string('0', 64), new PriceNotice("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1),
                GraphFixture.Drive, "other-fixture", new Uri("http://127.0.0.1:8087/documents/other.pdf#page=1")),
                CancellationToken.None);

        public async Task<long> CountNoticesAsync()
        {
            await using var count = _database.CreateCommand("SELECT count(*) FROM notices");
            return (long)(await count.ExecuteScalarAsync())!;
        }

        public async ValueTask DisposeAsync()
        {
            _mailbox?.Dispose();
            Transport.Dispose();
            await _app.DisposeAsync();
            Directory.Delete(Folder, recursive: true);
            await _database.DisposeAsync();
            await using var admin = _admin;
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {_schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
