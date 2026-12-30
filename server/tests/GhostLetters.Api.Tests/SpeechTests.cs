using System.Net;
using System.Text;
using System.Text.Json;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Speech;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GhostLetters.Api.Tests;

public sealed class SpeechTests
{
    private static readonly CardTags Tags = new CardTags(new Dictionary<string, HashSet<string>>
    {
        ["cage"] = ["cage"], ["bell"] = ["bell"], ["cat"] = ["cat"], ["rose"] = ["rose"],
    }).WithNames("""{"cage": ["клетка", "птичья клетка"], "bell": ["колокол"], "cat": ["кошка"], "rose": [" роза ", "Роза", ""]}""");

    private static readonly List<BoardRow> Board =
    [
        new() { Category = Category.Motive, Cards = ["rose", "cage"] },
        new() { Category = Category.Place, Cards = ["cat"] },
    ];

    private static readonly List<HintGroup> Hints = [new() { Round = 0, Cards = ["cat"] }, new() { Round = 2, Cards = ["bell"] }];

    [Fact]
    public void Names_AreLoadedCleaned_AndUsedForSpeech()
    {
        Tags.NamesOf("cage").Should().Equal("клетка", "птичья клетка");
        Tags.NamesOf("rose").Should().Equal("роза");
        Tags.NameOf("unknown").Should().BeNull();

        var text = SpeechText.For("Со стола: Подсказка р.2 №1 → мотив 2: по смыслу: звук.\nВерсия: Место — карта 1. Зацепка подходит.",
            [], null, Board, Hints, Tags);
        text.Should().Be("подсказка второго раунда — колокол указывает на мотив — клетка: по смыслу: звук. Версия: Место — кошка. Зацепка — кошка подходит.");
    }

    [Fact]
    public void ClaimedLetter_IsNamed_UnknownRefsStayText()
    {
        SpeechText.For("Кидал вот эту — исчезла. Мотив 9 и тайна 1 — мимо.", ["cat"], ["кидал эту"], Board, Hints, Tags)
            .Should().Be("Кидал вот эту — кошка, исчезла. Мотив 9 и тайна 1 — мимо.", "два тире подряд рвут фразу паузами");
        SpeechText.For("Ну, мотив 2 — это оно!", [], null, Board, Hints, Tags).Should().Be("Ну, мотив — клетка, это оно!");
    }

    [Fact]
    public void SavvatysNamedChecksAreSpokenAndPointedToOncePerMention()
    {
        var state = new GameState { Board = [
            new() { Category = Category.Secret, Cards = ["scope"] },
            new() { Category = Category.Motive, Cards = ["bottle", "coconut"] }
        ] };
        var tags = CardTags.Empty.WithNames("""
            {"tank":["акваланг"],"scope":["перископ"],"bottle":["бутылка с письмом","бутылка"],"coconut":["кокос"]}
            """);
        const string line = "Отправлял вот эту — исчезла. Проверял: тайна 1 — перископ, мотив 1 — бутылка с письмом, мотив 2 — кокос. " +
            "Помню, как однажды подглядывал в перископ.";
        string[] ids = ["tank", "scope", "bottle", "coconut"];
        string[] notes = ["кидал эту", "проверял эту, исчезла:0", "проверял эту, исчезла:0", "проверял эту, исчезла:0"];
        var (visible, cues) = SpeechCues.Read(line, state, tags, new Dictionary<Guid, string>(), ids, notes);
        visible.Should().Be(line);
        SpeechText.For(visible, ids, notes, state.Board, [], tags, keepWhole: true).Should().Be(
            "Отправлял вот эту — акваланг, исчезла. Проверял: тайна — перископ, мотив — бутылка с письмом, мотив — кокос. " +
            "Помню, как однажды подглядывал в перископ.");
        cues.Select(c => c.Target).Should().Equal("tank", "scope", "bottle", "coconut", "scope");
        cues[1].Offset.Should().Be(line.IndexOf("тайна", StringComparison.Ordinal));
        cues[^1].Offset.Should().Be(line.LastIndexOf("перископ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Мотив 2 — «Птичья клетка».", "Мотив — «Птичья клетка».")]
    [InlineData("Подсказка р.2 №1: колокол.", "подсказка второго раунда: колокол.")]
    [InlineData("Зацепка — кошка.", "Зацепка — кошка.")]
    [InlineData("Кидал вот эту кошку.", "Кидал вот эту кошку.")]
    [InlineData("Мотив 2 — роза, а потом клетка.", "Мотив — клетка, роза, а потом клетка.")]
    [InlineData("Место 1 — кошачья лапа.", "Место — кошка, кошачья лапа.")]
    public void OnlyAnAdjacentMatchingNameReplacesAutomaticNaming(string line, string expected) =>
        SpeechText.For(line, ["cat"], ["кидал эту"], Board, Hints, Tags).Should().Be(expected);

    [Fact]
    public void LongText_IsCutAtSentence_AndChunkedUnder250()
    {
        var sentence = string.Join(" ", Enumerable.Repeat("слово", 30)) + ". ";
        var cut = SpeechText.Cut(string.Concat(Enumerable.Repeat(sentence, 6)));
        cut.Length.Should().BeLessThanOrEqualTo(SpeechText.MaxLength);
        cut.Should().EndWith(".");
        var chunks = SpeechText.Chunks(cut);
        chunks.Should().OnlyContain(c => c.Length <= 240);
        string.Join(" ", chunks).Should().Be(cut);
        SpeechText.Chunks(new string('а', 500)).Should().OnlyContain(c => c.Length <= 240);
    }

    [Fact]
    public void Mp3Duration_CountsFrames_AndSkipsId3()
    {
        Mp3.DurationMs(Frames(10)).Should().Be(261);
        var id3 = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 20 }.Concat(new byte[20]).Concat(Frames(10)).ToArray();
        Mp3.DurationMs(id3).Should().Be(261);
        Mp3.DurationMs([1, 2, 3, 4, 5]).Should().Be(0);
    }

