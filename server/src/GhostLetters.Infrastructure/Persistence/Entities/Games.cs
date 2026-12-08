namespace GhostLetters.Infrastructure.Persistence.Entities;

public static class GameStatuses
{
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Finished = "finished";
    public const string Abandoned = "abandoned";
}

/// <summary>Партия: снимок состояния домена (JSONB) и версия для очереди команд.</summary>
public sealed class Game
{
    public Guid Id { get; set; }

    public Guid? LobbyId { get; set; }

    public string Status { get; set; } = GameStatuses.Active;

    public string Settings { get; set; } = "{}";

    public int Seed { get; set; }

    /// <summary>Полное состояние GameState. Наружу не отдаётся.</summary>
    public string State { get; set; } = "{}";

    public int Version { get; set; }

    public string Phase { get; set; } = string.Empty;

    public DateTimeOffset? PhaseDeadline { get; set; }

    public string? Result { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>Место в партии. Роль читает только сервер.</summary>
public sealed class GamePlayer
{
    public Guid GameId { get; set; }

    public Guid UserId { get; set; }

    public int Seat { get; set; }

    public string Role { get; set; } = string.Empty;

    public string? CharacterCode { get; set; }

    public bool IsConnected { get; set; }
    // Private running journal for this character in this game. Never included in player projections.
    public string? AiMemory { get; set; }
    public int? AiMemoryVersion { get; set; }
}

public static class EventVisibility
{
    public const string All = "all";
    public const string User = "user";
}

/// <summary>Журнал событий партии: повтор, догрузка после переподключения, данные для ботов.</summary>
public sealed class GameEventRecord
{
    public Guid GameId { get; set; }

    public long Seq { get; set; }

    public int Version { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Payload { get; set; } = "{}";

    public Guid? ActorUserId { get; set; }

    public string Visibility { get; set; } = EventVisibility.All;

    /// <summary>Получатель личного события.</summary>
    public Guid? VisibleTo { get; set; }

    /// <summary>Id команды от клиента — повтор той же команды не применяется дважды.</summary>
    public string? ClientCommandId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public static class ChatChannels
{
    public const string Public = "public";
    public const string KillerTeam = "killer_team";

    /// <summary>Ход мысли ботов у доски улик: видят все, включая Призрака и зрителей; пишет только сервер.</summary>
    public const string Table = "table";
}

public sealed class BotSpeechLogEntry
{
    public long Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid GameId { get; set; }
    public Guid BotId { get; set; }
    public int Round { get; set; }
    public Guid TurnId { get; set; }
    public int Attempt { get; set; }
    public required string Stage { get; set; }
    public required string Reason { get; set; }
    public required string Action { get; set; }
}

public static class ChatKinds
{
    public const string Text = "text";
    public const string Voice = "voice";
    public const string System = "system";
}

public sealed class ChatMessage
{
    public Guid Id { get; set; }

    public Guid GameId { get; set; }

    public int Round { get; set; }

    public string Channel { get; set; } = ChatChannels.Public;

    public Guid? AuthorId { get; set; }

    public string Kind { get; set; } = ChatKinds.Text;

    public string? Text { get; set; }

    public Guid? MediaId { get; set; }

    /// <summary>Карты, упомянутые в сообщении.</summary>
    public List<string> CardIds { get; set; } = [];

    /// <summary>Подписи под картами (параллельно CardIds): «кидал эту», «проверял эту»…</summary>
    public List<string> CardNotes { get; set; } = [];

    public string? BotTextSource { get; set; }

    public string? SpeechTimeline { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Голосовое сообщение.</summary>
public sealed class Media
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string ContentType { get; set; } = string.Empty;

    public int DurationMs { get; set; }

    public long SizeBytes { get; set; }

    public string StorageKey { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Голос финала — копия из состояния для статистики.</summary>
public sealed class Vote
{
    public Guid Id { get; set; }

    public Guid GameId { get; set; }

    public int Stage { get; set; }

    /// <summary>row / killer.</summary>
    public string StageKind { get; set; } = string.Empty;

    public int Attempt { get; set; }

    public Guid VoterId { get; set; }

    public int? Column { get; set; }

    public Guid? SuspectId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
