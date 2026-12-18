using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.TestClient.Harness;

namespace Backgammon.TestClient.Scenarios
{
    /// <summary>Idempotency, staleness and rule-validation scenarios.</summary>
    internal static class ProtocolScenarios
    {
        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario(
                "duplicate-turn",
                "The same ClientSeq submitted twice is applied exactly once.",
                DuplicateTurnAsync);

            yield return new Scenario(
                "stale-version",
                "A turn based on an outdated StateVersion is rejected and a snapshot follows.",
                StaleVersionAsync);

            yield return new Scenario(
                "illegal-move",
                "A turn that the rule library rejects is refused with a rules error code.",
                IllegalMoveAsync);
        }

        private static async Task DuplicateTurnAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            var (a, b) = await MatchSetup.PairAsync(server, context, "dup").ConfigureAwait(false);
            var mover = a.Snapshot!.YouAreWhite ? a : b;
            var opponent = mover == a ? b : a;

            var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30)).ConfigureAwait(false);

            // The snapshot object is live: the client mutates it as events arrive, so the
            // version must be captured before the turn is submitted.
            var startVersion = snapshot.State.StateVersion;
            var moves = new AutoPlayer(mover).ChooseTurn(snapshot.State.Board, mover.MyColor, snapshot.State.Dice!.Remaining);
            context.Note("submitting " + moves.Count + " sub-move(s) at version " + startVersion);

            var opponentMark = opponent.Mark();

            var submission = new TurnSubmissionDto
            {
                MatchId = snapshot.State.MatchId,
                ClientSeq = 1,
                ExpectedStateVersion = startVersion,
                Moves = moves.ToArray(),
            };

            var first = await mover.Client.SubmitTurnAsync(submission).ConfigureAwait(false);
            Check.False(first.WasDuplicate, "The first submission must be applied, not treated as a replay");
            Check.Equal(1L, first.ClientSeq, "The accepted ClientSeq must be echoed back");

            var boardAfterFirst = first.State.Board.Points.Select(p => p.Owner + ":" + p.Count).ToArray();

            var second = await mover.Client.SubmitTurnAsync(submission).ConfigureAwait(false);
            Check.True(second.WasDuplicate, "The replay must be reported as a duplicate");
            Check.True(
                second.StateVersion >= first.StateVersion,
                "The replay must not roll the state version back (first " + first.StateVersion +
                ", replay " + second.StateVersion + ")");

            var boardAfterReplay = second.State.Board.Points.Select(p => p.Owner + ":" + p.Count).ToArray();
            Check.True(boardAfterFirst.SequenceEqual(boardAfterReplay), "The replay must not change the board");

            context.Note("first version " + first.StateVersion + ", replay version " + second.StateVersion);

            // The opponent must observe exactly one applied turn, not two.
            var opponentView = await MatchSetup.WaitForVersionAfterAsync(
                opponent,
                startVersion,
                TimeSpan.FromSeconds(15)).ConfigureAwait(false);

            var applied = opponent.Events
                .Skip(opponentMark)
                .Count(e => e.Kind == MatchEventKind.TurnApplied);

            Check.Equal(1, applied, "The opponent must observe exactly one applied turn for the duplicated submission");
            Check.Equal(mover.Snapshot!.State.StateVersion, opponentView.State.StateVersion,
                "Both players must converge on the same state version");
            context.Note("opponent observed " + applied + " applied turn(s) at version " + opponentView.State.StateVersion);
        }

        private static async Task StaleVersionAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            var (a, b) = await MatchSetup.PairAsync(server, context, "stale").ConfigureAwait(false);
            var mover = a.Snapshot!.YouAreWhite ? a : b;

            var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var currentVersion = snapshot.State.StateVersion;
            var moves = new AutoPlayer(mover).ChooseTurn(snapshot.State.Board, mover.MyColor, snapshot.State.Dice!.Remaining);
            context.Note("my turn at version " + currentVersion + ", " + moves.Count + " sub-move(s) available");

            // Claim an older state version while it is still our turn: the server must refuse
            // the turn and push a resync instead of applying it.
            var mark = mover.Mark();
            GameErrorException? rejection = null;
            try
            {
                await mover.Client.SubmitTurnAsync(new TurnSubmissionDto
                {
                    MatchId = snapshot.State.MatchId,
                    ClientSeq = 1,
                    ExpectedStateVersion = currentVersion - 1,
                    Moves = moves.ToArray(),
                }).ConfigureAwait(false);
            }
            catch (GameErrorException ex)
            {
                rejection = ex;
            }

            Check.NotNull(rejection, "A submission based on an outdated state version must be rejected");
            Check.Equal(ErrorCode.StaleStateVersion, rejection!.Code,
                "The rejection must carry the stale-version error code");
            context.Note("rejected with " + rejection.Code + ": " + rejection.Message);

            var versionAfterStale = mover.Snapshot!.State.StateVersion;
            Check.Equal(currentVersion, versionAfterStale, "A stale submission must not advance the state version");

            var resync = await mover.WaitForEventAsync(MatchEventKind.StateResync, TimeSpan.FromSeconds(15), mark)
                .ConfigureAwait(false);
            Check.Equal(versionAfterStale, resync.StateVersion, "The resync event must carry the current version");
            context.Note("StateResync received at version " + resync.StateVersion);

            // The same turn with the correct version must still be accepted afterwards.
            var accepted = await mover.Client.SubmitTurnAsync(new TurnSubmissionDto
            {
                MatchId = snapshot.State.MatchId,
                ClientSeq = 2,
                ExpectedStateVersion = currentVersion,
                Moves = moves.ToArray(),
            }).ConfigureAwait(false);

            Check.False(accepted.WasDuplicate, "The corrected submission must be applied");
            Check.True(accepted.StateVersion > currentVersion,
                "The corrected submission must advance the state version");
            context.Note("corrected submission advanced " + currentVersion + " -> " + accepted.StateVersion);
        }

        private static async Task IllegalMoveAsync(ScenarioContext context)
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "30",
                ["Match__TotalTimeSeconds"] = "300",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "0",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "120",
            }).ConfigureAwait(false);

            var (a, b) = await MatchSetup.PairAsync(server, context, "illegal").ConfigureAwait(false);
            var mover = a.Snapshot!.YouAreWhite ? a : b;

            var snapshot = await MatchSetup.WaitForMyTurnAsync(mover, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var version = snapshot.State.StateVersion;

            // A die value that was never rolled can never be legal.
            var bogus = new MoveDto { From = 0, To = 6, Die = 6 };
            var rolled = snapshot.State.Dice!.Remaining;
            if (rolled.Contains((byte)6))
            {
                bogus = new MoveDto { From = 0, To = 5, Die = 5 };
            }

            context.Note("submitting an illegal move with die " + bogus.Die + " (rolled: " + string.Join(",", rolled) + ")");

            GameErrorException? rejection = null;
            try
            {
                await mover.Client.SubmitTurnAsync(new TurnSubmissionDto
                {
                    MatchId = snapshot.State.MatchId,
                    ClientSeq = 1,
                    ExpectedStateVersion = version,
                    Moves = new[] { bogus },
                }).ConfigureAwait(false);
            }
            catch (GameErrorException ex)
            {
                rejection = ex;
            }

            Check.NotNull(rejection, "An illegal turn must be rejected");
            Check.True(
                (int)rejection!.Code >= 4000 && (int)rejection.Code < 5000,
                "The error must be a match/rules error code, got " + rejection.Code);
            Check.False(string.IsNullOrWhiteSpace(rejection.Message), "The error must carry a message");
            Check.False(
                rejection.Message!.Contains(" at Backgammon.", StringComparison.Ordinal),
                "The error must not leak a stack trace");
            context.Note("rejected with " + rejection.Code + ": " + rejection.Message);

            var versionAfter = mover.Snapshot!.State.StateVersion;
            Check.Equal(version, versionAfter, "An illegal turn must not advance the state version");

            var error = await mover.WaitForErrorAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            Check.Equal(rejection.Code, error.Code, "The pushed error must match the rejection code");
        }
    }
}
