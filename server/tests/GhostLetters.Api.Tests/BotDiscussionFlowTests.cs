using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace GhostLetters.Api.Tests;

[Collection(DbCollection.Name)]
public sealed class BotDiscussionFlowTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly DbApiFactory _factory = new(postgres);
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task RadioBotLetsRaisedHandSpeakBeforeContinuing()
    {
        var game = await GameHarness.StartAsync(_factory, 5, new LobbySettings { Rounds = 2, Discussion = DiscussionMode.Radio });
        await new GameDriver(game).RunUntilAsync(p => p == "Discussion");
        var view = await game.Host.ViewAsync(game.GameId);
        var holder = view.GetProperty("currentSpeaker").GetGuid();
        var people = view.GetProperty("players").EnumerateArray().Where(p => !p.GetProperty("isGhost").GetBoolean())
            .Select(p => p.GetProperty("id").GetGuid()).ToList();
        var guest = game.Players.First(p => p.Id != holder && people.Contains(p.Id));
        await _factory.WithDbAsync(db => db.Users.Where(u => u.Id == holder).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsBot, true)));
        try
        {
            Task<int> Tick() => _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(CancellationToken.None));
            await guest.CommandAsync(game.GameId, "RaiseHand", new { raised = true });
            await Tick();
            (await guest.ViewAsync(game.GameId)).GetProperty("floorGrantedTo").GetGuid().Should().Be(guest.Id);
            _factory.Time.Advance(TimeSpan.FromSeconds(12));
            await Tick();
            (await guest.ViewAsync(game.GameId)).GetProperty("currentSpeaker").GetGuid().Should().Be(holder);
            await guest.PostAsync($"/api/v1/games/{game.GameId}/chat", new { text = "Мне дали договорить" });
            await Tick();
            (await guest.ViewAsync(game.GameId)).GetProperty("floorGrantedTo").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        }
        finally
        {
            await _factory.WithDbAsync(db => db.Users.Where(u => u.Id == holder).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsBot, false)));
        }
    }

    [Fact]
    public async Task FinalRound_BotsExchangeQuestionsAndAnswers_AndThenStop()
    {
        var game = await GameHarness.StartAsync(_factory, 5, new LobbySettings { Rounds = 1, Discussion = DiscussionMode.FreeChat });
        await new GameDriver(game).RunUntilAsync(p => p == "Discussion");
        var state = await _factory.WithDbAsync(async db => GameStore.Read(await db.Games.AsNoTracking().SingleAsync(g => g.Id == game.GameId)));
        state.EffectiveDiscussion.Should().Be(DiscussionMode.FreeChat);
        var ids = state.Investigators.OrderBy(p => p.Seat).Take(2).Select(p => p.Id).ToList();
        try
        {
            await _factory.WithDbAsync(async db =>
            {
                await db.Users.Where(u => ids.Contains(u.Id)).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsBot, true));
                foreach (var id in ids) db.BotProfiles.Add(new BotProfile { UserId = id });
                return await db.SaveChangesAsync();
            });
            // Human-paced long explanations can take 45 seconds each; allow
            // both bots their bounded six turns rather than truncating speech.
            for (var i = 0; i < 60; i++)
            {
                _factory.Time.Advance(TimeSpan.FromSeconds(15));
                await _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(CancellationToken.None));
            }
            var lines = await _factory.WithDbAsync(db => db.ChatMessages.AsNoTracking()
                .Where(m => m.GameId == game.GameId && m.Channel != ChatChannels.Table && m.AuthorId != null && ids.Contains(m.AuthorId.Value))
                .OrderBy(m => m.CreatedAt).ToListAsync());
            // Итоговая версия — построчно по рядам (вступления у ботов разные).
            lines.Should().Contain(m => m.Text!.Contains("\n• "));
            // Вопрос соседу о ряду и ответ на него (формулировки живые, разные).
            lines.Should().Contain(m => m.Text!.Contains("? ") && m.Text.Contains("в ряду «"));
            lines.Should().Contain(m => m.Text!.Contains(", отвечаю"));
            lines.GroupBy(m => m.AuthorId).Should().OnlyContain(g => g.Count() <= BotDiscussion.MaxMessages);
            lines.Should().OnlyContain(m => m.Channel == ChatChannels.Public && m.Text!.Length <= ChatService.MaxTextLength);
            var count = lines.Count;
            _factory.Time.Advance(TimeSpan.FromMinutes(3));
            await _factory.WithServiceAsync<BotService, int>(s => s.TickAsync(CancellationToken.None));
            (await _factory.WithDbAsync(db => db.ChatMessages.CountAsync(m => m.GameId == game.GameId && m.Channel != ChatChannels.Table && m.AuthorId != null && ids.Contains(m.AuthorId.Value))))
                .Should().Be(count);
            (await game.StateAsync()).Phase.Should().Be("Discussion", "боты не завершают обсуждение без готовности людей");
        }
        finally
        {
            await _factory.WithDbAsync(async db =>
            {
                await db.BotProfiles.Where(b => ids.Contains(b.UserId)).ExecuteDeleteAsync();
                return await db.Users.Where(u => ids.Contains(u.Id)).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsBot, false));
            });
        }
    }
}
