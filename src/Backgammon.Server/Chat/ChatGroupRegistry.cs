using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Tracks which chat connections are attached to which channel, and fans messages out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a plain in-memory registry rather than a MagicOnion multicast group because
    /// chat needs two things a group does not give cheaply: excluding the sender from the
    /// echo (so <c>IsMine</c> is never wrong) and a live member count for the room list.
    /// </para>
    /// <para>
    /// Chat membership is per connection, not per account: a reconnect re-joins explicitly.
    /// That matches the Stage 1 session-recovery design, where nothing about a connection
    /// survives a drop.
    /// </para>
    /// </remarks>
    public sealed class ChatGroupRegistry
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, IChatHubReceiver>> _channels =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, IChatHubReceiver>>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, IChatHubReceiver> _players =
            new ConcurrentDictionary<string, IChatHubReceiver>(StringComparer.Ordinal);

        public void AddPlayer(string playerId, IChatHubReceiver client)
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

        public void AddChannelMember(string channelId, string playerId, IChatHubReceiver client)
        {
            if (string.IsNullOrEmpty(channelId) || string.IsNullOrEmpty(playerId) || client is null)
            {
                return;
            }

            var members = _channels.GetOrAdd(
                channelId,
                _ => new ConcurrentDictionary<string, IChatHubReceiver>(StringComparer.Ordinal));
            members[playerId] = client;
        }

        public void RemoveChannelMember(string channelId, string playerId)
        {
            if (string.IsNullOrEmpty(channelId) || string.IsNullOrEmpty(playerId))
            {
                return;
            }

            if (_channels.TryGetValue(channelId, out var members))
            {
                members.TryRemove(playerId, out _);
            }
        }

        /// <summary>Removes a player from every channel. Called when the chat connection drops.</summary>
        public void RemoveFromAllChannels(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return;
            }

            foreach (var members in _channels.Values)
            {
                members.TryRemove(playerId, out _);
            }
        }

        /// <summary>Number of connections currently attached to a channel.</summary>
        public int MemberCount(string channelId)
        {
            return _channels.TryGetValue(channelId, out var members) ? members.Count : 0;
        }

        /// <summary>Player ids currently attached to a channel.</summary>
        public IReadOnlyList<string> MemberIds(string channelId)
        {
            if (_channels.TryGetValue(channelId, out var members))
            {
                return members.Keys.ToList();
            }

            return Array.Empty<string>();
        }

        /// <summary>Pushes to every member of a channel except the excluded player.</summary>
        public void Broadcast(string channelId, string? excludedPlayerId, Action<IChatHubReceiver> send)
        {
            if (string.IsNullOrEmpty(channelId) || send is null)
            {
                return;
            }

            if (!_channels.TryGetValue(channelId, out var members))
            {
                return;
            }

            foreach (var pair in members)
            {
                if (excludedPlayerId is not null && string.Equals(pair.Key, excludedPlayerId, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    send(pair.Value);
                }
                catch (Exception)
                {
                    // A dead connection must never break the fan-out.
                }
            }
        }

        /// <summary>Pushes to one connected player, if that player is online.</summary>
        public void SendToPlayer(string playerId, Action<IChatHubReceiver> send)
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
                // Player is not connected; nothing to deliver.
            }
        }

        public bool IsOnline(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && _players.ContainsKey(playerId);
        }
    }
}