    [Fact]
    public void ReadAudio_JoinsChunks_FromLinesOrConcatenatedObjects()
    {
        var a = Convert.ToBase64String([1, 2]);
        var b = Convert.ToBase64String([3]);
        var lines = Encoding.UTF8.GetBytes($"{{\"result\":{{\"audioChunk\":{{\"data\":\"{a}\"}},\"textChunk\":{{\"text\":\"{{ }}\"}}}}}}\n{{\"result\":{{\"audioChunk\":{{\"data\":\"{b}\"}}}}}}\n");
        SpeechKit.ReadAudio(lines).Should().Equal(1, 2, 3);
        var glued = Encoding.UTF8.GetBytes($"{{\"result\":{{\"audioChunk\":{{\"data\":\"{a}\"}}}}}}{{\"result\":{{\"audioChunk\":{{\"data\":\"{b}\"}}}}}}");
        SpeechKit.ReadAudio(glued).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Synthesize_SendsApiKeyAndVoice_CachesAndRespectsDailyLimit()
    {
        var handler = new FakeSpeechKit();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Speech:ApiKey"] = "secret", ["Speech:DailyCharLimit"] = "30",
        }).Build();
        var speech = new SpeechKit(config, NullLogger<SpeechKit>.Instance, TimeProvider.System, handler);
        speech.Enabled.Should().BeTrue();

        var audio = await speech.SynthesizeAsync("Мотив — клетка.", "kirill", "strict", CancellationToken.None);
        audio!.DurationMs.Should().Be(261);
        handler.Requests.Should().ContainSingle();
        handler.Authorization.Should().Be("Api-Key secret");
        handler.Bodies[0].Should().Contain("\"voice\":\"kirill\"").And.Contain("\"role\":\"strict\"").And.Contain("MP3");

        (await speech.SynthesizeAsync("Мотив — клетка.", "kirill", "strict", CancellationToken.None)).Should().BeSameAs(audio);
        handler.Requests.Should().ContainSingle("одинаковая реплика тем же голосом — из кэша");

        (await speech.SynthesizeAsync("Очень длинная реплика сверх лимита.", "julia", null, CancellationToken.None)).Should().BeNull();
        handler.Requests.Should().ContainSingle("сверх дневного лимита SpeechKit не вызывается");

