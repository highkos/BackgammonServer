using MessagePack;

namespace Backgammon.Contracts.Dto
{
    [MessagePackObject]
    public sealed class JoinMatchRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>
        /// Last <see cref="MatchStateDto.StateVersion"/> the client has. When it is
        /// behind, the server answers with a full snapshot instead of a delta.
        /// </summary>
        [Key(1)]
        public int KnownStateVersion { get; set; }
    }

    [MessagePackObject]
    public sealed class RequestSnapshotRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class LeaveMatchRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;
    }

    /// <summary>
    /// Answer to "which match am I in?". Used by the client's reconnect sequence to
    /// find the match it must rejoin after a dropped connection.
    /// </summary>
    [MessagePackObject]
    public sealed class ActiveMatchDto
    {
        [Key(0)]
        public bool HasActiveMatch { get; set; }

        [Key(1)]
        public string? MatchId { get; set; }

        [Key(2)]
        public int StateVersion { get; set; }

        [Key(3)]
        public MatchPhase Phase { get; set; }

        /// <summary>Server clock (UTC ms) when the answer was produced.</summary>
        [Key(4)]
        public long ServerTimeUnixMs { get; set; }
    }
}
