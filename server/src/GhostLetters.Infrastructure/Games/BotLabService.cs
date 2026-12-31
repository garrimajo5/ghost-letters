using GhostLetters.Application;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Persistence;
using GhostLetters.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace GhostLetters.Infrastructure.Games;

public sealed record LabRow(string Category, IReadOnlyList<string> Cards);
public sealed record LabStatement(string From, string Text);
public sealed record LabEvidence(IReadOnlyDictionary<Guid, string> Players, IReadOnlyList<BotService.MindMessage> Reports, Guid? GameId = null);
public sealed record LabHint(int Round, IReadOnlyList<string> Cards);
public sealed record ReviewMessage(int Round, DateTimeOffset At, int? DurationMs, string Author, string Role, string Text,
    IReadOnlyList<string> Cards, IReadOnlyList<string> Notes);
public sealed record ReviewRow(string Category, IReadOnlyList<string> Cards, int Truth, int? Vote);
public sealed record ReviewSpeechEvent(DateTimeOffset At, string Bot, int Round, Guid Turn, int Attempt, string Stage, string Reason, string Action);
public sealed record ReviewRole(int Round, string Observer, string Stage, string Target, double? Black, string? Role,
    IReadOnlyList<string> Reasons, bool Reconstructed = false);
public sealed record GameReview(string Discussion, string Winner, int CorrectRows, IReadOnlyList<ReviewRow> Board, IReadOnlyList<LabHint> Hints,
    IReadOnlyList<ReviewMessage> Messages, IReadOnlyDictionary<string, string> Names, IReadOnlyList<ReviewSpeechEvent>? SpeechLog,
    IReadOnlyList<ReviewRole>? RoleHistory = null);

/// <param name="Players">Состав по правилам Озона (поле, раунды): 3–11.</param>
/// <param name="Seed">Номер раздачи; null — случайный.</param>
public sealed record LabDealRequest(int Players = 6, int? Seed = null);

/// <param name="Pool">Карты на руках у игроков — из них в партии приходят письма (кандидаты в подсказки).</param>
public sealed record LabDeal(int Seed, int Players, int Rounds, IReadOnlyList<LabRow> Board, IReadOnlyList<int> Truth,
    IReadOnlyList<string> Pool, IReadOnlyDictionary<string, string> Names);

/// <param name="Bots">Имена готовых характеров (Пуаро, Марпл…); пусто — все.</param>
public sealed record LabThinkRequest(IReadOnlyList<LabRow> Board, IReadOnlyList<LabHint> Hints, IReadOnlyList<int>? Truth = null,
    IReadOnlyList<string>? Bots = null, int Rounds = 4, IReadOnlyList<LabStatement>? Discussion = null, LabEvidence? Evidence = null, IReadOnlyList<string>? Summoned = null);

/// <summary>Как подсказка связана с картой глазами бота.</summary>
public sealed record LabLink(string Hint, double Similarity, string Why, double? BaseSimilarity = null, string? Competition = null);

/// <param name="Belief">Итоговая вероятность истины (как бот видит ряд).</param>
/// <param name="Rowwise">По каждому ряду отдельно — до общей теории.</param>
/// <param name="Theory">Общая теория (все подсказки вместе); null — теория выключена.</param>
public sealed record LabCard(string Card, double Belief, double Rowwise, double? Theory, double Evidence, IReadOnlyList<LabLink> Links);
public sealed record LabRowThought(string Category, int Vote, bool? Correct, IReadOnlyList<LabCard> Cards)
{
    public int? VoteBeforeTableOpinions { get; init; }
}
public sealed record LabThought(string Bot, string Color, string About, IReadOnlyList<LabRowThought> Rows,
    IReadOnlyList<string> TheoryBest, IReadOnlyList<string> Unexplained, int? Correct)
{
    /// <summary>Как лучшая версия бота читает каждую подсказку (на какую истину, прямо, повтором, парой…).</summary>
    public IReadOnlyDictionary<string, double> Suspects { get; init; } = new Dictionary<string, double>();
    public IReadOnlyList<HintExplanation> Explanations { get; init; } = [];
}
public sealed record LabResult(IReadOnlyList<LabThought> Bots, IReadOnlyDictionary<string, string> Names);
public sealed record LabSummonedSample(string Name, IReadOnlyList<string> Version, string? Text, string Provider, string Outcome);

