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

        /// <summary>The preferences this ticket was queued with.</summary>
        [Key(6)]
        public MatchPreferencesDto? Preferences { get; set; }
    }

    [MessagePackObject]
    public sealed class EnqueueRequest
    {
        [Key(0)]
        public int ProtocolVersion { get; set; }

        /// <summary>Match length and automation choices. Omitted means the server defaults.</summary>
        [Key(1)]
        public MatchPreferencesDto? Preferences { get; set; }
    }

    /// <summary>Which side wins the match.</summary>
    public enum MatchLengthMode : byte
    {
        /// <summary>Classic: first side to reach <see cref="MatchStateDto.TargetPoints"/> points.</summary>
        Points = 0,

        /// <summary>Best-of: first side to win a majority of <see cref="MatchStateDto.GameCount"/> games.</summary>
        GameCount = 1,
    }

    /// <summary>
    /// Player-chosen match settings. Created by the client before queueing; the server clamps
    /// every value into the configured range, so an old or hostile client cannot opt out of
    /// limits.
    /// </summary>
    [MessagePackObject]
    public sealed class MatchPreferencesDto
    {
        /// <summary>Points or game count, see <see cref="Mode"/>.</summary>
        [Key(0)]
        public MatchLengthMode Mode { get; set; } = MatchLengthMode.Points;

        /// <summary>Points needed to win when <see cref="Mode"/> is <see cref="MatchLengthMode.Points"/>.</summary>
        [Key(1)]
        public int TargetPoints { get; set; } = 5;

        /// <summary>Total games when <see cref="Mode"/> is <see cref="MatchLengthMode.GameCount"/> (best-of).</summary>
        [Key(2)]
        public int GameCount { get; set; } = 3;

        /// <summary>
        /// When true the server rolls for the player at the start of the turn. When false the
        /// player must call <c>RollDiceAsync</c> themselves.
        /// </summary>
        [Key(3)]
        public bool AutoRoll { get; set; } = true;

        /// <summary>
        /// When true the server plays a turn that has exactly one legal move (including a
        /// forced bear-off) instead of waiting for the player.
        /// </summary>
        [Key(4)]
        public bool AutoPlayForcedMoves { get; set; }
    }

    [MessagePackObject]
    public sealed class CancelMatchmakingRequest
    {
        [Key(0)]
        public string TicketId { get; set; } = string.Empty;
    }
}
