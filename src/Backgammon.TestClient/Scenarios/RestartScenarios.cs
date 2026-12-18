using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.TestClient.Harness;

namespace Backgammon.TestClient.Scenarios
{
    /// <summary>Server restart / session recovery scenario.</summary>
    internal static class RestartScenarios
    {
        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario(
                "server-restart",
                "Killing and restarting the server resumes the in-flight match from persisted state (RestartPolicy=Resume).",
                ServerRestartAsync);
        }

        private static async Task ServerRestartAsync(ScenarioContext context)
        {
            var settings = new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "600",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "100",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Match__RestartPolicy"] = "Resume",
                ["Matchmaking__BotFallbackSeconds"] = "600",
                // Pinned so the same device id resolves to the same player id after the restart.
                ["Auth__SigningKey"] = "cmVzdGFydC1zY2VuYXJpby1zaWduaW5nLWtleS0wMTIzNDU2Nzg5YWJjZGVm",
                ["Auth__DeviceIdPepper"] = "cmVzdGFydC1zY2VuYXJpby1kZXZpY2UtcGVwcGVyLTAxMjM0NTY3ODlhYmNkZWY",
            };

            var server = await ServerHarness.StartAsync(settings).ConfigureAwait(false);
            var grpcPort = server.GrpcPort;
            var healthPort = server.HealthPort;
            var databasePath = server.DatabasePath;
            var address = server.ServerAddress;
            context.Note("server on " + address + ", db " + databasePath);

            var a = new VirtualPlayer("A-restart", "device-a-restart", address, context.Log);
            var b = new VirtualPlayer("B-restart", "device-b-restart", address, context.Log);
            await a.ConnectAsync().ConfigureAwait(false);
            await b.ConnectAsync().ConfigureAwait(false);

            await a.Client.EnqueueAsync().ConfigureAwait(false);
            await b.Client.EnqueueAsync().ConfigureAwait(false);

            var snapshotA = await a.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var snapshotB = await b.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var matchId = snapshotA.State.MatchId;
            Check.Equal(matchId, snapshotB.State.MatchId, "Both players must be in the same match");

            var autoA = new AutoPlayer(a);
            var autoB = new AutoPlayer(b);
            autoA.Start();
            autoB.Start();

            // Let the match advance a few turns so there is real state to persist.
            var targetVersion = snapshotA.State.StateVersion + 4;
            await MatchSetup.WaitForVersionAfterAsync(a, targetVersion, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            await autoA.StopAsync().ConfigureAwait(false);
            await autoB.StopAsync().ConfigureAwait(false);

            // Let the dispatcher drain so the captured version is the last one the client
            // actually observed, not a value that is still catching up.
            await MatchSetup.WaitForStableVersionAsync(a, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

            var beforeKill = a.Snapshot;
            Check.NotNull(beforeKill, "Player A must hold a snapshot before the restart");
            var versionBeforeKill = beforeKill!.State.StateVersion;
            var turnBeforeKill = beforeKill.State.Turn;
            context.Note("killing server at version " + versionBeforeKill + ", turn " + turnBeforeKill);

            var startedCountA = a.MatchStartedCount;
            var startedCountB = b.MatchStartedCount;

            await server.KillAsync().ConfigureAwait(false);
            context.Note("server killed");

            await a.WaitForConnectionStateAsync(ConnectionState.Reconnecting, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            await b.WaitForConnectionStateAsync(ConnectionState.Reconnecting, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            context.Note("both clients are reconnecting");

            await Task.Delay(1000).ConfigureAwait(false);

            await using var restarted = await ServerHarness.StartAsync(
                settings,
                grpcPort: grpcPort,
                healthPort: healthPort,
                databasePath: databasePath).ConfigureAwait(false);
            context.Note("server restarted on " + restarted.ServerAddress);

            var recoveredA = await a.WaitForMatchStartedCountAsync(startedCountA + 1, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            var recoveredB = await b.WaitForMatchStartedCountAsync(startedCountB + 1, TimeSpan.FromSeconds(60)).ConfigureAwait(false);

            Check.Equal(matchId, recoveredA.State.MatchId, "Player A must recover the same match");
            Check.Equal(matchId, recoveredB.State.MatchId, "Player B must recover the same match");
            Check.Equal(MatchPhase.Playing, recoveredA.State.Phase, "The recovered match must still be playing");
            Check.True(recoveredA.State.StateVersion >= versionBeforeKill,
                "The recovered state version must not go backwards (was " + versionBeforeKill +
                ", now " + recoveredA.State.StateVersion + ")");
            // A turn that was in flight when the server died can advance the version by two
            // (the turn itself plus the dice roll of the next turn), so allow that much slack.
            Check.True(
                recoveredA.State.StateVersion <= versionBeforeKill + 2,
                "The recovered state must not be more than one turn ahead of the last observed state (was " +
                versionBeforeKill + ", now " + recoveredA.State.StateVersion + ")");
            Check.Equal(recoveredA.State.StateVersion, recoveredB.State.StateVersion,
                "Both players must recover the same state version");
            context.Note(
                "recovered at version " + recoveredA.State.StateVersion + ", turn " + recoveredA.State.Turn +
                " (last observed turn " + turnBeforeKill + ")");

            // The match must be playable again after recovery.
            var autoA2 = new AutoPlayer(a);
            var autoB2 = new AutoPlayer(b);
            autoA2.Start();
            autoB2.Start();

            MatchSnapshotDto finished;
            try
            {
                finished = await a.WaitForFinishedAsync(TimeSpan.FromSeconds(240)).ConfigureAwait(false);
            }
            finally
            {
                await autoA2.StopAsync().ConfigureAwait(false);
                await autoB2.StopAsync().ConfigureAwait(false);
            }

            Check.Equal(MatchPhase.Finished, finished.State.Phase, "The recovered match must be able to finish");
            context.Note("finished after restart: winner=" + finished.State.Winner + " reason=" + finished.State.EndReason);

            await a.DisposeAsync().ConfigureAwait(false);
            await b.DisposeAsync().ConfigureAwait(false);
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }
}
