using System;
using Backgammon.Contracts.Dto;

namespace Backgammon.Rules
{
    /// <summary>One doubling-cube decision for a single position.</summary>
    public readonly struct CubeAdvice
    {
        public CubeAdvice(bool shouldOffer, bool shouldTake, bool isTooGood, bool isDeadCube)
        {
            ShouldOffer = shouldOffer;
            ShouldTake = shouldTake;
            IsTooGood = isTooGood;
            IsDeadCube = isDeadCube;
        }

        /// <summary>The side to move should double.</summary>
        public bool ShouldOffer { get; }

        /// <summary>
        /// The opponent should take the offered double. Evaluated from the responder's point
        /// of view, so the caller can answer an offer without asking again.
        /// </summary>
        public bool ShouldTake { get; }

        /// <summary>Doubling is pointless because playing on is worth more than the take.</summary>
        public bool IsTooGood { get; }

        /// <summary>The cube already decides the match, so it cannot be doubled.</summary>
        public bool IsDeadCube { get; }

        /// <summary>A neutral decision: never double, always take. Used when no model is available.</summary>
        public static CubeAdvice Neutral
        {
            get { return new CubeAdvice(false, true, false, false); }
        }
    }

    /// <summary>
    /// Doubling-cube decision source. Implemented by the TavlaAI adapter (neural network) and
    /// by the built-in pip heuristic; the match actor only ever talks to this interface, so a
    /// stronger model can be plugged in without touching the server.
    /// </summary>
    public interface ICubeAdvisor
    {
        /// <summary>
        /// Decides whether <paramref name="perspective"/> (the side to move) should offer a
        /// double. Pure: the inputs are never mutated.
        /// </summary>
        CubeAdvice AdviseOffer(BoardStateDto board, MatchStateDto state, CheckerColor perspective);

        /// <summary>
        /// Decides whether <paramref name="responder"/> should take an offer made by the
        /// opponent. Evaluated from the responder's point of view, on the same pre-roll
        /// position the offer was made from.
        /// </summary>
        bool ShouldTake(BoardStateDto board, MatchStateDto state, CheckerColor responder);

        /// <summary>Stable identifier, e.g. <c>tavlaai-onnx-cube</c>.</summary>
        string Name { get; }
    }

    /// <summary>
    /// Deterministic pip-race cube policy. Not a strong adviser, but it needs no model file,
    /// so the server always has a working cube decision when the neural network is missing.
    /// </summary>
    public sealed class HeuristicCubeAdvisor : ICubeAdvisor
    {
        /// <summary>Pip lead at or above which the side to move offers.</summary>
        public const int OfferPipLead = 20;

        /// <summary>Pip deficit beyond which the responder passes instead of taking.</summary>
        public const int PassPipDeficit = 25;

        public string Name
        {
            get { return "heuristic-pip-cube-v1"; }
        }

        public CubeAdvice AdviseOffer(BoardStateDto board, MatchStateDto state, CheckerColor perspective)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (perspective == CheckerColor.None || !DoublingCube.CanOffer(state, perspective))
            {
                return CubeAdvice.Neutral;
            }

            var lead = Lead(board, perspective);

            return new CubeAdvice(
                shouldOffer: lead >= OfferPipLead,
                shouldTake: ShouldTakeCore(lead),
                isTooGood: false,
                isDeadCube: DoublingCube.IsDeadCube(state));
        }

        public bool ShouldTake(BoardStateDto board, MatchStateDto state, CheckerColor responder)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return ShouldTakeCore(Lead(board, responder));
        }

        private static int Lead(BoardStateDto board, CheckerColor perspective)
        {
            var opponent = perspective == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            return PipCount(board, opponent) - PipCount(board, perspective);
        }

        private static bool ShouldTakeCore(int lead)
        {
            return lead > -PassPipDeficit;
        }

        /// <summary>Total distance the side still has to travel, bar included.</summary>
        public static int PipCount(BoardStateDto board, CheckerColor player)
        {
            var pips = 0;
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                var point = board.Points[i];
                if (point.Owner != player || point.Count <= 0)
                {
                    continue;
                }

                // Canonical board: white's home is 0..5 and it moves towards 0.
                pips += point.Count * (player == CheckerColor.White ? i + 1 : BoardStateDto.PointCount - i);
            }

            var onBar = player == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
            if (onBar > 0)
            {
                pips += onBar * 25;
            }

            return pips;
        }
    }
}
