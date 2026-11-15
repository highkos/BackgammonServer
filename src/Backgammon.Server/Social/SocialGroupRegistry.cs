using System;
using System.Collections.Concurrent;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Server.Social
{
    /// <summary>
    /// Tracks live <c>ISocialHub</c> connections so friend requests and presence changes can
    /// be pushed to the right player.
    /// </summary>
    /// <remarks>
    /// Social pushes are rare and must never be batched, so this is a plain dictionary
    /// rather than a multicast group. A second connection for the same account replaces the
    /// first, matching the "newest connection wins" rule of the match hub.
    /// </remarks>
    public sealed class SocialGroupRegistry
    {
        private readonly ConcurrentDictionary<string, ISocialHubReceiver> _players =
            new ConcurrentDictionary<string, ISocialHubReceiver>(StringComparer.Ordinal);

        public void AddPlayer(string playerId, ISocialHubReceiver client)
        {
            if (string.IsNullOrEmpty(playerId) || client is null)
            {
                return;
            }

            _players[playerId] = client;
        }

        public void RemovePlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return;
            }

            _players.TryRemove(playerId, out _);
        }

        public bool IsOnline(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && _players.ContainsKey(playerId);
        }

        public void SendToPlayer(string playerId, Action<ISocialHubReceiver> send)
        {
            if (string.IsNullOrEmpty(playerId) || send is null)
            {
                return;
            }

            if (!_players.TryGetValue(playerId, out var client))
            {
                return;
            }

            try
            {
                send(client);
            }
            catch (Exception)
            {
                // A dead connection must never break the caller.
            }
        }
    }
}
