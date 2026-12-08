using System.Text.RegularExpressions;

namespace GhostLetters.Infrastructure.Speech;

/// <summary>Render catalogue references before calculating gestures or synthesizing a bot's words.</summary>
public static partial class SpeechCardIds
{
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])(?:[a-z][a-z0-9]*_)+[0-9]{4,}(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    public static bool Contains(string? text) => text?.Contains('_') == true && Id().IsMatch(text);

    public static string Render(string text, Func<string, string?> nameOf, List<SpeechCue>? cues = null)
    {
        if (!text.Contains('_')) return text;
        // Work backwards so offsets of earlier matches stay valid. For stored audio only
        // the text offsets move; timestamps still refer to the original recording.
        foreach (Match match in Id().Matches(text).Reverse())
        {
            var start = match.Index;
            var end = start + match.Length;
            var name = nameOf(match.Value.ToLowerInvariant());
            var replacement = string.IsNullOrWhiteSpace(name) || Contains(name) ? "карта" : name;
            var left = start;
            var right = end;
            while (left > 0 && text[left - 1] is ' ' or '\t') left--;
            while (right < text.Length && text[right] is ' ' or '\t') right++;
            if (left > 0 && right < text.Length && (text[left - 1], text[right]) is ('(', ')') or ('[', ']') or ('`', '`'))
            {
                start = left - 1;
                end = right + 1;
                var prefix = SpeechCues.Plain(text[..start]).TrimEnd();
                if (prefix.EndsWith('»') || prefix.EndsWith('"') || prefix.EndsWith('”') ||
                    name is not null && SpeechCues.EndsWithCard(prefix, name))
                {
                    while (start > 0 && text[start - 1] is ' ' or '\t') start--;
                    replacement = "";
                }
            }
            if (cues is not null)
            {
                for (var i = cues.Count - 1; i >= 0; i--)
                {
                    var cue = cues[i];
                    if (cue.Offset >= end)
                        cues[i] = cue with { Offset = cue.Offset + replacement.Length - (end - start) };
                    else if (cue.Offset >= start)
                    {
                        if (replacement.Length == 0) cues.RemoveAt(i);
                        else cues[i] = cue with { Offset = start };
                    }
                }
            }
            text = string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
        }
        return text;
    }
}
