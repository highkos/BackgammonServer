using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Contracts.Services;
using Backgammon.TestClient.Harness;
using Backgammon.Tests.Support;
using Grpc.Core;
using Grpc.Net.Client;
using MagicOnion;
using MagicOnion.Client;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>Collects chat callbacks for one connection.</summary>
    internal sealed class ChatReceiver : IChatHubReceiver
    {
        private readonly ConcurrentQueue<ChatMessageDto> _messages = new ConcurrentQueue<ChatMessageDto>();

        public IReadOnlyList<ChatMessageDto> Messages => _messages.ToArray();

        public void OnChatMessage(ChatMessageDto message) => _messages.Enqueue(message);

        public void OnChatMessageHidden(string channelId, string messageId)
        {
        }

        public void OnChannelMembersChanged(ChannelMembersDto members)
        {
        }
    }

    /// <summary>Collects social callbacks for one connection.</summary>
    internal sealed class SocialReceiver : ISocialHubReceiver
    {
        private readonly ConcurrentQueue<FriendRequestDto> _incoming = new ConcurrentQueue<FriendRequestDto>();

        public IReadOnlyList<FriendRequestDto> Incoming => _incoming.ToArray();

        public void OnFriendRequestReceived(FriendRequestDto request) => _incoming.Enqueue(request);

        public void OnFriendRequestAnswered(FriendRequestDto request)
        {
        }

        public void OnFriendRemoved(string playerId)
        {
        }

        public void OnPresenceChanged(PresenceChangedDto presence)
        {
        }
    }

    /// <summary>One authenticated connection to a Stage 2 hub.</summary>
    internal sealed class Stage2Connection<TReceiver> : IAsyncDisposable
        where TReceiver : class
    {
        private readonly GrpcChannel _channel;
        private readonly object _hub;

        private Stage2Connection(GrpcChannel channel, object hub, string playerId, string accessToken)
        {
            _channel = channel;
            _hub = hub;
            PlayerId = playerId;
            AccessToken = accessToken;
        }

        public string PlayerId { get; }

        public string AccessToken { get; }

        public static async Task<(Stage2Connection<TReceiver> Connection, THub Hub)> ConnectAsync<THub>(
            string serverAddress,
            string deviceId,
            string displayName,
            TReceiver receiver)
            where THub : class, IStreamingHub<THub, TReceiver>
        {
            var channel = GrpcChannel.ForAddress(serverAddress, new GrpcChannelOptions
            {
                HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true },
            });

            var auth = MagicOnionClient.Create<IBackgammonAuthService>(channel);
            var login = await auth.GuestLoginAsync(new GuestLoginRequest
            {
                DeviceId = deviceId,
                PreferredDisplayName = displayName,
                ProtocolVersion = ProtocolVersion.Current,
            }).ResponseAsync;

            var options = StreamingHubClientOptions
                .CreateWithDefault(
                    host: serverAddress,
                    callOptions: new CallOptions(new Metadata { { "authorization", "Bearer " + login.AccessToken } }),
                    serializerProvider: null,
                    logger: null)
                .WithClientHeartbeatInterval(TimeSpan.FromSeconds(10))
                .WithClientHeartbeatTimeout(TimeSpan.FromSeconds(30));

            var hub = await StreamingHubClient.ConnectAsync<THub, TReceiver>(
                channel,
                receiver,
                options,
                StreamingHubClientFactoryProvider.Default,
                CancellationToken.None);

            return (new Stage2Connection<TReceiver>(channel, hub, login.Player.PlayerId, login.AccessToken), hub);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await ((IAsyncDisposable)_hub).DisposeAsync();
            }
            catch (Exception)
            {
            }

            await _channel.ShutdownAsync();
            _channel.Dispose();
        }
    }

    [Collection(ServerCollection.Name)]
    public sealed class Stage2IntegrationTests
    {
        private readonly ServerFixture _fixture;

        public Stage2IntegrationTests(ServerFixture fixture)
        {
            _fixture = fixture;
        }

        /// <summary>Accepts the user-content terms, which chat requires before the first message.</summary>
        private static async Task AcceptTermsAsync(string serverAddress, string accessToken)
        {
            var channel = GrpcChannel.ForAddress(serverAddress, new GrpcChannelOptions
            {
                HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true },
            });

            var options = StreamingHubClientOptions
                .CreateWithDefault(
                    host: serverAddress,
                    callOptions: new CallOptions(new Metadata { { "authorization", "Bearer " + accessToken } }),
                    serializerProvider: null,
                    logger: null);

            var hub = await StreamingHubClient.ConnectAsync<ISocialHub, ISocialHubReceiver>(
                channel,
                new SocialReceiver(),
                options,
                StreamingHubClientFactoryProvider.Default,
                CancellationToken.None);

            try
            {
                await hub.AcceptTermsAsync(new AcceptTermsRequest { TermsVersion = 1 });
            }
            finally
            {
                await hub.DisposeAsync();
                await channel.ShutdownAsync();
                channel.Dispose();
            }
        }

        private static string Device(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N");

        [Fact]
        public async Task ChatHub_SeedsRoomsAndDeliversMessagesToMembers()
        {
            var aliceReceiver = new ChatReceiver();
            var bobReceiver = new ChatReceiver();

            var (alice, aliceHub) = await Stage2Connection<IChatHubReceiver>.ConnectAsync<IChatHub>(
                _fixture.Server.ServerAddress, Device("chat-a"), "ChatAlice", aliceReceiver);
            var (bob, bobHub) = await Stage2Connection<IChatHubReceiver>.ConnectAsync<IChatHub>(
                _fixture.Server.ServerAddress, Device("chat-b"), "ChatBob", bobReceiver);

            await using (alice)
            await using (bob)
            {
                await AcceptTermsAsync(_fixture.Server.ServerAddress, alice.AccessToken);
                await AcceptTermsAsync(_fixture.Server.ServerAddress, bob.AccessToken);

                var hello = await aliceHub.HelloAsync();
                Assert.NotNull(hello);

                var rooms = await aliceHub.ListRoomsAsync();
                Assert.Contains(rooms.Rooms, r => r.RoomId == "tr-general");

                await aliceHub.JoinChannelAsync(new JoinChannelRequest { ChannelId = "room:tr-general" });
                await bobHub.JoinChannelAsync(new JoinChannelRequest { ChannelId = "room:tr-general" });

                var sent = await aliceHub.SendMessageAsync(new SendMessageRequest
                {
                    ChannelId = "room:tr-general",
                    Content = "merhaba dunya",
                    ClientMessageId = Guid.NewGuid().ToString("N"),
                });

                Assert.True(sent.Message.Sequence > 0);

                await Wait.UntilAsync(
                    () => bobReceiver.Messages.Any(m => m.Content == "merhaba dunya"),
                    "Bob receives the room message",
                    10000);

                var received = bobReceiver.Messages.First(m => m.Content == "merhaba dunya");
                Assert.False(received.IsMine);
                Assert.Equal(alice.PlayerId, received.SenderId);
            }
        }

        [Fact]
        public async Task ChatHub_ReplayedClientMessageIdIsIdempotent()
        {
            var receiver = new ChatReceiver();
            var (alice, hub) = await Stage2Connection<IChatHubReceiver>.ConnectAsync<IChatHub>(
                _fixture.Server.ServerAddress, Device("chat-idem"), "IdemAlice", receiver);

            await using (alice)
            {
                await AcceptTermsAsync(_fixture.Server.ServerAddress, alice.AccessToken);
                await hub.JoinChannelAsync(new JoinChannelRequest { ChannelId = "room:tr-general" });

                var clientMessageId = Guid.NewGuid().ToString("N");
                var request = new SendMessageRequest
                {
                    ChannelId = "room:tr-general",
                    Content = "tekrar",
                    ClientMessageId = clientMessageId,
                };

                var first = await hub.SendMessageAsync(request);
                var second = await hub.SendMessageAsync(request);

                Assert.Equal(first.Message.MessageId, second.Message.MessageId);
                Assert.Equal(first.Message.Sequence, second.Message.Sequence);
            }
        }

        [Fact]
        public async Task ChatHub_RejectsChannelsTheCallerCannotAccess()
        {
            var receiver = new ChatReceiver();
            var (alice, hub) = await Stage2Connection<IChatHubReceiver>.ConnectAsync<IChatHub>(
                _fixture.Server.ServerAddress, Device("chat-deny"), "DenyAlice", receiver);

            await using (alice)
            {
                await AcceptTermsAsync(_fixture.Server.ServerAddress, alice.AccessToken);

                var error = await Assert.ThrowsAsync<RpcException>(() => hub.SendMessageAsync(new SendMessageRequest
                {
                    ChannelId = "match:m_does_not_exist",
                    Content = "hello",
                    ClientMessageId = Guid.NewGuid().ToString("N"),
                }));

                Assert.Equal(StatusCode.NotFound, error.StatusCode);
                Assert.Contains(((int)ErrorCode.ChatChannelNotFound).ToString(), error.Status.Detail, StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task SocialHub_FriendRequestRoundTrip()
        {
            var aliceReceiver = new SocialReceiver();
            var bobReceiver = new SocialReceiver();

            var (alice, aliceHub) = await Stage2Connection<ISocialHubReceiver>.ConnectAsync<ISocialHub>(
                _fixture.Server.ServerAddress, Device("soc-a"), "SocAlice", aliceReceiver);
            var (bob, bobHub) = await Stage2Connection<ISocialHubReceiver>.ConnectAsync<ISocialHub>(
                _fixture.Server.ServerAddress, Device("soc-b"), "SocBob", bobReceiver);

            await using (alice)
            await using (bob)
            {
                var found = await aliceHub.FindPlayerAsync("SocBob");
                Assert.NotNull(found);
                Assert.Equal(bob.PlayerId, found!.PlayerId);

                var request = await aliceHub.SendFriendRequestAsync(new SendFriendRequest { TargetPlayerId = bob.PlayerId });
                Assert.Equal(FriendshipStatus.Pending, request.Status);

                await Wait.UntilAsync(
                    () => bobReceiver.Incoming.Count == 1,
                    "Bob receives the friend request",
                    10000);

                var accepted = await bobHub.RespondFriendRequestAsync(new RespondFriendRequest
                {
                    FriendshipId = request.FriendshipId,
                    Accept = true,
                });

                Assert.Equal(FriendshipStatus.Accepted, accepted.Status);

                var aliceFriends = await aliceHub.GetFriendsAsync();
                Assert.Contains(aliceFriends.Friends, f => f.PlayerId == bob.PlayerId);
            }
        }

        [Fact]
        public async Task SocialHub_BlockHidesThePlayerFromSearch()
        {
            var aliceReceiver = new SocialReceiver();
            var bobReceiver = new SocialReceiver();

            var (alice, aliceHub) = await Stage2Connection<ISocialHubReceiver>.ConnectAsync<ISocialHub>(
                _fixture.Server.ServerAddress, Device("blk-a"), "BlkAlice", aliceReceiver);
            var (bob, bobHub) = await Stage2Connection<ISocialHubReceiver>.ConnectAsync<ISocialHub>(
                _fixture.Server.ServerAddress, Device("blk-b"), "BlkBob", bobReceiver);

            await using (alice)
            await using (bob)
            {
                await bobHub.BlockPlayerAsync(new BlockPlayerRequest { TargetPlayerId = alice.PlayerId });

                Assert.Null(await aliceHub.FindPlayerAsync("BlkBob"));

                var blocked = await bobHub.GetBlockedPlayersAsync();
                Assert.Contains(blocked.Players, p => p.PlayerId == alice.PlayerId);

                await bobHub.UnblockPlayerAsync(new BlockPlayerRequest { TargetPlayerId = alice.PlayerId });
                Assert.NotNull(await aliceHub.FindPlayerAsync("BlkBob"));
            }
        }

        [Fact]
        public async Task LeaderboardHub_ReturnsTheActiveSeason()
        {
            var receiver = new ChatReceiver();
            var (alice, hub) = await Stage2Connection<IChatHubReceiver>.ConnectAsync<IChatHub>(
                _fixture.Server.ServerAddress, Device("lb"), "LbAlice", receiver);

            await using (alice)
            {
                var channel = GrpcChannel.ForAddress(_fixture.Server.ServerAddress, new GrpcChannelOptions
                {
                    HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true },
                });

                var options = StreamingHubClientOptions
                    .CreateWithDefault(
                        host: _fixture.Server.ServerAddress,
                        callOptions: new CallOptions(new Metadata { { "authorization", "Bearer " + alice.AccessToken } }),
                        serializerProvider: null,
                        logger: null);

                var leaderboardReceiver = new LeaderboardReceiver();
                var leaderboardHub = await StreamingHubClient.ConnectAsync<ILeaderboardHub, ILeaderboardHubReceiver>(
                    channel,
                    leaderboardReceiver,
                    options,
                    StreamingHubClientFactoryProvider.Default,
                    CancellationToken.None);

                try
                {
                    var season = await leaderboardHub.GetActiveSeasonAsync();
                    Assert.NotNull(season);
                    Assert.True(season!.IsActive);

                    var board = await leaderboardHub.GetLeaderboardAsync(new LeaderboardRequest
                    {
                        Scope = LeaderboardScope.Global,
                        Limit = 10,
                    });

                    Assert.Equal(LeaderboardScope.Global, board.Scope);
                    Assert.NotNull(board.Entries);
                }
                finally
                {
                    await leaderboardHub.DisposeAsync();
                    await channel.ShutdownAsync();
                    channel.Dispose();
                }
            }
        }

        private sealed class LeaderboardReceiver : ILeaderboardHubReceiver
        {
        }
    }
}
