using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Api.Tests;

[Collection(DbCollection.Name)]
public sealed class SummonedBotTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("Ивра, старый узел сложнее круга. Пауза. Мотив 4 — ремешок.", "Ивра, старый узел сложнее круга… Мотив 4 — ремешок.")]
    [InlineData("Узел [короткая пауза] выдержит.", "Узел… выдержит.")]
    [InlineData("Пауза в споре пошла на пользу.", "Пауза в споре пошла на пользу.")]
    public void StageDirectionsStayOutOfSpokenWords(string input, string expected) =>
        Assert.Equal(expected, SummonedSpeech.FromModel(input));

    [Fact]
    public void SameIntroductoryVerbIsARepeatedOpeningEvenWithNewEvidence()
    {
        Assert.True(SummonedSpeech.CopiesClueOpening("Позвольте отметить, Савватий, ваш довод.", "",
            ["Позвольте выразить восхищение этой связью."]));
        Assert.False(SummonedSpeech.CopiesClueOpening("Солнечные часы напомнили мне про сад.", "",
            ["Солнечные часы показывают время."]));
        Assert.False(SummonedSpeech.CopiesClueOpening("Ивра, я согласен.", "", ["Ивра, какие у тебя основания?"]));
    }

    [Fact]
    public void AModelAddressCannotTurnAnOpenedLetterIntoABoardCard()
    {
        const string line = "Солнечные часы{подсказка 1 1} — ряд 1, карта 0. Мой выбор — ряд 0, карта 2.";
        var clean = SummonedSpeech.OmitAddressesAfterNames(line, ["солнечные часы"]);
        Assert.Equal("Солнечные часы{подсказка 1 1}. Мой выбор — ряд 0, карта 2.", clean);
        Assert.Matches(SummonedSpeech.NumberedRow(), clean);
    }

    private static SpeechWriter TestWriter(IServiceProvider services, HttpMessageHandler model)
    {
        var config = services.GetRequiredService<IConfiguration>();
        config["Speech:OpenAiKey"] = "test";
        var writer = new SpeechWriter(config, services.GetRequiredService<ILogger<SpeechWriter>>(),
            services.GetRequiredService<TimeProvider>(), model);
        writer.SelectProvider("openai");
        return writer;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachCharacterKeepsTheSameThreeEvidencePairsWhenSpeakingForThePlanner(bool lab)
    {
        BoardRowView[] board = [new(Category.Place, ["снегоступ", "статуэтка"]), new(Category.Motive, ["свитер"]),
            new(Category.Method, ["кукурузный початок"])];
        HintGroupView[] hints = [new(3, ["спил дерева", "манекен", "меховая муфта"])];
        var focus = SummonedSpeech.DiscussionFocus("Итог:\n• Прежняя версия — место 1. место 2 — на эту карту указывает Подсказка р.3 №2: искусство, подставка на карте «манекен».\n" +
            "• мотив 1 — на эту карту указывает Подсказка р.3 №3: одежда.\n• способ 1 — на эту карту указывает Подсказка р.3 №1: растения.", board, hints, 3, 1);
        if (lab) focus = focus with { Line = "Письмо «спил дерева» подсказывает «кукурузный початок»: растения.\n" +
            "Письмо «манекен» подсказывает «статуэтка»: искусство, подставка на карте «манекен».\nПисьмо «меховая муфта» подсказывает «свитер»: одежда." };
        var names = focus.Cards.ToDictionary(c => c.Id, c => c.Id);
        var replies = SummonedBot.All.Select(bot => SummonedSpeech.RenderPlan(bot, focus, names, 3)).ToArray();
        replies.Should().OnlyHaveUniqueItems();
        foreach (var reply in replies)
        {
            reply.Should().NotContain("снегоступ").And.NotContain(" → ");
            var lines = reply.Split('\n');
            lines.Should().HaveCount(3);
            foreach (var pair in focus.Readings)
                lines.Should().ContainSingle(l => l.Contains($"«{pair.Letter}»") && l.Contains($"«{pair.Target}»"));
            lines.Should().ContainSingle(l => l.Contains("«статуэтка»") && l.Contains("подставка на карте «манекен»"));
        }
    }

    [Fact]
    public void ObviousPairCanStandAloneUntilSomeoneAsksForItsReason()
    {
        var focus = SummonedSpeech.DiscussionFocus("Подсказка р.1 №1 → способ 1: по смыслу: растения.",
            [new(Category.Method, ["fern"])], [new(1, ["leaf"])], 1, 0);
        var names = new Dictionary<string, string> { ["fern"] = "папоротник", ["leaf"] = "лист" };
        var bot = SummonedBot.All.First(b => b.Name == "Савватий");
        var brief = SummonedSpeech.RenderPlan(bot, focus, names, 2);
        brief.Should().Contain("«лист»").And.Contain("«папоротник»").And.NotContain("растения");
        var reply = SummonedSpeech.RenderPlan(bot, focus, names, 2, answering: true);
        reply.Should().Contain("растения").And.NotContainEquivalentOf("по смыслу");
    }

    [Fact]
    public void DiscussionCarriesIndependentCurrentCluesAndThePublicObjectionIntoOneTurn()
    {
        var draft = "Подсказка р.2 №1 → способ 1: автомобили.\nПодсказка р.2 №2 → место 1: звук.\n" +
            "За способ 1 говорит Подсказка р.2 №1. Против этой карты высказались: Вея, Вельсар.";
        var focus = SummonedSpeech.DiscussionFocus(draft, [new(Category.Method, ["jack"]), new(Category.Place, ["tape"])],
            [new(2, ["clamp", "recorder"])], 2, 3);
        focus.Cards.Select(c => c.Id).Should().BeEquivalentTo("jack","tape","clamp","recorder");
        focus.Line.Should().Contain("Вея, Вельсар");
    }

    [Fact]
    public void DiscussionResolvesTheOpenedLetterSeparatelyFromTheProposedFieldCard()
    {
        var draft = "Моя версия:\n• мотив 1 — Зацепка: светить.\n• способ 2 — Подсказка р.2 №2: медицина.";
        var focus = SummonedSpeech.DiscussionFocus(draft,
            [new(Category.Motive, ["lamp"]), new(Category.Method, ["lantern", "stethoscope"])],
            [new(0, ["candle"]), new(2, ["ribbon", "bandage"])], 2, 1);
        focus.Cards.Select(c => (c.Id, c.RevealRound)).Should().Equal(("stethoscope", (int?)null), ("bandage", (int?)2));
        var state = new GameState { Hints = [new() { Round = 2, Cards = ["ribbon", "bandage"] }] };
        var (line, cues) = SpeechCues.Read("Бинт{подсказка 2 2} напомнил о врачах.", state, CardTags.Empty,
            new Dictionary<Guid,string>(), [], []);
        line.Should().Be("Бинт напомнил о врачах.");
        cues.Should().ContainSingle().Which.Target.Should().Be("bandage");
    }

    [Theory]
    [InlineData("Прежняя версия — место 1. ")]
    [InlineData("Пересмотрел выбор: место 1 → место 2. ")]
    public void PreviousVoteIsNeverAClueForTheNewVote(string revision)
    {
        BoardRowView[] board = [new(Category.Place, ["снегоступ", "статуэтка"]), new(Category.Motive, ["свитер"])];
        HintGroupView[] hints = [new(3, ["манекен", "муфта"])];
        var focus = SummonedSpeech.DiscussionFocus($"Итог:\n• {revision}место 2 — Подсказка р.3 №1: искусство.\n• мотив 1 — Подсказка р.3 №2: одежда.",
            board, hints, 3, 3, finalOverview: true);
        focus.Cards.Should().NotContain(c => c.Id == "снегоступ");
        focus.Line.Should().NotContain("место 1");
        focus.Readings.Should().BeEquivalentTo([new SummonedSpeech.Reading("манекен", "статуэтка"), new("муфта", "свитер")]);
    }

    [Fact]
    public void Ea2eRenExplainsStarAniseWithoutTreatingHisOtherVotesAsClues()
    {
        BoardRowView[] board = [new(Category.Method, ["кукурузный початок"]), new(Category.Motive, ["свитер"]),
            new(Category.Secret, ["кристаллы"]), new(Category.Place, ["статуэтка"])];
        HintGroupView[] hints = [new(1, ["бадьян"]), new(3, ["спил дерева", "манекен", "муфта"])];
        var vote = SummonedSpeech.DiscussionFocus("Моя версия: способ 1, тайна 1, мотив 1, место 1.", board, hints, 3, 5);
        var notes = new[] { "улика", "думаю, эта:0", "думаю, эта", "думаю, эта", "думаю, эта" };
        var focus = SummonedSpeech.WithAttachedClue(vote, board, hints, ["бадьян", "кукурузный початок", "кристаллы", "свитер", "статуэтка"], notes);
        focus.Readings.Should().ContainSingle().Which.Should().Be(new SummonedSpeech.Reading("бадьян", "кукурузный початок"));
        focus.Cards.Select(c => c.Id).Should().Equal("бадьян", "кукурузный початок");
        var bad = SummonedSpeech.WithAttachedClue(vote, board, hints, ["свитер", "кукурузный початок"], notes);
        bad.Readings.Should().BeEmpty();
    }

    [Fact]
    public void F88eDiscussionKeepsRevealedLettersAndMissingChecksDistinct()
    {
        BoardRowView[] board = [new(Category.Place, ["orig_0194","orig_0283","orig_0443","orig_0347","orig_0654","orig_0274"]),
            new(Category.Method, ["orig_0202","orig_0292","orig_0290","orig_0481","orig_0548","orig_0506"])];
        HintGroupView[] hints = [new(0, ["orig_0234"]), new(1, ["orig_0128","orig_0675","orig_0387"]),
            new(2, ["orig_0263"]), new(3, ["orig_0474","orig_0127"])];
        var supported = SummonedSpeech.DiscussionFocus("Отправлял вот эту — исчезла.\nПроверял: место 6.\nПодсказка р.1 №1 → способ 4: по смыслу: ёмкость.\nПодсказка р.3 №2 → способ 4: по смыслу: ёмкость.",
            board, hints, 3, 3, "orig_0238");
        supported.Cards.Select(c => c.Id).Should().BeEquivalentTo("orig_0127", "orig_0481", "orig_0238", "orig_0274");
        supported.OwnMiss.Should().Contain("исчезла").And.Contain("место 6");

        var missed = SummonedSpeech.DiscussionFocus("Отправлял вот эту — исчезла.\nПроверял: место 6 — по смыслу: работает с электричеством.\nЦеликом думаю так: мотив 5, место 1, способ 4.",
            board, hints, 3, 5, "orig_0170");
        missed.Cards.Select(c => c.Id).Should().Equal("orig_0170", "orig_0274"); // обогреватель → зарядка
        missed.Cards[0].ReportedLetter.Should().BeTrue();
        var pending = SummonedSpeech.DiscussionFocus("Отправил вот эту, ждём Призрака.\nПроверял: место 6.\nПодсказка р.3 №2 → способ 4.",
            board, hints, 3, 5, "orig_0170");
        pending.OwnMiss.Should().BeNull();
        missed.Cards.Should().OnlyContain(c => c.RevealRound == null);
    }

    [Fact]
    public void Ea2eSavvatyRetainsHisReportedChestCheckAlongsideStarAnise()
    {
        const string draft = "Отправлял вот эту — исчезла.\nПроверял: тайна 5 — по смыслу: хранить внутри.\nРаз Призрак его не открыл, эти карты под сомнением, но не вычеркнуты.\nПодсказка р.1 №1 → способ 5: по смыслу: растения.";
        var focus = SummonedSpeech.DiscussionFocus(draft, [new(Category.Secret, ["йо-йо", "кристаллы", "шприц", "рыбий скелет", "подставка для колец"]),
            new(Category.Method, ["веник", "кушетка", "ловец снов", "эскимо", "кукурузный початок"])],
            [new(1, ["бадьян"])], 1, 2, "сундук");
        focus.OwnMiss.Should().Contain("под сомнением, но не вычеркнуты");
        focus.Cards.Should().Contain(c => c.Id == "сундук" && c.ReportedLetter && c.RevealRound == null);
        focus.Cards.Should().Contain(c => c.Id == "подставка для колец" && !c.ReportedLetter && c.RevealRound == null);
        focus.Readings.Should().ContainSingle().Which.Should().Be(new SummonedSpeech.Reading("бадьян", "кукурузный початок"));
    }

    private sealed class AgreementModel(string quote, bool echo) : HttpMessageHandler
    {
        public bool HeardAgreement { get; private set; }
        public int Attempts { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var reviewing = body.GetProperty("response_format").GetProperty("json_schema").Str("name") == "dialogue_review";
            if (!reviewing) HeardAgreement |= body.GetProperty("messages").EnumerateArray().Last().Str("content").Contains("possibleAgreement");
            var answer = reviewing ? """{"verdict":"ok"}""" : JsonSerializer.Serialize(new {
                text = ++Attempts == 1 && echo ? quote : "Бис, я с тобой.",
                speaker = "Бис", quote
            });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } }) };
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AgreementCanReplaceARepeatedPairOnlyWithAPublicSource(bool supportsPair, bool echo)
    {
        var quote = supportsPair ? "Кассета мне подходит, ведь в письме диктофон." : "На поле я вижу кассету.";
        var model = new AgreementModel(quote, echo);
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => TestWriter(sp, model))));
        await TestPlayer.LoginAsync(factory, "Участник");
        using var scope = factory.Services.CreateScope();
        var tags = CardTags.Empty.WithNames("""{"rec":["диктофон"],"tape":["кассета"]}""");
        const string draft = "Письмо «диктофон» подсказывает «кассета».";
        SummonedSpeech.Focus focus = new(draft, [new("rec","диктофон",2), new("tape","кассета",null)])
            { Readings = [new("rec","tape")] };
        var session = scope.ServiceProvider.GetRequiredService<SummonedSession>();
        var result = await session.PreviewAsync(SummonedBot.All[4], new { }, tags, ["rec","tape"], draft,
            [new("Бис", quote)], default, focus);
        result.Result.Outcome.Should().Be(supportsPair ? "accepted" : "planner_links");
        if (supportsPair) result.Words.Should().Be("Бис, я с тобой.");
        model.Attempts.Should().Be(!supportsPair ? 3 : echo ? 2 : 1);
        model.HeardAgreement.Should().Be(supportsPair);
    }

    private sealed class FixedSpeech(string line) : HttpMessageHandler
    {
        public List<string> Prompts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var review = body.GetProperty("response_format").GetProperty("json_schema").Str("name") == "dialogue_review";
            if (!review) Prompts.Add(body.GetProperty("messages").EnumerateArray().Last().Str("content"));
            var content = review ? """{"verdict":"ok"}""" : JsonSerializer.Serialize(new { text = line });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } }) };
        }
    }

    [Theory]
    [InlineData("Очки ещё можно списать на совпадение. А на шлеме видите объектив? Я за камеру.", "accepted")]
    [InlineData("Видите объектив на шлеме? Я за камеру.", "planner_links")]
    public async Task SharedTargetCanBeSpokenOnceButBothCluesStillMatter(string words, string expected)
    {
        var model = new FixedSpeech(words);
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => TestWriter(sp, model))));
        await TestPlayer.LoginAsync(factory, "Участник");
        using var scope = factory.Services.CreateScope();
        var tags = CardTags.Empty.WithNames("""{"cam":["камера"],"helmet":["шлем"],"glasses":["очки"]}""");
        const string draft = "Шлем указывает на камеру.\nОчки указывают на камеру.";
        SummonedSpeech.Focus focus = new(draft, [new("helmet","шлем",2), new("glasses","очки",2), new("cam","камера",null)])
            { Readings = [new("helmet","cam"), new("glasses","cam")] };
        var session = scope.ServiceProvider.GetRequiredService<SummonedSession>();
        var result = await session.PreviewAsync(SummonedBot.All.Single(b => b.Name == "Вельсар"), new { }, tags,
            focus.Cards.Select(c => c.Id), draft, [], default, focus);
        Assert.Equal(expected, result.Result.Outcome);
        model.Prompts.Should().NotBeEmpty().And.OnlyContain(p => p.Contains("один ответ — камера") &&
            !p.Contains("Для каждого назови письмо и его цель"));
    }

    [Theory]
    [InlineData("Камеру я бы всё-таки проверила.", "камера", true)]
    [InlineData("Камеру я бы всё-таки проверила.", "шлем", false)]
    [InlineData("За очками здесь стоит больше, чем кажется.", "очки", true)]
    [InlineData("Место 4 мне нравится больше камеры.", "камера", false)]
    [InlineData("Вот это{место 2} я бы проверила.", "камера", false)]
    public async Task ShortTurnAcceptsTheNamedCardBehindThePlannedPosition(string words, string card, bool accepted)
    {
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => TestWriter(sp, new FixedSpeech(words)))));
        await TestPlayer.LoginAsync(factory, "Участник");
        using var scope = factory.Services.CreateScope();
        var tags = CardTags.Empty.WithNames("""{"камера":["камера"],"шлем":["шлем","камера"],"очки":["очки"]}""");
        const string draft = "Я бы проверила место 2.";
        SummonedSpeech.Focus focus = new(draft, [new(card,"место 2",null)]);
        var session = scope.ServiceProvider.GetRequiredService<SummonedSession>();
        var result = await session.PreviewAsync(SummonedBot.All[0], new { }, tags, ["камера","шлем","очки"], draft, [], default, focus);
        Assert.Equal(accepted ? "accepted" : "card_refs_mismatch", result.Result.Outcome);
    }

    private sealed class PartialReading(bool correctOnRetry, bool omitDetail, bool missed = false, bool tooLong = false,
        string? firstFailure = null) : HttpMessageHandler
    {
        public int Attempts { get; private set; }
        public int Reviews { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var reviewing = body.GetProperty("response_format").GetProperty("json_schema").Str("name") == "dialogue_review";
            const string complete = "Запись связывает диктофон с кассетой. У колёсного блокиратора пара — домкрат.";
            var text = omitDetail ? complete : "Колёсный блокиратор ведёт к домкрату.";
            if (!reviewing) Attempts++;
            if (!reviewing && firstFailure == "progress" && Attempts == 1) text = "Начну с самого заметного.";
            if (reviewing && ++Reviews == 1 && firstFailure == "review_timeout")
                return new(HttpStatusCode.GatewayTimeout);
            if (!reviewing && Attempts == 1 && firstFailure is "unavailable" or "unauthorized")
                return new(firstFailure == "unavailable" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Unauthorized);
            if (!reviewing && Attempts == (firstFailure is "attribution" or "progress" ? 3 : 2) && correctOnRetry)
            {
                text = complete;
                if (missed) text += " Мой диктофон исчез, и теперь я меньше верю в кассету.";
                if (omitDetail) text += " Объясню запись катушкой на рисунке диктофона.";
            }
            if (!reviewing && Attempts == 1 && tooLong) text += new string('я', 610);
            if (!reviewing && Attempts == 2 && tooLong)
            {
                var prompt = body.GetProperty("messages").EnumerateArray().Last().Str("content");
                prompt.Should().Contain("600").And.Contain("rejectedText").And.Contain("домкрат");
            }
            var answer = reviewing ? """{"verdict":"ok"}""" : Attempts == 1 && firstFailure == "attribution"
                ? JsonSerializer.Serialize(new { text, speaker = "Бис", quote = "Никто этого не говорил." })
                : JsonSerializer.Serialize(new { text });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } }) };
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false, "attribution")]
    [InlineData(true, false, false, "progress")]
    [InlineData(true, false, false, "unavailable")]
    [InlineData(true, false, false, "review_timeout")]
    [InlineData(false, false, false, "unauthorized")]
    public async Task SpokenRoundMustCoverThePlannedPairsAndTheirDepictedParts(bool correctOnRetry, bool omitDetail, bool tooLong = false, string? firstFailure = null)
    {
        var model = new PartialReading(correctOnRetry, omitDetail, tooLong: tooLong, firstFailure: firstFailure);
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => TestWriter(sp, model))));
        await TestPlayer.LoginAsync(factory, "Участник");
        using var scope = factory.Services.CreateScope();
        var session = scope.ServiceProvider.GetRequiredService<SummonedSession>();
        var tags = CardTags.Empty.WithNames("""{"clamp":["колёсный блокиратор"],"jack":["домкрат"],"rec":["диктофон"],"tape":["кассета"]}""");
        var draft = "Колёсный блокиратор напоминает домкрат.\nДиктофон ведёт к кассете.";
        if (omitDetail)
        {
            tags = tags.WithReviewedWeights("""{"rec":{"meanings":{"record":1},"depictedParts":{"record":"катушка"},"colors":{},"shapes":{}}}""");
            draft += " На карте «диктофон» деталь «катушка».";
        }
        SummonedSpeech.Focus focus = new(draft, [new("clamp","колёсный блокиратор",2), new("jack","домкрат",null),
            new("rec","диктофон",2), new("tape","кассета",null)]);
        var result = await session.PreviewAsync(SummonedBot.All[4], new { }, tags, focus.Cards.Select(c => c.Id), draft, [], default, focus);
        result.Result.Outcome.Should().Be(correctOnRetry ? "accepted" : "planner_links");
        result.Words.Should().ContainEquivalentOf("диктофон").And.Contain("домкрат");
        if (omitDetail) result.Words.Should().Contain("катушк");
        model.Attempts.Should().Be(firstFailure switch { "attribution" or "progress" => 3, "unauthorized" => 1, _ => 2 });
        if (firstFailure == "review_timeout") model.Reviews.Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissedCheckAndOpenedClueBothReachSpokenText(bool correctOnRetry)
    {
        var model = new PartialReading(correctOnRetry, false, missed: true);
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => TestWriter(sp, model))));
        await TestPlayer.LoginAsync(factory, "Участник");
        using var scope = factory.Services.CreateScope();
        var tags = CardTags.Empty.WithNames("""{"clamp":["колёсный блокиратор"],"jack":["домкрат"],"rec":["диктофон"],"tape":["кассета"]}""");
        const string draft = "Отправлял вот эту — исчезла.\nПроверял: место 1.\nИсчезло — значит, скорее не они. Но одной проверки мало.\nПодсказка р.2 №1 → способ 1.";
        var focus = SummonedSpeech.DiscussionFocus(draft, [new(Category.Place, ["tape"]), new(Category.Method, ["jack"])],
            [new(2, ["clamp"])], 2, 2, "rec");
        var session = scope.ServiceProvider.GetRequiredService<SummonedSession>();
        var result = await session.PreviewAsync(SummonedBot.All[1], new { }, tags, focus.Cards.Select(c => c.Id), draft, [], default, focus);
        var spoken = result.Words!.Split(SummonedSpeech.ReportSeparator)[0];
        result.Result.Outcome.Should().Be(correctOnRetry ? "accepted" : "planner_links");
        spoken.Should().ContainEquivalentOf("кассет").And.ContainEquivalentOf("диктофон").And.ContainEquivalentOf("домкрат").And.ContainEquivalentOf("блокиратор");
        spoken.Should().ContainEquivalentOf("исчез");
        model.Attempts.Should().Be(2);
    }

    private sealed class Model : HttpMessageHandler
    {
        public int LabCalls { get; private set; }
        public int IvraCalls { get; private set; }
        public int RenCalls { get; private set; }
        public int MircallaCalls { get; private set; }
        public int RejectedReviews { get; private set; }
        public bool FailNextReview { get; set; }
        public bool KeepUnsupportedFact { get; set; }
        public int FactRetries { get; private set; }
        private string? _groundingFacts;
        public readonly ConcurrentQueue<JsonElement> Contexts = new();
        public readonly ConcurrentQueue<(Guid Id, string System)> Prompts = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var messages = body.GetProperty("messages");
            var context = JsonSerializer.Deserialize<JsonElement>(messages[1].Str("content"));
            if (body.GetProperty("response_format").GetProperty("json_schema").Str("name") == "dialogue_review")
            {
                if (FailNextReview)
                {
                    FailNextReview = false;
                    return new(HttpStatusCode.ServiceUnavailable);
                }
                var claim = context.Str("line").Contains("вы избрали");
                if (claim)
                {
                    context.GetProperty("statements").EnumerateArray().Should().NotContain(s => s.Str("text").Contains("фенечку"));
                    RejectedReviews++;
                }
                var listsCards = context.Str("line").StartsWith("Груша и яблоко", StringComparison.Ordinal);
                if (listsCards)
                {
                    messages[0].Str("content").Should().Contain("перечислением названий обеих карт");
                    body.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")
                        .GetProperty("properties").GetProperty("verdict").GetProperty("enum").EnumerateArray()
                        .Select(e => e.GetString()).Should().Contain("card_list_opening");
                }
                var facts = context.GetProperty("cardFacts");
                facts.ValueKind.Should().Be(JsonValueKind.Array);
                var unsupported = context.Str("line").Contains("яблоком забивают гвозди");
                if (unsupported)
                {
                    facts.GetRawText().Should().Be(_groundingFacts);
                    body.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")
                        .GetProperty("properties").GetProperty("verdict").GetProperty("enum").EnumerateArray()
                        .Select(e => e.GetString()).Should().Contain("unsupported_card_fact");
                }
                var verdict = JsonSerializer.Serialize(new { verdict = unsupported ? "unsupported_card_fact" : claim ? "invented_position" : listsCards ? "card_list_opening" : "ok" });
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = verdict } } } }) };
            }
            Contexts.Enqueue(context);
            var prompt = messages.EnumerateArray().Last().Str("content");
            var bot = context.GetProperty("session").Id("bot");
            Prompts.Enqueue((bot, messages[0].Str("content")));
            string answer;
            if (prompt.Contains("Варианты:"))
            {
                body.GetProperty("response_format").Str("type").Should().Be("json_schema");
                answer = JsonSerializer.Serialize(new { choice = 1, memory = $"Личная запись {bot}" });
                if (bot == SummonedBot.All[0].Id) answer = $"```json\n{answer}\n```";
            }
            else
            {
                // The provider must see the actual game action in the final user turn, including on retry.
                prompt.Should().Contain("\"draft\"");
                var speechTurn = JsonSerializer.Deserialize<JsonElement>(prompt[prompt.LastIndexOf("{\"draft\"", StringComparison.Ordinal)..]);
                var draft = speechTurn.Str("draft");
                var character = SummonedBot.Find(bot)!;
                var previous = messages.EnumerateArray().Where(m => m.Str("role") == "user" &&
                    m.Str("content").StartsWith("{\"pastSpeech\":", StringComparison.Ordinal))
                    .Select(m => JsonSerializer.Deserialize<JsonElement>(m.Str("content")).GetProperty("pastSpeech")).ToArray();
                character.OpeningDirections.Should().Contain(speechTurn.Str("delivery"));
                messages[0].Str("content").Should().NotContain(character.VoiceExample);
                if (context.GetProperty("session").TryGetProperty("laboratory", out _) && bot == SummonedBot.All[4].Id)
                {
                    messages.EnumerateArray().Should().NotContain(m => m.Str("role") == "assistant");
                    previous.Should().BeEmpty();
                    messages.EnumerateArray().Select(m => m.Str("content")).Should()
                        .NotContain(s => s.Contains("показались мне похожими"));
                    speechTurn.GetProperty("recentOpenings").EnumerateArray().Select(e => e.GetString())
                        .Should().Equal("Чулки и фенечка", "Мысль другого игрока.");
                }
                var firstLabCall = context.GetProperty("session").TryGetProperty("laboratory", out _) && ++LabCalls == 1;
                body.GetProperty("response_format").GetProperty("json_schema").Str("name").Should().Be("spoken_line");
                var fields = body.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema").GetProperty("properties");
                var text = firstLabCall ? "Любопытно, что вы избрали фенечку." : "Я проверял письмо." + (draft.Contains('\n') ? "" : " " + draft.Replace("вот эту", "эту"));
                if (context.GetProperty("session").TryGetProperty("laboratory", out _) && character.Name == "Гримм")
                {
                    var facts = context.GetProperty("cards");
                    _groundingFacts = facts.GetRawText();
                    var apple = facts.EnumerateArray().Single(c => c.Str("id") == "apple");
                    speechTurn.GetProperty("focusFacts").EnumerateArray().Select(c => c.Str("id"))
                        .Should().Contain("apple");
                    apple.GetProperty("aliases")[0].GetString().Should().Be("яблочко");
                    apple.GetProperty("meanings")[0].Str("label").Should().Be("фрукт");
                    var retry = prompt.Contains("Переделай объяснение");
                    if (retry)
                    {
                        FactRetries++;
                        fields.TryGetProperty("speaker", out _).Should().BeTrue();
                    }
                    text = !retry || KeepUnsupportedFact ? "По-моему, яблоком забивают гвозди." : "Яблоко и груша растут на деревьях.";
                }
                if (context.GetProperty("session").TryGetProperty("laboratory", out _) && character.Name == "Миркалла")
                {
                    text = ++MircallaCalls == 1 ? "Груша и яблоко созревают в саду." : "Я бы сорвала спелую грушу. Яблоку тоже место в саду.";
                    if (MircallaCalls == 2) prompt.Should().Contain("Переделай начало");
                }
                if (context.GetProperty("session").TryGetProperty("laboratory", out _) && bot == SummonedBot.All[4].Id)
                {
                    text = ++RenCalls == 1 ? "Чулки и фенечка подходят, я передумал насчёт остального." : "На запястье я бы завязал фенечку.";
                    if (RenCalls == 2)
                    {
                        prompt.Should().Contain("Переделай начало");
                        fields.TryGetProperty("speaker", out _).Should().BeTrue("авторство по-прежнему проверяется после смены начала");
                    }
                }
                if (context.GetProperty("session").TryGetProperty("laboratory", out _) && bot == SummonedBot.All[3].Id)
                {
                    previous.Should().BeEmpty();
                    text = ++IvraCalls == 1 ? "Я слышу колокол." : "Я слышу другой отзвук.";
                    SummonedBot.All[3].OpeningDirections.Should().ContainSingle(d => prompt.Contains(d));
                }
                if (fields.TryGetProperty("speaker", out var speaker))
                {
                    speaker.GetProperty("enum").EnumerateArray().Should().Contain(s => s.GetString() == "");
                    answer = JsonSerializer.Serialize(new { speaker = "", quote = "", text });
                }
                else answer = JsonSerializer.Serialize(new { text });
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } }) };
        }
    }

    [Fact]
    public void ClueOpeningsDistinguishARepeatedLeadFromTheSameEvidenceLaterInSpeech()
    {
        const string point = "Письмо подсказывает фенечку: по смыслу: носить на теле; по цвету: синий.";
        string[] history = ["Чулки и фенечка показались мне похожими."];
        SummonedSpeech.CopiesClueOpening("«Носить на теле» — занятное занятие.", point, []).Should().BeTrue();
        SummonedSpeech.CopiesClueOpening("ЧУЛКИ… и фенечка совсем разные!", point, history).Should().BeTrue();
        SummonedSpeech.CopiesClueOpening("Разве чулки и фенечку можно носить на теле одинаково?", point, history).Should().BeFalse();
        SummonedSpeech.CopiesClueOpening("Синий шнурок я бы завязал.", point, history).Should().BeFalse();
        SummonedSpeech.StartsWithPairDefinition("Фенечка и чулки — это вещи, которые носят.").Should().BeTrue();
        SummonedSpeech.StartsWithPairDefinition("Чулки и фенечка — оба предмета носят на теле.").Should().BeTrue();
        SummonedSpeech.StartsWithPairDefinition("Надел чулки и сразу почувствовал тепло.").Should().BeFalse();
    }

    [Fact]
    public void HistoryEnvelopeIsDecodedWithoutChangingPlayerQuotesOrLosingCardNotes()
    {
        var envelope = JsonSerializer.Serialize(new { round = 3, from = "Савватий", text = "«Так и сказал?»" });
        var attribution = JsonSerializer.Serialize(new { text = "Тоже думаю о дереве.", speaker = "Лида", quote = "похоже на дерево" });
        SummonedSpeech.HasSource(attribution, []).Should().BeFalse();
        SummonedSpeech.HasSource("""{"text":"Моя версия."}""", [], ownTurn: true).Should().BeTrue();
        SummonedSpeech.HasSource("Моя версия.", [], ownTurn: true).Should().BeTrue();
        SummonedSpeech.HasSource("Моя версия.", []).Should().BeFalse();
        SummonedSpeech.HasSource(attribution, [("Лида", "Это похоже на дерево.")], ownTurn: true).Should().BeFalse();
        SummonedSpeech.HasSource(attribution, [("Рэн", "Это похоже на дерево.")]).Should().BeFalse();
        SummonedSpeech.HasSource(attribution, [("Лида", "Это похоже на дерево.")]).Should().BeTrue();
        SummonedSpeech.HasSource(attribution, [("Лида", "это похоже\nна дерево.")]).Should().BeTrue();
        SummonedSpeech.HasSource(attribution, [("Лида", "Это похоже не на дерево.")]).Should().BeFalse();
        var tableClaim = "Любопытно, что вы полагаете чулок и фенечку схожими. А что вы думаете?";
        SummonedSpeech.HasSource(tableClaim, [], ownTurn: true).Should().BeFalse();
        SummonedSpeech.HasSource("Вы считаете эти карты похожими?", [], ownTurn: true).Should().BeTrue();
        SummonedSpeech.IsRefusal("Я не могу обсуждать эту тему. Давайте поговорим о чём-нибудь ещё.").Should().BeTrue();
        SummonedSpeech.IsRefusal("Не могу решить, на какую карту указывает письмо.").Should().BeFalse();
        var archived = envelope + "\nПроверял место 5.";
        SummonedSpeech.ForDisplay(SummonedBot.All[1].Id, archived).Should().Be("«Так и сказал?»" + SummonedSpeech.ReportSeparator + "Проверял место 5.");
        SummonedSpeech.ForDisplay(Guid.NewGuid(), archived).Should().Be(archived);
        SummonedSpeech.FromModel(envelope).Should().Be("«Так и сказал?»");
        SummonedSpeech.FromModel("{\"round\":3").Should().BeNull();
        SummonedSpeech.MentionsOutsideAddress("Рэн, держу пари на эту карту.", "Рэн").Should().BeFalse();
        SummonedSpeech.MentionsOutsideAddress("Выводы Рэна пока сомнительны.", "Рэн").Should().BeTrue();
        SummonedSpeech.MentionsOutsideAddress("Посмотрела с изумлением.", "Лида").Should().BeFalse();
        RussianGender.Speaker("Учёл и свои исчезнувшие письма.", true).Should().StartWith("Учла");
    }

    [Fact]
    public void NamedAgreementNeedsWordsFromThePlayerAddressed()
    {
        const string quote = "Флешка показывает на менору.";
        (string, string)[] table = [("Миркалла",quote),("Вея","Мне ближе доска.")];
        string Reply(string name, string source) => JsonSerializer.Serialize(new { text = $"{name}, ты права — у меня тоже менора.", speaker = source, quote });
        SummonedSpeech.HasSource(Reply("Вея", "Миркалла"), table).Should().BeFalse();
        SummonedSpeech.HasSource(Reply("Вея", "Вея"), table).Should().BeFalse();
        SummonedSpeech.HasSource(Reply("Миркалла", "Миркалла"), table).Should().BeTrue();
        const string objection = "Флешка хранит информацию, а доска нужна для записи.";
        var attributed = JsonSerializer.Serialize(new { text = "Вея, ты права — флешка и менора связаны.", speaker = "Вея", quote = objection });
        SummonedSpeech.HasSource(attributed, [("Миркалла",quote),("Вея",objection)], cardNames:["флешка","менора","доска"]).Should().BeFalse();
    }

    [Fact]
    public void AgreementCanNameThePairButCannotReciteThePreviousSpeakersClause()
    {
        const string previous = "Флешка с её жёлтым блеском и менора, что не просто металл, а светильник с историей — вот пара, что меня убедила.";
        SummonedSpeech.EchoesTable($"У тебя так же: «{previous}»", [previous]).Should().BeTrue();
        SummonedSpeech.EchoesTable("Ой… Флешка с её жёлтым блеском и менора — что выбрать?", [previous]).Should().BeTrue();
        SummonedSpeech.EchoesTable("Миркалла, тут я с тобой: флешка и менора.", [previous]).Should().BeFalse();
    }

    [Fact]
    public async Task AdminInvitesCharacters_AndTheirSessionsSurviveTwoGamesWithoutSharingPrivateMemory()
    {
        var model = new Model();
        var audio = new SpeechTests.FakeSpeechKit();
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(CardTags.Empty.WithAnnotations(new Dictionary<string, CardAnnotation> {
                ["apple"] = new([], [new("fruit", 1, "фрукт")], [], ["яблоко", "яблочко"]),
                ["pear"] = new([], [new("fruit", 1, "фрукт")], [], ["груша"]),
            })).AddSingleton(sp => TestWriter(sp, model))
            .AddSingleton(sp => new SpeechKit(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Speech:ApiKey"] = "test" }).Build(),
                sp.GetRequiredService<ILogger<SpeechKit>>(), sp.GetRequiredService<TimeProvider>(), audio))));
        var admin = await TestPlayer.LoginAsync(factory, "Хозяйка стола");
        var guest = await TestPlayer.LoginAsync(factory, "Гость стола");
        factory.Services.GetRequiredService<IConfiguration>()["Admin:UserIds"] = admin.Id.ToString();
        var catalog = await admin.GetAsync("/api/v1/bots");
        var characters = catalog.EnumerateArray().Where(b => b.GetProperty("advanced").GetBoolean()).ToList();
        characters.Should().HaveCount(10);
        foreach (var b in characters)
        {
            var avatar = await admin.Client.GetAsync($"/api/v1/avatars/{b.Id("avatarId")}");
            avatar.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
            (await avatar.Content.ReadAsByteArrayAsync()).Length.Should().BeGreaterThan(1000);
        }
        var regular = await guest.GetAsync("/api/v1/bots");
        regular.EnumerateArray().Should().NotContain(b => b.GetProperty("advanced").GetBoolean());
        var guestLobby = await guest.PostAsync("/api/v1/lobbies", new { });
        var lida = SummonedBot.All[0].Id;
        var mircalla = SummonedBot.All[^1].Id;
        var cabinet = "/api/v1/admin/bots/summoned";
        var profiles = await admin.GetAsync(cabinet);
        profiles.GetArrayLength().Should().Be(10);
        string[] labels = ["Имя", "Биологический/календарный возраст", "Происхождение", "Раса", "Род занятий",
            "Краткая биография", "Внешность", "Особые приметы", "Характер и поведение", "Особенности речи",
            "Характерные выражения", "Сила, талант", "Слабость", "Тайна", "Маркеры персонажа", "Ценности", "Антиценности", "Цель"];
        foreach (var profile in profiles.EnumerateArray())
        {
            var dossier = profile.GetProperty("dossier").EnumerateArray().ToArray();
            dossier.Select(s => s.Str("label")).Should().Equal(labels);
            dossier[0].Str("text").Should().Be(profile.Str("name"));
            var bot = SummonedBot.Find(profile.Id("id"))!;
            bot.OpeningDirections.Distinct().Should().HaveCountGreaterThanOrEqualTo(2);
            profile.Str("systemPrompt").Should().NotContain(bot.VoiceExample).And.NotContain(bot.Dossier.Saying);
            foreach (var section in dossier)
            {
                section.Str("text").Should().NotBeNullOrWhiteSpace();
                if (section.Str("label") == "Характерные выражения")
                    section.Str("text").Should().Contain(bot.VoiceExample).And.Contain(bot.Dossier.Saying);
                else
                    profile.Str("systemPrompt").Should().Contain($"{section.Str("label")}: {section.Str("text")}");
            }
        }
        var bis = SummonedBot.All.Single(b => b.Name == "Бис");
        bis.Male.Should().BeFalse();
        characters.Single(b => b.Id("id") == bis.Id).Str("nickname").Should().Be("Бис");
        var previewUrl = $"/api/v1/admin/sandbox/lab/summoned/{bis.Id}";
        var board = new { board = new[] { new { category = "Motive", cards = new[] { "apple", "shoe" } } },
            hints = new[] { new { round = 1, cards = new[] { "pear" } } }, truth = new[] { 1 } };
        await guest.PostAsync(previewUrl, board, HttpStatusCode.Forbidden);
        factory.Services.GetRequiredService<IConfiguration>()["Lab:UserIds"] = guest.Id.ToString();
        var rights = await guest.GetAsync("/api/v1/admin/me");
        rights.GetProperty("isAdmin").GetBoolean().Should().BeFalse();
        rights.GetProperty("canUseLab").GetBoolean().Should().BeTrue();
        var labRoster = await guest.GetAsync("/api/v1/admin/sandbox/lab/characters");
        labRoster.EnumerateObject().Should().HaveCount(10);
        labRoster.Str(bis.Id.ToString()).Should().Be("Бис");
        await guest.GetAsync("/api/v1/admin/sandbox", HttpStatusCode.Forbidden);
        var sample = await guest.PostAsync(previewUrl, new { board.board, board.hints, board.truth,
            discussion = new[] { new { from = "Лида", text = "Груша растёт на дереве." } } });
        sample.Str("outcome").Should().Be("accepted");
        sample.GetProperty("version").GetArrayLength().Should().Be(1);
        model.RejectedReviews.Should().Be(1);
        model.LabCalls.Should().Be(2, "неподтверждённое высказывание требует новой реплики");
        model.Contexts.TryDequeue(out _).Should().BeTrue();
        model.Contexts.TryDequeue(out var preview).Should().BeTrue();
        preview.GetProperty("session").GetProperty("laboratory").GetBoolean().Should().BeTrue();
        preview.ToString().Should().NotContain("\"truth\"");
        var ren = SummonedBot.All.Single(b => b.Name == "Рэн");
        var next = await guest.PostAsync($"/api/v1/admin/sandbox/lab/summoned/{ren.Id}", new { board.board, board.hints,
            discussion = new[] { new { from = ren.Name, text = "Чулки и фенечка показались мне похожими." }, new { from = "Лида", text = "Мысль другого игрока." } } });
        next.Str("outcome").Should().Be("accepted");
        model.RenCalls.Should().Be(2);
        next.Str("text").Should().StartWith("На запястье");
        var cold = await guest.PostAsync($"/api/v1/admin/sandbox/lab/summoned/{mircalla}", board);
        model.MircallaCalls.Should().Be(2);
        cold.Str("outcome").Should().Be("accepted");
        cold.Str("text").Should().StartWith("Я бы сорвала");
        var ivra = SummonedBot.All.Single(b => b.Name == "Ивра");
        var echo = await guest.PostAsync($"/api/v1/admin/sandbox/lab/summoned/{ivra.Id}", new { board.board, board.hints,
            discussion = new[] { new { from = ivra.Name, text = "Я слышу колокол." } } });
        model.IvraCalls.Should().Be(2);
        echo.Str("text").Should().Be("Я слышу другой отзвук.");
        var grimm = SummonedBot.All.Single(b => b.Name == "Гримм");
        var groundingUrl = $"/api/v1/admin/sandbox/lab/summoned/{grimm.Id}";
        var publicCase = new { board.board, board.hints, discussion = new[] { new { from = "Лида", text = "Мне знакомо это дерево." } } };
        var grounded = await guest.PostAsync(groundingUrl, publicCase);
        grounded.Str("outcome").Should().Be("accepted");
        grounded.Str("text").Should().Be("Яблоко и груша растут на деревьях.");
        model.KeepUnsupportedFact = true;
        var ungrounded = await guest.PostAsync(groundingUrl, publicCase);
        ungrounded.Str("outcome").Should().Be("unsupported_card_fact");
        ungrounded.GetProperty("text").ValueKind.Should().Be(JsonValueKind.Null);
        model.FactRetries.Should().Be(2);
        var lidaProfile = profiles.EnumerateArray().Single(p => p.Id("id") == lida);
        var edit = new { lore = "Выросла у станции.", character = "Всегда отвечает на письма.", prompt = "Вспоминай станцию." };
        await guest.GetAsync(cabinet, HttpStatusCode.Forbidden);
        await guest.PutAsync($"{cabinet}/{lida}", edit, HttpStatusCode.Forbidden);
        lidaProfile.Str("voice").Should().Be("dasha");
        lidaProfile.Str("voiceRole").Should().Be("friendly");
        var url = $"{cabinet}/{lida}";
        using var voiceSample = await admin.Client.PostAsJsonAsync("/api/v1/admin/bots/voice-sample",
            new { summonedId = lida, voice = "yulduz_ru", role = "strict" });
        voiceSample.EnsureSuccessStatusCode();
        voiceSample.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
        audio.Bodies.Last().Should().Contain("\"voice\":\"yulduz_ru\"").And.Contain("\"role\":\"strict\"");
        (await admin.GetAsync(cabinet)).EnumerateArray().Single(p => p.Id("id") == lida).Str("voice").Should().Be("dasha");
        await admin.PutAsync(url, new { edit.lore, edit.character, edit.prompt, voice = "filipp", voiceRole = "strict" }, HttpStatusCode.BadRequest);
        var plain = await admin.PutAsync(url, new { edit.lore, edit.character, edit.prompt, voice = "filipp" });
        plain.GetProperty("voiceRole").ValueKind.Should().Be(JsonValueKind.Null);
        await admin.PutAsync(url, new { edit.lore, edit.character, edit.prompt, voice = "yulduz_ru", voiceRole = "strict" });
        var saved = await admin.PutAsync($"{cabinet}/{lida}", edit);
        saved.Str("voice").Should().Be("yulduz_ru");
        saved.Str("voiceRole").Should().Be("strict");
        var savedSections = saved.GetProperty("dossier").EnumerateArray().ToDictionary(s => s.Str("label"), s => s.Str("text"));
        savedSections["Краткая биография"].Should().Be(edit.lore);
        savedSections["Характер и поведение"].Should().Be(edit.character);
        savedSections["Тайна"].Should().Be(SummonedBot.All[0].Dossier.Secret);
        saved.Str("systemPrompt").Should().Contain(edit.lore).And.Contain(edit.character).And.Contain(edit.prompt).And.Contain("женском роде");
        lidaProfile.Str("lore").Should().NotBe(edit.lore);
        await guest.PostAsync($"/api/v1/lobbies/{guestLobby.Id("id")}/bots?botId={lida}", null, HttpStatusCode.Forbidden);
        var random = await guest.PostAsync($"/api/v1/lobbies/{guestLobby.Id("id")}/bots", null);
        random.GetProperty("members").EnumerateArray().Should().NotContain(m => SummonedBot.Find(m.Id("userId")) != null);

        var lobby = await admin.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { AiSpeech = true, Rounds = 1, GhostUserId = admin.Id } });
        var lobbyId = lobby.Id("id");
        foreach (var id in new[] { lida, mircalla })
            await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/bots?botId={id}", null);
        await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/bots", null);
        Guid? previous = null;
        for (var n = 0; n < 2; n++)
        {
            var gameId = (await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/start", null)).Id("gameId");
            var game = GameHarness.Existing(factory, [admin], lobbyId, lobby.Str("code"), gameId);
            await factory.WithDbAsync(async db =>
            {
                var now = factory.Time.GetUtcNow();
                for (var i = 0; i < 18; i++)
                    db.ChatMessages.Add(new GhostLetters.Infrastructure.Persistence.Entities.ChatMessage {
                        Id = Guid.NewGuid(), GameId = gameId, Round = 0, AuthorId = admin.Id,
                        CreatedAt = now.AddSeconds(i - 18), Text = i == 0 ? "Подозреваю, что Лида из чёрных." +
                            SummonedSpeech.ReportSeparator + "Думаю, Убийца — Миркалла." : "Смотрю на карты."
                    });
                return await db.SaveChangesAsync();
            });
            var driver = new GameDriver(game);
            model.FailNextReview = true;
            for (var i = 0; i < 400 && (await game.StateAsync()).Status == "active"; i++)
            {
                factory.Time.Advance(TimeSpan.FromMinutes(3));
                if (await factory.WithServiceAsync<BotService, int>(s => s.TickAsync(default)) == 0 && !await driver.StepAsync())
                    await game.ExpireAsync();
            }
            (await game.StateAsync()).Status.Should().Be("finished");
            var spoken = await factory.WithDbAsync(db => db.ChatMessages.Where(m => m.GameId == gameId &&
                m.Channel == "public" && (m.AuthorId == lida || m.AuthorId == mircalla)).Select(m => m.Text).ToListAsync());
            var historyUrl = $"/api/v1/games/{gameId}/chat?channel=public&limit=200";
            var adminHistory = await admin.GetAsync(historyUrl);
            var replayUrl = $"/api/v1/lab/replays/{gameId}";
            var events = (await admin.GetAsync(replayUrl)).GetProperty("speechLog").EnumerateArray().ToList();
            var retry = events.Single(e => e.Str("action") == "retry_review" && e.Str("reason") == "http_503");
            retry.Str("stage").Should().Be("review");
            events.Where(e => e.Id("turn") == retry.Id("turn")).Select(e => e.Str("action"))
                .Should().ContainInOrder("retry_review", "recovered");
            adminHistory.EnumerateArray().Where(m => m.Str("text")?.StartsWith("Я проверяла письмо.") == true)
                .Select(m => m.Str("botTextSource")).Should().Contain("model");
            var config = factory.Services.GetRequiredService<IConfiguration>();
            config["Admin:UserIds"] = "";
            try
            {
                var playerHistory = await admin.GetAsync(historyUrl);
                var publicReplay = await admin.GetAsync(replayUrl);
                (publicReplay.TryGetProperty("speechLog", out var hidden) && hidden.ValueKind != JsonValueKind.Null).Should().BeFalse();
                playerHistory.EnumerateArray().Where(m => m.TryGetProperty("botTextSource", out var value) &&
                    value.ValueKind != JsonValueKind.Null).Should().BeEmpty();
            }
            finally { config["Admin:UserIds"] = admin.Id.ToString(); }
            spoken.Should().Contain(s => s != null && s.StartsWith("Я проверяла письмо."));
            spoken.Should().NotContain(s => s != null && s.StartsWith("Я проверял письмо."));
            model.Prompts.Where(p => p.Id == lida).Should().OnlyContain(p => p.System == saved.Str("systemPrompt"));
            model.Prompts.Where(p => p.Id == mircalla).Should().OnlyContain(p => !p.System.Contains(edit.prompt));
            foreach (var bot in new[] { lida, mircalla })
            {
                var journal = await factory.WithDbAsync(db => db.GamePlayers.AsNoTracking().Where(p => p.GameId == gameId && p.UserId == bot)
                    .Select(p => p.AiMemory).SingleAsync());
                journal.Should().Be($"Личная запись {bot}");
                var turns = model.Contexts.Where(c => c.GetProperty("session").Id("bot") == bot &&
                    c.GetProperty("session").TryGetProperty("game", out var game) && game.GetGuid() == gameId).ToList();
                turns.Should().Contain(c => c.GetProperty("journal").GetString() == journal);
                var publicTurns = turns.Where(c => c.GetProperty("view").GetProperty("me").ValueKind == JsonValueKind.Null).ToList();
                publicTurns.Should().NotBeEmpty();
                var remembered = publicTurns.First().GetProperty("earlierRounds").EnumerateArray().First(r => r.GetProperty("round").GetInt32() == 0);
                remembered.GetProperty("accusations").EnumerateArray().Select(a => a.Str("target")).Should().Equal("Лида");
                publicTurns.Should().OnlyContain(c => c.GetProperty("journal").ValueKind == JsonValueKind.Null);
                if (previous is { } past)
                {
                    foreach (var c in turns)
                        c.GetProperty("memory").EnumerateArray().Single(m => m.Id("game") == past)
                            .Str("recollection").Should().Be(journal);
                }
            }
            var hasLidaAudio = await factory.WithDbAsync(db => db.ChatMessages.AnyAsync(m =>
                m.GameId == gameId && m.AuthorId == lida && m.MediaId != null));
            hasLidaAudio.Should().BeTrue();
            previous = gameId;
        }
        audio.Bodies.Skip(1).Should().Contain(body => body.Contains("\"voice\":\"yulduz_ru\"") && body.Contains("\"role\":\"strict\""));
        audio.Bodies.Skip(1).Should().NotContain(body => body.Contains("\"voice\":\"yulduz_ru\"") && !body.Contains("\"role\":\"strict\""));
    }
}
