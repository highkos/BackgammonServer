using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.TestClient.Harness;

namespace Backgammon.TestClient.Scenarios
{
    /// <summary>Bot fallback and slow-bot isolation scenarios.</summary>
    internal static class BotScenarios
    {
        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario(
                "bot-fallback",
                "A lone player is paired with a transparently flagged bot after the fallback delay and the bot plays.",
                BotFallbackAsync);

            yield return new Scenario(
                "slow-bot",
                "A slow bot never blocks the match channel: a disconnect is processed and forfeited before the bot finishes.",
                SlowBotAsync);
        }

        private static async Task BotFallbackAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "15",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "100",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "2",
            }).ConfigureAwait(false);

            var player = new VirtualPlayer("A-bot", "device-a-bot", server.ServerAddress, context.Log);
            await player.ConnectAsync().ConfigureAwait(false);

            var enqueuedAt = DateTime.UtcNow;
            await player.Client.EnqueueAsync().ConfigureAwait(false);

            var ticket = await player.WaitForMatchedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var waited = DateTime.UtcNow - enqueuedAt;

            Check.Equal(MatchmakingStatus.MatchedWithBot, ticket.Status, "The lone player must be matched with a bot");
            Check.NotNull(ticket.Opponent, "The ticket must describe the bot opponent");
            Check.True(ticket.Opponent!.IsBot, "The opponent must be flagged IsBot=true");
            Check.True(waited >= TimeSpan.FromSeconds(1.5), "The bot fallback must not fire before the configured delay");
            context.Note("bot fallback after " + waited.TotalSeconds.ToString("F1") + " s, opponent=" + ticket.Opponent.DisplayName);

            var snapshot = await player.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            Check.True(snapshot.White.IsBot || snapshot.Black.IsBot, "One seat must be a bot");
            Check.False(snapshot.White.IsBot && snapshot.Black.IsBot, "Only one seat may be a bot");

            var botSeat = snapshot.White.IsBot ? snapshot.White : snapshot.Black;
            var botColor = snapshot.White.IsBot ? CheckerColor.White : CheckerColor.Black;
            context.Note("bot seat: " + botSeat.DisplayName + " as " + botColor);

            var auto = new AutoPlayer(player);
            auto.Start();

            MatchSnapshotDto finished;
            try
            {
                finished = await player.WaitForFinishedAsync(TimeSpan.FromSeconds(180)).ConfigureAwait(false);
            }
            finally
            {
                await auto.StopAsync().ConfigureAwait(false);
            }

            Check.Equal(MatchPhase.Finished, finished.State.Phase, "The bot match must finish");

            var botTurns = player.Events.Count(e => e.Kind == MatchEventKind.TurnApplied && e.PlayerId == botSeat.PlayerId);
            Check.True(botTurns > 0, "The bot must have played at least one turn");
            context.Note("bot played " + botTurns + " turn(s); human played " + auto.TurnsPlayed);
            context.Note("winner=" + finished.State.Winner + " reason=" + finished.State.EndReason);
        }

        private static async Task SlowBotAsync(ScenarioContext context)
        {
            const int botDelayMs = 8000;
            const int graceSeconds = 5;

            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "20",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = graceSeconds.ToString(),
                ["Match__BotDelayMs"] = botDelayMs.ToString(),
                ["Matchmaking__BotFallbackSeconds"] = "2",
            }).ConfigureAwait(false);

            var player = new VirtualPlayer("A-slowbot", "device-a-slowbot", server.ServerAddress, context.Log);
            await player.ConnectAsync().ConfigureAwait(false);
            await player.Client.EnqueueAsync().ConfigureAwait(false);
            await player.WaitForMatchedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);

            var snapshot = await player.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var matchId = snapshot.State.MatchId;
            var botColor = snapshot.White.IsBot ? CheckerColor.White : CheckerColor.Black;
            context.Note("bot delay " + botDelayMs + " ms, grace " + graceSeconds + " s, match " + matchId);

            var auto = new AutoPlayer(player);
            auto.Start();

            // Wait until the bot owns the turn; from that moment the server is "thinking" for 8 s.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                var current = player.Snapshot;
                if (current is not null && current.State.Turn == botColor && current.State.Dice is not null)
                {
                    break;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            await auto.StopAsync().ConfigureAwait(false);

            var current2 = player.Snapshot;
            Check.NotNull(current2, "The player must still hold a snapshot");
            Check.Equal(botColor, current2!.State.Turn, "The bot must own the turn when the player drops");
            context.Note("bot turn started at version " + current2.State.StateVersion + "; dropping now");

            var droppedAt = DateTime.UtcNow;
            await player.Client.CloseAsync().ConfigureAwait(false);

            // Reconnect after the grace period but well before the bot's delay would elapse.
            var waitMs = (graceSeconds * 1000) + 1200;
            await Task.Delay(waitMs).ConfigureAwait(false);

            var reconnected = new VirtualPlayer("A-slowbot-2", player.DeviceId, server.ServerAddress, context.Log);
            await reconnected.ConnectAsync().ConfigureAwait(false);

            var recovered = await reconnected.Client.JoinMatchAsync(matchId).ConfigureAwait(false);
            var elapsed = DateTime.UtcNow - droppedAt;
            context.Note("reconnected after " + elapsed.TotalSeconds.ToString("F1") + " s; phase=" + recovered.State.Phase +
                         " reason=" + recovered.State.EndReason);

            Check.Equal(MatchPhase.Finished, recovered.State.Phase,
                "The disconnect must have been processed while the bot was still computing");
            Check.Equal(MatchEndReason.DisconnectForfeit, recovered.State.EndReason,
                "The absent player must forfeit by disconnect");
            Check.Equal(botColor, recovered.State.Winner, "The bot must win the forfeited match");
            Check.LessThan(TimeSpan.FromMilliseconds(botDelayMs), elapsed,
                "The forfeit must complete before the slow bot would have finished computing");

            await reconnected.DisposeAsync().ConfigureAwait(false);
        }
    }
}
