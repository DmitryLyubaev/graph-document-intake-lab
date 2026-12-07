using System.Net;
using System.Text;
using System.Text.Json;
using GraphIntake;
using Xunit;

namespace IntakeTests;

public sealed class ClaudePriceClientTests
{
    private static readonly PriceNotice Evidence = new("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1);

    [Fact]
    public async Task SendsOnlyTheRequiredEvidenceAndAcceptsAMatchingAnswer()
    {
        using var http = new HttpClient(new ScriptedHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://api.anthropic.com/v1/messages"), request.RequestUri);
            Assert.Equal("scripted-test-key", Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Equal("2023-06-01", Assert.Single(request.Headers.GetValues("anthropic-version")));
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = payload.RootElement;
            Assert.Equal(new[] { "max_tokens", "messages", "model", "output_config", "system" },
                root.EnumerateObject().Select(property => property.Name).Order());
            Assert.Equal("json_schema", root.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
            Assert.Equal("scripted-model", root.GetProperty("model").GetString());
            var input = Assert.Single(root.GetProperty("messages").EnumerateArray());
            Assert.Equal("user", input.GetProperty("role").GetString());
            using var evidence = JsonDocument.Parse(input.GetProperty("content").GetString()!);
            Assert.Equal(new[] { "amount", "currency", "effective_date", "evidence_id", "product_code" },
                evidence.RootElement.EnumerateObject().Select(property => property.Name).Order());
            Assert.Equal("notice-1", evidence.RootElement.GetProperty("evidence_id").GetString());
            Assert.Equal("PX-1042", evidence.RootElement.GetProperty("product_code").GetString());
            Assert.Equal("AUD", evidence.RootElement.GetProperty("currency").GetString());
            Assert.Equal(12.40m, evidence.RootElement.GetProperty("amount").GetDecimal());
            Assert.Equal("2027-01-01", evidence.RootElement.GetProperty("effective_date").GetString());
            return Reply("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""");
        }));

        Assert.True(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
    }

    [Theory]
    [InlineData("""{"evidence_id":"unknown","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""")]
    [InlineData("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":99.99,"effective_date":"2027-01-01"}""")]
    [InlineData("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-02-01"}""")]
    [InlineData("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"USD","amount":12.40,"effective_date":"2027-01-01"}""")]
    [InlineData("""{"evidence_id":"notice-1","product_code":"PX-9999","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""")]
    [InlineData("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01","url":"https://example.invalid"}""")]
    [InlineData("""{"evidence_id":"unknown","evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""")]
    [InlineData("invalid JSON")]
    public async Task RejectsUnsupportedModelAnswers(string text)
    {
        using var http = new HttpClient(new ScriptedHandler((_, _) => Task.FromResult(Reply(text))));

        Assert.False(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
    }

    [Fact]
    public async Task HandlesAnHttpFailureWithoutRetrying()
    {
        var calls = 0;
        using var http = new HttpClient(new ScriptedHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }));

        Assert.False(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task HandlesATimeoutAndHonorsCallerCancellation()
    {
        using var http = new HttpClient(new ScriptedHandler((_, _) => throw new TaskCanceledException()));

        Assert.False(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Client(http).TryAnswerAsync(Evidence, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task RejectsTruncatedResponses()
    {
        using var http = new HttpClient(new ScriptedHandler((_, _) => Task.FromResult(
            Reply("""{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""",
                "max_tokens"))));

        Assert.False(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
    }

    [Fact]
    public async Task RejectsMalformedResponsesEvenWithAnUnsupportedCharset()
    {
        using var http = new HttpClient(new ScriptedHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("malformed JSON", Encoding.UTF8, "application/json"),
            };
            response.Content.Headers.ContentType!.CharSet = "unknown-encoding";
            return Task.FromResult(response);
        }));

        Assert.False(await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
    }

    [Theory]
    [InlineData("thinking", true)]
    [InlineData("redacted_thinking", true)]
    [InlineData("tool_use", false)]
    [InlineData("text", false)]
    public async Task AcceptsOnlyRecognizedMetadataBeforeTheAnswer(string metadataType, bool expected)
    {
        using var http = new HttpClient(new ScriptedHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    stop_reason = "end_turn",
                    content = new[]
                    {
                        new { type = metadataType, text = "metadata" },
                        new
                        {
                            type = "text",
                            text = """{"evidence_id":"notice-1","product_code":"PX-1042","currency":"AUD","amount":12.40,"effective_date":"2027-01-01"}""",
                        },
                    },
                }), Encoding.UTF8, "application/json"),
            })));

        Assert.Equal(expected, await Client(http).TryAnswerAsync(Evidence, CancellationToken.None));
    }

    private static ClaudePriceClient Client(HttpClient http) => new(http, "scripted-test-key", "scripted-model");

    private static HttpResponseMessage Reply(string text, string stopReason = "end_turn") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            stop_reason = stopReason,
            content = new[] { new { type = "text", text } },
        }), Encoding.UTF8, "application/json"),
    };

    private sealed class ScriptedHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
}
