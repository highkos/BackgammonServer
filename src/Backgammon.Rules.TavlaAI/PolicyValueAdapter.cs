using System;
using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// Presents an <see cref="IPositionEvaluator"/> + <see cref="IPolicyEvaluator"/> pair as a
    /// single <see cref="IPolicyValueEvaluator"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why it is needed:</b> the evaluator chain is
    /// <see cref="MatchAwareEvaluator"/> (outer) → <see cref="BearoffAwareEvaluator"/> (inner).
    /// <see cref="MatchAwareEvaluator"/> asks for an <see cref="IPolicyValueEvaluator"/>, while
    /// <see cref="BearoffAwareEvaluator"/> only implements <see cref="IPositionEvaluator"/>,
    /// <see cref="IPolicyEvaluator"/> and <see cref="ICombinedBatchEvaluator"/>. This adapter
    /// builds the bridge without touching the engine.
    /// </para>
    /// <para>
    /// This is a byte-for-byte copy of the offline client's adapter
    /// (<c>Backgammon.UI.PolicyValueAdapter</c>). It is duplicated here because the client
    /// assembly is a Unity-facing library and must not be referenced by the server; the two
    /// copies are trivial and stateless, and the rule code they wrap is still the single
    /// shared <c>Backgammon.Core</c> assembly.
    /// </para>
    /// </remarks>
    internal sealed class PolicyValueAdapter : IPolicyValueEvaluator
    {
        private readonly IPositionEvaluator _position;
        private readonly IPolicyEvaluator _policy;

        public PolicyValueAdapter(IPositionEvaluator position, IPolicyEvaluator policy)
        {
            _position = position ?? throw new ArgumentNullException(nameof(position));
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        }

        public int Version
        {
            get { return _position.Version; }
        }

        public void EvaluateBatch(AfterStateList list, int offset, int count, int perspective,
                                  in VectorizerScalars scalars, Span<float> results)
        {
            _position.EvaluateBatch(list, offset, count, perspective, scalars, results);
        }

        public void ScoreBatch(AfterStateList list, int offset, int count, int perspective,
                               in VectorizerScalars scalars, Span<float> results)
        {
            _policy.ScoreBatch(list, offset, count, perspective, scalars, results);
        }
    }
}
