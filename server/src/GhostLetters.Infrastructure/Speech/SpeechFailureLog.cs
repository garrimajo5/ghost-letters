using System.Data.Common;
using GhostLetters.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GhostLetters.Infrastructure.Speech;

public sealed class SpeechFailureLog(GhostLettersDbContext db, ILogger<SpeechFailureLog> logger)
{
    public async Task RecordAsync(Guid game, Guid bot, int round, Guid turn, int attempt, string stage, string reason, string action, CancellationToken ct)
    {
        logger.LogInformation("BotSpeech game={Game} bot={Bot} round={Round} turn={Turn} attempt={Attempt} stage={Stage} reason={Reason} action={Action}",
            game, bot, round, turn, attempt, stage, reason, action);
        try
        {
            // Write independently of any changes the caller is tracking for the game.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.bot_speech_log (game_id, bot_id, round, turn_id, attempt, stage, reason, action)
                VALUES ({game}, {bot}, {round}, {turn}, {attempt}, {stage}, {reason}, {action})
                """, ct);
        }
        catch (DbException ex)
        {
            logger.LogWarning(ex, "Could not persist BotSpeech event for game={Game} turn={Turn}", game, turn);
        }
    }
}
