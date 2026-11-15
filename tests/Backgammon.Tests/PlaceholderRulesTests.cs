using System;
using System.Collections.Generic;
using System.Linq;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;

namespace Backgammon.Tests
{
    /// <summary>
    /// Contract tests for the shared rule library. They run against the placeholder
    /// implementation today and must keep passing when the real engine replaces it,
    /// because they only assert the <see cref="IGameRules"/> contract.
    /// </summary>
    public sealed class PlaceholderRulesTests
    {
        private readonly IGameRules _rules = new PlaceholderGameRules();

        [Fact]
        public void InitialBoard_HasFifteenCheckersPerSide()
        {
            var board = _rules.CreateInitialBoard();

            Assert.Equal(15, CountCheckers(board, CheckerColor.White));
            Assert.Equal(15, CountCheckers(board, CheckerColor.Black));
            Assert.Equal(0, board.WhiteOnBar);
            Assert.Equal(0, board.BlackOnBar);
            Assert.Equal(0, board.WhiteBorneOff);
            Assert.Equal(0, board.BlackBorneOff);
        }

        [Fact]
        public void ApplyTurn_DoesNotMutateTheInputBoard()
        {
            var board = _rules.CreateInitialBoard();
            var before = board.Clone();

            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 11, To = 8, Die = 3 },
            });

            Assert.True(result.IsValid);
            AssertBoardsEqual(before, board);
            Assert.NotSame(board, result.Board);
        }

        [Fact]
        public void ApplyTurn_IsDeterministic()
        {
            var board = _rules.CreateInitialBoard();
            var moves = new[] { new MoveDto { From = 11, To = 8, Die = 3 } };

            var first = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, moves);
            var second = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, moves);

            Assert.True(first.IsValid);
            Assert.True(second.IsValid);
            AssertBoardsEqual(first.Board, second.Board);
            Assert.Equal(first.RemainingDice, second.RemainingDice);
        }

        [Fact]
        public void ApplyTurn_RejectsADieThatWasNotRolled()
        {
            var board = _rules.CreateInitialBoard();

            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 11, To = 6, Die = 5 },
            });

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.DiceMismatch, result.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsAWrongDistance()
        {
            var board = _rules.CreateInitialBoard();

            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 11, To = 9, Die = 3 },
            });

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.IllegalMove, result.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsMovingTheOpponentsChecker()
        {
            var board = _rules.CreateInitialBoard();

            // Point 12 holds black checkers; white may not move them.
            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 12, To = 9, Die = 3 },
            });

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.IllegalMove, result.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsLandingOnABlockedPoint()
        {
            var board = _rules.CreateInitialBoard();

            // Point 5 holds five black checkers, so white cannot land there.
            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 6, 1 }, new[]
            {
                new MoveDto { From = 11, To = 5, Die = 6 },
            });

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.IllegalMove, result.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_RejectsANullPlayer()
        {
            var board = _rules.CreateInitialBoard();

            var result = _rules.ApplyTurn(board, CheckerColor.None, new byte[] { 3, 4 }, Array.Empty<MoveDto>());

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.InvalidRequest, result.ErrorCode);
        }

        [Fact]
        public void ApplyTurn_ConsumesTheDiceItUses()
        {
            var board = _rules.CreateInitialBoard();

            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 11, To = 8, Die = 3 },
                new MoveDto { From = 8, To = 4, Die = 4 },
            });

            Assert.True(result.IsValid);
            Assert.Empty(result.RemainingDice);
        }

        [Fact]
        public void ApplyTurn_RejectsReusingTheSameDieTwice()
        {
            var board = _rules.CreateInitialBoard();

            var result = _rules.ApplyTurn(board, CheckerColor.White, new byte[] { 3, 4 }, new[]
            {
                new MoveDto { From = 11, To = 8, Die = 3 },
                new MoveDto { From = 8, To = 5, Die = 3 },
            });

            Assert.False(result.IsValid);
            Assert.Equal(ErrorCode.DiceMismatch, result.ErrorCode);
        }

        [Fact]
        public void GetLegalMoves_OnlyReturnsMovesApplyTurnAccepts()
        {
            var board = _rules.CreateInitialBoard();
            var dice = new byte[] { 3, 4 };

            var legal = _rules.GetLegalMoves(board, CheckerColor.White, dice);
            Assert.NotEmpty(legal);

            foreach (var move in legal)
            {
                var result = _rules.ApplyTurn(board, CheckerColor.White, dice, new[] { move });
                Assert.True(result.IsValid, "GetLegalMoves returned an illegal move: " + move);
            }
        }

        [Fact]
        public void GetLegalMoves_IsEmptyForANullPlayer()
        {
            var board = _rules.CreateInitialBoard();

            Assert.Empty(_rules.GetLegalMoves(board, CheckerColor.None, new byte[] { 3, 4 }));
        }

        [Fact]
        public void GetLegalMoves_RequiresBarEntryWhenACheckerIsOnTheBar()
        {
            var board = _rules.CreateInitialBoard();
            board.WhiteOnBar = 1;
            board.Points[11].Count -= 1;

            var legal = _rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3, 4 });

            Assert.NotEmpty(legal);
            Assert.All(legal, m => Assert.Equal(BoardStateDto.FromBar, m.From));
        }

        [Fact]
        public void EvaluateOutcome_IsNullWhileTheGameIsRunning()
        {
            Assert.Null(_rules.EvaluateOutcome(_rules.CreateInitialBoard()));
        }

        [Fact]
        public void EvaluateOutcome_ReportsTheWinnerWhenAllCheckersAreOff()
        {
            var board = new BoardStateDto
            {
                WhiteBorneOff = 15,
                BlackBorneOff = 4,
            };

            var outcome = _rules.EvaluateOutcome(board);

            Assert.NotNull(outcome);
            Assert.Equal(CheckerColor.White, outcome!.Winner);
            Assert.InRange(outcome.Points, 1, 3);
        }

        [Fact]
        public void ExpandDice_QuadruplesADouble()
        {
            Assert.Equal(new byte[] { 5, 5, 5, 5 }, PlaceholderGameRules.ExpandDice(5, 5));
            Assert.Equal(new byte[] { 2, 6 }, PlaceholderGameRules.ExpandDice(2, 6));
        }

        [Fact]
        public void RuleLibrary_HasNoServerOrUnityDependency()
        {
            var referenced = typeof(IGameRules).Assembly
                .GetReferencedAssemblies()
                .Select(a => a.Name ?? string.Empty)
                .ToArray();

            Assert.DoesNotContain(referenced, n => n.StartsWith("UnityEngine", StringComparison.Ordinal));
            Assert.DoesNotContain(referenced, n => n.StartsWith("MagicOnion", StringComparison.Ordinal));
            Assert.DoesNotContain(referenced, n => n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
            Assert.DoesNotContain(referenced, n => n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        }

        [Fact]
        public void RuleLibrary_TargetsTheUnityCompatibleProfile()
        {
            var targetFramework = typeof(IGameRules).Assembly
                .GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false)
                .Cast<System.Runtime.Versioning.TargetFrameworkAttribute>()
                .Single();

            Assert.Contains(".NETStandard,Version=v2.1", targetFramework.FrameworkName, StringComparison.Ordinal);
        }

        private static int CountCheckers(BoardStateDto board, CheckerColor color)
        {
            var total = board.Points.Where(p => p.Owner == color).Sum(p => (int)p.Count);
            total += color == CheckerColor.White ? board.WhiteOnBar : board.BlackOnBar;
            total += color == CheckerColor.White ? board.WhiteBorneOff : board.BlackBorneOff;
            return total;
        }

        private static void AssertBoardsEqual(BoardStateDto expected, BoardStateDto actual)
        {
            Assert.Equal(expected.WhiteOnBar, actual.WhiteOnBar);
            Assert.Equal(expected.BlackOnBar, actual.BlackOnBar);
            Assert.Equal(expected.WhiteBorneOff, actual.WhiteBorneOff);
            Assert.Equal(expected.BlackBorneOff, actual.BlackBorneOff);

            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                Assert.Equal(expected.Points[i].Owner, actual.Points[i].Owner);
                Assert.Equal(expected.Points[i].Count, actual.Points[i].Count);
            }
        }
    }
}
