namespace GhostLetters.Infrastructure.Bots;

public sealed record DossierSection(string Label, string Text, string? EditField = null)
{
    public const string SayingsLabel = "Характерные выражения";
}

public sealed record SummonedDossier(
    string Age, string Origin, string Species, string Occupation, string Appearance, string Sign,
    string Disposition, string Speech, string Saying, string Talent, string Weakness, string Secret,
    string Markers, string Values, string Aversions, string Goal)
{
    public IReadOnlyList<DossierSection> Sections(SummonedBot bot, string biography, string character) =>
    [
        new("Имя", bot.Name),
        new("Биологический/календарный возраст", Age),
        new("Происхождение", Origin),
        new("Раса", Species),
        new("Род занятий", Occupation),
        new("Краткая биография", biography, "lore"),
        new("Внешность", Appearance),
        new("Особые приметы", Sign),
        new("Характер и поведение", character, "character"),
        new("Особенности речи", Speech),
        new(DossierSection.SayingsLabel, $"«{Saying}» «{bot.VoiceExample}»"),
        new("Сила, талант", Talent),
        new("Слабость", Weakness),
        new("Тайна", Secret),
        new("Маркеры персонажа", Markers),
        new("Ценности", Values),
        new("Антиценности", Aversions),
        new("Цель", Goal),
    ];
}
