using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Games;

namespace GhostLetters.Api.Tests;

public sealed class GhostRiskAndLetterTacticsTests
{
    private static readonly Guid Me = Guid.NewGuid(), Other = Guid.NewGuid(), Ghost = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly CardTags Tags = new(new Dictionary<string, HashSet<string>> {
        ["truth"] = ["weapon", "sharp"], ["false"] = ["flower", "plant"],
        ["clear"] = ["weapon", "sharp"], ["ambiguous"] = ["weapon", "sharp", "flower", "plant"],
        ["empty"] = ["water"], ["misleading"] = ["weapon", "flower", "plant"] });
    private static BotMind Mind(double risk) => BotMind.Neutral with {
        Personality = new BotPersonality { Meaning = 1, Shape = 0, Color = 0, Risk = risk, Memory = 1, Compromise = 1, Variability = 0 },
        Names = new Dictionary<Guid, string> { [Me] = "Я", [Other] = "Аня" }
    };
    private static PlayerView View(Role role = Role.Ghost) => new(Guid.NewGuid(), 1, Phase.Discussion, 1, 3, DiscussionMode.FreeChat,
        [new(Category.Motive, ["truth", "false"])], [new(1, ["clear"])], 0,
        [new(Ghost, 0, true, Role.Ghost, false, 0), new(Me, 1, false, role, false, 0), new(Other, 2, false, null, false, 0)],
        new(Me, role, ["clear", "ambiguous", "empty"], [new(1, "clear", true)]), [0], 0, null, null, null, null, [], [], null);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TwoSimilarLettersSignalHowManyRowsShareTheSubject(bool twoTrue, bool probabilistic)
    {
        var tags = new CardTags(new Dictionary<string, HashSet<string>> {
            ["apple"] = ["food", "edible"], ["soup"] = ["food", "edible"],
            ["pear"] = ["food", "edible"], ["pie"] = ["food", "edible"],
            ["chair"] = ["furniture"], ["brick"] = ["building"] });
        var view = View() with { Board = [new(Category.Motive, ["apple", "chair"]), new(Category.Place, ["soup", "brick"])],
            Hints = [], Truth = [0, twoTrue ? 0 : 1] };
        using var tuning = BotTuning.Use(BotTuning.Default with { GhostModel = probabilistic });
        GhostCluePolicy.Choose(view, tags, Mind(.65), ["pear", "pie"]).Should().HaveCount(twoTrue ? 2 : 1);
    }

    [Fact]
    public void ASettledRowDiscountsItsDecoyForALaterLetter()
    {
        var tags = new CardTags(new Dictionary<string, HashSet<string>> {
            ["settled"] = ["metal", "tools"], ["prior"] = ["metal", "tools"],
            ["decoy"] = ["paper", "maps", "office"], ["target"] = ["paper", "maps"],
            ["clue"] = ["paper", "maps", "office"], ["other"] = ["animal"] });
        var view = View() with { Board = [new(Category.Motive, ["settled", "decoy"]), new(Category.Place, ["other", "target"])],
            Hints = [], Round = 2, Truth = [0, 1] };
        var before = GhostCluePolicy.Assess(view, tags, Mind(.5), "clue");
        var after = GhostCluePolicy.Assess(view with { Hints = [new(1, ["prior"])] }, tags, Mind(.5), "clue");
        after.FalseMatch.Should().BeLessThan(before.FalseMatch);
        after.TrueMatch.Should().Be(before.TrueMatch);
        after.Reveal.Should().BeTrue();
    }

    [Fact]
    public void GhostSendsEvidenceForTheKnownTruthFromItsOwnHand()
    {
        var view = View() with { AllowedCommands = [nameof(SendLetter)], Phase = Phase.Mailbox, Hints = [],
            Me = new(Me, Role.Ghost, ["flower", "clear"], []) };
        var tags = new CardTags(new Dictionary<string, HashSet<string>> {
            ["clear"] = ["weapon", "sharp"], ["flower"] = ["plant", "flower"],
            ["truth"] = ["weapon", "sharp"], ["false"] = ["plant", "flower"] });
        foreach (var truth in new[] { 0, 1 })
        {
            var letter = (SendLetter)BotPlayer.Decide(view with { Truth = [truth] }, new Random(0), tags, Mind(.5))!;
            letter.CardIds.Should().Equal(truth == 0 ? "clear" : "flower");
        }
        var pair = (SendLetter)BotPlayer.Decide(view with { Players = view.Players.Take(2).ToList() }, new Random(0), tags, Mind(.5))!;
        pair.CardIds.Should().BeEquivalentTo(["flower", "clear"]);
    }

