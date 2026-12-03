using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Domain.Rules;
using GhostLetters.Infrastructure.Bots;

namespace GhostLetters.Infrastructure.Games;

/// <param name="Spoken">Как бот сказал бы это за столом (живыми словами по замыслу); null — так же, как Text.</param>
/// <param name="Ai">Боты 2.0: как это написала ИИ-модель (или «не принято: …»); null — не запрашивали.</param>
/// <param name="Intent">Замысел реплики — для ИИ-прохода после прогона; в отчёт не сохраняется.</param>
public sealed record SandboxMessage(Guid Author, int Round, string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes, DateTimeOffset At,
    string? Spoken = null, string? Ai = null, [property: System.Text.Json.Serialization.JsonIgnore] Speech.SpeechIntent? Intent = null,
    string? Source = null);
public sealed record SandboxFrame(string Action, Guid? Actor, JsonElement? Command, GameState State, PlayerView? Observation, int MessageCount);
public sealed record SandboxSeat(Guid Id, string Name, BotPersonality Personality);
public sealed record SandboxAction(int Round, string Action, Guid? Actor, JsonElement? Command, IReadOnlyList<SandboxMessage> Messages, int? VoteRow);
public sealed record SandboxTrace(int Seed, string Status, string? Error, string? Winner, int CorrectRows, int TotalRows,
    IReadOnlyDictionary<Guid, string> Players, IReadOnlyDictionary<Guid, Role> Roles, IReadOnlyDictionary<string, string> CardNames,
    IReadOnlyList<BoardRowView> Board, IReadOnlyList<int>? Truth, IReadOnlyList<SandboxAction> Actions);
public sealed record SandboxReport(int Format, string EngineVersion, string Scenario, int Seed, string Status, string? Error,
    bool? Passed, int CorrectRows, int TotalRows, string? Winner, long ElapsedMs, IReadOnlyList<SandboxSeat> Seats,
    IReadOnlyList<SandboxMessage> Messages, IReadOnlyList<SandboxFrame> Frames);

/// <summary>
/// Состав серийного прогона: число игроков, раунды (null — как в лобби по умолчанию), роли и нужны ли снимки
/// каждого шага (для просмотра в кабинете; серия баланса без них в разы быстрее).
/// </summary>
public sealed record SandboxOptions(int Players = 6, int? Rounds = 3, RoleOptions? Roles = null, bool Frames = true)
{
    /// <summary>Карт в ряду; null — как в лобби по умолчанию.</summary>
    public int? Columns { get; init; }

    /// <summary>Ряд «Тайна».</summary>
    public bool SecretRow { get; init; } = true;

    /// <summary>Правила пресета «Озон» для этого состава: поле, раунды и роли по таблице Озона.</summary>
    public static SandboxOptions Ozon(int players, bool frames = false)
    {
        var s = new LobbySettings { RulesPreset = "ozon" }.ResolveForPlayers(players);
        return new SandboxOptions(players, s.Rounds, s.Roles, frames) { Columns = s.Columns, SecretRow = s.UseSecretRow };
    }
}

