using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Protocol;
using Grpc.Core;
using MagicOnion;
using MagicOnion.Client;

namespace Backgammon.Client
{
    /// <summary>
    /// Base class for the Stage 2 hub clients (chat, social, spectator, leaderboard).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each hub client owns exactly one MagicOnion streaming hub connection on the shared
    /// <see cref="ClientSession.Channel"/>. MagicOnion does not preserve a hub instance
    /// across a dropped connection, so the connection is rebuilt from scratch whenever
    /// <see cref="BackgammonClient"/> publishes a new session (ADR-008).
    /// </para>
    /// <para>
    /// The hubs are deliberately independent: a chat hub failure never touches the match
    /// hub, and vice versa (ADR-027).
    /// </para>
    /// </remarks>
    public abstract class Stage2HubClient<THub, TReceiver> : IAsyncDisposable
        where THub : class, IStreamingHub<THub, TReceiver>
    {
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly ClientOptions _options;
        private readonly IDispatcher _dispatcher;

        private THub? _hub;
        private ClientSession? _session;
        private bool _disposed;

        protected Stage2HubClient(ClientOptions options, IDispatcher dispatcher)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        /// <summary>Marshals receiver callbacks onto the caller's thread.</summary>
        protected IDispatcher Dispatcher => _dispatcher;

        /// <summary>Client configuration, for timeouts and logging.</summary>
        protected ClientOptions Options => _options;

        /// <summary>True when the hub connection is open.</summary>
        public bool IsConnected => _hub is not null;

        /// <summary>The session this hub is bound to, or <c>null</c> when disconnected.</summary>
        public ClientSession? Session => _session;

        /// <summary>Creates the receiver that forwards server callbacks to this client's events.</summary>
        protected internal abstract TReceiver CreateReceiver();

        /// <summary>Opens the hub on <paramref name="session"/>. Idempotent for the same session.</summary>
        public async Task ConnectAsync(ClientSession session, CancellationToken cancellationToken = default)
        {
            if (session is null)
            {
                throw new ArgumentNullException(nameof(session));
            }

            ThrowIfDisposed();

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_hub is not null && ReferenceEquals(_session, session))
                {
                    return;
                }

                await DisposeHubAsync().ConfigureAwait(false);

                var hubOptions = StreamingHubClientOptions
                    .CreateWithDefault(
                        host: _options.ServerAddress,
                        callOptions: session.CreateCallOptions(cancellationToken),
                        serializerProvider: null,
                        logger: null)
                    .WithClientHeartbeatInterval(_options.HeartbeatInterval)
                    .WithClientHeartbeatTimeout(_options.HeartbeatTimeout);

                _hub = await StreamingHubClient.ConnectAsync<THub, TReceiver>(
                        session.Channel,
                        CreateReceiver(),
                        hubOptions,
                        StreamingHubClientFactoryProvider.Default,
                        cancellationToken)
                    .ConfigureAwait(false);

                _session = session;
                Log("Hub connected.");
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Closes the hub connection. Safe to call when already disconnected.</summary>
        public async Task DisconnectAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await DisposeHubAsync().ConfigureAwait(false);
                _session = null;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await DisconnectAsync().ConfigureAwait(false);
            _gate.Dispose();
        }

        /// <summary>Invokes a hub method, translating gRPC failures into <see cref="GameErrorException"/>.</summary>
        protected async Task<T> CallAsync<T>(Func<THub, Task<T>> call)
        {
            if (call is null)
            {
                throw new ArgumentNullException(nameof(call));
            }

            ThrowIfDisposed();

            var hub = _hub;
            if (hub is null)
            {
                throw new InvalidOperationException("The " + GetType().Name + " is not connected.");
            }

            try
            {
                return await call(hub).ConfigureAwait(false);
            }
            catch (RpcException ex)
            {
                throw GameErrorTranslator.Translate(ex);
            }
        }

        /// <summary>Invokes a void hub method, translating gRPC failures.</summary>
        protected async Task CallAsync(Func<THub, Task> call)
        {
            if (call is null)
            {
                throw new ArgumentNullException(nameof(call));
            }

            ThrowIfDisposed();

            var hub = _hub;
            if (hub is null)
            {
                throw new InvalidOperationException("The " + GetType().Name + " is not connected.");
            }

            try
            {
                await call(hub).ConfigureAwait(false);
            }
            catch (RpcException ex)
            {
                throw GameErrorTranslator.Translate(ex);
            }
        }

        /// <summary>Raises a receiver callback on the dispatcher, swallowing handler failures.</summary>
        protected void Dispatch(Action action)
        {
            try
            {
                _dispatcher.Post(action);
            }
            catch (Exception ex)
            {
                Log("Dispatcher threw: " + ex.Message);
            }
        }

        /// <summary>Writes a diagnostic line through <see cref="ClientOptions.Log"/>.</summary>
        protected void Log(string message)
        {
            _options.Log?.Invoke("[backgammon-client] " + GetType().Name + ": " + message);
        }

        private async Task DisposeHubAsync()
        {
            var hub = _hub;
            _hub = null;

            if (hub is null)
            {
                return;
            }

            try
            {
                await hub.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The shared channel may already be gone; that is expected during a reconnect.
                Log("Hub dispose failed: " + ex.Message);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(GetType().Name);
            }
        }
    }
}
