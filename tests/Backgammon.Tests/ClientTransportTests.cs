using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Verifies the transport seam Unity relies on: the client must let the host supply
    /// its own <see cref="HttpMessageHandler"/> (YetAnotherHttpHandler on IL2CPP) instead
    /// of always building a <see cref="HttpClientHandler"/>.
    /// </summary>
    public sealed class ClientTransportTests
    {
        [Fact]
        public async Task HttpHandlerFactory_IsInvokedWhenTheChannelIsCreated()
        {
            var created = 0;
            var options = new ClientOptions
            {
                ServerAddress = "http://127.0.0.1:1",
                DeviceId = "transport-test",
                ConnectTimeout = TimeSpan.FromSeconds(2),
                HttpHandlerFactory = () =>
                {
                    created++;
                    return new HttpClientHandler();
                },
            };

            await using var client = new BackgammonClient(options, ImmediateDispatcher.Instance, new NullGame());

            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(CancellationToken.None));

            Assert.Equal(1, created);
        }

        [Fact]
        public async Task ConfigureHttpHandler_RunsAfterTheFactory()
        {
            HttpMessageHandler? produced = null;
            HttpMessageHandler? configured = null;

            var options = new ClientOptions
            {
                ServerAddress = "http://127.0.0.1:1",
                DeviceId = "transport-test",
                ConnectTimeout = TimeSpan.FromSeconds(2),
                HttpHandlerFactory = () =>
                {
                    produced = new HttpClientHandler();
                    return produced;
                },
                ConfigureHttpHandler = handler => configured = handler,
            };

            await using var client = new BackgammonClient(options, ImmediateDispatcher.Instance, new NullGame());

            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(CancellationToken.None));

            Assert.NotNull(produced);
            Assert.Same(produced, configured);
        }

        [Fact]
        public void HttpHandlerFactory_DefaultsToNull()
        {
            Assert.Null(new ClientOptions().HttpHandlerFactory);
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
