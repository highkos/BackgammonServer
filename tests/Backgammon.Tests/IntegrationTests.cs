using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.TestClient.Harness;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Integration tests that run against a real <c>Backgammon.Server</c> process started
    /// by the shared scenario harness. They exercise the same code path a Unity client
    /// would: guest login, matchmaking, hub calls, reconnection and recovery.
    /// </summary>
    [Collection(ServerCollection.Name)]
    public sealed class IntegrationTests
    {
        private readonly ServerFixture _fixture;

        public IntegrationTests(ServerFixture fixture)
        {
            _fixture = fixture;
        }

        [Fact]
        public async Task TwoClients_MatchAndFinishTheMatch()
        {
            var context = NewContext(nameof(TwoClients_MatchAndFinishTheMatch));
            var (a, b) = await MatchSetup.PairAsync(_fixture.Server, context, "finish");

            await using (a)
            await using (b)
            {
                var finished = await MatchSetup.PlayToCompletionAsync(a, b, TimeSpan.FromSeconds(120));

                Assert.Equal(MatchPhase.Finished, finished.State.Phase);
                Assert.NotEqual(CheckerColor.None, finished.State.Winner);
                Assert.True(finished.State.Score.Max() >= finished.State.TargetPoints);
            }
        }

        [Fact]
        public async Task Disconnect_WithinGrace_RecoversWithASnapshot()
        {
            var context = NewContext(nameof(Disconnect_WithinGrace_RecoversWithASnapshot));
            var (a, b) = await MatchSetup.PairAsync(_fixture.Server, context, "reconnect");

            await using (a)
            await using (b)
            {
                var mover = a.Snapshot!.YouAreWhite ? a : b;
                var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30));
                var moves = new AutoPlayer(mover).ChooseTurn(snapshot.State.Board, mover.MyColor, snapshot.State.Dice!.Remaining);
                await mover.Client.SubmitTurnAsync(moves.ToArray());

                var dropped = mover == a ? b : a;
                var versionBeforeDrop = dropped.Snapshot!.State.StateVersion;
                var startedCount = dropped.MatchStartedCount;
                var observerMark = mover.Mark();

                await dropped.Client.SimulateConnectionLossAsync();

                await mover.WaitForEventAsync(MatchEventKind.PlayerDisconnected, TimeSpan.FromSeconds(20), observerMark)
                    ;

                var recovered = await dropped.WaitForMatchStartedCountAsync(startedCount + 1, TimeSpan.FromSeconds(40))
                    ;

                Assert.Equal(MatchPhase.Playing, recovered.State.Phase);
                Assert.True(
                    recovered.State.StateVersion >= versionBeforeDrop,
                    "The recovered state must not go backwards (was " + versionBeforeDrop + ", now " + recovered.State.StateVersion + ")");

                await mover.WaitForEventAsync(MatchEventKind.PlayerReconnected, TimeSpan.FromSeconds(20), observerMark)
                    ;
            }
        }

        [Fact]
        public async Task Disconnect_OutsideGrace_ForfeitsTheMatch()
        {
            var context = NewContext(nameof(Disconnect_OutsideGrace_ForfeitsTheMatch));
            var (a, b) = await MatchSetup.PairAsync(_fixture.Server, context, "forfeit");

            await using (a)
            await using (b)
            {
                var leaver = b;
                var stayer = a;
                var stayerColor = stayer.Snapshot!.YouAreWhite ? CheckerColor.White : CheckerColor.Black;

                await leaver.Client.CloseAsync();

                var finished = await stayer.WaitForFinishedAsync(TimeSpan.FromSeconds(60));

                Assert.Equal(MatchPhase.Finished, finished.State.Phase);
                Assert.Equal(MatchEndReason.DisconnectForfeit, finished.State.EndReason);
                Assert.Equal(stayerColor, finished.State.Winner);
            }
        }

        [Fact]
        public async Task DuplicateTurn_IsAppliedExactlyOnce()
        {
            var context = NewContext(nameof(DuplicateTurn_IsAppliedExactlyOnce));
            var (a, b) = await MatchSetup.PairAsync(_fixture.Server, context, "dup");

            await using (a)
            await using (b)
            {
                var mover = a.Snapshot!.YouAreWhite ? a : b;
                var opponent = mover == a ? b : a;

                var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30));
                var startVersion = snapshot.State.StateVersion;
                var moves = new AutoPlayer(mover).ChooseTurn(snapshot.State.Board, mover.MyColor, snapshot.State.Dice!.Remaining);
                var opponentMark = opponent.Mark();

                var submission = new TurnSubmissionDto
                {
                    MatchId = snapshot.State.MatchId,
                    ClientSeq = 1,
                    ExpectedStateVersion = startVersion,
                    Moves = moves.ToArray(),
                };

                var first = await mover.Client.SubmitTurnAsync(submission);
                var second = await mover.Client.SubmitTurnAsync(submission);

                Assert.False(first.WasDuplicate);
                Assert.True(second.WasDuplicate);
                Assert.Equal(
                    first.State.Board.Points.Select(p => p.Owner + ":" + p.Count),
                    second.State.Board.Points.Select(p => p.Owner + ":" + p.Count));

                await MatchSetup.WaitForVersionAfterAsync(opponent, startVersion, TimeSpan.FromSeconds(20));

                var applied = opponent.Events.Skip(opponentMark).Count(e => e.Kind == MatchEventKind.TurnApplied);
                Assert.Equal(1, applied);
            }
        }

        [Fact]
        public async Task RejoiningWithAFreshClient_IsNotTreatedAsAReplay()
        {
            var context = NewContext(nameof(RejoiningWithAFreshClient_IsNotTreatedAsAReplay));
            var (a, b) = await MatchSetup.PairAsync(_fixture.Server, context, "rejoin");

            var mover = a.Snapshot!.YouAreWhite ? a : b;
            var opponent = mover == a ? b : a;
            var autoOpponent = new AutoPlayer(opponent);

            VirtualPlayer? rejoined = null;
            try
            {
                autoOpponent.Start();

                var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30));
                var moves = new AutoPlayer(mover).ChooseTurn(snapshot.State.Board, mover.MyColor, snapshot.State.Dice!.Remaining);
                var first = await mover.Client.SubmitTurnAsync(moves.ToArray());
                Assert.False(first.WasDuplicate);

                var matchId = snapshot.State.MatchId;
                var deviceId = mover.DeviceId;
                var name = mover.Name;

                // Leaving the app destroys the client instance, and with it the sequence counter.
                await mover.Client.CloseAsync();
                await mover.DisposeAsync();

                // A brand new client with the same device identity rejoins the same match.
                rejoined = new VirtualPlayer(name, deviceId, _fixture.Server.ServerAddress, context.Log);
                await rejoined.ConnectAsync();
                var recovered = await rejoined.Client.JoinMatchAsync(matchId);
                Assert.Equal(matchId, recovered.State.MatchId);

                var turn = await MatchSetup.WaitForMyTurnAsync(rejoined, TimeSpan.FromSeconds(60));
                var versionBefore = turn.State.StateVersion;
                var nextMoves = new AutoPlayer(rejoined).ChooseTurn(turn.State.Board, rejoined.MyColor, turn.State.Dice!.Remaining);
                var second = await rejoined.Client.SubmitTurnAsync(nextMoves.ToArray());

                Assert.False(second.WasDuplicate);
                Assert.True(
                    second.State.StateVersion > versionBefore,
                    "The turn must advance the board instead of rewinding it (was "
                    + versionBefore + ", now " + second.State.StateVersion + ")");
            }
            finally
            {
                await autoOpponent.StopAsync();

                if (rejoined is not null)
                {
                    await rejoined.DisposeAsync();
                }

                await a.DisposeAsync();
                await b.DisposeAsync();
            }
        }

        [Fact]
        public async Task BotFallback_PairsWithABotAfterTheTimeout()
        {
            var context = NewContext(nameof(BotFallback_PairsWithABotAfterTheTimeout));
            var player = new VirtualPlayer("A-bot", "device-a-bot", _fixture.Server.ServerAddress, context.Log);

            await using (player)
            {
                await player.ConnectAsync();
                await player.Client.EnqueueAsync();

                var ticket = await player.WaitForMatchedAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(MatchmakingStatus.MatchedWithBot, ticket.Status);

                var snapshot = await player.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30));
                var opponent = snapshot.YouAreWhite ? snapshot.Black : snapshot.White;

                Assert.True(opponent.IsBot, "The bot seat must be flagged transparently in the DTO");
                Assert.Equal(MatchPhase.Playing, snapshot.State.Phase);
            }
        }

        [Fact]
        public async Task SlowBot_DoesNotDelayDisconnectHandling()
        {
            var context = NewContext(nameof(SlowBot_DoesNotDelayDisconnectHandling));

            const int botDelayMs = 8000;
            const int graceSeconds = 5;

            // A bot that takes far longer than the disconnect grace period to think.
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "20",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = graceSeconds.ToString(),
                ["Match__BotDelayMs"] = botDelayMs.ToString(),
                ["Matchmaking__BotFallbackSeconds"] = "2",
            });

            var player = new VirtualPlayer("A-slowbot", "device-a-slowbot", server.ServerAddress, context.Log);
            await player.ConnectAsync();
            await player.Client.EnqueueAsync();
            await player.WaitForMatchedAsync(TimeSpan.FromSeconds(30));

            var snapshot = await player.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30));
            var matchId = snapshot.State.MatchId;
            var botColor = snapshot.White.IsBot ? CheckerColor.White : CheckerColor.Black;

            var auto = new AutoPlayer(player);
            auto.Start();

            // Wait until the bot owns the turn; from that moment the server is "thinking".
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                var current = player.Snapshot;
                if (current is not null && current.State.Turn == botColor && current.State.Dice is not null)
                {
                    break;
                }

                await Task.Delay(20);
            }

            await auto.StopAsync();

            var atDrop = player.Snapshot;
            Assert.NotNull(atDrop);
            Assert.Equal(botColor, atDrop!.State.Turn);

            var droppedAt = DateTime.UtcNow;
            await player.Client.CloseAsync();

            // Reconnect after the grace period but well before the bot's delay would elapse.
            await Task.Delay((graceSeconds * 1000) + 1200);

            var reconnected = new VirtualPlayer("A-slowbot-2", player.DeviceId, server.ServerAddress, context.Log);
            await reconnected.ConnectAsync();
            await using (reconnected)
            {
                var recovered = await reconnected.Client.JoinMatchAsync(matchId);
                var elapsed = DateTime.UtcNow - droppedAt;

                Assert.Equal(MatchPhase.Finished, recovered.State.Phase);
                Assert.Equal(MatchEndReason.DisconnectForfeit, recovered.State.EndReason);
                Assert.Equal(botColor, recovered.State.Winner);
                Assert.True(
                    elapsed < TimeSpan.FromMilliseconds(botDelayMs),
                    "The forfeit must complete before the slow bot would have finished computing (took " +
                    elapsed.TotalMilliseconds.ToString("F0") + " ms)");
            }

            await player.DisposeAsync();
        }

        [Fact]
        public async Task ServerRestart_ResumesTheMatch()
        {
            var context = NewContext(nameof(ServerRestart_ResumesTheMatch));

            var settings = new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "600",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "0",
                ["Match__RestartPolicy"] = "Resume",
                ["Matchmaking__BotFallbackSeconds"] = "600",
                // Pinned so the same device id resolves to the same player id after the restart.
                ["Auth__SigningKey"] = "cmVzdGFydC1zY2VuYXJpby1zaWduaW5nLWtleS0wMTIzNDU2Nzg5YWJjZGVm",
                ["Auth__DeviceIdPepper"] = "cmVzdGFydC1zY2VuYXJpby1kZXZpY2UtcGVwcGVyLTAxMjM0NTY3ODlhYmNkZWY",
            };

            var server = await ServerHarness.StartAsync(settings);
            var grpcPort = server.GrpcPort;
            var healthPort = server.HealthPort;
            var databasePath = server.DatabasePath;
            var address = server.ServerAddress;

            var a = new VirtualPlayer("A-restart", "device-a-restart", address, context.Log);
            var b = new VirtualPlayer("B-restart", "device-b-restart", address, context.Log);

            try
            {
                await a.ConnectAsync();
                await b.ConnectAsync();
                await a.Client.EnqueueAsync();
                await b.Client.EnqueueAsync();

                var snapshotA = await a.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30));
                var snapshotB = await b.WaitForMatchStartedAsync(TimeSpan.FromSeconds(30));
                var matchId = snapshotA.State.MatchId;
                Assert.Equal(matchId, snapshotB.State.MatchId);

                var autoA = new AutoPlayer(a);
                var autoB = new AutoPlayer(b);
                autoA.Start();
                autoB.Start();

                await MatchSetup.WaitForVersionAfterAsync(a, snapshotA.State.StateVersion + 4, TimeSpan.FromSeconds(60))
                    ;
                await autoA.StopAsync();
                await autoB.StopAsync();

                var versionBeforeKill = await MatchSetup.WaitForStableVersionAsync(a, TimeSpan.FromSeconds(15))
                    ;
                var startedCountA = a.MatchStartedCount;
                var startedCountB = b.MatchStartedCount;

                await server.KillAsync();
                await a.WaitForConnectionStateAsync(ConnectionState.Reconnecting, TimeSpan.FromSeconds(30));
                await b.WaitForConnectionStateAsync(ConnectionState.Reconnecting, TimeSpan.FromSeconds(30));
                await Task.Delay(1000);

                await using var restarted = await ServerHarness.StartAsync(
                    settings,
                    grpcPort: grpcPort,
                    healthPort: healthPort,
                    databasePath: databasePath);

                var recoveredA = await a.WaitForMatchStartedCountAsync(startedCountA + 1, TimeSpan.FromSeconds(60))
                    ;
                var recoveredB = await b.WaitForMatchStartedCountAsync(startedCountB + 1, TimeSpan.FromSeconds(60))
                    ;

                Assert.Equal(matchId, recoveredA.State.MatchId);
                Assert.Equal(matchId, recoveredB.State.MatchId);
                Assert.Equal(MatchPhase.Playing, recoveredA.State.Phase);
                Assert.True(
                    recoveredA.State.StateVersion >= versionBeforeKill,
                    "The recovered state must not go backwards (was " + versionBeforeKill + ", now " + recoveredA.State.StateVersion + ")");

                // One in-flight turn can advance the version by two (the turn plus the next roll).
                Assert.True(
                    recoveredA.State.StateVersion <= versionBeforeKill + 2,
                    "The recovered state must not be more than one turn ahead (was " + versionBeforeKill + ", now " + recoveredA.State.StateVersion + ")");
                Assert.Equal(recoveredA.State.StateVersion, recoveredB.State.StateVersion);
            }
            finally
            {
                await a.DisposeAsync();
                await b.DisposeAsync();
                await server.DisposeAsync();
            }
        }

        private static ScenarioContext NewContext(string name)
        {
            return new ScenarioContext(name, _ => { });
        }
    }

    /// <summary>Name of the collection that shares one live server process.</summary>
    public static class ServerCollection
    {
        public const string Name = "live-server";
    }

    /// <summary>
    /// Starts one real server for the whole integration collection. The settings are the
    /// ones the acceptance criteria need: short matches, a short disconnect grace period
    /// and a fast bot fallback.
    /// </summary>
    public sealed class ServerFixture : IAsyncLifetime
    {
        private ServerHarness? _server;

        internal ServerHarness Server => _server
            ?? throw new InvalidOperationException("The server fixture has not been initialised.");

        public async Task InitializeAsync()
        {
            _server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "600",
                ["Match__DisconnectGraceSeconds"] = "6",
                ["Match__BotDelayMs"] = "0",
                // Integration runs play hundreds of turns; the pre-roll cube window would add
                // its delay to every single one.
                ["Match__PreRollCubeWindowSeconds"] = "0",
                // Deterministic harness: white always starts. Tournament opening rolls have
                // their own unit tests.
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "3",
            });
        }

        public async Task DisposeAsync()
        {
            if (_server is not null)
            {
                await _server.DisposeAsync();
                _server = null;
            }
        }
    }

    [CollectionDefinition(ServerCollection.Name)]
    public sealed class ServerCollectionDefinition : ICollectionFixture<ServerFixture>
    {
    }
}
