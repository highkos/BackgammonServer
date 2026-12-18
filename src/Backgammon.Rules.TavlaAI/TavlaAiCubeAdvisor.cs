using System;
using System.Threading;
using Backgammon.Contracts.Dto;
using Backgammon.Core;
using Backgammon.Inference;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// <see cref="ICubeAdvisor"/> backed by the engine's trained cube network
    /// (<see cref="CubeNetHandle"/> + <see cref="OnnxCubeEvaluator"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why the network and not the closed-form advisor.</b> The measured cube ER of the
    /// learned network is <c>0.0026</c> against <c>0.0642</c> for the closed-form
    /// <see cref="EquityCubeAdvisor"/>. When a cube model is available it is strictly better,
    /// so it is the default choice for the server bot.
    /// </para>
    /// <para>
    /// <b>Thread safety.</b> The handle may be shared, but <see cref="OnnxCubeEvaluator"/>
    /// owns mutable buffers and an <c>OrtIoBinding</c>, so all decisions are serialized by a
    /// single gate. A cube decision is one network call, so the queue stays short.
    /// </para>
    /// </remarks>
    public sealed class TavlaAiCubeAdvisor : ICubeAdvisor, IDisposable
    {
        private readonly CubeNetHandle _handle;
        private readonly OnnxCubeEvaluator _evaluator;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private bool _disposed;

        /// <summary>Loads the cube network at <paramref name="modelPath"/>.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="modelPath"/> is null.</exception>
        public TavlaAiCubeAdvisor(string modelPath)
        {
            if (modelPath == null)
            {
                throw new ArgumentNullException(nameof(modelPath));
            }

            _handle = CubeNetHandle.Load(modelPath, OnnxEvaluatorOptions.Default);
            _evaluator = new OnnxCubeEvaluator(_handle);
        }

        /// <inheritdoc />
        public string Name
        {
            get { return "tavlaai-onnx-cube-" + _handle.Arch; }
        }

        /// <summary>The underlying ONNX session handle.</summary>
        public CubeNetHandle Handle
        {
            get { return _handle; }
        }

        /// <inheritdoc />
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

            return Evaluate(board, state, perspective, offerContext: true);
        }

        /// <inheritdoc />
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

            return Evaluate(board, state, responder, offerContext: false).ShouldTake;
        }

        /// <summary>
        /// Runs the cube network for <paramref name="perspective"/>. The network gates itself on
        /// <c>PreRoll</c> + <c>CanOffer</c>, so a take decision (where the responder is not on
        /// turn) is asked on a pre-roll position the engine considers offerable, by temporarily
        /// making the responder the side to move.
        /// </summary>
        private CubeAdvice Evaluate(BoardStateDto board, MatchStateDto state, CheckerColor perspective, bool offerContext)
        {
            var engine = TavlaAiBoardMapper.FromDto(board, perspective);
            ApplyMatchContext(engine, state);
            engine.phase = GamePhase.PreRoll;

            if (!offerContext)
            {
                // The responder is not the side to move; make it so and centre the cube so the
                // network's own gates accept the query. The match context still carries the
                // real score, so the decision remains match-aware.
                engine.turn = perspective == CheckerColor.White ? (sbyte)1 : (sbyte)-1;
                engine.cubeOwner = 0;
                engine.cubeValue = state.CubeValue > 0 ? state.CubeValue : 1;
            }

            _gate.Wait();
            try
            {
                var decision = _evaluator.Decide(engine, perspective == CheckerColor.White ? 1 : -1);
                return new CubeAdvice(
                    decision.ShouldDouble,
                    decision.ShouldTake,
                    decision.IsTooGood,
                    decision.IsDeadCube);
            }
            catch (Exception)
            {
                // A failed inference must never stall or break a live match.
                return AdviseSafe(board, state, perspective);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _gate.Dispose();
            _evaluator.Dispose();
            _handle.Dispose();
        }

        /// <summary>
        /// Pip-based fallback used when the network cannot be evaluated. Kept separate so the
        /// adviser never throws into the match actor.
        /// </summary>
        internal static CubeAdvice AdviseSafe(BoardStateDto board, MatchStateDto state, CheckerColor perspective)
        {
            var opponent = perspective == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            var lead = HeuristicCubeAdvisor.PipCount(board, opponent) - HeuristicCubeAdvisor.PipCount(board, perspective);

            return new CubeAdvice(
                shouldOffer: lead >= HeuristicCubeAdvisor.OfferPipLead,
                shouldTake: lead > -HeuristicCubeAdvisor.PassPipDeficit,
                isTooGood: false,
                isDeadCube: DoublingCube.IsDeadCube(state));
        }

        /// <summary>Copies the match context the vectorizer reads into the engine state.</summary>
        internal static void ApplyMatchContext(BackgammonState state, MatchStateDto match)
        {
            if (state == null || match == null)
            {
                return;
            }

            var target = match.TargetPoints;
            var whiteScore = match.Score != null && match.Score.Length > 0 ? match.Score[0] : 0;
            var blackScore = match.Score != null && match.Score.Length > 1 ? match.Score[1] : 0;

            // Same rule as the search brain: never hand the engine a finished match context.
            state.matchLength = target > 0 ? Math.Max(target, Math.Max(whiteScore, blackScore) + 1) : 0;
            state.whiteScore = whiteScore;
            state.blackScore = blackScore;
            state.cubeValue = match.CubeValue > 0 ? match.CubeValue : 1;
            state.cubeOwner = match.CubeOwner == CheckerColor.White ? (sbyte)1
                : match.CubeOwner == CheckerColor.Black ? (sbyte)-1
                : (sbyte)0;
            state.isCrawfordGame = match.IsCrawfordGame;
            state.crawfordPlayed = match.CrawfordPlayed;
        }
    }
}
