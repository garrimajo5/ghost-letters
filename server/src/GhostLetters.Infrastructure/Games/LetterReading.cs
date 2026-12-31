using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Bots;

namespace GhostLetters.Infrastructure.Games;

/// <summary>What the table could already tell before a letter arrived, using only public reveals.</summary>
internal sealed class LetterReading
{
    private readonly Dictionary<string, double> _attention = new();
    private readonly Dictionary<string, bool> _pointsToOpenRow = new();
    private readonly Dictionary<string, double> _tops = new();
    private readonly Dictionary<(string, string), string?> _diversions = new();
    private readonly HashSet<string> _open = new();
    private readonly string[] _cards;
    private readonly IReadOnlyList<BoardRowView> _rows;
    private readonly Dictionary<string, HashSet<string>> _targets = new();
    private readonly Func<string, string, double> _similarity;

    public LetterReading(PlayerView view, Func<string, string, double> similarity, int beforeRound)
    {
        _similarity = similarity;
        _rows = view.Board;
        var rows = view.Board.Select(r => (IReadOnlyList<string>)r.Cards).ToArray();
        _cards = rows.SelectMany(r => r).ToArray();
        var table = TableModel.Uniform(rows, similarity);
        foreach (var group in view.Hints.Where(h => h.Round < beforeRound).OrderBy(h => h.Round))
            foreach (var hint in group.Cards) table = table.With(hint, true);
        for (var r = 0; r < rows.Length; r++)
        {
            if (rows[r].Count < 2) continue;
            var best = table.Best(r);
            if (table.P(r, best) <= .55) _open.UnionWith(rows[r]);
            var settled = Math.Clamp((table.P(r, best) - .55) / .4, 0, 1);
            for (var c = 0; c < rows[r].Count; c++)
                _attention[rows[r][c]] = 1 - settled * (c == best ? .35 : .8);
        }
    }

    public double Match(string letter, string card)
    {
        var score = _similarity(letter, card);
        var attention = _attention.GetValueOrDefault(card, 1);
        if (attention == 1) return score;
        // A closed row is a lesser distraction for another row. It does not turn an
        // ambiguous clue within that very row into a clear confirmation.
        if (!_pointsToOpenRow.TryGetValue(letter, out var elsewhere))
            _pointsToOpenRow[letter] = elsewhere = _rows.Any(row => row.Cards.All(c => _attention.GetValueOrDefault(c, 1) == 1)
                && row.Cards.Any(c => c != letter && _similarity(letter, c) >= .12));
        return elsewhere ? score * attention : score;
    }

    public double StrongestAlternative(string letter, string target) =>
        _cards.Where(c => c != letter && c != target).Select(c => Match(letter, c)).DefaultIfEmpty().Max();

    // A public reveal may send everyone to another unresolved row. Several targets
    // within the same row are still a useful group check.
    public string? Diversion(string letter, string target)
    {
        if (_diversions.TryGetValue((letter, target), out var cached)) return cached;
        var cut = Math.Max(.15, .8 * Match(letter, target));
        return _diversions[(letter, target)] = _rows.Where(r => !r.Cards.Contains(target))
            .SelectMany(r => r.Cards).Where(c => c != letter && _open.Contains(c) && Match(letter, c) >= cut)
            .OrderByDescending(c => Match(letter, c)).FirstOrDefault();
    }

    public string? BetterReveal(string letter, string target, IEnumerable<string> shown)
    {
        var mine = _similarity(letter, target);
        if (mine <= 0) return null;
        return shown.Where(h => h != letter).Select(h => (Card: h, Score: _similarity(h, target)))
            .Where(x => x.Score >= mine || x.Score >= Math.Max(.12, .55 * mine) &&
                Diversion(letter, target) is not null && Diversion(x.Card, target) is null && x.Score >= .9 * Top(x.Card))
            .OrderByDescending(x => x.Score).Select(x => x.Card).FirstOrDefault();
    }

    public double Top(string letter)
    {
        if (!_tops.TryGetValue(letter, out var top))
            _tops[letter] = top = _cards.Where(c => c != letter).Select(c => Match(letter, c)).DefaultIfEmpty().Max();
        return top;
    }

    // Several similar clues can be an intentional count of different rows. Only infer
    // this when the same group of credible candidates is actually present on the board.
    public IReadOnlySet<string> Targets(string hint)
    {
        if (_targets.TryGetValue(hint, out var cached)) return cached;
        var cut = Math.Max(.14, .78 * Top(hint));
        return _targets[hint] = _cards.Where(c => c != hint && Match(hint, c) >= cut).ToHashSet();
    }

    public bool SameTheme(string a, string b)
    {
        var first = Targets(a);
        var second = Targets(b);
        var common = second.Count(first.Contains);
        return common >= 2 && common >= .7 * Math.Max(first.Count, second.Count);
    }

    public double ThemeGain(IReadOnlyList<int> truth, string letter, IEnumerable<string> shown)
    {
        var targets = Targets(letter);
        if (targets.Count < 2) return 0;
        var rows = _rows.Select((row, r) => (Match: targets.Contains(row.Cards[truth[r]]),
            Possible: row.Cards.Any(targets.Contains))).ToArray();
        var correct = rows.Count(x => x.Match);
        if (correct == 0) return 0;
        var repeats = shown.Distinct().Count(h => SameTheme(letter, h));
        if (repeats < correct) return .16;
        return rows.Count(x => x.Possible) > correct ? -.55 : 0;
    }
}
