namespace GhostLetters.Infrastructure.Persistence.Entities;

public sealed class SummonedPersona
{
    public Guid Id { get; set; }
    public string? Voice { get; set; }
    public string? VoiceRole { get; set; }
    public string Lore { get; set; } = "";
    public string Character { get; set; } = "";
    public string Prompt { get; set; } = "";
}