    [Fact]
    public void SummonedKillerAndGhostOnlyReceivePlausibleMoves()
    {
        var ally = Guid.NewGuid();
        var killer = View(Role.Killer);
        killer = killer with { Players = [..killer.Players, new(ally, 3, false, Role.Accomplice, false, 0)],
            HuntRoles = [Role.Witness, Role.Expert], AllowedCommands = [nameof(HuntPick)], Phase = Phase.Hunt,
            TeamSuggestions = [new(ally, null, ally, Role.Witness)] };
        var proposed = (HuntPick)BotPlayer.Decide(killer, new Random(0), Tags, Mind(.5))!;
        SummonedSession.Options(killer, proposed).Cast<HuntPick>().Should().OnlyContain(c => c.Target == Other);
        var ghost = View() with { MailboxForGhost = ["clear", "misleading", "empty"] };
        SummonedSession.Options(ghost, new RevealHints(["clear"])).Cast<RevealHints>()
            .SelectMany(c => c.CardIds).Should().OnlyContain(c => c == "clear");
    }

    [Fact]
    public void CautiousGhostRejectsAmbiguityButRiskyGhostMayRevealIt()
    {
        GhostCluePolicy.Choose(View(), Tags, Mind(0), ["clear", "ambiguous", "empty"]).Should().Equal("clear");
        GhostCluePolicy.Assess(View(), Tags, Mind(1), "ambiguous").Reveal.Should().BeTrue();
        GhostCluePolicy.Assess(View(), Tags, Mind(1), "empty").Reveal.Should().BeFalse();
        GhostCluePolicy.Assess(View(), Tags, Mind(0), "misleading").Reveal.Should().BeFalse();
        GhostCluePolicy.Choose(View(), Tags, Mind(0), ["ambiguous", "empty"]).Should().BeEmpty();
    }

    [Fact]
    public void FirstClueFallback_PicksBestTruthMargin_AndNeedsSomeLinkToTruth()
    {
        GhostCluePolicy.FirstClueFallback(View(), Tags, Mind(0), ["empty", "ambiguous"]).Should().Be("ambiguous");
        GhostCluePolicy.FirstClueFallback(View(), Tags, Mind(0), ["empty"]).Should().BeNull();
        using var _ = BotTuning.Use(BotTuning.Default with { FirstClueAlways = false });
        GhostCluePolicy.FirstClueFallback(View(), Tags, Mind(0), ["ambiguous"]).Should().BeNull();
    }

    [Fact]
    public void LateRiskRequiresPublicWrongTheories_AndIgnoresKnownEvil()
    {
        var mind = Mind(0) with { Opinions = [new(Other, "false", 1)] };
        GhostCluePolicy.Assess(View(), Tags, mind, "ambiguous").Reveal.Should().BeFalse();
        GhostCluePolicy.Assess(View() with { TotalRounds = 1 }, Tags, mind, "ambiguous").Reveal.Should().BeTrue();
        var late = View() with { Round = 3 };
        GhostCluePolicy.Assess(late, Tags, mind, "ambiguous").Reveal.Should().BeTrue();
        GhostCluePolicy.Assess(late, Tags, Mind(0), "ambiguous").Reveal.Should().BeFalse();
        GhostCluePolicy.Assess(late, Tags, mind with { Opinions = [new(Other, "truth", 1)] }, "ambiguous").Reveal.Should().BeFalse();
        late = late with { Players = late.Players.Select(p => p.Id == Other ? p with { KnownRole = Role.Killer } : p).ToList() };
        GhostCluePolicy.Assess(late, Tags, mind, "ambiguous").Reveal.Should().BeFalse();
        GhostCluePolicy.Choose(View(Role.Detective), Tags, mind, ["clear"]).Should().BeEmpty();
    }

