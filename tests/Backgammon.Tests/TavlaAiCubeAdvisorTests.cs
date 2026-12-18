#if TAVLAI_ONNX
using System;
using System.IO;
using Backgammon.Contracts.Dto;
using Backgammon.Rules;
using Backgammon.Rules.TavlaAI;

namespace Backgammon.Tests
{
    /// <summary>
    /// Verifies that the server's doubling-cube decisions come from the engine's trained cube
    /// network, not from the pip heuristic, and that the network is really loaded.
    /// </summary>
    public sealed class TavlaAiCubeAdvisorTests
    {
        private static readonly IGameRules Rules = new TavlaAiGameRules();

        private static string CubeModelPath
        {
            get { return Path.Combine(AppContext.BaseDirectory, "models", "cube.onnx"); }
        }

        [Fact]
        public void CubeModel_IsDeployedNextToTheServer()
        {
            Assert.True(File.Exists(CubeModelPath), "Cube ONNX model missing at " + CubeModelPath);
            Assert.True(new FileInfo(CubeModelPath).Length > 100_000, "Cube ONNX model looks truncated.");
        }

        [Fact]
        public void CreateCubeAdvisor_WithModel_ReturnsTheOnnxAdvisor()
        {
            var advisor = TavlaAiRulesProvider.CreateCubeAdvisor(CubeModelPath, out var fallbackReason);

            Assert.Null(fallbackReason);
            var onnx = Assert.IsType<TavlaAiCubeAdvisor>(advisor);
            Assert.NotNull(onnx.Handle);
            Assert.StartsWith("tavlaai-onnx-cube", onnx.Name, StringComparison.Ordinal);
        }

        [Fact]
        public void CreateCubeAdvisor_WithoutModel_FallsBackToTheHeuristic()
        {
            var advisor = TavlaAiRulesProvider.CreateCubeAdvisor(null, out var fallbackReason);

            Assert.NotNull(fallbackReason);
            Assert.IsType<HeuristicCubeAdvisor>(advisor);
        }

        [Fact]
        public void CreateCubeAdvisor_WithMissingFile_FallsBackToTheHeuristic()
        {
            var missing = Path.Combine(AppContext.BaseDirectory, "models", "no-cube.onnx");

            var advisor = TavlaAiRulesProvider.CreateCubeAdvisor(missing, out var fallbackReason);

            Assert.NotNull(fallbackReason);
            Assert.IsType<HeuristicCubeAdvisor>(advisor);
        }

        [Fact]
        public void Advisor_DoesNotOfferWhenTheCubeIsDead()
        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();

            // 1-point match: the cube is dead from the start.
            var state = Match(1, 0, 0, cubeValue: 1);

            var advice = advisor.AdviseOffer(board, state, CheckerColor.White);

            Assert.False(advice.ShouldOffer);
        }

        [Fact]
        public void Advisor_DoesNotOfferInTheCrawfordGame()
        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();
            var state = Match(5, 4, 0, cubeValue: 1);
            state.IsCrawfordGame = true;

            var advice = advisor.AdviseOffer(board, state, CheckerColor.White);

            Assert.False(advice.ShouldOffer);
        }

        [Fact]
        public void Advisor_IsDeterministic()
        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();
            var state = Match(5, 0, 0, cubeValue: 1);

            var first = advisor.AdviseOffer(board, state, CheckerColor.White);
            var second = advisor.AdviseOffer(board, state, CheckerColor.White);

            Assert.Equal(first.ShouldOffer, second.ShouldOffer);
            Assert.Equal(first.ShouldTake, second.ShouldTake);
        }

        [Fact]
        public void Advisor_DoesNotMutateTheInputBoard()
        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();
            var before = DescribeBoard(board);
            var state = Match(5, 0, 0, cubeValue: 1);

            advisor.AdviseOffer(board, state, CheckerColor.White);

            Assert.Equal(before, DescribeBoard(board));
        }

        [Fact]
        public void Advisor_AnswersATakeQuestionForTheResponder()        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();
            var state = Match(5, 0, 0, cubeValue: 1);

            // Black is not on turn, yet the take question must still be answered.
            var take = advisor.ShouldTake(board, state, CheckerColor.Black);

            Assert.IsType<bool>(take); // a decision was produced without throwing
        }

        [Fact]
        public void Advisor_SurvivesAScorePastThePointTarget()
        {
            using var advisor = new TavlaAiCubeAdvisor(CubeModelPath);
            var board = Rules.CreateInitialBoard();

            // Best-of mode: 3 games won in a 2-point match.
            var state = Match(2, 3, 0, cubeValue: 1);

            var advice = advisor.AdviseOffer(board, state, CheckerColor.White);

            // A decision is produced without the vectorizer rejecting the context.
            Assert.IsType<bool>(advice.ShouldOffer);
        }

        [Fact]
        public void HeuristicFallback_OffersWithABigPipLead()
        {
            var advisor = new HeuristicCubeAdvisor();
            var board = Rules.CreateInitialBoard();

            // White's checkers moved far home, black's still on the starting points.
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                board.Points[i].Owner = CheckerColor.None;
                board.Points[i].Count = 0;
            }

            // White is almost home; black is still deep in its own half.
            board.Points[0].Owner = CheckerColor.White;
            board.Points[0].Count = 15;
            board.Points[12].Owner = CheckerColor.Black;
            board.Points[12].Count = 15;

            var state = Match(5, 0, 0, cubeValue: 1);
            var advice = advisor.AdviseOffer(board, state, CheckerColor.White);

            Assert.True(advice.ShouldOffer);
        }

        private static MatchStateDto Match(int target, int whiteScore, int blackScore, int cubeValue)
        {
            return new MatchStateDto
            {
                MatchId = "cube-test",
                Phase = MatchPhase.Playing,
                Turn = CheckerColor.White,
                TargetPoints = target,
                Score = new[] { whiteScore, blackScore },
                CubeValue = cubeValue,
                CubeOwner = CheckerColor.None,
            };
        }

        private static string DescribeBoard(BoardStateDto board)
        {
            var parts = new string[BoardStateDto.PointCount];
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                parts[i] = board.Points[i].Owner + ":" + board.Points[i].Count;
            }

            return string.Join("|", parts);
        }
    }
}
#endif
