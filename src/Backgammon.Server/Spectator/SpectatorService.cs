using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Backgammon.Server.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Spectator
{
    /// <summary>
    /// Read-only match observation: listing live matches, joining and leaving.
    /// </summary>
    /// <remarks>
    /// A spectator is never a match participant. Joining is refused for the two seated
    /// players, for anyone either player has blocked, and for anyone who has already hit
    /// the per-minute join limit.
    /// </remarks>
    public sealed class SpectatorService
    {
        private readonly MatchSessionRegistry _matches;
        private readonly SpectatorGroupRegistry _groups;
        private readonly SpectatorBroadcastService _broadcast;
        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly SpectatorOptions _options;
        private readonly ILogger<SpectatorService> _log;

        private readonly ConcurrentDictionary<string, ConcurrentQueue<long>> _joins =
            new ConcurrentDictionary<string, ConcurrentQueue<long>>(StringComparer.Ordinal);

        public SpectatorService(
            MatchSessionRegistry matches,
            SpectatorGroupRegistry groups,
            SpectatorBroadcastService broadcast,
            IDbContextFactory<BackgammonDbContext> factory,
            IOptions<SpectatorOptions> options,
            ILogger<SpectatorService> log)
        {
            _matches = matches ?? throw new ArgumentNullException(nameof(matches));
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _broadcast = broadcast ?? throw new ArgumentNullException(nameof(broadcast));
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public Task<LiveMatchesDto> ListLiveMatchesAsync(string playerId, int limit, CancellationToken ct)
        {
            EnsureEnabled();

            var take = limit <= 0 ? 20 : Math.Min(limit, 100);

            var live = _matches.ActiveSessions
                .Where(s => s.Phase == MatchPhase.Playing)
                .Where(s => !string.Equals(s.White.PlayerId, playerId, StringComparison.Ordinal)
                    && !string.Equals(s.Black.PlayerId, playerId, StringComparison.Ordinal))
                .OrderByDescending(s => s.StateVersion)
                .Take(take)
                .Select(s => new LiveMatchDto
                {
                    MatchId = s.MatchId,
                    WhiteName = s.White.DisplayName,
                    BlackName = s.Black.DisplayName,
                    WhiteRating = s.White.Rating,
                    BlackRating = s.Black.Rating,
                    Score = new[] { 0, 0 },
                    SpectatorCount = _groups.CountFor(s.MatchId),
                    StartedAtUnixMs = 0,
                })
                .ToArray();

            return Task.FromResult(new LiveMatchesDto { Matches = live });
        }

        public async Task<SpectatorJoinResultDto> JoinAsync(
            string playerId,
            string matchId,
            ISpectatorHubReceiver client,
            CancellationToken ct)
        {
            EnsureEnabled();

            if (string.IsNullOrWhiteSpace(matchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "A match id is required.");
            }

            var session = _matches.Get(matchId)
                ?? throw new GameException(ErrorCode.SpectatorMatchNotLive, "That match is not live.");

            if (session.Phase != MatchPhase.Playing)
            {
                throw new GameException(ErrorCode.SpectatorMatchNotLive, "That match is not live.");
            }

            if (string.Equals(session.White.PlayerId, playerId, StringComparison.Ordinal)
                || string.Equals(session.Black.PlayerId, playerId, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.SpectatorNotAllowed, "You are playing in that match.");
            }

            var watched = _groups.WatchedMatches(playerId);
            if (watched.Count >= _options.MaxWatchedMatchesPerPlayer && !_groups.IsWatching(playerId, matchId))
            {
                throw new GameException(ErrorCode.SpectatorLimitReached, "You are watching too many matches.");
            }

            await EnsureNotBlockedAsync(playerId, session, ct).ConfigureAwait(false);

            EnforceJoinRate(playerId);

            if (!_groups.TryAdd(matchId, playerId, client, _options.MaxSpectatorsPerMatch))
            {
                throw new GameException(ErrorCode.SpectatorLimitReached, "That match has no room for more spectators.");
            }

            var snapshot = await session.GetSnapshotAsync(playerId, ct).ConfigureAwait(false);
            var count = _groups.CountFor(matchId);

            _groups.Broadcast(matchId, receiver => receiver.OnSpectatorCountChanged(matchId, count));

            _log.LogInformation("Player {PlayerId} is now spectating match {MatchId}.", playerId, matchId);

            return new SpectatorJoinResultDto
            {
                MatchId = matchId,
                SpectatorCount = count,
                DelayMs = _broadcast.DelayMs,
                Snapshot = new SpectatorSnapshotDto
                {
                    State = snapshot.State,
                    White = snapshot.White,
                    Black = snapshot.Black,
                    DelayMs = _broadcast.DelayMs,
                    SpectatorCount = count,
                },
            };
        }

        public Task LeaveAsync(string playerId, string matchId)
        {
            if (string.IsNullOrWhiteSpace(matchId))
            {
                return Task.CompletedTask;
            }

            _groups.Remove(matchId, playerId);
            var count = _groups.CountFor(matchId);
            _groups.Broadcast(matchId, receiver => receiver.OnSpectatorCountChanged(matchId, count));
            return Task.CompletedTask;
        }

        /// <summary>Drops every subscription held by a player when their connection closes.</summary>
        public void LeaveAll(string playerId)
        {
            foreach (var matchId in _groups.RemovePlayer(playerId))
            {
                var count = _groups.CountFor(matchId);
                _groups.Broadcast(matchId, receiver => receiver.OnSpectatorCountChanged(matchId, count));
            }
        }

        private void EnsureEnabled()
        {
            if (!_options.Enabled)
            {
                throw new GameException(ErrorCode.SpectatorDisabled, "Spectating is not available.");
            }
        }

        private async Task EnsureNotBlockedAsync(string playerId, MatchSession session, CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            if (await SocialService.IsBlockedEitherWayAsync(db, playerId, session.White.PlayerId, ct).ConfigureAwait(false)
                || await SocialService.IsBlockedEitherWayAsync(db, playerId, session.Black.PlayerId, ct).ConfigureAwait(false))
            {
                throw new GameException(ErrorCode.SpectatorNotAllowed, "You cannot spectate that match.");
            }
        }

        private void EnforceJoinRate(string playerId)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var windowStart = now - 60_000;

            var queue = _joins.GetOrAdd(playerId, static _ => new ConcurrentQueue<long>());
            while (queue.TryPeek(out var oldest) && oldest < windowStart)
            {
                queue.TryDequeue(out _);
            }

            if (queue.Count >= _options.JoinPerMinute)
            {
                throw new GameException(ErrorCode.RateLimited, "Too many spectator joins. Slow down.");
            }

            queue.Enqueue(now);
        }
    }
}
