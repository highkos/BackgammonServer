using System;
using System.Collections.Generic;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// <see cref="IGameRules"/> implemented on top of the real TavlaAI backgammon engine
    /// (<c>Backgammon.Core</c>). No rule is re-implemented here: every decision is delegated
    /// to <see cref="BackgammonEngine"/> and <see cref="LegalMoveGenerator"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The adapter is stateless and thread-safe. Each call builds a private
    /// <see cref="BackgammonState"/> from the wire board, so the input DTO is never mutated
    /// and two concurrent calls cannot interfere. The engine's own scratch buffers are
    /// <c>[ThreadStatic]</c>, which keeps concurrent move generation safe.
    /// </para>
    /// <para>
    /// <b>Turn semantics.</b> <see cref="ApplyTurn"/> validates each sub-move against the
    /// position it produces, but it does <b>not</b> require the turn to be maximal: a player
    /// who can only use one of two dice submits one move, and an empty array is a pass. The
    /// "must play the maximum number of moves" and "must play the higher die" obligations are
    /// enforced by <see cref="GetLegalMoves"/>, which is what the bot and the client hints
    /// consume.
    /// </para>
    /// </remarks>
    public sealed class TavlaAiGameRules : IGameRules
    {
        /// <summary>Stable identifier of this rule set.</summary>
        public const string RuleSetName = "tavlaai-v1";

        /// <summary>
        /// Upper bound on the first steps a single source point can produce. A point can be
        /// played with at most four dice, and each die yields at most one destination.
        /// </summary>
        private const int MaxStepsPerPoint = 8;

        /// <inheritdoc />
        public string Name => RuleSetName;

        /// <inheritdoc />
        public BoardStateDto CreateInitialBoard()
        {
            // BackgammonState's constructor calls Reset(), which lays out the standard
            // opening position.
            return TavlaAiBoardMapper.ToDto(new BackgammonState());
        }

        /// <inheritdoc />
        public IReadOnlyList<MoveDto> GetLegalMoves(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> remainingDice)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (remainingDice == null)
            {
                throw new ArgumentNullException(nameof(remainingDice));
            }

            if (player == CheckerColor.None)
            {
                return Array.Empty<MoveDto>();
            }

            var state = TavlaAiBoardMapper.FromDto(board, player);
            TavlaAiBoardMapper.SetRemainingDice(state, remainingDice);
            return GetLegalMovesCore(state);
        }

        /// <inheritdoc />
        public TurnApplicationResult ApplyTurn(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IReadOnlyList<MoveDto> moves)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (dice == null)
            {
                throw new ArgumentNullException(nameof(dice));
            }

            if (moves == null)
            {
                throw new ArgumentNullException(nameof(moves));
            }

            if (player == CheckerColor.None)
            {
                return TurnApplicationResult.Failure(ErrorCode.InvalidRequest, "player is None", board);
            }

            var state = TavlaAiBoardMapper.FromDto(board, player);
            TavlaAiBoardMapper.SetRemainingDice(state, dice);

            foreach (var move in moves)
            {
                if (move == null)
                {
                    return TurnApplicationResult.Failure(ErrorCode.InvalidRequest, "null move", board);
                }

                if (move.Die < 1 || move.Die > 6)
                {
                    return TurnApplicationResult.Failure(
                        ErrorCode.IllegalMove,
                        "die " + move.Die + " is out of range",
                        board);
                }

                if (!IsLegalStep(state, move))
                {
                    return TurnApplicationResult.Failure(
                        ErrorCode.IllegalMove,
                        "illegal move " + move,
                        board);
                }

                try
                {
                    BackgammonEngine.ApplyStep(state, TavlaAiBoardMapper.ToStep(state, move));
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
                {
                    return TurnApplicationResult.Failure(ErrorCode.IllegalMove, ex.Message, board);
                }
            }

            return TurnApplicationResult.Success(
                TavlaAiBoardMapper.ToDto(state),
                TavlaAiBoardMapper.RemainingDiceOf(state));
        }

        /// <inheritdoc />
        public MatchOutcome? EvaluateOutcome(BoardStateDto board)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            var state = TavlaAiBoardMapper.FromDto(board, CheckerColor.White);
            if (!BackgammonEngine.IsGameOver(state, out var result))
            {
                return null;
            }

            return new MatchOutcome(
                result.Winner == 1 ? CheckerColor.White : CheckerColor.Black,
                result.Points);
        }

        /// <summary>
        /// Enumerates the legal first steps of the position held in <paramref name="state"/>.
        /// </summary>
        /// <remarks>
        /// <see cref="LegalMoveGenerator.GenerateFirstSteps"/> is the engine's own input-layer
        /// API: it applies the "play the maximum number of moves" and "play the higher die"
        /// obligations, so the result is exactly the set of moves a player is allowed to make
        /// next. It is called once per source point because it takes a single origin.
        /// </remarks>
        internal static IReadOnlyList<MoveDto> GetLegalMovesCore(BackgammonState state)
        {
            if (state.remainingCount == 0)
            {
                return Array.Empty<MoveDto>();
            }

            var maxLengthMoves = new MoveList();
            LegalMoveGenerator.GenerateAllLegalMoves(state, maxLengthMoves);
            if (maxLengthMoves.Count == 0)
            {
                return Array.Empty<MoveDto>();
            }

            var buffer = new MoveStep[MaxStepsPerPoint];
            var moves = new List<MoveDto>();
            var seen = new HashSet<long>();

            var bar = BackgammonEngine.BarIndex(state.turn);
            if (state.board[bar] * state.turn > 0)
            {
                Collect(state, maxLengthMoves, bar, buffer, moves, seen);
            }

            for (var point = 1; point <= 24; point++)
            {
                if (state.board[point] * state.turn > 0)
                {
                    Collect(state, maxLengthMoves, point, buffer, moves, seen);
                }
            }

            return moves;
        }

        private static void Collect(
            BackgammonState state,
            MoveList maxLengthMoves,
            int fromPoint,
            MoveStep[] buffer,
            List<MoveDto> moves,
            HashSet<long> seen)
        {
            var count = LegalMoveGenerator.GenerateFirstSteps(state, maxLengthMoves, fromPoint, buffer);
            for (var i = 0; i < count; i++)
            {
                var step = buffer[i];
                var key = ((long)step.From << 16) | ((long)step.To << 8) | step.Die;
                if (!seen.Add(key))
                {
                    continue;
                }

                moves.Add(TavlaAiBoardMapper.ToDto(step));
            }
        }

        private static bool IsLegalStep(BackgammonState state, MoveDto move)
        {
            var legal = GetLegalMovesCore(state);
            for (var i = 0; i < legal.Count; i++)
            {
                var candidate = legal[i];
                if (candidate.From == move.From && candidate.To == move.To && candidate.Die == move.Die)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
