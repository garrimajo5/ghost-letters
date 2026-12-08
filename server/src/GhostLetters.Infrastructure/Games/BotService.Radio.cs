using System.Collections.Concurrent;
using GhostLetters.Domain.Game;
using GhostLetters.Infrastructure.Bots;
using GhostLetters.Infrastructure.Persistence.Entities;
using GhostLetters.Infrastructure.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Games;

public sealed partial class BotService
{
    // One invited exchange in a public discussion round. The persisted floor event is also
    // the budget after a reconnect or a worker restart. Human requests go through first.
    private async Task<bool> TryInviteScenePartnerAsync(GameState state, Guid holder, HashSet<Guid> bots, CancellationToken ct)
    {
        var candidates = state.Investigators.Where(p => p.Id != holder && bots.Contains(p.Id))
            .Select(p => SummonedBot.Find(p.Id)).OfType<SummonedBot>().ToArray();
        if (candidates.Length == 0) return false;
        var lines = db.ChatMessages.AsNoTracking().Where(m => m.GameId == state.Id && m.Round == state.Round && m.Channel == ChatChannels.Public);
        var last = await lines.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).FirstOrDefaultAsync(ct);
        if (last?.AuthorId != holder) return false;
        var words = SummonedSpeech.HeardWords(holder,last.Text);
        var addressed = candidates.Where(p => words.Contains('?') && SpeechCues.NamesCard(words, p.Name)).Take(2).ToArray();
        SummonedBot? partner = addressed.Length == 1 ? addressed[0] : null;
        if (addressed.Length == 0 && words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 30)
        {
            var opening = string.Join(" ", words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(15));
            if (!last.CardIds.Any(id => tags.NamesOf(id).Any(name => SpeechCues.NamesCard(opening,name))))
                partner = candidates.MaxBy(b => b.Traits.Strictness - .4 * b.Traits.Compromise);
        }
        if (partner is null || time.GetUtcNow() - last.CreatedAt < await ReadingTimeAsync(last,ct)) return false;
        var first = await lines.MinAsync(m => m.CreatedAt, ct);
        if (await db.GameEvents.AnyAsync(e => e.GameId == state.Id && e.Type == "FloorGiven" && e.CreatedAt >= first, ct)) return false;
        await games.ExecuteAsync(state.Id, holder, Request(new GiveFloor(partner.Id), state.Version), ct);
        return true;
    }

    private async Task<bool> TrySceneAnswerAsync(GameState state, Guid actor, Guid holder, CancellationToken ct)
    {
        var message = await db.ChatMessages.AsNoTracking().Where(m => m.GameId == state.Id && m.Round == state.Round &&
            m.Channel == ChatChannels.Public && m.AuthorId == holder).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        if (message is null) return false;
        var view = GameProjection.For(state, actor);
        var mind = await MindAsync(state,actor,ct);
        if (mind is null) return false;
        var words = SummonedSpeech.HeardWords(holder,message.Text);
        var caller = BotNames.Bare(mind.Names.GetValueOrDefault(holder,"Игрок"));
        if (SummonedBot.Find(actor) is { } character && !(words.Contains('?') && SpeechCues.NamesCard(words,character.Name)))
        {
            await SayAsync(state,actor,new SendChatRequest(ChatChannels.Public,$"{caller}, какую карту ты выбираешь?",null,[],[]),ct);
            return true;
        }
        var answer = BotPlayer.Answer(view,new Random(HashCode.Combine(state.Seed,state.Version)),tags,mind,
            caller,words,message.CardIds);
        if (answer is null) return false;
        await SayAsync(state,actor,new SendChatRequest(ChatChannels.Public,answer.Value.Text,null,answer.Value.Cards,answer.Value.Notes),ct,answering:true);
        return true;
    }
    private sealed record Opening(string Signature, PreparedSpeech Speech, Guid? LastMessage);
    private sealed record RadioWork(int Round, Guid Bot, Task<Opening?> Draft);
    private static readonly ConcurrentDictionary<Guid, RadioWork> RadioDrafts = new();

    private static Random OpeningRandom(GameState state, Guid bot) => new(HashCode.Combine(state.Seed, state.Round, bot));
    private static Random LetterRandom(GameState state, Guid bot) => new(HashCode.Combine(state.Seed, state.Round, bot, "claim"));
    private static string Signature(SendChatRequest request, SpeechIntent? intent) => GameJson.Serialize(new { request, intent });

    private async Task PrepareNextSpeakerAsync(GameState state, HashSet<Guid> bots, CancellationToken ct)
    {
        var next = state.SpeakingOrder.ElementAtOrDefault(state.SpeakerIndex + 1);
        if (!bots.Contains(next) || RadioDrafts.TryGetValue(state.Id, out var work) && work.Round == state.Round && work.Bot == next)
            return;
        // Keep the current speaker's draft until their first statement has been published.
        // Its listener can prepare during playback of that statement.
        if (state.CurrentSpeaker is { } holder && bots.Contains(holder) &&
            !await db.ChatMessages.AnyAsync(m => m.GameId == state.Id && m.Round == state.Round &&
            m.Channel == ChatChannels.Public && m.AuthorId == state.CurrentSpeaker, ct)) return;
        RadioDrafts[state.Id] = new(state.Round, next, DraftAsync(scopes, state, next, tags, ct));
    }

    private static async Task<Opening?> DraftAsync(IServiceScopeFactory factory, GameState state, Guid bot, CardTags catalog, CancellationToken ct)
    {
        await using var scope = factory.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BotService>();
        try
        {
            service.tags = catalog;
            var view = GameProjection.For(state, bot);
            var mind = await service.MindAsync(state, bot, ct);
            var messages = await service.DiscussionAsync(state, ct);
            if (messages.Any(m => m.Author == bot)) return null;
            SendChatRequest request;
            SpeechIntent? intent = null;
            if (mind is not null && BotLetterTactics.Compose(catalog, view, mind, messages, LetterRandom(state, bot)) is { } tactic)
                request = new(ChatChannels.Public, tactic.Text, null, tactic.Cards, tactic.Notes);
            else if (BotPlayer.SayPlanned(view, OpeningRandom(state, bot), catalog, mind) is { } opening)
            {
                request = TableReasoning.Speech(view, catalog, mind, opening.Line);
                intent = opening.Intent;
            }
            else return null;
            var last = SummonedBot.Find(bot) == null ? null : await service.LastPublicMessageAsync(state.Id, ct);
            var speech = await service.PrepareSpeechAsync(state, bot, request, ct, false, intent);
            return new(Signature(request, intent), speech, last);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            service.LogDraftFailure(e, bot);
            return null;
        }
    }

    private void LogDraftFailure(Exception e, Guid bot) => logger.LogWarning(e, "Не удалось подготовить реплику бота {Bot}", bot);

    private Task<Guid?> LastPublicMessageAsync(Guid game, CancellationToken ct) =>
        db.ChatMessages.AsNoTracking().Where(m => m.GameId == game && m.Channel == ChatChannels.Public && m.AuthorId != null)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);

    private async Task SayOpeningAsync(GameState state, Guid bot, SendChatRequest request, SpeechIntent? intent, CancellationToken ct)
    {
        if (state.CurrentSpeaker == bot && RadioDrafts.TryGetValue(state.Id, out var work) && work.Round == state.Round && work.Bot == bot &&
            await work.Draft is { } opening && opening.Signature == Signature(request, intent) &&
            (SummonedBot.Find(bot) == null || opening.LastMessage == await LastPublicMessageAsync(state.Id, ct)))
            await PublishSpeechAsync(state, bot, opening.Speech, ct);
        else
            await SayAsync(state, bot, request, ct, intent: intent);
    }
}
