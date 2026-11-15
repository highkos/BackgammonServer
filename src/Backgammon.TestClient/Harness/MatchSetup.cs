using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;

namespace Backgammon.TestClient.Harness
{
    /// <summary>Shared building blocks for the scenarios.</summary>
    internal static class MatchSetup
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Connects two players, enqueues both and waits until both hold a snapshot.</summary>
        public static async Task<(VirtualPlayer A, VirtualPlayer B)> PairAsync(
            ServerHarness server,
            ScenarioContext context,
            string prefix,
            TimeSpan? timeout = null)
        {
            var limit = timeout ?? DefaultTimeout;

            var a = new VirtualPlayer("A-" + prefix, "device-a-" + prefix, server.ServerAddress, context.Log);
            var b = new VirtualPlayer("B-" + prefix, "device-b-" + prefix, server.ServerAddress, context.Log);

            await a.ConnectAsync().ConfigureAwait(false);
            await b.ConnectAsync().ConfigureAwait(false);

            await a.Client.EnqueueAsync().ConfigureAwait(false);
            await b.Client.EnqueueAsync().ConfigureAwait(false);

            var ticketA = await a.WaitForMatchedAsync(limit).ConfigureAwait(false);
            var ticketB = await b.WaitForMatchedAsync(limit).ConfigureAwait(false);

            Check.Equal(MatchmakingStatus.Matched, ticketA.Status, "Player A should be matched with a human");
            Check.Equal(MatchmakingStatus.Matched, ticketB.Status, "Player B should be matched with a human");
            Check.Equal(ticketA.MatchId, ticketB.MatchId, "Both players must land in the same match");

            var snapshotA = await a.WaitForMatchStartedAsync(limit).ConfigureAwait(false);
            var snapshotB = await b.WaitForMatchStartedAsync(limit).ConfigureAwait(false);

            Check.Equal(snapshotA.State.MatchId, snapshotB.State.MatchId, "Both snapshots must describe the same match");
            Check.NotEqual(snapshotA.YouAreWhite, snapshotB.YouAreWhite, "The two players must hold opposite colours");

            return (a, b);
        }

        /// <summary>Runs both auto-players until the match reaches a terminal phase.</summary>
        public static async Task<MatchSnapshotDto> PlayToCompletionAsync(
            VirtualPlayer a,
            VirtualPlayer b,
            TimeSpan timeout,
            int pollIntervalMs = 15)
        {
            var autoA = new AutoPlayer(a, pollIntervalMs);
            var autoB = new AutoPlayer(b, pollIntervalMs);

            autoA.Start();
            autoB.Start();

            try
            {
                var finished = await a.WaitForFinishedAsync(timeout).ConfigureAwait(false);
                await b.WaitForFinishedAsync(timeout).ConfigureAwait(false);
                return finished;
            }
            finally
            {
                await autoA.StopAsync().ConfigureAwait(false);
                await autoB.StopAsync().ConfigureAwait(false);
            }
        }

        /// <summary>Waits until it is <paramref name="player"/>'s turn and the dice are known.</summary>
        public static async Task<MatchSnapshotDto> WaitForMyTurnAsync(VirtualPlayer player, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var snapshot = player.Snapshot;
                if (snapshot is not null)
                {
                    var state = snapshot.State;
                    var color = snapshot.YouAreWhite ? CheckerColor.White : CheckerColor.Black;
                    if (state.Phase == MatchPhase.Playing && !state.IsPaused && state.Turn == color && state.Dice is not null)
                    {
                        return snapshot;
                    }
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            throw new TimeoutException(player.Name + " never got a turn within " + timeout + ".");
        }

        /// <summary>Waits until the state version advances past <paramref name="version"/>.</summary>
        public static async Task<MatchSnapshotDto> WaitForVersionAfterAsync(VirtualPlayer player, int version, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var snapshot = player.Snapshot;
                if (snapshot is not null && snapshot.State.StateVersion > version)
                {
                    return snapshot;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            throw new TimeoutException(
                player.Name + " did not advance past state version " + version + " within " + timeout + ".");
        }

        /// <summary>
        /// Waits until the player's state version has stopped changing for
        /// <paramref name="settleMs"/>, so a captured version really is the last one the
        /// client observed rather than a value that is still catching up.
        /// </summary>
        public static async Task<int> WaitForStableVersionAsync(
            VirtualPlayer player,
            TimeSpan timeout,
            int settleMs = 500)
        {
            var deadline = DateTime.UtcNow + timeout;
            var last = -1;
            var stableSince = DateTime.UtcNow;

            while (DateTime.UtcNow < deadline)
            {
                var snapshot = player.Snapshot;
                var current = snapshot?.State.StateVersion ?? -1;

                if (current != last)
                {
                    last = current;
                    stableSince = DateTime.UtcNow;
                }
                else if (current >= 0 && (DateTime.UtcNow - stableSince).TotalMilliseconds >= settleMs)
                {
                    return current;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            throw new TimeoutException(
                player.Name + " never reached a stable state version within " + timeout + ".");
        }
    }
}
