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
        /// <summary>The opponent declined a doubling cube offer.</summary>
        CubeDeclined = 7,
    }

    /// <summary>
    /// A doubling cube offer waiting for the opponent's answer. The cube value is not raised
    /// until the offer is accepted.
    /// </summary>
    [MessagePackObject]
    public sealed class CubeOfferDto
    {
        /// <summary>Side that offered the double (the side on turn).</summary>
        [Key(0)]
        public CheckerColor OfferedBy { get; set; }

        /// <summary>Cube value before the offer.</summary>
        [Key(1)]
        public int CurrentValue { get; set; }

        /// <summary>Cube value the game is played for if the offer is accepted.</summary>
        [Key(2)]
        public int OfferedValue { get; set; }

        /// <summary>Server clock (UTC ms) at which the offer is auto-accepted. 0 when paused.</summary>
        [Key(3)]
        public long DeadlineUnixMs { get; set; }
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

        /// <summary>Current doubling cube value: 1, 2, 4, ... 64. Resets to 1 each game.</summary>
        [Key(16)]
        public int CubeValue { get; set; } = 1;

        /// <summary>Cube owner. <see cref="CheckerColor.None"/> means the cube is centred.</summary>
        [Key(17)]
        public CheckerColor CubeOwner { get; set; }

        /// <summary>Pending double offer, or <c>null</c> when nobody offered.</summary>
        [Key(18)]
        public CubeOfferDto? CubeOffer { get; set; }

        /// <summary>
        /// True for the Crawford game (the first game after a side reaches target-1), where
        /// the doubling cube may not be used.
        /// </summary>
        [Key(19)]
        public bool IsCrawfordGame { get; set; }

        /// <summary>True once the Crawford game has been played; enables the post-Crawford phase.</summary>
        [Key(20)]
        public bool CrawfordPlayed { get; set; }

        /// <summary>How the match is won: points or best-of games.</summary>
        [Key(21)]
        public MatchLengthMode MatchMode { get; set; }

        /// <summary>Best-of game count when <see cref="MatchMode"/> is <see cref="MatchLengthMode.GameCount"/>.</summary>
        [Key(22)]
        public int GameCount { get; set; }

        /// <summary>Games won, index 0 = white, index 1 = black. Flow only.</summary>
        [Key(23)]
        public int[] GamesWon { get; set; } = new int[2];

        /// <summary>
        /// Games needed to win when <see cref="MatchMode"/> is <see cref="MatchLengthMode.GameCount"/>.
        /// <c>GameCount / 2 + 1</c>; 0 in points mode.
        /// </summary>
        [Key(24)]
        public int GamesToWin { get; set; }

        /// <summary>
        /// True when <see cref="AutoRoll"/> is off, so the server is waiting for
        /// <c>RollDiceAsync</c>. <see cref="Dice"/> is null while this is set.
        /// </summary>
        [Key(25)]
        public bool AwaitingRoll { get; set; }

        /// <summary>When true the server rolls for the side on turn.</summary>
        [Key(26)]
        public bool AutoRoll { get; set; } = true;

        /// <summary>When true the server plays a turn that has exactly one legal move.</summary>
        [Key(27)]
        public bool AutoPlayForcedMoves { get; set; }

        /// <summary>
        /// True once the side on turn has played at least one checker this turn. The cube may
        /// only be offered while this is false, so clients can drive the button from state.
        /// </summary>
        [Key(28)]
        public bool TurnMovesPlayed { get; set; }

        /// <summary>
        /// True once the dice for the current turn have been rolled (auto-roll or a manual
        /// roll). The cube may only be offered while this is false.
        /// </summary>
        [Key(29)]
        public bool HasRolled { get; set; }

        /// <summary>
        /// The tournament opening roll: each side rolls one die and the higher die starts and
        /// plays both dice. Non-null only between the two rolls of the opening.
        /// </summary>
        [Key(30)]
        public OpeningRollDto? OpeningRoll { get; set; }
    }

    /// <summary>
    /// Result of the tournament opening roll. The higher die belongs to <see cref="StartingSide"/>
    /// and both values become that side's first turn.
    /// </summary>
    [MessagePackObject]
    public sealed class OpeningRollDto
    {
        /// <summary>Die rolled for white.</summary>
        [Key(0)]
        public byte WhiteDie { get; set; }

        /// <summary>Die rolled for black.</summary>
        [Key(1)]
        public byte BlackDie { get; set; }

        /// <summary>Side that won the opening roll and therefore moves first.</summary>
        [Key(2)]
        public CheckerColor StartingSide { get; set; }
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

    /// <summary>Client request to change the roll mode of an already running match.</summary>
    [MessagePackObject]
    public sealed class SetAutoRollRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based the change on.</summary>
        [Key(1)]
        public int ExpectedStateVersion { get; set; }

        /// <summary>True to let the server roll at turn start, false to require a manual roll.</summary>
        [Key(2)]
        public bool AutoRoll { get; set; }
    }

    /// <summary>Client request to resign. The opponent wins the match immediately.</summary>
    [MessagePackObject]
    public sealed class ResignRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based the resign on.</summary>
        [Key(1)]
        public int ExpectedStateVersion { get; set; }
    }

    /// <summary>Client request to roll the dice when <see cref="MatchStateDto.AutoRoll"/> is off.</summary>
    [MessagePackObject]
    public sealed class RollDiceRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based the roll on.</summary>
        [Key(1)]
        public int ExpectedStateVersion { get; set; }
    }

    /// <summary>Client request to double the stakes. The side on turn may offer.</summary>
    [MessagePackObject]
    public sealed class CubeOfferRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based the offer on.</summary>
        [Key(1)]
        public int ExpectedStateVersion { get; set; }
    }

    /// <summary>Answer to a pending doubling cube offer.</summary>
    [MessagePackObject]
    public sealed class CubeResponseRequest
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        /// <summary>The <see cref="MatchStateDto.StateVersion"/> the client based the answer on.</summary>
        [Key(1)]
        public int ExpectedStateVersion { get; set; }

        /// <summary>True to take the cube, false to pass and lose the current stake.</summary>
        [Key(2)]
        public bool Accept { get; set; }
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
        CubeOffered = 11,
        CubeAccepted = 12,
        CubeDeclined = 13,
        AwaitingRoll = 14,

        /// <summary>The side on turn may still double before the dice are rolled.</summary>
        AwaitingCube = 15,

        /// <summary>Both players rolled for the opening; <c>State.OpeningRoll</c> says who starts.</summary>
        OpeningRolled = 16,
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
