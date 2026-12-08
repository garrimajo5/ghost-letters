using System.Text;
using System.Text.RegularExpressions;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Games;

namespace GhostLetters.Infrastructure.Speech;

public sealed record SpeechCue(int Offset, string Target, bool Player = false, int? AtMs = null);

public static partial class SpeechCues
{
    [GeneratedRegex(@"\{(?:(мотив|место|способ|тайна|игрок) ([1-9][0-9]?)|подсказка (\d{1,2}) ([1-9][0-9]?))\}", RegexOptions.IgnoreCase)]
    private static partial Regex Code();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    // Normalization can expand a number into several spoken words. Align actual
    // words in order; an unmatched token must not shift all subsequent card cues.
    public static Dictionary<int, int> Timings(string spoken, IReadOnlyList<SpeechWord> audio)
    {
        static string Normal(string word) => word.ToLowerInvariant().Replace('ё', 'е');
        var tokens = Words().Matches(spoken).ToArray();
        var result = new Dictionary<int, int>();
        var next = 0;
        foreach (var word in audio)
        {
            var match = Array.FindIndex(tokens, next, Math.Min(5, tokens.Length - next),
                t => Normal(t.Value) == Normal(word.Word.Trim()));
            if (match < 0) continue;
            result[tokens[match].Index] = word.StartMs;
            next = match + 1;
        }
        return result;
    }

    private static string NamePattern(string name)
    {
        string Inflect(Match m)
        {
            var word = m.Value.ToLowerInvariant();
            if (word.Length < 3 || !word.All(c => c is >= 'а' and <= 'я' or 'ё')) return Regex.Escape(m.Value);
            var (stem, endings) = word switch
            {
                _ when word.EndsWith("ый") || word.EndsWith("ой") => (word[..^2], "(?:ый|ой|ого|ому|ым|им|ом)"),
                _ when word.EndsWith("ий") => (word[..^2], "(?:ий|его|ого|ему|ому|им|ем|ом)"),
                _ when word.Length > 4 && word.EndsWith("ок") => (word[..^2], "(?:ок(?:а|у|е|ом|и)?|к(?:а|у|е|ом|и))"),
                _ when word.Length > 4 && word.EndsWith("ёк") => (word[..^2], "(?:[её]к|ьк(?:а|у|е|ом|и))"),
                _ when word.EndsWith("ая") => (word[..^2], "(?:ая|ую|ой|ою)"),
                _ when word.EndsWith('а') => (word[..^1], "(?:а|у|е|ы|и|ой|ою)"),
                _ when word.EndsWith('я') => (word[..^1], "(?:я|ю|е|и|ей)"),
                _ when word.EndsWith('ь') => (word[..^1], "(?:ь|и|ью|я|ю|ем|е)"),
                _ when !"еиоуыэю".Contains(word[^1]) => (word, "(?:а|у|е|ом|ы|и)?"),
                _ => (word, ""),
            };
            return Regex.Escape(stem).Replace("ё", "[её]") + endings;
        }
        return Words().Replace(Regex.Escape(name.ToLowerInvariant()), Inflect);
    }

    public static bool NamesCard(string line, string name) => name.Length > 0 && Regex.IsMatch(line,
        @"(?<![\p{L}\d])(?:" + NamePattern(name) + @")(?![\p{L}\d])", RegexOptions.IgnoreCase);

    internal static bool EndsWithCard(string line, string name) => name.Length > 0 && Regex.IsMatch(line,
        @"(?<![\p{L}\d])(?:" + NamePattern(name) + @")[»""]?\s*$", RegexOptions.IgnoreCase);

    // The full planner report can stay in the chat foldout. Only gestures made in the
    // spoken line become public claims that other players can see and reason about.
    public static SendChatRequest SpokenAttachments(SendChatRequest request, IReadOnlyList<SpeechCue> cues)
    {
        if (request.CardIds is not { Count: > 0 } cards) return request;
        var pointed = cues.Where(c => !c.Player).Select(c => c.Target).ToHashSet();
        var kept = new List<(int Original, string Note, int? Source)>();
        for (var i = 0; i < cards.Count; i++)
        {
            if (!pointed.Contains(cards[i])) continue;
            var note = request.CardNotes?.ElementAtOrDefault(i) ?? "";
            var colon = note.LastIndexOf(':');
            if (colon < 0 || !int.TryParse(note[(colon + 1)..], out var source))
            {
                kept.Add((i, note, null));
                continue;
            }
            var label = note[..colon];
            if (source >= 0 && source < cards.Count && pointed.Contains(cards[source]) &&
                TableReasoning.IsSource(request.CardNotes?.ElementAtOrDefault(source) ?? ""))
                kept.Add((i, label, source));
            else if (!label.StartsWith("проверял", StringComparison.Ordinal))
                kept.Add((i, label, null));
            else if (label.Contains("думаю", StringComparison.Ordinal))
                kept.Add((i, "думаю, эта", null));
        }
        return request with {
            CardIds = kept.Select(c => cards[c.Original]).ToArray(),
            CardNotes = kept.Select(c => c.Source is int index ? $"{c.Note}:{kept.FindIndex(k => k.Original == index)}" : c.Note).ToArray()
        };
    }

