using System;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules.Social;
using Backgammon.Server.Chat;
using Backgammon.Server.Infrastructure;
using Xunit;

namespace Backgammon.Tests
{
    public sealed class ChatChannelIdTests
    {
        [Fact]
        public void ForMatch_RoundTrips()
        {
            var channel = ChatChannelId.ForMatch("m_abc");

            Assert.Equal(ChatChannelKind.Match, channel.Kind);
            Assert.Equal("m_abc", channel.Key);
            Assert.Equal("match:m_abc", channel.Value);
            Assert.Equal(channel, ChatChannelId.Parse("match:m_abc"));
        }

        [Fact]
        public void ForDirect_IsOrderIndependent()
        {
            var forward = ChatChannelId.ForDirect("p_b", "p_a");
            var reverse = ChatChannelId.ForDirect("p_a", "p_b");

            Assert.Equal(forward.Value, reverse.Value);
            Assert.Equal("dm:p_a:p_b", forward.Value);
        }

        [Fact]
        public void ForDirect_RejectsSelfConversation()
        {
            Assert.Throws<GameException>(() => ChatChannelId.ForDirect("p_a", "p_a"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("match:")]
        [InlineData("match:m_abc:extra")]
        [InlineData("room:")]
        [InlineData("dm:p_a")]
        [InlineData("dm:p_a:p_b:p_c")]
        [InlineData("unknown:x")]
        [InlineData("match:bad id")]
        public void Parse_RejectsMalformedIds(string value)
        {
            var error = Assert.Throws<GameException>(() => ChatChannelId.Parse(value));
            Assert.Equal(ErrorCode.ChatChannelNotFound, error.Code);
        }

        [Fact]
        public void Parse_RejectsOverlongIds()
        {
            var value = "room:" + new string('a', ChatChannelId.MaxLength);
            Assert.Throws<GameException>(() => ChatChannelId.Parse(value));
        }

        [Fact]
        public void IsDirectParticipant_OnlyMatchesTheTwoSides()
        {
            var channel = ChatChannelId.ForDirect("p_a", "p_b");

            Assert.True(channel.IsDirectParticipant("p_a"));
            Assert.True(channel.IsDirectParticipant("p_b"));
            Assert.False(channel.IsDirectParticipant("p_c"));
            Assert.Equal("p_b", channel.OtherDirectParticipant("p_a"));
            Assert.Equal("p_a", channel.OtherDirectParticipant("p_b"));
        }

        [Fact]
        public void IsDirectParticipant_IsFalseForNonDirectChannels()
        {
            Assert.False(ChatChannelId.ForRoom("lobby").IsDirectParticipant("p_a"));
        }
    }

    public sealed class PlaceholderContentFilterTests
    {
        private readonly PlaceholderContentFilter _filter = new PlaceholderContentFilter();

        [Fact]
        public void AllowsOrdinaryText()
        {
            var result = _filter.Inspect("  zar 6-5 geldi  ");

            Assert.Equal(ContentFilterVerdict.Allow, result.Verdict);
            Assert.Equal("zar 6-5 geldi", result.Text);
        }

        [Fact]
        public void MasksBlockedWords()
        {
            var result = _filter.Inspect("bu ne bicim shit bir hamle");

            Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
            Assert.DoesNotContain("shit", result.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("****", result.Text, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void RejectsEmptyText(string text)
        {
            Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(text).Verdict);
        }

        [Fact]
        public void RejectsOverlongText()
        {
            var text = new string('a', PlaceholderContentFilter.MaxLength + 1);
            Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(text).Verdict);
        }

        [Fact]
        public void RejectsControlCharacters()
        {
            Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect("selam\u0007dunya").Verdict);
        }

        [Fact]
        public void RejectsRepeatedCharacterSpam()
        {
            Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(new string('x', 20)).Verdict);
        }

        [Fact]
        public void AllowsNewlinesAndTabs()
        {
            Assert.Equal(ContentFilterVerdict.Allow, _filter.Inspect("satir1\nsatir2\tsatir3").Verdict);
        }
    }

    public sealed class LeagueTierTests
    {
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1099, 0)]
        [InlineData(1100, 1)]
        [InlineData(1299, 1)]
        [InlineData(1300, 2)]
        [InlineData(1500, 3)]
        [InlineData(1700, 4)]
        [InlineData(1900, 5)]
        [InlineData(3000, 5)]
        public void FromRating_MapsBoundaries(int rating, byte expected)
        {
            Assert.Equal(expected, LeagueTier.FromRating(rating));
        }

        [Fact]
        public void Thresholds_AreAscendingAndMatchCount()
        {
            var thresholds = LeagueTier.Thresholds;

            Assert.Equal(LeagueTier.Count, thresholds.Count);
            for (var i = 1; i < thresholds.Count; i++)
            {
                Assert.True(thresholds[i] > thresholds[i - 1]);
            }
        }

        [Fact]
        public void NameOf_CoversEveryTier()
        {
            for (byte tier = 0; tier < LeagueTier.Count; tier++)
            {
                Assert.False(string.IsNullOrWhiteSpace(LeagueTier.NameOf(tier)));
            }
        }
    }
}
