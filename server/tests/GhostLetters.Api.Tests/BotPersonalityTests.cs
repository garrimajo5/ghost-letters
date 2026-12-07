using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Games;

namespace GhostLetters.Api.Tests;

/// <summary>Характеры ботов: шесть спектров меняют то, как бот видит карты, читает подсказки и играет роль.</summary>
public sealed class BotPersonalityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Ghost = Guid.NewGuid();
    private static readonly Guid Ann = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    private static readonly CardTags Tags = new(new Dictionary<string, HashSet<string>>
    {
        ["knife"] = ["knife", "metal", "sharp", "weapon"],
        ["rose"] = ["rose", "flower", "red", "love"],
        ["boat"] = ["boat", "sea", "water", "travel"],
        ["cat"] = ["cat", "animal", "fur"],
        ["sword"] = ["sword", "metal", "sharp", "weapon"],
        ["dagger"] = ["dagger", "metal", "sharp", "weapon"],
        ["tulip"] = ["tulip", "flower", "love"],
        ["apple"] = ["apple", "fruit", "red", "shape-round"],
        ["pear"] = ["pear", "fruit", "green", "shape-long"],
        ["ball"] = ["ball", "toy", "red", "shape-round"],
    });

    private static readonly Dictionary<Guid, string> Names = new() { [Ann] = "Аня", [Bob] = "Бот Боб", [Ghost] = "Лена", [Me] = "Я" };

    private static BotMind Mind(BotPersonality p, IReadOnlyList<ChatOpinion>? opinions = null,
        IReadOnlyDictionary<Guid, PlayerHistory>? history = null, IReadOnlyList<Accusation>? accusations = null) =>
        new(p, history ?? new Dictionary<Guid, PlayerHistory>(), opinions ?? [], Names, accusations);

    // Ряд 0: knife | rose; ряд 1: boat | cat.
    private static PlayerView View(Phase phase, string[] allowed, Role role, IReadOnlyList<MyLetterView>? letters = null,
        IReadOnlyList<HintGroupView>? hints = null, IReadOnlyList<int>? truth = null, FinaleView? finale = null,
        IReadOnlyList<PlayerInfoView>? players = null) => new(
        Guid.NewGuid(), 1, phase, 2, 3, DiscussionMode.FreeChat,
        [new BoardRowView(Category.Motive, ["knife", "rose"]), new BoardRowView(Category.Place, ["boat", "cat"])],
        hints ?? [], 0,
        players ??
        [
            new PlayerInfoView(Ghost, 0, true, Role.Ghost, false, 5),
            new PlayerInfoView(Me, 1, false, role, false, 5),
            new PlayerInfoView(Ann, 2, false, null, false, 5),
            new PlayerInfoView(Bob, 3, false, null, false, 5),
        ],
        new MeView(Me, role, ["sword", "tulip"], letters ?? []),
        truth, 0, null, null, null, null, [], allowed, finale);

    private static FinaleView RowStage(int row) =>
        new(new VoteStageView(0, VoteStageKind.Row, row, 1, [0, 1], []), 3, null, [], [], [], null, null, null, [], []);

    private static FinaleView KillerStage() =>
        new(new VoteStageView(4, VoteStageKind.Killer, -1, 1, [], [Ann, Bob]), 5, null, [], [], [], null, null, null, [], []);

    [Fact]
    public void Attention_MeaningDominatesEvenColorFocusedBot()
    {
        var meaning = new BotPersonality { Meaning = 1, Shape = 0, Color = 0 }.Attention;
        var color = new BotPersonality { Meaning = 0, Shape = 0, Color = 1 }.Attention;

        Tags.Similarity("apple", "pear", meaning).Should().BeGreaterThan(Tags.Similarity("apple", "ball", meaning), "по смыслу яблоко ближе к груше");
        Tags.Similarity("apple", "pear", color).Should().BeGreaterThan(Tags.Similarity("apple", "ball", color), "даже визуальный характер сначала учитывает смысл");
    }

    [Fact]
    public void Negative_NotOpenedLetter_PushesAwayOnlyIfBotBelievesIt()
    {
        // Подсказки: sword (→ knife) и tulip (→ rose). Моё письмо dagger (похоже на knife) не открыли.
        var hints = new[] { new HintGroupView(1, ["sword", "tulip"]) };
        var letters = new[] { new MyLetterView(2, "dagger", false) };
        var view = View(Phase.Voting, [nameof(CastVote)], Role.Detective, letters, hints, finale: RowStage(0));

        var tags = Tags.WithAssociations("""{"sword":[{"tag":"knife","weight":0.6,"label":"нож"}]}""");
        var shrugs = (CastVote)BotPlayer.Decide(view, new Random(1), tags, Mind(new BotPersonality { Negative = 0, Compromise = 0 }))!;
        var believer = (CastVote)BotPlayer.Decide(view, new Random(1), tags, Mind(new BotPersonality { Negative = 1, Compromise = 0 }))!;

        shrugs.Column.Should().Be(0, "«не достали и ладно» — нож всё ещё похож на подсказку");
        believer.Column.Should().Be(1, "«не достали — значит, не нож»");
    }

    [Fact]
    public void Compromise_FollowsTableOpinion_OrIgnoresIt()
    {
        var hints = new[] { new HintGroupView(1, ["sword"]) };
        var table = new[] { new ChatOpinion(Ann, "rose", 1), new ChatOpinion(Bob, "rose", 1) };
        var view = View(Phase.Voting, [nameof(CastVote)], Role.Detective, hints: hints, finale: RowStage(0));

        var stubborn = (CastVote)BotPlayer.Decide(view, new Random(2), Tags, Mind(new BotPersonality { Compromise = 0 }, table))!;
        var agreeable = (CastVote)BotPlayer.Decide(view, new Random(2), Tags, Mind(new BotPersonality { Compromise = 0.9 }, table))!;

        stubborn.Column.Should().Be(0, "упрямый верит своим глазам");
        agreeable.Column.Should().Be(1, "сговорчивый идёт за столом");
        var guess = TableReasoning.Read(Ann, ["rose"], [TableReasoning.Tentative], new HashSet<string> { "knife", "rose" }).ToList();
        var afterGuess = (CastVote)BotPlayer.Decide(view, new Random(2), Tags, Mind(new BotPersonality { Compromise = .9 }, guess))!;
        afterGuess.Column.Should().Be(0, "одна оговорённая догадка не равна уверенным показаниям двух игроков");
    }

    [Fact]
    public void Memory_RemembersWhoWasKiller()
    {
        var history = new Dictionary<Guid, PlayerHistory> { [Bob] = new(Games: 6, KillerTeam: 5, Informed: 0), [Ann] = new(6, 0, 1) };
        var view = View(Phase.Voting, [nameof(CastVote)], Role.Detective, finale: KillerStage());

        var votesForBob = Enumerable.Range(0, 40)
            .Count(seed => ((CastVote)BotPlayer.Decide(view, new Random(seed), Tags, Mind(new BotPersonality { Memory = 1 }, history: history))!).Suspect == Bob);
        var blank = Enumerable.Range(0, 40)
            .Count(seed => ((CastVote)BotPlayer.Decide(view, new Random(seed), Tags, Mind(new BotPersonality { Memory = 0 }, history: history))!).Suspect == Bob);

        output.WriteLine($"Votes for Bob in 40 deals: with memory {votesForBob}, without {blank}.");
        votesForBob.Should().BeInRange(blank + 1, 34, "память лишь слегка склоняет голос при равных уликах");
        blank.Should().BeInRange(5, 35, "с чистого листа — без предубеждений");
    }

    [Fact]
    public void Risk_KillerLiesMoreOrStaysHonest()
    {
        // Подсказка раунда — tulip, моё письмо sword исчезло: соврать можно, выдав tulip за своё.
        var hints = new[] { new HintGroupView(2, ["tulip"]) };
        var letters = new[] { new MyLetterView(2, "sword", false) };
        var view = View(Phase.Discussion, [], Role.Killer, letters, hints, truth: [1, 0]);

        int Lies(double risk) => Enumerable.Range(0, 60)
            .Count(seed => BotLetterTactics.Compose(Tags, view, Mind(new BotPersonality { Risk = risk }), [], new Random(seed)) is { } line && line.Cards[0] == "tulip");

        Lies(0).Should().BeLessThan(15, "осторожный почти не врёт — не хочет попасться");
        Lies(1).Should().BeGreaterThan(15, "рисковый может присвоить письмо, даже пока остальные не высказались");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    public void DistrustedCardAdviceIsIgnoredRatherThanInverted(double strength)
    {
        var view = View(Phase.Discussion, [], Role.Detective);
        var baseline = Mind(new BotPersonality { Memory = 1, Compromise = 0.1 },
            history: new Dictionary<Guid, PlayerHistory> { [Ann] = new(100, 100, 0) });
        var withAdvice = baseline with { Opinions = [new(Ann, "knife", strength)] };
        foreach (var seed in Enumerable.Range(0, 30))
        {
            var before = BotPlayer.Plan(view, Tags, baseline, new Random(seed))[0];
            var after = BotPlayer.Plan(view, Tags, withAdvice, new Random(seed))[0];
            if (before == (strength > 0 ? 0 : 1)) after.Should().Be(before);
        }
    }

    [Fact]
    public void DistrustedAccusationDoesNotBecomeAnAlibi()
    {
        var other = Guid.NewGuid();
        var view = View(Phase.Voting, [nameof(CastVote)], Role.Detective,
            finale: new(new(4, VoteStageKind.Killer, -1, 1, [], [Bob, other]), 5, null, [], [], [], null, null, null, [], []));
        view = view with { Players = [.. view.Players, new(other, 4, false, null, false, 0)] };
        var baseline = Mind(new BotPersonality { Memory = 1, Compromise = 0.1 },
            history: new Dictionary<Guid, PlayerHistory> { [Ann] = new(100, 100, 0) });
        var accused = baseline with { Accusations = [new(Ann, Bob, 1)] };
        foreach (var seed in Enumerable.Range(0, 30))
        {
            var before = (CastVote)BotPlayer.Decide(view, new Random(seed), Tags, baseline)!;
            var after = (CastVote)BotPlayer.Decide(view, new Random(seed), Tags, accused)!;
            if (before.Suspect == Bob) after.Suspect.Should().Be(Bob);
        }
    }

    [Fact]
    public void Witness_DoesNotGiveHimselfAway_AccusesOnlyWithAReason()
    {
        var players = new[]
        {
            new PlayerInfoView(Ghost, 0, true, Role.Ghost, false, 5),
            new PlayerInfoView(Me, 1, false, Role.Witness, false, 5),
            new PlayerInfoView(Ann, 2, false, null, false, 5),
            new PlayerInfoView(Bob, 3, false, Role.Killer, false, 5),
        };
        var view = View(Phase.Discussion, [], Role.Witness, hints: [new HintGroupView(1, ["sword"])], players: players);
        int Says(PlayerView v, BotMind mind, string text) =>
            Enumerable.Range(0, 30).Count(seed => BotPlayer.Say(v, new Random(seed), Tags, mind)!.Value.Text.Contains(text));

        using (BotTuning.Use(BotTuning.Default with { WitnessQuiet = false }))
        {
            var bold = Mind(new BotPersonality { Risk = 1, Compromise = 1 });
            // Первый раунд, у стола нет повода — обвинение выдало бы Свидетеля Убийце на охоте.
            Says(view with { Round = 1 }, bold, "Боб").Should().Be(0, "в первом раунде Свидетель не называет Убийцу");
            Says(view, bold, "Убийца — Боб").Should().Be(0, "без повода — не прямо");

            // Стол уже подозревает Боба — рисковый Свидетель подхватывает.
            var backed = Mind(new BotPersonality { Risk = 1, Compromise = 1 }, accusations: [new(Ann, Bob, .5)]);
            Says(view, backed, "Боб").Should().BeGreaterThan(10, "рисковый Свидетель поддерживает подозрение стола");
            Says(view, Mind(new BotPersonality { Risk = 0 }), "Боб").Should().Be(0, "осторожный Свидетель молчит");
        }

        // Стол уже подозревает Убийцу: в тихом режиме даже рисковый Свидетель молчит, чтобы не выдать себя.
        var accused = Mind(new BotPersonality { Risk = 1, Compromise = 1 }, accusations: [new(Ann, Bob, 1)]);
        Says(view, accused, "Убийца — Боб").Should().Be(0);
    }

    [Fact]
    public void Variability_DriftsPerGame_ButStableWithinGame()
    {
        var steady = new BotPersonality { Risk = 0.5, Variability = 0 };
        var moody = new BotPersonality { Risk = 0.5, Variability = 1 };
        var bot = Guid.NewGuid();
        var games = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();

        games.Select(g => steady.ForGame(g, bot).Risk).Distinct().Should().ContainSingle();
        games.Select(g => moody.ForGame(g, bot).Risk).Distinct().Count().Should().BeGreaterThan(10);
        moody.ForGame(games[0], bot).Should().Be(moody.ForGame(games[0], bot), "в одной партии характер не скачет");
        games.Select(g => moody.ForGame(g, bot)).Should().OnlyContain(p => p.Risk >= 0 && p.Risk <= 1);
    }

    [Fact]
    public void Presets_AreDistinct()
    {
        BotPresets.All.Select(p => p.P).Distinct().Should().HaveCount(BotPresets.All.Count);
        BotPresets.All.Select(p => p.Name).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void AccusationReader_FindsNamesNextToSuspicionWords()
    {
        AccusationReader.Read(Ann, "Мне кажется, Убийца — Бот Боб.", Names).Should().ContainSingle()
            .Which.Should().Be(new Accusation(Ann, Bob, 1));
        AccusationReader.Read(Bob, "Подозреваю, что аня из чёрных", Names).Should().ContainSingle().Which.Strength.Should().Be(0.6);
        AccusationReader.Read(Ann, "Боб точно не убийца", Names).Should().BeEmpty();
        AccusationReader.Read(Ann, "Боб, какая у тебя карта?", Names).Should().BeEmpty("без подозрения — не обвинение");
        AccusationReader.Read(Ann, "Аня — Убийца!", Names).Should().BeEmpty("себя автор не обвиняет");
    }

    [Fact]
    public void Journal_ExplainsEvidenceAndSuspicion_ClueByClue()
    {
        // Проверяет чтение подсказок по отдельности — без общей теории.
        using var noTheory = BotTuning.Use(BotTuning.Default with { HintTheory = false });
        // Боты 4.0, шаг 1: журнал улик даёт ровно то же, что прежние Evidence и счёт подозрения, — и с причинами.
        var mind = Mind(new BotPersonality { Risk = .5, Memory = 0 }) with { Claims = [new(Bob, "sword", 1)] };
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"])],
            letters: [new MyLetterView(1, "sword", false)]);
        var journal = BotPlayer.Journal(view, Tags, mind)!;

        foreach (var (card, evidence) in journal.Evidence)
            journal.CardSupport(card).Should().BeApproximately(evidence, 1e-9, $"улики о «{card}» складываются в Evidence");
        foreach (var (player, score) in journal.Suspicion)
            journal.RoleSupport(player).Should().BeApproximately(score, 1e-9, "улики об игроке складываются в счёт подозрения");

        journal.Clues.Should().Contain(c => c.Kind == ClueKind.Hint && c.Round == 1);
        journal.Clues.Should().Contain(c => c.Kind == ClueKind.MyVanished && c.Reason.Contains("моё письмо исчезло"));
        journal.Clues.Should().Contain(c => c.Kind == ClueKind.ClaimConflict && c.Source == Bob && c.Salience == 1);
        journal.Clues.Should().OnlyContain(c => c.Reason.Length > 0);

        // Убеждения: в каждом ряду вероятности в сумме 1; лжец — самый вероятный чёрный, и ему верят меньше всех.
        foreach (var row in view.Board)
            row.Cards.Sum(c => journal.Truth[c]).Should().BeApproximately(1, 1e-9);
        journal.Black.MaxBy(x => x.Value).Key.Should().Be(Bob);
        journal.Trust[Bob].Should().BeLessThan(journal.Trust[Ann]);
        journal.Affect!.Confidence.Should().BeInRange(0, 1);
        journal.Affect.Excitement.Should().BeInRange(0, 1);
    }

    [Fact]
    public void RoleModel_NamesTheLiar_WithTheReason_AndVotesForHim()
    {
        // Боб назвал своим моё письмо — врёт наверняка. За столом один чёрный: подозрение к Ане падает.
        using var _ = BotTuning.Use(BotTuning.Default with { RoleModel = true, RoleModelSpeech = true });
        var mind = Mind(new BotPersonality { Risk = .5, Memory = 0 }) with { Claims = [new(Bob, "sword", 1)] };
        var talk = View(Phase.Discussion, [], Role.Detective, letters: [new MyLetterView(1, "sword", false)]);
        var lines = Enumerable.Range(0, 20).Select(seed => BotPlayer.Say(talk, new Random(seed), Tags, mind)?.Text ?? "").ToList();
        lines.Should().Contain(t => t.Contains("Боб") && t.Contains("назвал своим письмо"));
        lines.Should().NotContain(t => t.Contains("Аня") && t.Contains("чёрн"));

        var vote = View(Phase.Voting, [nameof(CastVote)], Role.Detective, letters: [new MyLetterView(1, "sword", false)], finale: KillerStage());
        Enumerable.Range(0, 20).Should().OnlyContain(seed => ((CastVote)BotPlayer.Decide(vote, new Random(seed), Tags, mind)!).Suspect == Bob);
    }

    [Fact]
    public void Accusations_AgreeableBotsListenToTheTable()
    {
        var accusations = new[] { new Accusation(Ann, Bob, 1), new Accusation(Ann, Bob, 1) };
        var view = View(Phase.Voting, [nameof(CastVote)], Role.Detective, finale: KillerStage());

        int VotesForBob(double compromise) => Enumerable.Range(0, 40).Count(seed =>
            ((CastVote)BotPlayer.Decide(view, new Random(seed), Tags, Mind(new BotPersonality { Compromise = compromise, Memory = 0 }, accusations: accusations))!)
            .Suspect == Bob);

        VotesForBob(0.9).Should().Be(40, "сговорчивый верит, что Боб — Убийца");
        VotesForBob(0).Should().BeLessThan(38, "упрямый почти не слушает чужих обвинений");
    }

    [Fact]
    public void Discussion_WhiteBotNamesSuspect_WhenConfident()
    {
        var accusations = new[] { new Accusation(Ann, Bob, 1), new Accusation(Ann, Bob, 1), new Accusation(Ghost, Bob, 1) };
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"])]);

        var lines = Enumerable.Range(0, 20)
            .Select(seed => BotPlayer.Say(view, new Random(seed), Tags, Mind(new BotPersonality { Risk = 0.8, Compromise = 0.9 }, accusations: accusations))!.Value.Text)
            .ToList();

        lines.Should().OnlyContain(t => t.Contains("Убийца — Боб"), "подозрение сильное — говорит прямо");
        AccusationReader.Read(Me, lines[0], Names).Should().Contain(a => a.Target == Bob, "и другие боты прочитают это обвинение");
    }

    [Fact]
    public void FirstSpeakerDoesNotInventASilentPlayersTheoryFromPastRoles()
    {
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new(1, ["sword"])]) with { Round = 1 };
        var mind = Mind(new BotPersonality { Memory = 1, Risk = 1 }, history:
            new Dictionary<Guid, PlayerHistory> { [Bob] = new(8, 8, 0) });
        foreach (var seed in Enumerable.Range(0, 20))
            BotPlayer.Say(view, new Random(seed), Tags, mind)!.Value.Text.Should().NotContain("Боб");
    }

    [Fact]
    public void PastBlackRolesAndANeutralPublicStatementDoNotStartAnAccusation()
    {
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new(1, ["sword"])]);
        var mind = Mind(new BotPersonality { Memory = 1, Risk = 1 }, [new(Bob, "knife", 1)],
            new Dictionary<Guid, PlayerHistory> { [Bob] = new(100, 100, 0) });
        foreach (var seed in Enumerable.Range(0, 40))
        {
            var line = BotPlayer.Say(view, new Random(seed), Tags, mind)!.Value.Text;
            AccusationReader.Read(Me, line, Names).Should().NotContain(a => a.Target == Bob);
        }
    }

    [Fact]
    public void Discussion_KillerFramesTheAccuser()
    {
        var accusations = new[] { new Accusation(Ann, Me, 1) };
        var view = View(Phase.Discussion, [], Role.Killer, hints: [new HintGroupView(1, ["sword"])], truth: [1, 0]);

        var framed = Enumerable.Range(0, 40).Count(seed =>
            BotPlayer.Say(view, new Random(seed), Tags, Mind(new BotPersonality { Risk = 1 }, accusations: accusations))!.Value.Text.Contains("Аня из чёрных"));
        var calm = Enumerable.Range(0, 40).Count(seed =>
            BotPlayer.Say(view, new Random(seed), Tags, Mind(new BotPersonality { Risk = 0 }, accusations: accusations))!.Value.Text.Contains("из чёрных"));

        framed.Should().BeGreaterThan(15, "рисковый Убийца переводит стрелки на обвинителя");
        calm.Should().Be(0, "осторожный не привлекает внимания");
    }

    [Fact]
    public void DetailAlreadyPresentInOldTags_IsNotDoubleCountedAsMainSubject()
    {
        var tags = CardTags.Parse("""{"cage":["cage","flower"],"bloom":["flower","plant"],"prison":["cage","metal","bars","lock"]}""")
            .WithDetails("""{"cage":[{"tag":"flower","weight":0.4,"label":"розы у основания"}]}""");
        var attention = (Meaning: 1.0, Shape: 0.0, Color: 0.0);
        tags.Similarity("cage", "bloom", attention, 0).Should().Be(0);
        tags.Similarity("cage", "prison", attention, 0).Should().BeGreaterThan(0);
        tags.Similarity("cage", "bloom", attention, 1).Should().BeInRange(.01, tags.Similarity("cage", "prison", attention, 1));
        tags.Explain("cage", "bloom", attention, 1).Should().Contain("по деталям: розы");
    }

    [Fact]
    public void Details_ChangeEvidenceAndExplainTheActualFeature()
    {
        var tags = Tags.WithDetails("""
            {"sword":[{"tag":"flower","weight":0.3,"label":"цветок на рукояти"}],
             "knife":[{"tag":"hole","weight":0.8,"label":"отверстие"}],
             "rose":[{"tag":"flower","weight":0.9,"label":"цветок"}]}
            """);
        var broad = new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Details = 0, Strictness = 0 };
        var picky = broad with { Details = 1 };
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"])]);
        BotPlayer.Evidence(view, tags, Mind(broad), "knife").Should().BeGreaterThan(BotPlayer.Evidence(view, tags, Mind(broad), "rose"));
        BotPlayer.Evidence(view, tags, Mind(picky), "rose").Should().BeGreaterThan(BotPlayer.Evidence(view, tags, Mind(broad), "rose"));
        BotPlayer.Evidence(view, tags, Mind(picky), "knife").Should().BeGreaterThan(BotPlayer.Evidence(view, tags, Mind(picky), "rose"));
        var line = BotPlayer.Say(view, new Random(1), tags, Mind(picky))!.Value;
        line.Text.Should().Contain("по смыслу").And.Contain("Подсказка р.1 №1");
        tags.Explain("sword", "rose", broad.Attention, 0).Should().NotContain("по деталям");
    }

    [Fact]
    public void ColloquialAccusations_AreRead_DenialOfSelfDoesNotHideThem()
    {
        var read = AccusationReader.Read(Ann, "Я не из чёрных, это Боб темнит!", Names);
        read.Should().ContainSingle().Which.Should().Match<Accusation>(a => a.Target == Bob && a.Strength == .5);
        AccusationReader.Read(Ann, "Боб врёт про своё письмо", Names).Should().ContainSingle(a => a.Target == Bob);
        AccusationReader.Read(Ann, "Боб не врёт, я проверял", Names).Should().BeEmpty();
    }

    [Fact]
    public void Defense_IsNotReadAsAccusation()
    {
        foreach (var manner in Enum.GetValues<GhostLetters.Infrastructure.Speech.SpokenStyle.Manner>())
            foreach (var seed in Enumerable.Range(0, 10))
            {
                var text = BotService.Defense("Аня", manner, new Random(seed));
                text.Should().StartWithEquivalentOf("").And.Contain("Аня");
                AccusationReader.Read(Bob, text, Names).Should().BeEmpty($"«{text}» — защита, а не обвинение");
            }
    }

    [Fact]
    public void DirectQuestion_GetsShortAnswer_AboutAskedRowOrSuspects()
    {
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"])]);
        var mind = Mind(new BotPersonality { Meaning = 1 });
        var about = BotPlayer.Answer(view, new Random(1), Tags, mind, "Аня", "Я, ты за розу в мотиве?", ["rose"])!.Value;
        about.Text.Should().StartWith("Аня, нет").And.Contain("мотив 1").And.Contain("Подсказка р.1 №1");
        about.Cards.Should().Equal("knife", "rose");
        about.Notes.Should().Equal("думаю, эта", "не эта");

        var agree = BotPlayer.Answer(view, new Random(1), Tags, mind, "Аня", "Я, ты за нож?", ["knife"])!.Value;
        agree.Text.Should().StartWith("Аня, да, мотив 1 — ");
        BotPlayer.Answer(view, new Random(1), Tags, mind, "Аня", "Я, почему мотив 1?", ["knife"])!.Value.Text.Should().StartWith("Аня, мотив 1: Подсказка р.1 №1");
        BotPlayer.Answer(view, new Random(1), Tags, mind, "Аня", "Я, почему роза?", ["rose"])!.Value.Text.Should().StartWith("Аня, я как раз не за неё: мотив 1 лучше.");

        var row = BotPlayer.Answer(view, new Random(1), Tags, mind, "Бот Боб", "Я, а что в месте?", [])!.Value;
        row.Text.Should().StartWith("Боб, ").And.MatchRegex("место [12]");

        BotPlayer.Answer(view, new Random(1), Tags, mind, "Аня", "Я, кого подозреваешь?", [])!.Value.Text.Should().StartWith("Аня, ");
    }

    [Fact]
    public void StructuredSpeech_ExplainsChecksAndUncertainty_WithinChatLimits()
    {
        var view = View(Phase.Discussion, [], Role.Detective,
            letters: [new MyLetterView(2, "sword", false)], hints: [new HintGroupView(2, ["tulip"])]);
        var line = BotPlayer.Say(view, new Random(3), Tags, Mind(new BotPersonality { Negative = 1 }))!.Value;
        line.Text.Should().Contain("Проверял:").And.Contain("по смыслу").And.Contain("Версия:").And.Contain("Подсказка р.2 №1");
        // Исчезнувшее письмо ослабляет, но не вычёркивает — разными словами.
        line.Text.Should().Match(t => t.Contains("не исключает") || t.Contains("не вычеркнуты") || t.Contains("одной проверки мало"));
        line.Text.Length.Should().BeLessThanOrEqualTo(ChatService.MaxTextLength);
        line.Cards.Count.Should().BeLessThanOrEqualTo(ChatService.MaxCards);
        line.Notes.Should().HaveSameCount(line.Cards);
        line.Notes.Should().OnlyContain(n => n.Length <= ChatService.MaxNoteLength);
        var shrug = BotPlayer.Say(view, new Random(3), Tags, Mind(new BotPersonality { Negative = 0 }))!.Value;
        shrug.Text.Should().Contain("не считаю это исключением");
    }

    [Fact]
    public void VanishedLetterWeakensButDoesNotExcludeCardSupportedByOtherClues()
    {
        // Кинжал открыли в прошлом раунде — с исчезновением меча он не связан.
        var view = View(Phase.Discussion, [], Role.Detective,
            letters: [new MyLetterView(2, "sword", false)], hints: [new HintGroupView(1, ["dagger"])]);
        var mind = Mind(new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Negative = 0.1, Compromise = 0 });
        var withoutVanishing = view with { Me = view.Me! with { Letters = [] } };
        BotPlayer.Evidence(view, Tags, mind, "knife").Should().BeLessThan(
            BotPlayer.Evidence(withoutVanishing, Tags, mind, "knife"));
        var line = BotPlayer.Say(view, new Random(3), Tags, mind)!.Value;
        var index = line.Cards.ToList().IndexOf("knife");
        index.Should().BeGreaterThanOrEqualTo(0);
        line.Notes[index].Should().Be("думаю, эта", "версия по другой улике, а не удачная проверка исчезнувшим письмом");
        line.Text.Should().NotContain("исключаю эти карты").And.Contain("ослабляет");
    }

    [Fact]
    public void VanishedLetter_OutshoneByBetterClueSameRound_DoesNotRejectTheCard()
    {
        // Меч исчез, но в том же раунде Призрак открыл кинжал — к ножу он не хуже: Призрак выбрал лучшее.
        var mind = Mind(new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Negative = 1, Compromise = 0 });
        PlayerView Of(int hintRound) => View(Phase.Discussion, [], Role.Detective,
            letters: [new MyLetterView(2, "sword", false)], hints: [new HintGroupView(hintRound, ["dagger"])]);
        var noLetter = Of(2) with { Me = Of(2).Me! with { Letters = [] } };
        var outshone = BotPlayer.Evidence(Of(2), Tags, mind, "knife");
        var rejected = BotPlayer.Evidence(Of(1), Tags, mind, "knife");
        outshone.Should().BeGreaterThan(rejected, "кинжал того же раунда объясняет, почему меч не вытащили");
        outshone.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(BotPlayer.Evidence(noLetter, Tags, mind, "knife"));

        var line = BotPlayer.Say(Of(2), new Random(3), Tags, mind)!.Value;
        line.Text.Should().Contain("выбрал лучшее");
        line.Notes.Should().NotContain(n => n.Contains("исчезла"), "нож не вычёркиваем");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvedLetterWithoutKnownLinksDoesNotClaimToAwaitItsResult(bool revealed)
    {
        var view = View(Phase.Discussion, [], Role.Detective, letters: [new MyLetterView(2, "sword", revealed)]);
        var line = BotPlayer.Say(view, new Random(3), CardTags.Empty, Mind(BotPersonality.Default))!.Value;
        line.Text.Should().NotContain("жду результат").And.NotContain("усиливает эти связи")
            .And.Contain("явных связей с картами поля я не вижу");
        line.Notes.Should().Contain("кидал эту");
    }

    [Fact]
    public void Reply_AddressesLikelyAllyAndNamesBehaviouralReasonForSuspect()
    {
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"]) ]);
        var mind = Mind(new BotPersonality { Risk = 1, Strictness = 1, Memory = 0 },
            [new ChatOpinion(Ann, "knife", 1), new ChatOpinion(Bob, "rose", 1)]);
        var reply = BotPlayer.Reply(view, new Random(0), Tags, mind)!.Value;
        reply.Text.Should().Contain("Аня,").And.Contain("пока считаю тебя мирным")
            .And.Contain("Боб из чёрных").And.Contain("хуже объясняет").And.Contain("голосовать против");
        AccusationReader.Read(Me, reply.Text, Names).Should().ContainSingle().Which.Target.Should().Be(Bob);
        BotPlayer.Reply(view with { Me = view.Me! with { Role = Role.Ghost } }, new Random(0), Tags, mind).Should().BeNull();
        BotPlayer.Reply(view with { Hints = [] }, new Random(0), Tags, mind).Should().BeNull("без улик не объявляем мирным");
    }

    [Fact]
    public void CheckingCard_IsNotAdviceOrSuspiciousBehaviour()
    {
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword"]) ]);
        var mind = Mind(new BotPersonality { Risk = 1, Strictness = 1, Memory = 0 },
            [new ChatOpinion(Ann, "knife", 1), new ChatOpinion(Bob, "rose", 1, IsCheck: true)]);
        BotPlayer.Reply(view, new Random(0), Tags, mind)!.Value.Text.Should().NotContain("Боб");
    }

    [Fact]
    public void UnrelatedLetter_DoesNotImplicateAuthorThroughClaimedTarget()
    {
        // Боб сказал: «кидал монету — исчезла, проверял нож». Потом Призрак открыл меч — явно про нож.
        var tags = new CardTags(new Dictionary<string, HashSet<string>> {
            ["knife"] = ["weapon", "blade"], ["rose"] = ["flower"], ["sword"] = ["weapon", "blade"], ["boat"] = ["water"], ["sea"] = ["water"] });
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword", "sea"])]);
        var mind = Mind(new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Risk = 1, Strictness = 0.5, Memory = 0 },
            [new ChatOpinion(Ann, "boat", 1), new ChatOpinion(Bob, "knife", 1, IsCheck: true, SourceCard: "coin")]);
        BotPlayer.Reply(view, new Random(0), tags, mind)!.Value.Text.Should().NotContain("Боб из чёрных");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectingOneOfEquallySupportedCardsIsNotSuspicious(bool tied)
    {
        var tags = new CardTags(new Dictionary<string, HashSet<string>> {
            ["knife"] = ["weapon"], ["rose"] = [tied ? "weapon" : "flower"],
            ["sword"] = ["weapon"], ["boat"] = ["water"], ["sea"] = ["water"] });
        var view = View(Phase.Discussion, [], Role.Detective, hints: [new HintGroupView(1, ["sword", "sea"])]);
        var mind = Mind(new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Risk = 1, Strictness = 0.5, Memory = 0 },
            [new ChatOpinion(Ann, "boat", 1), new ChatOpinion(Bob, "knife", -1)]);
        var reply = BotPlayer.Reply(view, new Random(0), tags, mind)!.Value.Text;
        if (tied) reply.Should().NotContain("Боб из чёрных", "другая карта ряда объясняет улики столь же хорошо");
        else reply.Should().Contain("Боб из чёрных", "отрицание единственной хорошо поддержанной версии всё ещё учитывается");
    }

    [Fact]
    public void Memory_ZeroIsBlank_OneRetainsAll_RecentGamesWeighMore()
    {
        var now = DateTimeOffset.UtcNow;
        var past = Enumerable.Range(0, 80).Select(i => new RememberedPlayer(Guid.NewGuid(), Bob,
            i < 40 ? "Killer" : "Detective", now.AddDays(-i))).ToList();
        BotMemory.Recall(past, 0).Should().BeEmpty();
        var all = BotMemory.Recall(past, 1)[Bob];
        all.Games.Should().Be(80);
        all.KillerRate.Should().BeGreaterThan(0.6);
        BotMemory.Recall(past, 0.1)[Bob].Games.Should().BeLessThan(80);
        var reversed = past.Select((p, i) => p with { FinishedAt = now.AddDays(i) });
        BotMemory.Recall(reversed, 1)[Bob].KillerRate.Should().BeLessThan(all.KillerRate);
        for (var i = 0; i < 20; i++)
        {
            var p = new BotPersonality { Memory = 0, Details = 0, Variability = 1 }.ForGame(Guid.NewGuid(), Me);
            p.Memory.Should().Be(0);
            p.Details.Should().Be(0);
        }
    }
}
