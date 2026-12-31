using System.Collections.Concurrent;
using System.Text.Json;
using GhostLetters.Application;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Lobbies;
using GhostLetters.Infrastructure.Persistence;
using GhostLetters.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Games;

public sealed record CommandRequest(string Type, JsonElement? Payload, int? ExpectedVersion, string? ClientCommandId);

public sealed record CommandResult(int Version, bool Duplicate);

/// <summary>Игрок партии для подписей: ник и цвет заглушки-аватара.</summary>
public sealed record RosterEntry(Guid Id, string Nickname, string AvatarColor, int Seat, Guid? AvatarId = null, bool IsBot = false);

/// <summary>Полный снимок для экрана партии: проекция, дедлайн фазы, состав и лобби.</summary>
public sealed record GameSnapshot(PlayerView View, DateTimeOffset? Deadline, IReadOnlyList<RosterEntry> Roster, Guid? LobbyId);

public sealed record GameEventDto(long Seq, int Version, string Type, Guid? Actor, string? Detail, DateTimeOffset At);

/// <summary>Игрок со своей проекцией либо наблюдатель (зритель или экран стола).</summary>
public sealed record Viewer(Guid UserId, bool IsObserver);

/// <summary>
/// Сервис партии: команды по очереди (блокировка на партию + версия в БД),
/// запись снимка и журнала, рассылка проекций, ходы по таймауту.
/// </summary>
public sealed class GameService(
    GhostLettersDbContext db,
    IRealtimeNotifier notifier,
    LobbyService lobbies,
    GameRecorder recorder,
    TimeProvider time,
    ILogger<GameService> logger,
    Bots.BotAdminService admins)
{
    public const int MaxClientCommandIdLength = 64;

    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Locks = new();

    public async Task<Viewer> RequireViewerAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        var game = await db.Games.AsNoTracking().Select(g => new { g.Id, g.LobbyId }).FirstOrDefaultAsync(g => g.Id == gameId, ct)
                   ?? throw AppException.NotFound("Партия не найдена.");
        if (await db.GamePlayers.AnyAsync(p => p.GameId == gameId && p.UserId == userId, ct))
        {
            return new Viewer(userId, IsObserver: false);
        }

        var observer = game.LobbyId is { } lobbyId && await db.LobbyMembers.AnyAsync(
            m => m.LobbyId == lobbyId && m.UserId == userId && (m.JoinMode == JoinModes.Table || m.JoinMode == JoinModes.Spectator), ct);
        return observer ? new Viewer(userId, IsObserver: true) : throw AppException.Forbidden("Вы не участвуете в этой партии.");
    }

    public async Task<PlayerView> GetViewAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        var viewer = await RequireViewerAsync(gameId, userId, ct);
        var game = await db.Games.AsNoTracking().FirstAsync(g => g.Id == gameId, ct);
        return StoredView(game, viewer.IsObserver ? null : userId);
    }

    public async Task<GameSnapshot> SnapshotAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        var viewer = await RequireViewerAsync(gameId, userId, ct);
        var game = await db.Games.AsNoTracking().FirstAsync(g => g.Id == gameId, ct);
        var roster = await (
                from p in db.GamePlayers.AsNoTracking()
                join u in db.Users.AsNoTracking() on p.UserId equals u.Id
                where p.GameId == gameId
                orderby p.Seat
                select new RosterEntry(u.Id, u.Nickname, u.AvatarColor, p.Seat, u.AvatarMediaId, u.IsBot))
            .ToListAsync(ct);
        return new GameSnapshot(StoredView(game, viewer.IsObserver ? null : userId), game.PhaseDeadline,
            roster, game.LobbyId);
    }

    private static PlayerView StoredView(Game game, Guid? userId)
    {
        var view = GameProjection.For(GameStore.Read(game), userId);
        // Older servers closed the game during awards without updating the saved phase.
        return game.Status == GameStatuses.Abandoned && view.Finale?.Result is not null
            ? view with { Phase = Phase.Finished, AllowedCommands = [] } : view;
    }

    public async Task<DateTimeOffset?> GetDeadlineAsync(Guid gameId, CancellationToken ct) =>
        await db.Games.Where(g => g.Id == gameId).Select(g => g.PhaseDeadline).FirstOrDefaultAsync(ct);

    /// <summary>Пропущенные события после seq, только те, что видны этому игроку.</summary>
    public async Task<IReadOnlyList<GameEventDto>> GetEventsAsync(Guid gameId, Guid userId, long after, CancellationToken ct)
    {
        var viewer = await RequireViewerAsync(gameId, userId, ct);
        var me = viewer.IsObserver ? (Guid?)null : userId;
        var rows = await db.GameEvents.AsNoTracking()
            .Where(e => e.GameId == gameId && e.Seq > after && (e.VisibleTo == null || e.VisibleTo == me))
            .OrderBy(e => e.Seq).Take(500).ToListAsync(ct);
        return rows.Select(e => new GameEventDto(
            e.Seq, e.Version, e.Type, PublicActor(e), GameJson.Deserialize<EventPayload>(e.Payload).Detail, e.CreatedAt)).ToList();
    }

    /// <summary>Команда игрока. Повтор с тем же clientCommandId возвращает прежнюю версию.</summary>
    /// <summary>
    /// Может ли игрок закрыть партию без доигрывания: админ — любую идущую; игрок — свою, где кроме него только боты.
    /// </summary>
    public async Task<bool> CanCloseAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        if (admins.IsAdmin(userId)) return true;
        var players = await (from p in db.GamePlayers.AsNoTracking()
                             join u in db.Users.AsNoTracking() on p.UserId equals u.Id
                             where p.GameId == gameId
                             select new { p.UserId, u.IsBot }).ToListAsync(ct);
        return players.Any(p => p.UserId == userId) && players.All(p => p.UserId == userId || p.IsBot);
    }

    /// <summary>Закрыть зависшую партию: она уходит из «Моих партий», боты перестают ходить, рейтинг не меняется.</summary>
    public async Task CloseAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        if (!await CanCloseAsync(gameId, userId, ct))
            throw AppException.Forbidden("Закрыть без доигрывания можно только свою партию с ботами (или админу — любую).");
        await WithGameAsync<bool>(gameId, ct, async (game, state) =>
        {
            if (game.Status is not (GameStatuses.Active or GameStatuses.Paused))
                throw AppException.Conflict(AppException.Codes.GameInProgress, "Партия уже закончена.");
            if (state.Result is not null)
                return (true, new Applied(GameEngine.CloseAwards(state), userId, null, "AwardsClosed"));

            game.Status = GameStatuses.Abandoned;
            game.FinishedAt = time.GetUtcNow();
            game.PhaseDeadline = null;
            // Лобби снова открыто: можно собрать новую партию тем же столом.
            var lobby = game.LobbyId is { } lobbyId ? await db.Lobbies.FirstOrDefaultAsync(l => l.Id == lobbyId, ct) : null;
            if (lobby is not null && lobby.CurrentGameId == gameId && lobby.Status == LobbyStatuses.InGame) lobby.Status = LobbyStatuses.Open;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Партия {Game} закрыта без доигрывания ({User})", gameId, userId);
            return (true, null);
        });
    }

    public async Task<CommandResult> ExecuteAsync(Guid gameId, Guid userId, CommandRequest request, CancellationToken ct,
        string? botMemory = null, BotRoleSnapshot? botRoles = null)
    {
        var clientId = string.IsNullOrWhiteSpace(request.ClientCommandId) ? null : request.ClientCommandId.Trim();
        if (clientId is { Length: > MaxClientCommandIdLength })
        {
            throw AppException.Validation($"clientCommandId — до {MaxClientCommandIdLength} символов.");
        }

        var command = GameJson.ParseCommand(request.Type, request.Payload);
        var viewer = await RequireViewerAsync(gameId, userId, ct);
        if (viewer.IsObserver)
        {
            throw AppException.Forbidden("Зритель не делает ходов.");
        }

        return await WithGameAsync<CommandResult>(gameId, ct, async (game, state) =>
        {
            if (game.Status == GameStatuses.Abandoned)
                throw AppException.Conflict(AppException.Codes.GameInProgress, "Партия закрыта.");
            if (clientId is not null)
            {
                var done = await db.GameEvents.AsNoTracking()
                    .Where(e => e.GameId == gameId && e.ActorUserId == userId && e.ClientCommandId == clientId)
                    .Select(e => (int?)e.Version).FirstOrDefaultAsync(ct);
                if (done is { } doneVersion)
                {
                    return (new CommandResult(doneVersion, Duplicate: true), (Applied?)null);
                }
            }

            if (request.ExpectedVersion is { } expected && expected != state.Version)
            {
                throw AppException.Conflict(AppException.Codes.VersionConflict,
                    $"Состояние изменилось: версия {state.Version}, а не {expected}. Обновите вид.");
            }

            if (command is HurryDiscussion) await RequireHumansReadyAsync(state, ct);
            var events = GameEngine.Execute(state, userId, command);
            if (botRoles is not null) state.RoleSnapshots.Add(botRoles);
            if (botMemory is not null)
            {
                var seat = await db.GamePlayers.SingleAsync(p => p.GameId == gameId && p.UserId == userId, ct);
                seat.AiMemory = botMemory;
                seat.AiMemoryVersion = state.Version;
            }
            return (new CommandResult(state.Version, Duplicate: false),
                new Applied(events, userId, clientId, $"Command:{command.GetType().Name}"));
        });
    }

    /// <summary>
    /// Призрак торопит обсуждение, только когда все люди-игроки (кроме него) готовы — нажали «Готов»;
    /// боты не в счёт: они договорят за пару реплик. В рации «готов» не бывает — там можно, только если людей нет.
    /// </summary>
    private async Task RequireHumansReadyAsync(GameState state, CancellationToken ct)
    {
        var ids = state.Investigators.Select(p => p.Id).ToList();
        var bots = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.IsBot).Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        var waiting = ids.Where(id => !bots.Contains(id) && (state.EffectiveDiscussion == DiscussionMode.Radio || !state.Done.Contains(id))).ToList();
        if (waiting.Count > 0)
            throw AppException.Conflict(AppException.Codes.Conflict, "Не все игроки готовы: дождитесь, пока все люди нажмут «Готов».");
    }

    /// <summary>Хост меняет число раундов во время партии.</summary>
    public Task ChangeRoundsAsync(Guid gameId, int rounds, CancellationToken ct) =>
        WithGameAsync<bool>(gameId, ct, (game, state) =>
        {
            var events = GameEngine.ChangeRounds(state, rounds);
            return Task.FromResult((true, events.Count == 0 ? null : (Applied?)new Applied(events, null, null, "RoundsChanged")));
        });

    public Task ChangeDiscussionAsync(Guid gameId, DiscussionMode mode, CancellationToken ct) =>
        WithGameAsync<bool>(gameId, ct, (game, state) =>
        {
            var events = GameEngine.ChangeDiscussion(state, mode);
            return Task.FromResult((true, events.Count == 0 ? null : (Applied?)new Applied(events, null, null, "DiscussionChanged")));
        });

    /// <summary>Сделать ходы по таймауту во всех партиях, где время вышло. Возвращает, сколько партий сдвинулось.</summary>
    public async Task<int> TimeoutDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await db.Games.AsNoTracking()
            .Where(g => g.Status == GameStatuses.Active && g.PhaseDeadline != null && g.PhaseDeadline <= now)
            .OrderBy(g => g.PhaseDeadline).Select(g => g.Id).Take(50).ToListAsync(ct);

        var moved = 0;
        foreach (var gameId in due)
        {
            try
            {
                var applied = await WithGameAsync<bool>(gameId, ct, (game, state) =>
                {
                    if (game.Status != GameStatuses.Active || game.PhaseDeadline is null || game.PhaseDeadline > time.GetUtcNow())
                    {
                        return Task.FromResult((false, (Applied?)null));
                    }

                    var events = GameEngine.Timeout(state);
                    return Task.FromResult((true, (Applied?)new Applied(events, null, null, "Timeout")));
                });
                moved += applied ? 1 : 0;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Таймаут партии {GameId} не применён", gameId);
            }
        }

        return moved;
    }

    /// <summary>Загрузить партию под блокировкой, применить действие, сохранить и разослать.</summary>
    private async Task<T> WithGameAsync<T>(Guid gameId, CancellationToken ct, Func<Game, GameState, Task<(T Result, Applied? Change)>> action)
    {
        var gate = Locks.GetOrAdd(gameId, _ => new SemaphoreSlim(1, 1));
        // Плейтест 08.11: ход игрока доходил ~20 с. Медленные ходы пишем в лог (Warning виден в проде),
        // отдельно — сколько ждали замок партии и сколько шла сама запись.
        var started = System.Diagnostics.Stopwatch.StartNew();
        await gate.WaitAsync(ct);
        var waited = started.Elapsed;
        try
        {
            return await WithGameLockedAsync(gameId, ct, action);
        }
        finally
        {
            gate.Release();
            if (started.Elapsed.TotalSeconds > 2)
                logger.LogWarning("Медленный ход в партии {Game}: всего {Total:F1} с, ждали замок {Wait:F1} с",
                    gameId, started.Elapsed.TotalSeconds, waited.TotalSeconds);
        }
    }

    private async Task<T> WithGameLockedAsync<T>(Guid gameId, CancellationToken ct, Func<Game, GameState, Task<(T Result, Applied? Change)>> action)
    {
        try
        {
            var game = await db.Games.FirstOrDefaultAsync(g => g.Id == gameId, ct)
                       ?? throw AppException.NotFound("Партия не найдена.");
            var state = GameStore.Read(game);
            var before = GameStore.StepKey(state);
            var phaseBefore = state.Phase;
            var hadResult = game.Result is not null;

            var (result, applied) = await action(game, state);
            if (applied is null)
            {
                return result;
            }

            var now = time.GetUtcNow();
            var settings = GameJson.Deserialize<LobbySettings>(game.Settings);
            // После итога партии пишутся статистика, рейтинг и лайки — общие строки игроков, в том числе ботов,
            // которые сидят в нескольких партиях сразу. Запись идёт в транзакции под блокировками GameRecorder.
            await using var completionTransaction = state.Result is not null
                ? await db.Database.BeginTransactionAsync(ct) : null;
            var solo = await GameStore.IsSoloAsync(db, state.Players.Select(p => p.Id).ToList(), ct);
            GameStore.Write(game, state, settings, now, phaseChanged: GameStore.StepKey(state) != before, solo);
            await recorder.RecordAsync(game, state, hadResult, phaseBefore, now, ct);

            var seq = await db.GameEvents.Where(e => e.GameId == gameId).MaxAsync(e => (long?)e.Seq, ct) ?? 0;
            var records = applied.Events.DefaultIfEmpty(new GameEvent(applied.Source)).Select(e => new GameEventRecord
            {
                GameId = gameId,
                Seq = ++seq,
                Version = state.Version,
                Type = e.Type,
                Payload = GameJson.Serialize(new EventPayload(e.Detail, e.Actor, 1)),
                ActorUserId = e.Actor ?? applied.Actor,
                Visibility = e.OnlyFor is null ? EventVisibility.All : EventVisibility.User,
                VisibleTo = e.OnlyFor,
                CreatedAt = now,
            }).ToList();

            // Id команды — только на первом событии, по нему ищется повтор.
            records[0].ClientCommandId = applied.ClientCommandId;
            db.GameEvents.AddRange(records);

            try
            {
                await db.SaveChangesAsync(ct);
                if (completionTransaction is not null) await completionTransaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw AppException.Conflict(AppException.Codes.VersionConflict, "Партию одновременно изменили. Повторите ход.");
            }

            await notifier.GameChangedAsync(state, applied.Events, game.PhaseDeadline, ct);
            if (game.Status == GameStatuses.Finished && game.LobbyId is { } lobbyId)
            {
                await lobbies.GameFinishedAsync(lobbyId, ct);
            }

            return result;
        }
        catch (GameRuleException e)
        {
            throw new AppException(e.Code, e.Message, RuleStatus(e.Code));
        }
    }

    public static int RuleStatus(string code) => code switch
    {
        GameRuleException.Codes.Validation => 400,
        GameRuleException.Codes.NotAllowed or GameRuleException.Codes.UnknownPlayer => 403,
        _ => 409,
    };

    private sealed record Applied(IReadOnlyList<GameEvent> Events, Guid? Actor, string? ClientCommandId, string Source);

    // ActorUserId also identifies the command for idempotency. Never expose that fallback.
    // Old records have no explicit public actor: fail closed for system and unknown events.
    private static Guid? PublicActor(GameEventRecord e)
    {
        var payload = GameJson.Deserialize<EventPayload>(e.Payload);
        if (payload.Schema == 1) return payload.Actor;
        return e.Type is "FloorGiven" or "FloorReturned" or "HandRaised" or "HandLowered" or "ReadyNextRound"
            or "TeamSuggested" or "RoleAcknowledged" or "FirstClue" or "LetterSent"
            or "RadioTaken" or "HintsRevealed" or "HandKept" or "CardDiscarded" or "SpeakerChanged"
            ? e.ActorUserId : null;
    }

    private sealed record EventPayload(string? Detail, Guid? Actor = null, int Schema = 0);
}
