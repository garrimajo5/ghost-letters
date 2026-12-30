using GhostLetters.Infrastructure.Speech;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Games;

namespace GhostLetters.Api.Tests;

/// <summary>
/// Правки баланса (docs/BOT_WINRATE_PLAN.md): Призрак примеряет письма на стол, мирные шлют письма-проверки
/// и читают чужие исчезнувшие письма, команда Убийцы не спорит с ясными рядами. Скрытую истину читает только тот,
/// кому она положена по роли.
/// </summary>
public sealed class BotWinrateTests
{
    private static readonly Guid Ghost = Guid.NewGuid(), Me = Guid.NewGuid(), Ann = Guid.NewGuid(), Bob = Guid.NewGuid();

    // Ряд 0: кольцо | кошелёк | лодка; ряд 1: меч | кот | роза.
    private static readonly CardTags Tags = new(new Dictionary<string, HashSet<string>>
    {
        ["ring"] = ["ring", "gold", "jewel"], ["wallet"] = ["wallet", "money", "leather"], ["boat"] = ["boat", "water"],
        ["sword"] = ["sword", "steel", "weapon"], ["cat"] = ["cat", "animal", "fur"], ["rose"] = ["rose", "flower", "red"],
        // Письма: однозначные (по одной карте) и размытое.
        ["crown"] = ["gold", "jewel", "king"], ["purse"] = ["money", "leather", "bag"], ["dagger"] = ["steel", "weapon", "blade"],
        ["tulip"] = ["flower", "red", "spring"], ["blur"] = ["gold", "money", "steel", "flower"], ["stone"] = ["stone"],
    });

    private static BotMind Mind(BotPersonality? p = null, IReadOnlyList<ChatOpinion>? opinions = null) =>
        new(p ?? BotPersonality.Default, new Dictionary<Guid, PlayerHistory>(), opinions ?? [],
            new Dictionary<Guid, string> { [Ghost] = "Призрак", [Me] = "Я", [Ann] = "Аня", [Bob] = "Боб" });

    private static PlayerView View(Role role, string[] allowed, string[] hand, IReadOnlyList<int>? truth = null,
        IReadOnlyList<string>? mailbox = null, IReadOnlyList<HintGroupView>? hints = null, Phase phase = Phase.Mailbox,
        FinaleView? finale = null, IReadOnlyList<MyLetterView>? letters = null) => new(
        Guid.NewGuid(), 1, phase, 1, 4, DiscussionMode.FreeChat,
        [new BoardRowView(Category.Motive, ["ring", "wallet", "boat"]), new BoardRowView(Category.Method, ["sword", "cat", "rose"])],
        hints ?? [], 0,
        [
            new PlayerInfoView(Ghost, 0, true, Role.Ghost, false, 5),
            new PlayerInfoView(Me, 1, false, role, false, 5),
            new PlayerInfoView(Ann, 2, false, null, false, 5),
            new PlayerInfoView(Bob, 3, false, null, false, 5),
        ],
        new MeView(Me, role, hand, letters ?? []), truth, 0, mailbox, null, null, null, [], allowed, finale);

    [Fact]
    public void Tuning_ParsesOverDefaults()
    {
        var t = BotTuning.Parse("FocusBase=0, GhostPlans=false, ProbePlausible=1.5");
        t.FocusBase.Should().Be(0);
        t.GhostPlans.Should().BeFalse();
        t.ProbePlausible.Should().Be(1.5);
        t.FocusStrict.Should().Be(BotTuning.Default.FocusStrict);
        FluentActions.Invoking(() => BotTuning.Parse("Nope=1")).Should().Throw<FormatException>();
        using (BotTuning.Use(t)) BotTuning.Current.Should().Be(t);
        BotTuning.Current.Should().Be(BotTuning.Default);
    }

