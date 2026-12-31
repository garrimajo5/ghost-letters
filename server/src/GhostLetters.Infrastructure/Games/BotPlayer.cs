using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Domain.Rules;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Speech;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace GhostLetters.Infrastructure.Games;

/// <summary>
/// Бот играет по своей проекции (без подглядывания) и по тегам карт — «видит», что на них нарисовано:
/// Призрак открывает письма, похожие на истину; детективы шлют письма под проверяемую улику и голосуют
/// за карты, на которые указывают подсказки; Убийца путает следы и охотится на того, кто слишком уверенно
/// голосовал против него. Без тегов (<see cref="CardTags.Empty"/>) ходы почти случайные.
/// Не лайкает, не поднимает руку и не номинирует.
/// </summary>
public static partial class BotPlayer
{
    internal static bool HuntCandidate(PlayerView view, PlayerInfoView player) =>
        player.Id != view.Me?.Id && !player.IsGhost && player.KnownRole?.IsKillerTeam() != true &&
        view.Finale?.Arrested.Contains(player.Id) != true;
    private static readonly HashSet<string> Passive = [nameof(Like), nameof(RaiseHand), nameof(GiveFloor), nameof(HurryDiscussion)];

    /// <summary>Порог, с которого письмо «похоже» на улику.</summary>
    private const double Hint = 0.2;

    /// <summary>Есть ли у бота ход, кроме пассивных (лайк, поднять руку, передать слово).</summary>
    public static bool HasMove(PlayerView view) => view.Me is not null && view.AllowedCommands.Any(c => !Passive.Contains(c));

    /// <summary>Ход бота или null, если ходить не нужно.</summary>
    public static GameCommand? Decide(PlayerView view, Random rng, CardTags? tags = null, BotMind? mind = null)
    {
        var allowed = view.AllowedCommands.Where(c => !Passive.Contains(c)).ToList();
        if (allowed.Count == 0 || view.Me is not { } me)
        {
            return null;
        }

        var brain = new Brain(view, me, rng, tags ?? CardTags.Empty, mind);
        var type = allowed.Contains(nameof(Discard)) ? nameof(Discard) : allowed[rng.Next(allowed.Count)];
        var stage = view.Finale?.CurrentStage;

        return type switch
        {
            nameof(AckRole) => new AckRole(),
            nameof(ChooseTruth) => new ChooseTruth(brain.TruthColumns()),
            nameof(TeamSuggest) => brain.Suggestion(),
            nameof(NameTruth) => new NameTruth(view.Board.Select((_, r) => brain.BestColumn(r, null)).ToList()),
            nameof(GiveFirstClue) => new GiveFirstClue(brain.FirstClue()),
            nameof(SendLetter) => new SendLetter(brain.Letters(GameDefaults.LettersPerPlayer(view.Players.Count))),
            nameof(RevealHints) => new RevealHints(brain.HintsToReveal()),
            nameof(Discard) => new Discard(brain.CardToDiscard()),
            nameof(EndTurn) => new EndTurn(),
            nameof(ReadyNextRound) => new ReadyNextRound(),
            nameof(ReadyRevote) => new ReadyRevote(),
            nameof(CastVote) when stage is { Kind: VoteStageKind.Row } => new CastVote(brain.RowVote(stage), null),
            nameof(CastVote) when stage is not null => new CastVote(null, brain.SuspectVote(stage)),
            nameof(CastVote) => new CastVote(null, null),
            nameof(HuntPick) => (brain.ListensToTeam() ? brain.TeamTarget() ?? brain.HuntTarget() : brain.HuntTarget()) is { } t
                ? new HuntPick(t, brain.TeamGuess(t) ?? brain.HuntGuess(t))
                : null,
            nameof(BlackmailerPick) => (brain.ListensToTeam() ? brain.TeamTarget() ?? brain.RandomOther() : brain.RandomOther()) is { } b
                ? new BlackmailerPick(b)
                : null,
            nameof(Nominate) => brain.Nomination(),
            nameof(AwardVote) => new AwardVote(brain.AwardChoice()),
            _ => null,
        };
    }

    /// <summary>Насколько подсказки указывают на карту глазами этого бота (для тестов и отладки).</summary>
    public static double Evidence(PlayerView view, CardTags tags, BotMind? mind, string card) =>
        view.Me is { } me ? new Brain(view, me, new Random(0), tags, mind).Evidence(card) : 0;

    /// <summary>Версия по всем рядам: те же улики, характер и мнения, что при голосовании.</summary>
    public static IReadOnlyList<int> Plan(PlayerView view, CardTags tags, BotMind? mind, Random rng,
        Dictionary<string, double>? beliefs = null, List<int>? votesBeforeDiscussionInfluence = null)
    {
        if (view.Me is not { } me) return [];
        // All rows share the same immutable role projection and evidence for this decision.
        var brain = new Brain(view, me, rng, tags, mind);
        return view.Board.Select((row, r) =>
        {
            var candidates = Enumerable.Range(0, row.Cards.Count).ToList();
            var column = brain.RowVote(new VoteStageView(0, VoteStageKind.Row, r, 1, candidates, [])) ?? 0;
            votesBeforeDiscussionInfluence?.Add(brain.PrivateDetectiveVote(r, candidates));
            if (beliefs is not null)
                foreach (var (card, probability) in brain.RowBelief(r)) beliefs[card] = probability;
            return column;
        }).ToList();
    }

    public static string DiscussionSuspicion(PlayerView view, CardTags tags, BotMind mind, Random rng) =>
        view.Me is { } me ? new Brain(view, me, rng, tags, mind).Accusation() : "";

