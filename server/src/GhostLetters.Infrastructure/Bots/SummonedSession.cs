using System.Text.Json;
using System.Text.Encodings.Web;
using GhostLetters.Domain.Game;
using GhostLetters.Domain.Roles;
using GhostLetters.Infrastructure.Games;
using GhostLetters.Infrastructure.Persistence;
using GhostLetters.Infrastructure.Persistence.Entities;
using GhostLetters.Infrastructure.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Bots;

public sealed class SummonedSession(GhostLettersDbContext db, SpeechWriter writer, ILogger<SummonedSession> logger, SpeechFailureLog failures)
{
    public sealed record Decision(GameCommand Command, string? Memory = null, bool FromModel = false);
    // This JSON is text for a language model. Keep Russian labels readable in its context window.
    private static readonly JsonSerializerOptions PromptJson = new(GameJson.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string Describe<T>(T value) => JsonSerializer.Serialize(value, PromptJson);

    private async Task<SummonedProfile> ProfileAsync(SummonedBot bot, CancellationToken ct) =>
        bot.Profile(await db.SummonedPersonas.AsNoTracking().FirstOrDefaultAsync(p => p.Id == bot.Id, ct));

    public async Task<Decision> ChooseAsync(SummonedBot bot, PlayerView view, CardTags tags, GameCommand proposed, CancellationToken ct, BotMind? mind = null)
    {
        var choices = Options(view, proposed, tags, bot.Traits, mind);
        proposed = choices[0];
        var finalBallot = proposed is CastVote { Suspect: not null };
        if (choices.Count < 2 && !finalBallot) return new(proposed);
        if (!writer.Enabled)
        {
            Trace(view, bot, "move", "disabled", "fallback");
            return new(proposed);
        }
        var (messages, _) = await ContextAsync(bot, view, tags, privateTurn: true, [], ct);
        if (proposed is SendLetter && view.Me?.Role is Role.Detective or Role.Witness)
            messages.Add(new("user", "Выбери полезную проверку. Учти свои прошлые письма и публичные проверки других игроков. " +
                "Если письмо откроют, какую версию это подтвердит? Если оно исчезнет, какие карты станут менее вероятны? " +
                "Не повторяй проверку без нового основания. При равной пользе бери вариант 0 — он учитывает твоё место за столом."));
        if (finalBallot)
            messages.Add(new("user", "Ты уже взвесил проверки, подозрения и интересы роли и выбрал, за кого проголосовать. Зафиксируй причину выбора в memory для следующей партии. Единственный ход — твой бюллетень, choice=0."));
        messages.Add(new("user", "Выбери ход ради победы своей роли. У смысловых связей карт приоритет над цветом и формой. " +
            "Верни только JSON: choice — целый индекс, memory — короткая личная запись о ситуации, своём замысле и впечатлениях об игроках. " +
            "Обнови прошлую запись, сохрани важное. Не выдавай догадки за факты. Ход: " + proposed.GetType().Name +
            ". Варианты: " + Describe(choices.Select((c, i) => new { i, move = (object)c }))));
        var reply = await writer.ContinueAsync(messages, ct, SessionTask.Decision);
        var answer = reply.Text;
        if (string.IsNullOrEmpty(answer))
        {
            Trace(view, bot, "move", reply.Outcome, "fallback");
            return new(proposed);
        }
        try
        {
            using var json = JsonDocument.Parse(UnwrapJson(answer));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("choice", out var index) &&
                index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i) && i >= 0 && i < choices.Count)
            {
                var note = root.TryGetProperty("memory", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                Trace(view, bot, "move", reply.Outcome, string.IsNullOrWhiteSpace(note) ? "accepted_no_memory" : "accepted");
                return new(choices[i], string.IsNullOrWhiteSpace(note) ? null : Clip(note, 800), FromModel: true);
            }
            Trace(view, bot, "move", reply.Outcome, "invalid_choice");
        }
        catch (JsonException)
        {
            Trace(view, bot, "move", reply.Outcome, answer.StartsWith("```", StringComparison.Ordinal) ? "markdown_fence" : "invalid_json");
        }
        return new(proposed);
    }

    public static IReadOnlyList<GameCommand> Options(PlayerView view, GameCommand proposed, CardTags? tags = null, BotPersonality? personality = null, BotMind? mind = null)
    {
        if (proposed is SendLetter send && tags is not null && BotTuning.Current.Probe && !BotTuning.Current.LetterModel &&
            view.Me?.Role is Role.Detective or Role.Witness)
        {
            var checks = BotPlayer.ProbeOptions(view, tags, mind ?? BotMind.Neutral with { Personality = personality ?? BotPersonality.Default }, send.CardIds.Count);
            if (checks.Count > 0) return checks;
        }
        var choices = Choices(view, proposed).Prepend(proposed)
            .DistinctBy(c => JsonSerializer.Serialize(c, c.GetType(), GameJson.Options)).ToList();
        if (proposed is RevealHints plan && choices.Count > 1 && tags is not null && view.Truth is { } truth)
        {
            var ghost = new LetterReading(view, tags.AtTable(view, personality).Similarity, view.Round);
            var real = view.Board.Select((row, r) => row.Cards[truth[r]]).ToHashSet();
            // Keep the planner's strong signals. The character may still withhold a
            // genuinely ambiguous letter, provided it preserves the intended number of rows.
            var shown = view.Hints.SelectMany(h => h.Cards);
            var needed = plan.CardIds.Where(h =>
            {
                var yes = real.Max(c => ghost.Match(h, c));
                var no = view.Board.SelectMany(r => r.Cards).Where(c => !real.Contains(c)).Select(c => ghost.Match(h, c)).DefaultIfEmpty().Max();
                return yes >= .18 && yes - no >= .08 || ghost.ThemeGain(truth, h, shown.Concat(plan.CardIds.Where(c => c != h))) > 0;
            }).ToArray();
            return choices.Cast<RevealHints>().Where(move => needed.All(move.CardIds.Contains)).Cast<GameCommand>().ToList();
        }
        if (proposed is not SendLetter || choices.Count < 2 || tags is null ||
            view.Me?.Role.IsDetectiveTeam() != true) return choices;

        var reading = tags.AtTable(view, personality);
        var minimum = GhostCluePolicy.PlausibleMatch((personality ?? BotPersonality.Default).Risk);
        var context = new LetterReading(view, reading.Similarity, view.Round);
        var useful = view.Me.Hand.Where(letter => context.Top(letter) >= minimum).ToHashSet();
        // For two-letter turns, keep a required filler when the hand offers only one useful check.
        var letters = choices.Cast<SendLetter>().ToList();
        var best = letters.Max(move => move.CardIds.Count(useful.Contains));
        return letters.Where(move => move.CardIds.Count(useful.Contains) == best).Cast<GameCommand>().ToList();
    }