    [Fact]
    public void Ghost_RevealsLettersThatSharpenTheTruth_HidesThoseThatPointElsewhere()
    {
        // Истина: кошелёк и меч. Кошелёк и кинжал указывают на истину; корона — на ложное кольцо.
        var view = View(Role.Ghost, [nameof(RevealHints)], [], truth: [1, 0], mailbox: ["purse", "dagger", "crown", "stone"], phase: Phase.GhostPick);
        var reveal = (RevealHints)BotPlayer.Decide(view, new Random(1), Tags, Mind())!;
        reveal.CardIds.Should().BeEquivalentTo(["purse", "dagger"]);
    }

    [Fact]
    public void Detective_SendsAnUnambiguousProbe_NotABlurryLetter()
    {
        var view = View(Role.Detective, [nameof(SendLetter)], ["blur", "crown", "stone"]);
        var letter = (SendLetter)BotPlayer.Decide(view, new Random(1), Tags, Mind())!;
        letter.CardIds.Should().Equal("crown");
    }

    [Fact]
    public void FreshCheckBeatsAnAlreadyMissedTargetEvenWhenTheLetterIsDifferent()
    {
        var tags = CardTags.Parse("""
            {"ring":["jewelry"],"wallet":["money"],"boat":["water"],"sword":["weapon"],"cat":["animal"],"rose":["plant"],
             "crown":["jewelry"],"tiara":["jewelry"],"dagger":["weapon"]}
            """);
        var view = View(Role.Detective, [nameof(SendLetter)], ["tiara", "dagger"]) with { Round = 2 };
        var own = view with { Me = view.Me! with { Letters = [new(1, "crown", false)] } };
        var report = Mind() with { Claims = [new(Ann, "crown", 1)] };
        foreach (var (v, mind) in new[] { (own, Mind()), (view, report) })
        {
            var proposed = (SendLetter)BotPlayer.Decide(v, new Random(1), tags, mind)!;
            proposed.CardIds.Should().Equal("dagger");
            SummonedSession.Options(v, proposed, tags, mind.Personality, mind).Cast<SendLetter>()
                .Should().OnlyContain(l => l.CardIds.Single() == "dagger");
        }
        var forced = own with { Me = own.Me! with { Hand = ["tiara", "unrelated"] } };
        ((SendLetter)BotPlayer.Decide(forced, new Random(1), tags, Mind())!).CardIds.Should().Equal("tiara");
    }

    [Fact]
    public void ASharedThemeSplitsAnOpenRowAndASeparateLetterCanThenConfirmOneCandidate()
    {
        var tags = CardTags.Parse("""
            {"oak":["tree","acorn"],"pine":["tree","cone"],"ring":["jewelry"],"coin":["money"],"ship":["sea"],
             "forest":["tree"],"crown":["jewelry"],"nut":["acorn"]}
            """);
        var view = View(Role.Detective, [nameof(SendLetter)], ["forest", "crown"]) with {
            Board = [new(Category.Motive, ["oak", "pine", "ring", "coin", "ship"])]
        };
        string Pick(PlayerView v) => ((SendLetter)BotPlayer.Decide(v, new Random(1), tags, Mind())!).CardIds.Single();
        Pick(view).Should().Be("forest");
        var next = view with { Round = 2, Me = view.Me! with { Hand = ["nut", "crown"] } };
        Pick(next with { Hints = [new(1, ["forest"])] }).Should().Be("nut");
        Pick(next with { Me = next.Me! with { Letters = [new(1, "forest", false)] } }).Should().Be("crown");
    }

    [Fact]
    public void TwoLettersShouldAskDifferentQuestions()
    {
        var tags = CardTags.Parse("""
            {"ring":["jewelry"],"wallet":["money"],"boat":["water"],"sword":["weapon"],"cat":["animal"],"rose":["plant"],
             "crown":["jewelry"],"tiara":["jewelry"],"dagger":["weapon"]}
            """);
        var view = View(Role.Detective, [nameof(SendLetter)], ["tiara", "crown", "dagger"]);
        view = view with { Players = view.Players.Take(2).ToArray() };
        var proposed = (SendLetter)BotPlayer.Decide(view, new Random(1), tags, Mind())!;
        proposed.CardIds.Should().HaveCount(2).And.Contain("dagger");
        SummonedSession.Options(view, proposed, tags).Cast<SendLetter>()
            .Should().OnlyContain(l => l.CardIds.Contains("dagger"));
    }

