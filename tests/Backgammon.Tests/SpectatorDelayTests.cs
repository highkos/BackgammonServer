using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Server.Configuration;
using Backgammon.Server.Spectator;
using Backgammon.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>Records everything a spectator connection receives.</summary>
    internal sealed class RecordingSpectatorReceiver : ISpectatorHubReceiver
    {
        private readonly ConcurrentQueue<(long AtMs, SpectatorEventDto Event)> _events =
            new ConcurrentQueue<(long, SpectatorEventDto)>();

        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public int EndedCount;

        public int CountChanges;

        public IReadOnlyList<(long AtMs, SpectatorEventDto Event)> Events => _events.ToArray();

        public void OnSpectatorEvent(SpectatorEventDto matchEvent)
        {
            _events.Enqueue((_clock.ElapsedMilliseconds, matchEvent));
        }

        public void OnSpectatorMatchEnded(SpectatorMatchEndedDto ended)
        {
            Interlocked.Increment(ref EndedCount);
        }

        public void OnSpectatorCountChanged(string matchId, int spectatorCount)
        {
            Interlocked.Increment(ref CountChanges);
        }
    }

    public sealed class SpectatorDelayTests
    {
        private static SpectatorBroadcastService Create(
            SpectatorGroupRegistry groups,
            int delayMs,
            bool enabled = true)
        {
            return new SpectatorBroadcastService(
                groups,
                Options.Create(new SpectatorOptions
                {
                    Enabled = enabled,
                    BroadcastDelayMs = delayMs,
                    MaxSpectatorsPerMatch = 10,
                }),
                NullLogger<SpectatorBroadcastService>.Instance);
        }

        private static MatchEventDto Event(string matchId, MatchEventKind kind = MatchEventKind.TurnApplied)
        {
            return new MatchEventDto
            {
                MatchId = matchId,
                Kind = kind,
                StateVersion = 3,
                State = new MatchStateDto { MatchId = matchId, StateVersion = 3 },
            };
        }

        [Fact]
        public async Task EventsAreDeliveredOnlyAfterTheDelay()
        {
            var groups = new SpectatorGroupRegistry();
            var receiver = new RecordingSpectatorReceiver();
            Assert.True(groups.TryAdd("m1", "p_spec", receiver, 10));

            const int delayMs = 750;
            using var service = Create(groups, delayMs: delayMs);
            service.Enqueue(Event("m1"));

            // Measure instead of assuming: a loaded machine may schedule the check long after
            // the delay expired, which made a fixed "still empty" assertion flaky.
            var enqueuedAt = Stopwatch.GetTimestamp();
            await Task.Delay(200);
            var elapsedBeforeCheck = Stopwatch.GetElapsedTime(enqueuedAt).TotalMilliseconds;

            if (elapsedBeforeCheck < delayMs)
            {
                Assert.Empty(receiver.Events);
            }

            await Wait.UntilAsync(() => receiver.Events.Count == 1, "the delayed event arrives", 5000);

            var received = receiver.Events[0];
            Assert.True(received.AtMs >= delayMs - 150,
                "Event arrived after " + received.AtMs + " ms, expected about " + delayMs + " ms.");
            Assert.Equal(3, received.Event.StateVersion);
            Assert.Equal("m1", received.Event.MatchId);
        }

        [Fact]
        public async Task NoDelayDeliversImmediately()
        {
            var groups = new SpectatorGroupRegistry();
            var receiver = new RecordingSpectatorReceiver();
            Assert.True(groups.TryAdd("m1", "p_spec", receiver, 10));

            using var service = Create(groups, delayMs: 0);
            service.Enqueue(Event("m1"));

            await Wait.UntilAsync(() => receiver.Events.Count == 1, "the delayed event arrives", 5000);
            Assert.Single(receiver.Events);
        }

        [Fact]
        public async Task DisabledSpectatingDropsEvents()
        {
            var groups = new SpectatorGroupRegistry();
            var receiver = new RecordingSpectatorReceiver();
            Assert.True(groups.TryAdd("m1", "p_spec", receiver, 10));

            using var service = Create(groups, delayMs: 0, enabled: false);
            service.Enqueue(Event("m1"));

            await Task.Delay(200);
            Assert.Empty(receiver.Events);
        }

        [Fact]
        public async Task MatchFinishedEndsTheStreamAndClearsTheGroup()
        {
            var groups = new SpectatorGroupRegistry();
            var receiver = new RecordingSpectatorReceiver();
            Assert.True(groups.TryAdd("m1", "p_spec", receiver, 10));

            using var service = Create(groups, delayMs: 0);
            service.Enqueue(Event("m1", MatchEventKind.MatchFinished));

            await Wait.UntilAsync(() => Volatile.Read(ref receiver.EndedCount) == 1, "the match-ended event arrives", 5000);
            Assert.Equal(0, groups.CountFor("m1"));
        }

        [Fact]
        public void GroupRejectsBeyondCapacity()
        {
            var groups = new SpectatorGroupRegistry();

            Assert.True(groups.TryAdd("m1", "p1", new RecordingSpectatorReceiver(), 1));
            Assert.False(groups.TryAdd("m1", "p2", new RecordingSpectatorReceiver(), 1));

            // Re-adding an existing member is always allowed.
            Assert.True(groups.TryAdd("m1", "p1", new RecordingSpectatorReceiver(), 1));
        }

        [Fact]
        public void RemovePlayerDropsEverySubscription()
        {
            var groups = new SpectatorGroupRegistry();
            groups.TryAdd("m1", "p1", new RecordingSpectatorReceiver(), 10);
            groups.TryAdd("m2", "p1", new RecordingSpectatorReceiver(), 10);

            var removed = groups.RemovePlayer("p1");

            Assert.Equal(2, removed.Count);
            Assert.Equal(0, groups.CountFor("m1"));
            Assert.Equal(0, groups.CountFor("m2"));
            Assert.Empty(groups.WatchedMatches("p1"));
        }
    }
}
