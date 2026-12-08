using GhostLetters.Application;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Persistence;
using GhostLetters.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace GhostLetters.Infrastructure.Games;

public sealed record ChatMessageDto(
    Guid Id,
    Guid GameId,
    int Round,
    string Channel,
    Guid? AuthorId,
    string Kind,
    string? Text,
    Guid? MediaId,
    int? DurationMs,
    IReadOnlyList<string> CardIds,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string>? CardNotes = null, IReadOnlyList<Speech.SpeechCue>? Cues = null, string? BotTextSource = null, string? BotTextReason = null)
{
    public ChatMessageDto WithoutDiagnostics() => this with { BotTextSource = null, BotTextReason = null };
}

/// <param name="CardNotes">Необязательные подписи под картами, по порядку CardIds.</param>
public sealed record SendChatRequest(string? Channel, string? Text, Guid? MediaId, IReadOnlyList<string>? CardIds,
    IReadOnlyList<string>? CardNotes = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Speech.SpeechCue>? Cues { get; init; }
}

public sealed record MediaDto(Guid MediaId, int DurationMs, string ContentType);

/// <summary>
/// Чат партии и голосовые. Общий канал — для обсуждения; канал команды Убийцы — только Убийце и Сообщникам
/// (Призрак его читает, как и общий). Призрак до итогов не пишет; в режиме рации пишет говорящий
/// и тот, кому он дал слово.
/// </summary>
public sealed class ChatService(
    GhostLettersDbContext db,
    GameService games,
    IMediaStorage storage,
    MediaLimits mediaLimits,
    IRealtimeNotifier notifier,
    TimeProvider time,
    Speech.PhraseLearner phrases,
    Bots.BotAdminService admins,
    CardTagStore cardTags)
{
    public const int MaxTextLength = 1000;
    /// <summary>Карт в одном сообщении: показ на столе может связать все подсказки Призрака с полем.</summary>
    public const int MaxCards = 12;
    public const int MaxNoteLength = 30;
    public const int MaxVoiceMs = 60_000;
    public const long MaxVoiceBytes = 2 * 1024 * 1024;

    public static readonly string[] VoiceTypes =
        ["audio/aac", "audio/mp4", "audio/m4a", "audio/x-m4a", "audio/mpeg", "audio/ogg", "audio/webm", "audio/wav"];

    public async Task<ChatMessageDto> SendAsync(Guid gameId, Guid userId, SendChatRequest request, CancellationToken ct, string? botTextSource = null)
    {
        var channel = request.Channel ?? ChatChannels.Public;
        if (channel is not (ChatChannels.Public or ChatChannels.KillerTeam))
        {
            throw AppException.Validation("Канал — public или killer_team.");
        }

        var viewer = await games.RequireViewerAsync(gameId, userId, ct);
        if (viewer.IsObserver)
        {
            throw AppException.Forbidden("Зритель не пишет в чат.");
        }

        var state = await LoadStateAsync(gameId, ct);
        var author = state.Player(userId);
        RequireCanWrite(state, author, channel);

        var text = request.Text?.Trim();
        if (text is { Length: > MaxTextLength })
        {
            throw AppException.Validation($"Сообщение — до {MaxTextLength} символов.");
        }

        Media? media = null;
        await using var mediaTransaction = request.MediaId is not null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (request.MediaId is { } mediaId)
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(74293821)", ct);
            media = await db.MediaFiles.FirstOrDefaultAsync(m => m.Id == mediaId && m.OwnerId == userId && m.ContentType.StartsWith("audio/"), ct)
                    ?? throw AppException.Validation("Голосовое не найдено.");
        }

        if (string.IsNullOrEmpty(text) && media is null)
        {
            throw AppException.Validation("Пустое сообщение.");
        }

        var cards = (request.CardIds ?? []).Distinct().ToList();
        var notes = (request.CardNotes ?? []).Select(n => (n ?? "").Trim()).ToList();
        if (notes.Count > cards.Count || notes.Any(n => n.Length > MaxNoteLength))
        {
            throw AppException.Validation($"Подписи — по одной на карту, до {MaxNoteLength} символов.");
        }

        // Свои письма тоже можно показать: «отправлял вот эту».
        var known = state.Board.SelectMany(r => r.Cards).Concat(state.Hints.SelectMany(h => h.Cards)).Concat(author.Hand).Concat(author.Discarded)
            .Concat(state.Letters.Where(l => l.From == author.Id).Select(l => l.CardId))
            .ToHashSet();
        // The ghost may explain withheld letters only after the result is public.
        if (state.Result is not null && author.Role == Role.Ghost)
            known.UnionWith(state.Letters.Select(l => l.CardId));
        if (cards.Count <= MaxCards && cards.Any(c => !known.Contains(c)))
        {
            var ownLetters = state.Letters.Where(l => l.From == userId).Select(l => l.CardId).ToList();
            var marks = await db.CardMarks.AsNoTracking().Where(m => m.GameId == gameId && m.OwnerId == userId && ownLetters.Contains(m.CardId))
                .Select(m => m.Sources).ToListAsync(ct);
            known.UnionWith(marks.Select(m => NotesService.ReadSources(m)?.Claim).OfType<string>());
        }
        if (cards.Count <= MaxCards && cards.Any(c => !known.Contains(c)))
        {
            // Повторять можно показанные карты, а не скрытые чужие письма.
            // В общий канал не переносим карты, известные только из командного.
            var shown = await db.ChatMessages.AsNoTracking()
                .Where(m => m.GameId == gameId && (m.Channel == ChatChannels.Public ||
                    (channel == ChatChannels.KillerTeam && m.Channel == ChatChannels.KillerTeam)))
                .Select(m => m.CardIds).ToListAsync(ct);
            known.UnionWith(shown.SelectMany(ids => ids));
        }
        if (cards.Count > MaxCards || cards.Any(c => !known.Contains(c)))
        {
            throw AppException.Validation($"Можно упомянуть до {MaxCards} карт с поля, подсказок, своей руки, своих писем или доступного чата.");
        }

        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            GameId = gameId,
            Round = state.Round,
            Channel = channel,
            AuthorId = userId,
            Kind = media is null ? ChatKinds.Text : ChatKinds.Voice,
            Text = string.IsNullOrEmpty(text) ? null : text,
            MediaId = media?.Id,
            CardIds = cards,
            CardNotes = notes,
            BotTextSource = botTextSource,
            SpeechTimeline = request.Cues is { Count: > 0 } cues ? GameJson.Serialize(cues) : null,
            CreatedAt = time.GetUtcNow(),
        };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        if (mediaTransaction is not null) await mediaTransaction.CommitAsync(ct);

        var dto = Dto(message, media?.DurationMs);
        var recipients = Recipients(state, channel);
        await notifier.ChatAsync(dto, recipients, toTable: channel == ChatChannels.Public, ct);
        // Боты учатся у людей: как они формулируют версии, споры и обвинения.
        if (channel == ChatChannels.Public && !string.IsNullOrEmpty(text) &&
            !await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsBot, ct))
            await phrases.LearnAsync(state, userId, text, ct);
        return dto;
    }

    public const int MaxThoughtLength = 200;

    /// <summary>
    /// Шаг хода мысли бота у доски улик (канал table). Только для ботов и только из публичного:
    /// карты — с поля, из подсказок и названных на доске писем, без скрытых чужих.
    /// </summary>
    public async Task<ChatMessageDto> ThinkAsync(Guid gameId, Guid botId, string text, IReadOnlyList<string> cards,
        IReadOnlyList<string> notes, CancellationToken ct)
    {
        var state = await LoadStateAsync(gameId, ct);
        var author = state.Player(botId);
        text = text.Trim();
        if (text.Length is 0 or > MaxThoughtLength) throw AppException.Validation($"Мысль — до {MaxThoughtLength} символов.");
        var known = state.Board.SelectMany(r => r.Cards).Concat(state.Hints.SelectMany(h => h.Cards))
            .Concat(state.Table.Claims.Select(c => c.Card))
            .Concat(state.Letters.Where(l => l.From == author.Id).Select(l => l.CardId)).ToHashSet();
        var ids = cards.Distinct().ToList();
        if (ids.Count > MaxCards || ids.Any(c => !known.Contains(c)) || notes.Count > ids.Count || notes.Any(n => n.Length > MaxNoteLength))
            throw AppException.Validation("Мысль ссылается на неизвестную карту.");
        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            GameId = gameId,
            Round = state.Round,
            Channel = ChatChannels.Table,
            AuthorId = botId,
            Kind = ChatKinds.Text,
            BotTextSource = "game_line",
            Text = text,
            CardIds = ids,
            CardNotes = notes.ToList(),
            CreatedAt = time.GetUtcNow(),
        };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        var dto = Dto(message, null);
        await notifier.ChatAsync(dto, Recipients(state, ChatChannels.Table), toTable: true, ct);
        return dto;
    }

    /// <summary>История чата, новые снизу. Канал команды Убийцы виден только его участникам и Призраку.</summary>
    public async Task<IReadOnlyList<ChatMessageDto>> HistoryAsync(Guid gameId, Guid userId, string? channel,
        DateTimeOffset? before, int limit, CancellationToken ct)
    {
        var viewer = await games.RequireViewerAsync(gameId, userId, ct);
        var state = await LoadStateAsync(gameId, ct);
        var channels = viewer.IsObserver ? new List<string> { ChatChannels.Public, ChatChannels.Table } : VisibleChannels(state, state.Player(userId));
        if (channel is not null)
        {
            channels = channels.Where(c => c == channel).ToList();
        }
        else
        {
            // Ход мысли ботов — только по явному запросу: он не вытесняет из истории реплики людей.
            channels.Remove(ChatChannels.Table);
        }

        var rows = await (
                from m in db.ChatMessages.AsNoTracking()
                join media in db.MediaFiles.AsNoTracking() on m.MediaId equals media.Id into mm
                from media in mm.DefaultIfEmpty()
                where m.GameId == gameId && channels.Contains(m.Channel) && (before == null || m.CreatedAt < before)
                orderby m.CreatedAt descending, m.Id descending
                select new { m, Duration = media == null ? (int?)null : media.DurationMs })
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);
        var admin = admins.IsAdmin(userId);
        var messages = new List<ChatMessageDto>(rows.Count);
        CardTags? tags = null;
        foreach (var row in rows.AsEnumerable().Reverse())
        {
            var m = Dto(row.m, row.Duration);
            if (Speech.SpeechCardIds.Contains(m.Text) &&
                (m.BotTextSource is not null || m.AuthorId is Guid id && Bots.SummonedBot.Find(id) is not null))
            {
                tags ??= await cardTags.LoadAsync(ct);
                var cues = m.Cues?.ToList();
                var text = Speech.SpeechCardIds.Render(m.Text!, tags.NameOf, cues);
                m = m with { Text = text, Cues = cues };
            }
            messages.Add(admin ? m : m.WithoutDiagnostics());
        }
        return messages;
    }

    public async Task<MediaDto> UploadVoiceAsync(Guid userId, Stream content, long length, string? contentType, int durationMs,
        CancellationToken ct)
    {
        var type = (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (!VoiceTypes.Contains(type))
        {
            throw AppException.Validation("Неподдерживаемый формат голосового.");
        }

        if (length is <= 0 or > MaxVoiceBytes)
        {
            throw AppException.Validation($"Голосовое — до {MaxVoiceBytes / 1024 / 1024} МБ.");
        }

        if (durationMs is <= 0 or > MaxVoiceMs)
        {
            throw AppException.Validation($"Голосовое — до {MaxVoiceMs / 1000} секунд.");
        }

        using var buffer = await MediaLimits.ReadAsync(content, length, MaxVoiceBytes, ct);
        if (!MediaLimits.IsVoice(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), type))
            throw AppException.Validation("Содержимое не соответствует формату голосового.");

        var media = new Media
        {
            Id = Guid.NewGuid(),
            OwnerId = userId,
            ContentType = type,
            DurationMs = durationMs,
            SizeBytes = length,
            CreatedAt = time.GetUtcNow(),
        };
        media.StorageKey = media.Id.ToString("N");
        await mediaLimits.SaveAsync(media, buffer, null, ct);
        return new MediaDto(media.Id, media.DurationMs, media.ContentType);
    }

    /// <summary>Озвучка реплики бота (MP3 от синтеза речи) — как голосовое, владелец — бот.</summary>
    public async Task<Guid> SaveBotVoiceAsync(Guid botId, Speech.SpeechAudio audio, CancellationToken ct)
    {
        var media = new Media
        {
            Id = Guid.NewGuid(),
            OwnerId = botId,
            ContentType = "audio/mpeg",
            DurationMs = Math.Clamp(audio.DurationMs, 1, MaxVoiceMs),
            SizeBytes = audio.Mp3.Length,
            CreatedAt = time.GetUtcNow(),
        };
        media.StorageKey = media.Id.ToString("N");
        using var buffer = new MemoryStream(audio.Mp3, writable: false);
        await mediaLimits.SaveAsync(media, buffer, null, ct);
        return media.Id;
    }

    /// <summary>Голосовое доступно автору и тем, кто видит сообщение с ним.</summary>
    public async Task<(Stream Content, string ContentType)> OpenVoiceAsync(Guid userId, Guid mediaId, CancellationToken ct)
    {
        var media = await db.MediaFiles.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mediaId, ct)
                    ?? throw AppException.NotFound("Голосовое не найдено.");
        if (media.OwnerId != userId)
        {
            var messages = await db.ChatMessages.AsNoTracking()
                .Where(m => m.MediaId == mediaId).Select(m => new { m.GameId, m.Channel }).ToListAsync(ct);
            var allowed = false;
            foreach (var m in messages)
            {
                var visible = await HistoryChannelsAsync(m.GameId, userId, ct);
                allowed |= visible.Contains(m.Channel);
            }

            if (!allowed)
            {
                throw AppException.Forbidden("Нет доступа к этому голосовому.");
            }
        }

        var stream = storage.Open(media.StorageKey) ?? throw AppException.NotFound("Файл голосового потерян.");
        return (stream, media.ContentType);
    }

    public static IReadOnlyList<Guid> Recipients(GameState state, string channel) =>
        state.Players.Where(p => VisibleChannels(state, p).Contains(channel)).Select(p => p.Id).ToList();

    public static List<string> VisibleChannels(GameState state, PlayerState player) =>
        player.Role.IsKillerTeam() || player.Role == Role.Ghost || state.Result is not null
            ? [ChatChannels.Public, ChatChannels.KillerTeam, ChatChannels.Table]
            : [ChatChannels.Public, ChatChannels.Table];

    private static void RequireCanWrite(GameState state, PlayerState author, string channel)
    {
        if (channel == ChatChannels.KillerTeam)
        {
            if (!author.Role.IsKillerTeam())
            {
                throw AppException.Forbidden("Это канал команды Убийцы.");
            }

            return;
        }

        if (state.Result is not null)
        {
            return;
        }

        if (author.Role == Role.Ghost)
        {
            throw new AppException(GameRuleException.Codes.NotAllowed, "Призрак общается только подсказками.", 403);
        }

        if (state.Phase == Phase.Discussion && state.EffectiveDiscussion == DiscussionMode.Radio &&
            state.CurrentSpeaker != author.Id && state.FloorGrantedTo != author.Id)
        {
            throw new AppException(GameRuleException.Codes.NotYourTurn, "Сейчас говорит другой игрок.", 409);
        }
    }

    private async Task<List<string>> HistoryChannelsAsync(Guid gameId, Guid userId, CancellationToken ct)
    {
        try
        {
            var viewer = await games.RequireViewerAsync(gameId, userId, ct);
            var state = await LoadStateAsync(gameId, ct);
            return viewer.IsObserver ? [ChatChannels.Public, ChatChannels.Table] : VisibleChannels(state, state.Player(userId));
        }
        catch (AppException)
        {
            return [];
        }
    }

    private async Task<GameState> LoadStateAsync(Guid gameId, CancellationToken ct)
    {
        var game = await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gameId, ct)
                   ?? throw AppException.NotFound("Партия не найдена.");
        return GameStore.Read(game);
    }

    private static ChatMessageDto Dto(ChatMessage m, int? durationMs)
    {
        var source = m.BotTextSource?.Split(':', 2);
        return new(
        m.Id, m.GameId, m.Round, m.Channel, m.AuthorId, m.Kind, Bots.SummonedSpeech.ForDisplay(m.AuthorId, m.Text), m.MediaId, durationMs, m.CardIds, m.CreatedAt,
        m.CardNotes, m.SpeechTimeline is null ? null : GameJson.Deserialize<List<Speech.SpeechCue>>(m.SpeechTimeline), source?[0], source?.ElementAtOrDefault(1));
    }
}
