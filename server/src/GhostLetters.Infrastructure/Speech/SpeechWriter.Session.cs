using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Speech;

public sealed record SessionMessage(string Role, string Content);

public sealed partial class SpeechWriter
{
    // The durable conversation lives on our server. The provider receives only the
    // messages selected for this character and this table on the current turn.
    public async Task<string?> ContinueAsync(IReadOnlyList<SessionMessage> messages, CancellationToken ct)
    {
        if (!Enabled) return null;
        lock (gate)
        {
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
            if (day != today) (day, calls, accepted, written) = (today, 0, 0, 0);
            if (calls >= dailyCalls) return null;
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
                logger.LogWarning("Модель Призванных ответила {Status}", (int)response.StatusCode);
                return null;
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning("Не удалось получить ответ Призванного ({Type})", e.GetType().Name);
            return null;
        }
    }
}
