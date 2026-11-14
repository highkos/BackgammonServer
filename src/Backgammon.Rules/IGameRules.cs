using System.Collections.Generic;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;

namespace Backgammon.Rules
{
    /// <summary>
    /// The single, authoritative backgammon rule contract. Implemented once in this
    /// assembly and consumed directly by the server (project reference) and by the
    /// Unity client. It is never translated to another language and never duplicated.
    /// </summary>
    /// <remarks>
    /// Implementations must be:
    /// <list type="bullet">
    /// <item>pure — no I/O, no clock, no randomness, no static mutable state;</item>
    /// <item>deterministic — the same inputs always produce the same outputs;</item>
    /// <item>free of any UnityEngine, ASP.NET Core or MagicOnion dependency.</item>
    /// </list>
    /// </remarks>
    public interface IGameRules
    {
        /// <summary>Stable identifier of the rule set, e.g. <c>placeholder-v1</c>.</summary>
        string Name { get; }

        /// <summary>Creates the starting board for a new game.</summary>
        BoardStateDto CreateInitialBoard();

        /// <summary>
        /// Enumerates every single-die move that is legal for <paramref name="player"/>
        /// given the dice still available. Used by the bot and by client-side hints.
        /// </summary>
        IReadOnlyList<MoveDto> GetLegalMoves(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> remainingDice);

        /// <summary>
        /// Validates and applies a complete turn (all sub-moves for the rolled dice).
        /// The input board is never mutated; a new board is returned on success.
        /// </summary>
        TurnApplicationResult ApplyTurn(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IReadOnlyList<MoveDto> moves);

        /// <summary>
        /// Returns the outcome when the game is over, otherwise <c>null</c>.
        /// </summary>
        MatchOutcome? EvaluateOutcome(BoardStateDto board);
    }

    /// <summary>Result of <see cref="IGameRules.ApplyTurn"/>.</summary>
    public sealed class TurnApplicationResult
    {
        private TurnApplicationResult()
        {
        }

        public bool IsValid { get; private set; }

        /// <summary>Set when <see cref="IsValid"/> is false.</summary>
        public ErrorCode ErrorCode { get; private set; }

        /// <summary>Set when <see cref="IsValid"/> is false. Safe to log, not to show raw.</summary>
        public string? ErrorDetail { get; private set; }

        /// <summary>Board after the turn. Never null; equals the input board on failure.</summary>
        public BoardStateDto Board { get; private set; } = new BoardStateDto();

        /// <summary>Dice left unused after the turn.</summary>
        public IReadOnlyList<byte> RemainingDice { get; private set; } = System.Array.Empty<byte>();

        public static TurnApplicationResult Success(BoardStateDto board, IReadOnlyList<byte> remainingDice)
        {
            return new TurnApplicationResult
            {
                IsValid = true,
                Board = board,
                RemainingDice = remainingDice,
            };
        }

        public static TurnApplicationResult Failure(ErrorCode code, string detail, BoardStateDto board)
        {
            return new TurnApplicationResult
            {
                IsValid = false,
                ErrorCode = code,
                ErrorDetail = detail,
                Board = board,
            };
        }
    }

    /// <summary>Outcome of a finished game.</summary>
    public sealed class MatchOutcome
    {
        public MatchOutcome(CheckerColor winner, int points)
        {
            Winner = winner;
            Points = points;
        }

        public CheckerColor Winner { get; }

        /// <summary>Points awarded: 1 = single, 2 = gammon, 3 = backgammon.</summary>
        public int Points { get; }
    }
}
