using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Contracts.Services;
using Grpc.Core;
using Grpc.Net.Client;
using MagicOnion.Client;

namespace Backgammon.Client
{
    /// <summary>
    /// UI-agnostic Backgammon client: guest login, matchmaking, match messaging,
    /// automatic reconnect with jittered exponential backoff and full session recovery.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MagicOnion StreamingHub does not preserve a hub instance or its group membership
    /// across a dropped connection, so recovery is implemented here and on the server's
    /// match-session layer. The reconnect sequence is:
    /// </para>
    /// <list type="number">
    /// <item>re-authenticate (the access token may have expired while offline);</item>
    /// <item>open a new hub connection;</item>
    /// <item><c>GetActiveMatchAsync</c> to find the unfinished match;</item>
    /// <item><c>JoinMatchAsync</c> to rejoin the match group;</item>
    /// <item><c>RequestSnapshotAsync</c> to rebuild the view from authoritative state.</item>
    /// </list>
    /// <para>
    /// The client never trusts its own clock or its own copy of the state: every mutation
    /// is confirmed by the server and every mismatch is repaired with a snapshot.
    /// </para>
    /// </remarks>
    public sealed class BackgammonClient : IAsyncDisposable
    {
        private readonly ClientOptions _options;
        private readonly IDispatcher _dispatcher;
        private readonly IOnlineGame _game;
        private readonly SemaphoreSlim _connectGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly object _stateLock = new object();

        private static readonly Random JitterSource = new Random();

        private GrpcChannel? _channel;
        private IBackgammonHub? _hub;
        private Task? _watchTask;
        private LoginResponse? _login;
        private ClientSession? _session;
        private MatchSnapshotDto? _snapshot;
        private string? _ticketId;
        private long _clientSeq;
        private int _reconnectAttempt;
        private int _reconnectLoopActive;
        private ConnectionState _state = ConnectionState.Disconnected;
        private bool _closed;
        private bool _disposed;

        public BackgammonClient(ClientOptions options, IDispatcher dispatcher, IOnlineGame game)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _game = game ?? throw new ArgumentNullException(nameof(game));

            if (string.IsNullOrWhiteSpace(_options.ServerAddress))
            {
                throw new ArgumentException("ServerAddress is required.", nameof(options));
            }
        }

        /// <summary>Current connection state.</summary>
        public ConnectionState State
        {
            get { lock (_stateLock) { return _state; } }
        }

        /// <summary>The configuration this instance was created with.</summary>
        public ClientOptions Options => _options;

        /// <summary>
        /// The dispatcher used to marshal every callback onto the host's thread. Shared with
        /// the Stage 2 hub clients so all callbacks arrive on the same thread.
        /// </summary>
        public IDispatcher Dispatcher => _dispatcher;

        /// <summary>The logged-in player, or <c>null</c> before the first successful login.</summary>
        public PlayerDto? Player
        {
            get { lock (_stateLock) { return _login?.Player; } }
        }

        /// <summary>The client's current authoritative view of the match, if any.</summary>
        public MatchSnapshotDto? Snapshot
        {
            get { lock (_stateLock) { return _snapshot; } }
        }

        /// <summary>True when the hub is connected and the session has been recovered.</summary>
        public bool IsConnected => State == ConnectionState.Connected;

        /// <summary>
        /// The authenticated connection shared with the Stage 2 hub clients (chat, social,
        /// spectator, leaderboard), or <c>null</c> before the first successful login.
        /// </summary>
        public ClientSession? Session
        {
            get { lock (_stateLock) { return _session; } }
        }

        /// <summary>
        /// Raised on the dispatcher whenever a new authenticated session becomes available,
        /// including after every successful reconnect. Hub clients re-attach here.
        /// </summary>
        public event Action<ClientSession>? SessionEstablished;

        // ---------------------------------------------------------------------
        // Public API
        // ---------------------------------------------------------------------

        /// <summary>
        /// Performs guest login and opens the hub. Safe to call once; subsequent calls
        /// return the existing session.
        /// </summary>
        public async Task<LoginResponse> ConnectAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (string.IsNullOrWhiteSpace(_options.DeviceId))
            {
                throw new InvalidOperationException("ClientOptions.DeviceId is required for guest login.");
            }

