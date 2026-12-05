using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GhostLetters.Infrastructure.Bots;

public static partial class SummonedSpeech
{
    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"\bпо (?:смыслу|цвету|форме|материалу|деталям):\s*([^.;!?\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ClueLabel();

    // A definition headed by a coordinated pair still lists the items if their order is reversed.
    [GeneratedRegex(@"^\s*[«„""]?[\p{L}-]+(?:\s+[\p{L}-]+){0,2}\s+и\s+[\p{L}-]+(?:\s+[\p{L}-]+){0,2}[»""]?\s+[—–-]\s+(?:это|оба|обе)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PairDefinition();

    public static bool StartsWithPairDefinition(string line) => PairDefinition().IsMatch(line);

    private static string[] OpeningWords(string text) =>
        Words().Matches(text.ToLowerInvariant()).Take(3).Select(m => m.Value).ToArray();

    public static bool CopiesClueOpening(string line, string point, IReadOnlyList<string> ownHistory)
    {
        var start = OpeningWords(line);
        if (start.Length == 3 && ownHistory.Any(earlier => start.SequenceEqual(OpeningWords(earlier))))
            return true;
        // A single card name is a natural opening. A multi-word annotation is wording for the report.
        return ClueLabel().Matches(point).Select(m => OpeningWords(m.Groups[1].Value))
            .Any(label => label.Length >= 2 && start.Take(label.Length).SequenceEqual(label));
    }

    public static bool Mentions(string text, string name)
    {
        if (name.Length < 2) return false;
        var stem = name.Length >= 3 && "айя".Contains(char.ToLowerInvariant(name[^1])) ? name[..^1] : name;
        return System.Text.RegularExpressions.Regex.IsMatch(text,
            @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(stem) +
            @"(?:а|я|е|и|ы|у|ю|ом|ем|ой|ей|й)?(?![\p{L}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
    // A genuine question invites an answer. A declarative "вы полагаете" already
    // assigns an opinion, even when the writer left both attribution fields empty.
    [GeneratedRegex(@"(?:^|[.!?…])[^.!?…]*\b(?:вы\s+(?:полагаете|считаете|утверждаете|сказали|говорили)|ты\s+(?:полагаешь|считаешь|утверждаешь|сказал[аи]?|говорил[аи]?)|(?:ваша|твоя)\s+версия)\b[^.!?…]*(?:[.!…]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AttributedStatement();

    [GeneratedRegex(@"\b(?:не могу (?:обсуждать эту тему|ответить на (?:этот|данный) (?:вопрос|запрос))|давайте (?:поговорим|побеседуем) о ч[её]м-нибудь ещ[её])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProviderRefusal();

    public static bool IsRefusal(string line) => ProviderRefusal().IsMatch(line);

    // Only the words visible in this character's current conversation can support an attribution.
    public static bool HasSource(string? response, IReadOnlyList<(string Speaker, string Words)> testimony, bool ownTurn = false)
    {
        if (string.IsNullOrWhiteSpace(response)) return false;
        var payload = Unwrap(response);
        var line = FromModel(payload);
        if (string.IsNullOrWhiteSpace(line)) return false;
        var needsSource = AttributedStatement().IsMatch(line);
        if (!payload.StartsWith('{')) return ownTurn && !needsSource;
        try
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var hasSpeaker = root.TryGetProperty("speaker", out var who);
            var hasQuote = root.TryGetProperty("quote", out var what);
            if (ownTurn && !hasSpeaker && !hasQuote) return !needsSource;
            if (!hasSpeaker || !hasQuote || who.ValueKind != JsonValueKind.String || what.ValueKind != JsonValueKind.String) return false;
            var speaker = who.GetString()!.Trim();
            var quote = what.GetString()!.Trim();
            if (speaker.Length == 0) return quote.Length == 0 && !needsSource;
            return !ownTurn && quote.Length > 0 && testimony.Any(t => t.Speaker == speaker && t.Words.Contains(quote, StringComparison.Ordinal));
        }
        catch (JsonException) { return false; }
    }

    public const string ReportSeparator = "\n\nРазбор карт:\n";

    // Older turns sometimes contain the model's copy of a history entry followed by the game's report.
    public static string? ForDisplay(Guid? author, string? text)
    {
        if (author is not Guid id || SummonedBot.Find(id) is null || text?.TrimStart().StartsWith('{') != true) return text;
        var (line, tail) = ReadEnvelope(text);
        return line is null ? text : string.IsNullOrWhiteSpace(tail) ? line : line + ReportSeparator + tail.TrimStart();
    }

    public static string? FromModel(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        var line = Unwrap(response);
        if (line.StartsWith('{'))
        {
            var (decoded, tail) = ReadEnvelope(line);
            if (string.IsNullOrWhiteSpace(decoded) || !string.IsNullOrWhiteSpace(tail)) return null;
            line = decoded;
        }
        return GhostLetters.Infrastructure.Speech.SpeechCues.Plain(line).IndexOfAny(['{','}','[',']','`']) >= 0 ? null : line.Trim();
    }

    private static string Unwrap(string response)
    {
        var line = response.Trim();
        var end = line.IndexOf('\n');
        return end > 0 && end < line.Length - 3 && line.StartsWith("```", StringComparison.Ordinal) && line.EndsWith("```", StringComparison.Ordinal)
            ? line[(end + 1)..^3].Trim() : line;
    }

    private static (string? Line, string Tail) ReadEnvelope(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text.TrimStart());
        var reader = new Utf8JsonReader(bytes);
        try
        {
            using var json = JsonDocument.ParseValue(ref reader);
            if (json.RootElement.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                return (value.GetString(), Encoding.UTF8.GetString(bytes.AsSpan((int)reader.BytesConsumed)));
        }
        catch (JsonException) { }
        return (null, "");
    }
}
