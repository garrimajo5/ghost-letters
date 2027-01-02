using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Speech;

namespace GhostLetters.Infrastructure.Bots;

public static partial class SummonedSpeech
{
    public sealed record ReferencedCard(string Id, string Reference, int? RevealRound, bool ReportedLetter = false);
    public sealed record Reading(string Letter, string Target);
    public sealed record Focus(string Line, IReadOnlyList<ReferencedCard> Cards, string? OwnMiss = null)
    {
        public IReadOnlyList<Reading> Readings { get; init; } = [];
        public IReadOnlyList<string> OwnMissCards { get; init; } = [];
    }

    [GeneratedRegex(@"(?:Прежняя версия — |Пересмотрела? выбор: )[^.\n]*\.\s*", RegexOptions.IgnoreCase)]
    private static partial Regex PreviousVote();

    public static Focus DiscussionFocus(string draft, IReadOnlyList<BoardRowView> board, IReadOnlyList<HintGroupView> hints,
        int round, int character, string? claimedLetter = null, bool finalOverview = false)
    {
        Focus Resolve(string line)
        {
            // A change of vote is reported separately. Neither side of that change is evidence.
            line = PreviousVote().Replace(line, "");
            var cards = new List<ReferencedCard>();
            foreach (Match m in SpeechText.CardRef().Matches(line))
            {
                if (m.Groups[2].Success || m.Groups[6].Success)
                {
                    var r = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
                    var i = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) - 1 : 0;
                    if (hints.FirstOrDefault(h => h.Round == r)?.Cards.ElementAtOrDefault(i) is { } hint)
                        cards.Add(new(hint, m.Value, r));
                }
                else if (m.Groups[4].Success)
                {
                    var row = board.FirstOrDefault(b => SpeechText.MatchesRow(b.Category, m.Groups[4].Value));
                    if (row?.Cards.ElementAtOrDefault(int.Parse(m.Groups[5].Value) - 1) is { } candidate)
                        cards.Add(new(candidate, m.Value, null));
                }
                else if (claimedLetter is not null)
                {
                    var opened = hints.FirstOrDefault(h => h.Round == round && h.Cards.Contains(claimedLetter));
                    cards.Add(new(claimedLetter, m.Value, opened?.Round, true));
                }
            }
            var unique = cards.DistinctBy(c => c.Id).ToArray();
            var targets = unique.Where(c => c.RevealRound is null && !c.ReportedLetter).ToArray();
            return new(line, unique) { Readings = targets.Length == 1
                ? unique.Where(c => c.RevealRound.HasValue).Select(c => new Reading(c.Id, targets[0].Id)).ToArray() : [] };
        }

