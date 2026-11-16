using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Core;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// <see cref="IBotBrain"/> implemented on top of the real TavlaAI engine: the engine
    /// generates every legal turn (<see cref="LegalMoveGenerator.GenerateAfterStates"/>) and
    /// an <see cref="ITavlaAiPositionScorer"/> picks the best one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The default scorer is <see cref="HeuristicPositionScorer"/>, which needs no model file.
    /// Passing a network-backed scorer is the only change required to make the bot play at
    /// full strength.
    /// </para>
    /// <para>
    /// The brain is stateless and thread-safe: every call allocates its own
    /// <see cref="BackgammonState"/> and <see cref="AfterStateList"/>. The server calls it off
    /// the match channel, so a slow scorer never blocks a match.
    /// </para>
    /// </remarks>
    public sealed class TavlaAiBotBrain : IBotBrain
    {
        private readonly ITavlaAiPositionScorer _scorer;

        /// <summary>Creates a brain that scores positions with <see cref="HeuristicPositionScorer"/>.</summary>
        public TavlaAiBotBrain()
            : this(new HeuristicPositionScorer())
        {
        }

        /// <summary>Creates a brain that scores positions with <paramref name="scorer"/>.</summary>
        public TavlaAiBotBrain(ITavlaAiPositionScorer scorer)
        {
            _scorer = scorer ?? throw new ArgumentNullException(nameof(scorer));
        }

        /// <inheritdoc />
        public string Name => "tavlaai-" + _scorer.Name;

        /// <summary>The scorer this brain uses.</summary>
        public ITavlaAiPositionScorer Scorer => _scorer;

        /// <inheritdoc />
        public Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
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

            var state = TavlaAiBoardMapper.FromDto(board, player);
            TavlaAiBoardMapper.SetRemainingDice(state, dice);

            if (state.remainingCount == 0)
            {
                return Task.FromResult<IReadOnlyList<MoveDto>>(Array.Empty<MoveDto>());
            }

            var afterStates = new AfterStateList();
            LegalMoveGenerator.GenerateAfterStates(state, EngineSettings.Default, afterStates);

            cancellationToken.ThrowIfCancellationRequested();

            if (afterStates.Count == 0)
            {
                // No legal move: the turn is a pass.
                return Task.FromResult<IReadOnlyList<MoveDto>>(Array.Empty<MoveDto>());
            }

            var best = 0;
            var bestScore = double.NegativeInfinity;

            for (var i = 0; i < afterStates.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var score = _scorer.Score(afterStates, i, state.turn);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            var sequence = afterStates.Sequences[best];
            var turn = new MoveDto[sequence.Count];
            for (var i = 0; i < turn.Length; i++)
            {
                turn[i] = TavlaAiBoardMapper.ToDto(sequence[i]);
            }

            return Task.FromResult<IReadOnlyList<MoveDto>>(turn);
        }
    }
}