    public static string Plain(string text) => Code().Replace(text, "");

    internal static bool MatchesHints(string text, IReadOnlyList<HintGroupView> hints, IReadOnlySet<string> allowed) =>
        Code().Matches(text).Where(m => m.Groups[3].Success).All(m =>
            hints.FirstOrDefault(h => h.Round == int.Parse(m.Groups[3].Value))?.Cards.ElementAtOrDefault(int.Parse(m.Groups[4].Value) - 1)
                is { } id && allowed.Contains(id));

    public static (string Text, List<SpeechCue> Cues) Read(string source, GameState state, CardTags tags,
        IReadOnlyDictionary<Guid, string> players, IReadOnlyList<string> attached, IReadOnlyList<string> notes)
    {
        var visible = state.Board.SelectMany(r => r.Cards).Concat(state.Hints.SelectMany(h => h.Cards)).Concat(attached).ToHashSet();
        source = SpeechCardIds.Render(source, id => visible.Contains(id) ? tags.NameOf(id) : null);
        var clean = new StringBuilder();
        var cues = new List<SpeechCue>();
        var previous = 0;
        foreach (Match code in Code().Matches(source))
        {
            clean.Append(source, previous, code.Index - previous);
            previous = code.Index + code.Length;
            var start = clean.Length;
            while (start > 0 && char.IsLetterOrDigit(clean[start - 1])) start--;
            var kind = code.Groups[1].Value.ToLowerInvariant();
            var hint = code.Groups[3].Success;
            var i = int.Parse(code.Groups[hint ? 4 : 2].Value) - 1;
            var target = hint ? state.Hints.FirstOrDefault(h => h.Round == int.Parse(code.Groups[3].Value))?.Cards.ElementAtOrDefault(i)
                : kind == "игрок" ? state.Players.FirstOrDefault(p => p.Seat == i)?.Id.ToString()
                : state.Board.FirstOrDefault(r => SpeechText.CategoryWord(r.Category) == kind)?.Cards.ElementAtOrDefault(i);
            if (start < clean.Length && target is not null) cues.Add(new(start, target, kind == "игрок"));
        }
        clean.Append(source, previous, source.Length - previous);
        var text = clean.ToString();
        var words = text.Split(Bots.SummonedSpeech.ReportSeparator, 2)[0];
        void Find(string pattern, string target, bool player = false)
        {
            foreach (Match match in Regex.Matches(words, @"(?<![\p{L}\d])(?:" + pattern + @")(?![\p{L}\d])", RegexOptions.IgnoreCase))
                if (!cues.Any(c => c.Offset == match.Index)) cues.Add(new(match.Index, target, player));
        }
        foreach (Match m in SpeechText.CardRef().Matches(words))
        {
            string? target = null;
            if (m.Groups[2].Success)
                target = state.Hints.FirstOrDefault(h => h.Round == int.Parse(m.Groups[2].Value))?.Cards.ElementAtOrDefault(int.Parse(m.Groups[3].Value) - 1);
            else if (m.Groups[4].Success)
                target = state.Board.FirstOrDefault(r => SpeechText.MatchesRow(r.Category, m.Groups[4].Value))?.Cards.ElementAtOrDefault(int.Parse(m.Groups[5].Value) - 1);
            else if (m.Groups[6].Success)
                target = state.Hints.FirstOrDefault(h => h.Round == 0)?.Cards.FirstOrDefault();
            if (target is not null && !cues.Any(c => c.Offset == m.Index)) cues.Add(new(m.Index, target));
        }
        var claimed = Enumerable.Range(0, Math.Min(attached.Count, notes.Count)).FirstOrDefault(i => notes[i].StartsWith("кидал"), -1);
        if (claimed >= 0) Find("вот эт[уоа]", attached[claimed]);
        foreach (var (id, name) in players.Where(p => p.Value.Length > 0))
            Find(Regex.Escape(name), id.ToString(), true);
        foreach (var group in visible.SelectMany(id => tags.NamesOf(id).Select(name => (id, name)))
                     .Where(x => x.name.Length >= 3).GroupBy(x => NamePattern(x.name), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Select(x => x.id).Distinct().Count() == 1).OrderByDescending(g => g.Max(x => x.name.Length)))
            Find(group.Key, group.First().id);
        return (text, cues.Where(c => c.Offset < words.Length).OrderBy(c => c.Offset).ToList());
    }
}
