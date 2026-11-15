using System;
using MessagePack;

namespace Backgammon.Contracts.Dto
{
    [MessagePackObject]
    public sealed class SpectatorJoinRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class SpectatorJoinResultDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public int SpectatorCount { get; set; }

        /// <summary>How far behind live the spectator stream is, in milliseconds.</summary>
        [Key(2)]
        public int DelayMs { get; set; }

        [Key(3)]
        public SpectatorSnapshotDto Snapshot { get; set; } = new SpectatorSnapshotDto();
    }

    /// <summary>
    /// A spectator's view of a match. Deliberately narrower than
    /// <see cref="MatchSnapshotDto"/>: no client sequences, no disconnect timers, no chat.
    /// </summary>
    [MessagePackObject]
    public sealed class SpectatorSnapshotDto
    {
        [Key(0)]
        public MatchStateDto State { get; set; } = new MatchStateDto();

        [Key(1)]
        public PlayerDto White { get; set; } = new PlayerDto();

        [Key(2)]
        public PlayerDto Black { get; set; } = new PlayerDto();

        [Key(3)]
        public int DelayMs { get; set; }

        [Key(4)]
        public int SpectatorCount { get; set; }
    }

    [MessagePackObject]
    public sealed class SpectatorEventDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public MatchEventKind Kind { get; set; }

        [Key(2)]
        public int StateVersion { get; set; }

        [Key(3)]
        public MatchStateDto? State { get; set; }

        /// <summary>Server time at which this event became visible to spectators.</summary>
        [Key(4)]
        public long EmitAtUnixMs { get; set; }
    }

    [MessagePackObject]
    public sealed class SpectatorMatchEndedDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public CheckerColor Winner { get; set; }

        [Key(2)]
        public MatchEndReason EndReason { get; set; }

        [Key(3)]
        public int[] Score { get; set; } = Array.Empty<int>();
    }

    [MessagePackObject]
    public sealed class LeaveSpectatorRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;
    }

    [MessagePackObject]
    public sealed class ListLiveMatchesRequest
    {
        [Key(0)]
        public int Limit { get; set; } = 20;
    }

    [MessagePackObject]
    public sealed class LiveMatchDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public string WhiteName { get; set; } = string.Empty;

        [Key(2)]
        public string BlackName { get; set; } = string.Empty;

        [Key(3)]
        public int WhiteRating { get; set; }

        [Key(4)]
        public int BlackRating { get; set; }

        [Key(5)]
        public int[] Score { get; set; } = Array.Empty<int>();

        [Key(6)]
        public int SpectatorCount { get; set; }

        [Key(7)]
        public long StartedAtUnixMs { get; set; }
    }

    [MessagePackObject]
    public sealed class LiveMatchesDto
    {
        [Key(0)]
        public LiveMatchDto[] Matches { get; set; } = Array.Empty<LiveMatchDto>();
    }
}
