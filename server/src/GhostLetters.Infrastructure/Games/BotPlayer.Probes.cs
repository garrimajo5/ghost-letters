using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Bots;

namespace GhostLetters.Infrastructure.Games;

public static partial class BotPlayer
{
    internal static IReadOnlyList<SendLetter> ProbeOptions(PlayerView view, CardTags tags, BotMind mind, int count) =>
        view.Me is { } me ? new Brain(view, me, new Random(0), tags, mind).Probes(count) : [];

    private sealed partial class Brain
    {
        // The model must choose from the same useful checks as the planner. Never consult
        // another player's hand, unannounced letters or the solution to coordinate a team.
        public IReadOnlyList<SendLetter> Probes(int count)
        {
            if (count is not (1 or 2) || me.Hand.Count < count || view.Board.Count == 0) return [];
            var context = ReadingBefore(view.Round);
            var rows = view.Board.Select(r => r.Cards).ToArray();
            var cards = rows.SelectMany(r => r).ToArray();
            if (cards.Length == 0) return [];
            // Evidence already discounts unreliable reports and letters overshadowed by
            // a better clue. Do not feed those same observations to the model twice.
            var prior = TableModel.Uniform(rows, context.Match, 4 + 8 * P.Strictness)
                .WithVoices(rows.Select(r => r.Select(Evidence).ToArray()).ToArray(), Beta)
                .WithClarity(BotTuning.Current.LetterClarity);
            var tested = new Dictionary<string, double>();
            void Remember(string source, int round, double trust)
            {
                var previous = ReadingBefore(round);
                foreach (var target in cards)
                {
                    if (!GhostCluePolicy.WouldReveal(previous.Match(source, target), previous.Top(source))) continue;
                    if (previous.Diversion(source, target) is not null) continue;
                    var weight = trust * OutshoneFactor(source, round, target);
                    tested[target] = Math.Max(tested.GetValueOrDefault(target), weight);
                }
            }
            foreach (var letter in me.Letters.Where(l => l.Revealed == false)) Remember(letter.CardId, letter.Round, 1);
            foreach (var report in ReportedMisses())
                Remember(report.Card, report.Round, Math.Clamp(BotTuning.Current.OthersVanished * Trust(report.Author), 0, 1));

            var quality = new Dictionary<string, double>();
            var questions = new Dictionary<string, (string Targets, CardTags.LinkKind Kind)>();
            foreach (var letter in me.Hand)
            {
                var top = context.Top(letter);
                if (top < RevealFallback) continue;
                var targets = cards.Where(c => c != letter && (context.Match(letter, c) == top ||
                    GhostCluePolicy.WouldReveal(context.Match(letter, c), top))).ToArray();
                if (targets.Length == 0) continue;
                // A fresh check can cover several plausible cards. A previous miss matters
                // less if independent evidence has since made that card a live hypothesis.
                var fresh = targets.Average(c => 1 - tested.GetValueOrDefault(c) * (1 - prior.P(c)));
                var kind = targets.Max(c => _reading.Kind(letter, c));
                questions[letter] = (string.Join("|", targets), kind);
                var clarity = targets.Average(c => context.Diversion(letter, c) is null ? 1 : .45);
                quality[letter] = Math.Min(1, top / .25) * (.2 + .8 * fresh) * clarity * (kind == CardTags.LinkKind.Meaning ? 1 : .65);
            }
            if (quality.Count == 0) return [];

            // For a pair, value the second letter after either possible response to the
            // first. Two copies of the same question rarely buy a second answer.
            var plans = new List<(SendLetter Move, double Score)>();
            foreach (var (first, weight) in quality)
            {
                var score = weight * prior.InfoGain(first);
                if (count == 1) plans.Add((new([first]), score));
                else
                {
                    var open = prior.With(first, true);
                    var closed = prior.With(first, false);
                    var chance = prior.RevealChance(first);
                    foreach (var second in me.Hand.Where(h => h != first))
                    {
                        if (!quality.TryGetValue(second, out var other) && quality.Count > 1) continue;
                        var gain = chance * open.InfoGain(second) + (1 - chance) * closed.InfoGain(second);
                        plans.Add((new([first, second]), score + other * gain));
                    }
                }
            }
            // If two letters test the same hypothesis, prefer meaning to detail,
            // silhouette and colour. Split seats across questions, not synonyms.
            if (count == 1)
                plans = plans.GroupBy(p => questions[p.Move.CardIds[0]].Targets)
                    .Select(g => g.OrderByDescending(p => questions[p.Move.CardIds[0]].Kind)
                        .ThenByDescending(p => p.Score).First()).ToList();
            var ranked = plans.OrderByDescending(p => p.Score)
                .DistinctBy(p => string.Join("|", p.Move.CardIds.Order(StringComparer.Ordinal))).ToList();
            if (ranked.Count == 0) return [];
            var close = ranked.Where(p => p.Score >= .85 * ranked[0].Score)
                .OrderBy(p => questions[p.Move.CardIds[0]].Targets, StringComparer.Ordinal)
                .Select(p => p.Move).ToList();
            if (close.Count < 2) return close;
            var seat = view.Players.Where(p => !p.IsGhost).OrderBy(p => p.Seat).Select(p => p.Id).ToList().IndexOf(me.Id);
            var start = (Math.Max(0, seat) + view.Round) % close.Count;
            return [.. close.Skip(start), .. close.Take(start)];
        }
    }
}
