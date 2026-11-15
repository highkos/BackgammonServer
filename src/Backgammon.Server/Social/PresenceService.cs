using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Social
{
    /// <summary>
    /// Tracks who is online and fans presence changes out to friends.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Presence is derived from live connections, never persisted: a server restart makes
    /// everyone offline, which is the truth.
    /// </para>
    /// <para>
    /// Fan-out is debounced per player. A mobile client that loses and regains its network
    /// three times in a second would otherwise produce three rounds of friend notifications
    /// for a state that never visibly changed.
    /// </para>
    /// </remarks>
    public sealed class PresenceService : IDisposable
    {
        private readonly ConcurrentDictionary<string, byte> _online = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly SocialGroupRegistry _groups;
        private readonly SocialOptions _options;
        private readonly ILogger<PresenceService> _log;
        private bool _disposed;

        public PresenceService(
            IDbContextFactory<BackgammonDbContext> factory,
            SocialGroupRegistry groups,
            IOptions<SocialOptions> options,
            ILogger<PresenceService> log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public bool IsOnline(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && _online.ContainsKey(playerId);
        }

        /// <summary>Marks a player online and schedules a debounced friend notification.</summary>
        public void SetOnline(string playerId)
        {
            if (string.IsNullOrEmpty(playerId) || _disposed)
            {
                return;
            }

            if (_online.TryAdd(playerId, 0))
            {
                Schedule(playerId, isOnline: true);
            }
        }

        /// <summary>Marks a player offline and schedules a debounced friend notification.</summary>
        public void SetOffline(string playerId)
        {
            if (string.IsNullOrEmpty(playerId) || _disposed)
            {
                return;
            }

            if (_online.TryRemove(playerId, out _))
            {
                Schedule(playerId, isOnline: false);
            }
        }

        public void Dispose()
        {
            _disposed = true;

            foreach (var cts in _pending.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }

            _pending.Clear();
        }

        private void Schedule(string playerId, bool isOnline)
        {
            var cts = new CancellationTokenSource();
            var previous = _pending.AddOrUpdate(playerId, cts, (_, existing) =>
            {
                existing.Cancel();
                existing.Dispose();
                return cts;
            });

            if (!ReferenceEquals(previous, cts))
            {
                cts.Cancel();
                cts.Dispose();
                return;
            }

            _ = Task.Run(() => FanOutAsync(playerId, isOnline, cts));
        }

        private async Task FanOutAsync(string playerId, bool isOnline, CancellationTokenSource cts)
        {
            try
            {
                if (_options.PresenceDebounceMs > 0)
                {
                    await Task.Delay(_options.PresenceDebounceMs, cts.Token).ConfigureAwait(false);
                }

                await using var db = await _factory.CreateDbContextAsync(cts.Token).ConfigureAwait(false);

                var self = await db.Players
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == playerId, cts.Token)
                    .ConfigureAwait(false);

                if (self is null || self.HidePresence)
                {
                    return;
                }

                var friendIds = await db.Friendships
                    .AsNoTracking()
                    .Where(f => f.Status == FriendshipStatus.Accepted
                        && (f.RequesterId == playerId || f.AddresseeId == playerId))
                    .Select(f => f.RequesterId == playerId ? f.AddresseeId : f.RequesterId)
                    .ToListAsync(cts.Token)
                    .ConfigureAwait(false);

                if (friendIds.Count == 0)
                {
                    return;
                }

                var visible = await db.Players
                    .AsNoTracking()
                    .Where(p => friendIds.Contains(p.Id) && !p.HidePresence)
                    .Select(p => p.Id)
                    .ToListAsync(cts.Token)
                    .ConfigureAwait(false);

                var payload = new PresenceChangedDto { PlayerId = playerId, IsOnline = isOnline };
                foreach (var friendId in visible)
                {
                    _groups.SendToPlayer(friendId, receiver => receiver.OnPresenceChanged(payload));
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer state change.
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Presence fan-out failed for player {PlayerId}.", playerId);
            }
            finally
            {
                if (_pending.TryRemove(new System.Collections.Generic.KeyValuePair<string, CancellationTokenSource>(playerId, cts)))
                {
                    cts.Dispose();
                }
            }
        }
    }
}
