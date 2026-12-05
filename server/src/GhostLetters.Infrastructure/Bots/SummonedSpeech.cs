using System.Text;
using System.Text.Json;

namespace GhostLetters.Infrastructure.Bots;

public static class SummonedSpeech
{
    public static bool Mentions(string text, string name)
    {
        if (name.Length < 2) return false;
        var stem = name.Length >= 3 && "айя".Contains(char.ToLowerInvariant(name[^1])) ? name[..^1] : name;
        return System.Text.RegularExpressions.Regex.IsMatch(text,
            @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(stem) +
            @"(?:а|я|е|и|ы|у|ю|ом|ем|ой|ей|й)?(?![\p{L}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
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
        var line = response?.Trim();
        if (string.IsNullOrEmpty(line)) return null;
        if (line.StartsWith("```", StringComparison.Ordinal) && line.EndsWith("```", StringComparison.Ordinal) && line.IndexOf('\n') is var i && i > 0 && i < line.Length - 3)
            line = line[(i + 1)..^3].Trim();
        if (line.StartsWith('{'))
        {
            var (decoded, tail) = ReadEnvelope(line);
            if (string.IsNullOrWhiteSpace(decoded) || !string.IsNullOrWhiteSpace(tail)) return null;
            line = decoded;
        }
        return line.IndexOfAny(['{','}','[',']','`']) >= 0 ? null : line.Trim();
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
