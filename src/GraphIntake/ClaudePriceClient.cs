using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GraphIntake;

public sealed class ClaudePriceClient(HttpClient http, string apiKey, string model)
{
    private static readonly Uri Endpoint = new("https://api.anthropic.com/v1/messages");
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
    };

    public async Task<bool> TryAnswerAsync(PriceNotice notice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var evidence = new AnswerEvidence("notice-1", notice.ProductCode, "AUD", notice.Amount, notice.EffectiveDate);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = JsonContent.Create(new
        {
            model,
            max_tokens = 256,
            system = "Answer the price lookup using the provided evidence. Copy the product, currency, amount, effective date and evidence ID exactly.",
            messages = new[] { new { role = "user", content = JsonSerializer.Serialize(evidence, Json) } },
            output_config = new { format = new { type = "json_schema", schema = EvidenceSchema } },
        }, options: Json);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return false;

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var reply = await JsonSerializer.DeserializeAsync<Reply>(body, Json, cancellationToken);
            if (reply is not { StopReason: "end_turn", Content: { Length: > 0 } blocks } ||
                blocks[^1] is not { Type: "text", Text: { } text } ||
                blocks.Take(blocks.Length - 1).Any(block => block?.Type is not ("thinking" or "redacted_thinking")))
                return false;

            return JsonSerializer.Deserialize<AnswerEvidence>(text, Json) == evidence;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static readonly object EvidenceSchema = new
    {
        type = "object",
        properties = new
        {
            evidence_id = new { type = "string" },
            product_code = new { type = "string" },
            currency = new { type = "string" },
            amount = new { type = "number" },
            effective_date = new { type = "string" },
        },
        required = new[] { "evidence_id", "product_code", "currency", "amount", "effective_date" },
        additionalProperties = false,
    };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record AnswerEvidence(string EvidenceId, string ProductCode, string Currency, decimal Amount, DateOnly EffectiveDate);

    private sealed record Reply(string? StopReason, ContentBlock?[]? Content);
    private sealed record ContentBlock(string? Type, string? Text);
}
