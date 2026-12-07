using System.Net;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace GhostLetters.Api.Tests;

[Collection(DbCollection.Name)]
public sealed class BotTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly DbApiFactory _factory = new(postgres);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Host_AddsBots_OnlyHost_BotsAreReady()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Хост");
        var guest = await TestPlayer.LoginAsync(_factory, "Гость");
        var lobby = await host.PostAsync("/api/v1/lobbies", new { });
        var id = lobby.Id("id");
        await guest.PostAsync($"/api/v1/lobbies/{lobby.Str("code")}/join", new { });

        (await guest.PostAsync($"/api/v1/lobbies/{id}/bots", null, HttpStatusCode.Forbidden)).Code().Should().Be("FORBIDDEN");
        await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);
        var after = await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);

        var bots = after.GetProperty("members").EnumerateArray().Where(m => m.GetProperty("isBot").GetBoolean()).ToList();
        bots.Should().HaveCount(2);
        bots.Should().OnlyContain(b => b.GetProperty("isReady").GetBoolean());
        bots.Select(b => b.Str("nickname")).Should().OnlyHaveUniqueItems().And.OnlyContain(n => n.StartsWith("Бот"));
        after.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("seat").GetInt32()).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public async Task Bots_OneNameIsOnePlayer_AcrossLobbies()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Хост");
        for (var lobbyNo = 0; lobbyNo < 2; lobbyNo++)
        {
            var lobby = await host.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings() });
            await host.PostAsync($"/api/v1/lobbies/{lobby.Id("id")}/bots", null);
            await host.PostAsync($"/api/v1/lobbies/{lobby.Id("id")}/bots", null);
        }

        // Одно имя — один бот: во втором лобби те же боты, а не новые одноимённые игроки.
        var duplicates = await _factory.WithDbAsync(db => db.Users.Where(u => u.IsBot)
            .GroupBy(u => u.Nickname).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync());
        duplicates.Should().BeEmpty();
    }

    [Fact]
    public async Task SoloGame_CanBeClosed_ByItsPlayer_NotByStranger()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Хост");
        var stranger = await TestPlayer.LoginAsync(_factory, "Чужой");
        var lobby = await host.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { Rounds = 1 } });
        var id = lobby.Id("id");
        for (var i = 0; i < 3; i++) await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);
        var gameId = (await host.PostAsync($"/api/v1/lobbies/{id}/start", null)).Id("gameId");

        var mine = await host.GetAsync("/api/v1/me/games?status=active");
        mine.EnumerateArray().Single(g => g.Id("gameId") == gameId).GetProperty("canClose").GetBoolean().Should().BeTrue();
        await stranger.PostAsync($"/api/v1/games/{gameId}/close", null, HttpStatusCode.Forbidden);
        await host.PostAsync($"/api/v1/games/{gameId}/close", null, HttpStatusCode.NoContent);

        var status = await _factory.WithDbAsync(db => db.Games.AsNoTracking().Where(g => g.Id == gameId).Select(g => g.Status).SingleAsync());
        status.Should().Be(GameStatuses.Abandoned);
        (await host.GetAsync("/api/v1/me/games?status=finished")).EnumerateArray().Should().NotContain(g => g.Id("gameId") == gameId);
        (await host.GetAsync("/api/v1/me/games?status=active")).EnumerateArray().Should().NotContain(g => g.Id("gameId") == gameId);
        (await host.PostAsync($"/api/v1/games/{gameId}/commands", new { type = "AckRole", payload = new { } }, HttpStatusCode.Conflict))
            .Code().Should().Be("GAME_IN_PROGRESS");
    }

    [Fact]
    public async Task FiveSeats_BotKillerTakesTimeToReadTheBoard()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Призрак");
        var lobby = await host.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { GhostUserId = host.Id } });
        var id = lobby.Id("id");
        for (var i = 0; i < 4; i++) await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);
        var gameId = (await host.PostAsync($"/api/v1/lobbies/{id}/start", null)).Id("gameId");
        var game = GameHarness.Existing(_factory, [host], id, lobby.Str("code"), gameId);
        Task<int> Tick() => _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(default));
        await host.CommandAsync(gameId, "AckRole", new { });
        for (var i = 0; i < 5 && (await game.StateAsync()).Phase == "RoleReveal"; i++) await Tick();
        (await game.StateAsync()).Phase.Should().Be("Night");

        await Tick();
        _factory.Time.Advance(TimeSpan.FromSeconds(24));
        await Tick();
        (await game.StateAsync()).Phase.Should().Be("Night");
        _factory.Time.Advance(TimeSpan.FromSeconds(22));
        await Tick();
        (await game.StateAsync()).Phase.Should().NotBe("Night");
    }

    [Fact]
    public async Task OneHumanAndBots_PlayWholeGame()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Хост");
        var lobby = await host.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { Rounds = 1 } });
        var id = lobby.Id("id");
        for (var i = 0; i < 6; i++)
        {
            await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);
        }

        var gameId = (await host.PostAsync($"/api/v1/lobbies/{id}/start", null)).Id("gameId");
        var game = GameHarness.Existing(_factory, [host], id, lobby.Str("code"), gameId);
        var driver = new GameDriver(game);
        var botMoves = 0;
        var deadlines = new HashSet<DateTimeOffset?>();
        var awardDeadlines = new HashSet<DateTimeOffset?>();

        for (var i = 0; i < 2000 && (await game.StateAsync()).Status == "active"; i++)
        {
            var row = await _factory.WithDbAsync(db => db.Games.AsNoTracking().Where(g => g.Id == gameId).Select(g => new { g.Phase, g.PhaseDeadline }).SingleAsync());
            (row.Phase is "AwardNomination" or "AwardVoting" ? awardDeadlines : deadlines).Add(row.PhaseDeadline);
            var moved = await _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(CancellationToken.None));
            botMoves += moved;
            if (moved == 0 && !await driver.StepAsync())
            {
                // Ни боты, ни человек не ходят — значит ждём таймер (например, ход Призрака-человека уже сделан).
                await game.ExpireAsync();
            }
        }

        (await game.StateAsync()).Status.Should().Be("finished");
        deadlines.Should().Equal(new DateTimeOffset?[] { null }, "один человек с ботами — без таймеров, боты ждут");
        awardDeadlines.Where(d => d is not null).Should().NotBeEmpty("ачивки не ждут человека бесконечно");
        var reopened = await host.GetAsync($"/api/v1/lobbies/{lobby.Str("code")}");
        reopened.GetProperty("members").EnumerateArray().Where(m => m.GetProperty("isBot").GetBoolean())
            .Should().OnlyContain(m => m.GetProperty("isReady").GetBoolean(), "боты готовы к реваншу");
        botMoves.Should().BeGreaterThan(30);

        // Рейтинговая партия с ботами меняет рейтинг всем, ботам тоже; статистика человека учтена.
        var history = await _factory.WithDbAsync(db => db.RatingHistoryRecords.AsNoTracking().Where(h => h.GameId == gameId).ToListAsync());
        history.Should().NotBeEmpty();
        history.Should().Contain(h => h.UserId == host.Id);
        var profile = await host.GetAsync($"/api/v1/users/{host.Id}/profile");
        profile.GetProperty("stats").GetProperty("games").GetInt32().Should().Be(1);

        var board = await host.GetAsync("/api/v1/leaderboard?limit=100");
        board.EnumerateArray().Select(r => r.GetProperty("user").Str("nickname")).Should().NotContain(n => n.StartsWith("Бот"));

        // Галочка «показать ботов»: боты в таблице, с пометкой.
        var withBots = await host.GetAsync("/api/v1/leaderboard?limit=100&bots=true");
        withBots.EnumerateArray().Where(r => r.GetProperty("isBot").GetBoolean())
            .Select(r => r.GetProperty("user").Str("nickname")).Should().NotBeEmpty().And.OnlyContain(n => n.StartsWith("Бот"));
    }

    [Fact]
    public async Task Bots_ThinkAloud_AtEvidenceBoard_AndHumansCannotWriteThoughts()
    {
        var host = await TestPlayer.LoginAsync(_factory, "Хост");
        var lobby = await host.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { Rounds = 1 } });
        var id = lobby.Id("id");
        for (var i = 0; i < 4; i++)
        {
            await host.PostAsync($"/api/v1/lobbies/{id}/bots", null);
        }

        var gameId = (await host.PostAsync($"/api/v1/lobbies/{id}/start", null)).Id("gameId");
        var game = GameHarness.Existing(_factory, [host], id, lobby.Str("code"), gameId);
        var driver = new GameDriver(game);
        for (var i = 0; i < 3000 && (await game.StateAsync()).Status == "active"; i++)
        {
            var moved = await _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(CancellationToken.None));
            if (moved == 0 && !await driver.StepAsync()) await game.ExpireAsync(TimeSpan.FromSeconds(30));
        }

        (await game.StateAsync()).Status.Should().Be("finished");
        var thoughts = await _factory.WithDbAsync(db => db.ChatMessages.AsNoTracking()
            .Where(m => m.GameId == gameId && m.Channel == ChatChannels.Table).ToListAsync());
        thoughts.Should().NotBeEmpty("боты думают вслух у доски");
        thoughts.Should().OnlyContain(m => m.Text != null && m.Text.Length <= ChatService.MaxThoughtLength);
        var bots = await _factory.WithDbAsync(db => db.Users.Where(u => u.IsBot).Select(u => u.Id).ToListAsync());
        thoughts.Should().OnlyContain(m => m.AuthorId != null && bots.Contains(m.AuthorId.Value));

        var table = (await host.ViewAsync(gameId)).GetProperty("table");
        table.GetProperty("pins").EnumerateArray().Should().NotBeEmpty("боты закрепляют версии булавками");

        var history = await host.GetAsync($"/api/v1/games/{gameId}/chat?channel=table");
        history.EnumerateArray().Should().NotBeEmpty("ход мысли виден людям за столом");
        (await host.PostAsync($"/api/v1/games/{gameId}/chat", new { channel = "table", text = "я тоже думаю" }, HttpStatusCode.BadRequest))
            .Code().Should().Be("VALIDATION");
    }

    [Fact]
    public void BotPlayer_PicksValidMovesForEveryPhase()
    {
        var ids = Enumerable.Range(1, 8).Select(_ => Guid.NewGuid()).ToList();
        var deck = Enumerable.Range(1, 300).Select(i => $"orig_{i:0000}").ToList();
        var state = Domain.Game.GameEngine.Create(Guid.NewGuid(), ids,
            new Domain.Game.GameSettings { Rounds = 1, Roles = new Domain.Roles.RoleOptions(UseBlackmailer: true) }, deck, 11);
        var rng = new Random(5);

        for (var i = 0; i < 2000 && state.Phase != Domain.Game.Phase.Finished; i++)
        {
            var moved = false;
            foreach (var p in state.Players)
            {
                var command = BotPlayer.Decide(Domain.Game.GameProjection.For(state, p.Id), rng);
                if (command is null)
                {
                    continue;
                }

                try
                {
                    Domain.Game.GameEngine.Execute(state, p.Id, command);
                }
                catch (Domain.Game.GameRuleException) when (command is Domain.Game.HuntPick hunt)
                {
                    Domain.Game.GameEngine.Execute(state, p.Id, hunt with { Guess = Domain.Roles.Role.Expert });
                }

                moved = true;
                break;
            }

            moved.Should().BeTrue($"в фазе {state.Phase} кто-то из ботов должен ходить");
        }

        state.Phase.Should().Be(Domain.Game.Phase.Finished);
    }
}
