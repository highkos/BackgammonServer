using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Server.Spectator
{
    /// <summary>
    /// Live spectator membership, one set per match plus a reverse index of what each
    /// player is watching.
    /// </summary>
    /// <remarks>
    /// Spectators are tracked separately from the match group on purpose: they must never
    /// receive a live event, only the delayed stream produced by
    /// <see cref="SpectatorBroadcastService"/>.
    /// </remarks>
    public sealed class SpectatorGroupRegistry
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ISpectatorHubReceiver>> _byMatch =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, ISpectatorHubReceiver>>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _byPlayer =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>(StringComparer.Ordinal);

        public int CountFor(string matchId)
        {
            return !string.IsNullOrEmpty(matchId) && _byMatch.TryGetValue(matchId, out var set) ? set.Count : 0;
        }

        public IReadOnlyCollection<string> WatchedMatches(string playerId)
        {
            if (string.IsNullOrEmpty(playerId) || !_byPlayer.TryGetValue(playerId, out var set))
            {
                return Array.Empty<string>();
            }

            return set.Keys.ToList();
        }

        public bool IsWatching(string playerId, string matchId)
        {
            return !string.IsNullOrEmpty(playerId)
                && !string.IsNullOrEmpty(matchId)
                && _byPlayer.TryGetValue(playerId, out var set)
                && set.ContainsKey(matchId);
        }

        /// <summary>Adds a spectator. Returns false when the match is already at capacity.</summary>
        public bool TryAdd(string matchId, string playerId, ISpectatorHubReceiver client, int maxSpectators)
        {
            if (string.IsNullOrEmpty(matchId) || string.IsNullOrEmpty(playerId) || client is null)
            {
                return false;
            }

            var set = _byMatch.GetOrAdd(matchId, static _ => new ConcurrentDictionary<string, ISpectatorHubReceiver>(StringComparer.Ordinal));

            if (!set.ContainsKey(playerId) && set.Count >= maxSpectators)
            {
                return false;
            }

            set[playerId] = client;
            _byPlayer.GetOrAdd(playerId, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[matchId] = 0;
            return true;
        }

        public void Remove(string matchId, string playerId)
        {
            if (string.IsNullOrEmpty(matchId) || string.IsNullOrEmpty(playerId))
            {
                return;
            }

            if (_byMatch.TryGetValue(matchId, out var set))
            {
                set.TryRemove(playerId, out _);
            }

            if (_byPlayer.TryGetValue(playerId, out var watched))
            {
                watched.TryRemove(matchId, out _);
            }
        }

        /// <summary>Drops every subscription held by a player, used when their connection closes.</summary>
        public IReadOnlyCollection<string> RemovePlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId) || !_byPlayer.TryRemove(playerId, out var watched))
            {
                return Array.Empty<string>();
            }

            foreach (var matchId in watched.Keys)
            {
                if (_byMatch.TryGetValue(matchId, out var set))
                {
                    set.TryRemove(playerId, out _);
                }
            }

            return watched.Keys.ToList();
        }

        public void RemoveMatch(string matchId)
        {
            if (string.IsNullOrEmpty(matchId) || !_byMatch.TryRemove(matchId, out var set))
            {
                return;
            }

            foreach (var playerId in set.Keys)
            {
                if (_byPlayer.TryGetValue(playerId, out var watched))
                {
                    watched.TryRemove(matchId, out _);
                }
            }
        }

        public void Broadcast(string matchId, Action<ISpectatorHubReceiver> send)
        {
            if (string.IsNullOrEmpty(matchId) || send is null || !_byMatch.TryGetValue(matchId, out var set))
            {
                return;
            }

            foreach (var client in set.Values)
            {
                try
                {
                    send(client);
                }
                catch (Exception)
                {
                    // A dead spectator connection must never break the broadcast loop.
                }
            }
        }
    }
}
