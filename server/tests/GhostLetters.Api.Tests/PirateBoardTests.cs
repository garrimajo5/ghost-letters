using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Games;
using Xunit.Abstractions;

namespace GhostLetters.Api.Tests;

public sealed class PirateBoardTests(ITestOutputHelper output)
{
    [Fact]
    public void PublishedCluesSupportTheFlagAndCorsetAcrossTheRecordedBoard()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "client", "assets", "cards"))) root = root.Parent;
        var cards = Path.Combine(root!.FullName, "client", "assets", "cards");
        string Read(string name) => File.ReadAllText(Path.Combine(cards, name + ".json"));
        var tags = CardTags.Parse(Read("tags")).WithDetails(Read("details")).WithAssociations(Read("associations")).WithReviewedWeights(Read("weights"));
        LabRow[] board = [
            new("Motive", ["orig_0433","orig_0535","orig_0410","orig_0654","orig_0164"]),
            new("Place", ["orig_0439","orig_0233","orig_0033","orig_0710","orig_0523"]),
            new("Method", ["zhizha_0112","orig_0482","zhizha_0028","orig_0176","zhizha_0061"]),
            new("Secret", ["orig_0109","zhizha_0122","orig_0466","orig_0537","orig_0256"])
        ];
        LabHint[] hints = [new(0,["zhizha_0023"]),new(1,["orig_0201"]),new(2,["orig_0373","orig_0151"]),
            new(3,["zhizha_0185","orig_0626","orig_0032"])];
        var result = BotLabService.Think(new(board, hints, Rounds:3), tags);
        foreach (var b in result.Bots)
            output.WriteLine($"{b.Bot}: {string.Join(",", b.Rows.Select(r=>r.Vote + 1))}; flag={b.Rows[0].Cards[2].Belief:F3} corset={b.Rows[1].Cards[4].Belief:F3}");
        result.Bots.Should().HaveCount(6);
        result.Bots.Should().OnlyContain(b => b.Rows[0].Vote == 2 && b.Rows[1].Vote == 4);

        const string spyglass = "orig_0201", flag = "orig_0410", glass = "orig_0654", corset = "orig_0523", cane = "orig_0032";
        double Link(string a, string b) => tags.Similarity(a, b, (.8, .15, .05), .25);
        Link(spyglass, glass).Should().BeGreaterThan(Link(spyglass, flag));
        Link(cane, flag).Should().BeGreaterThan(Link("orig_0373", flag));
        Link("orig_0373", flag).Should().BePositive();
        Link(cane, corset).Should().BePositive();
        Link("orig_0151", corset).Should().BePositive();

        var me = new MeView(Guid.Empty, Role.Detective, [], []);
        var view = new PlayerView(Guid.Empty, 1, Phase.Discussion, 3, 3, DiscussionMode.FreeChat,
            board.Select(r => new BoardRowView(Enum.Parse<Category>(r.Category), r.Cards)).ToList(),
            hints.Select(h => new HintGroupView(h.Round, h.Cards)).ToList(), 1,
            [new(me.Id, 0, false, Role.Detective, false, 0)], me, null, 0, null, null, null, null, [], [], null);
        var before = BotPlayer.Journal(view, tags)!.Truth;
        var after = BotPlayer.Journal(view with { Me = me with { Letters = [new(1, "orig_0261", false)] } }, tags)!.Truth;
        (after[glass] / after[flag]).Should().BeLessThan(before[glass] / before[flag],
            "the author's missing binoculars weigh against the optical reading");
    }
}
