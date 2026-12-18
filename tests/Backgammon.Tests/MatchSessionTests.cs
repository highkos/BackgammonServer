using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Backgammon.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Backgammon.Tests
{
    /// <summary>
    /// Unit tests for the authoritative match actor. They drive the real
    /// <see cref="MatchSession"/> with a manual clock, a fixed dice roller and a
    /// recording notifier, so every assertion is about server behaviour only.
    /// </summary>
    public sealed class MatchSessionTests
    {
        private const string White = "p_white";
        private const string Black = "p_black";

        [Fact]
        public async Task Begin_RollsTheOpeningAndStartsTheHigherDie()
        {
            await using var db = TestDatabase.Create();
            // Opening: white rolls 3, black rolls 5 -> black starts and plays 3 and 5.
            await using var session = new SessionBuilder(db)
                .With(o => o.OpeningRollEnabled = true)
                .WithDice((3, 5))
                .Build();

            await session.BeginAsync();
            await Wait.UntilAsync(() => session.StateVersion > 0, "the opening turn started");

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(MatchPhase.Playing, snapshot.State.Phase);
            Assert.Equal(CheckerColor.Black, snapshot.State.Turn);
            Assert.NotNull(snapshot.State.OpeningRoll);
            Assert.Equal(3, snapshot.State.OpeningRoll!.WhiteDie);
            Assert.Equal(5, snapshot.State.OpeningRoll.BlackDie);
            Assert.Equal(CheckerColor.Black, snapshot.State.OpeningRoll.StartingSide);

            // The opening dice are the starter's first turn.
            Assert.NotNull(snapshot.State.Dice);
            Assert.Equal(3, snapshot.State.Dice!.Die1);
            Assert.Equal(5, snapshot.State.Dice.Die2);
            Assert.True(snapshot.YouAreWhite);
        }

        [Fact]
        public async Task Begin_RepeatsTheOpeningRollOnADouble()
        {
            await using var db = TestDatabase.Create();
            // 4-4 is a tie: the server rolls again and 2-6 decides for black.
            await using var session = new SessionBuilder(db)
                .With(o => o.OpeningRollEnabled = true)
                .WithDice((4, 4), (2, 6))
                .Build();

            await session.BeginAsync();
            await Wait.UntilAsync(() => session.StateVersion > 0, "the opening turn started");

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(CheckerColor.Black, snapshot.State.Turn);
            Assert.Equal(2, snapshot.State.OpeningRoll!.WhiteDie);
            Assert.Equal(6, snapshot.State.OpeningRoll.BlackDie);
        }

        [Fact]
        public async Task Begin_WhiteStartsWhenWhiteRollsHigher()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .With(o => o.OpeningRollEnabled = true)
                .WithDice((6, 2))
                .Build();

            await session.BeginAsync();
            await Wait.UntilAsync(() => session.StateVersion > 0, "the opening turn started");

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(CheckerColor.White, snapshot.State.Turn);
            Assert.Equal(CheckerColor.White, snapshot.State.OpeningRoll!.StartingSide);
            Assert.Equal(6, snapshot.State.Dice!.Die1);
        }

        [Fact]
        public async Task SubmitTurn_AppliesTheTurnAndPassesTheDice()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).WithDice((3, 4), (6, 1)).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var result = await session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }), CancellationToken.None);

            Assert.False(result.WasDuplicate);
            Assert.Equal(4, result.State.Board.Points[11].Count);
            Assert.Equal(1, result.State.Board.Points[8].Count);

            // The turn result reflects the state right after the move; the next turn's
            // dice arrive with the following TurnStarted event.
            var next = await WaitForTurnAsync(session, CheckerColor.Black);
            Assert.Equal(6, next.Dice!.Die1);
            Assert.Equal(1, next.Dice.Die2);
        }

        [Fact]
        public async Task SubmitTurn_RejectsThePlayerWhoIsNotOnTurn()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(Black, Turn(start, 1, new MoveDto { From = 12, To = 9, Die = 3 }), CancellationToken.None));

            Assert.Equal(ErrorCode.NotYourTurn, error.Code);
        }

        [Fact]
        public async Task SubmitTurn_RejectsAnIllegalMove()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).WithDice((3, 4)).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 9, Die = 3 }), CancellationToken.None));

            Assert.Equal(ErrorCode.IllegalMove, error.Code);
            Assert.Equal(start.StateVersion, session.StateVersion);
        }

        [Fact]
        public async Task SubmitTurn_RejectsAStaleStateVersionAndPushesAResync()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db).WithDice((3, 4));
            await using var session = builder.Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var submission = Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 });
            submission.ExpectedStateVersion = start.StateVersion - 1;

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(White, submission, CancellationToken.None));

            Assert.Equal(ErrorCode.StaleStateVersion, error.Code);
            Assert.Single(builder.Notifier.OfKind(MatchEventKind.StateResync));
        }

        [Fact]
        public async Task SubmitTurn_IsIdempotentForARepeatedClientSeq()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).WithDice((3, 4), (6, 1)).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var submission = Turn(start, 7, new MoveDto { From = 11, To = 8, Die = 3 });
            var first = await session.SubmitTurnAsync(White, submission, CancellationToken.None);
            var versionAfterFirst = session.StateVersion;

            var second = await session.SubmitTurnAsync(White, submission, CancellationToken.None);

            Assert.False(first.WasDuplicate);
            Assert.True(second.WasDuplicate);
            Assert.Equal(versionAfterFirst, session.StateVersion);
            Assert.Equal(4, second.State.Board.Points[11].Count);
        }

        [Fact]
        public async Task Disconnect_PausesTheMatchAndRejectsTurns()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            await session.NotifyDisconnectedAsync(Black);
            await Wait.UntilAsync(() => IsPausedAsync(session), "the match paused");

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }), CancellationToken.None));

            Assert.Equal(ErrorCode.OpponentDisconnected, error.Code);
        }

        [Fact]
        public async Task Reconnect_ResumesThePausedMatch()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            await session.NotifyDisconnectedAsync(Black);
            await Wait.UntilAsync(() => IsPausedAsync(session), "the match paused");

            var snapshot = await session.JoinAsync(Black, CancellationToken.None);

            Assert.False(snapshot.State.IsPaused);
            Assert.Equal(MatchPhase.Playing, snapshot.State.Phase);
        }

        [Fact]
        public async Task GraceExpiry_ForfeitsThePlayerWhoDidNotReturn()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db).With(o => o.DisconnectGraceSeconds = 1);
            await using var session = builder.Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            await session.NotifyDisconnectedAsync(Black);
            await Wait.UntilAsync(() => session.Phase == MatchPhase.Finished, "the grace period expired", 15000);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(MatchPhase.Finished, snapshot.State.Phase);
            Assert.Equal(CheckerColor.White, snapshot.State.Winner);
            Assert.Equal(MatchEndReason.DisconnectForfeit, snapshot.State.EndReason);
            Assert.Single(builder.Notifier.OfKind(MatchEventKind.PlayerForfeited));
        }

        [Fact]
        public async Task TurnTimeout_ForfeitsWhenTheRuleIsForfeit()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db).With(o =>
            {
                o.TurnSeconds = 1;
                o.TurnTimeoutRule = TurnTimeoutRule.Forfeit;
            });

            await using var session = builder.Build();
            await session.BeginAsync();
            await Wait.UntilAsync(() => session.Phase == MatchPhase.Finished, "the turn timer expired", 15000);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(MatchEndReason.TurnTimeout, snapshot.State.EndReason);
            Assert.Equal(CheckerColor.Black, snapshot.State.Winner);
            Assert.Single(builder.Notifier.OfKind(MatchEventKind.TurnTimedOut));
        }

        [Fact]
        public async Task TurnTimeout_AutoPassPlaysForThePlayer()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db).With(o =>
            {
                o.TurnSeconds = 1;
                o.TurnTimeoutRule = TurnTimeoutRule.AutoPass;
                o.MaxConsecutiveTimeouts = 20;
            });

            await using var session = builder.Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            await Wait.UntilAsync(
                () => builder.Notifier.OfKind(MatchEventKind.TurnTimedOut).Count > 0,
                "the turn timer expired",
                15000);

            await Wait.UntilAsync(
                () => builder.Notifier.OfKind(MatchEventKind.TurnApplied).Count > 0,
                "the server played the turn on the player's behalf",
                15000);

            Assert.Equal(MatchPhase.Playing, session.Phase);

            // The server-generated turn must not claim the player's own client
            // sequence numbers.
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(0, snapshot.State.LastClientSeqWhite);
        }

        [Fact]
        public async Task Begin_WithNoLegalMoves_AutoPassesTheTurn()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db)
                .WithRules(new BlockedEntryRules())
                .WithDice((3, 4), (6, 1))
                .With(o => o.NoMovePassDelayMs = 50);
            await using var session = builder.Build();

            await session.BeginAsync();

            // White is on the bar against a closed home board: the server must pass
            // the turn instead of waiting for the turn timer to forfeit white.
            var next = await WaitForTurnAsync(session, CheckerColor.Black);

            Assert.Equal(MatchPhase.Playing, session.Phase);
            Assert.Equal(6, next.Dice!.Die1);
            Assert.Equal(1, next.Dice.Die2);
            Assert.NotEmpty(builder.Notifier.OfKind(MatchEventKind.TurnApplied));
            Assert.Empty(builder.Notifier.OfKind(MatchEventKind.TurnTimedOut));
            Assert.Empty(builder.Notifier.OfKind(MatchEventKind.PlayerForfeited));
        }

        [Fact]
        public async Task SubmitTurn_AfterANoMovePass_IsNotSwallowedAsADuplicate()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db)
                .WithRules(new BarEntryBlockedRules())
                .WithDice((5, 4), (6, 1), (6, 1))
                .With(o => o.NoMovePassDelayMs = 50);
            await using var session = builder.Build();

            await session.BeginAsync();

            // White cannot enter from the bar with (5,4), so the server passes the
            // turn on white's behalf. The pass must not claim white's client
            // sequence numbers.
            var blackTurn = await WaitForTurnAsync(session, CheckerColor.Black);
            Assert.Equal(0, blackTurn.LastClientSeqWhite);

            // Black plays one checker so the turn comes back to white.
            await session.SubmitTurnAsync(
                Black,
                Turn(blackTurn, 1, new MoveDto { From = 19, To = 20, Die = 1 }),
                CancellationToken.None);

            // White re-enters from the bar with the 6, using the client's first
            // sequence number. A server-generated pass that had advanced the
            // per-player sequence would swallow this as a duplicate.
            var whiteTurn = await WaitForTurnAsync(session, CheckerColor.White);
            var result = await session.SubmitTurnAsync(
                White,
                Turn(whiteTurn, 1, new MoveDto { From = BoardStateDto.FromBar, To = 18, Die = 6 }),
                CancellationToken.None);

            Assert.False(result.WasDuplicate);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(4, snapshot.State.Board.WhiteOnBar);
            Assert.Equal(CheckerColor.White, snapshot.State.Board.Points[18].Owner);
            Assert.Equal(1, snapshot.State.Board.Points[18].Count);
            Assert.Equal(1, snapshot.State.LastClientSeqWhite);
            Assert.Equal(CheckerColor.Black, snapshot.State.Turn);
        }

        [Fact]
        public async Task Begin_WithLegalMoves_DoesNotAutoPass()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .With(o => o.NoMovePassDelayMs = 50)
                .Build();

            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            // Far past the no-move pass delay: the turn must still be white's.
            await Task.Delay(250);
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);

            Assert.Equal(MatchPhase.Playing, snapshot.State.Phase);
            Assert.Equal(CheckerColor.White, snapshot.State.Turn);
        }

        [Fact]
        public async Task Reconnect_WithNoLegalMoves_StillAutoPassesTheTurn()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithRules(new BlockedEntryRules())
                .WithDice((3, 4), (6, 1))
                .With(o => o.NoMovePassDelayMs = 1500)
                .Build();

            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            // The disconnect cancels the pending no-move pass; the reconnect must
            // schedule it again, otherwise the turn would hang until the timer.
            await session.NotifyDisconnectedAsync(White);
            await Wait.UntilAsync(() => IsPausedAsync(session), "the match paused");

            await session.JoinAsync(White, CancellationToken.None);

            var next = await WaitForTurnAsync(session, CheckerColor.Black);

            Assert.Equal(MatchPhase.Playing, session.Phase);
            Assert.Equal(6, next.Dice!.Die1);
            Assert.Equal(1, next.Dice.Die2);
        }

        [Fact]
        public async Task Reconnect_WhileBotIsOnTurn_ResumesTheBotTurn()
        {
            await using var db = TestDatabase.Create();
            var bot = new HangingBotBrain();
            var builder = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithBot(bot)
                .WithBlackBot()
                .With(o => o.BotComputeTimeoutMs = 120000);
            await using var session = builder.Build();

            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            // Hand the turn to the bot; it hangs inside ChooseTurnAsync.
            await session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }), CancellationToken.None);
            await Wait.UntilAsync(() => bot.Calls > 0, "the bot started thinking");

            // Disconnecting cancels the pending bot turn; the stale result of the
            // already-running computation must be discarded after the reconnect.
            await session.NotifyDisconnectedAsync(White);
            await Wait.UntilAsync(() => IsPausedAsync(session), "the match paused");
            bot.Release();

            await session.JoinAsync(White, CancellationToken.None);

            // The reconnect must schedule the bot turn again.
            await Wait.UntilAsync(() => bot.Calls > 1, "the bot turn was scheduled again after the reconnect");
            var next = await WaitForTurnAsync(session, CheckerColor.White);

            Assert.Equal(MatchPhase.Playing, session.Phase);
            Assert.Equal(3, next.Dice!.Die1);
            Assert.Equal(4, next.Dice.Die2);
        }

        [Fact]
        public async Task SubmitTurn_WhenTheGameEnds_ClearsTheRemainingDice()
        {
            await using var db = TestDatabase.Create();
            var rules = new EndingOnDemandRules();
            var builder = new SessionBuilder(db).WithDice((3, 4)).WithRules(rules);
            await using var session = builder.Build();

            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            // The move leaves one die unplayed, but it also ends the game: the
            // broadcast state must not advertise playable dice on a terminal board.
            rules.EndGame = true;
            var result = await session.SubmitTurnAsync(
                White,
                Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);

            Assert.Empty(result.State.Dice!.Remaining);
            await Wait.UntilAsync(() => session.Phase == MatchPhase.Finished, "the match finished");

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(CheckerColor.White, snapshot.State.Winner);
            Assert.Equal(MatchEndReason.CheckersBorneOff, snapshot.State.EndReason);
        }

        [Fact]
        public async Task SubmitTurn_WhenTheGameEnds_AddsThePointsExactlyOnce()
        {
            await using var db = TestDatabase.Create();
            var rules = new EndingOnDemandRules();
            var builder = new SessionBuilder(db)
                .WithDice((3, 4))
                .WithRules(rules)
                .With(o => o.TargetPoints = 1);
            await using var session = builder.Build();

            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            rules.EndGame = true;
            await session.SubmitTurnAsync(
                White,
                Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);

            await Wait.UntilAsync(() => session.Phase == MatchPhase.Finished, "the match finished");

            // Regression: the winning game used to be scored twice (once by the game-end
            // handler and once by the match-end handler), so a 1-point win showed 2.
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(1, snapshot.State.Score[0]);
            Assert.Equal(0, snapshot.State.Score[1]);
        }

        [Fact]
        public async Task SlowBot_DoesNotBlockDisconnectOrTimeoutHandling()
        {
            await using var db = TestDatabase.Create();
            var bot = new HangingBotBrain();
            var builder = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithBot(bot)
                .WithBlackBot()
                .With(o => o.BotComputeTimeoutMs = 120000);

            await using var session = builder.Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);
            await session.JoinAsync(White, CancellationToken.None);
            await session.JoinAsync(Black, CancellationToken.None);

            // Hand the turn to the bot; it will hang inside ChooseTurnAsync.
            await session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }), CancellationToken.None);
            await Wait.UntilAsync(() => bot.Calls > 0, "the bot started thinking", 10000);

            // The channel must still be responsive while the bot is stuck.
            await session.NotifyDisconnectedAsync(White);
            await Wait.UntilAsync(
                () => builder.Notifier.OfKind(MatchEventKind.PlayerDisconnected).Count > 0,
                "the disconnect was processed while the bot was still thinking",
                5000);

            var snapshot = await session.GetSnapshotAsync(Black, CancellationToken.None);
            Assert.True(snapshot.State.IsPaused);

            bot.Release();
        }

        [Fact]
        public async Task QuickChat_RejectsAnUnknownIdentifier()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.QuickChatAsync(White, "not-a-real-id", CancellationToken.None));

            Assert.Equal(ErrorCode.UnknownQuickChatId, error.Code);
        }

        [Fact]
        public async Task QuickChat_BroadcastsAKnownIdentifier()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db);
            await using var session = builder.Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            var known = QuickChatCatalog.Hello;
            var matchEvent = await session.QuickChatAsync(White, known, CancellationToken.None);

            Assert.Equal(MatchEventKind.QuickChat, matchEvent.Kind);
            Assert.Equal(known, matchEvent.Detail);
            Assert.Single(builder.Notifier.OfKind(MatchEventKind.QuickChat));
        }

        [Fact]
        public async Task Abort_MarksTheMatchAbortedWithoutARatingChange()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            await session.AbortAsync(MatchEndReason.ServerAborted);

            await Wait.UntilAsync(() => session.Phase == MatchPhase.Aborted, "the match aborted");
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(MatchPhase.Aborted, snapshot.State.Phase);
            Assert.Equal(MatchEndReason.ServerAborted, snapshot.State.EndReason);
        }

        [Fact]
        public async Task Finished_CompletesWhenTheMatchIsAborted()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            await WaitForTurnAsync(session, CheckerColor.White);

            Assert.False(session.Finished.IsCompleted);

            await session.AbortAsync(MatchEndReason.ServerAborted);
            await session.Finished.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(session.Finished.IsCompletedSuccessfully);
        }

        [Fact]
        public async Task Registry_EvictsTheSessionOnceTheMatchFinishes()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db);
            builder.With(o => o.FinishedRetentionSeconds = 0);
            await using var registry = builder.BuildRegistry();

            var white = new PlayerDto { PlayerId = White, DisplayName = "White" };
            var black = new PlayerDto { PlayerId = Black, DisplayName = "Black" };
            var session = await registry.CreateMatchAsync(white, black, CancellationToken.None);

            Assert.Equal(1, registry.ActiveMatchCount);
            Assert.NotNull(registry.GetForPlayer(White));

            await session.AbortAsync(MatchEndReason.ServerAborted);
            await Wait.UntilAsync(() => registry.Get(session.MatchId) is null, "the finished match was evicted");

            Assert.Equal(0, registry.ActiveMatchCount);
            Assert.Null(registry.GetForPlayer(White));
            Assert.Null(registry.GetForPlayer(Black));
        }

        [Fact]
        public async Task Registry_KeepsAFinishedMatchReadableDuringTheRetentionWindow()
        {
            await using var db = TestDatabase.Create();
            var builder = new SessionBuilder(db);
            builder.With(o => o.FinishedRetentionSeconds = 300);
            await using var registry = builder.BuildRegistry();

            var white = new PlayerDto { PlayerId = White, DisplayName = "White" };
            var black = new PlayerDto { PlayerId = Black, DisplayName = "Black" };
            var session = await registry.CreateMatchAsync(white, black, CancellationToken.None);

            await session.AbortAsync(MatchEndReason.ServerAborted);
            await Wait.UntilAsync(() => session.Phase == MatchPhase.Aborted, "the match aborted");

            // A client that was offline when the match ended must still be able to read the result.
            Assert.NotNull(registry.Get(session.MatchId));
            Assert.Equal(0, registry.ActiveMatchCount);

            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(MatchPhase.Aborted, snapshot.State.Phase);
        }

        [Fact]
        public async Task Persistence_RecordsTheMatchDiceAndMoves()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).WithDice((3, 4), (6, 1)).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            await session.SubmitTurnAsync(White, Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }), CancellationToken.None);
            await Wait.UntilAsync(() => session.StateVersion >= start.StateVersion + 2, "the next turn started");

            await using var context = db.CreateContext();

            var match = await context.Matches.AsNoTracking().SingleAsync(m => m.Id == session.MatchId);
            Assert.Equal(MatchPhase.Playing, match.Phase);
            Assert.Equal(session.StateVersion, match.StateVersion);
            Assert.False(string.IsNullOrWhiteSpace(match.StateJson));

            var dice = await context.MatchDiceRolls.AsNoTracking().Where(d => d.MatchId == session.MatchId).ToListAsync();
            Assert.Equal(2, dice.Count);
            Assert.Contains(dice, d => d.Die1 == 3 && d.Die2 == 4);

            var moves = await context.MatchMoves.AsNoTracking().Where(m => m.MatchId == session.MatchId).ToListAsync();
            var move = Assert.Single(moves);
            Assert.Equal(White, move.PlayerId);
            Assert.Equal(1, move.ClientSeq);
            Assert.Equal(11, move.From);
            Assert.Equal(8, move.To);
            Assert.Equal(3, move.Die);
        }

        [Fact]
        public async Task Persistence_SerializedStateRoundTrips()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db).Build();
            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);

            var json = MatchRepository.SerializeState(start);
            var restored = MatchRepository.DeserializeState(json);

            Assert.NotNull(restored);
            Assert.Equal(start.MatchId, restored!.MatchId);
            Assert.Equal(start.StateVersion, restored.StateVersion);
            Assert.Equal(start.Turn, restored.Turn);
            Assert.Equal(start.Board.Points[11].Count, restored.Board.Points[11].Count);
        }

        [Fact]
        public void DeserializeState_ReturnsNullForGarbage()
        {
            Assert.Null(MatchRepository.DeserializeState(null));
            Assert.Null(MatchRepository.DeserializeState("   "));
            Assert.Null(MatchRepository.DeserializeState("{not json"));
        }

        /// <summary>
        /// Delegates to the placeholder rules but starts white on the bar against a
        /// fully closed black home board, so white has no legal move with any dice.
        /// </summary>
        private sealed class BlockedEntryRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "blocked-entry";

            public BoardStateDto CreateInitialBoard()
            {
                var board = _inner.CreateInitialBoard();

                // White: 5 on the bar instead of the 5 checkers on point 18.
                board.Points[18].Owner = CheckerColor.None;
                board.Points[18].Count = 0;
                board.WhiteOnBar = 5;

                // Black: owns every white entry point (18..23).
                foreach (var (point, count) in new[] { (18, 3), (19, 3), (20, 3), (21, 2), (22, 2), (23, 2) })
                {
                    board.Points[point].Owner = CheckerColor.Black;
                    board.Points[point].Count = (sbyte)count;
                }

                foreach (var point in new[] { 5, 7, 12 })
                {
                    board.Points[point].Owner = CheckerColor.None;
                    board.Points[point].Count = 0;
                }

                return board;
            }

            public IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> dice,
                IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board)
                => _inner.EvaluateOutcome(board);
        }

        /// <summary>
        /// Delegates to the placeholder rules but starts white on the bar with black
        /// owning the entry points 19..23 and point 18 left open. With dice (5,4)
        /// white cannot enter; with a 6 white enters on point 18.
        /// </summary>
        private sealed class BarEntryBlockedRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "bar-entry-blocked";

            public BoardStateDto CreateInitialBoard()
            {
                var board = _inner.CreateInitialBoard();

                // White: 5 on the bar instead of the 5 checkers on point 18.
                board.Points[18].Owner = CheckerColor.None;
                board.Points[18].Count = 0;
                board.WhiteOnBar = 5;

                // Black: owns every white entry point except 18.
                foreach (var (point, count) in new[] { (19, 6), (20, 3), (21, 2), (22, 2), (23, 2) })
                {
                    board.Points[point].Owner = CheckerColor.Black;
                    board.Points[point].Count = (sbyte)count;
                }

                foreach (var point in new[] { 5, 7, 12 })
                {
                    board.Points[point].Owner = CheckerColor.None;
                    board.Points[point].Count = 0;
                }

                return board;
            }

            public IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> dice,
                IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board)
                => _inner.EvaluateOutcome(board);
        }

        /// <summary>Delegates to the placeholder rules but can end the game on demand.</summary>
        private sealed class EndingOnDemandRules : IGameRules
        {
            private readonly PlaceholderGameRules _inner = new PlaceholderGameRules();

            public string Name => "ending-on-demand";

            public bool EndGame { get; set; }

            public BoardStateDto CreateInitialBoard() => _inner.CreateInitialBoard();

            public IReadOnlyList<MoveDto> GetLegalMoves(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> remainingDice)
                => _inner.GetLegalMoves(board, player, remainingDice);

            public TurnApplicationResult ApplyTurn(
                BoardStateDto board,
                CheckerColor player,
                IReadOnlyList<byte> dice,
                IReadOnlyList<MoveDto> moves)
                => _inner.ApplyTurn(board, player, dice, moves);

            public MatchOutcome? EvaluateOutcome(BoardStateDto board)
                => EndGame ? new MatchOutcome(CheckerColor.White, 1) : _inner.EvaluateOutcome(board);
        }

        [Fact]
        public async Task SetAutoRoll_WhileBotIsThinking_DoesNotStallTheBotTurn()
        {
            await using var db = TestDatabase.Create();
            var bot = new HangingPlaceholderBotBrain();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithBot(bot)
                .WithBlackBot()
                .With(o =>
                {
                    o.BotComputeTimeoutMs = 120000;
                    o.PreRollCubeWindowSeconds = 0;
                })
                .Build();

            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);
            await session.SubmitTurnAsync(
                White,
                Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);
            await Wait.UntilAsync(() => bot.Calls > 0, "the bot started thinking");

            var thinking = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(CheckerColor.Black, thinking.State.Turn);
            await session.SetAutoRollAsync(White, thinking.State.StateVersion, false, CancellationToken.None);
            bot.Release();

            MatchStateDto? next = null;
            await Wait.UntilAsync(
                async () =>
                {
                    next = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return next.Turn == CheckerColor.White && next.AwaitingRoll;
                },
                "the bot finished its turn after the roll-mode change");

            Assert.Equal(MatchPhase.Playing, next!.Phase);
            Assert.Null(next.Dice);
            Assert.False(next.AutoRoll);
        }

        [Fact]
        public async Task SetAutoRoll_TwiceWhileBotIsThinking_AppliesTheMoveOnlyOnce()
        {
            await using var db = TestDatabase.Create();
            var bot = new HangingPlaceholderBotBrain();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithBot(bot)
                .WithBlackBot()
                .With(o =>
                {
                    o.BotComputeTimeoutMs = 120000;
                    o.PreRollCubeWindowSeconds = 0;
                })
                .Build();

            await session.BeginAsync();
            var start = await WaitForTurnAsync(session, CheckerColor.White);
            await session.SubmitTurnAsync(
                White,
                Turn(start, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);
            await Wait.UntilAsync(() => bot.Calls > 0, "the bot started thinking");

            var thinking = await session.GetSnapshotAsync(White, CancellationToken.None);
            var switched = await session.SetAutoRollAsync(White, thinking.State.StateVersion, false, CancellationToken.None);
            Assert.Equal(CheckerColor.Black, switched.Turn);
            Assert.False(switched.AwaitingRoll);

            await session.SetAutoRollAsync(White, switched.StateVersion, true, CancellationToken.None);
            bot.Release();

            MatchStateDto? next = null;
            await Wait.UntilAsync(
                async () =>
                {
                    next = (await session.GetSnapshotAsync(White, CancellationToken.None)).State;
                    return next.Turn == CheckerColor.White && next.Dice is not null;
                },
                "the bot finished after the settings-only version change");

            Assert.Equal(1, bot.Calls);
            Assert.NotNull(next!.Dice);
            Assert.True(next.AutoRoll);
            Assert.False(next.AwaitingRoll);
        }

        private static async Task<bool> IsPausedAsync(MatchSession session)
        {
            var snapshot = await session.GetSnapshotAsync(White, CancellationToken.None).ConfigureAwait(false);
            return snapshot.State.IsPaused;
        }

        private static async Task<MatchStateDto> WaitForTurnAsync(MatchSession session, CheckerColor color)
        {
            MatchStateDto? state = null;
            await Wait.UntilAsync(
                async () =>
                {
                    state = (await session.GetSnapshotAsync(White, CancellationToken.None).ConfigureAwait(false)).State;
                    return state.Phase == MatchPhase.Playing && state.Turn == color && state.Dice is not null;
                },
                "it is " + color + "'s turn with dice rolled");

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
    }
}
