using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GhostLetters.Infrastructure.Speech;

public sealed record SessionMessage(string Role, string Content);
public sealed record SessionReply(string? Text, string Outcome);
public enum SessionTask { Speech, Decision, Review, ReviewClueOpening }

public sealed partial class SpeechWriter
{
    // The durable conversation lives on our server. The provider receives only the
    // messages selected for this character and this table on the current turn.
    public async Task<SessionReply> ContinueAsync(IReadOnlyList<SessionMessage> messages, CancellationToken ct, SessionTask task = SessionTask.Speech, IReadOnlyList<string>? speakers = null)
    {
        if (!Enabled) return new(null, "disabled");
        lock (gate)
        {
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
            if (day != today) (day, calls, accepted, written) = (today, 0, 0, 0);
            if (calls >= dailyCalls) return new(null, "daily_limit");
            calls++;
        }
        using var request = Request();
        var reviewing = task is SessionTask.Review or SessionTask.ReviewClueOpening;
        var body = new Dictionary<string, object>
        {
            ["model"] = preferences.OpenAiModel,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }),
            ["temperature"] = reviewing ? 0 : .65, ["max_tokens"] = reviewing ? 48 : 420
        };
        if (reviewing) body["response_format"] = new { type = "json_schema", json_schema = new {
            name = "dialogue_review", strict = true, schema = new {
                type = "object", properties = new { verdict = new { type = "string", @enum = task == SessionTask.ReviewClueOpening
                    ? new[] { "ok", "invented_position", "unsupported_card_fact", "off_topic", "flat_delivery", "card_list_opening" } : new[] { "ok", "invented_position", "unsupported_card_fact", "off_topic", "flat_delivery" } } },
                required = new[] { "verdict" }, additionalProperties = false
            }
        } };
        else if (task == SessionTask.Decision) body["response_format"] = new { type = "json_schema", json_schema = new {
            name = "game_decision", strict = true, schema = new {
                type = "object", properties = new { choice = new { type = "integer" }, memory = new { type = "string" } },
                required = new[] { "choice", "memory" }, additionalProperties = false
            }
        } };
        else
        {
            var fields = new Dictionary<string, object> { ["text"] = new { type = "string" } };
            if (speakers is { Count: > 0 })
            {
                fields["speaker"] = new { type = "string", @enum = speakers.Prepend("").Distinct().ToArray() };
                fields["quote"] = new { type = "string" };
            }
            body["response_format"] = new { type = "json_schema", json_schema = new {
                name = "spoken_line", strict = true, schema = new {
                    type = "object", properties = fields, required = fields.Keys.ToArray(), additionalProperties = false
                }
            } };
        }
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new(null, $"http_{(int)response.StatusCode}");
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return ReadReply(json.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            ct.ThrowIfCancellationRequested();
            return new(null, e is OperationCanceledException ? "timeout" : e is HttpRequestException ? "network_error" : "invalid_envelope");
        }
    }

    private static SessionReply ReadReply(JsonElement envelope)
    {
        var choice = envelope.GetProperty("choices")[0];
        var finish = choice.TryGetProperty("finish_reason", out var value) ? value.GetString() : null;
        if (finish == "content_filter") return new(null, "content_filter");
        var message = choice.GetProperty("message");
        if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(refusal.GetString())) return new(null, "provider_refusal");
        var content = message.GetProperty("content").GetString()?.Trim();
        return new(content, finish == "length" ? "token_limit" : string.IsNullOrEmpty(content) ? "empty" : "reply");
    }
}