    public static (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Reply(
        PlayerView view, Random rng, CardTags tags, BotMind? mind) =>
        view.Me is { Role: not Role.Ghost } me ? new Brain(view, me, rng, tags, mind).Reply() : null;

    /// <summary>
    /// Ответ на прямой вопрос игрока («Ватсон, почему тайна 2?», «Марпл, кого подозреваешь?»): коротко, по одному ряду
    /// или о подозрениях, а не вся версия заново.
    /// </summary>
    public static (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Answer(
        PlayerView view, Random rng, CardTags tags, BotMind? mind, string who, string question, IReadOnlyList<string> asked) =>
        view.Me is { Role: not Role.Ghost } me && view.Board.Count > 0 ? new Brain(view, me, rng, tags, mind).Answer(who, question, asked) : null;

    /// <summary>
    /// Реплика бота в обсуждении: что он думает об одном ряду, с упоминанием карты; если отправлял письмо —
    /// показывает его («кидал эту») и карты поля, которые им проверял (их может быть несколько).
    /// Команда Убийцы так же уверенно указывает на ложную карту. Призрак молчит.
    /// </summary>
    public static (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Say(PlayerView view, Random rng, CardTags? tags = null, BotMind? mind = null)
    {
        if (view.Me is not { } me || me.Role == Role.Ghost || view.Board.Count == 0)
        {
            return null;
        }

        return new Brain(view, me, rng, tags ?? CardTags.Empty, mind).Say();
    }

    /// <summary>Как <see cref="Reply"/>, плюс то же самое мыслями.</summary>
    public static ((string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes) Line, SpeechIntent? Intent)? ReplyPlanned(
        PlayerView view, Random rng, CardTags tags, BotMind? mind)
    {
        if (view.Me is not { Role: not Role.Ghost } me) return null;
        var brain = new Brain(view, me, rng, tags, mind);
        if (brain.Reply() is not { } line) return null;
        // Шаг 6: ответ, который лишь повторяет мои же карты, — скорее промолчу (ответы без карт — на вопрос или обвинение — остаются).
        if (BotTuning.Current.SpeakOnChange && !brain.HasNews(line) && rng.NextDouble() < brain.SilenceChance()) return null;
        return (line, brain.Intent);
    }

    /// <summary>Как <see cref="Say"/>, плюс то же самое мыслями (<see cref="SpeechIntent"/>) — для живых фраз.</summary>
    public static ((string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes) Line, SpeechIntent? Intent)? SayPlanned(
        PlayerView view, Random rng, CardTags tags, BotMind? mind)
    {
        if (view.Me is not { } me || me.Role == Role.Ghost || view.Board.Count == 0) return null;
        var brain = new Brain(view, me, rng, tags, mind);
        var line = brain.Say();
        // Боты 3.0, этап 5: «думаю, эта» без своих улик о карте, за которую в этом раунде уже сказали двое, —
        // эхо. Человек в такой момент промолчит; стол и так видит согласие.
        if (BotTuning.Current.SkipEcho && brain.Echo(line)) return null;
        // Логика заявлений: свежий вывод («проверили трое — хоть один честен») — вслух, чаще у строгих.
        if (brain.FreshDeduction() is { } deduction && rng.NextDouble() < .3 + .5 * brain.Strictness)
            return ((deduction.Text + " " + line.Text, line.Cards, line.Notes),
                brain.Intent?.With(new Speech.Thought(Speech.ThoughtKind.Deduce, Who: deduction.Who is { } w ? brain.Name(w) : null, Why: deduction.Text)));
        if (brain.Defense() is { } defense)
            // Встревоженный сначала оправдывается — даже если про карты сказать нечего.
            return ((defense.Text + line.Text, line.Cards, line.Notes), brain.Intent?.With(new Speech.Thought(Speech.ThoughtKind.Defense, Who: defense.Who)));
        // Боты 4.0, шаг 6: говорить по поводу. Нет нового (те же карты, что я уже называл, без проверок и обвинений) —
        // скорее промолчу; общительный и встревоженный (меня подозревают) говорят и без повода.
        if (BotTuning.Current.SpeakOnChange && !brain.HasNews(line) && rng.NextDouble() < brain.SilenceChance()) return null;
        return (line, brain.Intent);
    }

    private sealed partial class Brain(PlayerView view, MeView me, Random rng, CardTags tags, BotMind? mind)
    {
        // One immutable role projection per decision: never share scores between players or turns.
        private readonly CardTags.BoardReading _reading = tags.AtTable(view, mind?.Personality);
        private readonly Dictionary<string, double> _evidence = new();
        private readonly Dictionary<string, Dictionary<string, int>> _ranks = new();
        private readonly Dictionary<(int Row, int Column), ulong> _cardPreferences = new();

        // ---------- Характер ----------
        // Без характера (mind == null) бот играет «классически» — как до появления индивидуальностей.
        private bool Classic => mind is null;

        private BotPersonality P => mind?.Personality ?? BotPersonality.Default;

        /// <summary>Похожесть карт глазами этого бота: внимание к смыслу, форме и цвету.</summary>
        private double Sim(string a, string b) => _reading.Similarity(a, b);

        /// <summary>Насколько «не открыли моё письмо» отталкивает от похожих карт.</summary>
        private double NegativeWeight => Classic ? 0.6 : 1.6 * P.Negative;

        /// <summary>Призрак: с какой похожести письмо — подсказка. Рискованный открывает и сомнительные.</summary>
        private double ClueThreshold => Classic ? Hint : 0.28 - 0.16 * P.Risk;

        private double RevealThreshold => Classic ? 0.15 : 0.22 - 0.14 * P.Risk;

        private double RevealFallback => Classic ? .08 : GhostCluePolicy.PlausibleMatch(P.Risk);

        /// <summary>Чёрные: как часто врут о своём письме, голосуют и пишут под ложную карту.</summary>

        private double FakeChance => Classic ? 1 : Spoiler ? Math.Max(.85, Math.Clamp((0.25 + 0.75 * P.Risk) * SizeBoldness, 0, 1))
            : Math.Clamp((0.25 + 0.75 * P.Risk) * SizeBoldness, 0, 1);

        /// <summary>
        /// Боты 3.0, этап 3: как часто чёрный вредит письмом и словами (голос — отдельно, <see cref="FakeChance"/>).
        /// Сообщник по ситуации: Убийцу уже подозревают — играет как мирный (вред выдаст и его, и пользы мало);
        /// подозревают его самого — осторожнее; никого не подозревают — вредит примерно через раз, чтобы потом
        /// было неясно, где он врал; в последнем раунде — смелее.
        /// </summary>
        private double SpoilChance
        {
            get
            {
                if (!Spoiler || !BotTuning.Current.AccompliceSituational) return FakeChance;
                var killer = view.Players.FirstOrDefault(p => p.KnownRole == Role.Killer);
                if (killer is not null && Accused(killer.Id) >= .5) return .15;
                if (Accused(me.Id) >= .5) return .35;
                return view.Round >= view.TotalRounds ? .85 : BotTuning.Current.AccompliceSpoilBase;
            }
        }

        /// <summary>Сообщник-вредитель: ему не страшно попасться, главное — увести стол от истинных карт.</summary>
        private bool Spoiler => !Classic && BotTuning.Current.AccompliceSpoiler && me.Role == Role.Accomplice;

        /// <summary>Эксперт, который бережёт себя от охоты: помогает, но не слишком метко.</summary>
        private bool SubtleExpert => !Classic && BotTuning.Current.ExpertSubtle && me.Role == Role.Expert && Truth is not null;

        /// <summary>
        /// Недоверие к игроку без разбора карт (без Evidence — его можно звать из оценки улик): память, обвинения стола
        /// и «отверг карту, на которую потом указала подсказка». 0 — верю как всем.
        /// </summary>
        private double Distrust(Guid id) => Classic || KillerTeam ? 0
            : BotTuning.Current.SuspectDistrust * (3 * PastSuspicion(id) + 1.5 * Accused(id) + BotTuning.Current.LieDetect * LiedChecks(id));

        private double DistrustFactor(Guid id) => 1 / (1 + Distrust(id));

        private readonly Dictionary<Guid, double> _lies = new();

        /// <summary>
        /// Сколько раз игрок отверг карту («проверял — исчезла» или «исключаю»), на которую затем ясно указала
        /// подсказка Призрака: она — лучшее совпадение подсказки. Так выдают себя чёрные, отметающие истину.
        /// </summary>
        private IEnumerable<ChatOpinion> PublicCuts() =>
            mind!.Opinions.Where(o => o.Public && o.Author != me.Id && !view.Players.Any(p => p.Id == o.Author && p.IsGhost))
                .Where(o => !o.IsCheck || o.ExplicitCut || o.SourceCard is { } source &&
                    ReportedMisses().Any(m => m.Author == o.Author && m.Card == source && (o.Round is null || m.Round == o.Round)))
                .GroupBy(o => (o.Author, o.CardId))
                .Select(g => g.OrderBy(o => o.Round).Last())
                .Where(o => o.Strength < 0 || o.IsCheck);

        // Independent, observable evidence: an exclusive public clue and a small set
        // of players still rejecting its target. A later endorsement retracts a cut.
        private (string Card, string Hint, int Round, Guid[] Authors)? ChallengedClue()
        {
            foreach (var group in PublicCuts().GroupBy(o => o.CardId).OrderByDescending(g => g.Count()))
            {
                var authors = group.Select(o => o.Author).Distinct().ToArray();
                if (authors.Length > BlackCount() || Position(group.Key).Row < 0) continue;
                var best = view.Hints.SelectMany(h => h.Cards.Select(id => (id, h.Round,
                    lead: Sim(id, group.Key) - TopOtherThan(id, group.Key))))
                    .OrderByDescending(h => h.lead).FirstOrDefault();
                if (group.All(o => !o.IsCheck || o.Round >= best.Round) && best.lead > .10 && HintWeight(best.id, group.Key) > .25)
                    return (group.Key, best.id, best.Round, authors);
            }
            return null;
        }

        private double LiedChecks(Guid id)
        {
            if (Classic || mind is null) return 0;
            if (_lies.TryGetValue(id, out var cached)) return cached;
            var sum = 0.0;
            foreach (var o in PublicCuts().Where(o => o.Author == id))
            {
                if (o.IsCheck && o.Round is null) continue;
                // Подсказка указывает именно на эту карту: она — единственное явное лучшее совпадение, а не одна из равных.
                var matches = view.Hints.Where(h => !o.IsCheck || h.Round <= o.Round).SelectMany(h => h.Cards)
                    .Where(h => h != o.SourceCard && Rank(h, o.CardId) == 0)
                    .Select(h => (Weight: HintWeight(h, o.CardId), Lead: Sim(h, o.CardId) - TopOtherThan(h, o.CardId)))
                    .Where(x => x.Lead > .1).Select(x => x.Weight).OrderDescending().ToArray();
                var support = matches.Sum();
                if (support <= .3) continue;
                // Compare the claimed test with independent public signals already available when it was made.
                // A plausible missed letter is accounted for by ClaimLogic; a much weaker test explains little.
                var mismatch = BotTuning.Current.ClaimLogicBlack && o.IsCheck && o.SourceCard is { } src
                    ? Math.Clamp(1 - VanishWeight(src, o.CardId, o.Round!.Value) / matches[0], 0, 1)
                    : 1;
                sum += mismatch * (Math.Min(1, support) + Math.Min(1, matches.Skip(1).Sum()));
            }
            return _lies[id] = sum;
        }

        /// <summary>
        /// Чем больше за столом подозреваемых, тем безопаснее лгать: за маленьким столом ложь видна сразу,
        /// за большим — теряется среди голосов. 1 — как раньше (без поправки).
        /// </summary>
        private double SizeBoldness => BotTuning.Current.KillerSizeAware
            ? Math.Clamp(0.5 + 0.15 * Suspects, 0.7, 1.3) : 1;

        private int Suspects => Math.Max(0, view.Players.Count(p => !p.IsGhost) - 1);

        /// <summary>Сколько карт поля бот «проверяет» одним письмом и читает за одной подсказкой (строгий — 1, широкий — 4).</summary>
        private int MyBreadth => Classic ? 3 : P.CheckBreadth;

        /// <summary>Место карты среди карт поля по похожести на письмо (0 — самая похожая).</summary>
        private int Rank(string letter, string card)
        {
            // Match Checked's stable ordering, including ties. Otherwise a strict
            // reader checks the first card but the Ghost expects every tied card.
            if (!_ranks.TryGetValue(letter, out var ranks))
            {
                ranks = view.Board.SelectMany(r => r.Cards).Where(c => c != letter)
                    .OrderByDescending(c => Sim(letter, c)).Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);
                _ranks[letter] = ranks;
            }
            return ranks.GetValueOrDefault(card, ranks.Count);
        }

        /// <summary>
        /// Сколько подсказка говорит о карте. Строгий читает подсказку только как «одну из самых похожих карт»:
        /// всё, что дальше его ширины, почти не в счёт; широкий видит связь со многим.
        /// </summary>
        private double HintWeight(string hint, string card)
        {
            var s = Sim(hint, card);
            if (Classic || s <= 0)
            {
                return s;
            }

            // Подсказку объясняет самая похожая карта поля: чем дальше карта от неё, тем меньше вклад.
            // Строгий читает узко (сильнее гасит вторые совпадения), широкий — мягче.
            var read = GhostCluePolicy.Read(s, HintTop(hint), Focus);
            return Rank(hint, card) < MyBreadth ? read : read * (1 - P.Strictness);
        }

        private readonly Dictionary<int, LetterReading> _letterReadings = new();

        private LetterReading ReadingBefore(int round)
        {
            if (!_letterReadings.TryGetValue(round, out var reading))
                _letterReadings[round] = reading = new(view, Sim, round);
            return reading;
        }

        private readonly Dictionary<string, double> _hintTops = new();

        /// <summary>
        /// Штраф карте за исчезнувшее письмо. Обычное чтение «объясняет» письмо лучшим совпадением — но для
        /// исчезновения верно другое: Призрак открыл бы письмо ради любой карты, с которой оно связано ясно
        /// (<see cref="GhostCluePolicy.WouldReveal"/>). Кинули животное, на поле несколько животных — под сомнением все.
        /// </summary>
        private double VanishWeight(string letter, string card, int round)
        {
            if (Classic || !BotTuning.Current.VanishedFocus) return Sim(letter, card);
            var reading = ReadingBefore(round);
            var sim = reading.Match(letter, card);
            var top = reading.Top(letter);
            var read = GhostCluePolicy.Read(sim, top, Focus);
            if (sim > 0 && reading.Diversion(letter, card) is not null) return .2 * read;
            if (!BotTuning.Current.VanishWide || sim <= read) return read;
            return GhostCluePolicy.WouldReveal(sim, top) ? sim : read;
        }

        /// <summary>Наибольшее сходство письма с картами поля, кроме самой карты (она в этой проверке — гипотетическая истина).</summary>
        private double TopOtherThan(string letter, string card) =>
            view.Board.SelectMany(r => r.Cards).Where(c => c != letter && c != card).Select(c => Sim(letter, c)).DefaultIfEmpty(0).Max();

        private double Focus => BotTuning.Current.FocusBase + BotTuning.Current.FocusStrict * P.Strictness;

        private double HintTop(string hint)
        {
            if (_hintTops.TryGetValue(hint, out var top)) return top;
            return _hintTops[hint] = view.Board.SelectMany(r => r.Cards).Where(c => c != hint).Select(c => Sim(hint, c)).DefaultIfEmpty(0).Max();
        }

        /// <summary>
        /// Призрак: насколько письмо укажет на истинную улику. Призрак-бот слушает обсуждение — знает, сколько карт
        /// стол «проверяет» одним письмом. Если истинная улика не среди стольких самых похожих карт поля,
        /// игроки её за письмом не увидят — письмо почти бесполезно.
        /// </summary>
        private double GhostScore(string letter, IReadOnlyList<int> truth)
        {
            var truthCards = TruthCards(truth);
            var best = Best(letter, truthCards);
            if (Classic)
            {
                return best;
            }

            var breadth = Math.Max(1, (int)Math.Round(mind!.TableBreadth));
            return truthCards.Any(t => Sim(letter, t) > 0 && Rank(letter, t) < breadth) ? best : best * 0.4;
        }

        private Role? Known(Guid id) => view.Players.FirstOrDefault(p => p.Id == id)?.KnownRole;

        /// <summary>Имя игрока, как его называют за столом: без «Бот».</summary>
        private string? NameOf(Guid id) => mind?.Names.GetValueOrDefault(id) is { } name ? BotNames.Bare(name) : null;

        // A previous deal can break a close tie. KillerRate already smooths short histories.
        private double PastSuspicion(Guid id) =>
            Classic || mind!.History.GetValueOrDefault(id) is not { Games: > 0 } h ? 0 : .13 * P.Memory * Math.Max(0, h.KillerRate - .25);

        private double HistoryTrust(Guid id) => Math.Clamp(1 - PastSuspicion(id) * (1 - P.Compromise), 0, 1);

        private double PastInformed(Guid id) =>
            Classic || mind!.History.GetValueOrDefault(id) is not { Games: > 0 } h ? 0 : P.Memory * Math.Max(0, h.InformedRate - 0.15) * 2;

        /// <summary>
        /// Мнение стола о карте: кто показал её в чате («думаю, эта» — 1, «проверял эту» — 0.5), с доверием к автору.
        /// Компромисс решает, слушать ли и кого: низкий — никого, высокий — даже известную команду Убийцы.
        /// </summary>
        private double Social(string card)
        {
            if (Classic)
            {
                return 0;
            }

            var arguments = new Dictionary<(string?, int), (double Weight, int Count)>();
            foreach (var o in mind!.Opinions.Where(o => o.CardId == card && o.Author != me.Id && !o.IsCheck))
            {
                var trust = Known(o.Author) is { } r && r.IsKillerTeam() && !KillerTeam ? P.Compromise * 0.5 : 1;
                trust *= Trust(o.Author);
                trust /= 1 + ChatContrarian(o.Author) * (1 - P.Compromise * 0.5);
                var argument = o.SourceCard is null ? 1 : .5 + .5 * Sim(o.SourceCard, card);
                var key = (o.SourceCard, Math.Sign(o.Strength));
                var previous = arguments.GetValueOrDefault(key);
                arguments[key] = (previous.Weight + o.Strength * trust * mind.TrustMultiplier(o.Author) * argument * Recall(o.Round, .3), previous.Count + 1);
            }

            // Repeating the same reason samples confidence in one argument. Distinct source cards add evidence.
            return arguments.Values.Sum(a => a.Weight / a.Count);
        }

        /// <summary>
        /// Насколько стол обвиняет игрока: сумма обвинений из чата с доверием к их авторам. Сговорчивый
        /// прислушивается сильнее, упрямый — почти не слушает; слова известной команды Убийцы — со скидкой.
        /// </summary>
        private double Accused(Guid id)
        {
            if (Classic)
            {
                return 0;
            }

            double sum = 0;
            foreach (var a in mind!.AccusationList.Where(a => a.Target == id && a.Author != me.Id))
            {
                var trust = Known(a.Author) is { } r && r.IsKillerTeam() && !KillerTeam ? 0.3 * P.Compromise : 1;
                trust *= HistoryTrust(a.Author);
                sum += a.Strength * trust * mind.TrustMultiplier(a.Author);
            }

            return sum * (0.05 + 0.95 * P.Compromise);
        }

        /// <summary>
        /// Подозрительное поведение в чате: игрок советует карты, которые плохо сходятся с подсказками
        /// (по моей оценке; Эксперт и команда Убийцы сверяют с истиной). Чем больше — тем подозрительнее.
        /// </summary>
        private double ChatContrarian(Guid id)
        {
            if (Classic)
            {
                return 0;
            }

            // Главное — последняя версия игрока: что он отстаивает сейчас, а не что говорил раунд назад.
            var k = BotTuning.Current.LatestVersionWeight;
            var all = Contrary(mind!.Opinions.Where(o => o.Author == id && !o.IsCheck && o.Strength != 0));
            var latest = mind.LatestOf(id);
            return latest.Count == 0 || k <= 0 ? all : (1 - k) * all + 2 * k * Contrary(latest);
        }

        /// <summary>Насколько мнения расходятся с уликами (по моей оценке; Эксперт и команда Убийцы сверяют с истиной).</summary>
        private double Contrary(IEnumerable<ChatOpinion> opinions)
        {
            var count = 0.0;
            foreach (var o in opinions)
            {
                var (row, column) = Position(o.CardId);
                if (row < 0)
                {
                    continue;
                }

                if (Truth is { } truth && (me.Role == Role.Expert || KillerTeam))
                {
                    var supportsTruth = truth[row] == column;
                    if (supportsTruth != (o.Strength > 0)) count += Math.Abs(o.Strength);
                    continue;
                }

                var best = view.Board[row].Cards.Max(Evidence);
                var score = Evidence(o.CardId);
                // Rejecting one of several equally plausible cards is legitimate disagreement.
                // A negative opinion is evidence against its author only for a clear leader.
                var rejectsClearLeader = o.Strength < 0 && score > 0.15 &&
                    score - view.Board[row].Cards.Where(c => c != o.CardId).Select(Evidence).DefaultIfEmpty(0).Max() > 0.15;
                if ((o.Strength > 0 && best - score > 0.15) || rejectsClearLeader)
                {
                    count += Math.Abs(o.Strength) * 0.6;
                }
            }

            return count;
        }

        private (int Row, int Column) Position(string card)
        {
            for (var r = 0; r < view.Board.Count; r++)
            {
                for (var c = 0; c < view.Board[r].Cards.Count; c++)
                {
                    if (view.Board[r].Cards[c] == card)
                    {
                        return (r, c);
                    }
                }
            }

            return (-1, -1);
        }

        /// <summary>Итоговое подозрение к игроку: память, чужие обвинения и странные советы в чате.</summary>
        private double Suspicion(Guid id) => 3 * PastSuspicion(id) + 1.5 * Accused(id) +
            (0.5 + P.Strictness) * ChatContrarian(id) + Contrarian(id) - .25 * (mind?.AffinityBias(id) ?? 0) +
            (KillerTeam ? 0 : BotTuning.Current.LieDetect * LiedChecks(id) + ClaimConflict(id) + UnclearLetters(id) + MissingCheck(id) + UnexplainedReveal(id));

        /// <summary>
        /// Два игрока назвали своим одно письмо — один из них точно врёт: подозрение обоим. Если назвали моё письмо —
        /// врёт он наверняка.
        /// </summary>
        private bool RepeatedClaim(Guid id) => !Classic && PublicReports().Where(c => c.Author == id)
            .GroupBy(c => c.Card).Any(g => g.Select(c => c.Round).Distinct().Count() > 1);

        private double ClaimConflict(Guid id)
        {
            if (Classic || mind is null) return 0;
            var theirs = PublicReports().Where(c => c.Author == id).ToList();
            if (theirs.Any(c => me.Letters.Any(l => l.CardId == c.Card && l.Round == c.Round))) return 3;
            // Одну и ту же карту назвал своим письмом в разных раундах — так не бывает: брошенное письмо в руку не возвращается.
            if (RepeatedClaim(id)) return 3;
            return theirs.Any(c => PublicReports().Any(o => o.Card == c.Card && o.Author != id)) ? 1.2 : 0;
        }

        private string CardName(string card)
        {
            var (r, c) = Position(card);
            if (r < 0) return "письмо";
            var category = view.Board[r].Category switch {
                Category.Motive => "мотив", Category.Place => "место", Category.Method => "способ", _ => "тайна" };
            return $"{category} {c + 1}";
        }

        private string Connection(string from, string to) => _reading.Explain(from, to);

        public (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Reply()
        {
            if (Classic) return null;
            var candidates = view.Players.Where(p => p.Id != me.Id && !p.IsGhost).ToList();
            double SuspectScore(Guid id) => Suspicion(id) + ReportSuspicion(id);
            var ally = candidates.Where(p => Known(p.Id) is not { } role || !role.IsKillerTeam())
                .Select(p => (Player: p, Opinion: mind!.Opinions.FirstOrDefault(o => o.Author == p.Id && o.Public && !o.IsCheck &&
                    o.Strength > 0 && Evidence(o.CardId) > 0.1)))
                .Where(x => x.Opinion is not null && ChatContrarian(x.Player.Id) == 0 && SuspectScore(x.Player.Id) < 0.6)
                .OrderByDescending(x => Evidence(x.Opinion!.CardId)).FirstOrDefault();
            if (ally.Opinion is null || NameOf(ally.Player.Id) is not { } name) return null;
            var card = ally.Opinion.CardId;
            var text = $"{name}, твоя версия «{CardName(card)}» сходится с подсказками; пока считаю тебя мирным. ";
            var who = BotNames.Bare(name);
            List<Thought> thoughts = [new(ThoughtKind.Agree, CardName(card), who), new(ThoughtKind.Trust, Who: who)];
            var suspect = candidates.Where(p => p.Id != ally.Player.Id && HasCurrentEvidence(p.Id) && (Known(p.Id) is null || Known(p.Id)!.Value.IsKillerTeam()))
                .OrderByDescending(p => SuspectScore(p.Id)).FirstOrDefault();
            _accused = null;
            if (suspect is not null && SuspectScore(suspect.Id) >= 1.3 - 0.9 * P.Risk && NameOf(suspect.Id) is { } target)
            {
                text += $"Подозреваю, что {target} из чёрных: {RoleReason(suspect.Id)}. Предлагаю вместе голосовать против него.";
                _accused = new Thought(ThoughtKind.Accuse, Who: BotNames.Bare(target), Why: RoleReason(suspect.Id), Strength: .6);
                thoughts.AddRange([_accused, new Thought(ThoughtKind.VoteAgainst, Who: BotNames.Bare(target))]);
            }
            else
            {
                text += $"Предлагаю поддержать «{CardName(card)}». Какие ещё улики подтверждают нашу версию?";
                thoughts.Add(new Thought(ThoughtKind.Support, CardName(card)));
            }
            var (row, column) = Position(card);
            Intent = new SpeechIntent(Mood(), thoughts, row < 0 ? new TableSituation(view.Round, view.TotalRounds, 0, 0, 0) : Situation(row, column));
            // #309: живой ответ добавляет своё — карту другого ряда, которую я ещё не называл, с доводом из подсказок.
            if (BotTuning.Current.ReplyAddsOwn && (!KillerTeam || BotTuning.Current.ReplyAddsOwnBlack) && OwnAddition(row) is { } extra)
            {
                text = text.TrimEnd() + " " + extra.Text;
                thoughts.Add(new Thought(ThoughtKind.Version, CardName(extra.Card)));
                return (text, new[] { card, extra.Card }, new[] { "думаю, эта", "думаю, эта" });
            }
            return (text, new[] { card }, new[] { "думаю, эта" });
        }

        /// <summary>
        /// Своя добавка к ответу: в ряду, о котором я ещё не говорил, — лучшая для меня карта (чёрный — не истина),
        /// если её поддерживает подсказка. Ряд выбирается мягко по уверенности.
        /// </summary>
        private (string Text, string Card)? OwnAddition(int skipRow)
        {
            var said = (mind?.OwnSaid ?? []).Select(o => o.CardId).ToHashSet();
            var rows = Enumerable.Range(0, view.Board.Count)
                .Where(r => r != skipRow && view.Board[r].Cards.All(c => !said.Contains(c))).ToList();
            if (rows.Count == 0) return null;
            var row = rows.OrderByDescending(r => Certainty(r) + Gumbel(.15)).First();
            var options = Enumerable.Range(0, view.Board[row].Cards.Count).Where(c => !KillerTeam || Truth is null || Truth[row] != c).ToList();
            var card = Card(row, BestColumn(row, options));
            var hint = view.Hints.SelectMany(h => h.Cards.Select((id, i) => (Id: id, h.Round, Number: i + 1)))
                .OrderByDescending(h => HintWeight(h.Id, card)).FirstOrDefault();
            if (hint.Id is null || HintWeight(hint.Id, card) <= .01) return null;
            return ($"И от себя: {CardName(card)} — {BotDiscussion.HintRef(hint.Round, hint.Number)}: {Connection(hint.Id, card)}.", card);
        }

        public (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? Answer(string who, string question, IReadOnlyList<string> asked)
        {
            if (Classic) return null;
            var call = BotNames.Bare(who);
            var lower = question.ToLowerInvariant();
            if ((lower.Contains("кого") && (lower.Contains("подозр") || lower.Contains("убийц"))) || lower.Contains("кто убийца") || lower.Contains("кто из чёрных") || lower.Contains("кто из черных"))
            {
                var accusation = Accusation().Trim();
                // Подозревает самого спросившего — так и говорит, а не о нём в третьем лице.
                if (accusation.Contains(call, StringComparison.Ordinal))
                {
                    var motive = accusation.IndexOf(": ", StringComparison.Ordinal) is var at and > 0
                        ? accusation[(at + 2)..].TrimEnd('.').Replace("его версия", "твоя версия").Replace("его голоса", "твои голоса") : null;
                    return ($"{call}, если честно — тебя{(motive is null ? "" : $": {motive}")}. Ты у меня главный подозреваемый, {call}.", [], []);
                }
                return (accusation.Length == 0
                    ? $"{call}, пока никого всерьёз не подозреваю — мало данных."
                    : $"{call}, {char.ToLowerInvariant(accusation[0])}{accusation[1..]}", [], []);
            }

            var askedCard = asked.FirstOrDefault(c => Position(c).Row >= 0);
            var row = askedCard is not null ? Position(askedCard).Row : -1;
            if (row < 0)
                foreach (var (word, category) in new[] { ("мотив", Category.Motive), ("мест", Category.Place), ("способ", Category.Method), ("тайн", Category.Secret) })
                {
                    var found = view.Board.Select((b, i) => (b, i)).FirstOrDefault(x => x.b.Category == category);
                    if (lower.Contains(word) && found.b is not null) { row = found.i; break; }
                }
            if (row < 0) row = Enumerable.Range(0, view.Board.Count).OrderByDescending(r => Certainty(r) + Noise()).First();
            // Чёрные и тут не выдают истину.
            var options = Enumerable.Range(0, view.Board[row].Cards.Count).Where(c => !KillerTeam || Truth is null || Truth[row] != c).ToList();
            var card = Card(row, BestColumn(row, options));
            var hint = TableReasoning.SupportingHint(view, _reading, P, card);
            var supported = hint.Id is not null || TableReasoning.HasPrivateSupport(RowBelief(row)[card], view.Board[row].Cards.Count);
            var reason = hint.Id is not null
                ? $"{BotDiscussion.HintRef(hint.Round, hint.Number)}: {Connection(hint.Id, card)}"
                : supported ? "по совокупности улик эта карта стала вероятнее" : "прямых улик нет, скорее чутьё";
            var why = System.Text.RegularExpressions.Regex.IsMatch(lower, @"почему|зачем|с чего|отчего");
            // «Подсказка р.1 №2» остаётся с большой буквы — так её узнают чат и озвучка.
            var because = reason.StartsWith("Подсказка", StringComparison.Ordinal) || reason.StartsWith("Зацепка", StringComparison.Ordinal)
                ? reason : $"{char.ToLowerInvariant(reason[0])}{reason[1..]}";
            var where = CardName(card);
            var text = why
                ? askedCard is null || askedCard == card
                    ? $"{call}, {where}: {because}."
                    : $"{call}, я как раз не за неё: {where} лучше. {char.ToUpperInvariant(reason[0])}{reason[1..]}."
                : askedCard is null
                    ? $"{call}, я за {where}. {char.ToUpperInvariant(reason[0])}{reason[1..]}."
                    : askedCard == card
                        ? $"{call}, да, {where} — {because}."
                        : $"{call}, нет, я бы взял другую — {where}. {char.ToUpperInvariant(reason[0])}{reason[1..]}.";
            var cards = new List<string> { card };
            var notes = new List<string> { supported ? "думаю, эта" : TableReasoning.Tentative };
            if (askedCard is not null && askedCard != card)
            {
                cards.Add(askedCard);
                notes.Add("не эта");
            }

            return (text, cards, notes);
        }

        /// <summary>Своя оценка карт ряда, смешанная с мнением стола в доле компромисса.</summary>
        private double Blend(int row, int column, IReadOnlyList<int> columns)
        {
            var card = Card(row, column);
            var compromise = P.Compromise;
            // Сам не уверен (две лучшие карты почти равны) — сильнее держусь общего мнения стола,
            // чтобы мирные не разбрелись по разным картам.
            var sorted = columns.Select(c => ChoiceEvidence(Card(row, c))).OrderByDescending(x => x).Take(2).ToList();
            if (!Classic && !KillerTeam && sorted.Count > 1 && sorted[0] - sorted[1] < BotTuning.Current.UnsureFollow)
                compromise = Math.Max(compromise, .8);
            // The private term is the log weight used in RowBelief. Trust-weighted testimony
            // adds evidence on that scale; a lone guess retains its small absolute weight.
            // Several players can repeat the same reading of one clue. Measure the independent
            // evidence first, then let consensus resolve uncertainty between close versions.
            var margin = sorted.Count < 2 ? 0 : Beta * (sorted[0] - sorted[1]);
            var echoes = mind?.Opinions.Where(o => !o.IsCheck && o.Strength > 0 && view.Board[row].Cards.Contains(o.CardId))
                .GroupBy(o => o.CardId).Select(g => g.Select(o => o.Author).Distinct().Count() - 1).DefaultIfEmpty().Max() ?? 0;
            var socialWeight = compromise / (1 + margin * echoes / (1 + echoes));
            return (1 - .8 * socialWeight) * Beta * ChoiceEvidence(card) + socialWeight * Social(card);
        }

        private bool KillerTeam => me.Role.IsKillerTeam();

        private IReadOnlyList<int>? Truth => view.Truth;

        private string Card(int row, int column) => view.Board[row].Cards[column];

        private double Noise() => rng.NextDouble() * 1e-6;

        /// <summary>
        /// Боты 4.0, шаг 4: забывание сказанного в чате. Подсказки лежат на столе и не забываются, а слова
        /// прошлых раундов уплывают: вес = e^(−возраст / срок), срок = (1 + 3·память) × (1 + 2·заметность) раундов.
        /// Яркое (чужое исчезнувшее письмо — .6) помнится дольше рутины («думаю, эта» — .3).
        /// </summary>
        private double Recall(int? round, double salience)
        {
            if (!BotTuning.Current.Forgetting || Classic || round is not { } r) return 1;
            var age = Math.Max(0, view.Round - r);
            // Пол: старое не исчезает совсем — свежее лишь весит больше (ближе к людям, чем стирание).
            var floor = BotTuning.Current.RecallFloor;
            return floor + (1 - floor) * Math.Exp(-age / ((1 + 3 * P.Memory) * (1 + 2 * salience)));
        }

        /// <summary>Шум Гумбеля с температурой t: argmax(u + шум) — выбор по softmax(u / t). Для разовых решений (голос).</summary>
        private double Gumbel(double t) => t <= 0 ? 0 : -t * Math.Log(-Math.Log(Math.Clamp(rng.NextDouble(), 1e-12, 1 - 1e-12)));

        /// <summary>
        /// Боты 4.0, шаг 3: полезность голоса за Убийцу. Цель роли — P(Убийца) по модели игроков; социальное —
        /// сговорчивый тянется к тому, кого называет стол (так голоса сходятся, как у людей). Выбор — мягкий
        /// (<see cref="Soft"/>): близкие кандидаты делят голоса по характеру, а не по броску монеты.
        /// </summary>
        private double VoteUtility(Guid candidate)
        {
            var accusations = mind?.AccusationList.Where(a => a.Author != me.Id).ToList() ?? [];
            // Голос стола — с доверием к каждому, кто обвиняет: слова ненадёжного не тянут.
            var total = accusations.Sum(a => a.Strength * Trust(a.Author));
            var share = total <= 0 ? 0 : accusations.Where(a => a.Target == candidate).Sum(a => a.Strength * Trust(a.Author)) / Math.Max(1, total);
            return Killer(candidate) + BotTuning.Current.VoteConformity * P.Compromise * share;
        }

        /// <summary>
        /// Боты 4.0, шаг 3: мягкий выбор. argmax(полезность + T·Гумбель) — это выбор по softmax(полезность / T):
        /// ясный лучший ход берётся почти всегда, а из близких — то один, то другой. Шум детерминирован по
        /// (партия, бот, раунд, что выбираем): в одном раунде бот не передумывает между репликой и голосом,
        /// но в разных раундах и у разных ботов выбор разный. T — из характера (вариативность).
        /// </summary>
        private double Soft(string what, double scale)
        {
            var t = BotTuning.Current.SoftTemp * scale * (.4 + P.Variability) * AffectTemperature();
            if (t <= 0 || Classic) return 0;
            var key = $"soft-v1:{view.GameId:N}:{me.Id:N}:{view.Round}:{what}";
            var u = (BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key))) >> 11) * (1.0 / (1UL << 53));
            return -t * Math.Log(-Math.Log(Math.Clamp(u, 1e-12, 1 - 1e-12)));
        }

        // Resolve exact ties consistently across discussion, voting and process restarts.
        // Only public game/card identity and this bot's identity enter the preference.
        private ulong CardPreference(int row, int column)
        {
            if (_cardPreferences.TryGetValue((row, column), out var preference)) return preference;
            var key = $"card-tie-v1:{view.GameId:N}:{me.Id:N}:{row}:{Card(row, column)}";
            return _cardPreferences[(row, column)] = BinaryPrimitives.ReadUInt64LittleEndian(
                SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }

        /// <summary>Насколько подсказки указывают на карту: сходство с открытыми письмами минус сходство с моими исчезнувшими.</summary>
        public double Evidence(string card)
        {
            if (_evidence.TryGetValue(card, out var score)) return score;
            var value = BaseEvidence(card);
            var reportedPenalty = NegativeWeight * OthersVanished(card);
            // Пока считается модель игроков, логика ещё не готова — не запоминаем промежуточное.
            if (LogicOn && (_computingBlack || _inLogic)) return value - reportedPenalty;
            // Логика заявлений — поправкой к прежнему учёту чужих писем: кто из говоривших мог быть честным.
            // (Как замена прежнему учёту она проигрывала в сериях: 41→35 % побед за 6 игроков.)
            if (LogicOn && BotTuning.Current.ClaimLogicWeight > 0 && Logic() is { } logic)
            {
                // These are the same reports the role model has just evaluated. When the
                // clue-only posterior already singles out this card, defer to its trust-weighted update.
                reportedPenalty *= 1 - logic.Prior.GetValueOrDefault(card);
                var shift = Math.Log(Math.Max(1e-4, logic.Truth.GetValueOrDefault(card)) / Math.Max(1e-4, logic.Prior.GetValueOrDefault(card, 1)));
                value += BotTuning.Current.ClaimLogicWeight * Math.Clamp(shift, -6, 3) / Beta;
            }
            value -= reportedPenalty;
            // Пока строится общая теория, нужны улики без неё — не запоминаем.
            if (_inTheory) return value;
            // Общая теория: все подсказки вместе, каждая должна объясняться истиной хоть одного ряда (BotPlayer.Theory).
            if (TheoryOn && Theory() is { } theory)
            {
                var shift = Math.Log(Math.Max(1e-4, theory.Truth.GetValueOrDefault(card)) / Math.Max(1e-4, theory.Before.GetValueOrDefault(card, 1)));
                value += BotTuning.Current.TheoryWeight * Math.Clamp(shift, -6, 4) / Beta;
            }
            return _evidence[card] = value;
        }

        /// <summary>
        /// Чужие исчезнувшие письма: игрок сказал, каким письмом проверял карту, а письма среди открытых нет.
        /// Слабее своего (могут соврать) и с доверием к автору.
        /// </summary>
        private double OthersVanished(string card)
        {
            if (Classic || KillerTeam || BotTuning.Current.OthersVanished <= 0) return 0;
            return BotTuning.Current.OthersVanished * ReportedMisses().Sum(report =>
                Trust(report.Author) * VanishWeight(report.Card, card, report.Round) * OutshoneFactor(report.Card, report.Round, card)
                * Recall(report.Round, .6));
        }

        /// <summary>
        /// Призрак в том раунде выложил подсказку, которая ведёт к карте не хуже исчезнувшего письма: он просто выбрал
        /// лучшую — карту не отвергаем. Возвращает, во сколько ослабить штраф (1 — не ослаблять).
        /// </summary>
        private double OutshoneFactor(string letter, int? round, string card) =>
            Outshone(letter, round, card) ? BotTuning.Current.Outshone : 1;

        private string? Diversion(string letter, int? round, string card) =>
            Classic || round is null ? null : ReadingBefore(round.Value).Diversion(letter, card);

        private string? OutshoneBy(string letter, int? round, string card)
        {
            if (Classic || round is null) return null;
            return ReadingBefore(round.Value).BetterReveal(letter, card,
                view.Hints.Where(h => h.Round == round).SelectMany(h => h.Cards));
        }

        private bool Outshone(string letter, int? round, string card) => OutshoneBy(letter, round, card) is not null;

        // A vote proposes one complete solution. Compare changing this row while keeping the other
        // proposed cards. RowBelief still marginalizes over all possibilities for investigation.
        private double ChoiceEvidence(string card)
        {
            if (!TheoryOn || Theory() is not { } theory || !theory.VoteLogOdds.TryGetValue(card, out var joint))
                return Evidence(card);
            var weight = BotTuning.Current.TheoryWeight;
            return ((1 - weight) * Math.Log(Math.Max(1e-9, theory.Before[card])) + weight * joint) / Beta;
        }

        private bool InChosenVersion(int row, int column) => BotTuning.Current.TheoryWeight > 0 &&
            _theory is { VoteLogOdds.Count: > 0 } theory && theory.Best[row] == Card(row, column);

        /// <summary>Лучший столбец ряда по подсказкам (среди кандидатов, если заданы).</summary>
        public int BestColumn(int row, IReadOnlyList<int>? candidates)
        {
            var columns = candidates ?? Enumerable.Range(0, view.Board[row].Cards.Count).ToList();
            return columns.OrderByDescending(c => ChoiceEvidence(Card(row, c)) + Soft("card:" + Card(row, c), BotTuning.Current.SoftCards))
                .ThenByDescending(c => InChosenVersion(row, c))
                .ThenByDescending(c => Evidence(Card(row, c)))
                .ThenBy(c => CardPreference(row, c)).ThenBy(c => c).First();
        }

        public int? RowVote(VoteStageView stage)
        {
            var candidates = stage.CandidateColumns;
            if (candidates.Count == 0)
            {
                return null;
            }

            if (Truth is { } truth)
            {
                var real = truth[stage.Row];
                if (!KillerTeam && candidates.Contains(real))
                {
                    // Эксперт со стопроцентной точностью — первая цель охоты. Там, где стол и без него видит истину,
                    // он иногда голосует мимо, чтобы точность выглядела как у внимательного детектива.
                    if (SubtleExpert && ClearTruth(stage.Row, candidates) && ExpertAccuracy(1) > .7 && rng.NextDouble() < .6)
                    {
                        var miss = candidates.Where(c => c != real).OrderByDescending(c => Evidence(Card(stage.Row, c))).ThenBy(c => CardPreference(stage.Row, c)).FirstOrDefault(-1);
                        if (miss >= 0) return miss;
                    }
                    return real;
                }

                // Стол и так склоняется к ложной карте — чёрному выгоднее голосовать вместе со всеми, а не выделяться
                // своей «особой» версией: в «Кто Убийца?» видно, кто за что голосовал по рядам.
                if (KillerTeam && !Classic && BotTuning.Current.KillerFollowWrong && TableChoice(stage.Row, candidates) is { } table && table != real)
                {
                    return table;
                }

                // Ряд, где стол и так ясно видит истину: голос против выдаст, а исход не изменит — голосуем «как все».
                if (KillerTeam && !Classic && BotTuning.Current.KillerBlend && candidates.Contains(real) && ClearTruth(stage.Row, candidates)
                    && rng.NextDouble() < (Spoiler ? .3 : BotTuning.Current.KillerBlendChance))
                {
                    return real;
                }

                // Уводим голоса: самая убедительная на вид, но ложная карта. Осторожный иногда голосует
                // «как все», чтобы не выделяться.
                if (KillerTeam && (Classic || rng.NextDouble() < FakeChance))
                {
                    var fakes = candidates.Where(c => c != real).ToList();
                    if (fakes.Count > 0)
                    {
                        return fakes.OrderByDescending(c => Evidence(Card(stage.Row, c))).ThenBy(c => CardPreference(stage.Row, c)).ThenBy(c => c).First();
                    }
                }
            }

            if (Classic)
            {
                return BestColumn(stage.Row, candidates);
            }

            // Шантажисту выгодно нераскрытое дело: иногда голосует за вторую по уликам карту, а свою лучшую
            // версию бережёт для финала — его не ищут, и улики он называет сам.
            if (me.Role == Role.Blackmailer && candidates.Count > 1 && rng.NextDouble() < BotTuning.Current.BlackmailerSpoil * (0.3 + 0.4 * P.Risk))
            {
                return candidates.OrderByDescending(c => Evidence(Card(stage.Row, c))).ThenBy(c => CardPreference(stage.Row, c)).Skip(1).First();
            }

            return RankVote(stage.Row, candidates, c => Blend(stage.Row, c, candidates));
        }

        // Keep the same checks, joint theory and tie-breakers. Only the final influence of other players' votes is removed.
        public int PrivateDetectiveVote(int row, IReadOnlyList<int> candidates) => Classic ? BestColumn(row, candidates)
            : RankVote(row, candidates, c => ChoiceEvidence(Card(row, c)));

        private int RankVote(int row, IReadOnlyList<int> candidates, Func<int, double> score) =>
            candidates.OrderByDescending(score).ThenByDescending(c => InChosenVersion(row, c))
                .ThenByDescending(c => Evidence(Card(row, c))).ThenBy(c => CardPreference(row, c)).ThenBy(c => c).First();

        /// <summary>Карта ряда, за которую, судя по чату, стол (кроме команды Убийцы) голосует охотнее всего; null — мнений нет.</summary>
        private int? TableChoice(int row, IReadOnlyList<int> candidates)
        {
            if (mind is null) return null;
            var team = view.Players.Where(p => p.Id == me.Id || (p.KnownRole is { } r && r.IsKillerTeam())).Select(p => p.Id).ToHashSet();
            var votes = candidates.Select(c => (Column: c, Weight: mind.Opinions
                    .Where(o => !o.IsCheck && !team.Contains(o.Author) && o.CardId == Card(row, c)).Sum(o => o.Strength)))
                .Where(x => x.Weight > 0).OrderByDescending(x => x.Weight).ToList();
            if (votes.Count == 0) return null;
            // Явного лидера нет — не за кем «прятаться».
            return votes.Count > 1 && votes[0].Weight - votes[1].Weight < .5 ? null : votes[0].Column;
        }

        private double FakeVanishChance => BotTuning.Current.KillerSizeAware
            ? Math.Max(BotTuning.Current.KillerFakeVanish, Math.Clamp((Suspects - 3) / 2.0, 0, 1))
            : BotTuning.Current.KillerFakeVanish;

        /// <summary>Отрыв истины от лучшей ложной карты ряда по публичным подсказкам.</summary>
        private double TruthMargin(int row)
        {
            if (Truth is not { } truth) return 0;
            var real = Evidence(Card(row, truth[row]));
            return real - Enumerable.Range(0, view.Board[row].Cards.Count).Where(c => c != truth[row]).Select(c => Evidence(Card(row, c))).DefaultIfEmpty(0).Max();
        }

        /// <summary>Истина — явный лидер ряда по публичным подсказкам: отрыв от лучшей ложной больше, чем могут сдвинуть слова.</summary>
        private bool ClearTruth(int row, IReadOnlyList<int>? candidates = null)
        {
            if (Truth is not { } truth) return false;
            var columns = candidates ?? Enumerable.Range(0, view.Board[row].Cards.Count).ToList();
            var real = Evidence(Card(row, truth[row]));
            var fake = columns.Where(c => c != truth[row]).Select(c => Evidence(Card(row, c))).DefaultIfEmpty(double.MinValue).Max();
            return real - fake > BotTuning.Current.KillerClearMargin;
        }

        public Guid? SuspectVote(VoteStageView stage)
        {
            var candidates = stage.CandidateSuspects.Where(s => s != me.Id).ToList();
            if (candidates.Count == 0)
            {
                return null;
            }


            // Шантажисту, как и команде Убийцы, раскрытое дело невыгодно.
            if (!KillerTeam && me.Role != Role.Blackmailer)
            {
                // Свидетель (и все, кто знает Убийцу) голосует за него; остальные — не за тех, чья невиновность известна.
                var killer = candidates.FirstOrDefault(c => Known(c) == Role.Killer);
                if (killer != Guid.Empty)
                {
                    return killer;
                }

                // Призрак в списке кандидатов означает «Убийцы нет» (Озон на четверых).
                var unknown = candidates.Where(c => Known(c) is null || Known(c) == Role.Ghost || Known(c)!.Value.IsKillerTeam()).ToList();
                if (unknown.Count > 0)
                {
                    candidates = unknown;
                }

                // Подозреваем того, кто чаще других голосовал против карт, на которые указывают подсказки.
                // Память добавляет подозрение тем, кто часто бывал Убийцей в прошлых партиях с ботом.
                // Подозрения: память о прошлых партиях, обвинения стола и странные советы в чате.
                if (BotTuning.Current is { RoleModel: true, RoleModelVote: true, VoteUtility: true })
                    return candidates.OrderByDescending(c => VoteUtility(c) + Gumbel(BotTuning.Current.VoteTemp * (.4 + P.Variability))).First();
                return BotTuning.Current is { RoleModel: true, RoleModelVote: true }
                    ? candidates.OrderByDescending(c => rng.NextDouble() * 0.3 + Killer(c)).First()
                    : candidates.OrderByDescending(c => rng.NextDouble() * 0.5 + Suspicion(c)).First();
            }
            else
            {
                var outsiders = candidates.Where(c => Known(c) is not { } r || !r.IsKillerTeam()).ToList();
                if (outsiders.Count > 0)
                {
                    candidates = outsiders;
                }
            }

            return candidates[rng.Next(candidates.Count)];
        }

        public string? FirstClue()
        {
            if (!Classic) return GhostCluePolicy.Choose(view, tags, mind!, me.Hand, letters: false).FirstOrDefault() ?? GhostCluePolicy.FirstClueFallback(view, tags, mind!, me.Hand);
            if (Truth is not { } truth || me.Hand.Count == 0)
            {
                return null;
            }

            if (tags.Count == 0)
            {
                return rng.Next(2) == 0 ? null : me.Hand[rng.Next(me.Hand.Count)];
            }

            var (card, score) = me.Hand.Select(h => (h, GhostScore(h, truth))).MaxBy(x => x.Item2 + Noise());
            return score >= ClueThreshold ? card : null;
        }

        public IReadOnlyList<string> HintsToReveal()
        {
            var mailbox = view.MailboxForGhost ?? [];
            if (!Classic) return GhostCluePolicy.Choose(view, tags, mind!, mailbox);
            // Без тегов похожесть не оценить — открываем наугад от нуля до всех писем.
            if (Truth is not { } truth || mailbox.Count == 0 || tags.Count == 0)
            {
                return mailbox.OrderBy(_ => rng.Next()).Take(rng.Next(0, mailbox.Count + 1)).ToList();
            }

            // Открываем все письма, похожие на истинные улики (их может быть сколько угодно — или ни одного).
            var scored = mailbox.Select(l => (l, s: GhostScore(l, truth) + Noise())).OrderByDescending(x => x.s).ToList();
            var good = scored.Where(x => x.s >= RevealThreshold).Select(x => x.l).ToList();
            if (good.Count == 0 && scored[0].s >= RevealFallback && rng.Next(3) > 0)
            {
                good.Add(scored[0].l);
            }

            return good;
        }

        public IReadOnlyList<string> Letters(int count)
        {
            if (me.Hand.Count == 0)
            {
                return [];
            }

            string target;
            if (me.Role == Role.Ghost && mind is not null && Truth is { } ghostTruth)
            {
                // Only the chosen cards enter the mailbox. Plan which ones would actually help
                // the table if opened; the Ghost has no reason to probe a hypothetical truth.
                var clues = GhostCluePolicy.Choose(view, tags, mind, me.Hand, letters: false);
                var real = ghostTruth.Select((c, r) => Card(r, c)).ToList();
                return clues.Concat(me.Hand.Except(clues).OrderBy(h => Best(h, real))).Take(count).ToList();
            }
            if (KillerTeam && mind is not null && Truth is { } knownTruth)
            {
                var table = Model();
                var conceal = SpoilChance;
                var before = table.TruthScore(knownTruth);
                var publicReading = ReadingBefore(view.Round);
                var trueCards = view.Board.Select((row, r) => row.Cards[knownTruth[r]]).ToHashSet();
                var decoys = view.Board.SelectMany(r => r.Cards).Where(c => !trueCards.Contains(c)).ToArray();
                var clearRows = BotTuning.Current.KillerClearRows
                    ? Enumerable.Range(0, view.Board.Count).Select(r => Math.Clamp(Certainty(r), 0, 1)).ToArray() : [];
                double Utility(string h)
                {
                    var reveal = table.RevealChance(h, knownTruth);
                    var open = table.With(h, true);
                    // A lost letter stays private. An opened one shifts everyone's theory.
                    var safeProbe = clearRows.Select((confidence, r) => confidence * Best(h,
                        view.Board[r].Cards.Where((_, c) => c != knownTruth[r]))).DefaultIfEmpty().Max();
                    var pointsToTruth = trueCards.Max(c => publicReading.Match(h, c));
                    var pointsAway = decoys.Select(c => publicReading.Match(h, c)).DefaultIfEmpty().Max();
                    var giveaway = reveal * Math.Max(0, pointsToTruth - pointsAway);
                    var misdirection = reveal * (before - open.TruthScore(knownTruth)) + (1 - reveal) * safeProbe;
                    var cover = table.InfoGain(h);
                    var exposure = BotLetterTactics.Exposure(view, mind, h);
                    return conceal * misdirection + (1 - conceal) * cover - giveaway
                        - exposure * (.5 + reveal) * (2 - P.Risk) + Soft("letter:" + h, .5 * BotTuning.Current.SoftLetters) + Noise();
                }
                return me.Hand.OrderBy(h => BotLetterTactics.Exposure(view, mind, h) >= 1)
                    .ThenByDescending(Utility).Take(count).ToList();
            }
            if (KillerTeam && Truth is { } truth)
            {
                // Письмо под ложную улику — Призрак его не откроет, но остальным покажется, что её проверяли.
                var row = rng.Next(view.Board.Count);
                var fakes = Enumerable.Range(0, view.Board[row].Cards.Count).Where(c => c != truth[row]).ToList();
                target = Card(row, fakes[rng.Next(fakes.Count)]);
            }
            else if (!Classic && !KillerTeam && BotTuning.Current.LetterModel && !ExpertAims() && me.Hand.Count > count)
            {
                // Боты 3.0: письмо, которое по модели стола даст больше всего информации. В начале это широкая
                // проверка (похожа на несколько правдоподобных карт), когда ряды проясняются — узкая, по неясному.
                var model = Model();
                model = model.WithReading(ReadingBefore(view.Round).Match);
                return me.Hand.OrderByDescending(h => ReadingBefore(view.Round).Top(h) >= RevealFallback)
                    .ThenByDescending(h => model.InfoGain(h) + P.Variability * .05 * rng.NextDouble() + Noise()).Take(count).ToList();
            }
            else if (!Classic && BotTuning.Current.Probe && !ExpertAims() && me.Role.IsDetectiveTeam() &&
                     Probes(count).FirstOrDefault() is { } plan)
            {
                return plan.CardIds;
            }
            else if (!Classic && BotTuning.Current.Probe && !ExpertAims() && Probe() is { } probe)
            {
                return [probe, .. me.Hand.Where(h => h != probe).OrderByDescending(h => ProbeValue(h) + Noise()).Take(count - 1)];
            }
            else if (!Classic && BotTuning.Current.ExpertAllLetters && ExpertAims() && Truth is { } known)
            {
                // Боты 3.0, этап 4: Эксперт знает истину, но рука ограничена. Он берёт пары «письмо → истинная карта»
                // с самым ясным указанием (похоже на истину и ни на что больше), а не подгоняет письмо под один ряд:
                // так письмо действительно попадает в истину. Неясные для стола ряды — с небольшим приоритетом.
                var picked = new List<string>();
                var usedRows = new HashSet<int>();
                var expertReading = ReadingBefore(view.Round);
                while (picked.Count < count)
                {
                    var best = (from r in Enumerable.Range(0, view.Board.Count).Where(r => !usedRows.Contains(r))
                                let aim = Card(r, known[r])
                                let unclear = .1 * (1 - Math.Clamp(Certainty(r), 0, 1))
                                from h in me.Hand.Where(h => !picked.Contains(h))
                                let match = expertReading.Match(h, aim)
                                let top = expertReading.Top(h)
                                select (Row: r, Letter: h, Readable: GhostCluePolicy.WouldReveal(match, top),
                                    Kind: _reading.Kind(h, aim), Score: match - LetterStrictness * expertReading.StrongestAlternative(h, aim) + unclear + Noise()))
                        .OrderByDescending(x => x.Readable).ThenByDescending(x => x.Kind).ThenByDescending(x => x.Score).FirstOrDefault();
                    if (best.Letter is null) break;
                    picked.Add(best.Letter);
                    usedRows.Add(best.Row);
                }
                return picked;
            }
            else
            {
                // Проверяем самый неясный ряд: его лучшую (или случайную) карту.
                var row = Enumerable.Range(0, view.Board.Count).OrderBy(r => Certainty(r) + Noise()).First();
                target = Card(row, Truth is { } t && ExpertAims() ? t[row] : BestColumn(row, null));
            }

            // Строгий выбирает письмо, похожее на цель и ни на что больше на поле, — чтобы проверить ровно её.
            var context = ReadingBefore(view.Round);
            // Письмо должно ясно проверять одну карту: похожее на цель и ни на что больше на поле —
            // тогда Призраку есть что открыть, а исчезновение однозначно говорит «не эта».
            double Pick(string h) => Classic ? Sim(h, target) : context.Match(h, target) - LetterStrictness * context.StrongestAlternative(h, target);
            return me.Hand.OrderByDescending(h => Classic || GhostCluePolicy.WouldReveal(context.Match(h, target), context.Top(h)))
                .ThenByDescending(h => _reading.Kind(h, target)).ThenByDescending(h => Pick(h) + Soft("letter:" + h, .5 * BotTuning.Current.SoftLetters) + Noise()).Take(count).ToList();
        }

        private double LetterStrictness => BotTuning.Current.LetterBase + BotTuning.Current.LetterStrict * P.Strictness;

        private Bots.TableModel? _model;

        /// <summary>
        /// Модель стола глазами бота: открытые подсказки, свои исчезнувшие письма и чужие — со слов игроков
        /// («кидал эту», письмо не открыто), с доверием к ним. Похожесть — своя, строгий читает подсказку узко.
        /// </summary>
        private Bots.TableModel Model()
        {
            if (_model is not null) return _model;
            var model = Bots.TableModel.Uniform(view.Board.Select(r => (IReadOnlyList<string>)r.Cards).ToList(), Sim, 4 + 8 * P.Strictness)
                .WithClarity(BotTuning.Current.LetterClarity);
            var shown = view.Hints.SelectMany(h => h.Cards).ToHashSet();
            foreach (var hint in shown) model = model.With(hint, true);
            foreach (var l in me.Letters.Where(l => l.Revealed == false)) model = model.With(l.CardId, false);
            foreach (var report in ReportedMisses())
                model = model.With(report.Card, false, BotTuning.Current.OthersVanished * Trust(report.Author) * Recall(report.Round, .6));
            return _model = model;
        }

        /// <summary>Эксперт шлёт письмо под истинную карту; осторожный — не каждый раунд (иначе слишком метко).</summary>
        private bool _expertAims, _expertAimsKnown;
        private bool ExpertAims()
        {
            if (_expertAimsKnown) return _expertAims;
            _expertAimsKnown = true;
            return _expertAims = Truth is not null && me.Role == Role.Expert && (!SubtleExpert || rng.NextDouble() < .7);
        }

        /// <summary>Доля моих голосов по рядам за истину, если добавить ещё столько верных.</summary>
        private double ExpertAccuracy(int extra)
        {
            if (Truth is not { } truth || view.Finale is not { } finale) return 1;
            var stages = finale.Outcomes.Where(o => o.Kind == VoteStageKind.Row).ToDictionary(o => o.Stage, o => o.Row);
            var mine = finale.Votes.Where(v => v.Voter == me.Id && v.Column is not null && stages.ContainsKey(v.Stage)).ToList();
            var hits = mine.Count(v => truth[stages[v.Stage]] == v.Column);
            return (hits + extra) / (double)(mine.Count + extra);
        }

        /// <summary>
        /// Письмо-проверка: однозначно похожее на одну карту поля, правдоподобную в неясном ряду и ещё не
        /// проверенную. Открыли — эта карта почти наверняка истина; исчезло — почти наверняка нет.
        /// Игроки за столом расходятся по разным картам (сдвиг по месту и раунду), чтобы не проверять одно и то же.
        /// </summary>
        private string? Probe()
        {
            var scored = me.Hand.Select(h => (Card: h, Value: ProbeValue(h, out var kind), Kind: kind))
                .Where(x => x.Value > 0).OrderByDescending(x => x.Kind).ThenByDescending(x => x.Value).ToList();
            if (scored.Count == 0) return null;
            var seat = view.Players.Where(p => !p.IsGhost).OrderBy(p => p.Seat).Select(p => p.Id).ToList().IndexOf(me.Id);
            // Из почти равноценных проверок каждый берёт «свою»; явно лучшую берут все.
            var close = scored.TakeWhile(x => x.Kind == scored[0].Kind && x.Value >= scored[0].Value * .75).ToList();
            return close[(Math.Max(0, seat) + view.Round) % close.Count].Card;
        }

        private double ProbeValue(string letter) => ProbeValue(letter, out _);

        private double ProbeValue(string letter, out CardTags.LinkKind kind)
        {
            kind = CardTags.LinkKind.None;
            var cards = view.Board.SelectMany((r, ri) => r.Cards.Select((c, ci) => (Card: c, Row: ri, Column: ci))).Where(x => x.Card != letter)
                .Select(x => (x.Card, x.Row, x.Column, S: ReadingBefore(view.Round).Match(letter, x.Card))).OrderByDescending(x => x.S).ToList();
            if (cards.Count < 2 || cards[0].S <= 0) return 0;
            var top = cards[0];
            kind = _reading.Kind(letter, top.Card);
            var margin = top.S - cards[1].S;
            if (margin <= 0) return 0;
            var row = view.Board[top.Row].Cards;
            // Правдоподобие карты в ряду и неясность ряда — по мягкому максимуму моих улик.
            var weights = row.Select(c => Math.Exp(6 * Evidence(c))).ToList();
            var share = weights[top.Column] / weights.Sum();
            var unclear = 1 - weights.Max() / weights.Sum();
            var tested = me.Letters.Any(l => view.Board.SelectMany(r => r.Cards).Where(c => c != l.CardId)
                .MaxBy(c => Sim(l.CardId, c)) == top.Card);
            var t = BotTuning.Current;
            return (tested ? .3 : 1) * Math.Pow(.25 + share, t.ProbePlausible) * Math.Pow(.2 + unclear, t.ProbeUnclear)
                * Math.Min(1, margin / .15) * Math.Min(1, top.S / .25);
        }

        public string? CardToDiscard()
        {
            if (me.Hand.Count == 0)
            {
                return null;
            }

            var board = view.Board.SelectMany(r => r.Cards).ToList();
            var (card, score) = me.Hand.Select(h => (h, Best(h, board))).MinBy(x => x.Item2 + Noise());
            return score < 0.1 && rng.Next(2) == 0 ? card : null;
        }

        private IReadOnlyList<TeamSuggestionView> Team => view.TeamSuggestions ?? [];

        /// <summary>Ночью Убийца берёт в каждом ряду карту, которую чаще предлагали Сообщники; без подсказок — случайную.</summary>
        public IReadOnlyList<int> TruthColumns()
        {
            var listen = ListensToTeam();
            return view.Board.Select((r, i) =>
        {
            var offered = listen ? Team.Where(s => s.Columns is { } c && c.Count > i)
                .Select(s => (Column: s.Columns![i], Weight: mind?.TrustMultiplier(s.From) ?? 1)).ToList() : [];
            if (listen && mind is not null)
                offered.AddRange(mind.Opinions.Where(o => !o.IsCheck && o.Strength > 0 && r.Cards.Contains(o.CardId) &&
                        Known(o.Author) is { } role && role.IsKillerTeam())
                    .Select(o => (r.Cards.ToList().IndexOf(o.CardId), .5 * mind.TrustMultiplier(o.Author))));
            return offered.Count > 0
                ? offered.GroupBy(c => c.Column).OrderByDescending(g => g.Sum(c => c.Weight)).ThenBy(_ => rng.Next()).First().Key
                : HiddenColumn(i);
        }).ToList();
        }

        /// <summary>
        /// Какую карту ряда загадать. Опытный Убийца прячет истину там, где её трудно выделить: у карты есть близкий
        /// двойник в том же ряду (фламинго и уточка), а письма, похожие на неё, уводят и в другие ряды. Свитер, который
        /// закрывается любой одеждой, — плохой выбор. Выбор мягкий: софтмакс по «спрятанности», хитрее — с риском.
        /// </summary>
        private int HiddenColumn(int row)
        {
            var cards = view.Board[row].Cards;
            if (Classic || !BotTuning.Current.KillerHides) return rng.Next(cards.Count);
            var others = view.Board.Where((_, r) => r != row).SelectMany(b => b.Cards).ToList();
            var scores = cards.Select(c =>
            {
                var twin = cards.Where(o => o != c).Select(o => Sim(c, o)).DefaultIfEmpty(0).Max();
                var decoy = others.Select(o => Sim(c, o)).DefaultIfEmpty(0).Max();
                return twin + .5 * decoy;
            }).ToList();
            var t = Math.Max(.03, BotTuning.Current.KillerHideTemp * (1.3 - P.Risk));
            return scores.Select((x, i) => (i, Key: x / t + Gumbel(1))).MaxBy(x => x.Key).i;
        }

        /// <summary>Игрок, на которого чаще указывали Сообщники.</summary>
        public Guid? TeamTarget() => Team.Where(s => view.Players.Any(p => p.Id == s.Target && HuntCandidate(view, p)))
            .GroupBy(s => s.Target!.Value).OrderByDescending(g => g.Count()).ThenBy(_ => rng.Next()).FirstOrDefault()?.Key;

        public Role? TeamGuess(Guid target) => Team.Where(s => s.Target == target && s.Guess is not null)
            .GroupBy(s => s.Guess!.Value).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;

        /// <summary>Сообщник подсказывает один раз за фазу: ночью — случайные карты, на охоте — своего подозреваемого.</summary>
        /// <summary>Убийца слушает Сообщников с вероятностью по компромиссу (классический — всегда).</summary>
        public bool ListensToTeam() => Classic || Team.Count == 0 || rng.NextDouble() < Math.Clamp(
            .3 + .5 * P.Compromise + .2 * Team.Average(s => mind?.AffinityBias(s.From) ?? 0), .1, .95);

        public TeamSuggest? Suggestion()
        {
            if (Team.Any(s => s.From == me.Id))
            {
                return null;
            }

            return view.Phase switch
            {
                Phase.Night => new TeamSuggest(Columns: view.Board.Select((r, i) => HiddenColumn(i)).ToList()),
                Phase.Hunt => HuntTarget() is { } t ? new TeamSuggest(Target: t, Guess: HuntGuess(t)) : null,
                Phase.BlackmailerHunt => RandomOther() is { } b ? new TeamSuggest(Target: b) : null,
                _ => null,
            };
        }

        /// <summary>Охота: тот, кто голосовал против команды Убийцы, — скорее всего Свидетель или Эксперт.</summary>
        public Guid? HuntTarget()
        {
            var team = view.Players.Where(p => p.Id == me.Id || (p.KnownRole is { } r && r.IsKillerTeam())).Select(p => p.Id).ToHashSet();
            var candidates = view.Players.Where(p => HuntCandidate(view, p)).Select(p => p.Id).ToList();
            if (candidates.Count == 0)
            {
                return null;
            }

            var votes = view.Finale?.Votes ?? [];
            return candidates
                .OrderByDescending(c => votes.Count(v => v.Voter == c && v.Suspect is { } s && team.Contains(s)) * 2
                                        + RowAccuracy(c) + 2 * PastInformed(c) + 3 * AccusedTeam(c, team)
                                        + (ClaimedHuntRole(c) is null ? 0 : 4) + WitnessTells(c, team) + Noise())
                .First();
        }

        /// <summary>
        /// Боты 3.0, этап 3: приметы Свидетеля. Он знает Убийцу — значит, обвиняет именно Убийцу (не Сообщника),
        /// часто первым и в одиночку, когда у стола ещё нет повода.
        /// </summary>
        private double WitnessTells(Guid player, HashSet<Guid> team)
        {
            if (Classic || !BotTuning.Current.HuntTells) return 0;
            Guid? known = me.Role == Role.Killer ? me.Id : view.Players.FirstOrDefault(p => p.KnownRole == Role.Killer)?.Id;
            if (known is not { } killerId) return 0;
            var onKiller = mind!.AccusationList.Where(a => a.Target == killerId).ToList();
            if (onKiller.Count == 0) return 0;
            double score = 0;
            if (onKiller[0].Author == player) score += 2;                                   // первым назвал Убийцу
            if (onKiller.All(a => a.Author == player)) score += 1.5;                        // и никто его не поддержал
            var onAccomplices = mind.AccusationList.Count(a => a.Author == player && a.Target != killerId && team.Contains(a.Target));
            if (onKiller.Any(a => a.Author == player) && onAccomplices == 0) score += 1;   // знает именно Убийцу
            return score;
        }

        /// <summary>Сколько игрок обвинял в чате команду Убийцы — меткий обвинитель похож на Свидетеля.</summary>
        private double AccusedTeam(Guid player, HashSet<Guid> team) =>
            Classic ? 0 : mind!.AccusationList.Where(a => a.Author == player && team.Contains(a.Target)).Sum(a => a.Strength);

        /// <summary>Тот, кто почти всегда голосовал за истинные карты, похож на Эксперта.</summary>
        private Role? ClaimedHuntRole(Guid target) => mind?.RoleClaims is { } claims
            && claims.TryGetValue(target, out var role) && view.HuntRoles?.Contains(role) == true ? role : null;

        public Role HuntGuess(Guid target) => view.HuntRoles is [var only]
            ? only
            : ClaimedHuntRole(target) ?? (RowAccuracy(target) >= 0.75 ? Role.Expert : Role.Witness);

        public Guid? RandomOther()
        {
            var others = view.Players
                .Where(p => HuntCandidate(view, p))
                .Select(p => p.Id).ToList();
            return others.Count == 0 ? null : others[rng.Next(others.Count)];
        }

        /// <summary>Сколько раз игрок голосовал в рядах не за ту карту, которую считаю лучшей я.</summary>
        private double Contrarian(Guid player)
        {
            if (view.Finale is not { } finale)
            {
                return 0;
            }

            var rows = finale.Outcomes.Where(o => o.Kind == VoteStageKind.Row).ToDictionary(o => o.Stage, o => o.Row);
            return finale.Votes
                .Where(v => v.Voter == player && v.Column is not null && rows.ContainsKey(v.Stage))
                .Count(v => v.Column != BestColumn(rows[v.Stage], null));
        }

        private double RowAccuracy(Guid player)
        {
            if (Truth is not { } truth || view.Finale is not { } finale)
            {
                return 0;
            }

            var rows = finale.Votes.Where(v => v.Voter == player && v.Column is not null).ToList();
            if (rows.Count == 0)
            {
                return 0;
            }

            var stages = finale.Outcomes.Where(o => o.Kind == VoteStageKind.Row).ToDictionary(o => o.Stage, o => o.Row);
            var hits = rows.Count(v => stages.TryGetValue(v.Stage, out var row) && truth[row] == v.Column);
            return hits / (double)rows.Count;
        }

        private double Certainty(int row)
        {
            var scores = view.Board[row].Cards.Select(Evidence).OrderByDescending(s => s).ToList();
            return scores.Count < 2 ? 0 : scores[0] - scores[1];
        }

        /// <summary>
        /// Карты поля, на которые похоже письмо: столько самых похожих, какова ширина бота
        /// (строгий — одна, широкий — до четырёх; без характера — три; без тегов — ни одной).
        /// Для исчезнувшего письма (<paramref name="wide"/>) — шире: все карты, ради которых Призрак открыл бы
        /// письмо, даже сверх ширины бота. «Кинули животное — вычёркиваем всех животных, а не самое похожее».
        /// </summary>
        private List<(int Row, int Column)> Checked(string letter, bool wide = false)
        {
            var reading = ReadingBefore(RoundOf(letter) ?? view.Hints.FirstOrDefault(h => h.Cards.Contains(letter))?.Round ?? view.Round);
            var scored = Enumerable.Range(0, view.Board.Count)
                .SelectMany(r => Enumerable.Range(0, view.Board[r].Cards.Count).Select(c => (Row: r, Column: c)))
                .Select(x => (x, s: Classic ? Sim(letter, Card(x.Row, x.Column)) : reading.Match(letter, Card(x.Row, x.Column))))
                .Where(x => x.s > 0 && Card(x.x.Row, x.x.Column) != letter)
                .OrderByDescending(x => x.s).ToList();
            if (scored.Count == 0) return [];
            // Слабая побочная связь — не проверка: Призрак открыл бы письмо ради сильной, её и вычёркиваем.
            // Строгий отсекает всё, что заметно слабее лучшей связи; широкий — только совсем слабое.
            var minRelative = BotTuning.Current.CheckRelative * (.5 + .5 * P.Strictness);
            if (wide) minRelative = Math.Max(minRelative, BotTuning.Current.GhostClear);
            var cut = Classic ? 0 : Math.Max(RevealFallback, scored[0].s * minRelative);
            var wideEnough = wide && !Classic && BotTuning.Current.VanishWide;
            return scored.Where((x, i) => i < MyBreadth && x.s >= cut ||
                    (wideEnough && (GhostCluePolicy.WouldReveal(x.s, scored[0].s) ||
                        x.s >= Math.Max(.15, RevealFallback) && reading.Diversion(letter, Card(x.x.Row, x.x.Column)) is not null &&
                        OutshoneBy(letter, RoundOf(letter), Card(x.x.Row, x.x.Column)) is not null)))
                .Take(ChatService.MaxCards - 1)
                .Select(x => x.x)
                .ToList();
        }

        /// <summary>
        /// Что бот говорит о своём письме этого раунда. По правилам можно рассказывать, что отправил;
        /// чёрные (команда Убийцы, Шантажист, Подражатель) иногда врут — выдают чужую открытую подсказку за свою.
        /// </summary>
        private (string Text, string? Card) LetterClaim()
        {
            // Только письмо этого раунда: старое второй раз своим не называют — повтор сразу выдаёт ложь
            // (и бесит стол: «ты это уже называл»). Не кидал письмо в этом раунде — о письме молчим.
            var letter = me.Letters.LastOrDefault(l => l.Round == view.Round);
            if (letter is null)
            {
                return ("", null);
            }

            if (KillerTeam && mind is not null && BotLetterTactics.Exposure(view, mind, letter.CardId) > rng.NextDouble())
                return ("", null);

            // Боты 3.0, этап 4: Эксперт присваивает себе только часть точных писем — иначе он «слишком полезен»
            // и чёрные находят его на охоте. Осторожный молчит о письме чаще, рисковый — реже.
            if (!Classic && me.Role == Role.Expert && letter.Revealed == true && BotTuning.Current.ExpertModestClaims
                && rng.NextDouble() < .7 - .4 * P.Risk)
            {
                return ("", null);
            }

            return letter.Revealed switch
            {
                true => ("Моё письмо — вот это, оно открылось.", letter.CardId),
                false => ("Отправлял вот эту — исчезла.", letter.CardId),
                null => ("Отправил вот эту, ждём Призрака.", letter.CardId),
            };
        }

        /// <summary>
        /// Выдвижение по делу, как сделал бы человек после открытия ролей: «Лучший лжец» — кому-то из команды Убийцы,
        /// «Шерлок» — тому, кто вычислил Убийцу, «Голос Призрака» — кто угадал больше рядов, «Стальные яйца» — любому.
        /// Иногда бот пропускает.
        /// </summary>
        public Nominate Nomination()
        {
            var others = view.Players.Where(p => p.Id != me.Id).ToList();
            if (others.Count == 0 || rng.NextDouble() < 0.35)
            {
                return new Nominate(null, null);
            }

            var finale = view.Finale;
            var rows = (finale?.Outcomes ?? []).Where(o => o.Kind == VoteStageKind.Row).ToDictionary(o => o.Stage, o => o.Row);
            var killer = view.Players.FirstOrDefault(p => p.KnownRole == Role.Killer)?.Id;
            int RowsRight(Guid id) => Truth is not { } t ? 0 : (finale?.Votes ?? []).Count(v => v.Voter == id && v.Column is { } c &&
                rows.TryGetValue(v.Stage, out var r) && r < t.Count && t[r] == c);
            bool FoundKiller(Guid id) => killer is { } k && (finale?.Votes ?? []).Any(v => v.Voter == id && v.Suspect == k);
            var liars = others.Where(p => p.KnownRole?.IsKillerTeam() == true).ToList();
            var sleuths = others.Where(p => !p.IsGhost && p.KnownRole?.IsKillerTeam() != true).ToList();
            var options = new List<(string Code, Guid Id)>();
            if (liars.Count > 0) options.Add(("best_liar", liars[rng.Next(liars.Count)].Id));
            var finders = sleuths.Where(p => FoundKiller(p.Id)).ToList();
            if (finders.Count > 0) options.Add(("sherlock", finders[rng.Next(finders.Count)].Id));
            var best = sleuths.OrderByDescending(p => RowsRight(p.Id) + rng.NextDouble() * .5).FirstOrDefault();
            if (best is not null && RowsRight(best.Id) > 0) options.Add(("ghost_whisperer", best.Id));
            var players = others.Where(p => !p.IsGhost).ToList();
            if (players.Count > 0) options.Add(("steel_balls", players[rng.Next(players.Count)].Id));
            if (options.Count == 0) return new Nominate(null, null);
            var (code, nominee) = options[rng.Next(options.Count)];
            return new Nominate(code, nominee);
        }

        /// <summary>Голос за чужое выдвижение не себя; нечего выбрать — пропуск.</summary>
        public int? AwardChoice()
        {
            var entries = (view.Finale?.Awards ?? []).Where(a => !a.MineNomination && a.Nominee != me.Id).ToList();
            return entries.Count == 0 ? null : entries[rng.Next(entries.Count)].Index;
        }

        /// <summary>Карта поля, больше всего похожая на данную.</summary>
        private (int Row, int Column) Closest(string card) =>
            Enumerable.Range(0, view.Board.Count)
                .SelectMany(r => Enumerable.Range(0, view.Board[r].Cards.Count).Select(c => (r, c)))
                .MaxBy(x => Sim(card, Card(x.r, x.c)) + Noise());

        private List<string> TruthCards(IReadOnlyList<int> truth) => truth.Select((c, r) => Card(r, c)).ToList();

        private double Best(string card, IEnumerable<string> others) => others.Select(o => Sim(card, o)).DefaultIfEmpty(0).Max();
    }
}