    [Fact]
    public void Detectives_SplitCloseProbesBetweenSeats()
    {
        // Корона и кинжал — равноценные проверки; игроки на соседних местах берут разные.
        PlayerView ForSeat(Guid id, int seat)
        {
            var v = View(Role.Detective, [nameof(SendLetter)], seat == 1 ? ["crown", "dagger"] : ["dagger", "crown"]);
            return v with
            {
                Players = v.Players.Select(p => p.Id == id ? p with { Seat = 1 } : p.Id == Me ? p with { Seat = seat } : p).ToList(),
            };
        }

        var first = ((SendLetter)BotPlayer.Decide(ForSeat(Ann, 1), new Random(1), Tags, Mind())!).CardIds.Single();
        var second = ((SendLetter)BotPlayer.Decide(ForSeat(Ann, 2), new Random(1), Tags, Mind())!).CardIds.Single();
        new[] { first, second }.Should().BeEquivalentTo(["crown", "dagger"]);
    }

    [Fact]
    public void OthersVanishedLetter_WeakensTheCardItChecked()
    {
        // Аня сказала: «кидал корону — проверял кольцо», короны среди открытых писем нет — значит, исчезла.
        var view = View(Role.Detective, [], ["stone"], phase: Phase.Discussion);
        var claim = new ChatOpinion(Ann, "ring", .5, IsCheck: true, SourceCard: "crown");
        var plain = BotPlayer.Evidence(view, Tags, Mind(), "ring");
        BotPlayer.Evidence(view, Tags, Mind(opinions: [claim]), "ring").Should().BeLessThan(plain);
        BotPlayer.Evidence(view, Tags, Mind(opinions: [claim]), "wallet").Should().Be(BotPlayer.Evidence(view, Tags, Mind(), "wallet"));

        // Если корону открыли, это не исчезнувшее письмо.
        // (Замысел «кидал на кольцо» при открытой короне кольцо, наоборот, поднимает — это отдельная механика.)
        var shown = view with { Hints = [new HintGroupView(1, ["crown"])] };
        using (BotTuning.Use(BotTuning.Default with { TheoryIntent = 0 }))
            BotPlayer.Evidence(shown, Tags, Mind(opinions: [claim]), "ring").Should().Be(BotPlayer.Evidence(shown, Tags, Mind(), "ring"));
        BotPlayer.Evidence(shown, Tags, Mind(opinions: [claim]), "ring").Should().BeGreaterThanOrEqualTo(BotPlayer.Evidence(shown, Tags, Mind(), "ring"));
        using (BotTuning.Use(BotTuning.Default with { OthersVanished = 0 }))
            BotPlayer.Evidence(view, Tags, Mind(opinions: [claim]), "ring").Should().Be(plain);
    }

    [Fact]
    public void Killer_UsuallyVotesWithTheTableOnAClearRow()
    {
        // Открыт кошелёк — ряд мотива ясен: кошелёк истинен. Голос против выдал бы Убийцу и ничего не изменил.
        var stage = new VoteStageView(0, VoteStageKind.Row, 0, 1, [0, 1, 2], []);
        var finale = new FinaleView(stage, 3, null, [], [], [], null, null, null, [], []);
        var view = View(Role.Killer, [nameof(CastVote)], ["stone"], truth: [1, 0], hints: [new HintGroupView(1, ["purse"])],
            phase: Phase.Voting, finale: finale);
        var risky = Mind(BotPersonality.Default with { Risk = 1 });
        var honest = Enumerable.Range(0, 200).Count(s => ((CastVote)BotPlayer.Decide(view, new Random(s), Tags, risky)!).Column == 1);
        honest.Should().BeGreaterThan(120);
        using (BotTuning.Use(BotTuning.Default with { KillerBlend = false }))
            Enumerable.Range(0, 200).Count(s => ((CastVote)BotPlayer.Decide(view, new Random(s), Tags, risky)!).Column == 1)
                .Should().BeLessThan(honest);
    }