            await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_hub is not null && State == ConnectionState.Connected)
                {
                    return _login!;
                }

                SetState(ConnectionState.Connecting);
                var login = await LoginAsync(cancellationToken).ConfigureAwait(false);
                await OpenHubAsync(login, cancellationToken).ConfigureAwait(false);
                await RecoverSessionAsync(cancellationToken).ConfigureAwait(false);

                SetState(ConnectionState.Connected);
                StartWatchdog();
                return login;
            }
            catch
            {
                SetState(ConnectionState.Disconnected);
                throw;
            }
            finally
            {
                _connectGate.Release();
            }
        }

        /// <summary>Joins the matchmaking queue with the chosen match settings.</summary>
        public async Task<MatchmakingTicketDto> EnqueueAsync(MatchPreferencesDto? preferences, CancellationToken cancellationToken = default)
        {
            var ticket = await CallHubAsync(
                hub => hub.EnqueueAsync(new EnqueueRequest
                {
                    ProtocolVersion = ProtocolVersion.Current,
                    Preferences = preferences,
                }),
                cancellationToken).ConfigureAwait(false);

            RememberTicket(ticket);
            return ticket;
        }

        /// <summary>Joins the matchmaking queue with server-default match settings.</summary>
        public Task<MatchmakingTicketDto> EnqueueAsync(CancellationToken cancellationToken = default)
        {
            return EnqueueAsync(null, cancellationToken);
        }

        /// <summary>Leaves the matchmaking queue.</summary>
        public async Task<MatchmakingTicketDto> CancelMatchmakingAsync(CancellationToken cancellationToken = default)
        {
            string? ticketId;
            lock (_stateLock)
            {
                ticketId = _ticketId;
            }

            var ticket = await CallHubAsync(
                hub => hub.CancelMatchmakingAsync(new CancelMatchmakingRequest { TicketId = ticketId ?? string.Empty }),
                cancellationToken).ConfigureAwait(false);

            RememberTicket(ticket);
            return ticket;
        }

        /// <summary>Returns the current matchmaking ticket.</summary>
        public async Task<MatchmakingTicketDto> GetMatchmakingStatusAsync(CancellationToken cancellationToken = default)
        {
            var ticket = await CallHubAsync(hub => hub.GetMatchmakingStatusAsync(), cancellationToken)
                .ConfigureAwait(false);

            RememberTicket(ticket);
            return ticket;
        }

        /// <summary>
        /// Submits one atomic turn. The client assigns <c>ClientSeq</c> and echoes the
        /// state version it based the turn on, so the server can reject stale input.
        /// </summary>
        public async Task<TurnResultDto> SubmitTurnAsync(MoveDto[] moves, CancellationToken cancellationToken = default)
        {
            if (moves is null)
            {
                throw new ArgumentNullException(nameof(moves));
            }

            var snapshot = RequireSnapshot();

            var submission = new TurnSubmissionDto
            {
                MatchId = snapshot.State.MatchId,
                ClientSeq = Interlocked.Increment(ref _clientSeq),
                ExpectedStateVersion = snapshot.State.StateVersion,
                Moves = moves,
            };

            var result = await CallHubAsync(hub => hub.SubmitTurnAsync(submission), cancellationToken).ConfigureAwait(false);
            ApplyState(result.State);
            return result;
        }

        /// <summary>
        /// Low-level turn submission. The caller owns <c>ClientSeq</c> and
        /// <c>ExpectedStateVersion</c>; prefer the overload that assigns them.
        /// </summary>
        public async Task<TurnResultDto> SubmitTurnAsync(TurnSubmissionDto submission, CancellationToken cancellationToken = default)
        {
            if (submission is null)
            {
                throw new ArgumentNullException(nameof(submission));
            }

            var result = await CallHubAsync(hub => hub.SubmitTurnAsync(submission), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(result.State);
            return result;
        }

        /// <summary>
        /// Rolls the dice when the match was created with <c>AutoRoll = false</c>. The client
        /// should call this from the "Roll" button; the server rejects it otherwise.
        /// </summary>
        public async Task<MatchStateDto> RollDiceAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var request = new RollDiceRequest
            {
                MatchId = snapshot.State.MatchId,
                ExpectedStateVersion = snapshot.State.StateVersion,
            };

            var state = await CallHubAsync(hub => hub.RollDiceAsync(request), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(state);
            return state;
        }

        /// <summary>
        /// Resigns the current match; the opponent wins immediately. The outcome is recorded as
        /// <see cref="MatchEndReason.Resignation"/>.
        /// </summary>
        public async Task<MatchStateDto> ResignAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var request = new ResignRequest
            {
                MatchId = snapshot.State.MatchId,
                ExpectedStateVersion = snapshot.State.StateVersion,
            };

            var state = await CallHubAsync(hub => hub.ResignAsync(request), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(state);
            return state;
        }

        /// <summary>
        /// Switches the roll mode mid-match. Turning auto-roll off before the current dice are
        /// rolled waits for a manual roll; otherwise it takes effect next turn. Turning it on
        /// while a manual roll is pending rolls immediately, unless a cube answer is pending.
        /// </summary>
        public async Task<MatchStateDto> SetAutoRollAsync(bool autoRoll, CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var request = new SetAutoRollRequest
            {
                MatchId = snapshot.State.MatchId,
                ExpectedStateVersion = snapshot.State.StateVersion,
                AutoRoll = autoRoll,
            };

            var state = await CallHubAsync(hub => hub.SetAutoRollAsync(request), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(state);
            return state;
        }

        /// <summary>
        /// Offers the doubling cube to the opponent. Only the side on turn, before playing a
        /// checker, may offer.
        /// </summary>
        public async Task<MatchStateDto> OfferDoubleAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var request = new CubeOfferRequest
            {
                MatchId = snapshot.State.MatchId,
                ExpectedStateVersion = snapshot.State.StateVersion,
            };

            var state = await CallHubAsync(hub => hub.OfferDoubleAsync(request), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(state);
            return state;
        }

        /// <summary>Accepts (<paramref name="accept"/> = true) or declines the pending cube offer.</summary>
        public async Task<MatchStateDto> RespondToDoubleAsync(bool accept, CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var request = new CubeResponseRequest
            {
                MatchId = snapshot.State.MatchId,
                ExpectedStateVersion = snapshot.State.StateVersion,
                Accept = accept,
            };

            var state = await CallHubAsync(hub => hub.RespondToDoubleAsync(request), cancellationToken)
                .ConfigureAwait(false);

            ApplyState(state);
            return state;
        }

        /// <summary>Sends a predefined quick-chat message to the opponent.</summary>
        public async Task SendQuickChatAsync(string quickChatId, CancellationToken cancellationToken = default)
        {
            if (!QuickChatCatalog.IsKnown(quickChatId))
            {
                throw new ArgumentException("Unknown quick-chat identifier: " + quickChatId, nameof(quickChatId));
            }

            var snapshot = RequireSnapshot();

            var message = new QuickChatMessageDto
            {
                MatchId = snapshot.State.MatchId,
                QuickChatId = quickChatId,
            };

            await CallHubAsync(hub => hub.SendQuickChatAsync(message), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Joins a match group and stores the returned snapshot. Normally called
        /// automatically when matchmaking reports a match; exposed for explicit joins.
        /// </summary>
        public async Task<MatchSnapshotDto> JoinMatchAsync(string matchId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(matchId))
            {
                throw new ArgumentException("matchId is required.", nameof(matchId));
            }

            int knownVersion;
            lock (_stateLock)
            {
                knownVersion = _snapshot is not null &&
                               string.Equals(_snapshot.State.MatchId, matchId, StringComparison.Ordinal)
                    ? _snapshot.State.StateVersion
                    : 0;
            }

            var snapshot = await CallHubAsync(
                hub => hub.JoinMatchAsync(new JoinMatchRequest { MatchId = matchId, KnownStateVersion = knownVersion }),
                cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                _snapshot = snapshot;
                SeedClientSeq(snapshot.State, snapshot.YouAreWhite);
            }

            Dispatch(() => _game.OnMatchStarted(snapshot));
            return snapshot;
        }

        /// <summary>Pulls a full snapshot for the current match.</summary>
        public async Task<MatchSnapshotDto> RequestSnapshotAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = RequireSnapshot();

            var fresh = await CallHubAsync(
                hub => hub.RequestSnapshotAsync(new RequestSnapshotRequest { MatchId = snapshot.State.MatchId }),
                cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                _snapshot = fresh;
                SeedClientSeq(fresh.State, fresh.YouAreWhite);
            }

            return fresh;
        }

        /// <summary>Leaves the match group without forfeiting.</summary>
        public async Task LeaveMatchAsync(CancellationToken cancellationToken = default)
        {
            MatchSnapshotDto? snapshot;
            lock (_stateLock)
            {
                snapshot = _snapshot;
            }

            if (snapshot is null)
            {
                return;
            }

            await CallHubAsync(
                hub => hub.LeaveMatchAsync(new LeaveMatchRequest { MatchId = snapshot.State.MatchId }),
                cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                _snapshot = null;
            }
        }

        /// <summary>
        /// Closes the client and stops reconnecting. Call this when the user leaves the
        /// game; a dropped network connection must not call it.
        /// </summary>
        public async Task CloseAsync()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _lifetime.Cancel();
            SetState(ConnectionState.Closed);

            await TearDownHubAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Simulates an abrupt network loss: the hub and channel are torn down without
        /// marking the client as closed, so the automatic reconnect loop takes over.
        /// This is the behaviour a real Wi-Fi/4G drop produces; use it instead of
        /// <see cref="CloseAsync"/> when testing reconnection.
        /// </summary>
        public async Task SimulateConnectionLossAsync()
        {
            if (_closed || _disposed)
            {
                return;
            }

            Log("Simulated connection loss.");
            SetState(ConnectionState.Reconnecting);
            await TearDownHubAsync().ConfigureAwait(false);

            _ = Task.Run(ReconnectLoopAsync);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await CloseAsync().ConfigureAwait(false);

            _lifetime.Dispose();
            _connectGate.Dispose();
        }

        // ---------------------------------------------------------------------
        // Connection plumbing
        // ---------------------------------------------------------------------

        private async Task<LoginResponse> LoginAsync(CancellationToken cancellationToken)
        {
            var channel = CreateChannel();
            var auth = MagicOnionClient.Create<IBackgammonAuthService>(channel);

            var request = new GuestLoginRequest
            {
                DeviceId = _options.DeviceId,
                PreferredDisplayName = _options.PreferredDisplayName,
                ProtocolVersion = ProtocolVersion.Current,
            };

            var login = await WithTimeout(auth.GuestLoginAsync(request).ResponseAsync, cancellationToken)
                .ConfigureAwait(false);

            if (login.ProtocolVersion < ProtocolVersion.MinimumSupported)
            {
                throw new InvalidOperationException(
                    "The server speaks protocol " + login.ProtocolVersion +
                    " but this client requires at least " + ProtocolVersion.MinimumSupported + ".");
            }

            var session = new ClientSession(channel, login.AccessToken, login.Player);

            lock (_stateLock)
            {
                _login = login;
                _session = session;
            }

            Log("Logged in as " + login.Player.PlayerId + " (" + login.Player.DisplayName + ").");
            Dispatch(() => SessionEstablished?.Invoke(session));
            return login;
        }

        private async Task OpenHubAsync(LoginResponse login, CancellationToken cancellationToken)
        {
            var channel = _channel ?? CreateChannel();
            var receiver = new HubReceiver(this);

            var hubOptions = StreamingHubClientOptions
                .CreateWithDefault(
                    host: _options.ServerAddress,
                    callOptions: new CallOptions(
                        new Metadata { { "authorization", "Bearer " + login.AccessToken } },
                        deadline: null,
                        cancellationToken: cancellationToken),
                    serializerProvider: null,
                    logger: null)
                .WithClientHeartbeatInterval(_options.HeartbeatInterval)
                .WithClientHeartbeatTimeout(_options.HeartbeatTimeout);

            var hub = await WithTimeout(
                    StreamingHubClient.ConnectAsync<IBackgammonHub, IBackgammonHubReceiver>(
                        channel,
                        receiver,
                        hubOptions,
                        StreamingHubClientFactoryProvider.Default,
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);

            _hub = hub;
            Log("Hub connected.");
        }

        /// <summary>
        /// Rebuilds the session after a (re)connect: find the unfinished match, rejoin the
        /// group and pull a full snapshot. This is the whole point of the recovery design.
        /// </summary>
        private async Task RecoverSessionAsync(CancellationToken cancellationToken)
        {
            var hub = _hub ?? throw new InvalidOperationException("The hub is not connected.");

            var active = await WithTimeout(hub.GetActiveMatchAsync(), cancellationToken).ConfigureAwait(false);

            if (!active.HasActiveMatch || string.IsNullOrEmpty(active.MatchId))
            {
                lock (_stateLock)
                {
                    _snapshot = null;
                }

                return;
            }

            int knownVersion;
            lock (_stateLock)
            {
                knownVersion = _snapshot is not null &&
                               string.Equals(_snapshot.State.MatchId, active.MatchId, StringComparison.Ordinal)
                    ? _snapshot.State.StateVersion
                    : 0;
            }

            await WithTimeout(
                    hub.JoinMatchAsync(new JoinMatchRequest
                    {
                        MatchId = active.MatchId,
                        KnownStateVersion = knownVersion,
                    }),
                    cancellationToken)
                .ConfigureAwait(false);

            var snapshot = await WithTimeout(
                    hub.RequestSnapshotAsync(new RequestSnapshotRequest { MatchId = active.MatchId }),
                    cancellationToken)
                .ConfigureAwait(false);

            lock (_stateLock)
            {
                _snapshot = snapshot;
                SeedClientSeq(snapshot.State, snapshot.YouAreWhite);
            }

            Log("Session recovered for match " + active.MatchId + " at version " + snapshot.State.StateVersion + ".");
            Dispatch(() => _game.OnMatchStarted(snapshot));
        }

        private void StartWatchdog()
        {
            if (_watchTask is not null)
            {
                return;
            }

            _watchTask = Task.Run(WatchAsync);
        }

        private async Task WatchAsync()
        {
            while (!_lifetime.IsCancellationRequested)
            {
                var hub = _hub;
                if (hub is null)
                {
                    return;
                }

                try
                {
                    await hub.WaitForDisconnectAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log("Hub disconnect observed: " + ex.Message);
                }

                if (_lifetime.IsCancellationRequested || _closed)
                {
                    return;
                }

                Log("Connection lost; starting reconnect loop.");
                SetState(ConnectionState.Reconnecting);
                await TearDownHubAsync().ConfigureAwait(false);

                _watchTask = null;
                _ = Task.Run(ReconnectLoopAsync);
                return;
            }
        }

        private async Task ReconnectLoopAsync()
        {
            // The watchdog and an explicit SimulateConnectionLossAsync can both try to
            // start the loop; only the first one wins.
            if (Interlocked.CompareExchange(ref _reconnectLoopActive, 1, 0) != 0)
            {
                return;
            }

            try
            {
                await RunReconnectLoopAsync().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _reconnectLoopActive, 0);
            }
        }

        private async Task RunReconnectLoopAsync()
        {
            var token = _lifetime.Token;
            _reconnectAttempt = 0;

            while (!token.IsCancellationRequested && !_closed)
            {
                _reconnectAttempt++;

                if (_options.MaxReconnectAttempts > 0 && _reconnectAttempt > _options.MaxReconnectAttempts)
                {
                    Log("Giving up after " + _options.MaxReconnectAttempts + " reconnect attempts.");
                    SetState(ConnectionState.Disconnected);
                    return;
                }

                var delay = ComputeBackoff(_reconnectAttempt);
                Log("Reconnect attempt " + _reconnectAttempt + " in " + (int)delay.TotalMilliseconds + " ms.");

                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    await _connectGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var login = await LoginAsync(token).ConfigureAwait(false);
                        await OpenHubAsync(login, token).ConfigureAwait(false);
                        await RecoverSessionAsync(token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _connectGate.Release();
                    }

                    _reconnectAttempt = 0;
                    SetState(ConnectionState.Connected);
                    Log("Reconnected.");
                    StartWatchdog();
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log("Reconnect attempt failed: " + ex.Message);
                    await TearDownHubAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>Exponential backoff with symmetric jitter.</summary>
        private TimeSpan ComputeBackoff(int attempt)
        {
            var baseMs = _options.InitialReconnectDelay.TotalMilliseconds;
            var maxMs = _options.MaxReconnectDelay.TotalMilliseconds;
            var exponent = Math.Min(attempt - 1, 16);
            var raw = Math.Min(maxMs, baseMs * Math.Pow(2, exponent));

            var jitter = Math.Max(0d, Math.Min(1d, _options.ReconnectJitter));
            if (jitter > 0d)
            {
                double factor;
                lock (JitterSource)
                {
                    factor = 1d + ((JitterSource.NextDouble() * 2d) - 1d) * jitter;
                }

                raw *= factor;
            }

            return TimeSpan.FromMilliseconds(Math.Max(50d, Math.Min(maxMs, raw)));
        }

        private GrpcChannel CreateChannel()
        {
            HttpMessageHandler handler = _options.HttpHandlerFactory is not null
                ? _options.HttpHandlerFactory()
                : new HttpClientHandler();
            _options.ConfigureHttpHandler?.Invoke(handler);

            var channel = GrpcChannel.ForAddress(_options.ServerAddress, new GrpcChannelOptions
            {
                HttpHandler = handler,
                DisposeHttpClient = true,
            });

            _channel = channel;
            return channel;
        }

        private async Task TearDownHubAsync()
        {
            var hub = _hub;
            _hub = null;

            if (hub is not null)
            {
                try
                {
                    await hub.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log("Hub dispose failed: " + ex.Message);
                }
            }

            lock (_stateLock)
            {
                _session = null;
            }

            var channel = _channel;
            _channel = null;
            if (channel is not null)
            {
                try
                {
                    channel.Dispose();
                }
                catch (Exception ex)
                {
                    Log("Channel dispose failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Applies the configured connect timeout. <c>Task.WaitAsync</c> does not exist on
        /// netstandard2.1, which is the profile Unity uses.
        /// </summary>
        private async Task<T> WithTimeout<T>(Task<T> task, CancellationToken cancellationToken)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token))
            {
                timeout.CancelAfter(_options.ConnectTimeout);
                var completed = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, timeout.Token))
                    .ConfigureAwait(false);

                if (!ReferenceEquals(completed, task))
                {
                    throw new TimeoutException("The server did not answer within " + _options.ConnectTimeout + ".");
                }

                return await task.ConfigureAwait(false);
            }
        }

        private async Task WithTimeout(Task task, CancellationToken cancellationToken)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token))
            {
                timeout.CancelAfter(_options.ConnectTimeout);
                var completed = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, timeout.Token))
                    .ConfigureAwait(false);

                if (!ReferenceEquals(completed, task))
                {
                    throw new TimeoutException("The server did not answer within " + _options.ConnectTimeout + ".");
                }

                await task.ConfigureAwait(false);
            }
        }

        private async Task<T> CallHubAsync<T>(Func<IBackgammonHub, Task<T>> call, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            var hub = _hub;
            if (hub is null)
            {
                throw new InvalidOperationException("The client is not connected.");
            }

            try
            {
                return await WithTimeout(call(hub), cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException ex)
            {
                throw TranslateRpcException(ex);
            }
        }

        private async Task CallHubAsync(Func<IBackgammonHub, Task> call, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            var hub = _hub;
            if (hub is null)
            {
                throw new InvalidOperationException("The client is not connected.");
            }

            try
            {
                await WithTimeout(call(hub), cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException ex)
            {
                throw TranslateRpcException(ex);
            }
        }

        /// <summary>
        /// Turns a gRPC failure into a <see cref="GameErrorException"/> carrying the server's
        /// error code, and reports it to the game through <see cref="IOnlineGame.OnError"/>.
        /// </summary>
        private GameErrorException TranslateRpcException(RpcException exception)
        {
            var error = GameErrorTranslator.Translate(exception);
            Dispatch(() => _game.OnError(error.ToErrorInfo()));
            return error;
        }

        // ---------------------------------------------------------------------
        // State handling
        // ---------------------------------------------------------------------

        private MatchSnapshotDto RequireSnapshot()
        {
            lock (_stateLock)
            {
                if (_snapshot is null)
                {
                    throw new InvalidOperationException("There is no active match.");
                }

                return _snapshot;
            }
        }

        private void RememberTicket(MatchmakingTicketDto ticket)
        {
            if (ticket is null)
            {
                return;
            }

            lock (_stateLock)
            {
                _ticketId = string.IsNullOrEmpty(ticket.TicketId) ? _ticketId : ticket.TicketId;
            }
        }

        private void ApplyState(MatchStateDto? state)
        {
            if (state is null)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_snapshot is null || !string.Equals(_snapshot.State.MatchId, state.MatchId, StringComparison.Ordinal))
                {
                    return;
                }

                if (state.StateVersion >= _snapshot.State.StateVersion)
                {
                    _snapshot.State = state;
                    SeedClientSeq(state, _snapshot.YouAreWhite);
                }
            }
        }

        /// <summary>
        /// Raises the client sequence counter to the sequence the server already accepted
        /// for this seat.
        /// </summary>
        /// <remarks>
        /// A client instance starts its counter at zero. After leaving and re-entering a
        /// match a brand new instance would therefore submit <c>ClientSeq = 1</c> while the
        /// server has already accepted, say, 12. The server treats anything at or below the
        /// accepted sequence as a replay and answers with the pre-move state, so the board
        /// appears to rewind and every later submission is swallowed the same way. Seeding
        /// from the snapshot keeps the counter monotonic across client instances.
        /// </remarks>
        private void SeedClientSeq(MatchStateDto? state, bool youAreWhite)
        {
            if (state is null)
            {
                return;
            }

            long accepted = youAreWhite ? state.LastClientSeqWhite : state.LastClientSeqBlack;
            if (accepted <= 0)
            {
                return;
            }

            long current;
            do
            {
                current = Interlocked.Read(ref _clientSeq);
                if (current >= accepted)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _clientSeq, accepted, current) != current);
        }

        private void SetState(ConnectionState state)
        {
            bool changed;
            lock (_stateLock)
            {
                changed = _state != state;
                _state = state;
            }

            if (changed)
            {
                Dispatch(() => _game.OnConnectionStateChanged(state));
            }
        }

        private void Dispatch(Action action)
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

        private void Log(string message)
        {
            _options.Log?.Invoke("[backgammon-client] " + message);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(BackgammonClient));
            }
        }

        /// <summary>Server-to-client callbacks. Everything is marshalled through the dispatcher.</summary>
        private sealed class HubReceiver : IBackgammonHubReceiver
        {
            private readonly BackgammonClient _owner;

            public HubReceiver(BackgammonClient owner)
            {
                _owner = owner;
            }

            public void OnMatchmakingUpdate(MatchmakingTicketDto ticket)
            {
                if (ticket is null)
                {
                    return;
                }

                _owner.RememberTicket(ticket);
                _owner.Dispatch(() => _owner._game.OnMatchmakingUpdate(ticket));

                if ((ticket.Status == MatchmakingStatus.Matched || ticket.Status == MatchmakingStatus.MatchedWithBot) &&
                    !string.IsNullOrEmpty(ticket.MatchId))
                {
                    var matchId = ticket.MatchId!;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await _owner.JoinMatchAsync(matchId).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _owner.Log("Auto-join of match " + matchId + " failed: " + ex.Message);
                        }
                    });
                }
            }

            public void OnMatchEvent(MatchEventDto matchEvent)
            {
                if (matchEvent is null)
                {
                    return;
                }

                MatchSnapshotDto? snapshot;
                lock (_owner._stateLock)
                {
                    if (matchEvent.State is not null &&
                        _owner._snapshot is not null &&
                        string.Equals(_owner._snapshot.State.MatchId, matchEvent.MatchId, StringComparison.Ordinal) &&
                        matchEvent.State.StateVersion >= _owner._snapshot.State.StateVersion)
                    {
                        _owner._snapshot.State = matchEvent.State;
                        _owner.SeedClientSeq(matchEvent.State, _owner._snapshot.YouAreWhite);
                    }

                    snapshot = _owner._snapshot;
                }

                if (matchEvent.Kind == MatchEventKind.QuickChat)
                {
                    var chat = new QuickChatMessageDto
                    {
                        MatchId = matchEvent.MatchId,
                        QuickChatId = matchEvent.Detail ?? string.Empty,
                        SenderPlayerId = matchEvent.PlayerId ?? string.Empty,
                        ServerTimeUnixMs = matchEvent.ServerTimeUnixMs,
                    };

                    _owner.Dispatch(() => _owner._game.OnQuickChat(chat));
                }

                if (snapshot is not null)
                {
                    _owner.Dispatch(() => _owner._game.OnMatchEvent(matchEvent, snapshot));
                }
            }

            public void OnError(ErrorInfo error)
            {
                if (error is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner._game.OnError(error));
            }
        }
    }
}
