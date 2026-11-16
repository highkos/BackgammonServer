using System;
using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// Dependency-free position scorer: pip count, blots, checkers on the bar and checkers
    /// borne off. It is not a strong backgammon evaluator, but it plays legal, sensible turns
    /// and needs no model file, so the server can run a real engine bot out of the box.
    /// </summary>
    /// <remarks>
    /// Replace it with the trained network by passing a different
    /// <see cref="ITavlaAiPositionScorer"/> to <see cref="TavlaAiBotBrain"/>; nothing else
    /// changes. The weights below are deliberately simple and documented so the behaviour is
    /// predictable in tests.
    /// </remarks>
    public sealed class HeuristicPositionScorer : ITavlaAiPositionScorer
    {
        /// <summary>Weight of one pip of race lead.</summary>
        public const double PipWeight = 10.0;

        /// <summary>Penalty for each of our own blots.</summary>
        public const double BlotPenalty = 6.0;

        /// <summary>Reward for each opponent blot (a future hitting chance).</summary>
        public const double OpponentBlotReward = 2.0;

        /// <summary>Reward for each of our own checkers already borne off.</summary>
        public const double BorneOffWeight = 30.0;

        /// <summary>Penalty for each of our own checkers stuck on the bar.</summary>
        public const double OnBarPenalty = 40.0;

        /// <summary>Flat bonus for reaching a terminal (won) position.</summary>
        public const double TerminalBonus = 1000.0;

        /// <summary>Extra bonus per point of the mars multiplier on a terminal position.</summary>
        public const double TerminalPointWeight = 100.0;

        /// <inheritdoc />
        public string Name => "heuristic-pip-v1";

        /// <inheritdoc />
        public double Score(AfterStateList afterStates, int index, int perspective)
        {
            if (afterStates == null)
            {
                throw new ArgumentNullException(nameof(afterStates));
            }

            var board = afterStates.BoardOf(index);
            var opponent = -perspective;

            var myPips = PipCount(board, perspective);
            var opponentPips = PipCount(board, opponent);

            var myBlots = BlotCount(board, perspective);
            var opponentBlots = BlotCount(board, opponent);

            var myOff = perspective == 1 ? afterStates.WhiteBorneOff[index] : afterStates.BlackBorneOff[index];
            var opponentOff = perspective == 1 ? afterStates.BlackBorneOff[index] : afterStates.WhiteBorneOff[index];

            var myBar = board[BackgammonEngine.BarIndex(perspective)] * perspective;
            var opponentBar = board[BackgammonEngine.BarIndex(opponent)] * opponent;

            var score = (opponentPips - myPips) * PipWeight
                        - myBlots * BlotPenalty
                        + opponentBlots * OpponentBlotReward
                        + (myOff - opponentOff) * BorneOffWeight
                        - (myBar > 0 ? myBar : 0) * OnBarPenalty
                        + (opponentBar > 0 ? opponentBar : 0) * OnBarPenalty;

            if (afterStates.IsTerminal[index])
            {
                score += TerminalBonus + afterStates.ResultPoints[index] * TerminalPointWeight;
            }

            return score;
        }

        /// <summary>Total distance the side still has to travel, bar included.</summary>
        public static int PipCount(ReadOnlySpan<sbyte> board, int turn)
        {
            var pips = 0;

            for (var point = 1; point <= 24; point++)
            {
                var count = board[point] * turn;
                if (count > 0)
                {
                    pips += count * BackgammonEngine.DistanceToOff(point, turn);
                }
            }

            var onBar = board[BackgammonEngine.BarIndex(turn)] * turn;
            if (onBar > 0)
            {
                pips += onBar * 25;
            }

            return pips;
        }

        /// <summary>Number of points holding exactly one of the side's checkers.</summary>
        public static int BlotCount(ReadOnlySpan<sbyte> board, int turn)
        {
            var blots = 0;

            for (var point = 1; point <= 24; point++)
            {
                if (board[point] * turn == 1)
                {
                    blots++;
                }
            }

            return blots;
        }
    }
}
