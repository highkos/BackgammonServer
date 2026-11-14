using MessagePack;

namespace Backgammon.Contracts.Dto
{
    public enum MatchPhase : byte
    {
        /// <summary>Created, waiting for the second seat to be filled.</summary>
        WaitingForOpponent = 0,

        /// <summary>Both seats filled, play in progress.</summary>
        Playing = 1,

        /// <summary>Someone won the match.</summary>
        Finished = 2,

        /// <summary>Match was cancelled (server restart policy, both left, ...).</summary>
        Aborted = 3,
    }

    /// <summary>Why a match ended.</summary>
    public enum MatchEndReason : byte
    {
        None = 0,
        /// <summary>A player bore off all fifteen checkers.</summary>
        CheckersBorneOff = 1,
        /// <summary>A player's total time pool ran out.</summary>
        TimePoolExhausted = 2,
        /// <summary>A player did not return within the disconnect grace period.</summary>
        DisconnectForfeit = 3,
        /// <summary>A player resigned.</summary>
        Resignation = 4,
        /// <summary>The server aborted the match (restart policy).</summary>
        ServerAborted = 5,
        /// <summary>A player let the turn timer expire too many times.</summary>
        TurnTimeout = 6,
    }

    /// <summary>
    /// Authoritative match state. Every field is produced by the server; the client
    /// only ever echoes <see cref="StateVersion"/> back.
    /// </summary>
    [MessagePackObject]
    public sealed class MatchStateDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>Monotonically increasing. Incremented on every accepted mutation.</summary>
        [Key(1)]
        public int StateVersion { get; set; }

        [Key(2)]
        public MatchPhase Phase { get; set; }

        [Key(3)]
        public BoardStateDto Board { get; set; } = new BoardStateDto();

        /// <summary>Whose turn it is. <see cref="CheckerColor.None"/> when not playing.</summary>
        [Key(4)]
        public CheckerColor Turn { get; set; }

        [Key(5)]
        public DiceRollDto? Dice { get; set; }

        /// <summary>Match score in points, index 0 = white, index 1 = black.</summary>
        [Key(6)]
        public int[] Score { get; set; } = new int[2];

        /// <summary>Points needed to win the match.</summary>
        [Key(7)]
        public int TargetPoints { get; set; }

        [Key(8)]
        public CheckerColor Winner { get; set; }

        [Key(9)]
        public MatchEndReason EndReason { get; set; }

        /// <summary>Server clock (UTC ms) at which the current turn times out. 0 when paused.</summary>
        [Key(10)]
        public long TurnDeadlineUnixMs { get; set; }

        /// <summary>Remaining total time pool in ms, index 0 = white, index 1 = black.</summary>
        [Key(11)]
        public long[] TimeRemainingMs { get; set; } = new long[2];

        /// <summary>Last <c>ClientSeq</c> accepted from white. Used for idempotency.</summary>
        [Key(12)]
        public long LastClientSeqWhite { get; set; }

        /// <summary>Last <c>ClientSeq</c> accepted from black. Used for idempotency.</summary>
        [Key(13)]
        public long LastClientSeqBlack { get; set; }

        /// <summary>True while the opponent is disconnected and the grace timer is running.</summary>
        [Key(14)]
        public bool IsPaused { get; set; }

        /// <summary>Server clock (UTC ms) when the snapshot was produced.</summary>
        [Key(15)]
        public long ServerTimeUnixMs { get; set; }
    }

    /// <summary>
    /// Full state plus both seats. Sent on join, on reconnect and whenever the client
    /// is out of sync. This is the only way a client is allowed to (re)build its view.
    /// </summary>
    [MessagePackObject]
    public sealed class MatchSnapshotDto
    {
        [Key(0)]
        public MatchStateDto State { get; set; } = new MatchStateDto();

        [Key(1)]
        public PlayerDto White { get; set; } = new PlayerDto();

        [Key(2)]
        public PlayerDto Black { get; set; } = new PlayerDto();

        /// <summary>True when the receiving player is seated as white.</summary>
        [Key(3)]
        public bool YouAreWhite { get; set; }

        /// <summary>True when the receiving player is a spectator.</summary>
        [Key(4)]
        public bool IsSpectator { get; set; }
    }

    /// <summary>
    /// One atomic turn: all sub-moves for the rolled dice, submitted together.
    /// </summary>
    [MessagePackObject]
    public sealed class TurnSubmissionDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>Client-assigned, strictly increasing per player. Replays are ignored.</summary>
        [Key(1)]
        public long ClientSeq { get; set; }

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based this turn on.</summary>
        [Key(2)]
        public int ExpectedStateVersion { get; set; }

        [Key(3)]
        public MoveDto[] Moves { get; set; } = System.Array.Empty<MoveDto>();
    }

    /// <summary>Outcome of an accepted turn.</summary>
    [MessagePackObject]
    public sealed class TurnResultDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public long ClientSeq { get; set; }

        /// <summary>State version produced by this turn.</summary>
        [Key(2)]
        public int StateVersion { get; set; }

        /// <summary>True when this was a replay of an already-applied <c>ClientSeq</c>.</summary>
        [Key(3)]
        public bool WasDuplicate { get; set; }

        [Key(4)]
        public MatchStateDto State { get; set; } = new MatchStateDto();
    }

    public enum MatchEventKind : byte
    {
        MatchStarted = 0,
        TurnStarted = 1,
        TurnApplied = 2,
        TurnTimedOut = 3,
        PlayerDisconnected = 4,
        PlayerReconnected = 5,
        PlayerForfeited = 6,
        MatchFinished = 7,
        MatchAborted = 8,
        QuickChat = 9,
        StateResync = 10,
    }

    /// <summary>
    /// Broadcast event. <see cref="State"/> is present for events that change state;
    /// clients must treat it as authoritative and replace their local copy.
    /// </summary>
    [MessagePackObject]
    public sealed class MatchEventDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public MatchEventKind Kind { get; set; }

        [Key(2)]
        public int StateVersion { get; set; }

        /// <summary>Player the event is about, when applicable.</summary>
        [Key(3)]
        public string? PlayerId { get; set; }

        [Key(4)]
        public MatchStateDto? State { get; set; }

        /// <summary>Free-form, non-localised detail for logging/diagnostics. Never shown raw to users.</summary>
        [Key(5)]
        public string? Detail { get; set; }

        [Key(6)]
        public long ServerTimeUnixMs { get; set; }
    }
}
