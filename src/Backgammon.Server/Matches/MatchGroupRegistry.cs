using System;
using System.Collections.Concurrent;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Spectator;
using Cysharp.Runtime.Multicast;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Matches
{
    /// <summary>
    /// Outbound push channel. The match layer never touches MagicOnion directly; it goes
    /// through this interface so match logic stays testable without a live hub.
    /// </summary>
    public interface IMatchNotifier
    {
        void MatchEvent(string matchId, MatchEventDto matchEvent);

        void MatchmakingUpdate(string playerId, MatchmakingTicketDto ticket);

        void Error(string playerId, ErrorInfo error);
    }

    /// <summary>
    /// Application-managed MagicOnion groups (MagicOnion v7 <c>IMulticastGroupProvider</c>).
    /// One group per match (players + future spectators) and one group holding every
    /// connected player for direct matchmaking notifications.
    /// </summary>
    public sealed class MatchGroupRegistry : IDisposable
    {
        private const string MatchGroupPrefix = "match:";
        private const string PlayerGroupName = "players";

        private readonly IMulticastGroupProvider _groupProvider;
        private readonly ConcurrentDictionary<string, IMulticastSyncGroup<string, IBackgammonHubReceiver>> _matchGroups =
            new ConcurrentDictionary<string, IMulticastSyncGroup<string, IBackgammonHubReceiver>>(StringComparer.Ordinal);

        private readonly IMulticastSyncGroup<string, IBackgammonHubReceiver> _players;

        public MatchGroupRegistry(IMulticastGroupProvider groupProvider)
        {
            _groupProvider = groupProvider ?? throw new ArgumentNullException(nameof(groupProvider));
            _players = _groupProvider.GetOrAddSynchronousGroup<string, IBackgammonHubReceiver>(PlayerGroupName);
        }

        public void AddPlayer(string playerId, IBackgammonHubReceiver client)
        {
            if (string.IsNullOrEmpty(playerId) || client is null)
            {
                return;
            }

            _players.Add(playerId, client);
        }

        public void RemovePlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return;
            }

            _players.Remove(playerId);
        }

        /// <summary>Sends a single message to one connected player, if that player is online.</summary>
        public void SendToPlayer<T>(string playerId, Action<IBackgammonHubReceiver, T> send, T payload)
        {
            if (string.IsNullOrEmpty(playerId) || send is null)
            {
                return;
            }

            try
            {
                send(_players.Single(playerId), payload);
            }
            catch (Exception)
            {
                // Player is not connected; nothing to deliver.
            }
        }

        public void AddMatchMember(string matchId, string playerId, IBackgammonHubReceiver client)
        {
            if (string.IsNullOrEmpty(matchId) || string.IsNullOrEmpty(playerId) || client is null)
            {
                return;
            }

            GetOrCreateMatchGroup(matchId).Add(playerId, client);
        }

        public void RemoveMatchMember(string matchId, string playerId)
        {
            if (string.IsNullOrEmpty(matchId) || string.IsNullOrEmpty(playerId))
            {
                return;
            }

            if (_matchGroups.TryGetValue(matchId, out var group))
            {
                group.Remove(playerId);
            }
        }

        public void RemoveMatchGroup(string matchId)
        {
            if (string.IsNullOrEmpty(matchId))
            {
                return;
            }

            if (_matchGroups.TryRemove(matchId, out var group))
            {
                group.Dispose();
            }
        }

        internal IMulticastSyncGroup<string, IBackgammonHubReceiver> GetOrCreateMatchGroup(string matchId)
        {
            return _matchGroups.GetOrAdd(
                matchId,
                static (key, provider) => provider.GetOrAddSynchronousGroup<string, IBackgammonHubReceiver>(MatchGroupPrefix + key),
                _groupProvider);
        }

        public void Dispose()
        {
            foreach (var key in _matchGroups.Keys)
            {
                RemoveMatchGroup(key);
            }

            _players.Dispose();
        }
    }

    /// <summary>Default <see cref="IMatchNotifier"/> backed by <see cref="MatchGroupRegistry"/>.</summary>
    public sealed class GroupMatchNotifier : IMatchNotifier
    {
        private readonly MatchGroupRegistry _groups;
        private readonly SpectatorBroadcastService _spectators;
        private readonly ILogger<GroupMatchNotifier> _log;

        public GroupMatchNotifier(
            MatchGroupRegistry groups,
            SpectatorBroadcastService spectators,
            ILogger<GroupMatchNotifier> log)
        {
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _spectators = spectators ?? throw new ArgumentNullException(nameof(spectators));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public void MatchEvent(string matchId, MatchEventDto matchEvent)
        {
            if (string.IsNullOrEmpty(matchId) || matchEvent is null)
            {
                return;
            }

            try
            {
                _groups.GetOrCreateMatchGroup(matchId).All.OnMatchEvent(matchEvent);
            }
            catch (Exception ex)
            {
                // A dead connection must never break the match actor loop.
                _log.LogWarning(ex, "Failed to broadcast match event {Kind} for match {MatchId}.", matchEvent.Kind, matchId);
            }

            // Spectators get the same event, delayed. Enqueue never blocks and never throws.
            _spectators.Enqueue(matchEvent);
        }

        public void MatchmakingUpdate(string playerId, MatchmakingTicketDto ticket)
        {
            if (string.IsNullOrEmpty(playerId) || ticket is null)
            {
                return;
            }

            try
            {
                _groups.SendToPlayer(playerId, static (receiver, payload) => receiver.OnMatchmakingUpdate(payload), ticket);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to push matchmaking update to player {PlayerId}.", playerId);
            }
        }

        public void Error(string playerId, ErrorInfo error)
        {
            if (string.IsNullOrEmpty(playerId) || error is null)
            {
                return;
            }

            try
            {
                _groups.SendToPlayer(playerId, static (receiver, payload) => receiver.OnError(payload), error);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to push error to player {PlayerId}.", playerId);
            }
        }
    }
}