    [Fact]
    public void Bot_RepliesToAnotherPlayersVersion_ByName()
    {
        // Аня высказалась о каждой карте поля — бот, говоря о любом ряду, откликается ей по имени.
        // Улики есть (кошелёк и кинжал) — боту есть на что опереться, наугад он не говорит.
        var view = View(Role.Detective, [], ["stone"], phase: Phase.Discussion, hints: [new HintGroupView(1, ["purse", "dagger"])]);
        string[] board = ["ring", "wallet", "boat", "sword", "cat", "rose"];
        var opinions = board.Select(c => new ChatOpinion(Ann, c, .5)).ToList();
        var text = BotPlayer.Say(view, new Random(3), Tags, Mind(opinions: opinions))!.Value.Text;
        // Или обвиняет Аню — тогда не соглашается с ней «по-дружески» в той же реплике.
        text.Should().Match(t => t.Contains("Аня, согласен.") || t.Contains("Аня, тут не соглашусь.") ||
            (t.Contains("Аня из чёрных") && !t.Contains("Аня, согласен")));
        BotPlayer.Say(view, new Random(3), Tags, Mind())!.Value.Text.Should().NotContain("Аня,");
    }

    [Fact]
    public void Bot_RepliesOnlyToWhatWasSaidAloud_AndNamesTheRound()
    {
        var view = View(Role.Detective, [], ["stone"], phase: Phase.Discussion, hints: [new HintGroupView(1, ["purse", "dagger"])]);
        string[] board = ["ring", "wallet", "boat", "sword", "cat", "rose"];
        // Аня ещё ничего не говорила вслух — её ночной шёпот команде бот не слышал и не спорит с ним.
        var whispered = board.Select(c => new ChatOpinion(Ann, c, .5) { Public = false, Round = view.Round }).ToList();
        foreach (var seed in Enumerable.Range(0, 20))
            BotPlayer.Say(view, new Random(seed), Tags, Mind(opinions: whispered))!.Value.Text.Should().NotContain("Аня,");
        // Сказанное в прошлом раунде — с пометкой, о каком раунде речь.
        // Аня говорила то, что сходится с уликами (кошелёк, меч), — бот откликается ей, а не подозревает.
        var earlier = new[] { "wallet", "sword" }.Select(c => new ChatOpinion(Ann, c, .5) { Round = view.Round - 1 }).ToList();
        var texts = Enumerable.Range(0, 20).Select(seed => BotPlayer.Say(view, new Random(seed), Tags, Mind(opinions: earlier))!.Value.Text).ToList();
        texts.Where(t => t.StartsWith("Аня,") || t.Contains("\nАня,") || t.Contains(" Аня,")).Should().NotBeEmpty()
            .And.OnlyContain(t => t.Contains("в прошлом раунде") || t.Contains("раньше"));
    }

    [Fact]
    public void Bot_PlansWhatToSay_FromTheGame()
    {
        var hints = new[] { new HintGroupView(1, ["purse", "dagger"]) };
        var view = View(Role.Detective, [], ["stone"], phase: Phase.Discussion, hints: hints);
        var planned = BotPlayer.SayPlanned(view, new Random(3), Tags, Mind())!.Value;
        planned.Intent.Should().NotBeNull();
        var version = planned.Intent!.Thoughts.First(t => t.Kind is ThoughtKind.Version or ThoughtKind.VersionSure or ThoughtKind.VersionDoubt or ThoughtKind.Tentative);
        planned.Line.Text.Should().ContainEquivalentOf(version.Card!.Split(' ')[0]).And.Contain(version.Card!.Split(' ')[1]);
        planned.Intent.Thoughts.Should().Contain(t => t.Kind == ThoughtKind.Link && t.Hint != null);

        // Два письма исчезли подряд — досада; письмо открыли — радость или уверенность.
        var lost = view with { Me = view.Me! with { Letters = [new MyLetterView(1, "crown", false), new MyLetterView(1, "tulip", false)] } };
        BotPlayer.SayPlanned(lost, new Random(3), Tags, Mind())!.Value.Intent!.Mood.Should().Be(SpeechMood.Frustrated);
        var open = view with { Me = view.Me! with { Letters = [new MyLetterView(1, "purse", true)] } };
        BotPlayer.SayPlanned(open, new Random(3), Tags, Mind())!.Value.Intent!.Mood.Should().BeOneOf(SpeechMood.Excited, SpeechMood.Confident);
        BotPlayer.SayPlanned(open, new Random(3), Tags, Mind())!.Value.Intent!.Thoughts[0].Kind.Should().Be(ThoughtKind.ClaimOpen);
    }