    [Fact]
    public void PublicFalseClaimChangesNextLetterAndPreventsClaimingTheReveal()
    {
        var view = View(Role.Accomplice) with { Round = 2, Hints = [], AllowedCommands = [nameof(SendLetter)],
            Me = new(Me, Role.Accomplice, ["a", "b"], []) };
        view = view with { Players = view.Players.Select(p => p.Id == Other ? p with { KnownRole = Role.Killer } : p).ToList() };
        var tags = new CardTags(new Dictionary<string, HashSet<string>> { ["a"] = ["glass"], ["b"] = ["glass"],
            ["truth"] = ["glass"], ["false"] = ["plant"] });
        BotMind FromChat(Guid author, string card, bool isPublic) => BotService.BuildMind(Me, Mind(1).Personality,
            new Dictionary<Guid, PlayerHistory>(), [new(author, 1, "Это моё письмо", [card], ["кидал эту"], isPublic)],
            new HashSet<string> { "truth", "false" }, Mind(1).Names);
        foreach (var author in new[] { Me, Other })
        foreach (var claimed in new[] { "a", "b" })
        {
            var mind = FromChat(author, claimed, true);
            var revealed = view with { Hints = [new(2, [claimed])] };
            foreach (var seed in Enumerable.Range(0, 30))
            {
                var move = (SendLetter)BotPlayer.Decide(view, new Random(seed), tags, mind)!;
                move.CardIds.Should().Equal(claimed == "a" ? "b" : "a");
                SummonedSession.Options(view, move, tags, mind.Personality).Should().Equal(move);
                BotLetterTactics.Compose(Tags, revealed, mind, [], new Random(seed)).Should().BeNull();
            }
            BotLetterTactics.Exposure(view, FromChat(author, claimed, false), claimed).Should().Be(0);
        }
        BotLetterTactics.Exposure(View(Role.Accomplice) with { Round = 2 }, FromChat(Other, "a", true), "a").Should().Be(0);
    }

