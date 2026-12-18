using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Backgammon.Tests.Support;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Doubling cube behaviour of the authoritative match actor. Every test runs in manual-roll
    /// mode because the cube may only be offered <b>before</b> the dice are rolled.
    /// </summary>
    public sealed class MatchSessionCubeTests
    {
        private const string White = "p_white";
        private const string Black = "p_black";

        [Fact]
        public async Task Offer_ThenTake_DoublesTheCubeAndRollsAfterwards()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);
            Assert.False(start.HasRolled);

            var offerState = await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);
            Assert.NotNull(offerState.CubeOffer);
            Assert.Equal(1, offerState.CubeValue);
            Assert.Equal(2, offerState.CubeOffer!.OfferedValue);

            var taken = await session.RespondToDoubleAsync(Black, offerState.StateVersion, accept: true, CancellationToken.None);
            Assert.Null(taken.CubeOffer);
            Assert.Equal(2, taken.CubeValue);
            Assert.Equal(CheckerColor.Black, taken.CubeOwner);
            Assert.Equal(CheckerColor.White, taken.Turn);
            Assert.Equal(MatchPhase.Playing, taken.Phase);

            // Offered before the roll, so the turn waits for the manual roll next.
            var waiting = await WaitForStateAsync(session, s => s.AwaitingRoll);
            var rolled = await session.RollDiceAsync(White, waiting.StateVersion, CancellationToken.None);
            Assert.True(rolled.HasRolled);
            Assert.Equal(3, rolled.Dice!.Die1);
            Assert.Equal(4, rolled.Dice.Die2);
        }

        [Fact]
        public async Task Offer_IsRejectedAfterTheDiceAreRolled()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);
            var rolled = await session.RollDiceAsync(White, start.StateVersion, CancellationToken.None);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(White, rolled.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
        }

        [Fact]
        public async Task Offer_BlocksTurnSubmissionsUntilAnswered()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var offerState = await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);
            Assert.NotNull(offerState.CubeOffer);
            Assert.True(offerState.CubeOffer!.DeadlineUnixMs > offerState.ServerTimeUnixMs);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.SubmitTurnAsync(
                    White,
                    Turn(offerState, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                    CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
        }

        [Fact]
        public async Task Offer_ToABot_IsAnsweredAutomatically()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithBlackBot()
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .With(o => o.BotDelayMs = 0)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);

            MatchStateDto? settled = null;
            await Wait.UntilAsync(
                async () =>
                {
                    settled = (await session.GetSnapshotAsync(White, CancellationToken.None).ConfigureAwait(false)).State;
                    return settled.CubeOffer is null;
                },
                "the bot answered the cube offer");

            Assert.True(settled!.CubeValue >= 2 || settled.Turn != CheckerColor.White);
        }

        [Fact]
        public async Task Offer_ThenPass_EndsTheGameForTheCurrentStake()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var offerState = await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);
            var declared = await session.RespondToDoubleAsync(Black, offerState.StateVersion, accept: false, CancellationToken.None);

            Assert.Null(declared.CubeOffer);

            var next = await WaitForStateAsync(session, s => s.Score[0] == 1 && s.Turn == CheckerColor.Black);
            Assert.Equal(0, next.Score[1]);
            Assert.Equal(1, next.CubeValue);
            Assert.Equal(CheckerColor.None, next.CubeOwner);
            Assert.False(next.IsCrawfordGame);
        }

        [Fact]
        public async Task Offer_WhenNotOnTurn_IsRejected()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(Black, start.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.NotYourTurn, error.Code);
        }

        [Fact]
        public async Task Offer_AfterTheTurnWasSubmitted_IsRejected()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .With(o => o.NoMovePassDelayMs = 5000)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);
            var rolled = await session.RollDiceAsync(White, start.StateVersion, CancellationToken.None);

            await session.SubmitTurnAsync(
                White,
                Turn(rolled, 1, new MoveDto { From = 11, To = 8, Die = 3 }),
                CancellationToken.None);

            var afterTurn = await session.GetSnapshotAsync(White, CancellationToken.None);
            Assert.Equal(CheckerColor.Black, afterTurn.State.Turn);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(White, afterTurn.State.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.NotYourTurn, error.Code);
        }

        [Fact]
        public async Task Offer_Twice_IsRejected()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var offer = await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(White, offer.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
        }

        [Fact]
        public async Task Respond_WithNoOffer_IsRejected()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 5)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.RespondToDoubleAsync(Black, start.StateVersion, accept: true, CancellationToken.None));

            Assert.Equal(ErrorCode.NoPendingCubeOffer, error.Code);
        }

        [Fact]
        public async Task Offer_TargetReached_IsRejectedByTheDeadCubeRule()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 1)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
        }

        [Fact]
        public async Task DeclinedOffer_StartsTheCrawfordGameWhereTheCubeIsDisabled()
        {
            await using var db = TestDatabase.Create();
            await using var session = new SessionBuilder(db)
                .WithDice((3, 4), (6, 1), (2, 5))
                .WithState(s => s.AutoRoll = false)
                .With(o => o.TargetPoints = 2)
                .With(o => o.NoMovePassDelayMs = 5000)
                .Build();

            await session.BeginAsync();
            var start = await WaitForStateAsync(session, s => s.AwaitingRoll);

            var offerState = await session.OfferDoubleAsync(White, start.StateVersion, CancellationToken.None);
            await session.RespondToDoubleAsync(Black, offerState.StateVersion, accept: false, CancellationToken.None);

            var next = await WaitForStateAsync(session, s => s.Score[0] == 1 && s.Turn == CheckerColor.Black);
            Assert.Equal(0, next.Score[1]);
            Assert.True(next.IsCrawfordGame);
            Assert.Equal(1, next.CubeValue);
            Assert.Equal(CheckerColor.None, next.CubeOwner);

            var error = await Assert.ThrowsAsync<GameException>(
                () => session.OfferDoubleAsync(Black, next.StateVersion, CancellationToken.None));

            Assert.Equal(ErrorCode.CubeNotAllowed, error.Code);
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
    }
}