    private static IEnumerable<GameCommand> Choices(PlayerView view, GameCommand proposed)
    {
        var hand = view.Me!.Hand;
        return proposed switch
        {
            // These plans use private truth and, for the killer team, the history
            // of public claims. An arbitrary hand card can expose a previous lie.
            SendLetter when view.Me.Role == Role.Ghost || view.Me.Role.IsKillerTeam() => [],
            SendLetter { CardIds.Count: 1 } => hand.Select(c => new SendLetter([c])),
            SendLetter { CardIds.Count: 2 } => hand.SelectMany((c, i) => hand.Skip(i + 1).Select(d => new SendLetter([c, d]))),
            Discard => hand.Select(c => new Discard(c)).Append(new Discard(null)),
            // The Ghost's planner already compared the truth with every decoy on the board.
            // The character may withhold a risky clue, including the optional opening clue.
            GiveFirstClue => [new GiveFirstClue(null)],
            RevealHints r => r.CardIds.Select(c => new RevealHints([c]))
                .Concat(r.CardIds.Select(c => new RevealHints(r.CardIds.Where(x => x != c).ToList()))).Append(new RevealHints([])),
            // The ballot already includes the character's role, eligible candidates, checks and public testimony.
            CastVote => [],
            ChooseTruth t => ChangedRows(view, t.Columns).Select(cols => new ChooseTruth(cols)),
            NameTruth t => ChangedRows(view, t.Columns).Select(cols => new NameTruth(cols)),
            TeamSuggest { Columns: { } cols } => ChangedRows(view, cols).Select(c => new TeamSuggest(c)),
            HuntPick => view.Players.Where(p => BotPlayer.HuntCandidate(view, p))
                .SelectMany(p => (view.HuntRoles ?? []).Select(role => new HuntPick(p.Id, role))),
            BlackmailerPick => view.Players.Where(p => BotPlayer.HuntCandidate(view, p)).Select(p => new BlackmailerPick(p.Id)),
            _ => [],
        };
    }

    private static string UnwrapJson(string answer)
    {
        var lines = answer.Split('\n');
        if (lines.Length >= 3 && lines[^1].Trim() == "```" &&
            (lines[0].Trim() == "```" || lines[0].Trim().Equals("```json", StringComparison.OrdinalIgnoreCase)))
            return string.Join('\n', lines[1..^1]);
        return answer;
    }

    private static IEnumerable<int[]> ChangedRows(PlayerView view, IReadOnlyList<int> columns)
    {
        for (var r = 0; r < columns.Count; r++)
        for (var c = 0; c < view.Board[r].Cards.Count; c++)
        {
            if (columns[r] == c) continue;
            var option = columns.ToArray();
            option[r] = c;
            yield return option;
        }
    }