    [Fact]
    public void LetterChecks_GroupOnlyTargetsWithTheSameReason()
    {
        var tags = new CardTags(new Dictionary<string, HashSet<string>>
        {
            ["stove"] = ["electric", "cook"], ["remote"] = ["electric"],
            ["apron"] = ["cook"], ["pan"] = ["cook"],
        });
        var view = View(Role.Detective, [], [], phase: Phase.Discussion,
            letters: [new MyLetterView(1, "stove", false)]) with
        {
            Board = [new(Category.Motive, ["remote", "apron", "pan"])],
        };
        var line = BotPlayer.SayPlanned(view, new Random(3), tags, Mind())!.Value;
        var checks = line.Intent!.Thoughts.Where(t => t.Kind == ThoughtKind.Check).ToList();
        checks.Should().HaveCount(2);
        checks.Single(t => t.Cards!.Contains("мотив 1")).Cards.Should().Equal("мотив 1");
        checks.Single(t => t.Cards!.Contains("мотив 2")).Cards.Should().BeEquivalentTo(["мотив 2", "мотив 3"]);
        foreach (var check in checks) line.Line.Text.Should().Contain(check.Why!);
    }

    [Fact]
    public void Bot_DoesNotGuess_WithoutAnyClues()
    {
        var view = View(Role.Detective, [], ["stone"], phase: Phase.Discussion);
        var line = BotPlayer.Say(view, new Random(3), Tags, Mind())!.Value;
        line.Text.Should().NotContain("Версия:");
        line.Notes.Should().NotContain("думаю, эта");
    }

    [Fact]
    public void Nominations_FollowWhatHappened()
    {
        // Роли открыты: Аня — Убийца, Боб угадал оба ряда и указал на Аню.
        var finale = new FinaleView(null, 3, null,
            [new VoteRecordView(0, 1, Bob, 1, null), new VoteRecordView(1, 1, Bob, 0, null), new VoteRecordView(2, 1, Bob, null, Ann)],
            [new VoteOutcomeView(0, VoteStageKind.Row, 0, 1, null, true, false, null), new VoteOutcomeView(1, VoteStageKind.Row, 1, 0, null, true, false, null)],
            [], null, null, null, [], []);
        var view = View(Role.Detective, [nameof(Nominate)], [], truth: [1, 0], phase: Phase.AwardNomination, finale: finale);
        view = view with { Players = view.Players.Select(p => p.Id == Ann ? p with { KnownRole = Role.Killer }
            : p.Id == Bob ? p with { KnownRole = Role.Detective } : p).ToList() };
        var picks = Enumerable.Range(0, 200).Select(seed => (Nominate)BotPlayer.Decide(view, new Random(seed), Tags, Mind())!)
            .Where(n => n.Code is not null).ToList();
        picks.Should().NotBeEmpty();
        picks.Where(n => n.Code == "best_liar").Should().OnlyContain(n => n.Nominee == Ann);
        picks.Where(n => n.Code is "sherlock" or "ghost_whisperer").Should().OnlyContain(n => n.Nominee == Bob);
        picks.Should().NotContain(n => n.Nominee == Ghost);
    }
}
