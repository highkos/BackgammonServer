using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Grpc.Core;
using Grpc.Net.Client;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Unit tests for the Stage 2 client wrappers. They never open a socket: the receiver
    /// dispatch path, the error translator and the session plumbing are all exercised
    /// in-process, which is what makes them fast enough to run on every build.
    /// </summary>
    public sealed class ClientWrapperTests
    {
        // ---------------------------------------------------------------------
        // GameErrorTranslator
        // ---------------------------------------------------------------------

        [Fact]
        public void Translator_DecodesCodeAndMessageFromStatusDetail()
        {
            var rpc = new RpcException(new Status(
                StatusCode.InvalidArgument,
                GameErrorDetail.Format(ErrorCode.ChatRateLimited, "Slow down.")));

            var translated = GameErrorTranslator.Translate(rpc);

            Assert.Equal(ErrorCode.ChatRateLimited, translated.Code);
            Assert.Equal("Slow down.", translated.Message);
            Assert.Same(rpc, translated.InnerException);
        }

        [Fact]
        public void Translator_FallsBackToTrailersWhenDetailIsNotAGameError()
        {
            var trailers = new Metadata
            {
                { GameErrorTrailerKeys.CodeKey, ((int)ErrorCode.FriendBlocked).ToString() },
                { GameErrorTrailerKeys.MessageKey, "Already pending." },
            };

            var rpc = new RpcException(new Status(StatusCode.FailedPrecondition, "opaque"), trailers);

            var translated = GameErrorTranslator.Translate(rpc);

            Assert.Equal(ErrorCode.FriendBlocked, translated.Code);
            Assert.Equal("Already pending.", translated.Message);
        }

        [Fact]
        public void Translator_DefaultsToInternalErrorWithASafeMessage()
        {
            var rpc = new RpcException(new Status(StatusCode.Internal, string.Empty));

            var translated = GameErrorTranslator.Translate(rpc);

            Assert.Equal(ErrorCode.InternalError, translated.Code);
            Assert.Equal("The server rejected the request.", translated.Message);
        }

        [Fact]
        public void Translator_IgnoresAnUnknownNumericCode()
        {
            var rpc = new RpcException(new Status(StatusCode.Internal, "999999|nope"));

            var translated = GameErrorTranslator.Translate(rpc);

            Assert.Equal(ErrorCode.InternalError, translated.Code);
            Assert.Equal("nope", translated.Message);
        }

        [Fact]
        public void Translator_RejectsNull()
        {
            Assert.Throws<ArgumentNullException>(() => GameErrorTranslator.Translate(null!));
        }

        // ---------------------------------------------------------------------
        // ClientSession
        // ---------------------------------------------------------------------

        [Fact]
        public void Session_CarriesTheBearerTokenInCallOptions()
        {
            using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
            var session = new ClientSession(channel, "token-123", new PlayerDto { PlayerId = "p1" });

            var options = session.CreateCallOptions();

            var authorization = Assert.Single(options.Headers!, h => h.Key == "authorization");
            Assert.Equal("Bearer token-123", authorization.Value);
            Assert.False(options.CancellationToken.IsCancellationRequested);
        }

        [Fact]
        public void Session_PropagatesTheCancellationToken()
        {
            using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
            var session = new ClientSession(channel, "t", new PlayerDto());
            using var cts = new CancellationTokenSource();

            var options = session.CreateCallOptions(cts.Token);

            Assert.Equal(cts.Token, options.CancellationToken);
        }

        [Fact]
        public void Session_RejectsMissingArguments()
        {
            using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");

            Assert.Throws<ArgumentNullException>(() => new ClientSession(null!, "t", new PlayerDto()));
            Assert.Throws<ArgumentNullException>(() => new ClientSession(channel, null!, new PlayerDto()));
            Assert.Throws<ArgumentNullException>(() => new ClientSession(channel, "t", null!));
        }

        // ---------------------------------------------------------------------
        // Receiver -> event dispatch
        // ---------------------------------------------------------------------

        [Fact]
        public void ChatReceiver_RaisesMessageReceivedThroughTheDispatcher()
        {
            var dispatcher = new RecordingDispatcher();
            var client = new ChatClient(NewOptions(), dispatcher);
            var received = new List<ChatMessageDto>();
            client.MessageReceived += received.Add;

            var receiver = client.CreateReceiver();
            receiver.OnChatMessage(new ChatMessageDto { MessageId = "m1", Content = "hi" });

            Assert.Equal(1, dispatcher.PostCount);
            var message = Assert.Single(received);
            Assert.Equal("m1", message.MessageId);
        }

        [Fact]
        public void ChatReceiver_IgnoresNullPayloads()
        {
            var dispatcher = new RecordingDispatcher();
            var client = new ChatClient(NewOptions(), dispatcher);
            var raised = 0;
            client.MessageReceived += _ => raised++;
            client.MembersChanged += _ => raised++;

            var receiver = client.CreateReceiver();
            receiver.OnChatMessage(null!);
            receiver.OnChannelMembersChanged(null!);

            Assert.Equal(0, raised);
            Assert.Equal(0, dispatcher.PostCount);
        }

        [Fact]
        public void ChatReceiver_RaisesHiddenAndMembersChanged()
        {
            var dispatcher = new RecordingDispatcher();
            var client = new ChatClient(NewOptions(), dispatcher);
            (string ChannelId, string MessageId)? hidden = null;
            ChannelMembersDto? members = null;
            client.MessageHidden += (channel, message) => hidden = (channel, message);
            client.MembersChanged += m => members = m;

            var receiver = client.CreateReceiver();
            receiver.OnChatMessageHidden("room:lobby", "m9");
            receiver.OnChannelMembersChanged(new ChannelMembersDto { ChannelId = "room:lobby" });

            Assert.Equal(("room:lobby", "m9"), hidden);
            Assert.Equal("room:lobby", members!.ChannelId);
        }

        [Fact]
        public void SocialReceiver_RaisesEveryEvent()
        {
            var dispatcher = new RecordingDispatcher();
            var client = new SocialClient(NewOptions(), dispatcher);
            FriendRequestDto? received = null;
            FriendRequestDto? answered = null;
            string? removed = null;
            PresenceChangedDto? presence = null;
            client.FriendRequestReceived += r => received = r;
            client.FriendRequestAnswered += r => answered = r;
            client.FriendRemoved += id => removed = id;
            client.PresenceChanged += p => presence = p;

            var receiver = client.CreateReceiver();
            receiver.OnFriendRequestReceived(new FriendRequestDto { FriendshipId = "f1" });
            receiver.OnFriendRequestAnswered(new FriendRequestDto { FriendshipId = "f2" });
            receiver.OnFriendRemoved("p7");
            receiver.OnPresenceChanged(new PresenceChangedDto { PlayerId = "p7", IsOnline = true });

            Assert.Equal("f1", received!.FriendshipId);
            Assert.Equal("f2", answered!.FriendshipId);
            Assert.Equal("p7", removed);
            Assert.True(presence!.IsOnline);
            Assert.Equal(4, dispatcher.PostCount);
        }

        [Fact]
        public void SpectatorReceiver_RaisesEveryEvent()
        {
            var dispatcher = new RecordingDispatcher();
            var client = new SpectatorClient(NewOptions(), dispatcher);
            SpectatorEventDto? matchEvent = null;
            SpectatorMatchEndedDto? ended = null;
            (string MatchId, int Count)? count = null;
            client.SpectatorEvent += e => matchEvent = e;
            client.MatchEnded += e => ended = e;
            client.SpectatorCountChanged += (id, c) => count = (id, c);

            var receiver = client.CreateReceiver();
            receiver.OnSpectatorEvent(new SpectatorEventDto { MatchId = "m1", StateVersion = 4 });
            receiver.OnSpectatorMatchEnded(new SpectatorMatchEndedDto { MatchId = "m1" });
            receiver.OnSpectatorCountChanged("m1", 3);

            Assert.Equal(4, matchEvent!.StateVersion);
            Assert.Equal("m1", ended!.MatchId);
            Assert.Equal(("m1", 3), count);
        }

        [Fact]
        public void LeaderboardReceiver_IsEmptyButConstructible()
        {
            var client = new LeaderboardClient(NewOptions(), new RecordingDispatcher());

            Assert.NotNull(client.CreateReceiver());
            Assert.False(client.IsConnected);
        }

        [Fact]
        public void DispatcherFailureDoesNotEscapeTheReceiver()
        {
            var client = new ChatClient(NewOptions(), new ThrowingDispatcher());
            var receiver = client.CreateReceiver();

            // A host whose dispatcher is shutting down must not crash the transport thread.
            receiver.OnChatMessage(new ChatMessageDto { MessageId = "m1" });
        }

        // ---------------------------------------------------------------------
        // Connection guards
        // ---------------------------------------------------------------------

        [Fact]
        public async Task HubCallsFailFastWhenNotConnected()
        {
            var client = new ChatClient(NewOptions(), new RecordingDispatcher());

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => client.HelloAsync());

            Assert.Contains("not connected", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task HubMethodsRejectNullRequests()
        {
            var client = new ChatClient(NewOptions(), new RecordingDispatcher());

            await Assert.ThrowsAsync<ArgumentNullException>(() => client.SendMessageAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetMessagesAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.JoinChannelAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.LeaveChannelAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetPendingMessagesAsync(null!));
        }

        [Fact]
        public async Task DisconnectIsIdempotent()
        {
            var client = new SocialClient(NewOptions(), new RecordingDispatcher());

            await client.DisconnectAsync();
            await client.DisconnectAsync();

            Assert.False(client.IsConnected);
            Assert.Null(client.Session);
        }

        [Fact]
        public async Task DisposedHubRejectsFurtherUse()
        {
            var client = new LeaderboardClient(NewOptions(), new RecordingDispatcher());
            await client.DisposeAsync();

            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetActiveSeasonAsync());
        }

        // ---------------------------------------------------------------------
        // Stage2Clients bundle
        // ---------------------------------------------------------------------

        [Fact]
        public async Task Bundle_ExposesAllFourHubsAndStartsDetached()
        {
            var options = NewOptions();
            var dispatcher = new RecordingDispatcher();
            var owner = new BackgammonClient(options, dispatcher, new NullGame());

            await using var bundle = new Stage2Clients(owner);

            Assert.NotNull(bundle.Chat);
            Assert.NotNull(bundle.Social);
            Assert.NotNull(bundle.Spectator);
            Assert.NotNull(bundle.Leaderboard);
            Assert.False(bundle.IsAttached);
            Assert.True(bundle.WhenAttached.IsCompleted);
        }

        [Fact]
        public void Bundle_RejectsANullClient()
        {
            Assert.Throws<ArgumentNullException>(() => new Stage2Clients(null!));
        }

        [Fact]
        public async Task Bundle_RejectsANullSession()
        {
            var owner = new BackgammonClient(NewOptions(), new RecordingDispatcher(), new NullGame());
            await using var bundle = new Stage2Clients(owner);

            await Assert.ThrowsAsync<ArgumentNullException>(() => bundle.AttachAsync(null!));
        }

        [Fact]
        public async Task Bundle_DetachIsIdempotent()
        {
            var owner = new BackgammonClient(NewOptions(), new RecordingDispatcher(), new NullGame());
            await using var bundle = new Stage2Clients(owner);

            await bundle.DetachAsync();
            await bundle.DetachAsync();

            Assert.False(bundle.IsAttached);
        }

        [Fact]
        public async Task Bundle_DisposeIsIdempotent()
        {
            var owner = new BackgammonClient(NewOptions(), new RecordingDispatcher(), new NullGame());
            var bundle = new Stage2Clients(owner);

            await bundle.DisposeAsync();
            await bundle.DisposeAsync();

            await Assert.ThrowsAsync<ObjectDisposedException>(() => bundle.DetachAsync());
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static ClientOptions NewOptions()
        {
            return new ClientOptions
            {
                ServerAddress = "http://127.0.0.1:1",
                DeviceId = "test-device",
                PreferredDisplayName = "Tester",
            };
        }

        private sealed class RecordingDispatcher : IDispatcher
        {
            private int _postCount;

            public int PostCount => Volatile.Read(ref _postCount);

            public void Post(Action action)
            {
                Interlocked.Increment(ref _postCount);
                action();
            }
        }

        private sealed class ThrowingDispatcher : IDispatcher
        {
            public void Post(Action action)
            {
                throw new InvalidOperationException("dispatcher is shut down");
            }
        }

        private sealed class NullGame : IOnlineGame
        {
            public void OnConnectionStateChanged(ConnectionState state)
            {
            }

            public void OnMatchmakingUpdate(MatchmakingTicketDto ticket)
            {
            }

            public void OnMatchStarted(MatchSnapshotDto snapshot)
            {
            }

            public void OnMatchEvent(MatchEventDto matchEvent, MatchSnapshotDto snapshot)
            {
            }

            public void OnQuickChat(QuickChatMessageDto message)
            {
            }

            public void OnError(ErrorInfo error)
            {
            }
        }
    }
}
