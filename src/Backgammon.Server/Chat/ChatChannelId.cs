using System;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Infrastructure;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// A parsed chat channel identifier.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Channel identifiers are structural, not opaque: <c>match:{matchId}</c>,
    /// <c>room:{roomId}</c> and <c>dm:{lowPlayerId}:{highPlayerId}</c>. The server always
    /// re-derives membership from the identifier, so a client cannot widen its own access
    /// by inventing one.
    /// </para>
    /// <para>
    /// Direct-message identifiers are canonicalised by sorting the two player ids
    /// ordinally, so both participants always address the same channel.
    /// </para>
    /// </remarks>
    public readonly struct ChatChannelId : IEquatable<ChatChannelId>
    {
        private const string MatchPrefix = "match:";
        private const string RoomPrefix = "room:";
        private const string DirectPrefix = "dm:";

        /// <summary>Longest accepted identifier, matching the database column width.</summary>
        public const int MaxLength = 160;

        private ChatChannelId(ChatChannelKind kind, string value, string key)
        {
            Kind = kind;
            Value = value;
            Key = key;
        }

        public ChatChannelKind Kind { get; }

        /// <summary>Canonical identifier, e.g. <c>dm:p_a:p_b</c>.</summary>
        public string Value { get; }

        /// <summary>Kind-specific payload: match id, room id, or <c>low:high</c>.</summary>
        public string Key { get; }

        public static ChatChannelId ForMatch(string matchId)
        {
            RequireSegment(matchId, nameof(matchId));
            return new ChatChannelId(ChatChannelKind.Match, MatchPrefix + matchId, matchId);
        }

        public static ChatChannelId ForRoom(string roomId)
        {
            RequireSegment(roomId, nameof(roomId));
            return new ChatChannelId(ChatChannelKind.Room, RoomPrefix + roomId, roomId);
        }

        public static ChatChannelId ForDirect(string playerA, string playerB)
        {
            RequireSegment(playerA, nameof(playerA));
            RequireSegment(playerB, nameof(playerB));

            if (string.Equals(playerA, playerB, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.InvalidRequest, "A direct channel needs two different players.");
            }

            var low = string.CompareOrdinal(playerA, playerB) <= 0 ? playerA : playerB;
            var high = string.CompareOrdinal(playerA, playerB) <= 0 ? playerB : playerA;
            var key = low + ":" + high;
            return new ChatChannelId(ChatChannelKind.Direct, DirectPrefix + key, key);
        }

        /// <summary>
        /// Parses a client-supplied identifier. Throws <see cref="ErrorCode.ChatChannelNotFound"/>
        /// for anything malformed, so a probe cannot distinguish "bad syntax" from "no access".
        /// </summary>
        public static ChatChannelId Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value!.Length > MaxLength)
            {
                throw NotFound();
            }

            if (value.StartsWith(MatchPrefix, StringComparison.Ordinal))
            {
                var matchId = value.Substring(MatchPrefix.Length);
                if (!IsSegment(matchId))
                {
                    throw NotFound();
                }

                return new ChatChannelId(ChatChannelKind.Match, value, matchId);
            }

            if (value.StartsWith(RoomPrefix, StringComparison.Ordinal))
            {
                var roomId = value.Substring(RoomPrefix.Length);
                if (!IsSegment(roomId))
                {
                    throw NotFound();
                }

                return new ChatChannelId(ChatChannelKind.Room, value, roomId);
            }

            if (value.StartsWith(DirectPrefix, StringComparison.Ordinal))
            {
                var rest = value.Substring(DirectPrefix.Length);
                var parts = rest.Split(':');
                if (parts.Length != 2 || !IsSegment(parts[0]) || !IsSegment(parts[1]))
                {
                    throw NotFound();
                }

                return ForDirect(parts[0], parts[1]);
            }

            throw NotFound();
        }

        /// <summary>True when <paramref name="playerId"/> is one of the two direct-message participants.</summary>
        public bool IsDirectParticipant(string playerId)
        {
            if (Kind != ChatChannelKind.Direct)
            {
                return false;
            }

            var separator = Key.IndexOf(':');
            if (separator <= 0)
            {
                return false;
            }

            return string.Equals(Key.Substring(0, separator), playerId, StringComparison.Ordinal)
                || string.Equals(Key.Substring(separator + 1), playerId, StringComparison.Ordinal);
        }

        /// <summary>Returns the other participant of a direct channel.</summary>
        public string OtherDirectParticipant(string playerId)
        {
            var separator = Key.IndexOf(':');
            var low = Key.Substring(0, separator);
            var high = Key.Substring(separator + 1);
            return string.Equals(low, playerId, StringComparison.Ordinal) ? high : low;
        }

        public bool Equals(ChatChannelId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is ChatChannelId other && Equals(other);

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);

        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(ChatChannelId left, ChatChannelId right) => left.Equals(right);

        public static bool operator !=(ChatChannelId left, ChatChannelId right) => !left.Equals(right);

        private static GameException NotFound() =>
            new GameException(ErrorCode.ChatChannelNotFound, "The channel does not exist or is not accessible.");

        private static void RequireSegment(string? value, string name)
        {
            if (!IsSegment(value))
            {
                throw new GameException(ErrorCode.InvalidRequest, name + " is not a valid channel segment.");
            }
        }

        private static bool IsSegment(string? value)
        {
            if (string.IsNullOrEmpty(value) || value!.Length > 64)
            {
                return false;
            }

            foreach (var c in value)
            {
                var ok = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '_' || c == '-';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
