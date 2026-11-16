using System;
using System.Collections.Generic;
using Backgammon.Contracts.Dto;
using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// Translates between the wire board (<see cref="BoardStateDto"/>) and the TavlaAI
    /// engine position (<see cref="BackgammonState"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Coordinate systems.</b> The two sides number the board differently, and the
    /// difference is a mirror, not a shift:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="BoardStateDto"/> uses indices <c>0..23</c>. White's home board is
    /// <c>0..5</c> and white moves towards <b>decreasing</b> indices; black's home board
    /// is <c>18..23</c> and black moves towards <b>increasing</b> indices. The bar and
    /// bear-off are sentinels (<see cref="BoardStateDto.FromBar"/>,
    /// <see cref="BoardStateDto.ToBorneOff"/>) plus the dedicated counters.
    /// </description></item>
    /// <item><description>
    /// <see cref="BackgammonState"/> uses points <c>1..24</c>. White's home board is
    /// <c>19..24</c> and white moves towards <b>increasing</b> points; black's home board
    /// is <c>1..6</c>. The bar is slot <c>0</c> (white) / <c>25</c> (black) and bear-off
    /// targets are <c>25</c> (white) / <c>0</c> (black).
    /// </description></item>
    /// </list>
    /// <para>
    /// The mapping is therefore <c>dtoIndex = 24 - tavlaPoint</c>. It preserves the
    /// semantics the DTO promises: white's home stays at the low indices and white keeps
    /// moving towards them.
    /// </para>
    /// <para>
    /// <b>Sign convention.</b> The engine stores a signed count per point (positive =
    /// white, negative = black); the DTO stores an owner plus a non-negative count.
    /// </para>
    /// </remarks>
    public static class TavlaAiBoardMapper
    {
        /// <summary>Number of playable points on both sides.</summary>
        public const int PointCount = BoardStateDto.PointCount;

        /// <summary>Engine slot holding white's checkers on the bar.</summary>
        public const int WhiteBar = 0;

        /// <summary>Engine slot holding black's checkers on the bar.</summary>
        public const int BlackBar = 25;

        /// <summary>Engine bear-off target for white.</summary>
        public const int WhiteOff = 25;

        /// <summary>Engine bear-off target for black.</summary>
        public const int BlackOff = 0;

        /// <summary>Maps a DTO point index (<c>0..23</c>) to an engine point (<c>1..24</c>).</summary>
        public static int ToTavlaPoint(int dtoIndex)
        {
            return 24 - dtoIndex;
        }

        /// <summary>Maps an engine point (<c>1..24</c>) to a DTO point index (<c>0..23</c>).</summary>
        public static int ToDtoIndex(int tavlaPoint)
        {
            return 24 - tavlaPoint;
        }

        /// <summary>Builds an engine position from a wire board.</summary>
        /// <param name="board">The wire board. Never mutated.</param>
        /// <param name="player">The side to move; becomes <see cref="BackgammonState.turn"/>.</param>
        public static BackgammonState FromDto(BoardStateDto board, CheckerColor player)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (board.Points == null || board.Points.Length != PointCount)
            {
                throw new ArgumentException(
                    "A board must have exactly " + PointCount + " points.",
                    nameof(board));
            }

            var state = new BackgammonState();
            Array.Clear(state.board, 0, BackgammonState.BoardSize);

            for (var i = 0; i < PointCount; i++)
            {
                var point = board.Points[i];
                if (point == null || point.Count <= 0 || point.Owner == CheckerColor.None)
                {
                    continue;
                }

                var signed = point.Owner == CheckerColor.White ? point.Count : -point.Count;
                state.board[ToTavlaPoint(i)] = (sbyte)signed;
            }

            state.board[WhiteBar] = board.WhiteOnBar > 0 ? board.WhiteOnBar : (sbyte)0;
            state.board[BlackBar] = board.BlackOnBar > 0 ? (sbyte)-board.BlackOnBar : (sbyte)0;
            state.whiteBorneOff = (byte)(board.WhiteBorneOff > 0 ? board.WhiteBorneOff : 0);
            state.blackBorneOff = (byte)(board.BlackBorneOff > 0 ? board.BlackBorneOff : 0);
            state.turn = player == CheckerColor.Black ? (sbyte)-1 : (sbyte)1;
            state.phase = GamePhase.Moving;
            state.hash = BackgammonEngine.ComputeZobristHash(state);

            return state;
        }

        /// <summary>Builds a wire board from an engine position.</summary>
        public static BoardStateDto ToDto(BackgammonState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            var board = new BoardStateDto();

            for (var i = 0; i < PointCount; i++)
            {
                var value = state.board[ToTavlaPoint(i)];
                var point = board.Points[i];

                if (value > 0)
                {
                    point.Owner = CheckerColor.White;
                    point.Count = value;
                }
                else if (value < 0)
                {
                    point.Owner = CheckerColor.Black;
                    point.Count = (sbyte)-value;
                }
                else
                {
                    point.Owner = CheckerColor.None;
                    point.Count = 0;
                }
            }

            var whiteBar = state.board[WhiteBar];
            var blackBar = state.board[BlackBar];

            board.WhiteOnBar = whiteBar > 0 ? whiteBar : (sbyte)0;
            board.BlackOnBar = blackBar < 0 ? (sbyte)-blackBar : (sbyte)0;
            board.WhiteBorneOff = (sbyte)state.whiteBorneOff;
            board.BlackBorneOff = (sbyte)state.blackBorneOff;

            return board;
        }

        /// <summary>
        /// Loads the dice still available into the engine position, sorted ascending the way
        /// <see cref="BackgammonEngine.SetDice"/> leaves them. Unlike <c>SetDice</c> this
        /// accepts a partial list (one die left after a sub-move) and a doubles roll of four.
        /// </summary>
        public static void SetRemainingDice(BackgammonState state, IReadOnlyList<byte> dice)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (dice == null)
            {
                throw new ArgumentNullException(nameof(dice));
            }

            state.rolledDice[0] = 0;
            state.rolledDice[1] = 0;
            state.remainingDice[0] = 0;
            state.remainingDice[1] = 0;
            state.remainingDice[2] = 0;
            state.remainingDice[3] = 0;
            state.remainingCount = 0;

            var count = 0;
            for (var i = 0; i < dice.Count && count < state.remainingDice.Length; i++)
            {
                var die = dice[i];
                if (die < 1 || die > 6)
                {
                    continue;
                }

                state.remainingDice[count++] = die;
            }

            for (var i = 1; i < count; i++)
            {
                var value = state.remainingDice[i];
                var j = i - 1;
                while (j >= 0 && state.remainingDice[j] > value)
                {
                    state.remainingDice[j + 1] = state.remainingDice[j];
                    j--;
                }

                state.remainingDice[j + 1] = value;
            }

            state.remainingCount = (byte)count;

            if (count > 0)
            {
                state.rolledDice[0] = state.remainingDice[0];
                state.rolledDice[1] = count > 1 ? state.remainingDice[1] : state.remainingDice[0];
            }

            state.phase = GamePhase.Moving;
        }

        /// <summary>Copies the dice still available out of the engine position.</summary>
        public static byte[] RemainingDiceOf(BackgammonState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            var result = new byte[state.remainingCount];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = state.remainingDice[i];
            }

            return result;
        }

        /// <summary>
        /// Converts a wire move into an engine step, deriving the <c>Hit</c>, <c>BearOff</c>
        /// and <c>FromBar</c> flags from <paramref name="state"/>. The engine asserts that
        /// those flags agree with the position, so they are never taken from the wire.
        /// </summary>
        public static MoveStep ToStep(BackgammonState state, MoveDto move)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (move == null)
            {
                throw new ArgumentNullException(nameof(move));
            }

            var turn = state.turn;
            var flags = MoveFlags.None;
            int from;
            int to;

            if (move.From == BoardStateDto.FromBar)
            {
                from = BackgammonEngine.BarIndex(turn);
                flags |= MoveFlags.FromBar;
            }
            else
            {
                from = ToTavlaPoint(move.From);
            }

            if (move.To == BoardStateDto.ToBorneOff)
            {
                to = turn == 1 ? WhiteOff : BlackOff;
                flags |= MoveFlags.BearOff;
            }
            else
            {
                to = ToTavlaPoint(move.To);
                if (state.board[to] == -turn)
                {
                    flags |= MoveFlags.Hit;
                }
            }

            return new MoveStep((byte)from, (byte)to, move.Die, flags);
        }

        /// <summary>Converts an engine step into a wire move.</summary>
        public static MoveDto ToDto(in MoveStep step)
        {
            return new MoveDto
            {
                From = step.IsFromBar ? BoardStateDto.FromBar : (sbyte)ToDtoIndex(step.From),
                To = step.IsBearOff ? BoardStateDto.ToBorneOff : (sbyte)ToDtoIndex(step.To),
                Die = step.Die,
            };
        }
    }
}