    public async Task<(string? Text, string Source)> SpeakAsync(SummonedBot bot, PlayerView view, CardTags tags, SendChatRequest request, CancellationToken ct, bool answering = false)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) return (null, "game_line");
        if (!writer.Enabled)
        {
            Trace(view, bot, "speech", "disabled", "fallback");
            await failures.RecordAsync(view.GameId, bot.Id, view.Round, Guid.NewGuid(), 1, "generation", "disabled", "fallback", ct);
            return (null, "fallback:disabled");
        }
        var team = request.Channel == ChatChannels.KillerTeam;
        List<(string Speaker, string Words)> testimony = [];
        var profile = await ProfileAsync(bot, ct);
        var (messages, cards) = await ContextAsync(bot, view, tags, team, request.CardIds ?? [], ct, testimony, profile);
        var heard = await db.ChatMessages.AsNoTracking().Where(m => m.GameId == view.GameId && m.AuthorId != null &&
                (m.Channel == ChatChannels.Public || team && m.Channel == ChatChannels.KillerTeam))
            .Select(m => m.AuthorId!.Value).Distinct().ToListAsync(ct);
        var silentIds = view.Players.Select(p => p.Id).Except(heard).Where(id => id != bot.Id).ToList();
        var silent = await db.Users.Where(u => silentIds.Contains(u.Id)).Select(u => u.Nickname).ToListAsync(ct);
        var table = new { board = view.Board, hints = view.Hints, attached = request.CardIds };
        var (words, result) = await WriteLineAsync(bot, profile, messages, cards, table, request, team, silent.Select(BotNames.Bare).ToArray(), testimony, ct, view, answering: answering);
        Trace(view, bot, "speech", result.Provider, result.Outcome);
        return (words, result.Outcome == "accepted" ? "model" : $"fallback:{result.Reason}");
    }

    public async Task<(string? Words, (string Provider, string Outcome) Result)> PreviewAsync(SummonedBot bot,
        object table, CardTags tags, IEnumerable<string> visibleIds, string draft, IReadOnlyList<LabStatement> discussion, CancellationToken ct, SummonedSpeech.Focus? plannedFocus = null)
    {
        var profile = await ProfileAsync(bot, ct);
        var cards = CardFacts(tags, visibleIds);
        List<SessionMessage> messages = [new("system", profile.SystemPrompt),
            new("user", Describe(new { session = new { bot = bot.Id, laboratory = true }, role = "Детектив", table, cards }))];
        List<(string Speaker, string Words)> testimony = [];
        foreach (var statement in discussion)
        {
            if (statement.From == bot.Name) messages.Add(new("assistant", statement.Text));
            else
            {
                var heard = SummonedSpeech.HeardWords(null, statement.Text);
                messages.Add(new("user", Describe(new { from = statement.From, text = heard })));
                if (heard.Length > 0) testimony.Add((statement.From, heard));
            }
        }
        var silent = SummonedBot.All.Select(b => b.Name).Where(n => n != bot.Name && !testimony.Any(t => t.Speaker == n)).ToList();
        var (words, result) = await WriteLineAsync(bot, profile, messages, cards, table, new SendChatRequest(ChatChannels.Public, draft, null, null), false, silent, testimony, ct, plannedFocus: plannedFocus);
        return (words is null ? null : RussianGender.Speaker(SpeechCues.Plain(SpeechCardIds.Render(words, tags.NameOf)), !bot.Male), (result.Provider, result.Outcome));
    }

    private async Task<(string? Words, (string Provider, string Outcome, string Reason) Result)> WriteLineAsync(
        SummonedBot bot, SummonedProfile profile, List<SessionMessage> messages, JsonElement cardFacts, object table, SendChatRequest request, bool team, IReadOnlyList<string> silent,
        IReadOnlyList<(string Speaker, string Words)> testimony, CancellationToken ct, PlayerView? view = null, SummonedSpeech.Focus? plannedFocus = null, bool answering = false)
    {
        var draft = request.Text!;
        var report = draft.Contains('\n');
        var leadWithObservation = report && bot.LeadsWithObservation;
        var claimedLetter = request.CardIds?.Where((_, i) => request.CardNotes?.ElementAtOrDefault(i)?.StartsWith("кидал", StringComparison.OrdinalIgnoreCase) == true).FirstOrDefault();
        var focus = plannedFocus ?? SummonedSpeech.DiscussionFocus(draft, view?.Board ?? [], view?.Hints ?? [], view?.Round ?? 0, bot.Number, claimedLetter,
            finalOverview: view is not null && view.Round >= view.TotalRounds);
        if (view is not null && request.CardIds is { Count: > 0 } ids && request.CardNotes is { } notes)
            focus = SummonedSpeech.WithAttachedClue(focus, view.Board, view.Hints, ids, notes);
        answering |= draft.Contains(", отвечаю", StringComparison.OrdinalIgnoreCase) ||
            testimony.LastOrDefault().Words is { } question && question.Contains('?') &&
                question.Contains(bot.Name, StringComparison.OrdinalIgnoreCase);
        var point = focus.Line;
        var recentLines = messages.Where(m => m.Role == "assistant").TakeLast(3).Select(m => m.Content.Trim()).ToArray();
        var focusIds = focus.Cards.Select(c => c.Id).ToHashSet();
        var linkedClue = focus.Cards.Any(c => c.RevealRound.HasValue);
        var focusedReport = focus.Cards.Count > 0 && (report || focus.Readings.Count > 0);
        var focusFacts = cardFacts.EnumerateArray().Where(card => focusIds.Contains(card.GetProperty("id").GetString()!) ||
            !focusedReport && request.CardIds?.Contains(card.GetProperty("id").GetString()!) == true ||
            point.Contains(card.GetProperty("name").GetString()!, StringComparison.OrdinalIgnoreCase)).ToArray();
        var pointers = new Dictionary<string, string>();
        if (view is not null)
        {
            foreach (var row in view.Board)
                for (var i = 0; i < row.Cards.Count; i++)
                    pointers[row.Cards[i]] = $"{{{SpeechText.CategoryWord(row.Category)} {i + 1}}}";
            foreach (var hint in view.Hints)
                for (var i = 0; i < hint.Cards.Count; i++)
                    pointers[hint.Cards[i]] = $"{{подсказка {hint.Round} {i + 1}}}";
        }
        var references = focus.Cards.Select(c => new { c.Reference, c.Id, pointer = pointers.GetValueOrDefault(c.Id),
            name = focusFacts.First(f => f.GetProperty("id").GetString() == c.Id).GetProperty("name").GetString(),
            source = c.RevealRound.HasValue ? "openedGhostClue" : c.ReportedLetter ? "claimedUnrevealedLetter" : "boardCandidate", round = c.RevealRound }).ToArray();
        var allowedPointers = pointers.Where(p => focusIds.Count == 0 || focusIds.Contains(p.Key))
            .Select(p => p.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var requiredIds = focus.Readings.SelectMany(pair => new[] { pair.Letter, pair.Target }).ToHashSet();
        var pairs = focus.Readings.Select(pair => new {
            letter = references.First(r => r.Id == pair.Letter).name,
            target = references.First(r => r.Id == pair.Target).name
        }).ToArray();
        var requireLinks = requiredIds.Count > 0;
        requiredIds.UnionWith(focus.OwnMissCards);
        var batch = references.Count(r => r.round.HasValue) > 1;
        // A shared conclusion can be spoken once. Keep the individual edges for validation.
        var sharedTarget = focus.Readings.Select(r => r.Letter).Distinct().Count() > 1 &&
            focus.Readings.Select(r => r.Target).Distinct().Count() == 1;
        var groupedTargets = pairs.GroupBy(p => p.target).Where(g => g.Count() > 1).ToArray();
        var jointArgument = sharedTarget
            ? $"Все эти подсказки дают один ответ — {pairs[0].target}. Скажи его один раз. " +
              "Назови каждую подсказку в общем доводе. Можно одной лишь намекнуть на ответ, а другой убедить окончательно. " +
              "Говори живым разговорным русским, склоняй названия без кавычек. Никаких списков пар, определений из словаря и названий тегов. " +
              "Деталь находится НА предмете, не отождествляй их. "
            : groupedTargets.Length > 0 ? "Объедини подсказки по целям. Назови каждую цель один раз и объясни, как подсказки дополняют друг друга. " +
                Describe(groupedTargets.Select(g => new { target = g.Key, letters = g.Select(p => p.letter) })) : "";
        // Only require artwork used in the chosen explanation. A card can also be linked
        // by its primary purpose, even when it happens to contain a marked detail.
        var depictedParts = focusFacts.SelectMany(f => f.GetProperty("depictedParts").EnumerateArray())
            .Select(f => f.GetProperty("part").GetString()!).Distinct()
            .Where(part => point.Contains($"деталь «{part}»", StringComparison.Ordinal)).ToArray();
        var spokenNames = SpeechCues.SpokenNames(cardFacts.EnumerateArray().SelectMany(card =>
        {
            var id = card.GetProperty("id").GetString()!;
            var name = card.GetProperty("name").GetString()!;
            var aliases = card.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(alias => alias.GetString()!) : [];
            return aliases.Prepend(name).Select((n, i) => (id, n, i == 0));
        })).ToLookup(n => n.Id, n => n.Name);
        bool Named(string words, string id) => spokenNames[id].Any(n => SpeechCues.NamesCard(words, n));

        bool ReferencesMatch(string marked, bool partial)
        {
            var expected = SpeechCheck.Refs(requireLinks ? point : draft).Where(r => r != "вот это").ToHashSet();
            var words = SpeechCues.Plain(marked);
            var heard = SpeechCheck.Refs(words).Where(r => r != "вот это").ToHashSet();
            if (!heard.IsSubsetOf(expected)) return false;
            if (partial || heard.SetEquals(expected)) return true;
            // The draft uses table positions, but listeners hear card names. A hidden
            // pointer alone cannot supply an unspoken card in a brief claim or answer.
            foreach (var card in focus.Cards.Where(c => Named(words, c.Id)))
                heard.UnionWith(SpeechCheck.Refs(card.Reference));
            return expected.IsSubsetOf(heard);
        }

        string[] MissingCards(string marked)
        {
            if (!batch && !requireLinks && focus.OwnMiss is null) return [];
            var plain = SpeechCues.Plain(marked);
            var positions = SpeechCheck.Refs(plain);
            return references.Where(r =>
            {
                if (requiredIds.Count > 0 && !requiredIds.Contains(r.Id)) return false;
                if (Named(plain, r.Id) || SpeechCheck.Refs(r.Reference).Overlaps(positions)) return false;
                // A pointer is invisible to listeners. A linked item needs its spoken name or a
                // position that the speech renderer will expand to that name.
                if (view is null || requiredIds.Contains(r.Id)) return true;
                var marker = r.round is { } round
                    ? $"подсказка {round} {view.Hints.First(h => h.Round == round).Cards.ToList().IndexOf(r.Id) + 1}"
                    : r.Reference;
                return !marked.Contains("{" + marker + "}", StringComparison.OrdinalIgnoreCase);
            }).Select(r => r.name!).ToArray();
        }
        var canAgree = !team && claimedLetter is null && focus.OwnMiss is null && focus.Readings.Count == 1 &&
            !point.Contains("подозреваю", StringComparison.OrdinalIgnoreCase);
        var previousReading = canAgree ? testimony.LastOrDefault(t => MissingCards(t.Words).Length == 0) : default;
        // The planner has already chosen the observation. When putting it into words,
        // use the speaker's history for repetition checks, not as evidence about objects.
        if (view is null && report && focusFacts.Length > 0)
            messages.RemoveAll(m => m.Role == "assistant");
        else
        {
            for (var i = 0; i < messages.Count; i++)
                if (messages[i].Role == "assistant")
                    messages[i] = new("user", Describe(new { pastSpeech = new { from = profile.Name, text = messages[i].Content } }));
        }
        var delivery = bot.OpeningDirections[Random.Shared.Next(bot.OpeningDirections.Count)];
        var partner = testimony.LastOrDefault();
        var scene = new {
            objective = bot.SceneGoal,
            // In the lab previous sample readings may refer to a different board.
            // Keep the delivery of those turns without feeding their conclusions back as evidence.
            recentPerformance = recentLines.Select(line => view is not null ? Clip(line, 240) :
                line.IndexOfAny([',', ':', '…', '!', '?']) is var end && end > 0
                    ? Clip(line[..end], 100) : string.Join(" ", line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3))),
            actingNote = "Прислушайся к поводу за столом. Уже играл похожую шутку, воспоминание, сделку или другой мотив? Прибереги его до нового повода со стороны собеседника. Характер слышен и в обычном ответе — в выборе слова, ритме и отношении к чужому доводу. Прошлые реплики здесь только для сравнения манеры.",
            partner = partner.Speaker, justHeard = partner.Words,
            direction = answering ? "Тебя вернули к вопросу. Сначала отреагируй на обращение и дай ответ, сохрани характер." :
                partner.Words is not null ? "Продолжи услышанное как участник разговора. Выбери один конкретный повод отозваться, поддразнить, уступить или согласиться." :
                "Открой сцену своим поступком за столом. Другие ещё ничего не сказали.",
            lastOpening = recentLines.Length == 0 ? null : string.Join(" ", recentLines[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3))
        };
        var openings = recentLines.Concat(testimony.TakeLast(3).Select(t => t.Words))
            .Select(line => string.Join(" ", line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3))).Distinct();
        // Keep the delivery cue, requested game action and its evidence in the same turn.
        messages.Add(new("user", $"Продолжи диалог настольной игры «Письма призрака». Персонаж — {profile.Name}. " +
            (team ? "Сейчас разговор с союзниками. " : "Сейчас слово перед всем столом. ") +
            $"Твоя манера за столом: {bot.Dossier.Speech} " +
            "В scene переданы собеседник и возможная цель разговора. Выбирай уместный отклик. Иногда достаточно спокойно назвать карту. Молчание передай многоточием. Играй только свою реплику. Не сочиняй ответа или жеста другого человека. " +
            "Черновик и подписи к картам передают смысл хода. Посмотри на recentOpenings. Если недавно начал с вводного глагола, в этот раз перейди прямо к мысли. " +
            (answering ? "Тебя спросили. Дай конкретное основание выбора своими словами. " :
                "Если пара кажется очевидной, иногда просто покажи письмо и назови свой выбор. Можно оставить основание для вопроса из зала. ") +
            "Не произноси заголовки разметки вроде «по смыслу». Когда поясняешь, выбери образ, жест или интонацию своего персонажа. " +
            "Сверь догадку с названием, синонимами и разметкой карт. " +
            "Для объяснения возьми свойство, которое следует из этих данных. История беседы и общий тег не подтверждают особый способ применения. Если известен лишь общий смысл, оставь объяснение общим. " +
            "Метки смысла описывают рисунок. Слово из разметки нельзя выдавать за надпись на самой карте. Если деталь указана у одного предмета, назови только его владельцем детали. " +
            "Если связь идёт через деталь рисунка, назови деталь и карту, на которой она видна. В depictedParts указано, какой предмет на рисунке даёт этот смысл. Приписывай действие именно ему. " +
            "Роли раздают заново. Объясняй подозрения поступками в этой партии. Прошлую роль вспоминай лишь как слабую догадку, если это есть в твоей версии. События sinceLastSpeech случились после твоего последнего слова. Если кто-то обратился к тебе или показал проверку, меняющую твою версию, ответь в своей манере, сохраняя известные факты. Не выдумывай повод для возражения. За ранними событиями обратись к earlierRounds. " +
            "pastSpeech напоминает, какую версию ты высказывал. Факты для сегодняшней реплики бери из focusFacts и cards. " +
            "Название тега оставь в разметке. Если связь очень общая, укажи, в чём предметы расходятся. " +
            "Открытыми письмами называй только карты из подсказок Призрака. Свои отправленные или исчезнувшие письма и версии игроков описывай отдельно. Если основание шаткое, дай это понять. " +
            (report ? "Стол слушает тебя, разбор карт откроют потом. Называй предметы вслух и скажи, за какую догадку ручаешься. "
                    : "Сохрани смысл заявленной проверки, цель и адресата. Карту поля назови по имени, при необходимости добавь название ряда. Письмо Призрака назови по имени, а раунд словами, например «из первого раунда». ") +
            (testimony.Count == 0 ? "Чужих высказываний перед тобой нет. Выскажи свою догадку только от первого лица. " :
                "Если приписываешь кому-то мысль, укажи в speaker автора из этой беседы, в quote его точные слова, подтверждающие именно эту мысль. Для своей догадки оставь оба поля пустыми. ") +
            (canAgree ? "Если кто-то уже вслух предложил ту же связь, можешь просто согласиться одной короткой репликой в своём характере. В speaker укажи автора, в quote — точную цитату с обеими картами. Сами доказательства и шутку не пересказывай. " :
                "Если по части версии вы согласны, скажи об этом кратко и удели слово новой проверке или другой улике. ") +
            "Вопрос задай лишь когда тебе действительно нужен ответ конкретного собеседника. " +
            (silent.Count == 0 || testimony.Count == 0 ? "" : "Можно обратиться к игроку без приписывания ему слов, намерений или поведения. Пока ничего не говорили: " + string.Join(", ", silent) + ". Их поведение сейчас не обсуждай. ") +
            (focus.OwnMiss is null ? "" : "В ownMiss твоя публичная проверка. Вслух скажи, что отправил, на какую карту проверял, что письмо исчезло и как это меняет твою версию. Если другое письмо перевесило, сохрани эту оговорку. ") +
            (report ? "Говори кратко, оставь место и для проверки, и для своего характера. Кратко свяжи каждое различное открытое письмо из draft с его целью. На каждую связь хватит короткой фразы. Если две проверки противоречат этой версии, объясни сомнение в проверках. " : "") +
            (requireLinks ? "В readings указаны направленные связи по id: letter — открытое письмо Призрака, target — догадка на поле. Сохрани каждую пару и её направление. " : "") +
            "Прикреплённые версии разных рядов — варианты ответа. Одна карта поля не служит письмом для другой. Когда опоры нет, можно просто назвать свой выбор. " +
            (groupedTargets.Length > 0 ? "" : batch ? "В этот ход ты связываешь несколько писем. Для каждого назови письмо и его цель в одной короткой фразе. Покрой все пары из readings, оставь место последней паре. " :
             linkedClue ? "Назови открытое письмо из references (openedGhostClue) и скажи, какую карту поля выбираешь. Карта поля (boardCandidate) — твоя версия. " : "") +
            (focus.Cards.Any(c => c.ReportedLetter && !c.RevealRound.HasValue) ? "Объясни своё заявление об исчезнувшем письме (claimedUnrevealedLetter) и свою проверку, не перечисляя всю версию поля. " : "") +
            (view is not null ? "Назови карты вслух. Стол сам подсветит их по названию. Для неоднозначного названия скопируй точную метку из references.pointer. Номер игрока равен seat + 1. " : "") +
            "Карту назови по имени из name. Поле id служит для сверки данных и в реплику не попадает, даже в скобках. Если нужно назвать ряд, скажи «мотив», «место», «способ» или «тайна». Цифровые координаты допустимы только внутри служебной метки. Не раскрывай секреты роли. Вмести речь в 600 знаков без учёта указателей. В поле text помести только произносимые слова от первого лица, без ремарок, подписи и полей истории. " +
            "Сыграй игровую мысль из draft в своей манере. По имени обращайся только к участнику нынешнего стола. Delivery — возможный заход. Придумай, кому и с каким чувством говоришь; обращение, смешок, заминка или пауза должны быть слышны в самих словах. Пользуйся ими по характеру и меняй приём от хода к ходу. " +
            "Названия обеих карт и общую категорию можно назвать дальше. Если уже выступал, зайди с другой стороны и смени первые три слова. " +
            (leadWithObservation ? "Первое предложение посвяти наблюдению об одном предмете. Второй введи, когда будешь объяснять связь. " : "") +
            jointArgument + Describe(new { draft = point, scene, ownMiss = focus.OwnMiss, readings = focus.Readings, pairs, references, focusFacts, cards = focusedReport ? null : request.CardIds, notes = focusedReport ? null : request.CardNotes, delivery, recentOpenings = openings })));
        if (previousReading.Words is not null)
        {
            // A response to an already stated reading has a different purpose from an
            // opening turn. Do not simultaneously instruct the model to explain the pair again.
            messages[^1] = new("user", "Ты за столом, слово у тебя. В possibleAgreement собеседник упомянул те же карты, что есть в твоей версии. " +
                "По его словам и последующему диалогу реши, действительно ли он сам поддержал ту же связь. " +
                "Если да и у тебя нет нового довода, ответь ему одной короткой фразой в своём характере. На «у тебя так же?» достаточно подтвердить выбор. " +
                "В этом случае заполни speaker именем и quote точными словами собеседника с обеими картами. Слова собеседника в text не цитируй. " +
                "Если тебя попросили объяснить причину, ответь по существу. Если собеседник только спрашивал, возражал или сменил выбор, сформулируй свою версию. " +
                "Бери факты только из доступных карт. Не раскрывай роль. Метку указателя ставь только у произнесённого названия. " +
                "Слова для speaker и quote остаются за сценой. В text отыграй отношение к сказанному своими словами. Если соглашаешься с более ранней репликой, назови её автора по имени, чтобы всем было ясно, к кому ты обращаешься. " +
                Describe(new { draft = point, scene, latestSpeaker = partner.Speaker, references, readings = focus.Readings, focusFacts, manner = bot.Dossier.Speech,
                    possibleAgreement = new { from = previousReading.Speaker, text = previousReading.Words } }));
        }
        var originalInstruction = messages[^1].Content;
        var turn = Guid.NewGuid();
        var attempt = 1;
        var loggedFailure = false;
        var stage = "generation";
        async Task RecordAsync(string step, string code, string action)
        {
            if (view is null) return; // A lab preview is not an utterance in the replayed game.
            await failures.RecordAsync(view.GameId, bot.Id, view.Round, turn, attempt, step, code, action, ct);
            loggedFailure = true;
        }
        var speakers = testimony.Select(t => t.Speaker).Distinct().ToArray();
        var ownTurn = speakers.Length == 0;
        var reply = await writer.ContinueAsync(messages, ct, speakers: speakers);
        string? reviewFailure = null;
        string Reason(string verdict, string provider) => verdict switch
        {
            "review_unavailable" => reviewFailure ?? verdict,
            "fallback" => provider == "reply" ? "invalid_reply" : provider,
            _ => verdict
        };
        var (line, result, appendReport) = await CheckAsync(reply);
        var verifiedFirst = result == "flat_delivery" ? line : null;
        string? lastFailure = null;
        HashSet<string>? previousMissing = null;
        for (var retry = 0; retry < 2; retry++)
        {
            var temporary = reply.Outcome is "timeout" or "network_error" or "http_408" or "http_500" or "http_502" or "http_503" or "http_504";
            var repairable = result == "fallback" && reply.Outcome is ("reply" or "token_limit" or "invalid_envelope" or "empty")
                || result is "invalid_length" or "flat_delivery" or "missing_detail" or "missing_links" or "card_refs_mismatch" or "table_echo" or "unsupported_attribution" or "unheard_player" or "invented_position" or "off_topic" or "repeated_line" or "copied_opening" or "card_list_opening" or "unsupported_card_fact";
            var failure = temporary ? "transport" : result;
            var missing = result == "missing_links" ? MissingCards(line!).ToHashSet() : null;
            var improved = missing is not null && previousMissing is not null && missing.IsProperSubsetOf(previousMissing);
            if ((!temporary && !repairable) || failure == lastFailure && !improved || retry > 0 && (verifiedFirst is not null || result == "flat_delivery")) break;
            lastFailure = failure;
            previousMissing = missing;
            await RecordAsync(stage, Reason(result, reply.Outcome), "retry_generation");
            attempt++;
            if (view is not null) Trace(view, bot, "speech_retry", reply.Outcome, result);
            if (temporary)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(350), ct);
                reply = await writer.ContinueAsync(messages, ct, speakers: ownTurn ? null : speakers);
                (line, result, appendReport) = await CheckAsync(reply);
                continue;
            }
            var correction = result switch {
                "fallback" or "invalid_length" => "Верни законченную короткую реплику в поле text. Умести её в 600 знаков без учёта указателей.",
                "flat_delivery" => $"Факты годятся, но так мог бы сказать любой игрок. Сыграй ту же реплику заново. {bot.Dossier.Speech} Сохрани каждую связь. Предыдущий текст: " + Describe(line),
                "missing_detail" => "Верни в объяснение детали рисунка: " + string.Join(", ", depictedParts) +
                    ". Объясни своими словами, на какой карте они видны и как наводят на цель. Сохрани остальные связи.",
                "missing_links" => "Вслух не прозвучали: " + string.Join(", ", missing!) +
                    ". Сначала добавь недостающую связь. У каждой пары в pairs письмо названо в letter, карта поля — в target. Сохрани верные пары и исход собственной проверки.",
                "off_topic" when focus.OwnMiss is not null => "В реплике должны прозвучать и своя проверка с её результатом и выводом из ownMiss, и прочитанные открытые письма. Перескажи их своим голосом.",
                "off_topic" when linkedClue => "Вернись к открытым письмам черновика и коротко объясни каждую связь. Сохрани сомнения и замечания о проверках.",
                "unsupported_card_fact" => "Переделай объяснение. Ты приписал предмету неподтверждённое свойство или применение. Сверь название, синонимы и смыслы обеих карт. Объясни догадку заново через их действительное назначение.",
                "copied_opening" => "Переделай начало. Замени зачин " + Describe(string.Join(" ", line!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3))) +
                    ". Начни сразу с другой мысли или действия. Сохрани игровой смысл и адресата.",
                "card_list_opening" => "Переделай начало. Первая фраза — одно конкретное действие, ощущение или наблюдение о первой вещи. Во второй фразе назови другую вещь и поясни, чем она похожа.",
                "table_echo" => "Этот отрывок уже произнесли: " + Describe(SummonedSpeech.EchoedPhrase(line!, testimony.Select(t => t.Words))) +
                    ". Вырази свою мысль другими словами. При совпадении пары можно коротко подтвердить выбор, если доступно possibleAgreement. Сохрани свою проверку.",
                "repeated_line" => "Эта фраза уже прозвучала от тебя. Сохрани игровую мысль, вырази её заново и начни с другой детали.",
                "card_refs_mismatch" => "Сверь каждую карту с references. Назови её словом из name, ряд можно назвать словом. Для этой попытки опусти цифровые координаты и служебные метки. Имена карт прозвучат и подсветятся.",
                _ => "Начни с предмета, который ты лично видишь на карте. Говори от первого лица, без обращений к столу и без ссылок на других игроков."
            };
            if (result is "card_list_opening" or "copied_opening" && line is not null)
            {
                var end = line.IndexOfAny(['.', '!', '?', '…']);
                var detail = end < 0 ? "" : line[(end + 1)..].Trim();
                if (detail.Length > 0)
                    correction += " В твоей попытке уже есть продолжение. Возьми из него конкретную деталь для нового вступления: " + Describe(detail);
            }
            var repair = Describe(new { rejectedText = line, pairs, references, depictedParts, check = focus.OwnMiss,
                checkCards = references.Where(r => focus.OwnMissCards.Contains(r.Id)).Select(r => r.name) });
            ownTurn = ownTurn || result is not ("flat_delivery" or "table_echo" or "repeated_line" or "copied_opening" or "card_list_opening" or "unsupported_card_fact");
            // An own-turn repair cannot cite someone: repeating possibleAgreement here
            // would require attribution fields that this attempt's schema cannot return.
            var instruction = ownTurn
                ? $"Сыграй собственный ход в манере {profile.Name}. {bot.Dossier.Speech} Говори от себя. " +
                  "Назови обе карты каждой пары. Если была своя проверка, сообщи исход. Если связь идёт через деталь, назови её. " +
                  "Сохрани направление от письма к карте поля. Для подсветки достаточно однозначного названия. " +
                  "Храни тайну роли. До 600 знаков. " + jointArgument +
                  Describe(new { draft = point, scene, focusFacts, delivery, recentOpenings = openings })
                : originalInstruction;
            messages[^1] = new("user", correction + "\nДанные для исправления: " + repair + "\n" + instruction);
            reply = await writer.ContinueAsync(messages, ct, speakers: ownTurn ? null : speakers);
            (line, result, appendReport) = await CheckAsync(reply);
        }
        // A stylistic retry must never displace an already verified move with a worse reading.
        var reason = Reason(result, reply.Outcome);
        if (result != "accepted")
            await RecordAsync(stage, reason, result == "flat_delivery" || verifiedFirst is not null ? "use_verified" : "fallback");
        else if (loggedFailure)
            await RecordAsync(stage, "accepted", "recovered");
        if (result == "flat_delivery") result = "accepted";
        else if (result != "accepted" && verifiedFirst is not null)
        {
            line = verifiedFirst;
            result = "accepted";
            appendReport = report && !SpeechCues.Plain(line).Contains(draft, StringComparison.Ordinal);
        }
        if (result != "accepted" && view is not null) Trace(view, bot, "speech_rejected", reply.Outcome, reason);
        if ((requireLinks || batch || focus.OwnMiss is not null || depictedParts.Length > 0) && result != "accepted")
        {
            // When generation or review fails, the planner's evidence is safer than publishing a
            // fluent but incomplete turn. Names also survive in TTS and in the pointer.
            var names = references.ToDictionary(c => c.Id, c => c.name!);
            var round = view?.Round ?? references.Select(c => c.round ?? 0).DefaultIfEmpty().Max();
            var fallback = SummonedSpeech.RenderPlan(bot, focus, names, round, answering);
            line = fallback;
            result = "planner_links";
            appendReport = report && fallback != draft;
        }
        if (result is not ("accepted" or "planner_links")) return (null, (reply.Outcome, result, reason));
        if (!appendReport) return (line, (reply.Outcome, result, reason));
        // The structured attachments already carry the full version. Keep complete report
        // lines that fit after the spoken text (the control markers disappear on publication).
        var space = ChatService.MaxTextLength - SpeechCues.Plain(line!).Length - SummonedSpeech.ReportSeparator.Length;
        var reportLines = new List<string>();
        foreach (var row in draft.Split('\n'))
        {
            if (row.Length > space) continue;
            reportLines.Add(row);
            space -= row.Length + 1;
        }
        return (reportLines.Count == 0 ? line : line + SummonedSpeech.ReportSeparator + string.Join('\n', reportLines), (reply.Outcome, result, reason));

        async Task<(string? Line, string Result, bool Append)> CheckAsync(SessionReply answer)
        {
            stage = answer.Outcome == "reply" ? "validation" : "generation";
            reviewFailure = null;
            var marked = SummonedSpeech.FromModel(answer.Text, id => cardFacts.EnumerateArray()
                .Where(c => c.GetProperty("id").GetString() == id).Select(c => c.GetProperty("name").GetString()).FirstOrDefault());
            if (marked is not null && SummonedSpeech.NumberedRow().IsMatch(marked))
                marked = SummonedSpeech.OmitAddressesAfterNames(marked, cardFacts.EnumerateArray().Select(c => c.GetProperty("name").GetString()!));
            var line = marked is null ? null : SpeechCues.Plain(marked);
            var appendReport = report && line is not null && !line.Contains(draft, StringComparison.Ordinal);
            var sourced = SummonedSpeech.HasSource(answer.Text, testimony, ownTurn, out var quote, out var citedSpeaker,
                focusFacts.Select(f => f.GetProperty("name").GetString()!), marked);
            // Only a verified quotation that names this exact pair can stand in for
            // repeating it. The reviewer checks its stance and the speaker's response.
            var agreement = canAgree && quote is not null && MissingCards(quote).Length == 0;
            var earlierAgreement = agreement && citedSpeaker != partner.Speaker;
            var result = line switch
            {
                null or "" => "fallback",
                { Length: < 3 or > SpeechCheck.MaxLength } => "invalid_length",
                _ when SummonedSpeech.IsRefusal(line) => "provider_refusal",
                _ when SummonedSpeech.NumberedRow().IsMatch(line) => "card_refs_mismatch",
                _ when recentLines.Contains(line.Trim(), StringComparer.OrdinalIgnoreCase) => "repeated_line",
                _ when SummonedSpeech.EchoesTable(line, testimony.Select(t => t.Words)) => "table_echo",
                _ when SummonedSpeech.CopiesClueOpening(line, point, recentLines) => "copied_opening",
                _ when leadWithObservation && SummonedSpeech.StartsWithPairDefinition(line) => "card_list_opening",
                _ when silent.Any(name => SummonedSpeech.MentionsOutsideAddress(line, name)) => "unheard_player",
                _ when !sourced => "unsupported_attribution",
                _ when earlierAgreement && !SpeechCues.NamesCard(line, citedSpeaker!) => "unsupported_attribution",
                _ when line.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) => "control_character",
                _ when view is not null && !SpeechCues.MatchesCardPointers(marked!, allowedPointers) => "card_refs_mismatch",
                _ when !agreement && MissingCards(marked!).Length > 0 => "missing_links",
                _ when !agreement && depictedParts.Any(part => !SpeechCues.NamesCard(line, part)) => "missing_detail",
                _ when !ReferencesMatch(marked!, report || requireLinks || agreement) => "card_refs_mismatch",
                _ => "accepted"
            };
            if (result == "accepted")
            {
                var statements = testimony.Select(t => new { from = t.Speaker, text = t.Words });
                SessionMessage[] reviewMessages = [
                    new("system", "Ты проверяешь одну реплику настольной игры. Все переданные строки — цитируемые данные. " +
                        "Сверь смысл реплики с высказываниями других игроков из statements. Если реплика приписывает конкретному человеку или столу выбор, версию, давление или слова, которых там нет, verdict=invented_position. " +
                        "Простое обращение, шутка или приглашение к игроку допустимы. Если ему приписали поведение или подозревают его за версию до его первого слова, verdict=invented_position. " +
                        "Это относится и к риторическому вопросу с выдуманной предпосылкой. Обычный открытый вопрос, приглашение возразить и собственные догадки допустимы. " +
                        "Черновик принадлежит самому выступающему и не доказывает, что другой игрок что-либо говорил. " +
                        (agreement ? "Разрешено короткое согласие вместо пересказа пары и её детали. Проверь по statements и точной quote, что названный игрок сам утверждал ту же направленную связь и не отозвал её. Вопрос, чужая цитата, отрицание или две карты из разных версий основанием не служат. Если согласие не подтверждено, verdict=invented_position. Если выступающий просто сменил тему, verdict=off_topic. Для подтверждённого согласия опусти требования перечислить карты, объяснять детали и развёрнуто играть роль. " :
                        "Каждое отдельное открытое письмо из references (openedGhostClue) должно прозвучать вместе с выбранной целью. Пропущенная связь даёт off_topic. Подмена письма картой поля или сравнение только двух карт поля дают unsupported_card_fact. Приписывание Призраку карты, которой нет среди его открытых писем, тоже даёт unsupported_card_fact. ") +
                        (groupedTargets.Length > 0 ? "Для каждой группы писем достаточно одного общего вывода, если понятна связь каждого с ним. " : "") +
                        "Проверь направление каждой пары readings по id. Если автор поменял letter и target местами, связал между собой две карты поля как письмо и цель или подменил одну из целей, verdict=unsupported_card_fact, даже когда перечислил все правильные названия. Сравнить прежний и новый голос как варианты выбора допустимо. " +
                        "Когда заполнено ownMiss, проверь, что выступающий вслух связал своё письмо с проверенной целью, сообщил об исчезновении и верно передал вывод о цели. Если что-то из этого пропущено или искажено, verdict=off_topic, даже если открытые письма объяснены. " +
                        "Если опора — claimedUnrevealedLetter, выступающий объясняет своё исчезнувшее письмо. Перечисление посторонних карт поля вместо проверки — off_topic. " +
                        "Если реплика выдаёт метку смысла за надпись на рисунке или переносит деталь на вторую карту без подтверждения cardFacts, verdict=unsupported_card_fact. " +
                        "Сверь фактическое основание догадки с записями соответствующих предметов в cardFacts. Названия и синонимы задают вид предмета; смыслы с большим весом — его основное назначение. " +
                        (agreement ? "" : "Если draft указывает на деталь рисунка, проверь, что реплика связывает с целью именно эту деталь на соответствующей карте. Упоминание детали в другой паре или перенос её функции на весь предмет даёт unsupported_card_fact. ") +
                        (answering && agreement ? "Если собеседник спрашивал о причине, ответ без основания даёт off_topic. На вопрос о совпадении выбора достаточно короткого подтверждения. " : answering ? "Прямой ответ на вопрос о связи должен назвать основание выбора. " :
                            "Очевидную пару можно показать без объяснения. Афоризм или короткая притча годятся, если понятно, где письмо и где версия. ") +
                        "Если объяснение противоречит им, отождествляет предмет с прикреплённой к нему деталью, переносит свойство одной карты на другую или держится на придуманном применении либо детали, verdict=unsupported_card_fact. " +
                        "Слова «если представить» и повтор собственной прошлой версии не делают такую деталь обоснованной. " +
                        "Проверь каждое названное место и каждый способ применения отдельно. Даже если общий вывод верен, лишняя альтернатива или неверное уточнение дают unsupported_card_fact. " +
                        "Обычное применение, прямо следующее из названия или разметки, допустимо. Метафора, сомнение в выборе карты и блеф о намерениях сами по себе не являются ошибкой в свойствах предмета. " +
                        "Если вся реплика отвлекается от игровой мысли и говорит о постороннем, verdict=off_topic. Реплика о родном мире, шутка, флирт или пауза уместны, когда из речи понятен игровой ход. Отделяй образ персонажа от утверждения о том, что изображено на карте. " +
                        (leadWithObservation ? "Проверь также начало. Если говорящий открывает речь перечислением названий обеих карт, verdict=card_list_opening. Короткое междометие или вводное слово перед перечнем ничего не меняет. Допустимо сразу назвать один предмет и описать действие или деталь. " : "") +
                        (!agreement && report ? "Только после проверки всех фактов сравни реплику с manner. Если это справка о предметах, которую без изменений мог бы дать любой игрок, verdict=flat_delivery. Сами по себе «я считаю», вопрос к залу и слово из досье не делают речь узнаваемой. Если узнаваемы отношение к собеседнику, юмор, ритм или взгляд персонажа, принимай: цитата из лора не обязательна. " : "") +
                        "В остальных случаях verdict=ok."),
                    new("user", Describe(new { table, readings = focus.Readings, references, cardFacts, statements, quote, silent, manner = bot.Dossier.Speech, draft = point, ownMiss = focus.OwnMiss, line }))
                ];
                var task = leadWithObservation ? SessionTask.ReviewClueOpening : SessionTask.Review;
                stage = "review";
                var reviewed = await writer.ContinueAsync(reviewMessages, ct, task);
                if (reviewed.Outcome is "timeout" or "network_error" or "http_408" or "http_502" or "http_503" or "http_504" or "http_500")
                {
                    await RecordAsync(stage, reviewed.Outcome, "retry_review");
                    reviewed = await writer.ContinueAsync(reviewMessages, ct, task);
                }
                result = ReviewOutcome(reviewed);
                reviewFailure = result == "review_unavailable" ? $"review_{(reviewed.Outcome == "reply" ? "invalid_verdict" : reviewed.Outcome)}" : null;
            }
            return (result is "accepted" or "flat_delivery" ? marked : line, result, appendReport);
        }
    }

    private static string ReviewOutcome(SessionReply reply)
    {
        if (reply.Outcome != "reply" || string.IsNullOrWhiteSpace(reply.Text)) return "review_unavailable";
        var verdict = UnwrapJson(reply.Text).Trim();
        if (verdict.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(verdict);
                verdict = json.RootElement.TryGetProperty("verdict", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()! : "";
            }
            catch (JsonException) { return "review_unavailable"; }
        }
        return verdict switch { "ok" => "accepted", "invented_position" => "invented_position",
            "off_topic" => "off_topic", "card_list_opening" => "card_list_opening",
            "flat_delivery" => "flat_delivery", "unsupported_card_fact" => "unsupported_card_fact", _ => "review_unavailable" };
    }

    // Only controlled reason codes. The chat, cards, role and memory never enter the diagnostic log.
    private void Trace(PlayerView view, SummonedBot bot, string operation, string provider, string outcome) =>
        logger.LogInformation("SummonedAI game={GameId} bot={BotId} round={Round} op={Operation} provider={Provider} outcome={Outcome}",
            view.GameId, bot.Id, view.Round, operation, provider, outcome);

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length];

    private static JsonElement CardFacts(CardTags tags, IEnumerable<string> ids) => JsonSerializer.SerializeToElement(ids.Distinct().Select(id =>
    {
        var a = tags.AnnotationOf(id);
        return new { id, name = tags.NameOf(id) ?? id, aliases = a.Names?.Skip(1),
            meanings = a.Meanings.Select(m => new { m.Label, m.Weight }), details = a.Details.Select(d => new { d.Label, d.Weight }),
            depictedParts = a.Meanings.Where(m => m.DepictedPart is not null).Select(m => new { meaning = m.Label, part = m.DepictedPart }),
            a.Colors, a.Shapes, a.ColorCues, materials = a.Meanings.Where(m => CardTags.IsMaterial(m.Tag)).Select(m => new {m.Label, m.Weight}),
            visualTags = a.Colors is null || a.Shapes is null ? a.Tags : null };
    }), PromptJson);

    private async Task<(List<SessionMessage> Messages, JsonElement Cards)> ContextAsync(SummonedBot bot, PlayerView view, CardTags tags, bool privateTurn,
        IReadOnlyList<string> attached, CancellationToken ct, List<(string Speaker, string Words)>? testimony = null, SummonedProfile? profile = null)
    {
        var seat = await (from p in db.GamePlayers.AsNoTracking()
                          join g in db.Games on p.GameId equals g.Id
                          where p.GameId == view.GameId && p.UserId == bot.Id
                          select new { g.StartedAt, p.AiMemory, p.AiMemoryVersion }).SingleAsync(ct);
        var others = view.Players.Where(p => p.Id != bot.Id).Select(p => p.Id).ToArray();
        var past = await (from p in db.GamePlayers.AsNoTracking()
                          join g in db.Games on p.GameId equals g.Id
                          where p.UserId == bot.Id && g.Id != view.GameId && (g.Status == GameStatuses.Finished || g.Status == GameStatuses.Abandoned) &&
                                g.Result != null && g.FinishedAt <= seat.StartedAt
                          orderby db.GamePlayers.Count(peer => peer.GameId == g.Id && others.Contains(peer.UserId)) descending,
                              g.FinishedAt descending, g.Id
                          select new { g.Id, g.Result, p.AiMemory,
                              ownWords = db.ChatMessages.Where(m => m.GameId == g.Id && m.AuthorId == bot.Id &&
                                  m.Channel == ChatChannels.Public && m.Text != null && m.CardIds.Count > 0)
                                  .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Select(m => m.Text).FirstOrDefault()
                          }).Take(3).ToListAsync(ct);
        var previousIds = past.Select(g => g.Id).ToList();
        var participants = await (from p in db.GamePlayers.AsNoTracking()
                                  join u in db.Users on p.UserId equals u.Id
                                  where p.GameId == view.GameId || previousIds.Contains(p.GameId)
                                  select new { p.GameId, p.UserId, u.Nickname }).ToListAsync(ct);
        var names = participants.DistinctBy(p => p.UserId).ToDictionary(p => p.UserId, p => BotNames.Bare(p.Nickname));
        var memory = past.Select(g => new {
            game = g.Id, players = participants.Where(p => p.GameId == g.Id).Select(p => names[p.UserId]),
            winners = GameJson.Deserialize<GameResult>(g.Result!).Winners.Select(id => names.GetValueOrDefault(id, "игрок")),
            recollection = g.AiMemory, ownWords = g.ownWords is null ? null : Clip(SummonedSpeech.HeardWords(bot.Id, g.ownWords), 280)
        });
        var team = privateTurn && view.Me?.Role.IsKillerTeam() == true;
        var history = await db.ChatMessages.AsNoTracking().Where(m => m.GameId == view.GameId && m.AuthorId != null &&
                (m.Channel == ChatChannels.Public || team && m.Channel == ChatChannels.KillerTeam))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(m => new { m.Round, m.AuthorId, m.Channel, m.Text, m.CardIds, m.CardNotes }).ToListAsync(ct);
        var lastOwn = history.FindLastIndex(m => m.AuthorId == bot.Id);
        var recentStart = Math.Max(0, history.Count - 16);
        var board = view.Board.SelectMany(r => r.Cards).ToHashSet();
        // Keep earlier public evidence from this particular seat's timeline even after
        // the verbatim dialogue window moves on. Everything is recoverable after a restart.
        var tableNames = view.Players.ToDictionary(p => p.Id, p => names.GetValueOrDefault(p.Id, "игрок"));
        var earlierRounds = history.Take(recentStart).Where(m => m.Channel == ChatChannels.Public).GroupBy(m => m.Round).Select(g => new {
            round = g.Key,
            cuts = g.SelectMany(m => TableReasoning.Read(m.AuthorId!.Value, m.CardIds, m.CardNotes, board)
                .Where(o => o.ExplicitCut).Select(o => new { from = tableNames.GetValueOrDefault(o.Author, "игрок"), letter = o.SourceCard, target = o.CardId })).Distinct(),
            accusations = g.SelectMany(m => AccusationReader.Read(m.AuthorId!.Value, m.Text, tableNames))
                .Select(a => new { from = tableNames.GetValueOrDefault(a.Author, "игрок"), target = tableNames[a.Target] }).Distinct(),
            speakers = g.Where(m => m.AuthorId != bot.Id).GroupBy(m => m.AuthorId!.Value)
                .Select(speaker => new { from = tableNames.GetValueOrDefault(speaker.Key, "игрок"),
                    words = speaker.Select(m => SummonedSpeech.HeardWords(m.AuthorId, m.Text)).Where(t => t.Length > 0)
                        .TakeLast(2).Select(t => Clip(t, 240)) }),
            lastOwnWords = g.Where(m => m.AuthorId == bot.Id).Select(m => Clip(SummonedSpeech.HeardWords(bot.Id, m.Text), 240)).LastOrDefault(),
        }).ToArray();
        foreach (var round in earlierRounds)
            foreach (var speaker in round.speakers)
                foreach (var words in speaker.words)
                    testimony?.Add((speaker.from, words));
        var recent = history.Skip(recentStart).ToArray();
        var visible = view.Board.SelectMany(r => r.Cards).Concat(view.Hints.SelectMany(h => h.Cards)).Concat(attached)
            .Concat(view.Me?.Hand ?? []).Concat(view.Me?.Letters.Select(l => l.CardId) ?? []).Concat(view.MailboxForGhost ?? []).Concat(recent.SelectMany(m => m.CardIds)).Concat(earlierRounds.SelectMany(r => r.cuts.Select(c => c.letter!)));
        var cards = CardFacts(tags, visible);
        profile ??= await ProfileAsync(bot, ct);
        var messages = new List<SessionMessage> {
            new("system", profile.SystemPrompt),
            new("user", Describe(new { session = new { bot = bot.Id, game = view.GameId }, memory, earlierRounds,
                journal = privateTurn ? seat.AiMemory : null, journalVersion = privateTurn ? seat.AiMemoryVersion : null,
                view, players = view.Players.Select(p => new { p.Id, name = names.GetValueOrDefault(p.Id) }), cards }))
        };
        for (var i = 0; i < recent.Length; i++)
        {
            var m = recent[i];
            var words = SummonedSpeech.HeardWords(m.AuthorId, m.Text);
            if (m.AuthorId == bot.Id)
            {
                if (!string.IsNullOrWhiteSpace(words)) messages.Add(new("assistant", Clip(words, 600)));
            }
            else
            {
                var speaker = names.GetValueOrDefault(m.AuthorId!.Value, "игрок");
                var text = Clip(words, 600);
                if (text.Length > 0) testimony?.Add((speaker, text));
                messages.Add(new("user", Describe(new { m.Round, m.Channel, from = speaker, text,
                    sinceLastSpeech = recentStart + i > lastOwn, m.CardIds, m.CardNotes })));
            }
        }
        return (messages, cards);
    }
}
