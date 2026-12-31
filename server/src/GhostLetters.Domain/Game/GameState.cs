using System.Text.Json.Serialization;
using GhostLetters.Domain.Roles;

namespace GhostLetters.Domain.Game;

public sealed class PlayerState
{
    public Guid Id { get; init; }

    public int Seat { get; init; }

    public Role Role { get; set; }

    public List<string> Hand { get; init; } = [];

    /// <summary>Карты, которые игрок сам сбросил за партию (видит только он) — их удобно «назвать» вместо своего письма.</summary>
    public List<string> Discarded { get; init; } = [];

    public bool Acknowledged { get; set; }
}

public sealed class BoardRow
{
    public Category Category { get; init; }

    public List<string> Cards { get; init; } = [];
}

/// <summary>Подсказки одного раунда (0 — первая зацепка). Пустой список — «в этом раунде ничего».</summary>
public sealed class HintGroup
{
    public int Round { get; init; }

    public List<string> Cards { get; init; } = [];
}

public sealed class Letter
{
    public string CardId { get; init; } = string.Empty;

    public Guid From { get; init; }
}

/// <summary>История писем — для итогов партии и повтора раундов.</summary>
public sealed class LetterRecord
{
    public int Round { get; init; }

    public Guid From { get; init; }

    public string CardId { get; init; } = string.Empty;

    public bool Revealed { get; set; }
}

// Server-only decision history. Never include these records in PlayerView.
public sealed record RoleEstimate(Guid Target, double Black, Role? KnownRole, List<string> Reasons);
public sealed record BotRoleSnapshot(int Round, Guid Observer, string Stage, List<RoleEstimate> Estimates);

/// <summary>Полное состояние партии. Хранится на сервере целиком, клиентам уходят только проекции.</summary>
public sealed partial class GameState
{
    public List<BotRoleSnapshot> RoleSnapshots { get; init; } = [];

    public Guid Id { get; init; }

    public int Seed { get; init; }

    public int Version { get; set; }

    /// <summary>Настройки партии; режим обсуждения хост может сменить между обсуждениями.</summary>
    public GameSettings Settings { get; set; } = new();

    /// <summary>Сколько раундов в партии. Хост может поменять во время игры (не меньше текущего).</summary>
    public int TotalRounds { get; set; }

    public List<PlayerState> Players { get; init; } = [];

    public List<BoardRow> Board { get; init; } = [];

    /// <summary>Номер столбца истинной улики для каждого ряда; null — ещё не выбраны.</summary>
    public List<int>? Truth { get; set; }

    public List<string> Deck { get; init; } = [];

    public List<string> DiscardPile { get; init; } = [];

    public List<string> Vanished { get; init; } = [];

    public List<HintGroup> Hints { get; init; } = [];

    public List<Letter> Mailbox { get; init; } = [];

    public List<LetterRecord> Letters { get; init; } = [];

    public Phase Phase { get; set; }

    /// <summary>0 — до первого раунда, далее 1..TotalRounds.</summary>
    public int Round { get; set; }

    /// <summary>Кто уже сделал ход в текущей фазе (письмо, сброс, готовность).</summary>
    public HashSet<Guid> Done { get; init; } = [];

    public Guid? RadioHolder { get; set; }

    public List<Guid> SpeakingOrder { get; set; } = [];

    public int SpeakerIndex { get; set; }

    public Guid? FloorGrantedTo { get; set; }

    public HashSet<Guid> RaisedHands { get; init; } = [];

    /// <summary>Подсказки Сообщников Убийце в текущей фазе (ночь, охота). Сбрасываются со сменой фазы.</summary>
    public Dictionary<Guid, TeamSuggestion> TeamSuggestions { get; init; } = [];

    [JsonIgnore]
    public PlayerState Ghost => Players.Single(p => p.Role == Role.Ghost);

    [JsonIgnore]
    public bool HasKiller => Players.Any(p => p.Role == Role.Killer);

    [JsonIgnore]
    public bool HasKillerVote => HasKiller || Settings.Roles.RandomKillerOmission;

    /// <summary>
    /// Идёт финальное общее обсуждение перед голосованием. В рации последний раунд сначала обсуждают как обычно
    /// (по кругу), и только потом — общее обсуждение; в свободном чате обсуждение последнего раунда и есть финальное.
    /// </summary>
    public bool FinalTalk { get; set; }

    [JsonIgnore]
    public bool IsFinalTalk => Round >= TotalRounds && (FinalTalk || Settings.Discussion != DiscussionMode.Radio);

    [JsonIgnore]
    public DiscussionMode EffectiveDiscussion => IsFinalTalk ? DiscussionMode.FreeChat : Settings.Discussion;

    [JsonIgnore]
    public Guid? CurrentSpeaker =>
        Phase == Phase.Discussion && EffectiveDiscussion == DiscussionMode.Radio && SpeakerIndex < SpeakingOrder.Count ? SpeakingOrder[SpeakerIndex] : null;

    public PlayerState Player(Guid id) =>
        Players.FirstOrDefault(p => p.Id == id)
        ?? throw new GameRuleException(GameRuleException.Codes.UnknownPlayer, "Игрок не участвует в партии.");

    /// <summary>Игроки, кроме Призрака, по местам.</summary>
    [JsonIgnore]
    public IEnumerable<PlayerState> Investigators => Players.Where(p => p.Role != Role.Ghost).OrderBy(p => p.Seat);
    public IEnumerable<PlayerState> EligibleVoters => Investigators.Where(p => !Arrested.Contains(p.Id));
}

/// <summary>Подсказка Сообщника: карты ночью или игрок на охоте.</summary>
public sealed class TeamSuggestion
{
    public List<int>? Columns { get; init; }

    /// <summary>Карты, которые Сообщник советует ночью не брать.</summary>
    public List<BoardCellRef>? Avoid { get; init; }

    public Guid? Target { get; init; }

    public Role? Guess { get; init; }
}
