using MessagePack;

namespace Backgammon.Contracts.Dto
{
    public enum MatchmakingStatus : byte
    {
        /// <summary>Queued, no opponent yet.</summary>
        Searching = 0,
        /// <summary>An opponent was found; a match has been created.</summary>
        Matched = 1,
        /// <summary>The player left the queue.</summary>
        Cancelled = 2,
        /// <summary>The queue timed out and the player was paired with a bot.</summary>
        MatchedWithBot = 3,
    }

    /// <summary>Snapshot of the caller's matchmaking ticket.</summary>
    [MessagePackObject]
    public sealed class MatchmakingTicketDto
    {
        [Key(0)]
        public string TicketId { get; set; } = string.Empty;

        [Key(1)]
        public MatchmakingStatus Status { get; set; }

        /// <summary>How long the player has been waiting, in ms.</summary>
        [Key(2)]
        public long WaitedMs { get; set; }

        /// <summary>Current rating window the server is searching in.</summary>
        [Key(3)]
        public int RatingWindow { get; set; }

        /// <summary>Set when <see cref="Status"/> is a matched state.</summary>
        [Key(4)]
        public string? MatchId { get; set; }

        /// <summary>Set when <see cref="Status"/> is a matched state.</summary>
        [Key(5)]
        public PlayerDto? Opponent { get; set; }
    }

    [MessagePackObject]
    public sealed class EnqueueRequest
    {
        [Key(0)]
        public int ProtocolVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class CancelMatchmakingRequest
    {
        [Key(0)]
        public string TicketId { get; set; } = string.Empty;
    }
}
