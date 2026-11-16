using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// Scores one after-state of a candidate turn. Higher is better for the side to move.
    /// </summary>
    /// <remarks>
    /// This is the seam where the trained policy/value network plugs in later: an
    /// implementation backed by <c>Backgammon.Inference.OnnxPolicyValueEvaluator</c> can be
    /// passed to <see cref="TavlaAiBotBrain"/> without touching the adapter or the server.
    /// Implementations must be pure and thread-safe.
    /// </remarks>
    public interface ITavlaAiPositionScorer
    {
        /// <summary>Stable identifier, e.g. <c>heuristic-pip-v1</c>.</summary>
        string Name { get; }

        /// <summary>
        /// Scores the after-state at <paramref name="index"/> from the point of view of
        /// <paramref name="perspective"/> (<c>+1</c> white, <c>-1</c> black).
        /// </summary>
        double Score(AfterStateList afterStates, int index, int perspective);
    }
}
