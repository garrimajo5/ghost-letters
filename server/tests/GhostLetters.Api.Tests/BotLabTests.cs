using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;

namespace GhostLetters.Api.Tests;

/// <summary>Лаборатория мыслей: своя раскладка и подсказки — мысли каждого характера и совет Призрака-бота.</summary>
public sealed class BotLabTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // Ряд «Мотив»: кольцо | кошелёк | лодка; «Способ»: меч | кот | роза.
    private static readonly CardTags Tags = new(new Dictionary<string, HashSet<string>>
    {
        ["ring"] = ["ring", "gold", "jewel"], ["wallet"] = ["wallet", "money", "leather"], ["boat"] = ["boat", "water"],
        ["sword"] = ["sword", "steel", "weapon"], ["cat"] = ["cat", "animal", "fur"], ["rose"] = ["rose", "flower", "red"],
        ["crown"] = ["gold", "jewel", "king"], ["knife"] = ["steel", "weapon", "kitchen"], ["purse"] = ["money", "leather", "bag"],
        ["stone"] = ["stone"],
    });

    private static readonly LabRow[] Board = [new("Motive", ["ring", "wallet", "boat"]), new("Method", ["sword", "cat", "rose"])];

    private static readonly BoardRowView[] LockBoard = [
        new(Category.Motive, ["orig_0471","orig_0429","orig_0556","orig_0675","orig_0276"]),
        new(Category.Place, ["orig_0691","orig_0619","orig_0123","orig_0406","orig_0722"]),
        new(Category.Method, ["orig_0246","orig_0762","orig_0353","orig_0356","orig_0371"]),
        new(Category.Secret, ["orig_0720","orig_0209","orig_0488","orig_0425","orig_0602"])];

    [Theory]
    [InlineData("Пуаро")]
    [InlineData("Коломбо")]
    [InlineData("Жеглов")]
    public void OneLockCanPointToBothCuffsAndValve(string name)
    {
        var tags = Catalog();
        var p = BotPresets.All.Single(b => b.Name == name).P.Clamped();
        var me = Guid.NewGuid();
        var players = Enumerable.Range(0, 6).Select(i => new PlayerInfoView(i == 1 ? me : Guid.NewGuid(), i, i == 0, null, false, 5)).ToArray();
        var view = new PlayerView(Guid.NewGuid(), 1, Phase.Discussion, 3, 4, DiscussionMode.FreeChat, LockBoard,
            [new(0, ["orig_0233"]), new(1, ["orig_0136"]), new(2, []), new(3, ["orig_0217"])], 0, players,
            new(me, Role.Detective, [], [new(3, "orig_0193", false)]), null, 0, null, null, null, null, [], [], null);
        var mind = BotMind.Neutral with { Personality = p };
        var reading = tags.AtTable(view, p);
        foreach (var h in new[] { "orig_0233", "orig_0136", "orig_0193", "orig_0217", "orig_0666" })
            output.WriteLine($"{tags.NameOf(h)} " + string.Join(", ", LockBoard.SelectMany(r => r.Cards)
                .OrderByDescending(c => reading.Similarity(h, c)).Take(5).Select(c => $"{tags.NameOf(c)} {reading.Similarity(h, c):F3}")));
        var speech = BotPlayer.Say(view, new Random(2), tags, mind)!.Value;
        output.WriteLine(speech.Text + string.Join(",", speech.Notes));
        var theory = BotPlayer.Theory(view, tags, mind)!;
        var clue = theory.Explanations.Single(h => h.Hint == "orig_0136");
        var plan = BotPlayer.Plan(view, tags, mind, new Random(1));
        output.WriteLine(string.Join(",", plan) + " " + clue.Card + " " + clue.SecondCard);
        speech.Text.Should().Contain("ворон").And.Contain("коса").And.Contain("не вычёркиваю");
        speech.Cards.Zip(speech.Notes).Should().NotContain(x => x.First == "orig_0619" && x.Second.Contains("исчезла"));
        new[] { clue.Card, clue.SecondCard }.Should().BeEquivalentTo("orig_0246", "orig_0425");
        plan[2].Should().Be(0);
        // Even without a competing scythe, the raven makes a missed squirrel inconclusive.
        var noScythe = view with { Hints = [.. view.Hints.Take(3), new(3, [])] };
        var noRaven = noScythe with { Board = [LockBoard[0], LockBoard[1],
            new(Category.Method, [.. LockBoard[2].Cards.Take(4), "orig_0134"]), LockBoard[3]] };
        double Penalty(PlayerView v) => BotPlayer.Evidence(v with { Me = v.Me! with { Letters = [] } }, tags, mind, "orig_0619") -
            BotPlayer.Evidence(v, tags, mind, "orig_0619");
        Penalty(noScythe).Should().BeLessThan(Penalty(noRaven));
    }

    [Fact]
    public void LockStillExplainsTheValveAfterPublicMissesAndBaton()
    {
        var players = new[] { "Ватсон", "Жеглов", "Коломбо", "Марпл", "Пуаро" }
            .Select((name, i) => (name, id: new Guid(i + 1, 0, 0, new byte[8]))).ToDictionary(x => x.id, x => x.name);
        var ids = players.Keys.ToList();
        string[][] letters = [
            ["0399", "0493", "0274", "0464", "0136"], ["0368", "0354", "0474", "0098", "0610"],
            ["0475", "0162", "0193", "0635", "0666"], ["0472", "0112", "0165", "0701", "0141"]];
        // The fourth letters were private. Only the first three sets of checks were reported.
        BotService.MindMessage Report(int r, int seat, string[] checks, string[] versions)
        {
            var letter = letters[r - 1][seat];
            var check = letter == "0136" ? "проверял эту:0" : "проверял эту, исчезла:0";
            return new(ids[seat], r, checks.Length == 0 ? "Кидал почти наугад." : "Проверял.",
                new[] { letter }.Concat(checks).Concat(versions).Select(c => "orig_" + c).ToList(),
                ["кидал эту", .. checks.Select(c => letter == "0136" && c == "0425" ? "проверял эту; думаю, эта:0" : check),
                    .. versions.Select(_ => "думаю, эта")], true);
        }
        BotService.MindMessage[] reports = [
            Report(1, 0, [], []), Report(1, 1, ["0123"], ["0425"]), Report(1, 2, ["0356"], ["0425", "0619", "0246"]),
            Report(1, 3, [], ["0425"]), Report(1, 4, ["0425", "0246"], ["0619"]),
            Report(2, 0, ["0356"], []), Report(2, 1, ["0675", "0762"], ["0425"]),
            Report(2, 2, ["0488", "0722", "0675"], ["0425", "0619"]), Report(2, 3, ["0276", "0762"], []),
            Report(2, 4, ["0406", "0556"], ["0425", "0619"]), Report(3, 1, ["0371"], ["0619"]),
            Report(3, 2, ["0602", "0619"], ["0425", "0471"]), Report(3, 3, ["0488"], []),
            Report(3, 4, ["0762", "0471", "0246"], ["0425", "0619"]), Report(3, 0, ["0675"], ["0425"])];
        var tags = Catalog();
        foreach (var seat in new[] { 1, 2, 4 })
        {
            var me = ids[seat];
            var p = BotPresets.All.Single(b => b.Name == players[me]).P.Clamped();
            var mind = BotService.BuildMind(me, p, new Dictionary<Guid, PlayerHistory>(), reports,
                LockBoard.SelectMany(r => r.Cards).ToHashSet(), players);
            var own = letters.Select((row, r) => new MyLetterView(r + 1, "orig_" + row[seat], row[seat] == "0136")).ToList();
            var view = new PlayerView(Guid.Empty, 1, Phase.Voting, 4, 4, DiscussionMode.FreeChat, LockBoard,
                [new(0, ["orig_0233"]), new(1, ["orig_0136"]), new(2, []), new(3, ["orig_0217"]), new(4, [])], 0,
                [new(Guid.Empty, 0, true, Role.Ghost, false, 5), .. ids.Select((id, i) => new PlayerInfoView(id, i + 1, false, null, false, 5))],
                new(me, Role.Detective, [], own), null, 0, null, null, null, null, [], [], null);
            var votes = BotPlayer.Plan(view, tags, mind, new Random(1));
            output.WriteLine($"{players[me]} {string.Join(",", votes)}");
            votes[2].Should().Be(0, players[me]);
        }
    }

    [Fact]
    public void RoleHistorySeparatesRecordedOpinionsFromRoundLimitedReconstruction()
    {
        var players = new[] { Role.Ghost, Role.Detective, Role.Killer, Role.Accomplice, Role.Detective, Role.Witness }
            .Select((role, i) => new PlayerState { Id = Guid.NewGuid(), Seat = i, Role = role }).ToList();
        var names = players.ToDictionary(p => p.Id, p => new[] { "Федя", "Пуаро", "Ватсон", "Марпл", "Жеглов", "Коломбо" }[p.Seat]);
        var me = players[1].Id;
        var watson = players[2].Id;
        var marple = players[3].Id;
        var state = new GameState
        {
            Round = 2, TotalRounds = 2, Players = players,
            Board = [new() { Category = Category.Motive, Cards = ["ring", "wallet", "boat"] }],
            Hints = [new() { Round = 1 }, new() { Round = 2, Cards = ["crown"] }],
            VoteRecords = [new() { Voter = players[4].Id, Suspect = marple, Attempt = 1 }]
        };
        var bots = new Dictionary<Guid, BotPersonality> { [me] = BotPersonality.Default, [players[5].Id] = BotPersonality.Default };
        List<BotService.MindMessage> messages = [
            new(watson, 1, "Кидал почти наугад.", ["stone"], ["кидал эту"], true),
            new(marple, 1, "Не вижу связи.", ["knife", "ring"], ["кидала эту", "думаю, эта"], true),
            new(players[4].Id, 1, null, ["rose"], ["кидал эту"], true),
            new(watson, 2, "Проверял кольцо.", ["stone", "ring"], ["кидал эту", "проверял эту:0"], true),
            new(players[4].Id, 2, "Подозреваю Марпл.", [], [], true),
            new(players[4].Id, 1, "Убийца Ватсон.", [], [], false)];
        List<ReviewRole> Review() => BotLabService.ReviewRoles(state, Tags, names, bots, messages, default);
        var history = Review();
        var first = history.Where(h => h.Observer == "Пуаро" && h.Round == 1).ToList();
        first.Should().OnlyContain(h => h.Reconstructed && h.Role == null);
        var neutral = first.Single(h => h.Target == "Жеглов").Black;
        foreach (var target in new[] { "Марпл", "Ватсон" })
        {
            var read = first.Single(h => h.Target == target);
            read.Black.Should().BeGreaterThan(neutral!.Value);
            read.Reasons.Should().Contain(r => r.Contains("не объяснил"));
        }
        history.Single(h => h.Observer == "Пуаро" && h.Round == 2 && h.Target == "Ватсон")
            .Reasons.Should().NotContain(r => r.Contains("не объяснил"));
        history.Should().Contain(h => h.Observer == "Коломбо" && h.Target == "Ватсон" && h.Role == "Killer");
        history.Should().NotContain(h => h.Observer == "Жеглов" && h.Round == 1);
        history.Should().Contain(h => h.Observer == "Жеглов" && h.Target == "Марпл" && h.Stage == "Голос за арест");
        state.RoleSnapshots.Add(new(1, me, "Обсуждение", [new(watson, .777, null, ["Запись"])]));
        var saved = Review();
        saved.Should().NotContain(h => h.Reconstructed);
        saved.Should().Contain(h => h.Black == .777 && h.Reasons.Contains("Запись"));
    }

    [Fact]
    public void FourCluesCanFormTwoIndependentArguments()
    {
        var tags = Catalog();
        const string soap = "orig_0142";
        var saved = tags.AnnotationOf(soap) with {
            Details = [new("flower", .10757575757575756, "Цветок"), new("plant", .06, "Растение")]
        };
        tags = tags.WithAnnotations(new Dictionary<string, CardAnnotation> { [soap] = saved });
        BoardRowView[] board = [
            new(Category.Motive, ["orig_0562","orig_0714","orig_0670","orig_0715","orig_0731"]),
            new(Category.Place, ["orig_0142","orig_0215","orig_0181","orig_0692","orig_0641"]),
            new(Category.Method, ["orig_0238","orig_0090","orig_0287","orig_0178","zhizha_0072"]),
            new(Category.Secret, ["zhizha_0067","orig_0183","zhizha_0066","orig_0164","orig_0257"])];
        var group = new[] { "orig_0206", "orig_0165", "zhizha_0179", "zhizha_0053" };
        var bot = SummonedBot.All.Single(b => b.Name == "Лида");
        var players = SummonedBot.All.Take(6).Select((b, i) => new PlayerInfoView(b.Id, i, i == 0, null, false, 5)).ToArray();
        var view = new PlayerView(Guid.Empty, 1, Phase.Discussion, 3, 4, DiscussionMode.FreeChat, board,
            [new(0, []), new(1, ["orig_0550"]), new(2, []), new(3, group)], 0, players,
            new(bot.Id, Role.Detective, [], [new(3, "zhizha_0179", true)]), null, 0, null, null, null, null, [], [], null);
        var mind = BotMind.Neutral with { Personality = bot.Traits };
        var theory = BotPlayer.Theory(view, tags, mind)!;
        var reading = tags.AtTable(view, bot.Traits);
        foreach (var e in theory.Explanations)
            output.WriteLine($"{tags.NameOf(e.Hint)} → {e.Card} {e.Kind} {e.SecondCard}: " + string.Join(", ", board.SelectMany(r => r.Cards)
                .OrderByDescending(c => reading.Similarity(e.Hint, c)).Take(4).Select(c => $"{tags.NameOf(c)} {reading.Similarity(e.Hint, c):F3}")));
        output.WriteLine(string.Join(",", theory.Best));
        var draft = BotPlayer.Say(view, new Random(2), tags, mind)!.Value.Text;
        output.WriteLine(draft);
        var focus = SummonedSpeech.DiscussionFocus(draft, board, view.Hints, 3, bot.Number, "zhizha_0179");
        var speech = SummonedSpeech.RenderPlan(bot, focus, focus.Cards.ToDictionary(c => c.Id, c => tags.NameOf(c.Id)!), 3);
        output.WriteLine(speech);
        focus.Readings.Select(r => r.Letter).Should().BeEquivalentTo(group);
        speech.Split("бонсай").Should().HaveCount(2);
        speech.Split("кирпич").Should().HaveCount(2);
        speech.Should().Contain("по цвету подходит и другая карта");
        theory.Best.Should().Equal("orig_0670", "orig_0142", "orig_0090", "orig_0257");
        foreach (var hint in new[] { "orig_0206", "zhizha_0179" })
        {
            var link = theory.Explanations.Single(e => e.Hint == hint);
            link.Card.Should().Be("orig_0670");
            link.PossibleLink!.Card.Should().Be(soap);
            link.PossibleLink.InVersion.Should().BeTrue();
            link.PossibleLink.Reason.Should().Contain("цветок").And.Contain("растение");
            reading.Similarity(hint, soap).Should().BeGreaterThan(.05);
            tags.AtBoard(board, bot.Traits, [new(3, [hint, hint])], 3).RepeatedDetail(hint, soap).Should().BeNull();
            tags.AtTable(view, bot.Traits with { Details = 0 }).RepeatedDetail(hint, soap).Should().BeNull();
        }
        var reordered = view with { Hints = [.. view.Hints.Take(3), new(3, group.Reverse().ToArray())] };
        BotPlayer.Theory(reordered, tags, mind)!.Best.Should().Equal(theory.Best);
    }

    private static CardTags Catalog()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "client", "assets", "cards"))) dir = dir.Parent;
        var cards = Path.Combine(dir!.FullName, "client", "assets", "cards");
        return CardTags.Parse(File.ReadAllText(Path.Combine(cards, "tags.json")))
            .WithDetails(File.ReadAllText(Path.Combine(cards, "details.json")))
            .WithAssociations(File.ReadAllText(Path.Combine(cards, "associations.json")))
            .WithNames(File.ReadAllText(Path.Combine(cards, "names.json")))
            .WithReviewedWeights(File.ReadAllText(Path.Combine(cards, "weights.json")));
    }

    private static readonly BoardRowView[] SmokerBoard = [
            new(Category.Motive, ["orig_0492", "orig_0402", "zhizha_0021", "orig_0188", "orig_0541"]),
            new(Category.Place, ["orig_0277", "orig_0175", "orig_0350", "zhizha_0130", "orig_0024"]),
            new(Category.Method, ["zhizha_0041", "zhizha_0002", "orig_0447", "zhizha_0083", "orig_0099"]),
            new(Category.Secret, ["orig_0352", "orig_0512", "zhizha_0060", "zhizha_0051", "zhizha_0045"])];

    [Fact]
    public void BeekeepersSmokerPointsToHoneycombBeforeTheWheelbarrowHandle()
    {
        const string smoker = "zhizha_0145", comb = "zhizha_0002", barrow = "zhizha_0051";
        var board = SmokerBoard;
        var catalog = Catalog();
        foreach (var bot in SummonedBot.All)
        {
            var reading = catalog.AtBoard(board, bot.Traits);
            output.WriteLine($"{bot.Name}: соты {reading.Similarity(smoker, comb):F3}, тачка {reading.Similarity(smoker, barrow):F3}, {reading.Explain(smoker, comb)}");
            board.SelectMany(r => r.Cards).MaxBy(c => reading.Similarity(smoker, c)).Should().Be(comb, bot.Name);
            reading.Explain(smoker, comb).Should().MatchRegex("пч[её]л|м[её]д");
        }
    }

    [Fact]
    public void MirkallaCanTestAnotherLeadAfterTheAnchorInsteadOfRepeatingTheBottle()
    {
        var catalog = Catalog();
        var bot = SummonedBot.All.Single(b => b.Name == "Миркалла");
        var players = SummonedBot.All.Where(b => b.Id != bot.Id).Take(5).Append(bot).Select((b, i) =>
            new PlayerInfoView(b.Id, i, i == 0, null, false, 5)).ToArray();
        // The last draw was appended automatically after the fourth letter was sent.
        string[] hand = ["orig_0516", "orig_0598", "zhizha_0057", "orig_0678", "orig_0601"];
        var view = new PlayerView(Guid.NewGuid(), 1, Phase.Mailbox, 4, 4, DiscussionMode.FreeChat, SmokerBoard,
            [new(0, []), new(1, []), new(2, []), new(3, ["zhizha_0145"])], 0, players,
            new(bot.Id, Role.Detective, hand, [new(1, "orig_0264", false), new(2, "orig_0349", false), new(3, "zhizha_0145", true)]),
            null, 0, null, null, null, null, [], [nameof(SendLetter)], null);
        string[][] reports = [
            ["orig_0715", "orig_0250", "orig_0134", "orig_0708"],
            ["orig_0373", "orig_0416", "orig_0101", "orig_0202"],
            ["zhizha_0104", "orig_0270", "orig_0500", "orig_0451"]];
        var mind = BotMind.Neutral with {
            Personality = bot.Traits,
            Claims = reports.SelectMany((round, r) => round.Select((id, i) => new ClaimedLetter(players[i + 1].Id, id, r + 1))).ToList()
        };
        var reading = catalog.AtTable(view, bot.Traits);
        foreach (var letter in hand)
            output.WriteLine($"{catalog.NameOf(letter)}: " + string.Join(", ", SmokerBoard.SelectMany(r => r.Cards)
                .OrderByDescending(c => reading.Similarity(letter, c)).Take(3).Select(c => $"{catalog.NameOf(c)} {reading.Similarity(letter, c):F3}")));
        var proposed = (SendLetter)BotPlayer.Decide(view, new Random(42), catalog, mind)!;
        var options = SummonedSession.Options(view, proposed, catalog, bot.Traits, mind).Cast<SendLetter>().ToList();
        output.WriteLine("Варианты: " + string.Join(", ", options.Select(o => catalog.NameOf(o.CardIds.Single()))));
        proposed.CardIds.Should().NotContain("orig_0601");
        options.Should().NotBeEmpty().And.OnlyContain(l => !l.CardIds.Contains("orig_0601"));
    }

    [Fact]
    public void HelmetCameraAndGlassesKeepTheSecurityCameraAheadOfMeasuringTools()
    {
        const string helmet = "orig_0475", glasses = "orig_0028", camera = "orig_0660";
        LabRow[] board = [
            new("Motive", ["orig_0652","orig_0273","orig_0357","zhizha_0051","orig_0114"]),
            new("Place", ["zhizha_0190",camera,"zhizha_0064","orig_0479","zhizha_0164"]),
            new("Method", ["orig_0502","orig_0233","zhizha_0120","zhizha_0188","orig_0737"]),
            new("Secret", ["zhizha_0161","orig_0599","orig_0221","zhizha_0006","orig_0461"])];
        LabHint[] hints = [new(0,["orig_0480"]), new(1,["orig_0653","orig_0492"]), new(2,[helmet,glasses]),
            new(3,["orig_0219","orig_0265"]), new(4,["zhizha_0111"])];
        var catalog = Catalog();
        var reading = catalog.AtBoard(board.Select(r => new BoardRowView(Enum.Parse<Category>(r.Category), r.Cards)).ToList());
        var candidates = board.SelectMany(r => r.Cards).ToArray();
        foreach (var letter in new[] { helmet, glasses })
            Assert.Equal(camera, candidates.MaxBy(c => reading.Similarity(letter, c)));
        Assert.Contains("экшн-камера", reading.Explain(helmet, camera));
        var final = BotLabService.Think(new(board, hints, Bots: ["Ивра","Савватий","Миркалла","Бис","Вельсар"]), catalog);
        Assert.All(final.Bots, b => Assert.Equal(camera, b.Rows[1].Cards[b.Rows[1].Vote].Card));
    }

    [Fact]
    public void KnittingAndNeckwearKeepTheScarfDespiteAStripedTentReport()
    {
        LabRow[] board = [
            new("Motive", ["zhizha_0055","orig_0423","zhizha_0007","orig_0103","zhizha_0115"]),
            new("Place", ["orig_0662","orig_0141","orig_0636","orig_0234","orig_0498"]),
            new("Method", ["orig_0270","orig_0419","zhizha_0009","orig_0223","orig_0280"]),
            new("Secret", ["orig_0286","orig_0242","zhizha_0195","orig_0628","orig_0707"])];
        LabHint[] hints = [new(0,["orig_0458"]), new(1,["orig_0404","orig_0258","orig_0724","zhizha_0053"]),
            new(2,["zhizha_0046","zhizha_0181"]), new(3,["orig_0640"]), new(4,["orig_0149","zhizha_0177"])];
        var players = new[] { "Ивра","Бис","Миркалла","Савватий","Вельсар" }
            .ToDictionary(n => SummonedBot.All.Single(b => b.Name == n).Id, n => n);
        var author = players.Single(p => p.Value == "Савватий").Key;
        var tags = Catalog();
        LabThought Replay(string choice, bool cut)
        {
            List<BotService.MindMessage> reports = [new(author, 1, "Моё письмо открылось.", ["orig_0724",choice], ["кидал эту","думаю, эта"], true)];
            if (cut) reports.Add(new(author, 3, "Проверял шарф.", ["zhizha_0191","orig_0141"], ["кидал эту","проверял эту, исчезла:0"], true));
            return BotLabService.Think(new(board, hints, Bots: ["Ивра"], Evidence: new(players, reports)), tags).Bots.Single();
        }
        var explained = Replay("orig_0141", false);
        var diverted = Replay("orig_0103", false);
        var challenged = Replay("orig_0103", true);
        challenged.Rows.Select(r => r.Vote).Should().Equal(2, 1, 2, 0);
        diverted.Suspects["Савватий"].Should().BeGreaterThan(explained.Suspects["Савватий"]);
        challenged.Suspects["Савватий"].Should().BeGreaterThan(diverted.Suspects["Савватий"]);
    }

    [Fact]
    public void RoundTwoGlobeWouldLeadToTheSnowGlobeInTheWrongRow()
    {
        LabRow[] board = [
            new("Motive", ["orig_0137","zhizha_0041","orig_0667","orig_0697","orig_0197"]),
            new("Place", ["orig_0472","orig_0358","orig_0618","orig_0135","orig_0105"]),
            new("Method", ["zhizha_0164","orig_0122","zhizha_0108","orig_0725","orig_0644"]),
            new("Secret", ["orig_0672","zhizha_0025","zhizha_0106","orig_0733","orig_0115"])];
        var catalog = Catalog();
        string[] mailbox = ["orig_0640","zhizha_0019","zhizha_0036","orig_0288","orig_0283"];
        LabSuggestRequest round = new(board, [2,2,0,0], [new(0,["zhizha_0023"]),new(1,["orig_0395"])], mailbox, 2, 4);
        var result = BotLabService.Suggest(round, catalog).Single(s => s.Card == "orig_0640");
        output.WriteLine($"Globe: true={result.TrueMatch:F3} false={result.FalseMatch:F3} pick={result.Pick}");
        Assert.True(result.FalseMatch > result.TrueMatch * 1.25);
        Assert.False(result.Pick);
        var correct = BotLabService.Suggest(round with { Truth = [2,2,1,0] }, catalog).Single(s => s.Card == "orig_0640");
        Assert.True(correct.TrueMatch > result.TrueMatch);
        var ghost = SummonedBot.All.Single(b => b.Name == "Миркалла");
        var view = new PlayerView(Guid.Empty, 1, Phase.GhostPick, 2, 4, DiscussionMode.FreeChat,
            board.Select(r => new BoardRowView(Enum.Parse<Category>(r.Category),r.Cards)).ToList(),
            round.Hints.Select(h => new HintGroupView(h.Round,h.Cards)).ToList(), 0, [],
            new(ghost.Id, Role.Ghost, [], []), round.Truth, mailbox.Length, mailbox, null, null, null, [], [], null);
        var chosen = GhostCluePolicy.Choose(view, catalog, BotMind.Neutral with { Personality = ghost.Traits }, mailbox);
        Assert.DoesNotContain("orig_0640", chosen);
    }

    [Fact]
    public void WristwearPointsMoreClearlyToAnotherBraceletThanToClothes()
    {
        var catalog = Catalog();
        var reading = catalog.AtBoard([new(Category.Motive, ["orig_0234","orig_0540","orig_0243"])]);
        var bracelet = reading.Similarity("orig_0697", "orig_0234");
        Assert.True(bracelet > reading.Similarity("orig_0697", "orig_0540"));
        Assert.True(bracelet > reading.Similarity("orig_0697", "orig_0243"));
        Assert.Contains("wear-on-hand", catalog.Of("orig_0697"));
        Assert.DoesNotContain("wear-on-hand", catalog.Of("orig_0243"));
    }

    [Fact]
    public void SkullOnFlashDriveGetsMoreWeightWhenItHasOnePlausibleDestination()
    {
        var catalog = Catalog();
        const string drive = "orig_0346", skull = "orig_0438", pirate = "orig_0410";
        BoardRowView first = new(Category.Motive,[skull,"orig_0488"]);
        BoardRowView[] board = [first,new(Category.Place,[pirate,"orig_0251"])];
        var attention = new BotPersonality { Details = .8 };
        var unique = catalog.AtBoard([first],attention);
        var contested = catalog.AtBoard(board,attention);
        var earlier = new[] {new HintGroupView(1, ["orig_0138"]), new HintGroupView(2, ["orig_0289","orig_0217"])};
        var closed = catalog.AtBoard(board,attention,earlier,3);
        unique.Explain(drive,skull).Should().Contain("череп").And.Contain("единственное");
        unique.Similarity(drive,skull).Should().BeGreaterThan(contested.Similarity(drive,skull));
        closed.Similarity(drive,skull).Should().BeGreaterThan(contested.Similarity(drive,skull));
        var later = catalog.AtBoard(board,attention,[new(0,[drive]),..earlier],3);
        later.Similarity(drive,skull).Should().Be(contested.Similarity(drive,skull),"later reveals cannot clarify an earlier choice retrospectively");
    }

    [Fact]
    public void StripedTentSharesAnArrangementRatherThanFourIndependentVotesForRed()
    {
        var catalog = Catalog();
        const string tent = "zhizha_0191", striped = "zhizha_0140", balloon = "orig_0667";
        var reading = catalog.AtBoard([new(Category.Motive,[striped,balloon])], new BotPersonality { Color=.7 });
        var cues = catalog.AnnotationOf(tent).ColorCues!;
        cues["pair-red-white"].Should().Be(.5);
        cues["striped"].Should().Be(.25);
        cues["red"].Should().Be(.175);
        reading.Similarity(tent,striped).Should().BeGreaterThan(reading.Similarity(tent,balloon));
        catalog.AnnotationOf("orig_0350").ColorCues!["black"].Should().Be(1);
    }

    [Fact]
    public void StrongAndWeakCluesAreDistinguishedOnTheFbc189ddBoard()
    {
        BoardRowView[] board = [
            new(Category.Motive, ["orig_0023","orig_0377","zhizha_0021","orig_0213","zhizha_0199"]),
            new(Category.Place, ["zhizha_0132","orig_0503","orig_0631","orig_0461","zhizha_0118"]),
            new(Category.Method, ["orig_0607","zhizha_0162","zhizha_0066","orig_0182","orig_0251"]),
            new(Category.Secret, ["zhizha_0003","orig_0538","zhizha_0095","orig_0659","zhizha_0027"])
        ];
        var tags = Catalog();
        LabHint[] hints = [new(0, ["orig_0217"]), new(1, ["orig_0664","zhizha_0086"]),
            new(2, ["orig_0641","orig_0138","orig_0673"]), new(3, ["orig_0101","orig_0557","orig_0289"]),
            new(4, ["orig_0702","orig_0414"])];
        var replay = BotLabService.Think(new(board.Select(r => new LabRow(r.Category.ToString(), r.Cards)).ToArray(), hints), tags);
        foreach (var bot in replay.Bots)
        {
            var saw = bot.Explanations.Single(e => e.Hint == "orig_0138");
            saw.Card.Should().Be("orig_0251");
            saw.Kind.Should().Be("confirm");
            var barrel = bot.Explanations.Single(e => e.Hint == "orig_0702");
            barrel.Card.Should().BeNull();
            barrel.PossibleLink!.Card.Should().Be("orig_0503");
            barrel.PossibleLink.Reason.Should().Contain("обручи").And.Contain("опора");
        }
        foreach (var preset in BotPresets.All)
        {
            var read = tags.AtBoard(board, preset.P);
            read.Explain("zhizha_0086", "zhizha_0199").Should().Contain("лист бумаги с начерченными дугами");
            read.Similarity("zhizha_0086", "zhizha_0199").Should().BeGreaterThan(read.Similarity("zhizha_0086", "orig_0461"));
            var scores = board.SelectMany(r => r.Cards).OrderByDescending(c => read.Similarity("orig_0641", c)).Take(3);
            output.WriteLine($"{preset.Name}: {string.Join(", ", scores.Select(c => $"{c} {read.Similarity("orig_0641", c):F2}"))}");
            scores.Should().Contain("orig_0659");
            read.Explain("orig_0641","orig_0659").Should().Contain("оранжев");
            read.Similarity("orig_0702","orig_0503").Should().BeInRange(.10,.19);
            read.Similarity("orig_0702","zhizha_0027").Should().BeLessThan(.10, "wood alone is not the material pair");
            read.Similarity("orig_0414","orig_0659").Should().BeLessThan(read.Similarity("orig_0414","orig_0023"))
                .And.BeGreaterThan(read.Similarity("orig_0702","orig_0503"));
            foreach (var hat in new[] { "orig_0023", "orig_0659" })
            {
                read.Similarity("orig_0664", hat).Should().BeGreaterThan(.1);
                read.Explain("orig_0664", hat).Should().Contain("маск");
            }
        }
    }

    [Fact]
    public void BroadActionsYieldToTheVisiblePurposeOnTheBoard()
    {
        var catalog = Catalog();
        BoardRowView[] board = [
            new(Category.Motive, ["orig_0103", "orig_0131", "orig_0099"]),
            new(Category.Place, ["orig_0557", "orig_0398", "orig_0647"]) ];
        foreach (var character in SummonedBot.All)
        {
            var reading = catalog.AtBoard(board, character.Traits);
            // Cone and tape warn people. A fitness band tracks time or activity.
            foreach (var signal in new[] { "orig_0596", "orig_0508" })
            {
                var weak = reading.Similarity(signal, "orig_0131");
                weak.Should().BeLessThan(.12, character.Name);
                reading.Similarity(signal, "orig_0103").Should().BeGreaterThan(weak, character.Name);
            }
            reading.Similarity("orig_0234", "orig_0557").Should().BeGreaterThan(reading.Similarity("orig_0234", "orig_0131"), character.Name);
            reading.Similarity("orig_0250", "orig_0131").Should().BeGreaterThan(reading.Similarity("orig_0596", "orig_0131"), character.Name);
        }
    }

    [Fact]
    public void GhostReadsTheHelmetAndPaperOnTheGagarinStamp()
    {
        LabRow[] board = [
            new("Motive", ["orig_0649", "orig_0694", "orig_0732", "orig_0099", "zhizha_0112", "zhizha_0120"]),
            new("Place", ["zhizha_0028", "zhizha_0123", "orig_0469", "orig_0614", "orig_0675", "orig_0705"]),
            new("Method", ["zhizha_0178", "orig_0607", "orig_0355", "orig_0651", "orig_0165", "zhizha_0127"]),
            new("Secret", ["zhizha_0081", "orig_0717", "orig_0730", "zhizha_0103", "zhizha_0037", "zhizha_0165"])];
        var tags = Catalog();
        LabHint[] earlier = [new(0, ["orig_0505"]), new(2, ["orig_0620"])];
        foreach (var (round, letters) in new (int, string[])[] {
            (1, ["orig_0722","orig_0092","orig_0187","zhizha_0115","orig_0503"]),
            (2, ["orig_0475","orig_0620","zhizha_0168","orig_0519","orig_0523"]),
            (3, ["orig_0508","orig_0354","orig_0491","orig_0528","orig_0711"]) })
        {
            var choices = BotLabService.Suggest(new(board, [4,4,2,3], earlier.Where(h => h.Round < round).ToArray(), letters, round, 4), tags);
            output.WriteLine(string.Join(", ", choices.Select(c => $"{c.Card}:{c.Pick} ({c.TrueMatch:F2}/{c.FalseMatch:F2})")));
            if (round == 2) choices.Single(c => c.Card == "orig_0475").Pick.Should().BeTrue();
            if (round == 3)
            {
                choices.Where(c => c.Pick).Should().Contain(c => c.Card == "orig_0491" || c.Card == "orig_0354");
                choices.Single(c => c.Card == "orig_0508").Pick.Should().BeFalse();
            }
        }
        foreach (var bot in SummonedBot.All)
        {
            var reading = tags.AtBoard(board.Select(r => new BoardRowView(Enum.Parse<Category>(r.Category), r.Cards)).ToArray(), bot.Traits);
            foreach (var weak in new[] { "orig_0508", "orig_0234" })
                reading.Similarity(weak, "orig_0675").Should().BeLessThan(GhostCluePolicy.PlausibleMatch(bot.Traits.Risk), bot.Name);
            reading.Explain("orig_0475", "orig_0675").Should().Contain("шлем");
        }
    }

    [Fact]
    public void GlassShardIsReadAsBrokenGlassAcrossPersonalities()
    {
        const string shard = "orig_0282", stainedGlass = "orig_0183", ice = "orig_0698";
        var catalog = Catalog();
        catalog.NameOf(shard).Should().Be("осколок стекла");
        BoardRowView[] board = [new(Category.Motive, [stainedGlass, ice])];
        foreach (var character in SummonedBot.All)
        {
            var reading = catalog.AtBoard(board, character.Traits);
            reading.Similarity(shard, stainedGlass).Should().BeGreaterThan(reading.Similarity(shard, ice), character.Name);
        }
    }

    [Fact]
    public void IncidentalActionsDoNotBecomeChecksOnThePassportBoard()
    {
        const string sign = "orig_0466", abacus = "orig_0398", compass = "orig_0227", domino = "zhizha_0040";
        const string opener = "orig_0519";
        BoardRowView[] board = [
            new(Category.Motive, [opener, "zhizha_0129", "orig_0507", "zhizha_0174", "zhizha_0055"]),
            new(Category.Place, ["zhizha_0194", "zhizha_0181", "orig_0448", "zhizha_0161", "zhizha_0160"]),
            new(Category.Method, ["orig_0440", "orig_0364", "orig_0489", "orig_0610", "zhizha_0122"]),
            new(Category.Secret, ["orig_0266", abacus, "orig_0368", "orig_0611", "orig_0216"]),
        ];
        var catalog = Catalog();
        foreach (var character in SummonedBot.All)
        {
            var reading = catalog.AtBoard(board, character.Traits);
            var threshold = GhostCluePolicy.PlausibleMatch(character.Traits.Risk);
            reading.Similarity(sign, abacus).Should().BeLessThan(threshold, character.Name);
            reading.Similarity(sign, compass).Should().BeGreaterThan(threshold);
            reading.Similarity(abacus, domino).Should().BeGreaterThan(threshold);
            foreach (var incidental in new[] { "orig_0146", "orig_0192", "orig_0709", "zhizha_0104" })
                reading.Similarity(incidental, opener).Should().BeLessThan(threshold, character.Name);
            foreach (var direct in new[] { "orig_0280", "orig_0137", "orig_0092", "orig_0656", "zhizha_0189" })
                reading.Similarity(direct, opener).Should().BeGreaterThan(threshold, character.Name);
        }
    }

    [Fact]
    public void SharedMeaningNamesTheDepictedObjectThatSuppliesIt()
    {
        var catalog = Catalog();
        const string gauge = "zhizha_0189", opener = "orig_0519";
        // A saved annotation from before attribution was introduced is still in use.
        var saved = catalog.AnnotationOf(gauge);
        catalog = catalog.WithAnnotations(new Dictionary<string, CardAnnotation> {
            [gauge] = saved with { Meanings = saved.Meanings.Select(m => m with { DepictedPart = null }).ToList() }
        });
        var reading = catalog.AtBoard([], SummonedBot.All.Single(b => b.Name == "Рэн").Traits);
        reading.Explain(gauge, opener).Should().Contain("на карте «Контурный шаблон» деталь «ключ»");
        reading.Explain(opener, gauge).Should().Contain("на карте «Контурный шаблон» деталь «ключ»");
        reading.Explain("orig_0032", "orig_0410").Should().Contain("на карте «трость» деталь «череп»")
            .And.Contain("на карте «пиратский флаг» деталь «череп»");
        reading.Explain("orig_0280", opener).Should().NotContain("деталь «ключ»");
    }

    [Fact]
    public void WheelClampKeepsTheJackInTheVersionDespiteTwoPublicCuts()
    {
        LabRow[] board = [
            new("Motive", ["zhizha_0139","orig_0660","zhizha_0158","orig_0590","orig_0662"]),
            new("Place", ["zhizha_0080","orig_0101","orig_0486","orig_0390","orig_0241"]),
            new("Method", ["orig_0109","orig_0638","zhizha_0145","orig_0624","orig_0231"]),
            new("Secret", ["orig_0227","orig_0623","orig_0490","orig_0703","orig_0519"])];
        LabHint[] hints = [new(0, ["orig_0280"]), new(1, ["orig_0116"]),
            new(2, ["zhizha_0128","orig_0281","orig_0361","zhizha_0189"]), new(3, ["zhizha_0096"])];
        var players = new[] { "Рэн","Бис","Вея","Вельсар","Ивра","Савватий","Миркалла" }
            .ToDictionary(n => SummonedBot.All.Single(b => b.Name == n).Id, n => n);
        var reports = new[] { ("Вея","orig_0471"), ("Вельсар","zhizha_0045") }.Select(x =>
            new BotService.MindMessage(players.Single(p => p.Value == x.Item1).Key, 3, null,
                [x.Item2,"orig_0231"], ["кидал эту","проверял эту, исчезла:0"], true)).ToArray();
        var result = BotLabService.Think(new(board, hints, Bots: ["Рэн","Ивра"], Evidence: new(players, reports)), Catalog());
        foreach (var b in result.Bots)
        {
            b.Rows.Select(r => r.Vote).Should().Equal(0, 2, 4, 4);
            b.Explanations.Single(e => e.Hint == "orig_0116").Card.Should().Be("zhizha_0139");
            b.Explanations.Single(e => e.Hint == "zhizha_0128").Card.Should().Be("orig_0231");
            b.Suspects.OrderByDescending(s => s.Value).Take(2).Select(s => s.Key).Should().BeEquivalentTo("Вея","Вельсар");
        }
    }

    [Fact]
    public void CorroboratedMedicalCluesSurviveARepeatedLanternVersion()
    {
        LabRow[] board = [
            new("Motive", ["orig_0619","orig_0282","orig_0280","zhizha_0064","orig_0022"]),
            new("Place", ["orig_0113","orig_0636","orig_0193","zhizha_0014","orig_0283"]),
            new("Method", ["orig_0646","orig_0547","orig_0680","zhizha_0016","orig_0730"]),
            new("Secret", ["orig_0505","zhizha_0164","orig_0719","zhizha_0153","orig_0150"])];
        LabHint[] hints = [new(0, ["orig_0286"]), new(1, ["orig_0729"]), new(2, ["orig_0617","orig_0365"]), new(3, ["orig_0289","orig_0179"])];
        var players = Enumerable.Range(1, 6).ToDictionary(n => new Guid($"00000000-0000-0000-0001-{n:D12}"), n => $"Игрок {n}");
        var reports = players.Keys.Select(id => new BotService.MindMessage(id, 3, null, ["orig_0547"], ["думаю, эта"], true)).ToList();
        reports.Insert(0, new(players.Keys.First(), 1, null, ["orig_0735", "zhizha_0016"], ["кидал эту","проверял эту, исчезла:0"], true));
        var request = new LabThinkRequest(board, hints, Bots: ["Рэн", "Ивра"], Evidence: new(players, reports));
        var result = BotLabService.Think(request, Catalog());
        result.Bots.Should().HaveCount(2);
        foreach (var b in result.Bots)
        {
            b.Rows[2].Vote.Should().Be(3, b.Bot);
            b.Suspects.Should().ContainKey("Игрок 1");
        }
    }

    [Fact]
    public void Ghost5882DoesNotRevealStockingsOrAngelForGenericProperties()
    {
        LabRow[] board = [
            new("Motive", ["orig_0702","orig_0126","orig_0443","orig_0193","orig_0350","orig_0671"]),
            new("Place", ["orig_0600","orig_0670","orig_0622","orig_0558","orig_0390","orig_0369"]),
            new("Method", ["orig_0270","orig_0494","orig_0487","orig_0232","orig_0697","orig_0107"]),
            new("Secret", ["orig_0257","orig_0727","orig_0256","orig_0196","orig_0398","orig_0692"])];
        LabHint[] earlier = [new(0, ["orig_0197"]), new(1, ["orig_0346"])];
        var tags = Catalog();
        foreach (var (round, weak, other) in new[] {
            (2, "orig_0544", new[] {"orig_0592","orig_0612","orig_0556","orig_0619"}),
            (3, "orig_0175", new[] {"orig_0146","orig_0263","orig_0276","orig_0542"}) })
        {
            var hints = round == 2 ? earlier : [..earlier, new LabHint(2, ["orig_0544"])];
            var choices = BotLabService.Suggest(new(board, [3,1,1,5], hints, [weak, ..other], round, 3), tags);
            choices.Single(c => c.Card == weak).Pick.Should().BeFalse();
            output.WriteLine($"Round {round}: {string.Join(", ", choices.Where(c => c.Pick).Select(c => c.Card))}");
        }
    }

    [Fact]
    public void WatsonPassesOnTheGlovesButCanClaimTheFlaskForTheCauldron()
    {
        // Public field and available letters when Watson spoke last in game 8cba07e5.
        var tags = Catalog();
        BoardRowView[] board = [
            new(Category.Motive, ["orig_0558", "orig_0185", "orig_0364", "orig_0726", "orig_0138"]),
            new(Category.Place, ["orig_0180", "orig_0196", "orig_0696", "orig_0243", "orig_0446"]),
            new(Category.Method, ["orig_0188", "orig_0115", "orig_0248", "orig_0420", "orig_0210"]),
            new(Category.Secret, ["orig_0392", "orig_0687", "orig_0637", "orig_0221", "orig_0695"])
        ];
        const string gloves = "orig_0292", flask = "orig_0647", cauldron = "orig_0188";
        var watson = Guid.NewGuid();
        var other = Guid.NewGuid();
        var mind = BotMind.Neutral with { Personality = BotPresets.All.Single(p => p.Name == "Ватсон").P };
        PlayerView view = new(Guid.NewGuid(), 1, Phase.Discussion, 1, 4, DiscussionMode.Radio, board,
            [new(1, [gloves, "orig_0413", "orig_0275"])], 0,
            [new(watson, 0, false, Role.Killer, false, 0), new(other, 1, false, null, true, 0)],
            new(watson, Role.Killer, [], []), null, 0, null, null, null, null, [], [], null);
        var earlier = new[] { "orig_0413", "orig_0275" }.Select(card =>
            new DiscussionLine(other, "Моё письмо", [card], DateTimeOffset.UnixEpoch, Notes: ["кидал эту"])).ToArray();
        var seeds = Enumerable.Range(0, 32);
        seeds.Select(s => BotLetterTactics.Compose(tags, view, mind, earlier, new Random(s)))
            .Should().OnlyContain(claim => claim == null);

        view = view with { Round = 2, Hints = [.. view.Hints, new(2, [flask])] };
        var bluffs = seeds.Select(s => BotLetterTactics.Compose(tags, view, mind, [], new Random(s)))
            .Where(claim => claim.HasValue).Select(claim => claim!.Value).ToList();
        bluffs.Should().NotBeEmpty();
        foreach (var claim in bluffs)
        {
            claim.Cards.Should().Equal(flask, cauldron);
            claim.Notes.Should().Equal("кидал эту", "проверял эту:0");
            claim.Text.Should().Contain("наливать").And.Contain("крышка");
        }
    }

    [Fact]
    public void ColorSharesAndShapeSalienceAffectTheVotesEvidence()
    {
        var tags = CardTags.Parse("""{"a":[],"b":[],"c":[]}""").WithReviewedWeights("""
            {"a":{"meanings":{"toy":1},"colors":{"red":0.5,"white":0.5},"shapes":{"ring":0.2}},
             "b":{"meanings":{"book":1},"colors":{"red":1},"shapes":{"flat":1}},
             "c":{"meanings":{"money":1},"colors":{"red":1},"shapes":{"ring":1}}}
            """);
        tags.Similarity("a", "b").Should().BeApproximately(.025, .00001);
        tags.Similarity("b", "c").Should().BeApproximately(.05, .00001);
        tags.Similarity("a", "c").Should().BeApproximately(.12 * .2, .00001);
        var reading = tags.AtBoard([new(Category.Motive, ["b","c"])]);
        reading.Similarity("a", "b").Should().Be(0, "форма кольца уже объясняет письмо на этом столе");
        reading.Kind("a", "c").Should().Be(CardTags.LinkKind.Shape);
    }

    [Fact]
    public void ReviewedMeaningsKeepObjectsActionsAndColoursDistinct()
    {
        var tags = Catalog();
        string Label(string card, string key) => tags.AnnotationOf(card).Meanings.Single(m => m.Tag == key).Label;
        Label("orig_0241", "handle").Should().Be("рукоятка");
        Label("orig_0102", "fly").Should().Be("летать");
        Label("orig_0539", "housefly").Should().Be("муха");
        Label("orig_0523", "tie").Should().Be("завязывать");
        Label("orig_0537", "necktie").Should().Be("галстук");
        Label("orig_0679", "orange-fruit").Should().Be("апельсин");
        tags.AnnotationOf("orig_0679").Colors!["orange"].Should().Be(1);
        tags.SearchByTag("муха").Should().Contain("orig_0539").And.NotContain("orig_0102");
        tags.AnnotationOf("orig_0655").Details.Should().Contain(d => d.Tag == "ribbon-bow" && d.Label == "бант");
        tags.Of("orig_0529").Should().Contain("fly").And.NotContain("ride");
        tags.Of("orig_0711").Should().Contain("run").And.NotContain("ride");
        var orange = BotLabService.Think(new([new("Motive", ["orig_0679", "orig_0718"])], [new(1, ["orig_0685"])]), tags);
        foreach (var bot in orange.Bots) bot.Rows[0].Vote.Should().Be(0, bot.Bot);
    }

    [Fact]
    public void PhotoAlbumChecksThePhotoInsteadOfCashForEveryPersonality()
    {
        var tags = Catalog();
        var album = tags.AnnotationOf("orig_0099");
        tags.NameOf("orig_0099").Should().Be("фотоальбом");
        album.Meanings.First().Tag.Should().Be("photo-album");
        album.Meanings.Should().NotContain(m => m.Tag == "money" || m.Tag == "wallet");
        album.Colors!["brown"].Should().Be(.8);
        album.Details.Should().Contain(d => d.Tag == "stitching" && d.Weight < .1);
        tags.SearchByTag("кошелёк").Should().NotContain("orig_0099");
        var board = new LabRow[] { new("Motive", ["orig_0139", "orig_0599", "orig_0208"]) };
        foreach (var bot in BotLabService.Think(new(board, [new(1, ["orig_0099"])]), tags).Bots)
            bot.Rows[0].Vote.Should().Be(0, bot.Bot);
        var hint = BotLabService.Suggest(new(board, [0], [], ["orig_0099", "orig_0648"]), tags);
        hint.Single(c => c.Card == "orig_0099").Pick.Should().BeTrue();
        hint.Single(c => c.Card == "orig_0648").Pick.Should().BeFalse();
    }

    [Fact]
    public void PetBowlPointsToFoodBeforeBubbleWrap()
    {
        LabRow[] board = [new("Motive", ["orig_0688", "orig_0443"])];
        var result = BotLabService.Think(new(board, [new(1, ["orig_0215"])]), Catalog());
        foreach (var bot in result.Bots) bot.Rows[0].Vote.Should().Be(1, bot.Bot);
    }

    [Fact]
    public void WeldingAndMedicalMasksPointToTheFencingMask()
    {
        // Поле живой партии c00dc2ed после второго раунда. На столе также шлем и каска.
        LabRow[] board = [
            new("Motive", ["orig_0448", "zhizha_0113", "orig_0700", "orig_0387", "orig_0489"]),
            new("Place", ["orig_0475", "zhizha_0033", "orig_0159", "zhizha_0084", "orig_0464"]),
            new("Method", ["orig_0659", "orig_0620", "orig_0690", "orig_0432", "orig_0703"]),
            new("Secret", ["zhizha_0187", "zhizha_0110", "orig_0601", "zhizha_0161", "orig_0560"]),
        ];
        LabHint[] hints = [new(0, ["zhizha_0032"]), new(1, ["orig_0176"]), new(2, ["orig_0488", "orig_0272"])];
        var result = BotLabService.Think(new(board, hints), Catalog());
        foreach (var bot in result.Bots) bot.Rows[0].Vote.Should().Be(1, bot.Bot);
    }

    [Fact]
    public void LaptopAndPlugExplainTheSharedFunctionBeforeHardness()
    {
        var reason = Catalog().Explain("orig_0150", "zhizha_0198", (.8, .1, .1), .5);
        reason.Should().MatchRegex("электричеств|устройств").And.NotContain("твёрдый");
    }

    [Fact]
    public void DressPointsToSwimwearAndPistolPointsToHolster()
    {
        var tags = Catalog();
        LabRow[] board = [new("Motive", ["orig_0414", "orig_0367"])];
        foreach (var (hint, expected) in new[] { ("orig_0376", 0), ("orig_0279", 1) })
        {
            var result = BotLabService.Think(new(board, [new(1, [hint])]), tags);
            foreach (var bot in result.Bots) bot.Rows[0].Vote.Should().Be(expected, bot.Bot);
        }
    }

    [Fact]
    public void BroomAndSpinningTopExplainThePlushToyWithoutCertifyingSkis()
    {
        var tags = Catalog();
        LabRow[] board = [
            new("Motive", ["orig_0562","zhizha_0057","orig_0704","orig_0725","orig_0245"]),
            new("Place", ["orig_0162","zhizha_0092","orig_0401","zhizha_0073","zhizha_0151"]),
            new("Method", ["orig_0154","orig_0698","orig_0544","orig_0706","orig_0450"]),
            new("Secret", ["orig_0188","orig_0460","orig_0445","orig_0120","zhizha_0170"])];
        var bots = BotLabService.Think(new(board, [new(0, ["orig_0030"]), new(1, ["orig_0496"]), new(2, [])]), tags).Bots;
        foreach (var bot in bots)
        {
            bot.Rows[1].Vote.Should().Be(4, bot.Bot);
            var skis = bot.Rows[2].Cards[3];
            skis.Belief.Should().BeLessThan(.30, bot.Bot);
            skis.Links.Where(l => l.Hint == "orig_0030").Should().NotContain(l => l.Why.Contains("замах"), bot.Bot);
        }
    }

    [Fact]
    public void VanishedDartDoesNotCheckTheRadiatorOnTheReportedBoard()
    {
        var tags = Catalog();
        var bot = Guid.NewGuid();
        BoardRowView[] board = [
            new(Category.Motive, ["orig_0499","zhizha_0174","orig_0091","orig_0266","orig_0548"]),
            new(Category.Place, ["orig_0610","orig_0348","orig_0408","orig_0211","orig_0180"]),
            new(Category.Method, ["zhizha_0074","orig_0483","zhizha_0143","orig_0552","zhizha_0161"]),
            new(Category.Secret, ["zhizha_0054","orig_0687","orig_0170","zhizha_0147","zhizha_0004"])];
        PlayerView view = new(Guid.NewGuid(), 1, Phase.Discussion, 1, 4, DiscussionMode.FreeChat,
            board, [], 0, [new(bot, 0, false, Role.Detective, false, 0)], new(bot, Role.Detective, [], [new(1, "orig_0210", false)]),
            null, 0, null, null, null, null, [], [], null);
        foreach (var preset in BotPresets.All)
        {
            var mind = BotMind.Neutral with { Personality = preset.P };
            var line = BotPlayer.Say(view, new Random(1), tags, mind)!.Value;
            line.Cards.Zip(line.Notes).Should().NotContain(x => x.First == "orig_0170" && x.Second.Contains(":0"), preset.Name);
            var withTarget = view with { Board = [.. board[..3], new(Category.Secret, ["orig_0232", "orig_0170"])] };
            var clear = BotPlayer.Say(withTarget, new Random(1), tags, mind)!.Value;
            clear.Cards.Zip(clear.Notes).Should().Contain(x => x.First == "orig_0232" && x.Second.Contains(":0"), preset.Name);
        }
    }

    [Fact]
    public void Deal1384647065_BootsSupportTwoRowsAndCauldronResolvesTheSecret()
    {
        var tags = Catalog();
        LabRow[] board = [
            new("Motive", ["zhizha_0147","orig_0381","orig_0103","orig_0123","orig_0679"]),
            new("Place", ["orig_0176","orig_0159","orig_0292","orig_0351","zhizha_0117"]),
            new("Method", ["zhizha_0170","orig_0523","orig_0710","orig_0093","orig_0184"]),
            new("Secret", ["orig_0025","orig_0355","zhizha_0198","orig_0591","orig_0500"])];
        LabHint[] hints = [new(1, ["orig_0095"]), new(2, ["orig_0096"]), new(3, ["orig_0376"]), new(4, ["orig_0188"])];
        var bootsRound = BotLabService.Think(new(board, hints[..2], Rounds: 5), tags).Bots.ToDictionary(b => b.Bot);
        var dressRound = BotLabService.Think(new(board, hints[..3], Rounds: 5), tags).Bots.ToDictionary(b => b.Bot);
        foreach (var bot in BotLabService.Think(new(board, hints, Rounds: 5), tags).Bots)
        {
            var boots = bootsRound[bot.Bot].Explanations[1];
            new[] { boots.Card, boots.SecondCard }.Should().BeEquivalentTo(["orig_0292", "orig_0523"], bot.Bot);
            var dress = dressRound[bot.Bot].Explanations[2];
            dress.Should().Match<HintExplanation>(e => e.Kind == "confirm" && e.Card == "orig_0523" && e.SecondCard == null, bot.Bot);
            dressRound[bot.Bot].Rows[2].Cards[1].Belief.Should().BeGreaterThan(bootsRound[bot.Bot].Rows[2].Cards[1].Belief, bot.Bot);
            bot.Explanations[3].Should().Match<HintExplanation>(e => e.Card == "orig_0500" && e.SecondCard == null, bot.Bot);
            bot.Rows.Select(r => r.Vote).Should().Equal([3, 2, 1, 4], bot.Bot);
            bot.Rows.Select(r => r.Cards[r.Vote].Card).Should().Equal(bot.TheoryBest, bot.Bot);
        }
    }

    [Fact]
    public void Deal1423066809_PaperPlaneAndTwoPlantsPointToNotebookAndDriedFlowers()
    {
        var tags = Catalog();
        LabRow[] board = [
            new("Motive", ["orig_0194", "orig_0426", "orig_0488", "orig_0450", "orig_0466"]),
            new("Place", ["orig_0121", "orig_0462", "orig_0028", "orig_0493", "zhizha_0155"]),
            new("Method", ["orig_0473", "orig_0548", "zhizha_0052", "zhizha_0003", "zhizha_0002"]),
            new("Secret", ["zhizha_0194", "orig_0215", "orig_0621", "orig_0237", "orig_0184"]),
        ];
        LabHint[] hints = [
            new(1, ["orig_0167", "orig_0102"]), new(2, ["orig_0091"]),
            new(3, ["orig_0095"]), new(4, ["orig_0123"]),
        ];
        var beforeCactus = BotLabService.Think(new(board, hints[..3]), tags).Bots.ToDictionary(b => b.Bot);
        foreach (var bot in BotLabService.Think(new(board, hints), tags).Bots)
        {
            var notebook = bot.Rows[0].Cards[2];
            var flowers = bot.Rows[1].Cards[3];
            output.WriteLine($"{bot.Bot}: votes {string.Join(", ", bot.Rows.Select(r => r.Cards[r.Vote].Card))}, notebook {notebook.Belief:P1}, flowers {flowers.Belief:P1}");
            bot.Rows[0].Vote.Should().Be(2, bot.Bot);
            bot.Rows[1].Vote.Should().Be(3, bot.Bot);
            notebook.Links.Should().Contain(l => l.Hint == "orig_0102" && l.Why.Contains("лист бумаги"));
            foreach (var plant in new[] { "orig_0095", "orig_0123" })
                flowers.Links.Should().Contain(l => l.Hint == plant && l.Why.Contains("растение"));
            flowers.Belief.Should().BeGreaterThan(beforeCactus[bot.Bot].Rows[1].Cards[3].Belief);
        }
    }

    [Fact]
    public void Think_EveryBotReadsHints_AndReportsWhy()
    {
        var result = BotLabService.Think(new LabThinkRequest(Board, [new LabHint(1, ["crown"]), new LabHint(2, ["knife"])], [0, 0]), Tags);
        result.Bots.Should().HaveCount(6);
        foreach (var bot in result.Bots)
        {
            bot.Rows.Should().HaveCount(2);
            foreach (var row in bot.Rows) row.Cards.Sum(c => c.Belief).Should().BeApproximately(1, 1e-6);
            bot.Rows[0].Cards[0].Belief.Should().BeGreaterThan(bot.Rows[0].Cards[1].Belief, bot.Bot);
            bot.Rows[0].Cards[0].Links.Should().Contain(l => l.Hint == "crown");
            bot.Correct.Should().NotBeNull();
        }
        result.Bots.Count(b => b.Correct == 2).Should().BeGreaterThan(3);
    }

    [Fact]
    public void Think_NoHints_EvenBeliefs_AndFilterByBot()
    {
        var result = BotLabService.Think(new LabThinkRequest(Board, [], Bots: ["Пуаро"]), Tags);
        result.Bots.Should().ContainSingle().Which.Bot.Should().Be("Пуаро");
        result.Bots[0].Correct.Should().BeNull();
        result.Bots[0].Rows[0].Cards.Select(c => c.Belief).Should().OnlyContain(b => Math.Abs(b - 1.0 / 3) < .05);
    }

    [Fact]
    public void Suggest_GhostPicksLettersPointingToTruth()
    {
        var s = BotLabService.Suggest(new LabSuggestRequest(Board, [1, 0], [], ["purse", "stone", "knife"]), Tags);
        s.Should().HaveCount(3);
        s.Single(x => x.Card == "purse").Pick.Should().BeTrue();
        s.Single(x => x.Card == "stone").Pick.Should().BeFalse();
    }
}