        if (!draft.Contains('\n')) return Resolve(draft);
        var lines = draft.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return new(draft, []);
        // A public claim and the planner's interpretation belong together even when an
        // opened clue supplies a stronger explanation in a different row.
        Focus? miss = null;
        if (claimedLetter is not null && lines.Length >= 2 && lines[0].Contains("исчезла", StringComparison.Ordinal) &&
            lines[1].StartsWith("Проверял", StringComparison.OrdinalIgnoreCase))
        {
            var length = lines.Length > 2 && (lines[2].StartsWith("Раз ", StringComparison.Ordinal) ||
                lines[2].StartsWith("Исчезло", StringComparison.Ordinal) || lines[2].StartsWith("Письмо исчезло", StringComparison.Ordinal) ||
                lines[2].Contains("выбрал лучшее", StringComparison.Ordinal)) ? 3 : 2;
            miss = Resolve(string.Join(" ", lines.Take(length)));
            lines = lines.Skip(length).ToArray();
        }
        var rows = lines.Where(l => l.StartsWith('•')).ToArray();
        var choices = (rows.Length > 0 ? rows : lines).Select((line, i) =>
        {
            if (rows.Length == 0 && claimedLetter is not null && line.Contains("вот эт", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < lines.Length && lines[i + 1].StartsWith("Проверял", StringComparison.OrdinalIgnoreCase))
                return Resolve(line + " " + lines[i + 1]);
            return Resolve(line);
        }).ToArray();
        var linked = choices.Where(f => f.Cards.Any(c => c.RevealRound.HasValue)).ToArray();
        var current = linked.Where(f => f.Cards.Any(c => c.RevealRound == round)).ToArray();
        if (linked.Length == 0 && miss is not null) return miss with { OwnMiss = miss.Line, OwnMissCards = miss.Cards.Select(c => c.Id).ToArray() };
        if (linked.Length == 0 && rows.Length == 0) return choices.FirstOrDefault() ?? new(draft, []);
        var pool = current.Length > 0 && !(finalOverview && rows.Length > 0) ? current : linked.Length > 0 ? linked : choices;
        var start = (character + Math.Max(1, round) - 1) % pool.Length;
        // Prefer the complete argument over an isolated report about one's own
        // letter. Retain the individual edges for the model and its validator.
        var combined = pool.Where(f => f.Readings.Count > 1).SelectMany(f => f.Readings).ToHashSet();
        var selected = pool.Skip(start).Concat(pool.Take(start))
            .Where(f => f.Readings.Count != 1 || !combined.Contains(f.Readings[0])).GroupBy(f =>
            f.Cards.FirstOrDefault(c => c.RevealRound.HasValue)?.Id)
            .Select(g => g.OrderByDescending(f => f.Cards.Any(c => !c.ReportedLetter && c.RevealRound is null)).First())
            .Take(4).ToList();
        var challenge = lines.FirstOrDefault(l => l.Contains("Против этой карты высказались:", StringComparison.Ordinal));
        if (challenge is not null && selected.All(f => f.Line != challenge)) selected.Add(Resolve(challenge));
        if (miss is not null) selected.Insert(0, miss);
        return new(string.Join("\n", selected.Select(f => f.Line)), selected.SelectMany(f => f.Cards).DistinctBy(c => c.Id).ToArray(), miss?.Line)
            { OwnMissCards = miss?.Cards.Select(c => c.Id).ToArray() ?? [], Readings = selected.SelectMany(f => f.Readings).Distinct().ToArray() };
    }

