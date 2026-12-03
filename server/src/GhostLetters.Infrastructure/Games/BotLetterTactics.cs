using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Bots;

namespace GhostLetters.Infrastructure.Games;

public static class BotLetterTactics
{
    // Estimated chance that the table remembers a conflicting public ownership claim.
    // Only an exposed teammate (or the bot itself) costs the killer team credibility.
    public static double Exposure(PlayerView view, BotMind mind, string card)
    {
        var claims = mind.ClaimList.Concat(view.Table?.Claims.Select(c => new ClaimedLetter(c.Author, c.Card, c.Round)) ?? []);
        return claims.Where(c => c.Card == card && c.Round <= view.Round &&
                (c.Round != view.Round || c.Author != view.Me?.Id) &&
                (c.Author == view.Me?.Id || view.Players.Any(p => p.Id == c.Author && p.KnownRole?.IsKillerTeam() == true)))
            .Select(c => Math.Exp(-Math.Max(0, view.Round - c.Round - 1) / (1 + 3 * mind.Personality.Memory)))
            .DefaultIfEmpty(0).Max();
    }
    public const string WaitLine = "Сначала послушаю, кто какое письмо отправлял. Своё пока не называю.";
    private const string PassLine = "По своему письму больше ничего не добавлю.";

    private static bool IsClaim(DiscussionLine message, int index) =>
        (message.Notes is { } notes && index < notes.Count && notes[index].StartsWith("кидал", StringComparison.OrdinalIgnoreCase)) ||
        (index == 0 && new[] { "Я отправлял вот эту", "Я кидал эту", "Кидал эту", "Моё письмо — вот это", "Это моё письмо" }
            .Any(prefix => message.Text.TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

    public static bool Pending(Guid bot, IReadOnlyList<DiscussionLine> messages)
    {
        var wait = messages.LastOrDefault(m => m.Author == bot && m.Text == WaitLine);
        return wait is not null && !messages.Any(m => m.Author == bot && m.At > wait.At &&
            (m.Text == PassLine || m.Notes?.Any(n => n.StartsWith("кидал", StringComparison.Ordinal)) == true));
    }

    public static (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Compose(
        CardTags tags, PlayerView view, BotMind mind, IReadOnlyList<DiscussionLine> messages, Random rng, DateTimeOffset? now = null)
    {
        if (view.Me is not { Role: not Role.Ghost } me) return null;
        var own = messages.Where(m => m.Author == me.Id).ToList();
        var letter = me.Letters.LastOrDefault(l => l.Round == view.Round);
        var claims = messages.SelectMany(m => m.Cards.Select((c, i) => (Message: m, Card: c, Index: i)))
            .Where(x => IsClaim(x.Message, x.Index)).ToList();
        // Моё письмо назвал своим кто-то другой — это ложь наверняка: говорю об этом сразу и прямо.
        // Чёрный не разоблачает (ему выгоднее молчать, а «вор» может быть своим).
        if (!me.Role.IsKillerTeam() && letter is not null &&
            claims.LastOrDefault(c => c.Card == letter.CardId && c.Message.Author != me.Id) is { Message: not null } stolen &&
            !own.Any(m => m.At > stolen.Message.At && m.Cards.Contains(letter.CardId)))
        {
            var thief = BotNames.Bare(mind.Names.GetValueOrDefault(stolen.Message.Author, "Игрок"));
            return ($"{thief}, ты назвал моё письмо своим — вот эту карту кидал я. Значит, ты врёшь. Подозреваю, что {thief} из чёрных.",
                [letter.CardId], ["кидал эту"]);
        }
        var remaining = view.Players.Where(p => !p.IsGhost && p.Id != me.Id && !p.HasActed && !messages.Any(m => m.Author == p.Id)).ToList();
        var waited = own.FirstOrDefault(m => m.Text == WaitLine);
        if (waited is not null && Pending(me.Id, own) && letter is not null)
        {
            var thief = claims.LastOrDefault(c => c.Card == letter.CardId && c.Message.Author != me.Id);
            if (me.Role.IsKillerTeam() && (Exposure(view, mind, letter.CardId) > rng.NextDouble() ||
                view.Players.Any(p => p.Id == thief.Message?.Author && p.KnownRole?.IsKillerTeam() == true)))
                return (PassLine, [], []);
            if (thief.Message is not null)
                return ($"{mind.Names.GetValueOrDefault(thief.Message.Author, "Игрок")}, ты назвал моё письмо своим. Я отправлял вот эту карту. Подозреваю, что {mind.Names.GetValueOrDefault(thief.Message.Author, "Игрок")} из чёрных.", [letter.CardId], ["кидал эту"]);
            if ((now ?? messages.LastOrDefault()?.At ?? waited.At) - waited.At >= TimeSpan.FromSeconds(45) || remaining.Count == 0 || messages.Count(m => m.At > waited.At && m.Author != me.Id) >= view.Players.Count - 2)
            {
                const string reclaim = "Проверил заявления: никто не назвал мою карту. Это письмо отправлял я.";
                return ExplainClaim(tags, view, mind, [letter.CardId], reclaim, bluff: false)
                    ?? (reclaim + " Явной связи с полем не вижу.", [letter.CardId], ["кидал эту"]);
            }
            return null;
        }
        if (own.Count > 0) return null;
        var p = mind.Personality;
        var cunning = (p.Memory + p.Compromise) / 2;
        var suspectedLast = remaining.LastOrDefault();
        var suspicious = suspectedLast is not null && mind.AccusationList.Any(a => a.Target == suspectedLast.Id && a.Strength > .3);
        if (view.Discussion == DiscussionMode.FreeChat && letter?.Revealed == true && p.Risk > .6 && cunning > .6 &&
            (suspicious || me.Role.IsKillerTeam()) && !claims.Any(c => c.Card == letter.CardId) &&
            (!me.Role.IsKillerTeam() || rng.NextDouble() >= Exposure(view, mind, letter.CardId)))
            return (WaitLine, [], []);
        var late = remaining.Count == 0 || remaining.All(p => p.KnownRole?.IsKillerTeam() == true);
        if (!me.Role.IsKillerTeam() || (!late && p.Risk < .8) || rng.NextDouble() >= (late ? .25 + .65 * p.Risk : .4 * p.Risk)) return null;
        var unclaimed = view.Hints.Where(h => h.Round == view.Round).SelectMany(h => h.Cards)
            .Where(c => c != letter?.CardId && !claims.Any(x => x.Card == c) && view.Table?.Claims.Any(x => x.Card == c) != true &&
                rng.NextDouble() >= Exposure(view, mind, c)).ToList();
        return ExplainClaim(tags, view, mind, unclaimed, "Я отправлял вот эту — она открылась.", bluff: true);
    }

    private static (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? ExplainClaim(
        CardTags tags, PlayerView view, BotMind mind, IReadOnlyList<string> candidates, string claim, bool bluff)
    {
        var reading = tags.AtBoard(view.Board, mind.Personality);
        // Risk changes the willingness to lie, but the table must still be able
        // to see why the Ghost would have revealed the claimed letter.
        var minimum = GhostCluePolicy.PlausibleMatch(bluff ? 0 : mind.Personality.Risk);
        var links = from hint in candidates
                    from row in view.Board
                    from column in Enumerable.Range(0, row.Cards.Count)
                    let target = row.Cards[column]
                    where target != hint
                    let score = bluff ? reading.BluffSupport(hint, target) : reading.Similarity(hint, target)
                    where score >= minimum
                    orderby score descending
                    select (Hint: hint, Target: target, Row: row, Column: column);
        foreach (var link in links)
        {
            var reason = reading.Explain(link.Hint, link.Target, bluff);
            if (reason == "явной связи не вижу") continue;
            var place = BotDiscussion.CardRef(link.Row, link.Column);
            return ($"{claim}\nПроверял: {place} — {reason}.",
                [link.Hint, link.Target], ["кидал эту", "проверял эту:0"]);
        }
        return null;
    }
}
