using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.TestClient.Harness;

namespace Backgammon.TestClient.Scenarios
{
    /// <summary>Happy path, reconnect and forfeit scenarios.</summary>
    internal static class MatchScenarios
    {
        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario(
                "match",
                "Two clients match and play a full game to completion.",
                TwoClientsMatchAsync);

            yield return new Scenario(
                "reconnect",
                "A player drops, reconnects with a new connection inside the grace period and resumes from a snapshot.",
                ReconnectWithinGraceAsync);

            yield return new Scenario(
                "forfeit",
                "A player drops and does not return; the opponent wins by disconnect forfeit.",
                ForfeitOutsideGraceAsync);
        }

        private static async Task TwoClientsMatchAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "10",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "30",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            context.Note("server listening on " + server.ServerAddress);

            var (a, b) = await MatchSetup.PairAsync(server, context, "match").ConfigureAwait(false);
            var matchId = a.Snapshot!.State.MatchId;
            context.Note("matched in " + matchId);

            var finished = await MatchSetup.PlayToCompletionAsync(a, b, TimeSpan.FromSeconds(180)).ConfigureAwait(false);
            var other = b.Snapshot!;

            Check.Equal(MatchPhase.Finished, finished.State.Phase, "The match must be finished");
            Check.Equal(MatchEndReason.CheckersBorneOff, finished.State.EndReason, "The match must end by bearing off");
            Check.NotEqual(CheckerColor.None, finished.State.Winner, "A winner must be recorded");
            Check.Equal(finished.State.Winner, other.State.Winner, "Both players must agree on the winner");
            Check.Equal(finished.State.Score[0], other.State.Score[0], "White score must agree");
            Check.Equal(finished.State.Score[1], other.State.Score[1], "Black score must agree");
            Check.True(
                finished.State.Score[0] >= finished.State.TargetPoints || finished.State.Score[1] >= finished.State.TargetPoints,
                "The winner must have reached the target points");

            var winningSeat = finished.State.Winner == CheckerColor.White ? finished.White : finished.Black;
            var winner = a.MyColor == finished.State.Winner ? a : b;
            Check.Equal(winner.Client.Player!.PlayerId, winningSeat.PlayerId,
                "The winning seat must belong to the player holding that colour");

            context.Note("winner=" + finished.State.Winner + " score=" + finished.State.Score[0] + "-" + finished.State.Score[1]);
            context.Note("final state version " + finished.State.StateVersion);
        }

        private static async Task ReconnectWithinGraceAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "15",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            var (a, b) = await MatchSetup.PairAsync(server, context, "reconnect").ConfigureAwait(false);
            var matchId = a.Snapshot!.State.MatchId;
            context.Note("matched in " + matchId);

            var autoA = new AutoPlayer(a);
            var autoB = new AutoPlayer(b);
            autoA.Start();
            autoB.Start();

            try
            {
                await MatchSetup.WaitForVersionAfterAsync(a, 0, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                var versionBeforeDrop = a.Snapshot!.State.StateVersion;
                context.Note("state version before the drop: " + versionBeforeDrop);

                var markA = a.Mark();

                // Simulate the app being killed: the hub goes away without a graceful leave.
                await b.Client.CloseAsync().ConfigureAwait(false);
                await autoB.StopAsync().ConfigureAwait(false);

                var disconnected = await a.WaitForEventAsync(MatchEventKind.PlayerDisconnected, TimeSpan.FromSeconds(15), markA)
                    .ConfigureAwait(false);
                context.Note("opponent disconnect observed at version " + disconnected.StateVersion);

                // A brand-new client with the same device identity must recover the match.
                var b2 = new VirtualPlayer("B-reconnect", b.DeviceId, server.ServerAddress, context.Log);
                await b2.ConnectAsync().ConfigureAwait(false);

                var recovered = await b2.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Check.Equal(matchId, recovered.State.MatchId, "The recovered snapshot must describe the same match");
                Check.True(
                    recovered.State.StateVersion >= versionBeforeDrop,
                    "The recovered snapshot must not be older than the state before the drop");
                Check.False(recovered.IsSpectator, "The recovered player must be seated, not a spectator");
                context.Note("recovered at version " + recovered.State.StateVersion);

                var reconnected = await a.WaitForEventAsync(MatchEventKind.PlayerReconnected, TimeSpan.FromSeconds(15), markA)
                    .ConfigureAwait(false);
                context.Note("opponent reconnect observed at version " + reconnected.StateVersion);

                var autoB2 = new AutoPlayer(b2);
                autoB2.Start();

                try
                {
                    var finished = await a.WaitForFinishedAsync(TimeSpan.FromSeconds(180)).ConfigureAwait(false);
                    Check.Equal(MatchPhase.Finished, finished.State.Phase, "The match must finish after the reconnect");
                    context.Note("match finished after reconnect, winner=" + finished.State.Winner);
                }
                finally
                {
                    await autoB2.StopAsync().ConfigureAwait(false);
                }

                await b2.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await autoA.StopAsync().ConfigureAwait(false);
                await autoB.StopAsync().ConfigureAwait(false);
            }
        }

        private static async Task ForfeitOutsideGraceAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "5",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            var (a, b) = await MatchSetup.PairAsync(server, context, "forfeit").ConfigureAwait(false);
            context.Note("matched in " + a.Snapshot!.State.MatchId);

            var markA = a.Mark();
            var droppedAt = DateTime.UtcNow;

            await b.Client.CloseAsync().ConfigureAwait(false);

            var forfeited = await a.WaitForEventAsync(MatchEventKind.PlayerForfeited, TimeSpan.FromSeconds(30), markA)
                .ConfigureAwait(false);
            var elapsed = DateTime.UtcNow - droppedAt;
            context.Note("forfeit event after " + elapsed.TotalSeconds.ToString("F1") + " s");

            Check.True(elapsed >= TimeSpan.FromSeconds(4), "The forfeit must not fire before the grace period elapses");
            Check.LessThan(TimeSpan.FromSeconds(20), elapsed, "The forfeit must fire shortly after the grace period");

            var finished = await a.WaitForFinishedAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            Check.Equal(MatchPhase.Finished, finished.State.Phase, "The match must be finished");
            Check.Equal(MatchEndReason.DisconnectForfeit, finished.State.EndReason, "The end reason must be a disconnect forfeit");
            Check.Equal(a.MyColor, finished.State.Winner, "The player who stayed must win");
            context.Note("winner=" + finished.State.Winner + " reason=" + finished.State.EndReason);
        }
    }
}
