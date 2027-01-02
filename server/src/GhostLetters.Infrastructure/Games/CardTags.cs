using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Games;

/// <summary>
/// Что нарисовано на картах: несколько тегов на карту (предмет, цвет, материал, тема) из tags.json рядом с cards.json.
/// Ботам этого хватает, чтобы «видеть» сходство писем и улик, не подглядывая в чужие роли.
/// </summary>
public sealed class CardTags
{
    public sealed record Detail(string Tag, double Weight, string Label, string? DepictedPart = null);
    private IReadOnlyDictionary<string, List<Detail>> _details = new Dictionary<string, List<Detail>>();
    private IReadOnlyDictionary<string, IReadOnlyList<Detail>> _meanings = new Dictionary<string, IReadOnlyList<Detail>>();
    private IReadOnlyDictionary<string, Dictionary<string, double>> _meaningWeights = new Dictionary<string, Dictionary<string, double>>();
    private IReadOnlySet<string> _graded = new HashSet<string>();
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _names = new Dictionary<string, IReadOnlyList<string>>();
    public static readonly CardTags Empty = new(new Dictionary<string, HashSet<string>>());

    private readonly IReadOnlyDictionary<string, HashSet<string>> _tags;

    // Shared verbs are slightly weaker evidence than the same subject or theme.
    // These are the action tags in the reviewed card vocabulary (retag_cards.py).
    private const double SharedActionWeight = .90;
    private static readonly HashSet<string> Actions = [
        "aim", "apply", "attach", "balance", "blow", "build", "burn", "carry", "carve", "catch", "clean", "climb",
        "cook", "cool", "count", "crawl", "cut", "decorate", "dig", "display", "draw", "drill", "drink", "eat",
        "enter", "explore", "float", "fly", "follow", "grind", "grow", "heal", "hear", "heat", "hit",
        "hold-in-hand", "ignite", "illuminate", "infect", "inhale", "iron-clothes", "jump", "kiss", "knit",
        "lie-on", "lift", "light", "lock", "look-at", "look-through", "make", "make-music", "measure", "melt",
        "move", "multiply", "open-close", "orbit", "pay", "place-on", "play", "pour", "print", "protect", "pull",
        "push", "read", "record", "reflect", "rescue", "rest", "ride", "ring", "rock", "roll", "rotate", "run",
        "scratch", "sew", "shoot", "sing", "sit-on", "slide", "smell", "speak", "spin", "spray", "stab", "store",
        "swim", "swing", "think", "throw", "tie", "touch", "twist", "use", "walk", "wash", "wear", "write"
    ];

    private readonly Dictionary<string, double> _specificity;

    public CardTags(IReadOnlyDictionary<string, HashSet<string>> tags)
    {
        _tags = Trusted(tags);
        // Smoothed inverse document frequency. A common property carries less evidence
        // than a shared subject or purpose; rare annotations retain their original weight.
        _specificity = _tags.Values.SelectMany(ts => ts).Where(t => Group(t) == 0)
            .GroupBy(t => t).ToDictionary(g => g.Key,
                g => (Actions.Contains(g.Key) ? SharedActionWeight : 1) *
                    Math.Min(1, Math.Log((tags.Count + 32.0) / (g.Count() + 1)) / Math.Log(8)));
    }

    /// <summary>
    /// Форма из нарезки угадана по контуру картинки и часто мимо: «острые выступы» у кнута и шампуня, «по диагонали»
    /// у всего, что лежит наискось. Человек так не связывает карты. Ориентацию и «компактность» не считаем формой вовсе,
    /// «острое» — только у того, что и по смыслу острое.
    /// </summary>
    private static IReadOnlyDictionary<string, HashSet<string>> Trusted(IReadOnlyDictionary<string, HashSet<string>> tags)
    {
        if (!tags.Values.Any(t => t.Any(Untrusted))) return tags;
        return tags.ToDictionary(e => e.Key, e => e.Value.Any(Untrusted)
            ? e.Value.Where(t => !Untrusted(t) || (t == "shape-spiky" && e.Value.Overlaps(SharpThings))).ToHashSet()
            : e.Value);
    }

    private static bool Untrusted(string tag) => tag is "shape-diagonal" or "shape-compact" or "shape-spiky";

    private static readonly HashSet<string> SharpThings = ["sharp", "cactus", "thorn", "spike", "star", "starfish"];

    public int Count => _tags.Count;

    public IReadOnlyCollection<string> Of(string cardId) => _tags.TryGetValue(cardId, out var t) ? t : [];

    /// <summary>Как карту называют вслух (names.json, правится в картотеке): первое — основное название, дальше синонимы.</summary>
    public IReadOnlyList<string> NamesOf(string cardId) => _names.GetValueOrDefault(cardId) ?? [];

    /// <summary>Карты, у которых есть названия для речи.</summary>
    public IReadOnlyList<string> NamedCards => _names.Keys.ToList();

    /// <summary>
    /// Поиск карт по разметке (кабинет карточек): подстрока в ключе метки, подписи смысла или детали,
    /// словарной подписи признака (FeatureLabels) или названии карты. Без учёта регистра.
    /// </summary>
    public IReadOnlyList<string> SearchByTag(string term)
    {
        var t = term.Trim().ToLowerInvariant();
        if (t.Length == 0) return [];
        bool Has(string? s) => s?.Contains(t, StringComparison.OrdinalIgnoreCase) == true;
        bool TagHit(string tag) => tag.Contains(t, StringComparison.Ordinal) || Has(FeatureLabel(tag));
        return _tags.Keys.Where(card =>
                Of(card).Any(TagHit)
                || (_meanings.GetValueOrDefault(card) ?? []).Any(m => TagHit(m.Tag) || Has(m.Label))
                || (_details.GetValueOrDefault(card) ?? []).Any(d => TagHit(d.Tag) || Has(d.Label))
                || NamesOf(card).Any(Has))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Основное название карты для речи; нет — null.</summary>
    public string? NameOf(string cardId) => NamesOf(cardId).FirstOrDefault();

    /// <summary>Названия карт (names.json): {"orig_0001": ["клетка", "птичья клетка"]}.</summary>
    public CardTags WithNames(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json) ?? [];
        var names = _names.ToDictionary(e => e.Key, e => e.Value);
        foreach (var (card, list) in raw)
        {
            var clean = CleanNames(list);
            if (clean.Count > 0) names[card] = clean;
        }
        return new CardTags(_tags) { _details = _details, _meanings = _meanings, _meaningWeights = _meaningWeights, _graded = _graded, _names = names };
    }

    public static IReadOnlyList<string> CleanNames(IEnumerable<string>? list) =>
        (list ?? []).Select(n => n?.Trim() ?? "").Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public CardAnnotation AnnotationOf(string card) => new(Of(card).Where(t => Group(t) != 0).Order().ToList(),
        _meanings.GetValueOrDefault(card) ?? Of(card).Where(t => Group(t) == 0).Order().Select(t => new Detail(t, 1, t)).ToList(),
        _details.GetValueOrDefault(card) ?? [], NamesOf(card), Visuals(card, "dominant-"), Visuals(card, "shape-"), Visuals(card, "cue-"));