        handler.Fail = true;
        (await speech.SynthesizeAsync("Ошибка.", "julia", null, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task LongText_IsSynthesizedWhole_InOneRequest()
    {
        var handler = new FakeSpeechKit();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Speech:ApiKey"] = "secret" }).Build();
        var speech = new SpeechKit(config, NullLogger<SpeechKit>.Instance, TimeProvider.System, handler);
        var text = string.Join(" ", Enumerable.Repeat("Думаю, мотив — клетка, и вот почему.", 12));
        (await speech.SynthesizeAsync(text, "kirill", null, CancellationToken.None)).Should().NotBeNull();
        handler.Requests.Should().ContainSingle("одна интонация на всю фразу, без стыков");
        handler.Bodies[0].Should().Contain("\"unsafeMode\":true");
        (await speech.SynthesizeAsync("Коротко.", "kirill", null, CancellationToken.None)).Should().NotBeNull();
        handler.Bodies[1].Should().NotContain("unsafeMode");
        (await speech.SynthesizeAsync("Быстро.", "kirill", null, CancellationToken.None, speed: 1.08)).Should().NotBeNull();
        handler.Bodies[2].Should().Contain("\"speed\":1.08");
    }

    [Fact]
    public async Task WithoutKey_SpeechIsOff()
    {
        var speech = new SpeechKit(new ConfigurationBuilder().Build(), NullLogger<SpeechKit>.Instance, TimeProvider.System, new FakeSpeechKit());
        speech.Enabled.Should().BeFalse();
        (await speech.SynthesizeAsync("Привет.", "kirill", null, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task SummonedKeepTheirActorRoleAndPaceAcrossRoundsAndVoiceSamples()
    {
        var handler = new FakeSpeechKit();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Speech:ApiKey"] = "test" }).Build();
        var speech = new SpeechKit(config, NullLogger<SpeechKit>.Instance, TimeProvider.System, handler);
        SummonedBot.All.Select(b => b.Voice).Should().OnlyHaveUniqueItems();
        foreach (var bot in SummonedBot.All)
        {
            BotVoices.Find(bot.Voice)!.Roles.Should().Contain(bot.VoiceRole);
            var expectedPace = SpeechProsody.SpeedOf(SpokenStyle.MannerOf(bot.Id));
            var longTurn = string.Concat(Enumerable.Repeat("Здорово! Ещё одно письмо подтверждает мою версию. ", 8)).Trim();
            foreach (var (line, mood, inGame) in new[] {
                ("Сверю карты.", SpeechMood.Calm, true), ("Я подозреваю убийцу.", SpeechMood.Suspicious, true),
                (longTurn, SpeechMood.Excited, true), ("Проба голоса.", SpeechMood.Calm, false) })
            {
                var clip = await speech.SynthesizeBotAsync(bot.Id, null, null, line, [], default, mood,
                    fitToTurn: inGame, keepWhole: line == longTurn);
                clip!.Spoken.Should().Be(line);
                using var body = JsonDocument.Parse(handler.Bodies[^1]);
                var hints = body.RootElement.GetProperty("hints").EnumerateArray().SelectMany(h => h.EnumerateObject())
                    .ToDictionary(p => p.Name, p => p.Value);
                hints["voice"].GetString().Should().Be(bot.Voice);
                hints["role"].GetString().Should().Be(bot.VoiceRole);
                (hints.TryGetValue("speed", out var speed) ? speed.GetDouble() : 1).Should().Be(expectedPace);
            }
        }
        await speech.SynthesizeBotAsync(Guid.Empty, "kirill", "neutral", "Подозреваю голосовавшего первым.", [], default);
        handler.Bodies[^1].Should().Contain("\"voice\":\"kirill\"").And.Contain("\"role\":\"strict\"");
    }

    [Fact]
    public void BotVoice_ChosenOrStableByBot()
    {
        var bot = Guid.NewGuid();
        BotVoices.For(bot, "kirill", "strict").Should().Be(("kirill", "strict"));
        BotVoices.For(bot, "kirill", "evil").Should().Be(("kirill", "neutral"), "нет такого амплуа — основное");
        BotVoices.For(bot, "", "").Should().Be(BotVoices.For(bot, null, null), "без выбора — постоянный голос");
        BotVoices.Find(BotVoices.For(bot, null, null).Voice).Should().NotBeNull();
    }

    internal static byte[] Frames(int count)
    {
        var frame = new byte[417];
        frame[0] = 0xff; frame[1] = 0xfb; frame[2] = 0x90; frame[3] = 0x00;
        return Enumerable.Range(0, count).SelectMany(_ => frame).ToArray();
    }

    internal sealed class FakeSpeechKit : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public string? Authorization;
        public bool Fail;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            Authorization = request.Headers.Authorization?.ToString();
            if (Fail) return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"error\":\"bad key\"}") };
            var data = Convert.ToBase64String(Frames(10));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"result\":{{\"audioChunk\":{{\"data\":\"{data}\"}}}}}}\n"),
            };
        }
    }
}