    [Fact]
    public void EvilCanStealOnlyUnclaimedPublicLetter_AndRiskAffectsTiming()
    {
        var view = View(Role.Killer) with { Me = View(Role.Killer).Me! with { Letters = [] } };
        var low = Mind(0);
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, view, low, [], new Random(s))).Should().OnlyContain(x => x == null);
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, view, Mind(1), [], new Random(s))).Should().Contain(x => x != null);
        List<DiscussionLine> spoken = [new(Other, "Моя версия", [], Now)];
        var claim = Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, view, low, spoken, new Random(s))).First(x => x != null)!.Value;
        claim.Cards.Should().Equal("clear", "truth");
        claim.Notes.Should().Equal("кидал эту", "проверял эту:0");
        claim.Text.Should().Contain("мотив 1").And.Contain(Tags.AtBoard(view.Board, low.Personality).Explain("clear", "truth"));
        var unrelated = view with { Hints = [new(1, ["empty"])] };
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, unrelated, low, spoken, new Random(s))).Should().OnlyContain(x => x == null);
        spoken.Add(new(Other, "Моё письмо", ["clear"], Now.AddSeconds(1), Notes: ["кидал эту"]));
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, view, Mind(1), spoken, new Random(s))).Should().OnlyContain(x => x == null);
        spoken = [new(Other, "Я отправлял вот эту", ["clear"], Now)];
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, view, Mind(1), spoken, new Random(s))).Should().OnlyContain(x => x == null);
        var allies = view with { Players = view.Players.Select(p => p.Id == Other ? p with { KnownRole = Role.Accomplice } : p).ToList() };
        Enumerable.Range(0, 100).Select(s => BotLetterTactics.Compose(Tags, allies, low, [], new Random(s))).Should().Contain(x => x != null);
    }

    [Theory]
    [InlineData(Role.Detective)]
    [InlineData(Role.Killer)]
    public void CunningPlayerCanWaitCatchOrReclaim_WithoutRepeating(Role role)
    {
        var view = View(role);
        var mind = Mind(1) with { Accusations = [new(Me, Other, .9)] };
        var first = BotLetterTactics.Compose(Tags, view, mind, [], new Random(1))!.Value;
        first.Text.Should().Be(BotLetterTactics.WaitLine);
        List<DiscussionLine> messages = [new(Me, first.Text, first.Cards, Now, Notes: first.Notes)];
        BotLetterTactics.Pending(Me, messages).Should().BeTrue();
        BotLetterTactics.Compose(Tags, view, mind, messages, new Random(1), Now.AddSeconds(10)).Should().BeNull();
        var reclaim = BotLetterTactics.Compose(Tags, view, mind, messages, new Random(1), Now.AddSeconds(46))!.Value;
        reclaim.Cards.Should().Equal("clear", "truth");
        reclaim.Notes.Should().Equal("кидал эту", "проверял эту:0");
        messages.Add(new(Other, "Это моё", ["clear"], Now.AddSeconds(15), Notes: ["кидал эту"]));
        var caught = BotLetterTactics.Compose(Tags, view, mind, messages, new Random(1), Now.AddSeconds(20))!.Value;
        caught.Text.Should().Contain("ты назвал моё письмо своим");
        messages.Add(new(Me, caught.Text, caught.Cards, Now.AddSeconds(20), Notes: caught.Notes));
        BotLetterTactics.Pending(Me, messages).Should().BeFalse();
        BotLetterTactics.Compose(Tags, view, mind, messages, new Random(1), Now.AddSeconds(50)).Should().BeNull();
    }

    [Fact]
    public void HonestBot_WhoseLetterWasClaimed_SaysSoAtOnce_AndSuspectsTheThief()
    {
        var view = View(Role.Detective);
        var mind = Mind(.2);
        List<DiscussionLine> spoken = [new(Other, "Я отправлял вот эту — она открылась.", ["clear"], Now, Notes: ["кидал эту"])];
        var callout = BotLetterTactics.Compose(Tags, view, mind, spoken, new Random(1), Now.AddSeconds(5))!.Value;
        callout.Cards.Should().Equal("clear");
        callout.Notes.Should().Equal("кидал эту");
        AccusationReader.Read(Me, callout.Text, mind.Names).Should().Contain(a => a.Target == Other && a.Strength >= .6);
        spoken.Add(new(Me, callout.Text, callout.Cards, Now.AddSeconds(5), Notes: callout.Notes));
        BotLetterTactics.Compose(Tags, view, mind, spoken, new Random(1), Now.AddSeconds(30)).Should().BeNull("второй раз не повторяет");

        // Чёрный, у которого «украли» письмо, не разоблачает.
        BotLetterTactics.Compose(Tags, View(Role.Killer), Mind(0), spoken.Take(1).ToList(), new Random(1), Now.AddSeconds(5)).Should().BeNull();

        // Назвал моё письмо своим — бот уверен, что он врёт: подозрение уже без других улик.
        var told = mind with { Claims = [new ClaimedLetter(Other, "clear", 1)] };
        BotPlayer.DiscussionSuspicion(view, Tags, told, new Random(1)).Should().Contain("Аня");
        BotPlayer.DiscussionSuspicion(view, Tags, mind, new Random(1)).Should().NotContain("Аня");
    }

    [Fact]
    public void DebriefIsSilentUntilResult_ThenExplainsRevealedAndWithheldLetters()
    {
        var state = new GameState { Players = [new() { Id = Ghost, Role = Role.Ghost }, new() { Id = Other, Role = Role.Detective }],
            Board = [new() { Category = Category.Motive, Cards = ["truth", "false"] }], Truth = [0],
            Letters = [new() { From = Other, Round = 1, CardId = "clear", Revealed = true }, new() { From = Other, Round = 2, CardId = "empty" }] };
        GhostDebrief.Compose(state, Tags, Mind(0)).Should().BeEmpty();
        state.Result = new();
        var report = GhostDebrief.Compose(state, Tags, Mind(0));
        report.Should().HaveCount(2);
        report[0].Text.Should().Contain("Открыл").And.Contain("спасибо");
        report[1].Text.Should().Contain("закрытым").And.Contain("слабая");
        report.Should().OnlyContain(x => x.Text.Length <= 1000 && x.Cards.Count <= 5 && x.Notes.All(n => n.Length <= 30));
    }
}