    private Dictionary<string, double>? Visuals(string card, string prefix) => !_graded.Contains(card) ? null :
        Of(card).Where(t => t.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(t => t[prefix.Length..], t => _meaningWeights[card][t]);

    public CardAnnotation ResolveAnnotation(string card, CardAnnotation saved, CardAnnotation? previous = null)
    {
        var result = saved.Names is { Count: > 0 } ? saved : saved with { Names = NamesOf(card) };
        if (result.ColorCues is null && (result.Colors ?? Visuals(card, "dominant-")) is { } paletteForCues)
        {
            var baselineColors = Visuals(card, "dominant-");
            result = result with { ColorCues = baselineColors is not null && baselineColors.Count == paletteForCues.Count &&
                baselineColors.All(c => paletteForCues.GetValueOrDefault(c.Key) == c.Value) ? Visuals(card, "cue-") :
                paletteForCues.ToDictionary(c => c.Key, c => c.Value * paletteForCues.Values.Max()) };
        }
        // Existing editor snapshots have weights and labels but no attribution to a depicted object.
        var known = previous?.Meanings ?? _meanings.GetValueOrDefault(card);
        if (known?.Any(m => m.DepictedPart is not null) == true)
            result = result with { Meanings = saved.Meanings.Select(m => m.DepictedPart is not null ? m :
                m with { DepictedPart = known.FirstOrDefault(k => k.Tag == m.Tag)?.DepictedPart }).ToList() };
        if (result.Colors is not null || previous?.Colors is null && !_graded.Contains(card)) return result;
        // Old editor snapshots saved every field, even when only the title changed.
        // Reuse the reviewed weights for retained primary keys and preserve explicit edits.
        var basis = previous ?? AnnotationOf(card);
        var colors = saved.Tags.Where(t => t.StartsWith("dominant-")).Select(t => t[9..]).Distinct().ToList();
        if (colors.Count == 0 && previous is null) colors = basis.Colors!.Keys.ToList();
        var palette = colors.Take(3).ToDictionary(t => t, t => basis.Colors!.GetValueOrDefault(t, 1));
        var sum = palette.Values.Sum();
        var shapes = saved.Tags.Where(t => Group(t) == 1).Distinct().ToDictionary(t => t[6..], t => basis.Shapes!.GetValueOrDefault(t[6..], 1));
        return result with
        {
            Colors = palette.ToDictionary(v => v.Key, v => v.Value / sum),
            Shapes = shapes.Count > 0 || previous is not null ? shapes : basis.Shapes,
            Meanings = result.Meanings.Select(d => d.Weight == 1 ? basis.Meanings.FirstOrDefault(m => m.Tag == d.Tag) ?? d : d)
                .OrderByDescending(d => d.Weight).ToList()
        };
    }

    private sealed record Reviewed(Dictionary<string, double> Meanings, Dictionary<string, double> Colors,
        Dictionary<string, double> Shapes, Dictionary<string,double>? Details, Dictionary<string, string>? DepictedParts,
        Dictionary<string,double>? Materials, Dictionary<string,double>? ColorCues);

    public CardTags WithReviewedWeights(string json)
    {
        var rows = JsonSerializer.Deserialize<Dictionary<string, Reviewed>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return WithAnnotations(rows.ToDictionary(e => e.Key, e =>
        {
            var a = AnnotationOf(e.Key);
            var features = new Dictionary<string, double>(e.Value.Meanings);
            foreach (var (tag, weight) in e.Value.Materials ?? []) features.TryAdd(tag, weight);
            var meanings = features.OrderByDescending(m => m.Value).Select(m =>
                new Detail(m.Key, m.Value, CatalogLabels.GetValueOrDefault(m.Key) ?? FeatureLabel(m.Key) ?? m.Key,
                    e.Value.DepictedParts?.GetValueOrDefault(m.Key))).ToList();
            // Legacy accent-* details include smoke and background reflections. Only the reviewed palette describes colour.
            var details = a.Details.Where(d => Group(d.Tag) == 0 && !features.ContainsKey(d.Tag))
                .Select(d => d with { Weight = Math.Round(d.Weight * .15, 3) }).Where(d => d.Weight > 0).ToDictionary(d => d.Tag);
            foreach (var (tag, weight) in e.Value.Details ?? [])
                details[tag] = new(tag, weight, CatalogLabels[tag]);
            if (e.Value.ColorCues?.ContainsKey("striped") == true) details.Remove("stripe");
            if (e.Value.ColorCues?.ContainsKey("spotted") == true) details.Remove("dots");
            return new CardAnnotation(a.Tags, meanings, details.Values.OrderByDescending(d => d.Weight).ToList(), a.Names, e.Value.Colors, e.Value.Shapes, e.Value.ColorCues);
        }));
    }

    public CardTags WithAnnotations(IReadOnlyDictionary<string, CardAnnotation> annotations)
    {
        var tags = _tags.ToDictionary(e => e.Key, e => e.Value);
        var details = _details.ToDictionary(e => e.Key, e => e.Value);
        var meanings = _meanings.ToDictionary(e => e.Key, e => e.Value);
        var weights = _meaningWeights.ToDictionary(e => e.Key, e => e.Value);
        var graded = _graded.ToHashSet();
        foreach (var (key, saved) in annotations)
        {
            var value = ResolveAnnotation(key, saved);
            tags[key] = value.Tags.Concat(value.Meanings.Select(m => m.Tag)).ToHashSet();
            details[key] = value.Details.ToList(); meanings[key] = value.Meanings;
            weights[key] = value.Meanings.ToDictionary(m => m.Tag, m => m.Weight);
            if (value.Colors is { } colors && value.Shapes is { } shapes)
            {
                graded.Add(key);
                tags[key].RemoveWhere(t => Group(t) is 1 or 2);
                foreach (var (tag, weight) in colors.Select(c => ("dominant-" + c.Key, c.Value))
                    .Concat(shapes.Select(s => ("shape-" + s.Key, s.Value)))
                    .Concat((value.ColorCues ?? new Dictionary<string,double>()).Select(c => ("cue-" + c.Key, c.Value))))
                {
                    tags[key].Add(tag);
                    weights[key][tag] = weight;
                }
            }
        }
        var names = _names.ToDictionary(e => e.Key, e => e.Value);
        foreach (var (key, value) in annotations)
            if (value.Names is { Count: > 0 } own) names[key] = own;
        return new CardTags(tags) { _details = details, _meanings = meanings, _meaningWeights = weights, _graded = graded, _names = names };
    }

    private double Salience(string card, string tag, double secondary)
    {
        var weight = _meaningWeights.GetValueOrDefault(card)?.GetValueOrDefault(tag, 1) ?? 1;
        if (weight == 1) return 1;
        if (_graded.Contains(card))
            return Group(tag) != 0 ? weight : weight * (weight + (1 - weight) * Math.Clamp(secondary * 2 * BotTuning.Current.AssociationScale, 0, 1));
        return weight >= 1 ? 1 : Math.Clamp(weight * Math.Clamp(secondary, 0, 1) * BotTuning.Current.AssociationScale, 0, 1);
    }

    private IReadOnlyCollection<string> Visible(string card, double secondary) => Of(card).Where(t => Salience(card, t, secondary) > 0).ToList();

    public CardTags WithDetails(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<Detail>>>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        if (raw.Values.SelectMany(v => v).Any(d => string.IsNullOrWhiteSpace(d.Tag) ||
            string.IsNullOrWhiteSpace(d.Label) || !double.IsFinite(d.Weight) || d.Weight <= 0 || d.Weight > 1))
        {
            throw new FormatException("Деталям нужны тег, подпись и вес от 0 до 1.");
        }

        // Some older main tags already describe tiny objects (e.g. the roses on
        // the cage). Once classified as a detail, do not also count them as the
        // main subject: Details=0 must really ignore them.
        var main = _tags.ToDictionary(e => e.Key, e => e.Value
            .Except((raw.GetValueOrDefault(e.Key) ?? []).Select(d => d.Tag)).ToHashSet());
        return new CardTags(main) { _details = raw, _names = _names };
    }

    /// <summary>
    /// Ассоциации по смыслу (associations.json): то, что человек вспоминает при взгляде на карту — тема, обстановка,
    /// жанр. Вес меньше 1: они «вторичные смыслы», насколько бот их видит, решает его характер (SecondaryMeanings).
    /// </summary>
    public CardTags WithAssociations(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<Detail>>>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        var tags = _tags.ToDictionary(e => e.Key, e => e.Value.ToHashSet());
        var meanings = _meanings.ToDictionary(e => e.Key, e => e.Value);
        var weights = _meaningWeights.ToDictionary(e => e.Key, e => new Dictionary<string, double>(e.Value));
        foreach (var (card, list) in raw)
        {
            if (!tags.TryGetValue(card, out var own)) continue;
            var added = list.Where(a => !string.IsNullOrWhiteSpace(a.Tag) && double.IsFinite(a.Weight) && a.Weight > 0)
                .Select(a => a with { Tag = a.Tag.Trim().ToLowerInvariant(), Weight = Math.Min(a.Weight, .95) })
                .Where(a => !own.Contains(a.Tag) && Group(a.Tag) == 0).GroupBy(a => a.Tag).Select(g => g.MaxBy(a => a.Weight)!).ToList();
            if (added.Count == 0) continue;
            var main = meanings.GetValueOrDefault(card) ?? own.Where(t => Group(t) == 0).Order().Select(t => new Detail(t, 1, t)).ToList();
            meanings[card] = [.. main, .. added];
            var w = weights.GetValueOrDefault(card) ?? new Dictionary<string, double>();
            foreach (var a in added) w[a.Tag] = a.Weight;
            weights[card] = w;
            foreach (var a in added) own.Add(a.Tag);
        }

        return new CardTags(tags) { _details = _details, _meanings = meanings, _meaningWeights = weights, _names = _names };
    }

    private Dictionary<string, double> DetailsOf(string card) =>
        (_details.GetValueOrDefault(card) ?? []).Where(d => Group(d.Tag) == 0 && !IsMaterial(d.Tag)).GroupBy(d => d.Tag)
        .ToDictionary(g => g.Key, g => g.Max(d => d.Weight));

    public double Similarity(string a, string b, (double Meaning, double Shape, double Color) attention, double details, double secondaryMeanings = 0.35)
    {
        if (a == b) return 1;
        return Read(a, b, attention, details, secondaryMeanings).Score;
    }

    private double DetailMatch(string a, string b, double secondaryMeanings)
    {
        var x = DetailsOf(a);
        var y = DetailsOf(b);
        if (x.Count == 0 && y.Count == 0) return 0;
        // Мелкая роза на клетке может связываться и с главным предметом «роза» на другой карте.
        foreach (var t in x.Keys.Union(y.Keys).ToList())
        {
            if (Of(a).Contains(t) && Salience(a,t,secondaryMeanings) > 0) x[t] = Math.Max(x.GetValueOrDefault(t), y.GetValueOrDefault(t));
            if (Of(b).Contains(t) && Salience(b,t,secondaryMeanings) > 0) y[t] = Math.Max(y.GetValueOrDefault(t), x.GetValueOrDefault(t));
        }
        // Неразмеченная карта без известных связей не штрафуется за отсутствие разметки.
        if (x.Count == 0 || y.Count == 0) return 0;
        var union = x.Keys.Union(y.Keys).Sum(t => Math.Max(x.GetValueOrDefault(t), y.GetValueOrDefault(t)));
        var shared = x.Keys.Intersect(y.Keys).Sum(t => Math.Min(x[t], y[t]));
        // Слабая деталь — слабая связь: нормировка shared/union стирает масштаб весов, поэтому возвращаем его
        // через самую заметную общую деталь. Иначе едва видная розочка (вес .05) связывает карты как главный предмет.
        var strongest = x.Keys.Intersect(y.Keys).Select(t => Math.Min(x[t], y[t])).DefaultIfEmpty(0).Max();
        return shared / union * strongest;
    }

    public enum LinkKind { None, Surface, Shape, Detail, Meaning }

    private readonly record struct Match(double Meaning, double MeaningOverlap, double Details, double Shape, double Color, double Material, bool HasStructure, string? ColorCue = null, string[]? MaterialPair = null, Detail? DetailCue = null, string? Context = null, Detail? SubjectCue = null)
    {
        public Match WithoutAssociationBonus => this with { Meaning = MeaningOverlap };
        private double Subject => Meaning + (1 - Meaning) * Details;
        public bool ShapeLeads => Shape > Subject;
        // A shared silhouette is another way to read the same drawing. It can corroborate
        // the subject, but adding both at full weight counts correlated evidence twice.
        public double Score
        {
            get
            {
                if (!HasStructure) return Math.Max(Color, Material);
                var stronger = Math.Max(Subject, Shape);
                return stronger + (1 - stronger) * .05 * Math.Min(Subject, Shape);
            }
        }
        public LinkKind Kind => ShapeLeads ? LinkKind.Shape : Meaning > 0 ? LinkKind.Meaning : Details > 0 ? LinkKind.Detail :
            Shape > 0 ? LinkKind.Shape : Score > 0 ? LinkKind.Surface : LinkKind.None;
    }

    private Match Read(string a, string b, (double Meaning, double Shape, double Color) attention, double details, double secondary)
    {
        var w = Contributions(a, b, attention, secondary);
        var detail = DetailMatch(a, b, secondary);
        return new(w.Meaning, w.MeaningOverlap, .20 * Math.Clamp(details, 0, 1) * detail, w.Shape, w.Color, w.Material,
            w.Meaning > 0 || detail > 0 || w.Shape > 0 || attention.Shape <= 0 && Of(a).Any(t => Group(t) == 1 && Of(b).Contains(t)));
    }

    /// <summary>Reads both subject matter and distinctive visual signals in the context of the whole board.</summary>
    public sealed class BoardReading(CardTags tags, IReadOnlyList<Domain.Game.BoardRowView> rows,
        (double Meaning, double Shape, double Color) attention, double details, double secondary,
        IReadOnlyList<Domain.Game.HintGroupView>? history = null, int currentRound = 0)
    {
        private readonly HashSet<string> _board = rows.SelectMany(r => r.Cards).ToHashSet();
        private readonly Dictionary<string, Dictionary<string, Match>> _letters = new();
        private readonly Dictionary<string, double> _top = new();
        private readonly Dictionary<int, IReadOnlyDictionary<string,double>> _attentionBefore = new();
        private readonly Dictionary<string, List<(string Card, double Weight)>> _objects = rows.SelectMany(r => r.Cards)
            .SelectMany(c => tags.Of(c).Where(t => Group(t) == 0 && !IsMaterial(t)).Select(t => (Tag:t, Card:c, Weight:tags.Salience(c,t,secondary))))
            .Where(x => x.Weight >= .85 || x.Weight >= .45 && tags._meanings.GetValueOrDefault(x.Card)?.Any(m => m.Tag == x.Tag && m.DepictedPart is not null) == true)
            .GroupBy(x => x.Tag)
            .ToDictionary(g => g.Key, g => g.Select(x => (x.Card,x.Weight)).ToList());

        private IReadOnlyDictionary<string,double> AttentionBefore(string letter)
        {
            var round = history?.FirstOrDefault(h => h.Cards.Contains(letter))?.Round ?? currentRound;
            if (_attentionBefore.TryGetValue(round, out var cached)) return cached;
            var result = new Dictionary<string,double>();
            if (history?.Any(h => h.Round < round) == true)
            {
                var table = Bots.TableModel.Uniform(rows.Select(r => r.Cards).ToArray(), Similarity);
                foreach (var group in history.Where(h => h.Round < round).OrderBy(h => h.Round))
                    foreach (var hint in group.Cards.Distinct()) table = table.With(hint, true);
                for (int r = 0; r < rows.Count; r++)
                {
                    var confidence = table.P(r, table.Best(r));
                    var doubt = 1 - .8 * Math.Clamp((confidence - .55) / .4, 0, 1);
                    foreach (var card in rows[r].Cards) result[card] = doubt;
                }
            }
            return _attentionBefore[round] = result;
        }

        private void ReadDistinctiveCues(string letter, Dictionary<string,Match> matches)
        {
            var uncertainty = AttentionBefore(letter);
            if (tags._graded.Contains(letter))
            {
                foreach (var tag in tags.Of(letter).Where(t => (t.StartsWith("shape-") || Materials.Contains(t)) && tags.Salience(letter,t,secondary) >= .85))
                {
                    var targets = matches.Keys.Where(c => tags.Of(c).Contains(tag) && tags.Salience(c,tag,secondary) >= .78).ToArray();
                    foreach (var card in targets)
                    {
                        var shape = tag.StartsWith("shape-");
                        // A sphere on a base has a different silhouette from a loose ball.
                        // Compare the support as part of the silhouette, across the open rows.
                        var support = shape && tag != "shape-stand" && tags.Of(letter).Contains("shape-stand") &&
                            tags.Of(card).Contains("shape-stand")
                            ? Math.Min(tags.Salience(letter,"shape-stand",secondary), tags.Salience(card,"shape-stand",secondary)) : 0;
                        var rivals = targets.Where(c => c != card).Sum(c => uncertainty.GetValueOrDefault(c,1));
                        var old = matches[card];
                        var strength = Math.Min(tags.Salience(letter,tag,secondary),tags.Salience(card,tag,secondary));
                        var signal = strength * (shape ? Math.Min(.19,attention.Shape) : BotTuning.Current.MaterialWeight) / (1 + rivals);
                        if (support > 0)
                        {
                            var similar = targets.Where(c => c != card && tags.Of(c).Contains("shape-stand"))
                                .Sum(c => uncertainty.GetValueOrDefault(c,1));
                            signal = Math.Max(signal, strength * support * Math.Min(.35, 3 * attention.Shape) / (1 + similar));
                        }
                        if (signal > old.Score)
                            matches[card] = shape ? old with {Shape=signal, HasStructure=true, Context=ContextOf(targets.Length-1,rivals)} :
                                new(0,0,0,0,0,signal,false,MaterialPair:[tag], Context:ContextOf(targets.Length-1,rivals));
                    }
                }
            }
            foreach (var feature in (tags._meanings.GetValueOrDefault(letter) ?? []).Where(m => m.Weight >= .75 && !IsMaterial(m.Tag)))
            {
                if (!_objects.TryGetValue(feature.Tag, out var targets)) continue;
                foreach (var (card, strength) in targets)
                {
                    if (!matches.TryGetValue(card, out var old)) continue;
                    var rivals = targets.Where(x => x.Card != card).Sum(x => x.Weight * uncertainty.GetValueOrDefault(x.Card,1));
                    // For a shared subject or purpose, increase the existing semantic evidence
                    // only. A visible, named part can independently identify the object.
                    var signal = feature.DepictedPart is null
                        ? old.MeaningOverlap * (1 + .22 * feature.Weight * strength / (1 + rivals))
                        : .55 * feature.Weight * strength / (1 + .45 * rivals);
                    if (signal > old.Score)
                        matches[card] = old with { Meaning = Math.Min(1, signal), HasStructure = true, SubjectCue = feature, Context = ContextOf(targets.Count-1,rivals) };
                }
            }
            foreach (var detail in tags._details.GetValueOrDefault(letter) ?? [])
            {
                if (detail.Weight < .08 || details <= 0 || !_objects.TryGetValue(detail.Tag, out var targets)) continue;
                foreach (var (card, strength) in targets)
                {
                    if (!matches.TryGetValue(card, out var old)) continue;
                    var rivals = targets.Where(x => x.Card != card).Sum(x => x.Weight * uncertainty.GetValueOrDefault(x.Card,1));
                    var signal = Math.Min(.48, detail.Weight * (1.7 + 2.5 * details)) * strength / (1 + rivals);
                    if (signal > old.Score)
                        matches[card] = new(0,0,signal,0,0,0,true, DetailCue:detail, Context:ContextOf(targets.Count - 1, rivals));
                }
            }
            ReadRepeatedDetails(letter, matches);
            if (attention.Color <= 0) return;
            foreach (var cue in tags.Of(letter).Where(t => t.StartsWith("cue-")))
            {
                var salience = tags.Salience(letter,cue,secondary);
                var composition = cue.StartsWith("cue-pair-") || cue is "cue-striped" or "cue-spotted" or "cue-checked";
                if (!composition && salience < .85) continue;
                var targets = matches.Keys.Where(c => tags.Of(c).Contains(cue) && tags.Salience(c,cue,secondary) >= (composition ? .18 : .7)).ToArray();
                foreach (var card in targets)
                {
                    var rivals = targets.Where(c => c != card).Sum(c => uncertainty.GetValueOrDefault(c,1));
                    if (rivals > 1.5) continue;
                    var strongest = matches.Where(m => m.Key != card && m.Value.HasStructure)
                        .Select(m => m.Value.Score * uncertainty.GetValueOrDefault(m.Key,1)).DefaultIfEmpty().Max();
                    var room = 1 - Math.Clamp((strongest - .12) / .22, 0, 1);
                    // A plain surface (paper, bone, wood, metal) or two incidental colours
                    // makes a weaker statement than a saturated hue or a repeated pattern.
                    var sharedPattern = cue.StartsWith("cue-pair-") && tags.Of(letter).Any(t =>
                        (t is "cue-striped" or "cue-spotted" or "cue-checked") && tags.Of(card).Contains(t));
                    var surface = cue switch {
                        "cue-gray" or "cue-brown" => .06,
                        "cue-white" or "cue-black" => .22,
                        _ when cue.StartsWith("cue-pair-") && !sharedPattern => .32,
                        _ => 1
                    };
                    var signal = surface * (.42 + Math.Min(.18,attention.Color)) * room * Math.Min(salience,tags.Salience(card,cue,secondary)) / Math.Sqrt(1 + rivals);
                    if (signal > matches[card].Score)
                        matches[card] = new(0,0,0,0,signal,0,false,cue, Context:ContextOf(targets.Length - 1, rivals));
                }
            }
        }

        private readonly Dictionary<(string Hint, string Card), string> _repeatedDetails = new();

        // A small detail on the answer can be intentional when several different
        // subjects point to it together. Never count multiple labels as extra letters.
        private void ReadRepeatedDetails(string letter, Dictionary<string, Match> matches)
        {
            if (details <= 0 || history is null || !tags._meaningWeights.TryGetValue(letter, out var meanings)) return;
            var batch = history.FirstOrDefault(g => g.Cards.Contains(letter))?.Cards;
            if (batch is null || batch.Count < 2) return;
            foreach (var card in matches.Keys.ToArray())
            {
                if (!tags._details.TryGetValue(card, out var parts) || parts.Count == 0) continue;
                var hits = parts.Where(d => d.Weight > 0 && Group(d.Tag) == 0 && !IsMaterial(d.Tag) &&
                    meanings.GetValueOrDefault(d.Tag) >= .75 && batch.Any(h => h != letter &&
                        tags._meaningWeights.GetValueOrDefault(h)?.GetValueOrDefault(d.Tag) >= .75)).ToList();
                if (hits.Count == 0) continue;
                var score = hits.Max(d => Math.Min(.42, d.Weight * (1.7 + 2.5 * details)) * meanings[d.Tag] /
                    Math.Sqrt(_board.Count(c => tags._details.GetValueOrDefault(c)?.Any(v => v.Tag == d.Tag) == true)));
                if (score < .05 || score <= matches[card].Score) continue;
                _repeatedDetails[(letter, card)] = string.Join(", ", hits.Select(d => d.Label.ToLowerInvariant()).Distinct());
                matches[card] = new(0, 0, score, 0, 0, 0, true, Context: "деталь подтверждают несколько подсказок");
            }
        }

        public string? RepeatedDetail(string hint, string card)
        {
            _ = For(hint, card);
            return _repeatedDetails.GetValueOrDefault((hint, card));
        }

        private static string ContextOf(int rivals, double weighted) => rivals == 0 ? "единственное совпадение на поле" :
            weighted < .6 * rivals ? "конкурирующие совпадения слабее или в почти закрытом ряду" : $"других совпадений: {rivals}";

        // Two different open letters can independently evoke one subject. Count the strongest
        // recurring theme once, discounted when many other cards on the board evoke it too.
        public double ThemeLogEvidence(string target, IReadOnlyList<string> hints)
        {
            if (!tags._graded.Contains(target) || hints.Count < 2) return 0;
            double best = 0;
            foreach (var tag in tags.Of(target))
            {
                if (Group(tag) != 0 || IsMaterial(tag)) continue;
                var hits = hints.Distinct().Where(h => tags.Of(h).Contains(tag))
                    .Select(h => tags.Salience(h, tag, secondary)).OrderDescending().Take(2).ToArray();
                if (hits.Length < 2) continue;
                var prevalence = _board.Count(c => tags.Of(c).Contains(tag));
                var strength = hits[0] * hits[1] * tags.Salience(target, tag, secondary)
                    * tags._specificity.GetValueOrDefault(tag, 1) / Math.Sqrt(prevalence);
                best = Math.Max(best, strength);
            }
            // Count a repeated detail once, even if it matches several synonymous tags.
            if (details > 0 && tags._details.GetValueOrDefault(target)?.Count > 0)
                foreach (var h in hints)
                    if (RepeatedDetail(h, target) is not null) best = Math.Max(best, Similarity(h, target));
            return Math.Log(1 + 4 * best);
        }

        // A clue can have a much stronger primary reading elsewhere. Two independent
        // attributes of this card, each picked out by a different letter, still count.
        // Multiple synonyms on one letter and duplicate colour matches cannot stack.
        public double JointMeaning(string target, IReadOnlyList<string> hints)
        {
            if (!tags._graded.Contains(target) || hints.Count < 2) return 0;
            var features = tags._meaningWeights[target].Where(m => m.Value >= .6 && Group(m.Key) == 0 &&
                !IsMaterial(m.Key)).ToArray();
            var signals = new List<(string Letter, string Tag, double Weight)>();
            foreach (var hint in hints.Distinct())
            {
                if (!tags._meaningWeights.TryGetValue(hint, out var meanings)) continue;
                // A recurring detail can corroborate an independent use or subject
                // from another letter. Cap it below a primary meaning.
                if (RepeatedDetail(hint, target) is not null)
                {
                    foreach (var part in tags._details[target].Where(d => meanings.GetValueOrDefault(d.Tag) >= .75))
                    {
                        var support = hints.Distinct().Where(h => RepeatedDetail(h, target) != null &&
                            tags._meaningWeights[h].GetValueOrDefault(part.Tag) >= .75).Select(h => Similarity(h, target))
                            .OrderDescending().Take(2).ToArray();
                        if (support.Length == 2) signals.Add((hint, part.Tag, Math.Min(.6, support.Sum())));
                    }
                }
                foreach (var (tag, value) in features)
                {
                    var strength = meanings.GetValueOrDefault(tag);
                    if (strength < .75) continue;
                    var others = _board.Count(c => c != target && tags._meaningWeights.GetValueOrDefault(c)?.GetValueOrDefault(tag) >= .6);
                    signals.Add((hint, tag, strength * value / Math.Sqrt(1 + others)));
                }
            }
            double best = 0;
            foreach (var a in signals)
                foreach (var b in signals)
                    if (a.Letter != b.Letter && a.Tag != b.Tag &&
                        tags._meaningWeights[a.Letter].GetValueOrDefault(b.Tag) < .6 &&
                        tags._meaningWeights[b.Letter].GetValueOrDefault(a.Tag) < .6)
                        best = Math.Max(best, a.Weight * b.Weight);
            return Math.Log(1 + 5 * best);
        }

        private Match For(string letter, string target)
        {
            if (!_board.Contains(target)) return tags.Read(letter, target, attention, details, secondary);
            if (!_letters.TryGetValue(letter, out var matches))
            {
                matches = _board.Where(c => c != letter).ToDictionary(c => c, c => tags.Read(letter, c, attention, details, secondary));
                if (matches.Values.Any(m => m.HasStructure))
                    foreach (var card in matches.Keys.ToArray())
                        matches[card] = matches[card] with { Color = 0, Material = 0 };
                // Two visibly distinct construction materials together are more informative
                // than one common surface. Keep their joint signal below a defining purpose.
                if (tags._graded.Contains(letter))
                {
                    var visible = tags._meaningWeights[letter].Where(m => Materials.Contains(m.Key) && m.Value >= .6).ToArray();
                    if (visible.Length >= 2)
                        foreach (var card in matches.Keys.ToArray())
                        {
                            if (!tags._graded.Contains(card)) continue;
                            var pair = visible.Select(m => (m.Key, Weight: Math.Min(m.Value, tags._meaningWeights[card].GetValueOrDefault(m.Key))))
                                .Where(m => m.Weight >= .6).OrderByDescending(m => m.Weight).ThenBy(m => m.Key).Take(2).ToArray();
                            if (pair.Length < 2) continue;
                            var signal = Math.Min(.2, 3 * BotTuning.Current.MaterialWeight) * pair[1].Weight;
                            if (signal > matches[card].Score)
                                matches[card] = new(0, 0, 0, 0, 0, signal, false, MaterialPair: [pair[0].Key, pair[1].Key]);
                        }
                }
                // A nearly uniform field of colour can point across unrelated objects. A small
                // accent on a third card is not a rival, but clear semantic alternatives are.
                if (attention.Color > 0 && tags._graded.Contains(letter) && !tags.Of(letter).Any(t => t.StartsWith("cue-")))
                {
                    var hue = tags.Of(letter).FirstOrDefault(t => t.StartsWith("dominant-")
                        && t is not ("dominant-gray" or "dominant-black" or "dominant-white" or "dominant-brown")
                        && tags.Salience(letter, t, secondary) >= .85);
                    if (hue is not null)
                    {
                        var rivals = matches.Keys.Where(c => tags._graded.Contains(c) && tags.Of(c).Contains(hue)
                            && tags.Salience(c, hue, secondary) >= .7).Take(3).ToArray();
                        var strongest = matches.Values.Where(m => m.HasStructure).Select(m => m.Score).DefaultIfEmpty().Max();
                        var room = 1 - Math.Clamp((strongest - .12) / .22, 0, 1);
                        if (rivals.Length is 1 or 2)
                            foreach (var card in rivals)
                            {
                                var signal = (.42 + Math.Min(.18, attention.Color)) * room / Math.Sqrt(rivals.Length)
                                    * tags.Salience(letter, hue, secondary) * tags.Salience(card, hue, secondary);
                                if (signal > matches[card].Score)
                                    matches[card] = new(0, 0, 0, 0, signal, 0, false, hue);
                            }
                    }
                }
                ReadDistinctiveCues(letter, matches);
                _letters[letter] = matches;
            }
            return matches.GetValueOrDefault(target);
        }

        public double Similarity(string letter, string target) => letter == target ? 1 : For(letter, target).Score;
        public double BaseSimilarity(string letter,string target) => tags.Read(letter,target,attention,details,secondary).Score;
        public string? Competition(string letter,string target) => For(letter,target).Context;

        // A bluff has to stand up to a listener's scrutiny. Use the actual overlap
        // without the single-association bonus used to explore possible readings.
        public double BluffSupport(string letter, string target) => For(letter, target).WithoutAssociationBonus.Score;
        // A shared action or subject can identify one card in each of two rows.
        // Only use reviewed primary meanings, never incidental colours or materials.
        public bool SharedSubject(string clue, string first, string second) =>
            tags._meaningWeights.TryGetValue(clue, out var meanings) &&
            tags._meaningWeights.TryGetValue(first, out var a) && tags._meaningWeights.TryGetValue(second, out var b) &&
            meanings.Any(m => m.Value >= .75 && !IsMaterial(m.Key) && Group(m.Key) == 0 &&
                a.GetValueOrDefault(m.Key) >= .75 && b.GetValueOrDefault(m.Key) >= .75);

        public double Support(string letter, string target, double focus)
        {
            if (!_top.TryGetValue(letter, out var top))
                _top[letter] = top = _board.Where(c => c != letter).Select(c => Similarity(letter, c)).DefaultIfEmpty().Max();
            return GhostCluePolicy.Read(Similarity(letter, target), top, focus);
        }
        public LinkKind Kind(string letter, string target) => For(letter, target).Kind;

        public string Explain(string letter, string target, bool bluff = false) => Similarity(letter, target) <= 0 ? "явной связи не вижу"
            : RepeatedDetail(letter, target) is { } parts ? $"на карте «{tags.NameOf(target) ?? target}» — {parts}; {For(letter,target).Context}"
            : For(letter, target).SubjectCue is { } subject ? $"на карте «{tags.NameOf(letter) ?? letter}» — {subject.DepictedPart ?? subject.Label}; {For(letter,target).Context}"
            : For(letter, target).DetailCue is { } d ? $"на карте «{tags.NameOf(letter) ?? letter}» — {d.Label}; {For(letter,target).Context}"
            : For(letter, target).ColorCue is { } hue ? "по цвету: " + FeatureLabel(hue) + (For(letter,target).Context is { } why ? "; " + why : "")
            : For(letter, target).MaterialPair is { } pair ? "по материалам: " + string.Join("; ", new[] {letter, target}.Select(card =>
                $"«{tags.NameOf(card) ?? card}» — " + string.Join(", ", pair.Select(tag =>
                    tags._meanings.GetValueOrDefault(card)?.FirstOrDefault(m => m.Tag == tag)?.DepictedPart ?? FeatureLabel(tag) ?? tag))))
            : tags.Explain(letter, target, attention, details, secondary, bluff);

        public string? ReasonChip(string letter, string target) => Similarity(letter, target) <= 0 ? null
            : For(letter, target).DetailCue is not null || RepeatedDetail(letter, target) is not null ? "деталь" : For(letter, target).ColorCue is not null ? "цвет" : For(letter, target).MaterialPair is not null ? "материал"
            : tags.ReasonChip(letter, target, attention, secondary, details);
    }

    public BoardReading AtBoard(IReadOnlyList<Domain.Game.BoardRowView> rows, Bots.BotPersonality? personality = null,
        IReadOnlyList<Domain.Game.HintGroupView>? history = null, int round = 0) =>
        new(this,rows,personality?.Attention ?? (.8,.15,.05),personality?.Details ?? 0,personality?.SecondaryMeanings ?? .35,history,round);

    public BoardReading AtTable(Domain.Game.PlayerView view, Bots.BotPersonality? p = null) =>
        new(this, view.Board, p?.Attention ?? (.8,.15,.05), p?.Details ?? .25, p?.SecondaryMeanings ?? .35, view.Hints, view.Round);

    /// <summary>Причины из тех же признаков, по которым бот действительно сравнил карты.</summary>
    public string Explain(string a, string b, (double Meaning, double Shape, double Color) attention, double details, double secondaryMeanings = 0.35, bool bluff = false)
    {
        var va = Visible(a, secondaryMeanings);
        var vb = Visible(b, secondaryMeanings);
        var da = (_details.GetValueOrDefault(a) ?? []).Where(d => Group(d.Tag) == 0 && !IsMaterial(d.Tag)).ToList();
        var db = (_details.GetValueOrDefault(b) ?? []).Where(d => Group(d.Tag) == 0 && !IsMaterial(d.Tag)).ToList();
        var weights = Read(a, b, attention, details, secondaryMeanings);
        if (bluff) weights = weights.WithoutAssociationBonus;
        var reasons = new List<(double Score, string Text)>();
        var common = va.Intersect(vb).ToList();
        foreach (var (group, weight) in new[] { (0, weights.Meaning), (1, weights.Shape), (2, weights.Color) })
        {
            if (weight > 0 && (group != 2 || !weights.HasStructure && weights.Color >= weights.Material))
            {
                var selected = common.Where(t => Group(t) == group && !IsMaterial(t) && (group != 2 || t.StartsWith("dominant-")))
                    .OrderByDescending(t => SharedSubject(a, b, t))
                    .ThenByDescending(t => FeatureLabel(t) is not null ||
                        _meanings.GetValueOrDefault(a)?.Any(m => m.Tag == t && m.Label != t) == true ||
                        _meanings.GetValueOrDefault(b)?.Any(m => m.Tag == t && m.Label != t) == true)
                    .ThenByDescending(t => _specificity.GetValueOrDefault(t, 1) * Math.Min(Salience(a, t, secondaryMeanings), Salience(b, t, secondaryMeanings)))
                    .ThenBy(t => t, StringComparer.Ordinal).First();
                var meaning = _meanings.GetValueOrDefault(a)?.FirstOrDefault(m => m.Tag == selected)
                    ?? _meanings.GetValueOrDefault(b)?.FirstOrDefault(m => m.Tag == selected);
                var feature = FeatureLabel(selected);
                var text = group == 0 && meaning is not null && meaning.Label != selected
                    ? "по смыслу: " + meaning.Label
                    : feature is not null ? (group == 0 ? "по смыслу: " : group == 1 ? "по форме: " : "по цвету: ") + feature
                    : null;
                // Unknown technical tags are not a concrete explanation.
                // Prefer another shared feature with a known, human-readable name.
                if (text is null) continue;
                if (group == 0)
                    foreach (var id in new[] { a, b }.Distinct())
                        if (_meanings.GetValueOrDefault(id)?.FirstOrDefault(m => m.Tag == selected)?.DepictedPart is { } part)
                            text += $", на карте «{NameOf(id) ?? id}» деталь «{part}»";
                reasons.Add((weight * Math.Min(Salience(a, selected, secondaryMeanings), Salience(b, selected, secondaryMeanings)), text));
            }
        }
        // Материал — отдельная слабая причина: «оба металлические», а не «по смыслу».
        var sharedMaterial = AccentMaterials(a).Intersect(AccentMaterials(b)).Order().FirstOrDefault();
        if (sharedMaterial is not null && !weights.HasStructure && weights.Material >= weights.Color && weights.Material > 0)
            reasons.Add((weights.Material, "по материалу: " + (FeatureLabel(sharedMaterial) ?? sharedMaterial)));
        var other = DetailsOf(b);
        foreach (var d in da)
            if (details > 0 && (other.ContainsKey(d.Tag) || vb.Contains(d.Tag)))
                reasons.Add((.20 * details * Math.Min(other.GetValueOrDefault(d.Tag, d.Weight), d.Weight),
                    $"по деталям: {d.Label} на карте «{NameOf(a) ?? a}»"));
        foreach (var d in db)
            if (details > 0 && va.Contains(d.Tag))
                reasons.Add((.20 * details * d.Weight, $"по деталям: {d.Label} на карте «{NameOf(b) ?? b}»"));
        // Форма и материал — слабые подсказки: человек вспомнит их, только если общего смысла, цвета или детали не нашлось.
        if (weights.ShapeLeads && reasons.Any(r => r.Text.StartsWith("по форме", StringComparison.Ordinal)))
            reasons.RemoveAll(r => !r.Text.StartsWith("по форме", StringComparison.Ordinal));
        else if (reasons.Any(r => !r.Text.StartsWith("по форме", StringComparison.Ordinal) && !r.Text.StartsWith("по материалу", StringComparison.Ordinal)))
            reasons.RemoveAll(r => r.Text.StartsWith("по форме", StringComparison.Ordinal) || r.Text.StartsWith("по материалу", StringComparison.Ordinal));
        return reasons.Count == 0 ? "явной связи не вижу" :
            string.Join("; ", reasons.OrderByDescending(r => r.Text.StartsWith("по смыслу", StringComparison.Ordinal)).ThenByDescending(r => r.Score).Take(2).Select(r => r.Text));
    }

    private static string? FeatureLabel(string tag)
    {
        if (tag.StartsWith("cue-"))
        {
            var cue = tag[4..];
            return cue switch { "striped" => "полосы", "spotted" => "пятна", "checked" => "клетка",
                _ when cue.StartsWith("pair-") => string.Join(" и ", cue[5..].Split('-').Select(t => FeatureLabel("dominant-" + t))),
                _ => FeatureLabel("dominant-" + cue) };
        }
        var key = tag.StartsWith("dominant-", StringComparison.Ordinal) ? tag[9..] :
            tag.StartsWith("accent-", StringComparison.Ordinal) ? tag[7..] : tag;
        return FeatureLabels.GetValueOrDefault(key) ?? CatalogLabels.GetValueOrDefault(tag);
    }

    private static readonly IReadOnlyDictionary<string, string> CatalogLabels = LoadCatalogLabels();

    private static Dictionary<string, string> LoadCatalogLabels()
    {
        using var stream = typeof(CardTags).Assembly.GetManifestResourceStream("CardFeatureLabels.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static readonly IReadOnlyDictionary<string, string> FeatureLabels = new Dictionary<string, string>
    {
        ["music"] = "музыка и музыкальные инструменты", ["sound"] = "звук",
        ["red"] = "красный акцент", ["blue"] = "синий акцент", ["green"] = "зелёный акцент",
        ["yellow"] = "жёлтый акцент", ["black"] = "чёрный акцент", ["white"] = "белый акцент",
        ["brown"] = "коричневый акцент", ["gold"] = "золото", ["silver"] = "серебро",
        ["orange"] = "оранжевый акцент", ["pink"] = "розовый акцент", ["purple"] = "фиолетовый акцент",
        ["gray"] = "серый акцент", ["grey"] = "серый акцент",
        ["water"] = "вода", ["sea"] = "море", ["fire"] = "огонь", ["weapon"] = "оружие",
        ["bird"] = "птицы", ["flower"] = "цветы", ["plant"] = "растения",
        ["subject-plant"] = "растение", ["subject-paper-sheet"] = "лист бумаги",
        ["death"] = "смерть", ["danger"] = "опасность", ["love"] = "любовь", ["heart"] = "сердце",
        ["travel"] = "путешествия", ["transport"] = "транспорт", ["food"] = "еда", ["drink"] = "пить",
        ["writing"] = "письмо и письменные принадлежности", ["book"] = "книги", ["time"] = "время",
        ["clock"] = "часы", ["key"] = "ключи", ["lock"] = "замки и запирание", ["money"] = "деньги",
        ["magic"] = "магия", ["light"] = "свет", ["dark"] = "темнота", ["house"] = "дом",
        ["building"] = "здания", ["royal"] = "королевская власть", ["crown"] = "корона",
        ["metal"] = "металл", ["wood"] = "дерево как материал", ["glass"] = "стекло",
        ["stone"] = "камень", ["paper"] = "бумага", ["fabric"] = "ткань",
        ["shape-round"] = "круглая форма", ["shape-long"] = "вытянутая форма",
        ["shape-square"] = "квадратная форма", ["shape-triangle"] = "треугольная форма",
        ["shape-rectangle"] = "прямоугольная форма", ["shape-curved"] = "изогнутая форма",
        ["shape-spiky"] = "острые выступы",
        ["shape-tall"] = "высокий вытянутый силуэт", ["shape-wide"] = "широкий силуэт",
        ["tool"] = "инструменты", ["old"] = "старинные предметы", ["nature"] = "природа",
        ["clothes"] = "одежда", ["clothing"] = "одежда", ["toy"] = "игрушки",
        ["insect"] = "насекомые", ["war"] = "война", ["jewelry"] = "украшения",
        ["drinkware"] = "посуда для напитков",
        ["science"] = "наука", ["sport"] = "спорт", ["religion"] = "религия",
        ["game"] = "игры", ["medical"] = "медицина", ["medicine"] = "медицина",
        ["tech"] = "техника", ["home"] = "домашний быт", ["art"] = "искусство",
        ["east"] = "восточная культура", ["kitchen"] = "кухня", ["poison"] = "яд",
        ["occult"] = "оккультизм", ["crime"] = "преступление", ["gothic"] = "готика",
        ["cold"] = "холод", ["retro"] = "ретро", ["car"] = "автомобили",
        ["statue"] = "скульптуры", ["leather"] = "кожа как материал",
        ["round"] = "круглые предметы", ["colorful"] = "многоцветность",

        // Reviewed actions, physical properties and exact shapes (vocabulary.md).
        ["open-top"] = "открытая сверху ёмкость",
        ["aim"] = "целиться",
        ["attach"] = "прикреплять",
        ["balance"] = "равновесие",
        ["bathroom"] = "ванная комната",
        ["blow"] = "дуть",
        ["build"] = "строить",
        ["burn"] = "гореть или сжигать",
        ["carry"] = "переносить вещи",
        ["carve"] = "вырезать фигуру",
        ["catch"] = "ловить",
        ["ceramic"] = "керамика",
        ["clean"] = "чистить",
        ["climb"] = "лезть, карабкаться",
        ["cold-blooded"] = "холоднокровное животное",
        ["cook"] = "готовить пищу",
        ["cool"] = "охлаждать",
        ["count"] = "считать количество",
        ["crawl"] = "ползать",
        ["cut"] = "резать",
        ["decorate"] = "украшать",
        ["dig"] = "копать",
        ["display"] = "выставлять для обозрения",
        ["draw"] = "рисовать",
        ["drill"] = "сверлить",
        ["dry"] = "сухой",
        ["eat"] = "есть",
        ["edible"] = "съедобный",
        ["elastic"] = "упругий, растягивающийся",
        ["enter"] = "входить внутрь",
        ["explore"] = "исследовать местность",
        ["finger-ring"] = "кольцо на палец",
        ["flexible"] = "гибкий",
        ["float"] = "держаться на воде или в воздухе",
        ["follow"] = "идти по следам",
        ["fragile"] = "хрупкий",
        ["fur"] = "мех",
        ["gas"] = "газ",
        ["granular"] = "сыпучий",
        ["grind"] = "измельчать",
        ["grow"] = "расти или выращивать",
        ["hard"] = "твёрдый",
        ["heal"] = "лечить",
        ["hear"] = "слушать",
        ["heavy"] = "тяжёлый",
        ["hit"] = "бить",
        ["hold-in-hand"] = "держать в руке",
        ["hollow"] = "полый",
        ["hot"] = "горячий или жгучий",
        ["ignite"] = "поджигать",
        ["illuminate"] = "освещать",
        ["infect"] = "заражать",
        ["inflatable"] = "надувной",
        ["inhale"] = "вдыхать",
        ["jump"] = "прыгать",
        ["kiss"] = "целовать",
        ["lab"] = "лаборатория",
        ["lie-on"] = "лежать на предмете или в нём",
        ["lift"] = "поднимать",
        ["light-weight"] = "лёгкий по весу",
        ["liquid"] = "жидкость",
        ["look-at"] = "рассматривать изображение или объект",
        ["look-through"] = "смотреть сквозь",
        ["make"] = "изготавливать",
        ["measure"] = "измерение",
        ["melt"] = "таять",
        ["microscopic"] = "микроскопический",
        ["move"] = "двигаться",
        ["multiply"] = "размножаться",
        ["open-close"] = "открывать и закрывать",
        ["orbit"] = "двигаться по орбите",
        ["pay"] = "платить",
        ["place-on"] = "ставить на поверхность",
        ["plastic"] = "пластик",
        ["play"] = "играть",
        ["pour"] = "наливать или насыпать",
        ["powder"] = "порошок, мелкие частицы",
        ["print"] = "печатать",
        ["protect"] = "защищать",
        ["pull"] = "тянуть",
        ["push"] = "толкать или нажимать",
        ["read"] = "читать",
        ["record"] = "записывать звук или изображение",
        ["reflect"] = "отражать свет",
        ["rescue"] = "спасать",
        ["rest"] = "отдыхать",
        ["ride"] = "ехать или кататься",
        ["ring"] = "звенеть",
        ["rock"] = "раскачивать",
        ["roll"] = "катить",
        ["rotate"] = "вращать",
        ["rubber"] = "резина",
        ["run"] = "бежать",
        ["scratch"] = "царапать",
        ["sew"] = "шить",
        ["shape-animal"] = "силуэт животного",
        ["shape-ball"] = "шар или близкий к шару объём",
        ["shape-box"] = "коробка, прямоугольный объём",
        ["shape-chain"] = "цепочка соединённых элементов",
        ["shape-cone"] = "конус, сужающийся объём",
        ["shape-container"] = "ёмкость с внутренним пространством",
        ["shape-cross"] = "крестообразная форма",
        ["shape-cylinder"] = "цилиндр",
        ["shape-disc"] = "круглый плоский диск",
        ["shape-flat"] = "плоская пластина",
        ["shape-handle-plus-head"] = "рукоять и расширенная рабочая часть",
        ["shape-heart"] = "форма сердца",
        ["shape-humanoid"] = "силуэт человека или части тела",
        ["shape-net"] = "сетчатая структура",
        ["shape-pair"] = "пара предметов или симметричных частей",
        ["shape-ring"] = "кольцо, обруч или разомкнутая дуга",
        ["shape-spiral"] = "спираль, свёрнутый длинный предмет",
        ["shape-star"] = "звезда с расходящимися лучами",
        ["shape-stick"] = "палочка, стержень",
        ["shoot"] = "стрелять",
        ["sing"] = "петь",
        ["sit-on"] = "сидеть на предмете",
        ["slide"] = "скользить",
        ["slippery"] = "скользкий",
        ["smell"] = "запах",
        ["soft"] = "мягкий",
        ["speak"] = "говорить",
        ["sportsman"] = "спортсмен",
        ["spray"] = "распылять",
        ["stab"] = "колоть",
        ["sticky"] = "липкий",
        ["store"] = "хранить внутри",
        ["swim"] = "плавать активно",
        ["think"] = "думать",
        ["throw"] = "бросать",
        ["touch"] = "прикосновение",
        ["toxic"] = "токсичный",
        ["transparent"] = "прозрачный",
        ["vinyl-record"] = "грампластинка",
        ["walk"] = "ходить",
        ["wash"] = "мыть",
        ["wear"] = "носить на теле",
        ["wet"] = "мокрый, содержащий воду",
        ["wool"] = "шерсть как материал",
        ["write"] = "писать",
    };

    /// <summary>Цвета и форма отделены от смысла; цвет связывает карты только через dominant-*.</summary>
    private static readonly HashSet<string> Colors =
        ["red", "orange", "yellow", "green", "blue", "purple", "pink", "brown", "black", "white", "gray"];
    public static bool IsColor(string tag) => Colors.Contains(tag);

    /// <summary>
    /// Материал предмета (категория «материал» в vocabulary.md) — слабый признак: размечается по картинке и может
    /// быть ошибочным. В сходстве считается отдельно от смысла и с малым весом (<see cref="BotTuning.MaterialWeight"/>):
    /// «оба металлические» не связывает карты так, как общий предмет или тема.
    /// </summary>
    private static readonly HashSet<string> Materials =
        ["bone", "ceramic", "clay", "fabric", "fur", "glass", "leather", "metal", "paper", "plastic", "rubber", "stone", "straw", "wax", "wood", "wool", "gold", "silver", "steel"];

    private const string MaterialAccent = "material-accent-";

    public static bool IsMaterial(string tag) => Materials.Contains(tag) ||
        tag.StartsWith(MaterialAccent, StringComparison.Ordinal) && Materials.Contains(tag[MaterialAccent.Length..]);

    // Material named by the depicted subject, or explicitly marked as the focal material.
    private IEnumerable<string> AccentMaterials(string card)
    {
        foreach (var tag in Of(card))
        {
            if (Salience(card, tag, 0) == 0) continue;
            if (tag.StartsWith(MaterialAccent, StringComparison.Ordinal) && IsMaterial(tag))
                yield return tag[MaterialAccent.Length..];
            else if (_graded.Contains(card) && Materials.Contains(tag) && _meaningWeights[card].GetValueOrDefault(tag) >= .85)
                yield return tag;
            else if (tag is "plank" or "brushwood" or "wooden-crutch") yield return "wood";
            else if (tag is "gold-leaf-booklet" or "gold-bar" or "gold-nugget") yield return "gold";
            else if (tag == "silver-bar") yield return "silver";
        }
    }

    public static double Weight(string tag) => tag.StartsWith("shape-", StringComparison.Ordinal) || Colors.Contains(tag) ? 0.5 : 1;

    /// <summary>
    /// Похожесть двух карт 0…1: смысл доминирует, визуальное сходство служит слабой запасной подсказкой.
    /// Одна и та же карта — 1.
    /// </summary>
    public double Similarity(string a, string b) => Similarity(a, b, (.8, .15, .05), 0, .35);

    public double Similarity(string a, string b, (double Meaning, double Shape, double Color) attention)
        => Similarity(a, b, attention, 0, .35);

    /// <summary>Короткая причина нити для доски улик: что сильнее всего связало карты глазами бота.</summary>
    public string? ReasonChip(string a, string b, (double Meaning, double Shape, double Color) attention, double secondary = .35, double details = 0)
    {
        var w = Read(a, b, attention, details, secondary);
        if (w.Score <= .01) return null;
        if (w.ShapeLeads) return "форма";
        if (w.Meaning > 0) return "предмет";
        if (w.Details > 0) return "деталь";
        if (w.Shape > 0) return "форма";
        return w.Color >= w.Material ? "цвет" : "материал";
    }

    // Both illustrations feature this subject. A small detail or a secondary
    // association in either annotation does not establish a direct subject link.
    private bool SharedSubject(string a, string b, string tag) => tag.StartsWith("subject-", StringComparison.Ordinal)
        && Salience(a, tag, 0) == 1 && Salience(b, tag, 0) == 1;

    private (double Meaning, double MeaningOverlap, double Shape, double Color, double Material) Contributions(string a, string b,
        (double Meaning, double Shape, double Color) attention, double secondary)
    {
        var x = Of(a);
        var y = Of(b);
        double Match(int group, out double anchor)
        {
            bool Included(string t) => Group(t) == group && !IsMaterial(t) && (group != 2 || t.StartsWith("dominant-"));
            double union = 0, shared = 0, peakA = 0, peakB = 0;
            anchor = 0;
            foreach (var t in x)
            {
                if (!Included(t)) continue;
                var lhs = Salience(a,t,secondary);
                var rhs = y.Contains(t) ? Salience(b,t,secondary) : 0;
                union += Math.Max(lhs, rhs);
                var evidence = _specificity.GetValueOrDefault(t, 1) * Math.Min(lhs, rhs);
                shared += evidence;
                anchor = Math.Max(anchor, evidence);
                peakA = Math.Max(peakA, lhs);
                peakB = Math.Max(peakB, rhs);
            }
            foreach (var t in y)
            {
                if (!Included(t) || x.Contains(t)) continue;
                var rhs = Salience(b,t,secondary);
                union += rhs;
                peakB = Math.Max(peakB, rhs);
            }
            return union > 0 ? Math.Min(peakA, peakB) * shared / union : 0;
        }

        var overlap = Match(0, out var anchor);
        var meaning = overlap;
        if (_graded.Contains(a) || _graded.Contains(b))
        {
            // Two well-described objects can share one defining function while most of
            // their other attributes differ. A long annotation must not bury that link.
            meaning += (1 - meaning) * .45 * anchor * anchor;
        }
        if (Of(a).Any(t => SharedSubject(a, b, t) && Of(b).Contains(t)))
        {
            overlap = Math.Max(overlap, .70);
            meaning = Math.Max(meaning, .70);
        }
        // A named object can also be the usual object of another card's action
        // (a tin and its opener). Broad contextual tags do not establish this relation.
        if (_graded.Contains(a) && _graded.Contains(b))
        {
            double NamedObject(string subject, string related) =>
                _meanings[subject].FirstOrDefault() is { Weight: 1 } main && Of(related).Contains(main.Tag)
                    ? (Actions.Contains(main.Tag) ? SharedActionWeight : 1) * Salience(related, main.Tag, secondary) : 0;
            var named = Math.Max(NamedObject(a, b), NamedObject(b, a));
            meaning = Math.Max(meaning, .76 * named * named);
        }
        var material = AccentMaterials(a).Intersect(AccentMaterials(b)).Any() ? 1 : 0;
        var sum = Math.Max(0, attention.Meaning) + Math.Max(0, attention.Shape) + Math.Max(0, attention.Color);
        var m = sum <= 0 ? .8 : Math.Max(.7, attention.Meaning / sum);
        // A strong semantic match does not need a visual tie-breaker. Unlabelled
        // background colours are never evidence; dominant-* is an explicit annotation.
        var reviewed = _graded.Contains(a) && _graded.Contains(b);
        var shape = reviewed ? Of(a).Where(t => t.StartsWith("shape-") && Of(b).Contains(t))
            .Select(t => Math.Min(Salience(a, t, secondary), Salience(b, t, secondary))).DefaultIfEmpty().Max() : Match(1, out _);
        var color = reviewed
            ? Of(a).Where(t => t.StartsWith("dominant-") && Of(b).Contains(t))
                .Sum(t => Math.Min(Salience(a, t, secondary), Salience(b, t, secondary)))
            : Match(2, out _);
        return (m * meaning, m * overlap, Math.Min(.12, Math.Max(0, attention.Shape)) * shape,
            Math.Min(.08, Math.Max(0, attention.Color)) * color,
            Math.Max(0, BotTuning.Current.MaterialWeight) * material);
    }

    /// <summary>0 — смысл, 1 — форма, 2 — цвет, 3 — явно отмеченный акцент материала.</summary>
    public static int Group(string tag)
    {
        if (tag.StartsWith("cue-")) return 2;
        if (tag.StartsWith("shape-", StringComparison.Ordinal)) return 1;
        if (tag.StartsWith(MaterialAccent, StringComparison.Ordinal) && IsMaterial(tag)) return 3;
        if (Colors.Contains(tag) || tag.StartsWith("accent-", StringComparison.Ordinal) && Colors.Contains(tag[7..]) ||
            tag.StartsWith("dominant-", StringComparison.Ordinal) && Colors.Contains(tag[9..])) return 2;
        return 0;
    }

    public static bool ValidColorCue(string cue) => IsColor(cue) || cue is "striped" or "spotted" or "checked" ||
        cue.Split('-') is ["pair", var a, var b] && IsColor(a) && IsColor(b) && string.CompareOrdinal(a,b) < 0;

    public static CardTags Parse(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json) ?? [];
        return new CardTags(raw.ToDictionary(e => e.Key, e => e.Value.Select(t => t.Trim().ToLowerInvariant()).ToHashSet()));
    }

    /// <summary>Cards:TagsPath, а если не задан — tags.json рядом с Cards:ManifestPath. Нет файла — пустые теги (боты ходят наугад).</summary>
    public static CardTags FromConfiguration(IConfiguration configuration, ILogger logger)
    {
        var path = configuration["Cards:TagsPath"];
        var manifest = configuration["Cards:ManifestPath"];
        if (string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(manifest))
        {
            path = Path.Combine(Path.GetDirectoryName(manifest) ?? ".", "tags.json");
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            logger.LogInformation("Теги карт не найдены ({Path}) — боты будут ходить наугад", path);
            return Empty;
        }

        var tags = Parse(File.ReadAllText(path));
        var detailsPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", "details.json");
        if (File.Exists(detailsPath)) tags = tags.WithDetails(File.ReadAllText(detailsPath));
        var associationsPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", "associations.json");
        if (File.Exists(associationsPath)) tags = tags.WithAssociations(File.ReadAllText(associationsPath));
        var namesPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", "names.json");
        if (File.Exists(namesPath)) tags = tags.WithNames(File.ReadAllText(namesPath));
        var weightsPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", "weights.json");
        if (File.Exists(weightsPath)) tags = tags.WithReviewedWeights(File.ReadAllText(weightsPath));
        logger.LogInformation("Теги карт: {Count} из {Path}", tags.Count, path);
        return tags;
    }
}
