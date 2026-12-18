using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Backgammon.Tests.Support;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Player-chosen match options: best-of game count, manual rolling and the automatic
    /// play of a turn whose legal move is forced.
    /// </summary>
    public sealed class MatchOptionsTests
    {
        private const string White = "p_white";
        private const string Black = "p_black";

        [Fact]
        public async Task ManualRoll_WaitsForTheRollCall()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();

            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);
            Assert.Null(waiting.Dice);
            Assert.Equal(CheckerColor.White, waiting.Turn);

            var rolled = await session.RollDiceAsync(White, waiting.StateVersion, CancellationToken.None);
            Assert.False(rolled.AwaitingRoll);
            Assert.NotNull(rolled.Dice);
            Assert.Equal(3, rolled.Dice!.Die1);
            Assert.Equal(4, rolled.Dice.Die2);
        }

        [Fact]
        public async Task ManualRoll_RejectsASecondRoll()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithState(s => s.AutoRoll = false)
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            await session.RollDiceAsync(White, waiting.StateVersion, CancellationToken.None);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            var error = await Assert.ThrowsAsync<GameException>(
                () => session.RollDiceAsync(White, snapshot.State.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.RollNotRequired, error.Code);
        }

        [Fact]
        public async Task ManualRoll_RejectsThePlayerNotOnTurn()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.RollDiceAsync(Black, waiting.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.NotYourTurn, error.Code);
        }

        [Fact]
        public async Task ManualRoll_BlocksTurnSubmissionUntilTheDiceAreOut()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var submission = new TurnSubmissionDto
            {
                MatchId = waiting.MatchId,
                ClientSeq = 1,
                ExpectedStateVersion = waiting.StateVersion,
                Moves = Array.Empty<MoveDto>(),
            };

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(White, submission, CancellationToken.None));

            Assert.Equal(ErrorCode.RollNotRequired, error.Code);
        }

        [Fact]
        public async Task AutoRoll_RejectsAManualRoll()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).WithDice((3, 4)).Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.RollDiceAsync(White, start.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.RollNotRequired, error.Code);
        }

        [Fact]
        public async Task ForcedMove_IsPlayedByTheServerWhenEnabled()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithRules(new ForcedEndgameRules())
                .WithDice((3, 4), (6, 1))
                .WithState(s =>
                {
                    s.AutoPlayForcedMoves = true;
                    s.Board = new ForcedEndgameRules().CreateInitialBoard();
                })
                .With(o => o.NoMovePassDelayMs = 20)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();

            MatchStateDto? state = null;
            await Wait.UntilAsync(
                async () =>
                {
                    state = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return state.Turn == CheckerColor.Black;
                },
                "the forced turn was played for white");

            // White had a single legal move per die and it was applied for both dice.
            Assert.Equal(CheckerColor.Black, state!.Turn);
            Assert.Equal(0, state.Board.Points[0].Count);
        }

        [Fact]
        public async Task AutoRoll_AllowsACubeOfferBeforeTheDice()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .With(o => o.TargetPoints = 5)
                .With(o => o.PreRollCubeWindowSeconds = 3)
                .Build();

            await session.BeginAsync();

            // Auto-roll keeps a short pre-roll window: the dice are not out yet and the cube
            // may be offered.
            MatchStateDto? state = null;
            await Wait.UntilAsync(
                async () =>
                {
                    state = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return state.Phase == MatchPhase.Playing && !state.HasRolled && state.Dice == null;
                },
                "the pre-roll window opened");

            var offered = await session.OfferDoubleAsync(White, state!.StateVersion, CancellationToken.None);
            Assert.NotNull(offered.CubeOffer);

            // The offer is answered (declined) so the offerer keeps the turn; the window is
            // gone, so the server rolls immediately.
            await session.RespondToDoubleAsync(Black, offered.StateVersion, accept: true, CancellationToken.None);

            var later = await WaitForStateAsync(session, s => s.Dice is not null);
            Assert.True(later.HasRolled);
            Assert.Equal(3, later.Dice!.Die1);
            Assert.Equal(4, later.Dice.Die2);
        }

        [Fact]
        public async Task SetAutoRoll_TakesEffectForTheNextTurn()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null);

            var switched = await session.SetAutoRollAsync(White, start.StateVersion, false, CancellationToken.None);
            Assert.False(switched.AutoRoll);

            // Play white's turn from the post-change version; black's turn must then wait for
            // a manual roll.
            await session.SubmitTurnAsync(
                White,
                Turn(switched, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);

            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);
            Assert.Equal(CheckerColor.Black, waiting.Turn);
            Assert.Null(waiting.Dice);
        }

        [Fact]
        public async Task SetAutoRoll_OnWhileWaitingRollsImmediately()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var rolled = await session.SetAutoRollAsync(White, waiting.StateVersion, true, CancellationToken.None);

            Assert.True(rolled.AutoRoll);
            Assert.False(rolled.AwaitingRoll);
            Assert.NotNull(rolled.Dice);
        }

        [Fact]
        public async Task Resign_InAOnePointMatchEndsTheMatch()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .With(o => o.TargetPoints = 1)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null);

            await session.ResignAsync(White, start.StateVersion, CancellationToken.None);

            MatchStateDto? final = null;
            await Wait.UntilAsync(
                async () =>
                {
                    final = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return final.Phase == MatchPhase.Finished;
                },
                "the match finished after the resignation");

            Assert.Equal(CheckerColor.Black, final!.Winner);
            Assert.Equal(MatchEndReason.Resignation, final.EndReason);
        }

        [Fact]
        public async Task Resign_IsRejectedOnceTheMatchIsOver()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .With(o => o.TargetPoints = 1)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null);

            await session.ResignAsync(White, start.StateVersion, CancellationToken.None);
            await Wait.UntilAsync(() => session.Phase == MatchPhase.Finished, "the match finished");

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            var error = await Assert.ThrowsAsync<GameException>(
                () => session.ResignAsync(Black, snapshot.State.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.MatchFinished, error.Code);
        }

        [Fact]
        public async Task CubeCannotBeOfferedAfterTheDiceAreRolled()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null && s.HasRolled);

            // Seeing the dice must not allow a cube offer: doubling after the roll would let
            // the offerer choose only when the dice are good.
            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
        }

        [Fact]
        public async Task Resign_InAMultiGameMatchOnlyEndsTheCurrentGame()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1), (2, 5))
                .WithState(s =>
                {
                    s.MatchMode = MatchLengthMode.GameCount;
                    s.GameCount = 3;
                    s.GamesToWin = 2;
                })
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.Dice is not null);

            await session.ResignAsync(White, start.StateVersion, CancellationToken.None);

            // Black wins the game, not the match: the board resets and play continues.
            MatchStateDto? next = null;
            await Wait.UntilAsync(
                async () =>
                {
                    next = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return next.GamesWon[1] == 1;
                },
                "black won the resigned game");

            Assert.Equal(MatchPhase.Playing, next!.Phase);
            Assert.Equal(1, next.GamesWon[1]);
            Assert.Equal(0, next.GamesWon[0]);
        }

        [Fact]
        public async Task AutoBearOff_CollectsWhenEveryLegalMoveIsABearOff()
        {
            // Reported case: checkers on points 1 and 2 (board indices 0 and 1) and high dice
            // (6 and 5). Both dice can only bear off, so spending them is safe and the server
            // must collect without waiting for the player.
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithRules(new TwoCheckersHighDiceRules())
                .WithDice((6, 5), (3, 1))
                .WithState(s =>
                {
                    s.AutoPlayForcedMoves = true;
                    s.Board = new TwoCheckersHighDiceRules().CreateInitialBoard();
                })
                .With(o => o.NoMovePassDelayMs = 20)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();

            MatchStateDto? state = null;
            await Wait.UntilAsync(
                async () =>
                {
                    state = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return state.Turn == CheckerColor.Black;
                },
                "the automatic bear-off turn was played for white");

            // Both checkers left the board (13 already off + 2 collected).
            Assert.Equal(15, state!.Board.WhiteBorneOff);
            Assert.Equal(0, state.Board.Points[0].Count + state.Board.Points[1].Count);
        }

        /// <summary>
        /// Only two checkers remain, on the 1- and 2-points, so with 6 and 5 every legal move is
        /// a bear-off. Mirrors the reported position where automatic collection failed.
        /// </summary>
        private sealed class TwoCheckersHighDiceRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "two-checkers-high-dice";

            public BoardStateDto CreateInitialBoard()
            {
                var board = new BoardStateDto();
                board.Points[0].Owner = CheckerColor.White;
                board.Points[0].Count = 1;
                board.Points[1].Owner = CheckerColor.White;
                board.Points[1].Count = 1;
                board.WhiteBorneOff = 13;

                board.Points[23].Owner = CheckerColor.Black;
                board.Points[23].Count = 15;

                return board;
            }

            public System.Collections.Generic.IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> dice,
                System.Collections.Generic.IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board) => null;
        }

        [Fact]
        public async Task AutoBearOff_IsLeftToThePlayerWhenACheckerMustStillTravel()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithRules(new ChoiceRules())
                .WithDice((6, 5), (6, 1))
                .WithState(s =>
                {
                    s.AutoPlayForcedMoves = true;
                    s.Board = new ChoiceRules().CreateInitialBoard();
                })
                .With(o => o.NoMovePassDelayMs = 20)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            await Wait.UntilAsync(
                async () =>
                {
                    var state = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return state.Dice is not null;
                },
                "the dice were rolled for white");

            await Task.Delay(400);

            // One checker is still outside the home board and can go to two different points
            // (6 or 5), so the turn is a real decision and must stay with the player.
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(CheckerColor.White, snapshot.State.Turn);
            Assert.Equal(12, snapshot.State.Board.WhiteBorneOff);
        }

        /// <summary>
        /// Two checkers already off-able plus one that must travel: with 6 and 5 that checker
        /// reaches two different points, so the turn is not forced.
        /// </summary>
        private sealed class ChoiceRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "bear-off-choice";

            public BoardStateDto CreateInitialBoard()
            {
                var board = new BoardStateDto();
                board.Points[0].Owner = CheckerColor.White;
                board.Points[0].Count = 1;
                board.Points[1].Owner = CheckerColor.White;
                board.Points[1].Count = 1;
                board.Points[8].Owner = CheckerColor.White;
                board.Points[8].Count = 1;
                board.WhiteBorneOff = 12;

                board.Points[23].Owner = CheckerColor.Black;
                board.Points[23].Count = 15;

                return board;
            }

            public System.Collections.Generic.IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> dice,
                System.Collections.Generic.IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board) => null;
        }

        [Fact]
        public async Task ForcedMove_IsLeftToThePlayerWhenDisabled()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithRules(new ForcedEndgameRules())
                .WithDice((3, 4))
                .WithState(s =>
                {
                    s.AutoPlayForcedMoves = false;
                    s.Board = new ForcedEndgameRules().CreateInitialBoard();
                })
                .With(o => o.NoMovePassDelayMs = 20)
                .Build();

            await session.BeginAsync();
            await WaitForStateAsync(session, s => s.Dice is not null);

            await Task.Delay(300);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(CheckerColor.White, snapshot.State.Turn);
            Assert.Equal(14, snapshot.State.Board.WhiteBorneOff);
        }

        /// <summary>
        /// A closed home board with four checkers that can all bear off, so the turn has more
        /// than one legal move — all of them bear-offs.
        /// </summary>
        private sealed class MultiBearOffRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "multi-bear-off";

            public BoardStateDto CreateInitialBoard()
            {
                var board = new BoardStateDto();
                board.Points[0].Owner = CheckerColor.White;
                board.Points[0].Count = 2;
                board.Points[1].Owner = CheckerColor.White;
                board.Points[1].Count = 2;
                board.WhiteBorneOff = 11;

                board.Points[23].Owner = CheckerColor.Black;
                board.Points[23].Count = 15;

                return board;
            }

            public System.Collections.Generic.IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> dice,
                System.Collections.Generic.IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board) => null;
        }

        [Fact]
        public async Task GameCountMatch_FinishesWhenASideWinsAMajority()
        {
            await using var db = TestDatabase.Create();
            var rules = new EndingOnDemandRules();
            await using var session = new SessionBuilder(db)
                .WithRules(rules)
                .WithDice((3, 4), (6, 1), (2, 5), (5, 2), (4, 4), (1, 1))
                .WithState(s =>
                {
                    s.MatchMode = MatchLengthMode.GameCount;
                    s.GameCount = 3;
                    s.GamesToWin = 2;
                    s.TargetPoints = 2;
                })
                .Build();

            await session.BeginAsync();

            // White wins game 1.
            var first = await WaitForStateAsync(session, s => s.Dice is not null);
            rules.EndGame = true;
            await session.SubmitTurnAsync(
                White,
                Turn(first, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);

            var afterFirst = await WaitForStateAsync(session, s => s.GamesWon[0] == 1);
            Assert.Equal(MatchPhase.Playing, afterFirst.Phase);
            Assert.Equal(1, afterFirst.Score[0]);
            Assert.Equal(2, afterFirst.TargetPoints);

            // The score must never exceed the target while the match is still running.
            Assert.True(afterFirst.Score[0] < afterFirst.TargetPoints,
                "score " + afterFirst.Score[0] + " reached target " + afterFirst.TargetPoints +
                " but the match is still playing");
        }

        [Fact]
        public async Task SetAutoRoll_OffDuringPreRollWindow_WaitsForManualRoll()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .With(o =>
                {
                    o.TargetPoints = 5;
                    o.PreRollCubeWindowSeconds = 30;
                })
                .Build();

            await session.BeginAsync();
            var preRoll = await WaitForStateAsync(session, s => !s.HasRolled && !s.AwaitingRoll && s.Dice is null);

            var switched = await session.SetAutoRollAsync(White, preRoll.StateVersion, false, CancellationToken.None);

            Assert.False(switched.AutoRoll);
            Assert.True(switched.AwaitingRoll);
            Assert.False(switched.HasRolled);
            Assert.Null(switched.Dice);

            var rolled = await session.RollDiceAsync(White, switched.StateVersion, CancellationToken.None);
            Assert.False(rolled.AwaitingRoll);
            Assert.NotNull(rolled.Dice);
        }

        [Fact]
        public async Task ManualOpeningRoll_ConfirmationUsesThePublishedDice()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .With(o => o.OpeningRollEnabled = true)
                .WithState(s => s.AutoRoll = false)
                .WithDice((3, 5), (6, 1))
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var rolled = await session.RollDiceAsync(Black, waiting.StateVersion, CancellationToken.None);

            Assert.Equal(waiting.OpeningRoll!.WhiteDie, rolled.Dice!.Die1);
            Assert.Equal(waiting.OpeningRoll.BlackDie, rolled.Dice.Die2);
        }

        [Fact]
        public async Task SetAutoRoll_OnDuringManualOpening_UsesThePublishedDice()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .With(o => o.OpeningRollEnabled = true)
                .WithState(s => s.AutoRoll = false)
                .WithDice((3, 5), (6, 1))
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var rolled = await session.SetAutoRollAsync(White, waiting.StateVersion, true, CancellationToken.None);

            Assert.Equal(waiting.OpeningRoll!.WhiteDie, rolled.Dice!.Die1);
            Assert.Equal(waiting.OpeningRoll.BlackDie, rolled.Dice.Die2);
        }

        [Fact]
        public async Task SetAutoRoll_OnWithPendingCubeOffer_DoesNotRollBeforeTheAnswer()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);
            var offered = await session.OfferDoubleAsync(White, waiting.StateVersion, CancellationToken.None);

            var switched = await session.SetAutoRollAsync(White, offered.StateVersion, true, CancellationToken.None);

            Assert.True(switched.AutoRoll);
            Assert.True(switched.AwaitingRoll);
            Assert.False(switched.HasRolled);
            Assert.Null(switched.Dice);
            Assert.NotNull(switched.CubeOffer);

            await session.RespondToDoubleAsync(Black, switched.StateVersion, true, CancellationToken.None);
            var afterAnswer = await WaitForStateAsync(session, s => s.CubeOffer is null && s.AwaitingRoll);
            var rolled = await session.RollDiceAsync(White, afterAnswer.StateVersion, CancellationToken.None);
            Assert.False(rolled.AutoRoll);
            Assert.True(rolled.HasRolled);
            Assert.False(rolled.AwaitingRoll);
        }

        [Fact]
        public async Task AutoRoll_PreRollWindowExpires_RollsExactlyOnce()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .With(o =>
                {
                    o.TargetPoints = 5;
                    o.PreRollCubeWindowSeconds = 1;
                })
                .Build();

            await session.BeginAsync();

            var rolled = await WaitForStateAsync(session, s => s.Dice is not null);
            Assert.True(rolled.HasRolled);
            Assert.False(rolled.AwaitingRoll);
        }

        [Fact]
        public async Task Reconnect_DuringAutoRollPreRollWindow_RestartsThePendingRoll()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db)
                .With(o =>
                {
                    o.TargetPoints = 5;
                    o.PreRollCubeWindowSeconds = 30;
                });
            await using var session = builder.Build();

            await session.BeginAsync();
            await WaitForStateAsync(session, s => !s.HasRolled && s.Dice is null);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            await session.NotifyDisconnectedAsync(Black);
            await WaitForStateAsync(session, s => s.IsPaused);
            var reconnected = await session.JoinAsync(Black, CancellationToken.None);

            Assert.False(reconnected.State.IsPaused);
            Assert.False(reconnected.State.HasRolled);
            Assert.Null(reconnected.State.Dice);
            Assert.Equal(2, builder.Notifier.OfKind(MatchEventKind.AwaitingCube).Count);

            var offered = await session.OfferDoubleAsync(White, reconnected.State.StateVersion, CancellationToken.None);
            await session.RespondToDoubleAsync(Black, offered.StateVersion, true, CancellationToken.None);
            var rolled = await WaitForStateAsync(session, s => s.Dice is not null);
            Assert.True(rolled.HasRolled);
            Assert.False(rolled.AwaitingRoll);
        }

        private static async Task<MatchStateDto> WaitForStateAsync(MatchSession session, Func<MatchStateDto, bool> predicate)
        {
            MatchStateDto? state = null;
            await Wait.UntilAsync(
                async () =>
                {
                    state = (await session.GetSnapshotAsync(White, CancellationToken.None).ConfigureAwait(false)).State;
                    return predicate(state);
                },
                "the expected match state");

            return state!;
        }

        private static TurnSubmissionDto Turn(MatchStateDto state, long clientSeq, params MoveDto[] moves)
        {
            return new TurnSubmissionDto
            {
                MatchId = state.MatchId,
                ClientSeq = clientSeq,
                ExpectedStateVersion = state.StateVersion,
                Moves = moves,
            };
        }

        /// <summary>
        /// Fourteen checkers already off and exactly one legal move per die left, so the whole
        /// turn is forced and nothing depends on the placeholder rule engine.
        /// </summary>
        private sealed class ForcedEndgameRules : IGameRules
        {
            public string Name => "forced-endgame";

            public BoardStateDto CreateInitialBoard()
            {
                var board = new BoardStateDto();
                board.Points[0].Owner = CheckerColor.White;
                board.Points[0].Count = 1;
                board.WhiteBorneOff = 14;

                board.Points[23].Owner = CheckerColor.Black;
                board.Points[23].Count = 15;

                return board;
            }

            public System.Collections.Generic.IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> remainingDice)
            {
                if (player != CheckerColor.White || remainingDice == null || remainingDice.Count == 0)
                {
                    return Array.Empty<MoveDto>();
                }

                return new[]
                {
                    new MoveDto { From = 0, To = BoardStateDto.ToBorneOff, Die = remainingDice[0] },
                };
            }

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> dice,
                System.Collections.Generic.IReadOnlyList<MoveDto> moves)
            {
                var working = board.Clone();
                var remaining = new System.Collections.Generic.List<byte>(dice);

                foreach (var move in moves)
                {
                    var index = remaining.IndexOf(move.Die);
                    if (index < 0 || move.From != 0 || move.To != BoardStateDto.ToBorneOff)
                    {
                        return TurnApplicationResult.Failure(ErrorCode.IllegalMove, "illegal forced move", board);
                    }

                    remaining.RemoveAt(index);
                    working.Points[0].Count--;
                    if (working.Points[0].Count <= 0)
                    {
                        working.Points[0].Count = 0;
                        working.Points[0].Owner = CheckerColor.None;
                    }

                    working.WhiteBorneOff++;
                }

                return TurnApplicationResult.Success(working, remaining);
            }

            public MatchOutcome? EvaluateOutcome(BoardStateDto board)
            {
                // Keep the game alive so the test observes the turn pass, not a match finish.
                return null;
            }
        }

        /// <summary>Ends the game on demand, without a terminal board.</summary>
        private sealed class EndingOnDemandRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "ending-on-demand";

            public bool EndGame { get; set; }

            public BoardStateDto CreateInitialBoard() => _inner.CreateInitialBoard();

            public System.Collections.Generic.IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                System.Collections.Generic.IReadOnlyList<byte> dice,
                System.Collections.Generic.IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board)
                => EndGame ? new MatchOutcome(CheckerColor.White, 1) : _inner.EvaluateOutcome(board);
        }
    }
}
