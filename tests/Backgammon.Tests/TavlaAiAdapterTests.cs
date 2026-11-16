#if TAVLAI_ENGINE
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Rules;
using Backgammon.Rules.TavlaAI;

namespace Backgammon.Tests
{
    /// <summary>
    /// Adapter-specific tests: the coordinate mapping, the bar/bear-off sentinels and the
    /// engine behaviours the generic conformance suite cannot express.
    /// </summary>
    public sealed class TavlaAiAdapterTests
    {
        private static readonly IGameRules Rules = new TavlaAiGameRules();

        // ---------------------------------------------------------------------
        // Coordinate mapping
        // ---------------------------------------------------------------------

        [Fact]
        public void InitialBoard_IsTheStandardOpeningPosition()
        {
            var board = Rules.CreateInitialBoard();

            // White: 24-point 2, 13-point 5, 8-point 3, 6-point 5 (DTO index = standard - 1).
            AssertPoint(board, 23, CheckerColor.White, 2);
            AssertPoint(board, 12, CheckerColor.White, 5);
            AssertPoint(board, 7, CheckerColor.White, 3);
            AssertPoint(board, 5, CheckerColor.White, 5);

            // Black: 1-point 2, 12-point 5, 17-point 3, 19-point 5.
            AssertPoint(board, 0, CheckerColor.Black, 2);
            AssertPoint(board, 11, CheckerColor.Black, 5);
            AssertPoint(board, 16, CheckerColor.Black, 3);
            AssertPoint(board, 18, CheckerColor.Black, 5);

            Assert.Equal(0, board.WhiteOnBar);
            Assert.Equal(0, board.BlackOnBar);
            Assert.Equal(0, board.WhiteBorneOff);
            Assert.Equal(0, board.BlackBorneOff);
        }

        [Fact]
        public void Mapper_RoundTripsEveryPoint()
        {
            var board = EmptyBoard();
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                board.Points[i].Owner = i % 2 == 0 ? CheckerColor.White : CheckerColor.Black;
                board.Points[i].Count = (sbyte)((i % 5) + 1);
            }

            board.WhiteOnBar = 3;
            board.BlackOnBar = 4;
            board.WhiteBorneOff = 5;
            board.BlackBorneOff = 6;

            var state = TavlaAiBoardMapper.FromDto(board, CheckerColor.White);
            var roundTripped = TavlaAiBoardMapper.ToDto(state);

            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                Assert.Equal(board.Points[i].Owner, roundTripped.Points[i].Owner);
                Assert.Equal(board.Points[i].Count, roundTripped.Points[i].Count);
            }

