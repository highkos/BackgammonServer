using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Social;
using Backgammon.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>Shared fixture for the social and moderation service tests.</summary>
    internal sealed class SocialFixture : IAsyncDisposable
    {
        private readonly TestDatabase _database;

        public SocialFixture()
        {
            _database = TestDatabase.Create();
            Groups = new SocialGroupRegistry();
            Presence = new PresenceService(
                _database.Factory,
                Groups,
                Options.Create(new SocialOptions { PresenceDebounceMs = 0 }),
                NullLogger<PresenceService>.Instance);

            Social = new SocialService(
                _database.Factory,
                Groups,
                Presence,
                Options.Create(new SocialOptions()),
                Options.Create(new ChatOptions { RequiredTermsVersion = 1 }),
                NullLogger<SocialService>.Instance);

            Reports = new ReportService(
                _database.Factory,
                new ChatGroupRegistry(),
                Options.Create(new ModerationOptions { ReportsPerDay = 10, AutoHideReportThreshold = 2 }),
                NullLogger<ReportService>.Instance);
        }

        public SocialGroupRegistry Groups { get; }

        public PresenceService Presence { get; }

        public SocialService Social { get; }

        public ReportService Reports { get; }

        public TestDatabase Database => _database;

        public void SeedPlayer(string id, string name, bool isBot = false)
        {
            using var db = _database.CreateContext();
            db.Players.Add(new PlayerEntity
            {
                Id = id,
                DisplayName = name,
                DisplayNameNormalized = name.ToUpperInvariant(),
                DeviceHash = "hash-" + id,
                Rating = 1200,
                IsBot = isBot,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                LastSeenAtUtc = DateTimeOffset.UtcNow,
            });

            db.SaveChanges();
        }

        public void SeedMessage(string id, string channelId, string senderId, string content)
        {
            using var db = _database.CreateContext();
            db.ChatMessages.Add(new ChatMessageEntity
            {
                Id = id,
                ChannelId = channelId,
                ChannelKind = ChatChannelKind.Room,
                Sequence = 1,
                SenderId = senderId,
                SenderDisplayName = senderId,
                Content = content,
                ClientMessageId = id,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            });

            db.SaveChanges();
        }

        public async ValueTask DisposeAsync()
        {
            Presence.Dispose();
            await _database.DisposeAsync();
        }
    }

    public sealed class SocialServiceTests
    {
        [Fact]
        public async Task FriendRequestThenAcceptCreatesFriendship()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");

            var request = await fixture.Social.SendFriendRequestAsync("p_a", "p_b", CancellationToken.None);
            Assert.Equal(FriendshipStatus.Pending, request.Status);
            Assert.Equal(FriendRequestDirection.Outgoing, request.Direction);

            var incoming = await fixture.Social.GetFriendsAsync("p_b", CancellationToken.None);
            Assert.Single(incoming.PendingIncoming);

            var accepted = await fixture.Social.RespondFriendRequestAsync(
                "p_b", request.FriendshipId, accept: true, CancellationToken.None);
            Assert.Equal(FriendshipStatus.Accepted, accepted.Status);

            var alice = await fixture.Social.GetFriendsAsync("p_a", CancellationToken.None);
            Assert.Single(alice.Friends);
            Assert.Equal("p_b", alice.Friends[0].PlayerId);
        }

        [Fact]
        public async Task ReverseRequestAutoAccepts()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");

            await fixture.Social.SendFriendRequestAsync("p_a", "p_b", CancellationToken.None);
            var result = await fixture.Social.SendFriendRequestAsync("p_b", "p_a", CancellationToken.None);

            Assert.Equal(FriendshipStatus.Accepted, result.Status);
        }

        [Fact]
        public async Task SelfRequestIsRejected()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");

            var error = await Assert.ThrowsAsync<GameException>(
                () => fixture.Social.SendFriendRequestAsync("p_a", "p_a", CancellationToken.None));
            Assert.Equal(ErrorCode.FriendSelfNotAllowed, error.Code);
        }

        [Fact]
        public async Task UnknownTargetLooksLikeABlock()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");

            var error = await Assert.ThrowsAsync<GameException>(
                () => fixture.Social.SendFriendRequestAsync("p_a", "p_missing", CancellationToken.None));
            Assert.Equal(ErrorCode.FriendBlocked, error.Code);
        }

        [Fact]
        public async Task BlockingDropsTheFriendshipAndPreventsRequests()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");

            var request = await fixture.Social.SendFriendRequestAsync("p_a", "p_b", CancellationToken.None);
            await fixture.Social.RespondFriendRequestAsync("p_b", request.FriendshipId, accept: true, CancellationToken.None);

            await fixture.Social.BlockPlayerAsync("p_b", "p_a", CancellationToken.None);

            var blocked = await fixture.Social.GetBlockedPlayersAsync("p_b", CancellationToken.None);
            Assert.Single(blocked.Players);
            Assert.Equal("p_a", blocked.Players[0].PlayerId);

            var error = await Assert.ThrowsAsync<GameException>(
                () => fixture.Social.SendFriendRequestAsync("p_a", "p_b", CancellationToken.None));
            Assert.Equal(ErrorCode.FriendBlocked, error.Code);

            var alice = await fixture.Social.GetFriendsAsync("p_a", CancellationToken.None);
            Assert.Empty(alice.Friends);
        }

        [Fact]
        public async Task UnblockDoesNotRestoreTheFriendship()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");

            await fixture.Social.BlockPlayerAsync("p_a", "p_b", CancellationToken.None);
            await fixture.Social.UnblockPlayerAsync("p_a", "p_b", CancellationToken.None);

            var blocked = await fixture.Social.GetBlockedPlayersAsync("p_a", CancellationToken.None);
            Assert.Empty(blocked.Players);

            var friends = await fixture.Social.GetFriendsAsync("p_a", CancellationToken.None);
            Assert.Empty(friends.Friends);
        }

        [Fact]
        public async Task FindPlayerHidesBlockedAndSelf()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");

            Assert.NotNull(await fixture.Social.FindPlayerAsync("p_a", "bob", CancellationToken.None));
            Assert.Null(await fixture.Social.FindPlayerAsync("p_a", "alice", CancellationToken.None));

            await fixture.Social.BlockPlayerAsync("p_b", "p_a", CancellationToken.None);
            Assert.Null(await fixture.Social.FindPlayerAsync("p_a", "bob", CancellationToken.None));
        }

        [Fact]
        public async Task AcceptTermsRecordsTheVersion()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");

            var result = await fixture.Social.AcceptTermsAsync("p_a", 1, CancellationToken.None);
            Assert.Equal(1, result.TermsAcceptedVersion);

            var error = await Assert.ThrowsAsync<GameException>(
                () => fixture.Social.AcceptTermsAsync("p_a", 99, CancellationToken.None));
            Assert.Equal(ErrorCode.InvalidRequest, error.Code);
        }
    }

    public sealed class ReportServiceTests
    {
        [Fact]
        public async Task DuplicateReportIsRejected()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");
            fixture.SeedMessage("msg1", "room:lobby", "p_b", "hello");

            await fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "msg1", ReportReason.Spam, null, CancellationToken.None);

            var error = await Assert.ThrowsAsync<GameException>(() => fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "msg1", ReportReason.Spam, null, CancellationToken.None));
            Assert.Equal(ErrorCode.ReportDuplicate, error.Code);
        }

        [Fact]
        public async Task ReportingOwnMessageIsRejected()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedMessage("msg1", "room:lobby", "p_a", "hello");

            var error = await Assert.ThrowsAsync<GameException>(() => fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "msg1", ReportReason.Spam, null, CancellationToken.None));
            Assert.Equal(ErrorCode.InvalidRequest, error.Code);
        }

        [Fact]
        public async Task MissingTargetIsRejected()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");

            var error = await Assert.ThrowsAsync<GameException>(() => fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "nope", ReportReason.Spam, null, CancellationToken.None));
            Assert.Equal(ErrorCode.ReportTargetNotFound, error.Code);
        }

        [Fact]
        public async Task EnoughDistinctReportersHideTheMessage()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");
            fixture.SeedPlayer("p_c", "Carol");
            fixture.SeedMessage("msg1", "room:lobby", "p_b", "bad words");

            await fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "msg1", ReportReason.Harassment, null, CancellationToken.None);

            using (var db = fixture.Database.CreateContext())
            {
                Assert.False(db.ChatMessages.Single(m => m.Id == "msg1").IsHidden);
            }

            await fixture.Reports.SubmitAsync(
                "p_c", ReportTargetType.Message, "msg1", ReportReason.Harassment, null, CancellationToken.None);

            using (var db = fixture.Database.CreateContext())
            {
                Assert.True(db.ChatMessages.Single(m => m.Id == "msg1").IsHidden);
            }
        }

        [Fact]
        public async Task ReportStoresAContentSnapshot()
        {
            await using var fixture = new SocialFixture();
            fixture.SeedPlayer("p_a", "Alice");
            fixture.SeedPlayer("p_b", "Bob");
            fixture.SeedMessage("msg1", "room:lobby", "p_b", "the original text");

            var result = await fixture.Reports.SubmitAsync(
                "p_a", ReportTargetType.Message, "msg1", ReportReason.Spam, "note", CancellationToken.None);

            using var db = fixture.Database.CreateContext();
            var report = db.Reports.Single(r => r.Id == result.ReportId);
            Assert.Equal("the original text", report.ContentSnapshot);
            Assert.Equal("p_b", report.TargetPlayerId);
            Assert.Equal("note", report.Note);
        }
    }
}
