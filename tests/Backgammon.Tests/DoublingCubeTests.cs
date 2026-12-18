using Backgammon.Contracts.Dto;
using Backgammon.Rules;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>Pure doubling-cube rules shared by the server and the client.</summary>
    public sealed class DoublingCubeTests
    {
        private static MatchStateDto State(
            int cubeValue = 1,
            CheckerColor owner = CheckerColor.None,
            CheckerColor turn = CheckerColor.White,
            int target = 5,
            int whiteScore = 0,
            int blackScore = 0,
            bool crawford = false)
        {
            return new MatchStateDto
            {
                MatchId = "m",
                Phase = MatchPhase.Playing,
                Turn = turn,
                CubeValue = cubeValue,
                CubeOwner = owner,
                TargetPoints = target,
                Score = new[] { whiteScore, blackScore },
                IsCrawfordGame = crawford,
            };
        }

        [Fact]
        public void OfferedValue_DoublesUpToTheMaximum()
        {
            Assert.Equal(2, DoublingCube.OfferedValue(1));
            Assert.Equal(8, DoublingCube.OfferedValue(4));
            Assert.Equal(64, DoublingCube.OfferedValue(32));
            Assert.Equal(64, DoublingCube.OfferedValue(64));
        }

        [Fact]
        public void CanOffer_IsTrueForTheSideOnTurnWithACentredCube()
        {
            Assert.True(DoublingCube.CanOffer(State(), CheckerColor.White));
            Assert.False(DoublingCube.CanOffer(State(), CheckerColor.Black));
        }

        [Fact]
        public void CanOffer_RequiresOwningTheCubeWhenItHasAnOwner()
        {
            var blackOwns = State(cubeValue: 2, owner: CheckerColor.Black, turn: CheckerColor.Black);
            Assert.True(DoublingCube.CanOffer(blackOwns, CheckerColor.Black));

            var whiteTurn = State(cubeValue: 2, owner: CheckerColor.Black, turn: CheckerColor.White);
            Assert.False(DoublingCube.CanOffer(whiteTurn, CheckerColor.White));
        }

        [Fact]
        public void CanOffer_IsFalseInTheCrawfordGameOrWithADeadCube()
        {
            Assert.False(DoublingCube.CanOffer(State(crawford: true), CheckerColor.White));

            // 2-away/2-away: a cube of 2 already plays for the match.
            var dead = State(cubeValue: 2, owner: CheckerColor.White, whiteScore: 3, blackScore: 3);
            Assert.True(DoublingCube.IsDeadCube(dead));
            Assert.False(DoublingCube.CanOffer(dead, CheckerColor.White));
        }
    }
}