            Assert.Equal(3, roundTripped.WhiteOnBar);
            Assert.Equal(4, roundTripped.BlackOnBar);
            Assert.Equal(5, roundTripped.WhiteBorneOff);
            Assert.Equal(6, roundTripped.BlackBorneOff);
        }

        [Fact]
        public void Mapper_MirrorsThePointNumbering()
        {
            // DTO index 0 is white's 1-point, which the engine calls point 24.
            Assert.Equal(24, TavlaAiBoardMapper.ToTavlaPoint(0));
            Assert.Equal(1, TavlaAiBoardMapper.ToTavlaPoint(23));
            Assert.Equal(0, TavlaAiBoardMapper.ToDtoIndex(24));
            Assert.Equal(23, TavlaAiBoardMapper.ToDtoIndex(1));
        }

        [Fact]
        public void Mapper_RejectsAMalformedBoard()
        {
            var board = new BoardStateDto { Points = new PointDto[10] };

            Assert.Throws<ArgumentException>(() => TavlaAiBoardMapper.FromDto(board, CheckerColor.White));
        }

        [Fact]
        public void Mapper_RejectsNullArguments()
        {
            Assert.Throws<ArgumentNullException>(() => TavlaAiBoardMapper.FromDto(null!, CheckerColor.White));
            Assert.Throws<ArgumentNullException>(() => TavlaAiBoardMapper.ToDto(null!));
        }

        // ---------------------------------------------------------------------
        // Bar and bear-off
        // ---------------------------------------------------------------------

        [Fact]
        public void LegalMoves_FromTheBarAreAllBarEntries()
        {
            var board = EmptyBoard();
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 14;
            board.WhiteOnBar = 1;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 15;

            var moves = Rules.GetLegalMoves(board, CheckerColor.White, new byte[] { 3 });

            Assert.NotEmpty(moves);
            Assert.All(moves, m => Assert.Equal(BoardStateDto.FromBar, m.From));
            Assert.All(moves, m => Assert.Equal(21, m.To));
        }

        [Fact]
        public void ApplyTurn_RejectsAPointMoveWhileTheBarIsOccupied()
        {
            var board = EmptyBoard();
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 14;
            board.WhiteOnBar = 1;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 15;

            var applied = Rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 3 },
                new[] { new MoveDto { From = 0, To = 3, Die = 3 } });

            Assert.False(applied.IsValid);
        }

        [Fact]
        public void ApplyTurn_HitsABlotAndSendsItToTheBar()
        {
            var board = EmptyBoard();
            board.Points[10].Owner = CheckerColor.White;
            board.Points[10].Count = 1;
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 14;
            board.Points[7].Owner = CheckerColor.Black;
            board.Points[7].Count = 1;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 14;

            var applied = Rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 3 },
                new[] { new MoveDto { From = 10, To = 7, Die = 3 } });

            Assert.True(applied.IsValid, applied.ErrorDetail);
            Assert.Equal(CheckerColor.White, applied.Board.Points[7].Owner);
            Assert.Equal(1, applied.Board.Points[7].Count);
            Assert.Equal(1, applied.Board.BlackOnBar);
            Assert.Equal(0, applied.Board.Points[10].Count);
        }

        [Fact]
        public void ApplyTurn_BearsOffWhenAllCheckersAreHome()
        {
            var board = EmptyBoard();
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 15;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 15;

            var applied = Rules.ApplyTurn(
                board,
                CheckerColor.White,
                new byte[] { 1 },
                new[] { new MoveDto { From = 0, To = BoardStateDto.ToBorneOff, Die = 1 } });

            Assert.True(applied.IsValid, applied.ErrorDetail);
            Assert.Equal(1, applied.Board.WhiteBorneOff);
            Assert.Equal(14, applied.Board.Points[0].Count);
        }

        [Fact]
        public void EvaluateOutcome_ReportsTheMarsMultiplier()
        {
            var board = EmptyBoard();
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 15;
            board.WhiteBorneOff = 15;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 15;

            var outcome = Rules.EvaluateOutcome(board);

            Assert.NotNull(outcome);
            Assert.Equal(CheckerColor.White, outcome!.Winner);
            Assert.Equal(2, outcome.Points);
        }

        // ---------------------------------------------------------------------
        // Bot
        // ---------------------------------------------------------------------

        [Fact]
        public async Task Bot_BearsOffWhenThatIsTheOnlyLegalMove()
        {
            var board = EmptyBoard();
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 15;
            board.Points[23].Owner = CheckerColor.Black;
            board.Points[23].Count = 15;

            var bot = new TavlaAiBotBrain();
            var turn = await bot.ChooseTurnAsync(
                board,
                CheckerColor.White,
                new byte[] { 1 },
                Rules,
                CancellationToken.None);

            Assert.Single(turn);
            Assert.Equal(BoardStateDto.ToBorneOff, turn[0].To);
        }

        [Fact]
        public async Task Bot_PassesWhenEveryEntryIsBlocked()
        {
            var board = EmptyBoard();
            board.WhiteOnBar = 15;
            for (var i = 18; i <= 23; i++)
            {
                board.Points[i].Owner = CheckerColor.Black;
                board.Points[i].Count = 2;
            }

            board.Points[0].Owner = CheckerColor.Black;
            board.Points[0].Count = 3;

            var bot = new TavlaAiBotBrain();
            var turn = await bot.ChooseTurnAsync(
                board,
                CheckerColor.White,
                new byte[] { 3, 4 },
                Rules,
                CancellationToken.None);

            Assert.Empty(turn);
        }

        [Fact]
        public void Bot_NameIncludesTheScorer()
        {
            Assert.Equal("tavlaai-heuristic-pip-v1", new TavlaAiBotBrain().Name);
        }

        [Fact]
        public void Bot_RejectsANullScorer()
        {
            Assert.Throws<ArgumentNullException>(() => new TavlaAiBotBrain(null!));
        }

        // ---------------------------------------------------------------------
        // Provider
        // ---------------------------------------------------------------------

        [Fact]
        public void Provider_IsAvailableAndCreatesTheEngineTypes()
        {
            Assert.True(TavlaAiRulesProvider.IsAvailable);
            Assert.IsType<TavlaAiGameRules>(TavlaAiRulesProvider.CreateRules());
            Assert.IsType<TavlaAiBotBrain>(TavlaAiRulesProvider.CreateBot());
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static BoardStateDto EmptyBoard()
        {
            return new BoardStateDto();
        }

        private static void AssertPoint(BoardStateDto board, int index, CheckerColor owner, int count)
        {
            Assert.Equal(owner, board.Points[index].Owner);
            Assert.Equal(count, board.Points[index].Count);
        }
    }
}
#endif
