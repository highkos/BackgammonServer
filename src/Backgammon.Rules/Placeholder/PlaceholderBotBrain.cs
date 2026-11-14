using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;

namespace Backgammon.Rules.Placeholder
{
    /// <summary>
    /// <b>PLACEHOLDER — NOT A REAL BOT.</b> Picks a uniformly random legal turn.
    /// </summary>
    /// <remarks>
    /// The real bot AI is plugged in later through an adapter implementing
    /// <see cref="IBotBrain"/>. This class exists so that the bot matchmaking path can
    /// be exercised end to end today.
    /// </remarks>
    public sealed class PlaceholderBotBrain : IBotBrain
    {
        private readonly Random _random;

        public PlaceholderBotBrain()
            : this(new Random())
        {
        }

        /// <summary>Seeded constructor, for deterministic tests.</summary>
        public PlaceholderBotBrain(Random random)
        {
            _random = random ?? throw new ArgumentNullException(nameof(random));
        }

        public string Name => "placeholder-random";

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

            var chosen = new List<MoveDto>();
            var working = board.Clone();
            var remaining = new List<byte>(dice);

            while (remaining.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var legal = rules.GetLegalMoves(working, player, remaining);
                if (legal.Count == 0)
                {
                    break;
                }

                var pick = legal[_random.Next(legal.Count)];
                var applied = rules.ApplyTurn(working, player, remaining, new[] { pick });
                if (!applied.IsValid)
                {
                    // Defensive: a rule set that reports a move as legal must accept it.
                    break;
                }

                chosen.Add(pick);
                working = applied.Board;
                remaining = new List<byte>(applied.RemainingDice);
            }

            return Task.FromResult<IReadOnlyList<MoveDto>>(chosen);
        }
    }
}
