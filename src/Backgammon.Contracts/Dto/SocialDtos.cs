using System;
using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>Lifecycle of a friendship row. The numeric values are part of the wire contract.</summary>
    public enum FriendshipStatus : byte
    {
        Pending = 0,
        Accepted = 1,
        Declined = 2,
        Removed = 3,
        Blocked = 4,
    }

    /// <summary>Which way a friend request points, from the caller's point of view.</summary>
    public enum FriendRequestDirection : byte
    {
        Incoming = 0,
        Outgoing = 1,
    }

    [MessagePackObject]
    public sealed class FriendRequestDto
    {
        [Key(0)]
        public string FriendshipId { get; set; } = string.Empty;

        /// <summary>The other player (requester for incoming, addressee for outgoing).</summary>
        [Key(1)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(2)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(3)]
        public int Rating { get; set; }

        [Key(4)]
        public FriendRequestDirection Direction { get; set; }

        [Key(5)]
        public FriendshipStatus Status { get; set; }

        [Key(6)]
        public long CreatedAtUnixMs { get; set; }

        [Key(7)]
        public bool IsOnline { get; set; }
    }

    [MessagePackObject]
    public sealed class FriendListDto
    {
        [Key(0)]
        public FriendRequestDto[] Friends { get; set; } = Array.Empty<FriendRequestDto>();

        [Key(1)]
        public FriendRequestDto[] PendingIncoming { get; set; } = Array.Empty<FriendRequestDto>();

        [Key(2)]
        public FriendRequestDto[] PendingOutgoing { get; set; } = Array.Empty<FriendRequestDto>();
    }

    [MessagePackObject]
    public sealed class SendFriendRequest
    {
        [Key(0)]
        public string TargetPlayerId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class RespondFriendRequest
    {
        [Key(0)]
        public string FriendshipId { get; set; } = string.Empty;

        [Key(1)]
        public bool Accept { get; set; }
    }

    [MessagePackObject]
    public sealed class RemoveFriendRequest
    {
        [Key(0)]
        public string TargetPlayerId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class PresenceChangedDto
    {
        [Key(0)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(1)]
        public bool IsOnline { get; set; }
    }

    [MessagePackObject]
    public sealed class BlockPlayerRequest
    {
        [Key(0)]
        public string TargetPlayerId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class BlockedPlayerDto
    {
        [Key(0)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(1)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(2)]
        public long BlockedAtUnixMs { get; set; }
    }

    [MessagePackObject]
    public sealed class BlockedPlayersDto
    {
        [Key(0)]
        public BlockedPlayerDto[] Players { get; set; } = Array.Empty<BlockedPlayerDto>();
    }

    /// <summary>What a report points at. The numeric values are part of the wire contract.</summary>
    public enum ReportTargetType : byte
    {
        Message = 0,
        Player = 1,
        Match = 2,
    }

    /// <summary>Why a report was filed. The numeric values are part of the wire contract.</summary>
    public enum ReportReason : byte
    {
        Spam = 0,
        Harassment = 1,
        HateSpeech = 2,
        SexualContent = 3,
        Violence = 4,
        Cheating = 5,
        Impersonation = 6,
        Other = 7,
    }

    /// <summary>Moderation state of a report. The numeric values are part of the wire contract.</summary>
    public enum ReportStatus : byte
    {
        Open = 0,
        Reviewing = 1,
        Actioned = 2,
        Dismissed = 3,
    }

    [MessagePackObject]
    public sealed class SubmitReportRequest
    {
        [Key(0)]
        public ReportTargetType TargetType { get; set; }

        [Key(1)]
        public string TargetId { get; set; } = string.Empty;

        [Key(2)]
        public ReportReason Reason { get; set; }

        /// <summary>Optional free-text note, at most 500 characters.</summary>
        [Key(3)]
        public string? Note { get; set; }
    }

    [MessagePackObject]
    public sealed class ReportResultDto
    {
        [Key(0)]
        public string ReportId { get; set; } = string.Empty;

        [Key(1)]
        public ReportStatus Status { get; set; }
    }

    [MessagePackObject]
    public sealed class AcceptTermsRequest
    {
        [Key(0)]
        public int TermsVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class AcceptTermsResultDto
    {
        [Key(0)]
        public int TermsAcceptedVersion { get; set; }

        [Key(1)]
        public long TermsAcceptedAtUnixMs { get; set; }
    }

    [MessagePackObject]
    public sealed class SetPresenceVisibilityRequest
    {
        /// <summary>When true, friends do not see this player's online state.</summary>
        [Key(0)]
        public bool HidePresence { get; set; }
    }

    /// <summary>A player summary used by friend search and profile lookups.</summary>
    [MessagePackObject]
    public sealed class PlayerSummaryDto
    {
        [Key(0)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(1)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(2)]
        public int Rating { get; set; }

        [Key(3)]
        public bool IsOnline { get; set; }

        [Key(4)]
        public bool IsBot { get; set; }
    }
}