/// <param name="Candidates">Письма, из которых выбирает Призрак (например, кандидаты раунда); пусто — любые карты пула.</param>
public sealed record LabSuggestRequest(IReadOnlyList<LabRow> Board, IReadOnlyList<int> Truth, IReadOnlyList<LabHint> Hints,
    IReadOnlyList<string> Candidates, int Round = 1, int Rounds = 4);
public sealed record LabSuggestion(string Card, bool Pick, double TrueMatch, double FalseMatch, string Reason);

/// <summary>Завершённая партия, перенесённая в лабораторию: поле, истина, подсказки и пул писем как были за столом.</summary>
public sealed record LabGame(Guid GameId, DateTimeOffset? FinishedAt, int Players, int Rounds, IReadOnlyList<LabRow> Board,
    IReadOnlyList<int> Truth, IReadOnlyList<LabHint> Hints, IReadOnlyList<string> Pool, IReadOnlyDictionary<string, string> Names, LabEvidence? Evidence = null);

/// <summary>
/// Лаборатория мыслей ботов: своя раскладка (вручную или раздачей), подсказки — и что о каждом ряде думает каждый
/// характер, без партии, речи и озвучки. Решения — те же функции, что за столом (журнал, общая теория, голос).
/// </summary>
public sealed class BotLabService(BotAdminService admins, CardCatalog catalog, CardTagStore tagStore, GhostLettersDbContext db)
{
    private static readonly Guid Ghost = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Me = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid[] Others = Enumerable.Range(1, 4).Select(i => new Guid($"00000000-0000-0000-0000-00000000010{i}")).ToArray();

    public async Task<IReadOnlyDictionary<string, string>> NamesAsync(Guid viewer, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var tags = await tagStore.LoadAsync(ct);
        var deck = await catalog.DeckAsync(LobbySettings.AllCardSets, ct);
        return deck.ToDictionary(c => c, c => tags.NameOf(c) ?? c);
    }

    public async Task<LabDeal> DealAsync(Guid viewer, LabDealRequest request, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var deck = await catalog.DeckAsync(LobbySettings.AllCardSets, ct);
        var tags = await tagStore.LoadAsync(ct);
        var seed = request.Seed ?? Random.Shared.Next();
        var s = new LobbySettings { RulesPreset = "ozon" }.ResolveForPlayers(request.Players);
        var ids = Enumerable.Range(0, request.Players).Select(i => new Guid($"00000000-0000-0000-0001-{i + 1:D12}")).ToList();
        GameState state;
        try
        {
            state = GameEngine.Create(Guid.NewGuid(), ids, new GameSettings
            {
                Rounds = s.Rounds, Discussion = DiscussionMode.FreeChat, Ranked = false, Columns = s.Columns,
                UseSecretRow = s.UseSecretRow, Roles = s.Roles,
            }, CardCatalog.WithoutDuplicateNames(deck, tags, seed).Order(StringComparer.Ordinal).ToList(), seed);
        }
        catch (GameRuleException e) { throw AppException.Validation(e.Message); }
        var rng = new Random(seed);
        var board = state.Board.Select(r => new LabRow(r.Category.ToString(), r.Cards.ToList())).ToList();
        var truth = board.Select(r => rng.Next(r.Cards.Count)).ToList();
        var pool = state.Players.Where(p => p.Role != Role.Ghost).SelectMany(p => p.Hand).Distinct().ToList();
        var names = board.SelectMany(r => r.Cards).Concat(pool).Distinct().ToDictionary(c => c, c => tags.NameOf(c) ?? c);
        return new LabDeal(seed, request.Players, state.TotalRounds, board, truth, pool, names);
    }

