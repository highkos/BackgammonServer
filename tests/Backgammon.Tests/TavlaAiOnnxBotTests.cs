#if TAVLAI_ONNX
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Rules;
using Backgammon.Rules.TavlaAI;

namespace Backgammon.Tests
{
    /// <summary>
    /// Verifies that the server bot is the same player as the offline client: the ONNX
    /// policy/value network driven by <c>BackgammonSearch</c>, not the pip heuristic.
    /// </summary>
    public sealed class TavlaAiOnnxBotTests
    {
        private static readonly IGameRules Rules = new TavlaAiGameRules();

        private static string ModelPath
        {
            get { return Path.Combine(AppContext.BaseDirectory, "models", "model.onnx"); }
        }

        private static string BearoffPath
        {
            get { return Path.Combine(AppContext.BaseDirectory, "models", "bearoff1_v1.bin"); }
        }

        [Fact]
        public void ModelFile_IsDeployedNextToTheServer()
        {
            Assert.True(File.Exists(ModelPath), "ONNX model missing at " + ModelPath);
            Assert.True(new FileInfo(ModelPath).Length > 100_000, "ONNX model looks truncated.");
        }

        [Fact]
        public void CreateBot_WithModel_ReturnsTheOnnxSearchBrain()
        {
            var bot = TavlaAiRulesProvider.CreateBot(ModelPath, BearoffPath, out var fallbackReason);

            Assert.Null(fallbackReason);
            var search = Assert.IsType<TavlaAiSearchBotBrain>(bot);
            Assert.NotNull(search.Model);
            Assert.StartsWith("tavlaai-onnx-search", search.Name, StringComparison.Ordinal);
        }

        [Fact]
        public void CreateBot_WithoutModel_FallsBackToTheHeuristic()
        {
            var bot = TavlaAiRulesProvider.CreateBot(null, null, out var fallbackReason);

            Assert.NotNull(fallbackReason);
            Assert.IsType<TavlaAiBotBrain>(bot);
            Assert.Contains("heuristic", bot.Name, StringComparison.Ordinal);
        }

        [Fact]
        public void CreateBot_WithMissingFile_FallsBackToTheHeuristic()
        {
            var missing = Path.Combine(AppContext.BaseDirectory, "models", "does-not-exist.onnx");

            var bot = TavlaAiRulesProvider.CreateBot(missing, null, out var fallbackReason);

            Assert.NotNull(fallbackReason);
            Assert.IsType<TavlaAiBotBrain>(bot);
        }

        [Fact]
        public async Task OnnxBrain_PlaysATurnTheRulesAccept()
        {
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();
            byte[] dice = { 3, 1 };

            var moves = await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, CancellationToken.None);

            Assert.NotEmpty(moves);
            var applied = Rules.ApplyTurn(board, CheckerColor.White, dice, moves);
            Assert.True(applied.IsValid, "Bot produced an illegal turn: " + applied.ErrorDetail);
        }

        [Fact]
        public async Task OnnxBrain_IsDeterministic()
        {
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();
            byte[] dice = { 6, 5 };

            var first = await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, CancellationToken.None);
            var second = await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, CancellationToken.None);

            Assert.Equal(Describe(first), Describe(second));
        }

        [Fact]
        public async Task OnnxBrain_DoesNotMutateTheInputBoard()
        {
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();
            var before = DescribeBoard(board);
            byte[] dice = { 4, 2 };

            await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, CancellationToken.None);

            Assert.Equal(before, DescribeBoard(board));
        }

        [Fact]
        public async Task OnnxBrain_AcceptsTheMatchContext()
        {
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();
            byte[] dice = { 5, 2 };
            var match = new MatchStateDto
            {
                MatchId = "test",
                Score = new[] { 4, 4 },
                TargetPoints = 5,
            };

            var moves = await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, match, CancellationToken.None);

            Assert.NotEmpty(moves);
            var applied = Rules.ApplyTurn(board, CheckerColor.White, dice, moves);
            Assert.True(applied.IsValid, "Bot produced an illegal turn: " + applied.ErrorDetail);
        }

        [Fact]
        public async Task OnnxBrain_SurvivesAScorePastThePointTarget()
        {
            // Best-of mode can push the point score past the point target (e.g. 3 games won in
            // a 2-point match). The vectorizer rejects "away <= 0", so the adapter must clamp
            // the context instead of letting the bot fail and play an empty turn.
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();
            byte[] dice = { 5, 2 };
            var match = new MatchStateDto
            {
                MatchId = "test",
                Score = new[] { 4, 4 },
                TargetPoints = 2,
            };

            var moves = await bot.ChooseTurnAsync(board, CheckerColor.White, dice, Rules, match, CancellationToken.None);

            Assert.NotEmpty(moves);
            var applied = Rules.ApplyTurn(board, CheckerColor.White, dice, moves);
            Assert.True(applied.IsValid, "Bot produced an illegal turn: " + applied.ErrorDetail);
        }

        [Fact]
        public async Task OnnxBrain_ReturnsEmptyTurnWhenNoDiceRemain()
        {
            using var bot = new TavlaAiSearchBotBrain(ModelPath, BearoffPath);
            var board = Rules.CreateInitialBoard();

            var moves = await bot.ChooseTurnAsync(board, CheckerColor.White, Array.Empty<byte>(), Rules,
                                                 CancellationToken.None);

            Assert.Empty(moves);
        }

        private static string Describe(IReadOnlyList<MoveDto> moves)
        {
            return string.Join(";", moves.Select(m => m.From + ">" + m.To + "/" + m.Die));
        }

        private static string DescribeBoard(BoardStateDto board)
        {
            var parts = new List<string>(BoardStateDto.PointCount + 4);
            for (var i = 0; i < BoardStateDto.PointCount; i++)
            {
                parts.Add(board.Points[i].Owner + ":" + board.Points[i].Count);
            }

            parts.Add("bar " + board.WhiteOnBar + "/" + board.BlackOnBar);
            parts.Add("off " + board.WhiteBorneOff + "/" + board.BlackBorneOff);
            return string.Join("|", parts);
        }
    }
}
#endif
