using System;
using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>Which ranking a leaderboard row belongs to. The numeric values are part of the wire contract.</summary>
    public enum LeaderboardScope : byte
    {
        Global = 0,
        Season = 1,
    }

    [MessagePackObject]
    public sealed class LeaderboardEntryDto
    {
        [Key(0)]
        public int Rank { get; set; }

        [Key(1)]
        public string PlayerId { get; set; } = string.Empty;

        [Key(2)]
        public string DisplayName { get; set; } = string.Empty;

        [Key(3)]
        public int Rating { get; set; }

        [Key(4)]
        public int GamesPlayed { get; set; }

        /// <summary>Derived league tier, see <c>Backgammon.Rules.Social.LeagueTier</c>.</summary>
        [Key(5)]
        public byte LeagueTier { get; set; }
    }

    [MessagePackObject]
    public sealed class LeaderboardRequest
    {
        [Key(0)]
        public LeaderboardScope Scope { get; set; }

        [Key(1)]
        public int Limit { get; set; } = 100;
    }

    [MessagePackObject]
    public sealed class LeaderboardDto
    {
        [Key(0)]
        public LeaderboardScope Scope { get; set; }

        [Key(1)]
        public string? SeasonId { get; set; }

        [Key(2)]
        public LeaderboardEntryDto[] Entries { get; set; } = Array.Empty<LeaderboardEntryDto>();

        /// <summary>The caller's own row, even when it is outside the returned page.</summary>
        [Key(3)]
        public LeaderboardEntryDto? Me { get; set; }

        /// <summary>When the snapshot backing this response was generated.</summary>
        [Key(4)]
        public long GeneratedAtUnixMs { get; set; }
    }

    [MessagePackObject]
    public sealed class SeasonInfoDto
    {
        [Key(0)]
        public string SeasonId { get; set; } = string.Empty;

        [Key(1)]
        public string Name { get; set; } = string.Empty;

        [Key(2)]
        public long StartsAtUnixMs { get; set; }

        [Key(3)]
        public long EndsAtUnixMs { get; set; }

        [Key(4)]
        public bool IsActive { get; set; }
    }
}