    /// <summary>Перенос завершённой партии в лабораторию: поле, истина, подсказки по раундам и пул писем игроков.</summary>
    public async Task<LabGame> GameAsync(Guid viewer, Guid gameId, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var game = await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gameId, ct)
            ?? throw AppException.NotFound("Партия не найдена.");
        if (!admins.IsAdmin(viewer) && game.Status != GameStatuses.Finished && game.Status != GameStatuses.Abandoned)
            throw AppException.Forbidden("В лабораторию можно перенести только завершённую партию.");
        var state = GameStore.Read(game);
        if (state.Truth is not { } truth || state.Board.Count == 0)
            throw AppException.Validation("В этой партии нет разгадки — перенести в лабораторию нельзя.");
        var tags = await tagStore.LoadAsync(ct);
        var board = state.Board.Select(r => new LabRow(r.Category.ToString(), r.Cards.ToList())).ToList();
        // Подсказки с реальными номерами раундов (0 — зацепка Призрака до первого раунда).
        var hints = state.Hints.Where(h => h.Cards.Count > 0).Select(h => new LabHint(h.Round, h.Cards.ToList())).ToList();
        var pool = state.Letters.Select(l => l.CardId)
            .Concat(state.Players.Where(p => p.Role != Role.Ghost).SelectMany(p => p.Hand))
            .Where(c => !state.Board.Any(r => r.Cards.Contains(c))).Distinct().ToList();
        var names = board.SelectMany(r => r.Cards).Concat(pool).Concat(hints.SelectMany(h => h.Cards)).Distinct()
            .ToDictionary(c => c, c => tags.NameOf(c) ?? c);
        var seats = state.Players.Where(p => p.Role != Role.Ghost).Select(p => p.Id).ToArray();
        var roster = await db.Users.AsNoTracking().Where(u => seats.Contains(u.Id)).Select(u => new { u.Id, u.Nickname, u.IsBot }).ToListAsync(ct);
        var players = roster.ToDictionary(u => u.Id, u => BotNames.Bare(u.Nickname));
        var humans = roster.Where(u => !u.IsBot).Select(u => u.Id).ToHashSet();
        var messages = await db.ChatMessages.AsNoTracking().Where(m => m.GameId == gameId && m.Channel == ChatChannels.Public &&
                m.AuthorId != null && seats.Contains(m.AuthorId.Value))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(m => new BotService.MindMessage(m.AuthorId!.Value, m.Round, m.Text, m.CardIds, m.CardNotes, true)).ToListAsync(ct);
        var reports = messages.Select(m => BotService.ReadStatement(m, humans.Contains(m.Author), state, tags)).ToList();
        reports.AddRange(state.Table.Claims.Where(c => players.ContainsKey(c.Author)).Select(c => new BotService.MindMessage(c.Author, c.Round, null, [c.Card], ["кидал эту"], true)));
        return new LabGame(game.Id, game.FinishedAt, state.Players.Count, state.TotalRounds, board, truth.ToList(), hints, pool, names, new(players, reports, gameId));
    }

    public async Task<GameReview> ReviewAsync(Guid gameId, Guid viewer, CancellationToken ct)
    {
        var game = await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gameId &&
            (g.Status == GameStatuses.Finished || g.Status == GameStatuses.Abandoned), ct);
        if (game is null) throw AppException.NotFound("Завершённая партия с таким кодом не найдена.");
        var state = GameStore.Read(game);
        if (state.Result is not { } result || state.Truth is not { } truth)
            throw AppException.NotFound("У партии нет результата.");
        var board = state.Board.Select((r, i) => new ReviewRow(r.Category.ToString(), r.Cards, truth[i],
            state.VoteOutcomes.LastOrDefault(o => o.Kind == VoteStageKind.Row && o.Row == i)?.Column)).ToList();
        var hints = state.Hints.Select(h => new LabHint(h.Round, h.Cards)).ToList();
        var publicMessages = await (from m in db.ChatMessages.AsNoTracking()
            join u in db.Users on m.AuthorId equals u.Id
            where m.GameId == gameId && m.Channel == ChatChannels.Public
            orderby m.CreatedAt, m.Id
            select new { u.Id, u.Nickname, m.Round, m.Text, m.CardIds, m.CardNotes, m.CreatedAt, m.BotTextSource,
                Duration = db.MediaFiles.Where(f => f.Id == m.MediaId).Select(f => (int?)f.DurationMs).FirstOrDefault() }).ToListAsync(ct);
        var roles = state.Players.ToDictionary(p => p.Id, p => p.Role.ToString());
        var tags = await tagStore.LoadAsync(ct);
        var messages = publicMessages.Select(m => new ReviewMessage(m.Round, m.CreatedAt, m.Duration, m.Nickname, roles.GetValueOrDefault(m.Id, ""),
            m.BotTextSource is null && Bots.SummonedBot.Find(m.Id) is null ? m.Text ?? "" :
                Speech.SpeechCardIds.Render(Bots.SummonedSpeech.ForDisplay(m.Id, m.Text) ?? "", tags.NameOf), m.CardIds, m.CardNotes)).ToList();
        var names = board.SelectMany(r => r.Cards).Concat(hints.SelectMany(h => h.Cards)).Concat(messages.SelectMany(m => m.Cards))
            .Distinct().ToDictionary(c => c, c => tags.NameOf(c) ?? c);
        var speechLog = admins.IsAdmin(viewer)
            ? await (from entry in db.BotSpeechLog.AsNoTracking()
                     join u in db.Users on entry.BotId equals u.Id
                     where entry.GameId == gameId
                     orderby entry.Id
                     select new ReviewSpeechEvent(entry.CreatedAt, u.Nickname, entry.Round, entry.TurnId,
                         entry.Attempt, entry.Stage, entry.Reason, entry.Action)).ToListAsync(ct)
            : null;
        var history = admins.CanUseLab(viewer) ? await RoleHistoryAsync(state, tags, publicMessages.Select((m, i) => (m, i))
            .Where(x => game.FinishedAt is null || x.m.CreatedAt <= game.FinishedAt)
            .Select(x => new BotService.MindMessage(x.m.Id, x.m.Round, messages[x.i].Text, x.m.CardIds, x.m.CardNotes, true)).ToList(), ct) : null;
        return new(state.Settings.Discussion.ToString(), result.Side.ToString(), result.CorrectRows, board, hints, messages, names, speechLog, history);
    }

    private async Task<List<ReviewRole>> RoleHistoryAsync(GameState state, CardTags tags, List<BotService.MindMessage> messages,
        CancellationToken ct)
    {
        var ids = state.Players.Select(p => p.Id).ToArray();
        var roster = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Nickname, u.IsBot }).ToListAsync(ct);
        var names = roster.ToDictionary(u => u.Id, u => u.Nickname);
        var bots = roster.Where(u => u.IsBot).Select(u => u.Id).ToArray();
        var profiles = state.RoleSnapshots.Count > 0 ? [] :
            await db.BotProfiles.AsNoTracking().Where(p => bots.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, ct);
        var traits = state.RoleSnapshots.Count > 0 ? [] : bots.ToDictionary(id => id, id => (SummonedBot.Find(id)?.Traits ??
            BotAdminService.Personality(profiles.GetValueOrDefault(id) ?? new BotProfile { UserId = id })).ForGame(state.Id, id));
        return ReviewRoles(state, tags, names, traits, messages, ct);
    }

    public static List<ReviewRole> ReviewRoles(GameState state, CardTags tags, IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, BotPersonality> bots, List<BotService.MindMessage> messages, CancellationToken ct)
    {
        var history = new List<ReviewRole>();
        string Name(Guid id) => names.GetValueOrDefault(id, "Игрок");
        void Add(BotRoleSnapshot snapshot, bool reconstructed)
        {
            foreach (var e in snapshot.Estimates)
                history.Add(new(snapshot.Round, Name(snapshot.Observer), snapshot.Stage, Name(e.Target), e.Black,
                    e.KnownRole?.ToString(), e.Reasons, reconstructed));
        }
        foreach (var snapshot in state.RoleSnapshots) Add(snapshot, false);
        // Old games lack decision snapshots. Rebuild a round-limited view, never
        // GameProjection.For(finished), which would reveal everyone's roles and the answer.
        if (state.RoleSnapshots.Count == 0 && state.Board.Count > 0)
        {
            var board = state.Board.Select(r => new BoardRowView(r.Category, r.Cards)).ToList();
            var cards = board.SelectMany(r => r.Cards).ToHashSet();
            for (var round = 1; round <= state.Round; round++)
            {
                var hints = state.Hints.Where(h => h.Round <= round).Select(h => new HintGroupView(h.Round, h.Cards)).ToList();
                var visible = new GameState { Board = state.Board, Hints = state.Hints.Where(h => h.Round <= round).ToList() };
                var reports = messages.Where(m => m.Public && m.Round <= round && names.ContainsKey(m.Author))
                    .Select(m => BotService.ReadStatement(m, !bots.ContainsKey(m.Author), visible, tags)).ToList();
                reports.AddRange(state.Table.Claims.Where(c => c.Round <= round)
                    .Select(c => new BotService.MindMessage(c.Author, c.Round, null, [c.Card], ["кидал эту"], true)));
                foreach (var observer in state.Players.Where(p => p.Role != Role.Ghost && bots.ContainsKey(p.Id)))
                {
                    ct.ThrowIfCancellationRequested();
                    var players = state.Players.Select(p => new PlayerInfoView(p.Id, p.Seat, p.Role == Role.Ghost,
                        GameProjection.RoleDuringPlay(observer, p), false, 0)).ToList();
                    var own = state.Letters.Where(l => l.Round <= round && l.From == observer.Id)
                        .Select(l => new MyLetterView(l.Round, l.CardId, l.Revealed)).ToList();
                    var view = new PlayerView(state.Id, 1, Phase.Discussion, round, state.TotalRounds, state.Settings.Discussion,
                        board, hints, 0, players, new(observer.Id, observer.Role, [], own), null, 0, null, null, null, null, [], [], null);
                    var mind = BotService.BuildMind(observer.Id, bots[observer.Id], new Dictionary<Guid, PlayerHistory>(), reports, cards, names);
                    if (BotPlayer.RoleSnapshot(view, tags, mind, "Обсуждение") is { } snapshot) Add(snapshot, true);
                }
            }
        }
        foreach (var m in messages.Where(m => m.Public && names.ContainsKey(m.Author) && !string.IsNullOrWhiteSpace(m.Text)))
        {
            foreach (var a in AccusationReader.Read(m.Author, m.Text, names))
                history.Add(new(m.Round, Name(m.Author), "Подозрение в чате", Name(a.Target), null,
                    a.Strength >= 1 ? nameof(Role.Killer) : null, [m.Text!]));
            foreach (var claim in PublicRoleClaims.Read([(m.Author, m.Text!)]))
                history.Add(new(m.Round, Name(m.Author), "Заявление о себе", Name(m.Author), null, claim.Value.ToString(), [m.Text!]));
        }
        foreach (var v in state.VoteRecords)
            if (v.Suspect is { } suspect)
                history.Add(new(state.Round, Name(v.Voter), "Голос за арест", Name(suspect), null, null,
                    [$"Этап {v.Stage + 1} · голосование {v.Attempt}"]));
        if (state.Hunt is { Target: { } target, Guess: { } guess } && state.Players.Find(p => p.Role == Role.Killer) is { } killer)
            history.Add(new(state.Round, Name(killer.Id), "Охота", Name(target), null, guess.ToString(), ["Выбор роли при охоте"]));
        return history;
    }

    public async Task<LabResult> ThinkAsync(Guid viewer, LabThinkRequest request, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var tags = await tagStore.LoadAsync(ct);
        return Think(request, tags, await ReplayLettersAsync(request, ct));
    }

    public async Task<LabSummonedSample> PreviewAsync(Guid viewer, Guid character, LabThinkRequest request, SummonedSession session, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var bot = SummonedBot.Find(character) ?? throw AppException.NotFound("Призванный не найден.");
        var tags = await tagStore.LoadAsync(ct);
        var lab = Think(request with { Truth = null, Bots = [bot.Name], Summoned = null }, tags, await ReplayLettersAsync(request, ct));
        var thought = lab.Bots.Single();
        var version = thought.Rows.Select(r => lab.Names[r.Cards[r.Vote].Card]).ToList();
        // Sample what to discuss from this character's own probable cards. Keep the
        // draw reproducible when comparing voices or replaying the same board.
        var focusSeed = bot.Number;
        foreach (var id in request.Board.SelectMany(r => r.Cards).Concat(request.Hints.SelectMany(h => h.Cards)))
            foreach (var ch in id) focusSeed = unchecked(31 * focusSeed + ch);
        var random = new Random(focusSeed);
        var ranked = thought.Rows.Select(r => r.Cards[r.Vote])
            .Select(c => (Card: c, Weight: c.Belief * (c.Links.FirstOrDefault()?.Similarity ?? 0)))
            .OrderByDescending(x => x.Weight).ThenByDescending(x => x.Card.Belief).ToArray();
        var pick = random.NextDouble() * ranked.Sum(x => x.Weight);
        var focus = ranked[0].Card;
        foreach (var (card, weight) in ranked)
        {
            pick -= weight;
            if (pick <= 0) { focus = card; break; }
        }
        var support = focus.Links.FirstOrDefault();
        var table = new { chosen = lab.Names[focus.Card], openedLetter = support is null ? null : lab.Names[support.Hint],
            reason = support?.Why, probability = Math.Round(focus.Belief, 2), suspects = thought.Suspects };
        var draft = (support is null ? $"Я пока только предполагаю: {table.chosen}." :
            $"Письмо «{table.openedLetter}» подсказывает «{table.chosen}»: {table.reason}.") + "\n" + string.Join(", ", version);
        var current = request.Hints.Where(h => h.Cards.Count > 0).MaxBy(h => h.Round);
        var links = thought.Explanations.Where(e => e.Round == current?.Round && e.Card is not null &&
            thought.Rows.Any(r => r.Cards[r.Vote].Card == e.Card)).ToList();
        string[] visible = support is null ? [focus.Card] : [focus.Card, support.Hint];
        SummonedSpeech.Focus? plannedFocus = null;
        if (links.Count > 1)
        {
            var reading = tags.AtBoard(Board(request.Board), bot.Traits, request.Hints.Select(h => new HintGroupView(h.Round,h.Cards)).ToList(),
                current?.Round ?? 0);
            draft = string.Join("\n", links.Select(e => $"Письмо «{lab.Names[e.Hint]}» подсказывает «{lab.Names[e.Card!]}»: {reading.Explain(e.Hint, e.Card!)}."));
            var refs = links.SelectMany(e => new SummonedSpeech.ReferencedCard[] {
                new(e.Hint, lab.Names[e.Hint], e.Round), new(e.Card!, lab.Names[e.Card!], null)
            }).DistinctBy(c => c.Id).ToArray();
            plannedFocus = new(draft, refs) { Readings = links.Select(e => new SummonedSpeech.Reading(e.Hint, e.Card!)).ToArray() };
            visible = refs.Select(c => c.Id).ToArray();
        }
        var discussion = request.Discussion ?? [];
        if (discussion.Count > 16 || discussion.Any(s => s is null || string.IsNullOrWhiteSpace(s.From) || s.From.Length > 80 ||
                string.IsNullOrWhiteSpace(s.Text) || s.Text.Length > 600))
            throw AppException.Validation("Для пробы можно передать до 16 реплик по 600 символов с именами авторов.");
        if (plannedFocus is null && support is not null && discussion.Any(s => s.From != bot.Name &&
            new[] { support.Hint, focus.Card }.All(id => tags.NamesOf(id).Any(name =>
                Speech.SpeechCues.NamesCard(SummonedSpeech.HeardWords(null, s.Text), name)))))
        {
            var round = request.Hints.First(h => h.Cards.Contains(support.Hint)).Round;
            plannedFocus = new(draft.Split('\n')[0], [new(support.Hint, lab.Names[support.Hint], round),
                new(focus.Card, lab.Names[focus.Card], null)]) { Readings = [new(support.Hint, focus.Card)] };
        }
        object sampleTable = plannedFocus is null ? table : new { version, roundReadings = draft.Split('\n'), suspects = thought.Suspects };
        var (words, result) = await session.PreviewAsync(bot, sampleTable, tags,
            visible, draft, discussion, ct, plannedFocus);
        return new(bot.Name, version, words?.Split(SummonedSpeech.ReportSeparator, 2)[0], result.Provider, result.Outcome);
    }

    public async Task<IReadOnlyList<LabSuggestion>> SuggestAsync(Guid viewer, LabSuggestRequest request, CancellationToken ct)
    {
        admins.RequireLab(viewer);
        var tags = await tagStore.LoadAsync(ct);
        return Suggest(request, tags);
    }

    private static List<BoardRowView> Board(IReadOnlyList<LabRow> rows)
    {
        if (rows.Count == 0 || rows.Count > 5 || rows.Any(r => r.Cards.Count is < 2 or > 8))
            throw AppException.Validation("Поле: от 1 до 5 рядов, в ряду от 2 до 8 карт.");
        if (rows.SelectMany(r => r.Cards).Distinct().Count() != rows.Sum(r => r.Cards.Count))
            throw AppException.Validation("Карты на поле повторяются.");
        return rows.Select(r => new BoardRowView(Enum.TryParse<Category>(r.Category, out var c) ? c
            : throw AppException.Validation("Неизвестный ряд: " + r.Category), r.Cards)).ToList();
    }

    private static List<PlayerInfoView> Players(Role me) =>
    [
        new(Ghost, 0, true, Role.Ghost, false, 5),
        new(Me, 1, false, me, false, 5),
        .. Others.Select((id, i) => new PlayerInfoView(id, i + 2, false, null, false, 5)),
    ];

    private static Dictionary<Guid, string> Names() =>
        new[] { Ghost, Me }.Concat(Others).Select((id, i) => (id, i == 0 ? "Призрак" : $"Игрок {i}")).ToDictionary(x => x.id, x => x.Item2);

    /// <summary>Мысли каждого характера о рядах: вероятности, теория, голос и связи подсказок с картами.</summary>
    private async Task<IReadOnlyList<LetterRecord>> ReplayLettersAsync(LabThinkRequest request, CancellationToken ct)
    {
        if (request.Evidence?.GameId is not Guid id) return [];
        var game = await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id && g.Status == GameStatuses.Finished, ct);
        return game is null ? [] : GameStore.Read(game).Letters;
    }

    public static LabResult Think(LabThinkRequest request, CardTags tags, IReadOnlyList<LetterRecord>? replayLetters = null)
    {
        var board = Board(request.Board);
        var boardSet = board.SelectMany(r => r.Cards).ToHashSet();
        var hints = request.Hints.Where(h => h.Cards.Count > 0)
            .Select(h => new HintGroupView(h.Round, h.Cards.Where(c => !boardSet.Contains(c)).Distinct().ToList())).ToList();
        var round = Math.Clamp(hints.Select(h => h.Round).DefaultIfEmpty(1).Max(), 1, Math.Max(1, request.Rounds));
        var presets = BotPresets.All.Where(p => request.Bots is not { Count: > 0 } b || b.Contains(p.Name))
            .Concat(SummonedBot.All.Where(b => request.Bots?.Contains(b.Name) == true || request.Summoned?.Contains(b.Name) == true)
                .Select(b => (b.Name, Color: b.Card.AvatarColor, b.About, P: b.Traits))).ToList();
        var hintCards = hints.SelectMany(h => h.Cards).Distinct().ToList();
        var evidence = request.Evidence;
        if (evidence?.Reports is { Count: > 0 } reported)
            round = Math.Clamp(Math.Max(round, reported.Max(m => m.Round)), round, Math.Max(round, request.Rounds));
        if (evidence is not null && (evidence.Players.Count is < 1 or > 11 || evidence.Reports.Count > 512 ||
            evidence.Reports.Any(m => !m.Public || !evidence.Players.ContainsKey(m.Author) || m.Cards.Count > 64 || m.Notes.Count > 64)))
            throw AppException.Validation("Некорректная история проверок.");
        var thoughts = new List<LabThought>();
        foreach (var preset in presets)
        {
            var p = preset.P.Clamped();
            var observer = evidence?.Players.FirstOrDefault(e => e.Value == preset.Name).Key ?? Guid.Empty;
            var me = observer == Guid.Empty ? Me : observer;
            var seatNames = evidence?.Players ?? Names();
            List<PlayerInfoView> players = evidence is null ? Players(Role.Detective) : [
                new(Ghost, 0, true, Role.Ghost, false, 5), new(me, 1, false, Role.Detective, false, 5),
                .. seatNames.Keys.Where(id => id != me && id != Ghost).Select((id, i) => new PlayerInfoView(id, i + 2, false, null, false, 5)) ];
            var reports = evidence?.Reports.Where(m => m.Round <= round).ToList() ?? [];
            var opened = hints.SelectMany(h => h.Cards.Select(c => (h.Round, c))).ToHashSet();
            var own = (replayLetters ?? []).Where(l => l.From == me && SummonedBot.Find(me)?.Name == preset.Name && l.Round <= round && !boardSet.Contains(l.CardId))
                .Select(l => new MyLetterView(l.Round, l.CardId, opened.Contains((l.Round, l.CardId)))).ToList();
            var view = new PlayerView(evidence?.GameId ?? Guid.Empty, 1, Phase.Discussion, round, Math.Max(round, request.Rounds), DiscussionMode.FreeChat,
                board, hints, 0, players, new MeView(me, Role.Detective, [], own), null, 0, null, null, null, null, [], [], null);
            var mind = BotService.BuildMind(me, p, new Dictionary<Guid, PlayerHistory>(), reports, boardSet, seatNames);
            var reading = tags.AtTable(view, p);
            var journal = BotPlayer.Journal(view, tags, mind)!;
            var theory = BotPlayer.Theory(view, tags, mind);
            var privateVotes = new List<int>();
            var votes = BotPlayer.Plan(view, tags, mind, new Random(1), votesBeforeDiscussionInfluence: privateVotes);
            var rows = board.Select((r, i) =>
            {
                bool? ok = request.Truth is { } t && i < t.Count ? votes[i] == t[i] : null;
                var cards = r.Cards.Select(c => new LabCard(c, journal.Truth.GetValueOrDefault(c),
                    theory?.Before.GetValueOrDefault(c) ?? journal.Truth.GetValueOrDefault(c), theory?.Truth.GetValueOrDefault(c),
                    journal.Evidence.GetValueOrDefault(c),
                    hintCards.Select(h => (Hint:h, Score:reading.Similarity(h,c))).Where(l => l.Score >= .05)
                        .OrderByDescending(l => l.Score).Take(3).Select(l => new LabLink(l.Hint,l.Score,reading.Explain(l.Hint,c),
                            reading.BaseSimilarity(l.Hint,c),reading.Competition(l.Hint,c))).ToList())).ToList();
                return new LabRowThought(r.Category.ToString(), votes[i], ok, cards) { VoteBeforeTableOpinions = privateVotes[i] };
            }).ToList();
            thoughts.Add(new LabThought(preset.Name, preset.Color, preset.About, rows, theory?.Best ?? [], theory?.Unexplained ?? [],
                request.Truth is null ? null : rows.Count(r => r.Correct == true)) { Explanations = theory?.Explanations ?? [],
                    Suspects = journal.Black.Where(x => x.Key != me && x.Key != Ghost && seatNames.ContainsKey(x.Key))
                        .GroupBy(x => seatNames[x.Key]).ToDictionary(g => g.Key, g => g.Max(x => x.Value)) });
        }
        var names = boardSet.Concat(hintCards).ToDictionary(c => c, c => tags.NameOf(c) ?? c);
        return new LabResult(thoughts, names);
    }

    /// <summary>Что открыл бы Призрак-бот из кандидатов: те же правила, что за столом, с причиной по каждому письму.</summary>
    public static IReadOnlyList<LabSuggestion> Suggest(LabSuggestRequest request, CardTags tags)
    {
        var board = Board(request.Board);
        if (request.Truth.Count != board.Count || request.Truth.Select((t, i) => t < 0 || t >= board[i].Cards.Count).Any(x => x))
            throw AppException.Validation("Истина задана не для каждого ряда.");
        var boardSet = board.SelectMany(r => r.Cards).ToHashSet();
        var candidates = request.Candidates.Where(c => !boardSet.Contains(c)).Distinct().ToList();
        if (candidates.Count == 0) throw AppException.Validation("Нет писем-кандидатов.");
        var hints = request.Hints.Where(h => h.Cards.Count > 0).Select(h => new HintGroupView(h.Round, h.Cards)).ToList();
        var round = Math.Clamp(request.Round, 1, Math.Max(1, request.Rounds));
        var view = new PlayerView(Guid.NewGuid(), 1, Phase.GhostPick, round, Math.Max(round, request.Rounds), DiscussionMode.FreeChat,
            board, hints, 0, Players(Role.Detective), new MeView(Ghost, Role.Ghost, [], []), request.Truth, candidates.Count, candidates,
            null, null, null, [], [], null);
        var mind = BotService.BuildMind(Ghost, BotPersonality.Default, new Dictionary<Guid, PlayerHistory>(), [], boardSet, Names());
        var picked = GhostCluePolicy.Choose(view, tags, mind, candidates).ToHashSet();
        return candidates.Select(c => (c, a: GhostCluePolicy.Assess(view, tags, mind, c)))
            .Select(x => new LabSuggestion(x.c, picked.Contains(x.c), x.a.TrueMatch, x.a.FalseMatch, x.a.Reason))
            .OrderByDescending(s => s.Pick).ThenByDescending(s => s.TrueMatch - s.FalseMatch).ToList();
    }
}
