using System;
using Backgammon.Contracts.Dto;

namespace Backgammon.Rules
{
    /// <summary>
    /// Doubling cube rules shared by the server and the client. Pure and deterministic:
    /// the same state always yields the same answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The cube starts centred at 1 for every game. Only the side on turn may offer, and only
    /// when the cube is centred or already owned by that side. The value rises to
    /// <c>value * 2</c> when the opponent takes; when the opponent passes, the offerer wins the
    /// game for the current value (no gammon multiplier).
    /// </para>
    /// <para>
    /// The cube is dead once its value reaches the points either player still needs: doubling
    /// then cannot raise the stake any further, so offering is disallowed.
    /// </para>
    /// </remarks>
    public static class DoublingCube
    {
        /// <summary>Highest cube value the protocol allows.</summary>
        public const int MaxValue = 64;

        /// <summary>
        /// The value the cube would take if the offer is accepted. Never exceeds
        /// <see cref="MaxValue"/>.
        /// </summary>
        public static int OfferedValue(int currentValue)
        {
            var doubled = currentValue <= 0 ? 2 : currentValue * 2;
            return doubled > MaxValue ? MaxValue : doubled;
        }

        /// <summary>Points the given side still needs to win the match.</summary>
        public static int AwayScore(MatchStateDto state, CheckerColor player)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            var index = player == CheckerColor.Black ? 1 : 0;
            return PointsToWin(state) - PointsOf(state, index);
        }

        /// <summary>
        /// Points that win the match. Best-of mode uses the undoubled game score, so a cube
        /// cannot be doubled into a "dead" state the game-count rule would never reach.
        /// </summary>
        public static int PointsToWin(MatchStateDto state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return state.MatchMode == MatchLengthMode.GameCount ? state.GamesToWin : state.TargetPoints;
        }

        /// <summary>Points counted toward <see cref="PointsToWin"/> for the side at <paramref name="index"/>.</summary>
        public static int PointsOf(MatchStateDto state, int index)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (state.MatchMode == MatchLengthMode.GameCount)
            {
                return state.GamesWon != null && state.GamesWon.Length > index ? state.GamesWon[index] : 0;
            }

            return state.Score != null && state.Score.Length > index ? state.Score[index] : 0;
        }

        /// <summary>True when the cube value already decides the match, so it cannot be doubled.</summary>
        public static bool IsDeadCube(MatchStateDto state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (state.TargetPoints <= 0)
            {
                return false;
            }

            var awayWhite = AwayScore(state, CheckerColor.White);
            var awayBlack = AwayScore(state, CheckerColor.Black);
            if (awayWhite <= 0 || awayBlack <= 0)
            {
                return true;
            }

            var limit = awayWhite > awayBlack ? awayWhite : awayBlack;
            return state.CubeValue >= limit;
        }

        /// <summary>
        /// True when <paramref name="player"/> may double right now. The caller still has to
        /// ensure the player is on turn and has not played a checker yet.
        /// </summary>
        public static bool CanOffer(MatchStateDto state, CheckerColor player)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (state.Phase != MatchPhase.Playing || player == CheckerColor.None)
            {
                return false;
            }

            if (state.Turn != player || state.CubeOffer != null)
            {
                return false;
            }

            if (state.IsCrawfordGame)
            {
                return false;
            }

            if (state.CubeOwner != CheckerColor.None && state.CubeOwner != player)
            {
                return false;
            }

            // The cube must be offered before the dice are rolled. Doubling after seeing the
            // roll would let the offerer double only when the dice are good.
            if (state.HasRolled)
            {
                return false;
            }

            return !IsDeadCube(state);
        }

        /// <summary>Points the current game is played for.</summary>
        public static int Stake(MatchStateDto state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return state.CubeOffer != null ? state.CubeOffer.CurrentValue : state.CubeValue;
        }
    }
}