/// <summary>Isolated engine: no users, live games, ratings, relationships or persistence services.</summary>
public static class BotSandboxRunner
{
    public static readonly string[] Scenarios = ["full-game", "clear-hints", "witness-reveal"];
    public const int MaxSteps = 600;
    private static Guid StableId(int seed, int seat) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"sandbox-v1:{seed}:{seat}"))[..16]);

    public static SandboxReport Run(string scenario, int seed, IReadOnlyList<string> deck, CardTags tags, CancellationToken ct) =>
        Simulate(scenario, seed, deck, tags, ct).Report;

    public static SandboxTrace Trace(string scenario, int seed, IReadOnlyList<string> deck, CardTags tags, CancellationToken ct,
        IReadOnlyList<int>? fixedTruth = null)
    {
        var actions = new List<SandboxAction>();
        var (report, state) = Simulate(scenario, seed, deck, tags, ct, trace: actions, fixedTruth: fixedTruth);
        var names = report.Seats.ToDictionary(s => s.Id, s => s.Name);
        var cards = state.Board.SelectMany(r => r.Cards).Concat(state.Letters.Select(l => l.CardId))
            .Concat(state.Hints.SelectMany(h => h.Cards)).Concat(report.Messages.SelectMany(m => m.Cards))
            .Concat(state.Players.SelectMany(p => p.Discarded)).Distinct();
        return new(seed, report.Status, report.Error, report.Winner, report.CorrectRows, report.TotalRows, names, state.Players.ToDictionary(p => p.Id, p => p.Role),
            cards.ToDictionary(c => c, c => tags.NameOf(c) ?? c), state.Board.Select(r => new BoardRowView(r.Category, r.Cards)).ToList(),
            state.Truth, actions);
    }

    /// <summary>Прогон с итоговым состоянием партии (роли, исход) — для серий баланса.</summary>
    /// <param name="timeLimit">Страховка от зависшей симуляции; в тестах больше — CI-машины под нагрузкой медленнее в разы.</param>
    public static (SandboxReport Report, GameState State) Simulate(string scenario, int seed, IReadOnlyList<string> deck, CardTags tags,
        CancellationToken ct, SandboxOptions? options = null, TimeSpan? timeLimit = null, List<SandboxAction>? trace = null,
        IReadOnlyList<int>? fixedTruth = null)
    {
        if (!Scenarios.Contains(scenario)) throw new ArgumentException("Unknown scenario", nameof(scenario));
        var custom = options is not null && scenario == "full-game";
        options ??= new SandboxOptions(Frames: trace is null);
        var watch = Stopwatch.StartNew();
        var limit = timeLimit ?? TimeSpan.FromSeconds(15);
        var count = custom ? options.Players : scenario == "witness-reveal" ? 7 : 6;
        var maxSteps = custom ? Math.Max(MaxSteps, 160 * (options.Rounds ?? 4) + 60 * count) : MaxSteps;
        var seats = Enumerable.Range(0, count).Select(i => {
            var preset = BotPresets.All[i % BotPresets.All.Count];
            return new SandboxSeat(StableId(seed, i), $"Бот {preset.Name} {i + 1}", preset.P.Clamped());
        }).ToList();
        var names = seats.ToDictionary(s => s.Id, s => s.Name);
        var state = GameEngine.Create(StableId(seed, -1), seats.Select(s => s.Id).ToList(), new GameSettings {
            Rounds = custom ? options.Rounds : 3, Discussion = DiscussionMode.FreeChat, Ranked = false,
            Columns = custom && options.Columns is { } columns ? columns : GameDefaults.DefaultColumns,
            UseSecretRow = !custom || options.SecretRow,
            Roles = custom ? options.Roles ?? new RoleOptions() : new RoleOptions(KillerEnabled: scenario != "clear-hints")
        }, CardCatalog.WithoutDuplicateNames(deck, tags, seed).Order(StringComparer.Ordinal).ToList(), seed);
        if (fixedTruth is not null && (scenario != "full-game" || fixedTruth.Count != state.Board.Count ||
            fixedTruth.Where((c, r) => c < 0 || c >= state.Board[r].Cards.Count).Any()))
            throw new ArgumentException("Для полной партии нужна одна допустимая колонка на каждый ряд.", nameof(fixedTruth));
        var messages = new List<SandboxMessage>();
        var frames = new List<SandboxFrame>();
        var parsedAccusations = new List<Accusation>();
        var rng = new Random(seed);
        var clock = DateTimeOffset.UnixEpoch;
        string? error = null;
        var status = "completed";
        var tracedMessages = 0;
        void Capture(string action, Guid? actor = null, GameCommand? command = null, PlayerView? observation = null)
        {
            if (trace is not null)
            {
                trace.Add(new(observation?.Round ?? state.Round, action, actor,
                    command is null ? null : JsonSerializer.SerializeToElement(command, command.GetType(), GameJson.Options),
                    messages.GetRange(tracedMessages, messages.Count - tracedMessages),
                    command is CastVote && observation?.Finale?.CurrentStage is { Kind: VoteStageKind.Row } stage ? stage.Row : null));
                tracedMessages = messages.Count;
            }
            if (options.Frames) frames.Add(Frame(action, actor, command, observation));
        }
        SandboxFrame Frame(string action, Guid? actor, GameCommand? command, PlayerView? observation) => new(
            action, actor, command is null ? null : JsonSerializer.SerializeToElement(command, command.GetType(), GameJson.Options),
            GameJson.Deserialize<GameState>(GameJson.Serialize(state)), observation, messages.Count);
        void Say(Guid actor, string text, IReadOnlyList<string> cards, IReadOnlyList<string> notes, string? spoken = null,
            Speech.SpeechIntent? intent = null, string? source = null)
        {
            messages.Add(new(actor, state.Round, text, cards, notes, clock, spoken, Intent: intent, Source: source));
            parsedAccusations.AddRange(AccusationReader.Read(actor, text, names));
        }

        if (scenario == "clear-hints")
        {
            // Curated, real-image pairs: two roses, two books, two cats, knife and knife.
            var pairs = new[] { ("orig_0206", "orig_0296"), ("orig_0046", "orig_0131"), ("orig_0350", "orig_0639"), ("orig_0233", "orig_0674") };
            var reserved = pairs.SelectMany(p => new[] { p.Item1, p.Item2 }).ToHashSet();
            if (reserved.Any(c => !deck.Contains(c) || tags.Of(c).Count == 0))
            {
                status = "invalid-scenario"; error = "Для учебной задачи нужны включённые карты пар роз, книг, кошек и ножей с разметкой.";
            }
            else
            {
                state.Truth = [];
                foreach (var (row, index) in state.Board.Select((r, i) => (r, i)))
                {
                    ct.ThrowIfCancellationRequested();
                    var (truth, hint) = pairs[index];
                    // Distractors have the weakest relation to all hints, across the participating personalities.
                    var distractors = deck.Where(c => !reserved.Contains(c)).OrderBy(c => seats.Max(seat =>
                        pairs.Sum(pair => tags.Similarity(pair.Item2, c, seat.Personality.Attention, seat.Personality.Details, seat.Personality.SecondaryMeanings))))
                        .ThenBy(c => c, StringComparer.Ordinal).Take(state.Settings.Columns - 1).ToList();
                    var column = rng.Next(state.Settings.Columns);
                    distractors.Insert(column, truth);
                    row.Cards.Clear(); row.Cards.AddRange(distractors);
                    foreach (var card in distractors) reserved.Add(card);
                    state.Truth.Add(column);
                    state.Hints.Add(new HintGroup { Round = index + 1, Cards = [hint] });
                }
                foreach (var p in state.Players) p.Hand.RemoveAll(reserved.Contains);
                state.Deck.RemoveAll(reserved.Contains);
                state.TotalRounds = 4; state.Round = 4; state.Phase = Phase.Discussion;
            }
        }
        else if (scenario == "witness-reveal")
        {
            state.Truth = state.Board.Select(_ => 0).ToList();
            state.Phase = Phase.Hunt; state.Round = state.TotalRounds; state.Solved = true;
            var witness = state.Players.Single(p => p.Role == Role.Witness);
            Say(witness.Id, "Я Свидетель.", [], []);
        }
        Capture("Начальное состояние");
        for (var step = 0; status == "completed" && state.Result is null && step < maxSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            if (watch.Elapsed > limit) { status = "limit"; error = "Превышен лимит времени симуляции."; break; }
            clock += TimeSpan.FromSeconds(5);
            var moved = false;
            var waiting = false;
            foreach (var seat in seats.OrderBy(_ => rng.Next()))
            {
                var view = GameProjection.For(state, seat.Id);
                if (view.AllowedCommands.Count == 0 && state.Phase != Phase.Discussion) continue;
                var mind = Mind(seat, view, names, messages, parsedAccusations);
                if (state.Phase == Phase.Discussion && !view.Players.Single(p => p.Id == seat.Id).IsGhost)
                {
                    var discussion = messages.Where(m => m.Round == state.Round).Select(m => new DiscussionLine(m.Author, m.Text, m.Cards, m.At, Notes: m.Notes)).ToList();
                    var own = discussion.Where(m => m.Author == seat.Id).ToList();
                    var mayReply = own.Count == 1 && discussion.Any(m => m.Author != seat.Id && m.At > own[0].At);
                    var now = clock;
                    var tactic = own.Count < BotDiscussion.MaxMessages ? BotLetterTactics.Compose(tags, view, mind, discussion, rng, now) : null;
                    Speech.SpeechIntent? intent = null;
                    (string Text, IReadOnlyList<string> Cards, IReadOnlyList<string> Notes)? line;
                    // Откуда реплика — для метрик речи: первая, ответ, тактика писем, финальное обсуждение.
                    string? source = null;
                    if (tactic is not null) (line, source) = (tactic, "tactic");
                    else if (BotLetterTactics.Pending(seat.Id, discussion)) line = null;
                    else if (state.IsFinalTalk) (line, source) = (BotDiscussion.Compose(view, tags, mind, discussion, rng), "final");
                    else if (own.Count == 0 && BotPlayer.SayPlanned(view, rng, tags, mind) is { } planned) (line, intent, source) = (planned.Line, planned.Intent, "first");
                    else if (own.Count > 0 && mayReply && BotPlayer.ReplyPlanned(view, rng, tags, mind) is { } replied) (line, intent, source) = (replied.Line, replied.Intent, "reply");
                    else line = null;
                    if (line is { } said)
                    {
                        // Шаблон остаётся для разбора ботами; рядом — как это прозвучало бы за столом.
                        var spoken = intent is null ? null : Speech.SpeechComposer.Compose(intent, new Speech.SpeechComposer.Voice(
                            new Random(unchecked(seed * 397 ^ step * 31 ^ seat.Id.GetHashCode())), Speech.SpokenStyle.MannerOf(seat.Id),
                            Speech.PersonaLines.IsFemale(seat.Name) != true, Speech.PersonaLines.KeyOf(seat.Name),
                            Genders: names.Values.Where(n => Speech.PersonaLines.IsFemale(n) is not null)
                                .ToDictionary(n => BotNames.Bare(n), n => Speech.PersonaLines.IsFemale(n)!.Value)));
                        var publicLine = TableReasoning.Speech(view, tags, mind, said);
                        Say(seat.Id, said.Text, publicLine.CardIds!, publicLine.CardNotes!, spoken, intent, source);
                        Capture("Сообщение", seat.Id, observation: view); moved = true; break;
                    }
                    if (BotLetterTactics.Pending(seat.Id, discussion)) { waiting = true; continue; }
                }
                var command = BotPlayer.Decide(view, rng, tags, mind);
                // Let the chooser consume its normal randomness; replace only the night choice.
                if (command is ChooseTruth && fixedTruth is not null) command = new ChooseTruth(fixedTruth);
                if (command is null) continue;
                // Do not let readiness end discussion before all investigators have spoken.
                if (command is ReadyNextRound && seats.Any(s => s.Id != state.Ghost.Id && !messages.Any(m => m.Author == s.Id && m.Round == state.Round))) continue;
                try { GameEngine.Execute(state, seat.Id, command); }
                catch (GameRuleException e) { status = "invalid-command"; error = e.Message; }
                Capture(command.GetType().Name, seat.Id, command, view); moved = true; break;
            }
            if (status != "completed") break;
            if (!moved && waiting) continue;
            if (!moved) { status = "stalled"; error = "Ни один бот не смог сделать ход."; break; }
        }
        if (status == "completed" && state.Result is null) { status = "limit"; error = "Превышен лимит ходов."; }
        if (state.Result is not null)
        {
            var ghost = seats.Single(s => s.Id == state.Ghost.Id);
            foreach (var report in GhostDebrief.Compose(state, tags, Mind(ghost, GameProjection.For(state, ghost.Id), names, messages, parsedAccusations)))
                Say(ghost.Id, report.Text, report.Cards, report.Notes);
            Capture("Разбор Призрака");
        }
        var rows = state.VoteOutcomes.Where(o => o.Kind == VoteStageKind.Row).ToList();
        bool? passed = status != "completed" ? false : scenario switch {
            "clear-hints" => rows.Count == state.Board.Count && rows.All(r => r.Correct),
            "witness-reveal" => state.Hunt is { Success: true } h && state.Player(h.Target!.Value).Role == Role.Witness,
            _ => null
        };
        if (status == "invalid-scenario") passed = null;
        return (new(1, typeof(BotSandboxRunner).Assembly.ManifestModule.ModuleVersionId.ToString(), scenario, seed, status, error,
            passed, rows.Count(r => r.Correct), rows.Count, state.Result?.Side.ToString(), watch.ElapsedMilliseconds, seats, messages, frames), state);
    }

    private static BotMind Mind(SandboxSeat seat, PlayerView view, IReadOnlyDictionary<Guid, string> names, IReadOnlyList<SandboxMessage> messages, IReadOnlyList<Accusation> parsedAccusations)
    {
        // Та же сборка ума, что в живой партии (BotService.BuildMind, #298); в песочнице все реплики вслух.
        var board = view.Board.SelectMany(r => r.Cards).ToHashSet();
        return BotService.BuildMind(seat.Id, seat.Personality, new Dictionary<Guid, PlayerHistory>(),
            messages.Select(m => new BotService.MindMessage(m.Author, m.Round, m.Text, m.Cards, m.Notes, true)).ToList(), board, names);
    }
}
