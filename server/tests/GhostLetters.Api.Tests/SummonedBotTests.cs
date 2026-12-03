using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    private sealed class Model : HttpMessageHandler
    {
        public readonly ConcurrentQueue<JsonElement> Contexts = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var messages = body.GetProperty("messages");
            var context = JsonSerializer.Deserialize<JsonElement>(messages[1].Str("content"));
            Contexts.Enqueue(context);
            var prompt = messages.EnumerateArray().Last().Str("content");
            var bot = context.GetProperty("session").Id("bot");
            var answer = prompt.Contains("Варианты:")
                ? JsonSerializer.Serialize(new { choice = 1, memory = $"Личная запись {bot}" })
                : "Помню этот стол. " + JsonSerializer.Deserialize<JsonElement>(prompt[prompt.IndexOf('{')..]).Str("draft");
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } }) };
        }
    }

    [Fact]
    public async Task AdminInvitesCharacters_AndTheirSessionsSurviveTwoGamesWithoutSharingPrivateMemory()
    {
        var model = new Model();
        await using var factory = new DbApiFactory(postgres, b => b.ConfigureServices(services =>
            services.AddSingleton(sp => new SpeechWriter(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Speech:LlmApiKey"] = "test", ["Speech:FolderId"] = "test" }).Build(),
                sp.GetRequiredService<ILogger<SpeechWriter>>(), sp.GetRequiredService<TimeProvider>(), model))));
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
        await guest.PostAsync($"/api/v1/lobbies/{guestLobby.Id("id")}/bots?botId={lida}", null, HttpStatusCode.Forbidden);
        var random = await guest.PostAsync($"/api/v1/lobbies/{guestLobby.Id("id")}/bots", null);
        random.GetProperty("members").EnumerateArray().Should().NotContain(m => SummonedBot.Find(m.Id("userId")) != null);

        var lobby = await admin.PostAsync("/api/v1/lobbies", new { settings = new LobbySettings { Rounds = 1, GhostUserId = admin.Id } });
        var lobbyId = lobby.Id("id");
        foreach (var id in new[] { lida, mircalla })
            await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/bots?botId={id}", null);
        await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/bots", null);
        Guid? previous = null;
        for (var n = 0; n < 2; n++)
        {
            var gameId = (await admin.PostAsync($"/api/v1/lobbies/{lobbyId}/start", null)).Id("gameId");
            var game = GameHarness.Existing(factory, [admin], lobbyId, lobby.Str("code"), gameId);
            var driver = new GameDriver(game);
            for (var i = 0; i < 400 && (await game.StateAsync()).Status == "active"; i++)
            {
                factory.Time.Advance(TimeSpan.FromMinutes(3));
                if (await factory.WithServiceAsync<BotService, int>(s => s.TickAsync(default)) == 0 && !await driver.StepAsync())
                    await game.ExpireAsync();
            }
            (await game.StateAsync()).Status.Should().Be("finished");
            foreach (var bot in new[] { lida, mircalla })
            {
                var journal = await factory.WithDbAsync(db => db.GamePlayers.AsNoTracking().Where(p => p.GameId == gameId && p.UserId == bot)
                    .Select(p => p.AiMemory).SingleAsync());
                journal.Should().Be($"Личная запись {bot}");
                var turns = model.Contexts.Where(c => c.GetProperty("session").Id("bot") == bot &&
                    c.GetProperty("session").Id("game") == gameId).ToList();
                turns.Should().Contain(c => c.GetProperty("journal").GetString() == journal);
                var publicTurns = turns.Where(c => c.GetProperty("view").GetProperty("me").ValueKind == JsonValueKind.Null).ToList();
                publicTurns.Should().NotBeEmpty();
                publicTurns.Should().OnlyContain(c => c.GetProperty("journal").ValueKind == JsonValueKind.Null);
                if (previous is { } past)
                {
                    foreach (var c in turns)
                        c.GetProperty("memory").EnumerateArray().Single(m => m.Id("game") == past)
                            .Str("recollection").Should().Be(journal);
                }
            }
            previous = gameId;
        }
    }
}
