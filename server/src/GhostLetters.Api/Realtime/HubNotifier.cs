using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Lobbies;
using Microsoft.AspNetCore.SignalR;

namespace GhostLetters.Api.Realtime;

/// <summary>Рассылка через SignalR: каждому игроку — его проекция и видимые ему события.</summary>
public sealed class HubNotifier(IHubContext<PlayHub> hub, Infrastructure.Voice.VoiceRooms voice, IConfiguration configuration) : IRealtimeNotifier
{
    public Task LobbyChangedAsync(LobbyDto lobby, CancellationToken ct) =>
        hub.Clients.Group(PlayHub.LobbyGroup(lobby.Id)).SendAsync("LobbyUpdated", lobby, ct);

    public Task GameStartedAsync(Guid lobbyId, Guid gameId, CancellationToken ct) =>
        hub.Clients.Group(PlayHub.LobbyGroup(lobbyId)).SendAsync("GameStarted", new { lobbyId, gameId }, ct);

    /// <summary>GameView — {view, deadline}: личная проекция и дедлайн текущей фазы.</summary>
    public async Task GameChangedAsync(GameState state, IReadOnlyList<GameEvent> events, DateTimeOffset? deadline, CancellationToken ct)
    {
        // Слово перешло — микрофоны в голосовом чате открываются и закрываются сервером.
        await voice.SyncAsync(state, ct);
        foreach (var player in state.Players)
        {
            var client = hub.Clients.User(player.Id.ToString());
            await client.SendAsync("GameView", new { view = GameProjection.For(state, player.Id), deadline }, ct);
            var visible = events.Where(e => e.OnlyFor is null || e.OnlyFor == player.Id).ToList();
            if (visible.Count > 0)
            {
                await client.SendAsync("GameEvents", new { gameId = state.Id, version = state.Version, events = visible }, ct);
            }
        }

        var table = hub.Clients.Group(PlayHub.TableGroup(state.Id));
        await table.SendAsync("GameView", new { view = GameProjection.For(state, null), deadline }, ct);
        await table.SendAsync("GameEvents",
            new { gameId = state.Id, version = state.Version, events = events.Where(e => e.OnlyFor is null).ToList() }, ct);
    }

    public async Task ChatAsync(ChatMessageDto message, IReadOnlyList<Guid> recipients, bool toTable, CancellationToken ct)
    {
        foreach (var group in recipients.GroupBy(id => Infrastructure.Bots.BotAdminService.IsAdmin(configuration, id)))
        {
            var visible = group.Key ? message : message with { BotTextSource = null };
            await hub.Clients.Users(group.Select(id => id.ToString()).ToList()).SendAsync("ChatMessage", visible, ct);
        }
        if (toTable)
        {
            await hub.Clients.Group(PlayHub.ObserverChatGroup(message.GameId, false))
                .SendAsync("ChatMessage", message with { BotTextSource = null }, ct);
            await hub.Clients.Group(PlayHub.ObserverChatGroup(message.GameId, true)).SendAsync("ChatMessage", message, ct);
        }
    }

    public async Task ReactionAsync(ReactionDto reaction, IReadOnlyList<Guid> recipients, CancellationToken ct)
    {
        await hub.Clients.Users(recipients.Select(r => r.ToString()).ToList()).SendAsync("Reaction", reaction, ct);
        await hub.Clients.Group(PlayHub.TableGroup(reaction.GameId)).SendAsync("Reaction", reaction, ct);
    }
}
