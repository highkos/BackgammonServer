using System;
using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>Kind of chat channel. The numeric values are part of the wire contract.</summary>
    public enum ChatChannelKind : byte
    {
        /// <summary><c>match:{matchId}</c> — only the two seated players.</summary>
        Match = 0,

        /// <summary><c>room:{roomId}</c> — a configured public room.</summary>
        Room = 1,

        /// <summary><c>dm:{lowPlayerId}:{highPlayerId}</c> — friends only.</summary>
        Direct = 2,
    }

    /// <summary>One persisted chat message as delivered to clients.</summary>
    [MessagePackObject]
    public sealed class ChatMessageDto
    {
        [Key(0)]
        public string MessageId { get; set; } = string.Empty;

        [Key(1)]
        public string ChannelId { get; set; } = string.Empty;

        [Key(2)]
        public ChatChannelKind ChannelKind { get; set; }

        /// <summary>Monotonic per-channel sequence. Gaps tell the client to backfill.</summary>
        [Key(3)]
        public long Sequence { get; set; }

        [Key(4)]
        public string SenderId { get; set; } = string.Empty;

        [Key(5)]
        public string SenderDisplayName { get; set; } = string.Empty;

        /// <summary>Final, filtered text. Never contains markup.</summary>
        [Key(6)]
        public string Content { get; set; } = string.Empty;

        [Key(7)]
        public long ServerTimeUnixMs { get; set; }

        /// <summary>True when the caller is the sender.</summary>
        [Key(8)]
        public bool IsMine { get; set; }
    }

    [MessagePackObject]
    public sealed class SendMessageRequest
    {
        [Key(0)]
        public string ChannelId { get; set; } = string.Empty;

        /// <summary>Client-generated GUID. Replaying it returns the original result.</summary>
        [Key(1)]
        public string ClientMessageId { get; set; } = string.Empty;

        [Key(2)]
        public string Content { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class SendMessageResultDto
    {
        [Key(0)]
        public ChatMessageDto Message { get; set; } = new ChatMessageDto();

        /// <summary>True when the same <c>ClientMessageId</c> had already been accepted.</summary>
        [Key(1)]
        public bool WasDuplicate { get; set; }

        /// <summary>True when the content filter masked part of the text.</summary>
        [Key(2)]
        public bool WasMasked { get; set; }
    }

    [MessagePackObject]
    public sealed class GetMessagesRequest
    {
        [Key(0)]
        public string ChannelId { get; set; } = string.Empty;

        /// <summary>Return messages with a sequence strictly greater than this value.</summary>
        [Key(1)]
        public long AfterSequence { get; set; }

        [Key(2)]
        public int Limit { get; set; } = 50;
    }

    [MessagePackObject]
    public sealed class GetMessagesResultDto
    {
        [Key(0)]
        public ChatMessageDto[] Messages { get; set; } = Array.Empty<ChatMessageDto>();

        [Key(1)]
        public bool HasMore { get; set; }
    }

    [MessagePackObject]
    public sealed class JoinChannelRequest
    {
        [Key(0)]
        public string ChannelId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class LeaveChannelRequest
    {
        [Key(0)]
        public string ChannelId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class ChannelMemberDto
    {
        [Key(0)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(1)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(2)]
        public int Rating { get; set; }

        [Key(3)]
        public bool IsOnline { get; set; }
    }

    [MessagePackObject]
    public sealed class ChannelMembersDto
    {
        [Key(0)]
        public string ChannelId { get; set; } = string.Empty;

        [Key(1)]
        public ChannelMemberDto[] Members { get; set; } = Array.Empty<ChannelMemberDto>();
    }

    /// <summary>Response to <c>IChatHub.HelloAsync</c>. Drives the client's badge counters.</summary>
    [MessagePackObject]
    public sealed class HelloResultDto
    {
        [Key(0)]
        public int PendingMessageCount { get; set; }

        [Key(1)]
        public int PendingFriendRequestCount { get; set; }

        [Key(2)]
        public int ServerProtocolVersion { get; set; }

        [Key(3)]
        public long ServerTimeUnixMs { get; set; }

        /// <summary>True when the caller must accept the user-content terms before chatting.</summary>
        [Key(4)]
        public bool RequiresTermsAcceptance { get; set; }

        /// <summary>Terms version the client must accept, or 0 when none is required.</summary>
        [Key(5)]
        public int RequiredTermsVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class GetPendingMessagesRequest
    {
        [Key(0)]
        public int Limit { get; set; } = 50;
    }

    [MessagePackObject]
    public sealed class PendingMessagesResultDto
    {
        [Key(0)]
        public ChatMessageDto[] Messages { get; set; } = Array.Empty<ChatMessageDto>();

        /// <summary>True when older pending messages were dropped because the cap was hit.</summary>
        [Key(1)]
        public bool Truncated { get; set; }
    }

    /// <summary>A configured public room, as advertised to clients.</summary>
    [MessagePackObject]
    public sealed class ChatRoomDto
    {
        [Key(0)]
        public string RoomId { get; set; } = string.Empty;

        [Key(1)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(2)]
        public string Language { get; set; } = string.Empty;

        [Key(3)]
        public int MaxMembers { get; set; }

        [Key(4)]
        public int MemberCount { get; set; }
    }

    [MessagePackObject]
    public sealed class ChatRoomsDto
    {
        [Key(0)]
        public ChatRoomDto[] Rooms { get; set; } = Array.Empty<ChatRoomDto>();
    }
}
