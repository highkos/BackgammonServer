using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using MagicOnion;

namespace Backgammon.Contracts.Hubs
{
    /// <summary>Server-to-client chat callbacks.</summary>
    public interface IChatHubReceiver
    {
        /// <summary>A message was accepted on a channel the caller is a member of.</summary>
        void OnChatMessage(ChatMessageDto message);

        /// <summary>A message was hidden by moderation after the caller had already seen it.</summary>
        void OnChatMessageHidden(string channelId, string messageId);

        /// <summary>Someone joined or left a room the caller is in.</summary>
        void OnChannelMembersChanged(ChannelMembersDto members);
    }

    /// <summary>
    /// Free-text chat. Deliberately separate from <see cref="IBackgammonHub"/>: chat has a
    /// different lifetime, a different rate limit and a different error surface, and keeping
    /// it apart means a rejected chat message can never disturb a live match.
    /// </summary>
    /// <remarks>
    /// Channel identifiers are structural strings: <c>match:{matchId}</c>,
    /// <c>room:{roomId}</c> and <c>dm:{lowPlayerId}:{highPlayerId}</c>. The server always
    /// re-derives membership from the identifier; a client cannot widen its own access by
    /// inventing an identifier.
    /// </remarks>
    public interface IChatHub : IStreamingHub<IChatHub, IChatHubReceiver>
    {
        /// <summary>
        /// First call after connecting. Returns pending counters and the terms state so the
        /// client can render badges without extra round trips.
        /// </summary>
        Task<HelloResultDto> HelloAsync();

        /// <summary>Sends one message. Replaying the same <c>ClientMessageId</c> is idempotent.</summary>
        Task<SendMessageResultDto> SendMessageAsync(SendMessageRequest request);

        /// <summary>Backfills messages after a sequence gap.</summary>
        Task<GetMessagesResultDto> GetMessagesAsync(GetMessagesRequest request);

        /// <summary>Joins a room channel and starts receiving its messages.</summary>
        Task<ChannelMembersDto> JoinChannelAsync(JoinChannelRequest request);

        /// <summary>Leaves a room channel.</summary>
        Task LeaveChannelAsync(LeaveChannelRequest request);

        /// <summary>Lists the configured public rooms with live member counts.</summary>
        Task<ChatRoomsDto> ListRoomsAsync();

        /// <summary>Fetches direct messages that arrived while the caller was offline.</summary>
        Task<PendingMessagesResultDto> GetPendingMessagesAsync(GetPendingMessagesRequest request);
    }
}