    // Keep the planner's reasons, missed checks and objections verbatim. Give only a
    // resolved, directed reading a character's delivery, even if the model is unavailable.
    public static string RenderPlan(SummonedBot bot, Focus focus, IReadOnlyDictionary<string, string> names, int round, bool answering = false)
    {
        var lines = focus.Line.Split('\n');
        var spokenPairs = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var original = lines[i];
            lines[i] = SpeechText.CardRef().Replace(original, m =>
            {
                var card = focus.Cards.FirstOrDefault(c => c.Reference.Equals(m.Value, StringComparison.OrdinalIgnoreCase));
                if (card is null || !names.TryGetValue(card.Id, out var name)) return m.Value;
                return card.ReportedLetter && card.RevealRound is null ? $"карту «{name}»" : name;
            });
            var clause = lines[i].TrimStart('•', ' ');
            var arrow = original.IndexOf(" → ", StringComparison.Ordinal);
            if (arrow > 0)
            {
                var sources = SpeechText.CardRef().Matches(original[..arrow]).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var together = focus.Readings.Where(p => focus.Cards.Any(c => c.Id == p.Letter && sources.Contains(c.Reference)) &&
                    focus.Cards.Any(c => c.Id == p.Target && original[(arrow + 3)..].StartsWith(c.Reference + ":", StringComparison.OrdinalIgnoreCase))).ToList();
                if (together.Count > 1)
                {
                    var letters = together.Select(p => $"«{names[p.Letter]}»").ToList();
                    var targetName = names[together[0].Target];
                    var why = original[(original.IndexOf(':', arrow) + 1)..].Trim();
                    var subjects = string.Join(", ", letters.SkipLast(1)) + " и " + letters[^1];
                    var intro = spokenPairs++ == 0 ? "Если взять вместе" : "А если объединить";
                    lines[i] = $"{intro} {subjects}, я за карту «{targetName}». " +
                        $"Вот что их связывает — {why.Replace("по цвету: ", "").Replace("по смыслу: ", "")}";
                    continue;
                }
            }
            foreach (var pair in focus.Readings)
            {
                var letter = names[pair.Letter];
                var target = names[pair.Target];
                string[] leads = [$"Письмо «{letter}» подсказывает «{target}»", $"{target} — на эту карту указывает {letter}",
                    $"{target} — {letter}", $"{letter} → {target}", $"{letter} указывает на {target}"];
                var lead = leads.FirstOrDefault(s => clause.StartsWith(s, StringComparison.OrdinalIgnoreCase) &&
                    (s.Length == clause.Length || clause[s.Length] is ':' or '.'));
                if (lead is null) continue;
                var reason = clause[lead.Length..].TrimStart(':', '.', ' ');
                var delivery = bot.EvidenceLines[(round + spokenPairs++) % bot.EvidenceLines.Count];
                lines[i] = string.Format(delivery, $"«{letter}»", $"«{target}»") + ".";
                // An unsolicited, simple thematic match can speak for itself. Preserve
                // qualifications, artwork, negative checks and every requested reason.
                if (reason.Length > 0 && (answering || !SpeechWords.IsSimpleMeaning(reason) || (focus.Readings.Count == 1 && (round + bot.Number + spokenPairs) % 2 == 0)))
                    lines[i] += " " + char.ToUpperInvariant(reason[0]) + reason[1..];
                break;
            }
        }
        return SpeechWords.SpokenLabels(string.Join("\n", lines), bot.ReasonLead);
    }

    // A public attachment marked «улика» may accompany the entire ballot. Only
    // targets explicitly pointing back to its index belong to its explanation.
    public static Focus WithAttachedClue(Focus focus, IReadOnlyList<BoardRowView> board, IReadOnlyList<HintGroupView> hints,
        IReadOnlyList<string> cards, IReadOnlyList<string> notes)
    {
        if (focus.Cards.Any(c => c.RevealRound.HasValue || c.ReportedLetter)) return focus;
        var sources = cards.Where((_, i) => notes.ElementAtOrDefault(i) == "улика").ToHashSet();
        if (sources.Count == 0) return focus;
        var readings = new List<Reading>();
        var refs = new List<ReferencedCard>();
        var lines = new List<string> { focus.Line };
        foreach (var opinion in TableReasoning.Read(Guid.Empty, cards, notes, board.SelectMany(r => r.Cards).ToHashSet()))
        {
            if (opinion.SourceCard is not { } source || !sources.Contains(source) || opinion.Strength <= 0 ||
                hints.FirstOrDefault(h => h.Cards.Contains(source)) is not { } group) continue;
            var target = opinion.CardId;
            if (focus.Cards.Count > 0 && !focus.Cards.Any(c => c.Id == target)) continue;
            var row = board.First(r => r.Cards.Contains(target));
            var letter = new ReferencedCard(source, BotDiscussion.HintRef(group.Round, group.Cards.ToList().IndexOf(source) + 1), group.Round);
            var choice = new ReferencedCard(target, BotDiscussion.CardRef(row, row.Cards.ToList().IndexOf(target)), null);
            readings.Add(new(source, target));
            refs.Add(letter);
            refs.Add(choice);
            lines.Add($"{letter.Reference} указывает на {choice.Reference}.");
        }
        return readings.Count == 0 ? focus : new(string.Join(" ", lines), refs.DistinctBy(c => c.Id).ToArray()) { Readings = readings };
    }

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

    public static bool EchoesTable(string line, IEnumerable<string> heard) => EchoedPhrase(line, heard) != null;

    internal static string? EchoedPhrase(string line, IEnumerable<string> heard)
    {
        static string[] Tokens(string text) => Words().Matches(text.ToLowerInvariant()).Select(m => m.Value).ToArray();
        var spoken = Tokens(line);
        if (spoken.Length < 6) return null;
        // A speaker can independently repeat two card names. A whole clause copied
        // from the table remains a quotation even after adding a lead-in or punctuation.
        var length = Math.Min(8, spoken.Length);
        var phrases = Enumerable.Range(0, spoken.Length - length + 1)
            .Select(i => string.Join(" ", spoken, i, length)).ToHashSet(StringComparer.Ordinal);
        foreach (var statement in heard)
        {
            var words = Tokens(statement);
            for (var i = 0; i + length <= words.Length; i++)
                if (phrases.TryGetValue(string.Join(" ", words, i, length), out var phrase)) return phrase;
        }
        return null;
    }

    public static bool CopiesClueOpening(string line, string point, IReadOnlyList<string> ownHistory)
    {
        var start = OpeningWords(line);
        if (start.Length == 3 && ownHistory.Any(earlier => start.SequenceEqual(OpeningWords(earlier))))
            return true;
        // An introductory verb is a delivery choice, even when the words following
        // it change. Names of cards and people remain available on consecutive turns.
        if (start.Length > 0 && SpeechOpeners.Contains(start[0]) &&
            ownHistory.TakeLast(2).Any(earlier => OpeningWords(earlier).FirstOrDefault() == start[0]))
            return true;
        // A single card name is a natural opening. A multi-word annotation is wording for the report.
        return ClueLabel().Matches(point).Select(m => OpeningWords(m.Groups[1].Value))
            .Any(label => label.Length >= 2 && start.Take(label.Length).SequenceEqual(label));
    }

    private static readonly HashSet<string> SpeechOpeners = [
        "позвольте", "позволь", "разрешите", "осмелюсь", "признаюсь", "предлагаю", "полагаю",
        "вспоминаю", "вспомнилось", "помню", "замечу", "представьте", "смотрите", "слушайте",
        "знаете", "погодите", "скажу", "думаю", "кажется", "пожалуй"
    ];

    public static bool MentionsOutsideAddress(string text, string name)
    {
        // A vocative invites a player to listen. Claims inside the invitation still go to review.
        var rest = Regex.Replace(text, @"(^|[.!?…]\s*)" + Regex.Escape(name) + @"\s*,", "$1", RegexOptions.IgnoreCase);
        return Mentions(rest, name);
    }

    private static bool Mentions(string text, string name)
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
    public static bool HasSource(string? response, IReadOnlyList<(string Speaker, string Words)> testimony, bool ownTurn = false, IEnumerable<string>? cardNames = null) =>
        HasSource(response, testimony, ownTurn, out _, out _, cardNames);

    internal static bool HasSource(string? response, IReadOnlyList<(string Speaker, string Words)> testimony, bool ownTurn, out string? citedWords, out string? citedSpeaker,
        IEnumerable<string>? cardNames, string? parsedLine = null)
    {
        citedWords = null;
        citedSpeaker = null;
        if (string.IsNullOrWhiteSpace(response)) return false;
        var payload = Unwrap(response);
        var line = parsedLine ?? FromModel(payload);
        if (string.IsNullOrWhiteSpace(line)) return false;
        var plain = SpeechCues.Plain(line);
        var agreement = NamedAgreement().Match(plain);
        var addressee = agreement.Success ? agreement.Groups["name"].Value : null;
        var needsSource = addressee is not null || AttributedStatement().IsMatch(plain);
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
            if (addressee is not null && !string.Equals(addressee, speaker, StringComparison.OrdinalIgnoreCase)) return false;
            if (speaker.Length == 0) return quote.Length == 0 && !needsSource;
            // Line wrapping and non-breaking spaces are presentation only. Keep the
            // order, words and punctuation intact, including questions and negation.
            static string FoldSpaces(string s) => string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (ownTurn || quote.Length == 0 || !testimony.Any(t => t.Speaker == speaker &&
                FoldSpaces(t.Words).Contains(FoldSpaces(quote), StringComparison.OrdinalIgnoreCase))) return false;
            if (addressee is not null && cardNames is not null && cardNames.Any(card =>
                SpeechCues.NamesCard(agreement.Groups["claim"].Value, card) && !SpeechCues.NamesCard(quote, card))) return false;
            citedWords = quote;
            citedSpeaker = speaker;
            return true;
        }
        catch (JsonException) { return false; }
    }

    [GeneratedRegex(@"(?:^|[.!?…,]\s*)(?<name>[\p{L}\p{N}_-]+(?: [\p{L}\p{N}_-]+){0,2})\s*[,—]\s*(?:ты\s+прав(?:а)?|вы\s+правы|я\s+(?:с\s+тобой|с\s+вами)\s+соглас(?:ен|на))\b(?<claim>[^.!?…]*)", RegexOptions.IgnoreCase)]
    private static partial Regex NamedAgreement();

    public const string ReportSeparator = "\n\nРазбор карт:\n";

    public static string HeardWords(Guid? author, string? text) =>
        (ForDisplay(author, text) ?? "").Split(ReportSeparator, 2, StringSplitOptions.None)[0];

    // Older turns sometimes contain the model's copy of a history entry followed by the game's report.
    public static string? ForDisplay(Guid? author, string? text)
    {
        if (author is not Guid id || SummonedBot.Find(id) is null || text?.TrimStart().StartsWith('{') != true) return text;
        var (line, tail) = ReadEnvelope(text);
        return line is null ? text : string.IsNullOrWhiteSpace(tail) ? line : line + ReportSeparator + tail.TrimStart();
    }

    public static string? FromModel(string? response, Func<string, string?>? cardName = null)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        var line = Unwrap(response);
        if (line.StartsWith('{'))
        {
            var (decoded, tail) = ReadEnvelope(line);
            if (string.IsNullOrWhiteSpace(decoded) || !string.IsNullOrWhiteSpace(tail)) return null;
            line = decoded;
        }
        line = SpeechCardIds.Render(SilentPauses(line), cardName ?? (_ => null));
        return SpeechCues.Plain(line).IndexOfAny(['{','}','[',']','`']) >= 0 ? null : line.Trim();
    }

    // A standalone stage direction is silent. Keep ordinary remarks like «Пауза в споре помогла».
    [GeneratedRegex(@"(?:[. …]*[ \t]*(?:\[(?:короткая |долгая )?пауза\]|\((?:короткая |долгая )?пауза\)|\*(?:короткая |долгая )?пауза\*)[.…]*|(?:^|(?<=[!?»”""])|[.…]+)[ \t]*(?:короткая |долгая )?пауза(?:[.…]+|$))", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex StagePause();

    public static string SilentPauses(string line) => StagePause().Replace(line, m => m.Index == 0 ? "" : "…").Trim();

    [GeneratedRegex(@"(?<![\p{L}\d])ряд(?:у|а|е)?\s+\d+\b", RegexOptions.IgnoreCase)]
    public static partial Regex NumberedRow();

    [GeneratedRegex(@"\s*(?:\(ряд\s+\d+,\s*карта\s+\d+\)|[—–]\s*ряд\s+\d+,\s*карта\s+\d+\b)", RegexOptions.IgnoreCase)]
    private static partial Regex AddressAfterName();

    // Models sometimes append coordinates to a correctly named ghost clue. Only the
    // public card name is evidence. A bare address still needs a fresh, grounded answer.
    public static string OmitAddressesAfterNames(string line, IEnumerable<string> names) =>
        AddressAfterName().Replace(line, match => names.Any(name =>
            SpeechCues.EndsWithCard(SpeechCues.Plain(line[..match.Index]), name)) ? "" : match.Value);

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
