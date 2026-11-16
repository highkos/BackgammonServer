using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// The conformance contract every <see cref="IGameRules"/> / <see cref="IBotBrain"/>
    /// implementation must satisfy before it may be plugged into the server.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The suite is deliberately implementation-agnostic: it never assumes a particular
    /// point numbering, opening position or scoring table. Every board it uses is either
    /// produced by <see cref="IGameRules.CreateInitialBoard"/> or reached by playing legal
    /// moves forward, so the same tests will run unchanged against the real backgammon
    /// engine when it replaces the placeholder (ADR-004, ADR-024).
    /// </para>
    /// <para>
    /// To certify a new engine, add one subclass that overrides
    /// <see cref="CreateRules"/> and <see cref="CreateBot"/>; nothing else is needed.
    /// </para>
    /// </remarks>
    public abstract class GameRulesConformanceTests
    {
        /// <summary>Dice sets the suite exercises. Includes doubles and mixed pairs.</summary>
        private static readonly byte[][] DiceSets =
        {
            new byte[] { 3, 4 },
            new byte[] { 6, 6 },
            new byte[] { 1, 2 },
            new byte[] { 5, 3 },
            new byte[] { 2, 2 },
            new byte[] { 6, 1 },
        };

        protected abstract IGameRules CreateRules();

        protected abstract IBotBrain CreateBot();

        // ---------------------------------------------------------------------
        // Identity
        // ---------------------------------------------------------------------

        [Fact]
        public void Rules_NameIsStableAndNonEmpty()
        {
            var first = CreateRules().Name;
            var second = CreateRules().Name;

            Assert.False(string.IsNullOrWhiteSpace(first));
            Assert.Equal(first, second);
        }

        [Fact]
        public void Bot_NameIsStableAndNonEmpty()
        {
            var first = CreateBot().Name;
            var second = CreateBot().Name;

            Assert.False(string.IsNullOrWhiteSpace(first));
            Assert.Equal(first, second);
        }

        // ---------------------------------------------------------------------
        // Initial board
        // ---------------------------------------------------------------------

        [Fact]
        public void InitialBoard_IsDeterministic()
        {
            var rules = CreateRules();

            Assert.Equal(Describe(rules.CreateInitialBoard()), Describe(rules.CreateInitialBoard()));
        }

        [Fact]
        public void InitialBoard_HasFifteenCheckersPerPlayer()
        {
            var board = CreateRules().CreateInitialBoard();

            Assert.Equal(15, CountCheckers(board, CheckerColor.White));
            Assert.Equal(15, CountCheckers(board, CheckerColor.Black));
            Assert.Equal(0, board.WhiteBorneOff);
            Assert.Equal(0, board.BlackBorneOff);
        }

        [Fact]
        public void InitialBoard_ReturnsIndependentInstances()
        {
            var rules = CreateRules();
            var first = rules.CreateInitialBoard();
            var expected = Describe(first);

            // Corrupt the first board; a second call must not see the damage.
            first.Points[0].Owner = CheckerColor.None;
            first.Points[0].Count = 0;
            first.WhiteOnBar = 7;

            Assert.Equal(expected, Describe(rules.CreateInitialBoard()));
        }

        [Fact]
        public void InitialBoard_HasNoOutcome()
        {
            Assert.Null(CreateRules().EvaluateOutcome(CreateRules().CreateInitialBoard()));
        }

        // ---------------------------------------------------------------------
        // Legal move enumeration
        // ---------------------------------------------------------------------

        [Fact]
        public void LegalMoves_AreDeterministic()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            foreach (var dice in DiceSets)
            {
                var first = rules.GetLegalMoves(board, CheckerColor.White, dice);
                var second = rules.GetLegalMoves(board, CheckerColor.White, dice);

                Assert.Equal(Describe(first), Describe(second));
            }
        }

        [Fact]
        public void LegalMoves_DoNotMutateTheBoard()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var before = Describe(board);

            foreach (var dice in DiceSets)
            {
                rules.GetLegalMoves(board, CheckerColor.White, dice);
                rules.GetLegalMoves(board, CheckerColor.Black, dice);
            }

            Assert.Equal(before, Describe(board));
        }

        [Fact]
        public void LegalMoves_AreAllAcceptedByApplyTurn()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            foreach (var player in new[] { CheckerColor.White, CheckerColor.Black })
            {
                foreach (var dice in DiceSets)
                {
                    foreach (var move in rules.GetLegalMoves(board, player, dice))
                    {
                        var applied = rules.ApplyTurn(board, player, dice, new[] { move });

                        Assert.True(
                            applied.IsValid,
                            "A move reported as legal was rejected: " + move + " with dice " + Join(dice)
                            + " -> " + applied.ErrorCode + " " + applied.ErrorDetail);
                    }
                }
            }
        }

        [Fact]
        public void LegalMoves_RejectNullArguments()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            Assert.Throws<ArgumentNullException>(() => rules.GetLegalMoves(null!, CheckerColor.White, new byte[] { 1 }));
            Assert.Throws<ArgumentNullException>(() => rules.GetLegalMoves(board, CheckerColor.White, null!));
        }

        [Fact]
        public void LegalMoves_AreEmptyForTheNonePlayer()
        {
            var rules = CreateRules();

            Assert.Empty(rules.GetLegalMoves(rules.CreateInitialBoard(), CheckerColor.None, new byte[] { 3, 4 }));
        }

        [Fact]
        public void LegalMoves_AreEmptyWhenNoDiceRemain()
        {
            var rules = CreateRules();

            Assert.Empty(rules.GetLegalMoves(rules.CreateInitialBoard(), CheckerColor.White, Array.Empty<byte>()));
        }

        // ---------------------------------------------------------------------
        // Turn application
        // ---------------------------------------------------------------------

        [Fact]
        public void ApplyTurn_DoesNotMutateTheInputBoard()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var before = Describe(board);

            var move = rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }).First();
            var applied = rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[] { move });

            Assert.True(applied.IsValid);
            Assert.Equal(before, Describe(board));
            Assert.NotEqual(before, Describe(applied.Board));
        }

        [Fact]
        public void ApplyTurn_EmptyTurnIsAPass()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var before = Describe(board);

            var applied = rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, Array.Empty<MoveDto>());

            Assert.True(applied.IsValid);
            Assert.Equal(before, Describe(applied.Board));
            Assert.Equal(new byte[] { 3, 4 }, applied.RemainingDice.ToArray());
        }

        [Fact]
        public void ApplyTurn_RejectsADieThatWasNotRolled()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var legal = rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }).First();

            var unrolled = (byte)(legal.Die == 6 ? 5 : 6);
            var applied = rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 3, 4 },
                new[] { new MoveDto { From = legal.From, To = legal.To, Die = unrolled } });

            Assert.False(applied.IsValid);
            Assert.NotEqual(ErrorCode.None, applied.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(applied.ErrorDetail));
        }

        [Fact]
        public void ApplyTurn_ConsumesEachDieOnlyOnce()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var legal = rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }).First();

            var applied = rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 3, 4 },
                new[] { legal, legal });

            Assert.False(applied.IsValid);
            Assert.NotEqual(ErrorCode.None, applied.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsAnIllegalMove()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            // A move that no rule set can accept: a die of zero.
            var applied = rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 3, 4 },
                new[] { new MoveDto { From = 0, To = 1, Die = 0 } });

            Assert.False(applied.IsValid);
            Assert.NotEqual(ErrorCode.None, applied.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsTheNonePlayer()
        {
            var rules = CreateRules();

            var applied = rules.ApplyTurn(
                rules.CreateInitialBoard(),
                CheckerColor.None,
                new byte[] { 3, 4 },
                Array.Empty<MoveDto>());

            Assert.False(applied.IsValid);
        }

        [Fact]
        public void ApplyTurn_IsDeterministic()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var move = rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }).First();

            var first = rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[] { move });
            var second = rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[] { move });

            Assert.Equal(first.IsValid, second.IsValid);
            Assert.Equal(Describe(first.Board), Describe(second.Board));
            Assert.Equal(first.RemainingDice.ToArray(), second.RemainingDice.ToArray());
        }

        [Fact]
        public void ApplyTurn_RejectsNullArguments()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            Assert.Throws<ArgumentNullException>(() => rules.ApplyTurn(null!, CheckerColor.White, new byte[] { 1 }, Array.Empty<MoveDto>()));
            Assert.Throws<ArgumentNullException>(() => rules.ApplyTurn(board, CheckerColor.White, null!, Array.Empty<MoveDto>()));
            Assert.Throws<ArgumentNullException>(() => rules.ApplyTurn(board, CheckerColor.White, new byte[] { 1 }, null!));
        }

        [Fact]
        public void ApplyTurn_RejectsANullMove()
        {
            var rules = CreateRules();

            var applied = rules.ApplyTurn(
                rules.CreateInitialBoard(),
                CheckerColor.White,
                new byte[] { 3, 4 },
                new MoveDto[] { null! });

            Assert.False(applied.IsValid);
        }

        // ---------------------------------------------------------------------
        // Outcome
        // ---------------------------------------------------------------------

        [Fact]
        public void Outcome_RejectsNull()
        {
            Assert.Throws<ArgumentNullException>(() => CreateRules().EvaluateOutcome(null!));
        }

        [Fact]
        public void Outcome_IsStableForTheSameBoard()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();

            Assert.Equal(rules.EvaluateOutcome(board)?.Winner, rules.EvaluateOutcome(board)?.Winner);
        }

        // ---------------------------------------------------------------------
        // Purity: no static mutable state, no shared state between instances
        // ---------------------------------------------------------------------

        [Fact]
        public void Rules_HaveNoSharedMutableStateBetweenInstances()
        {
            var first = CreateRules();
            var second = CreateRules();
            var board = first.CreateInitialBoard();

            var expected = Describe(first.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }));

            // Interleave the two instances; neither may influence the other.
            for (var i = 0; i < 20; i++)
            {
                second.GetLegalMoves(board, CheckerColor.Black, new byte[] { 6, 6 });
                second.ApplyTurn(board, CheckerColor.Black, new byte[] { 6, 6 }, Array.Empty<MoveDto>());
                second.EvaluateOutcome(board);
            }

            Assert.Equal(expected, Describe(first.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 })));
        }

        [Fact]
        public void Rules_AreThreadSafe()
        {
            var rules = CreateRules();
            var board = rules.CreateInitialBoard();
            var expected = Describe(rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }));

            var results = new string[200];
            Parallel.For(0, results.Length, i =>
            {
                results[i] = Describe(rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 }));
            });

            Assert.All(results, r => Assert.Equal(expected, r));
        }

        // ---------------------------------------------------------------------
        // Bot
        // ---------------------------------------------------------------------

        [Fact]
        public async Task Bot_ReturnsATurnTheRulesAccept()
        {
            var rules = CreateRules();
            var bot = CreateBot();
            var board = rules.CreateInitialBoard();

            foreach (var player in new[] { CheckerColor.White, CheckerColor.Black })
            {
                foreach (var dice in DiceSets)
                {
                    var turn = await bot.ChooseTurnAsync(board, player, dice, rules, CancellationToken.None);

                    Assert.NotNull(turn);

                    var applied = rules.ApplyTurn(board, player, dice, turn);
                    Assert.True(
                        applied.IsValid,
                        "The bot returned a turn the rules reject: " + Describe(turn) + " with dice " + Join(dice)
                        + " -> " + applied.ErrorCode + " " + applied.ErrorDetail);
                }
            }
        }

        [Fact]
        public async Task Bot_DoesNotMutateTheBoard()
        {
            var rules = CreateRules();
            var bot = CreateBot();
            var board = rules.CreateInitialBoard();
            var before = Describe(board);

            await bot.ChooseTurnAsync(board, CheckerColor.White, new byte[] { 3, 4 }, rules, CancellationToken.None);

            Assert.Equal(before, Describe(board));
        }

        [Fact]
        public async Task Bot_HonoursCancellation()
        {
            var rules = CreateRules();
            var bot = CreateBot();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => bot.ChooseTurnAsync(rules.CreateInitialBoard(), CheckerColor.White, new byte[] { 3, 4 }, rules, cts.Token));
        }

        [Fact]
        public async Task Bot_RejectsNullArguments()
        {
            var rules = CreateRules();
            var bot = CreateBot();
            var board = rules.CreateInitialBoard();

            await Assert.ThrowsAsync<ArgumentNullException>(
                () => bot.ChooseTurnAsync(null!, CheckerColor.White, new byte[] { 1 }, rules, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(
                () => bot.ChooseTurnAsync(board, CheckerColor.White, null!, rules, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(
                () => bot.ChooseTurnAsync(board, CheckerColor.White, new byte[] { 1 }, null!, CancellationToken.None));
        }

        // ---------------------------------------------------------------------
        // Full-game walk: the strongest invariant of all
        // ---------------------------------------------------------------------

        [Fact]
        public void FullGameWalk_PreservesCheckerCountsAndTerminates()
        {
            var rules = CreateRules();
            var random = new Random(20260101);
            var board = rules.CreateInitialBoard();
            var player = CheckerColor.White;

            for (var turn = 0; turn < 5000; turn++)
            {
                var outcome = rules.EvaluateOutcome(board);
                if (outcome is not null)
                {
                    Assert.True(outcome.Winner == CheckerColor.White || outcome.Winner == CheckerColor.Black);
                    Assert.InRange(outcome.Points, 1, 3);
                    Assert.Equal(15, CountCheckers(board, outcome.Winner));
                    return;
                }

                var dice = RollDice(random);
                var legal = rules.GetLegalMoves(board, player, dice);

                var chosen = new List<MoveDto>();
                var working = board;
                var remaining = new List<byte>(dice);

                while (remaining.Count > 0)
                {
                    var options = rules.GetLegalMoves(working, player, remaining);
                    if (options.Count == 0)
                    {
                        break;
                    }

                    var pick = options[random.Next(options.Count)];
                    var applied = rules.ApplyTurn(working, player, remaining, new[] { pick });
                    Assert.True(applied.IsValid, "A legal move was rejected during the walk: " + pick);

                    chosen.Add(pick);
                    working = applied.Board;
                    remaining = new List<byte>(applied.RemainingDice);
                }

                var turnResult = rules.ApplyTurn(board, player, dice, chosen);
                Assert.True(turnResult.IsValid, "A turn built from legal moves was rejected: " + Describe(chosen));

                board = turnResult.Board;

                Assert.Equal(15, CountCheckers(board, CheckerColor.White));
                Assert.Equal(15, CountCheckers(board, CheckerColor.Black));
                Assert.True(legal.Count >= 0);

                player = player == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            }

            Assert.Fail("The rule set did not finish a game within 5000 turns.");
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static byte[] RollDice(Random random)
        {
            var die1 = (byte)random.Next(1, 7);
            var die2 = (byte)random.Next(1, 7);
            return die1 == die2
                ? new[] { die1, die1, die1, die1 }
                : new[] { die1, die2 };
        }

        private static int CountCheckers(BoardStateDto board, CheckerColor player)
        {
            var total = 0;
            foreach (var point in board.Points)
            {
                if (point.Owner == player)
                {
                    total += point.Count;
                }
            }

            total += player == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
            total += player == CheckerColor.White ? board.WhiteBorneOff : board.BlackBorneOff;
            return total;
        }

        private static string Describe(BoardStateDto board)
        {
            var builder = new StringBuilder();
            builder.Append("bar=").Append(board.WhiteOnBar).Append('/').Append(board.BlackOnBar);
            builder.Append(" off=").Append(board.WhiteBorneOff).Append('/').Append(board.BlackBorneOff);
            builder.Append(" points=");

            for (var i = 0; i < board.Points.Length; i++)
            {
                var point = board.Points[i];
                if (point.Owner == CheckerColor.None || point.Count == 0)
                {
                    continue;
                }

                builder.Append(i).Append(':').Append((int)point.Owner).Append('x').Append(point.Count).Append(';');
            }

            return builder.ToString();
        }

        private static string Describe(IReadOnlyList<MoveDto> moves)
        {
            return string.Join(",", moves.Select(m => m.From + ">" + m.To + "/" + m.Die));
        }

        private static string Join(IReadOnlyList<byte> dice)
        {
            return string.Join(",", dice);
        }
    }

    /// <summary>Certifies the placeholder rule set against the conformance contract.</summary>
    public sealed class PlaceholderRulesConformanceTests : GameRulesConformanceTests
    {
        protected override IGameRules CreateRules() => new PlaceholderGameRules();

        protected override IBotBrain CreateBot() => new PlaceholderBotBrain(new Random(7));
    }
}
