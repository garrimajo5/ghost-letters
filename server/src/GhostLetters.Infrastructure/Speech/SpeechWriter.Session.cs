using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GhostLetters.Infrastructure.Speech;

public sealed record SessionMessage(string Role, string Content);
public sealed record SessionReply(string? Text, string Outcome);

public sealed partial class SpeechWriter
{
    // The durable conversation lives on our server. The provider receives only the
    // messages selected for this character and this table on the current turn.
    public async Task<SessionReply> ContinueAsync(IReadOnlyList<SessionMessage> messages, CancellationToken ct)
    {
        if (!Enabled) return new(null, "disabled");
        lock (gate)
        {
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
            if (day != today) (day, calls, accepted, written) = (today, 0, 0, 0);
            if (calls >= dailyCalls) return new(null, "daily_limit");
            calls++;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Api-Key", apiKey);
        request.Headers.Add("OpenAI-Project", folderId);
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = $"gpt://{folderId}/{model}",
            messages = messages.Select(m => new { role = m.Role, content = m.Content }),
            temperature = .65, max_tokens = 420,
        }), Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new(null, $"http_{(int)response.StatusCode}");
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var choice = json.RootElement.GetProperty("choices")[0];
            var content = choice.GetProperty("message").GetProperty("content").GetString()?.Trim();
            var truncated = choice.TryGetProperty("finish_reason", out var finish) &&
                finish.ValueKind == JsonValueKind.String && finish.GetString() == "length";
            return new(content, truncated ? "token_limit" : string.IsNullOrEmpty(content) ? "empty" : "reply");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            ct.ThrowIfCancellationRequested();
            return new(null, e is OperationCanceledException ? "timeout" : e is HttpRequestException ? "network_error" : "invalid_envelope");
        }
    }
}
