using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Core;
using Backgammon.Inference;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// <see cref="IBotBrain"/> that plays <b>exactly</b> like the offline client: the same
    /// <see cref="BackgammonSearch"/> at the same depth, over the same evaluator chain
    /// (<see cref="MatchAwareEvaluator"/> → <see cref="BearoffAwareEvaluator"/> →
    /// <see cref="OnnxPolicyValueEvaluator"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this type exists.</b> The server used to play with
    /// <see cref="HeuristicPositionScorer"/> (pip counting), which is a completely different
    /// player from the neural-network search the offline client runs. Players noticed the
    /// two opponents behaved differently. This brain removes the difference: it is a thin
    /// adapter over the very same engine entry point the client calls, so the only thing
    /// that can differ is the model file.
    /// </para>
    /// <para>
    /// <b>Thread safety.</b> <see cref="OnnxModelHandle"/> may be shared, but
    /// <see cref="OnnxPolicyValueEvaluator"/> (and its <c>OrtIoBinding</c>) must not be used
    /// concurrently, and <see cref="SearchWorkspace"/> is mutable. Both are therefore guarded
    /// by a single gate: bot turns are serialized. At depth 1 a turn costs ~0.1 s, so the
    /// queue stays short; the server's <c>BotComputeTimeoutMs</c> still bounds the wait.
    /// </para>
    /// <para>
    /// <b>Fallback.</b> When no model file is configured or it cannot be loaded, the brain
    /// degrades to <see cref="TavlaAiBotBrain"/> with <see cref="HeuristicPositionScorer"/>
    /// instead of failing the match.
    /// </para>
    /// </remarks>
    public sealed class TavlaAiSearchBotBrain : IMatchAwareBotBrain, IDisposable
    {
        private readonly OnnxModelHandle? _model;
        private readonly BearoffDatabase? _bearoff;
        private readonly MatchEquityTable _met;
        private readonly OnnxPolicyValueEvaluator _evaluator;
        private readonly SearchWorkspace _workspace;
        private readonly SearchSettings _settings;
        private readonly EngineSettings _engineSettings;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly TavlaAiBotBrain _fallback;
        private bool _disposed;

        /// <summary>
        /// Creates a brain backed by <paramref name="modelPath"/>.
        /// </summary>
        /// <param name="modelPath">Path to the ONNX policy/value model.</param>
        /// <param name="bearoffPath">Optional path to the one-sided bearoff database.</param>
        /// <exception cref="ArgumentNullException"><paramref name="modelPath"/> is null.</exception>
        /// <exception cref="System.IO.FileNotFoundException">The model file does not exist.</exception>
        public TavlaAiSearchBotBrain(string modelPath, string? bearoffPath)
        {
            if (modelPath == null)
            {
                throw new ArgumentNullException(nameof(modelPath));
            }

            _model = OnnxModelHandle.Load(modelPath, OnnxEvaluatorOptions.Default);
            _evaluator = new OnnxPolicyValueEvaluator(_model);
            _bearoff = TryOpenBearoff(bearoffPath);
            _met = MatchEquityTable.Default;
            _workspace = new SearchWorkspace();
            _settings = SearchSettings.Default;
            _engineSettings = EngineSettings.Default;
            _fallback = new TavlaAiBotBrain();
        }

        /// <inheritdoc />
        public string Name
        {
            get
            {
                var model = _model;
                return model == null
                    ? "tavlaai-" + _fallback.Name
                    : "tavlaai-onnx-search-d" + _settings.DepthPly + "-v" + model.ModelVersion;
            }
        }

        /// <summary>The loaded model, or <c>null</c> when the brain fell back to the heuristic.</summary>
        public OnnxModelHandle? Model
        {
            get { return _model; }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            CancellationToken cancellationToken)
        {
            return ChooseTurnAsync(board, player, dice, rules, null, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            MatchStateDto? match,
            CancellationToken cancellationToken)
        {
            if (board == null)
            {
                throw new ArgumentNullException(nameof(board));
            }

            if (dice == null)
            {
                throw new ArgumentNullException(nameof(dice));
            }

            if (rules == null)
            {
                throw new ArgumentNullException(nameof(rules));
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (_model == null)
            {
                return await _fallback.ChooseTurnAsync(board, player, dice, rules, cancellationToken)
                                      .ConfigureAwait(false);
            }

            var state = TavlaAiBoardMapper.FromDto(board, player);
            TavlaAiBoardMapper.SetRemainingDice(state, dice);

            if (state.remainingCount == 0)
            {
                return Array.Empty<MoveDto>();
            }

            ApplyMatchContext(state, match);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return Search(state, cancellationToken);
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
            _model?.Dispose();
            _bearoff?.Dispose();
        }

        // ------------------------------------------------------------------
        // Internals
        // ------------------------------------------------------------------

        /// <summary>
        /// Runs the search. Kept synchronous because <see cref="SearchResult"/> is a
        /// <c>ref struct</c> and cannot survive an <c>await</c>.
        /// </summary>
        private IReadOnlyList<MoveDto> Search(BackgammonState state, CancellationToken cancellationToken)
        {
            IPositionEvaluator position = _evaluator;
            IPolicyEvaluator policy = _evaluator;

            if (_bearoff != null)
            {
                var bearoff = new BearoffAwareEvaluator(_evaluator, _bearoff, BearoffAwareOptions.Default);
                position = bearoff;
                policy = bearoff;
            }

            MatchState match = MatchState.From(state);
            if (!match.IsMoneyGame)
            {
                var distribution = new HeuristicOutcomeDistributionEvaluator(position);
                var matchAware = new MatchAwareEvaluator(new PolicyValueAdapter(position, policy), _met,
                                                         distribution, match);
                position = matchAware;
                policy = matchAware;
            }

            cancellationToken.ThrowIfCancellationRequested();

            SearchResult result = BackgammonSearch.Search(state, _settings, _engineSettings, _workspace,
                                                          position, policy);

            if (result.IsPass || result.BestSequence.Count == 0)
            {
                return Array.Empty<MoveDto>();
            }

            MoveSequence sequence = result.BestSequence;
            var turn = new MoveDto[sequence.Count];
            for (var i = 0; i < turn.Length; i++)
            {
                turn[i] = TavlaAiBoardMapper.ToDto(sequence[i]);
            }

            return turn;
        }

        private static void ApplyMatchContext(BackgammonState state, MatchStateDto? match)
        {
            if (match == null || match.Score == null || match.Score.Length < 2)
            {
                return;
            }

            // The vectorizer rejects a finished position ("away <= 0"). In best-of mode the
            // point score can also exceed the point target, so the engine context is clamped
            // to a position it can still evaluate.
            var target = match.TargetPoints;
            var whiteScore = match.Score[0];
            var blackScore = match.Score[1];

            if (target <= 0)
            {
                return;
            }

            var length = Math.Max(target, Math.Max(whiteScore, blackScore) + 1);

            state.matchLength = length;
            state.whiteScore = whiteScore;
            state.blackScore = blackScore;
        }

        private static BearoffDatabase? TryOpenBearoff(string? path)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                return null;
            }

            try
            {
                return BearoffDatabase.Open(path);
            }
            catch (Exception)
            {
                // A corrupt or incompatible database must not stop the bot from playing.
                return null;
            }
        }
    }
}
