using GhostLetters.Infrastructure.Speech;

namespace GhostLetters.Api.Tests;

public sealed class SpeechProsodyTests
{
    [Fact]
    public void LexicalStressKeepsCaseAndLogicalEmphasis()
    {
        SpeechProsody.Stress("**Стетоскоп** и улику. Замок?").Should().Be("**Стетоск+оп** и ул+ику. Замок?");
    }

    [Fact]
    public void SpeechCuesResolvePointingWithoutDisplayingCodes()
    {
        var player = Guid.NewGuid();
        var state = new GhostLetters.Domain.Game.GameState {
            Board = [new() { Category = GhostLetters.Domain.Game.Category.Motive, Cards = ["card"] }],
            Players = [new() { Id = player, Seat = 2 }] };
        var (line, cues) = SpeechCues.Read("Беру эту{мотив 1}. Савватия{игрок 3} подозреваю.", state,
            GhostLetters.Infrastructure.Games.CardTags.Empty, new Dictionary<Guid,string>(), [], []);
        line.Should().Be("Беру эту. Савватия подозреваю.");
        cues.Select(c => (c.Offset,c.Target)).Should().Equal((5,"card"),(10,player.ToString()));
    }

    [Fact]
    public void CardName_GetsLogicalStress_OncePerSentence()
    {
        SpeechProsody.Mark("Думаю, мотив — птичья клетка. А место — кошка, и кошка точно.", ["птичья клетка", "кошка"])
            .Should().Be("Думаю, мотив — птичья **клетка**. А место — **кошка**, и кошка точно.");
        SpeechProsody.Mark("Без карт.", ["клетка"]).Should().Be("Без карт.");
    }

    [Fact]
    public void Mood_PicksRole_WhenTheVoiceCan()
    {
        SpeechProsody.MoodOf("Подозреваю, что Аня из чёрных.").Should().Be(SpeechProsody.Mood.Stern);
        SpeechProsody.MoodOf("Ура, получилось!").Should().Be(SpeechProsody.Mood.Warm);
        SpeechProsody.MoodOf("Думаю, мотив 2.").Should().Be(SpeechProsody.Mood.Calm);
        SpeechProsody.RoleFor("kirill", "neutral", SpeechProsody.Mood.Stern).Should().Be("strict");
        SpeechProsody.RoleFor("lera", "neutral", SpeechProsody.Mood.Warm).Should().Be("friendly");
        SpeechProsody.RoleFor("lera", "neutral", SpeechProsody.Mood.Stern).Should().Be("neutral", "строгого у голоса нет");
        SpeechProsody.RoleFor("jane", "evil", SpeechProsody.Mood.Warm).Should().Be("evil", "амплуа из кабинета — характер");
        SpeechProsody.SpeedOf(SpokenStyle.Manner.Lively).Should().BeGreaterThan(1);
        SpeechProsody.MoodOf(SpeechMood.Suspicious).Should().Be(SpeechProsody.Mood.Stern, "тон — по замыслу реплики, а не только по словам");
        SpeechProsody.MoodOf(SpeechMood.Excited).Should().Be(SpeechProsody.Mood.Warm);
        SpeechProsody.MoodOf(SpeechMood.Frustrated).Should().Be(SpeechProsody.Mood.Calm);
    }

    [Fact]
    public void Fit_KeepsBotVoiceUnderFifteenSeconds()
    {
        var shortLine = "Думаю, мотив — клетка.";
        SpeechProsody.Fit(shortLine, 1).Should().Be((shortLine, 1.0));

        var sentence = "Думаю, мотив — птичья клетка, потому что подсказка про перья и про небо. ";
        var longLine = string.Concat(Enumerable.Repeat(sentence, 6)).Trim();
        var (text, speed) = SpeechProsody.Fit(longLine, 1);
        speed.Should().BeInRange(1, 1.25);
        (text.Length / (SpeechProsody.CharsPerSecond * speed)).Should().BeLessThanOrEqualTo(SpeechProsody.MaxSeconds);
        text.Should().StartWith("Думаю, мотив");
        text.Should().EndWith(".");
    }
}
