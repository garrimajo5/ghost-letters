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
