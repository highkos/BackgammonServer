using System;
using System.Threading;
using System.Threading.Tasks;

namespace Backgammon.Client
{
    /// <summary>
    /// Owns the four Stage 2 hub clients (chat, social, spectator, leaderboard) and keeps
    /// them attached to the authenticated session published by <see cref="BackgammonClient"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A MagicOnion streaming hub connection does not survive a dropped transport, so every
    /// reconnect produces a brand new session. This bundle subscribes to
    /// <see cref="BackgammonClient.SessionEstablished"/> and re-attaches all four hubs, which
    /// is why a host never has to think about hub lifetimes.
    /// </para>
    /// <para>
    /// Attachment is best-effort per hub: a chat hub that fails to open is logged and retried
    /// on the next session, but it never prevents the match hub or the other Stage 2 hubs from
    /// working (ADR-027).
    /// </para>
    /// </remarks>
    public sealed class Stage2Clients : IAsyncDisposable
    {
        private readonly BackgammonClient _client;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        private Task _attachTask = Task.CompletedTask;
        private bool _disposed;

        public Stage2Clients(BackgammonClient client)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));

            Chat = new ChatClient(client.Options, client.Dispatcher);
            Social = new SocialClient(client.Options, client.Dispatcher);
            Spectator = new SpectatorClient(client.Options, client.Dispatcher);
            Leaderboard = new LeaderboardClient(client.Options, client.Dispatcher);

            _client.SessionEstablished += OnSessionEstablished;

            var existing = _client.Session;
            if (existing is not null)
            {
                _attachTask = AttachAsync(existing);
            }
        }

        /// <summary>Chat hub wrapper.</summary>
        public ChatClient Chat { get; }

        /// <summary>Friends, blocks, reports and presence hub wrapper.</summary>
        public SocialClient Social { get; }

        /// <summary>Delayed spectator hub wrapper.</summary>
        public SpectatorClient Spectator { get; }

        /// <summary>Leaderboard hub wrapper.</summary>
        public LeaderboardClient Leaderboard { get; }

        /// <summary>True when every hub is attached to the current session.</summary>
        public bool IsAttached =>
            Chat.IsConnected && Social.IsConnected && Spectator.IsConnected && Leaderboard.IsConnected;

        /// <summary>
        /// Completes when the most recent attachment attempt finished. Await it before the
        /// first hub call after a reconnect.
        /// </summary>
        public Task WhenAttached => _attachTask;

        /// <summary>
        /// Attaches every hub to <paramref name="session"/>. Called automatically on
        /// <see cref="BackgammonClient.SessionEstablished"/>; exposed for hosts that want to
        /// await the result.
        /// </summary>
        public async Task AttachAsync(ClientSession session)
        {
            if (session is null)
            {
                throw new ArgumentNullException(nameof(session));
            }

            ThrowIfDisposed();

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await AttachOneAsync("chat", Chat.ConnectAsync(session)).ConfigureAwait(false);
                await AttachOneAsync("social", Social.ConnectAsync(session)).ConfigureAwait(false);
                await AttachOneAsync("spectator", Spectator.ConnectAsync(session)).ConfigureAwait(false);
                await AttachOneAsync("leaderboard", Leaderboard.ConnectAsync(session)).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Detaches every hub. Safe to call when already detached.</summary>
        public async Task DetachAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await DetachOneAsync("chat", Chat.DisconnectAsync()).ConfigureAwait(false);
                await DetachOneAsync("social", Social.DisconnectAsync()).ConfigureAwait(false);
                await DetachOneAsync("spectator", Spectator.DisconnectAsync()).ConfigureAwait(false);
                await DetachOneAsync("leaderboard", Leaderboard.DisconnectAsync()).ConfigureAwait(false);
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
            _client.SessionEstablished -= OnSessionEstablished;

            await Chat.DisposeAsync().ConfigureAwait(false);
            await Social.DisposeAsync().ConfigureAwait(false);
            await Spectator.DisposeAsync().ConfigureAwait(false);
            await Leaderboard.DisposeAsync().ConfigureAwait(false);

            _gate.Dispose();
        }

        private void OnSessionEstablished(ClientSession session)
        {
            if (_disposed)
            {
                return;
            }

            _attachTask = AttachAsync(session);
        }

        private async Task AttachOneAsync(string name, Task connect)
        {
            try
            {
                await connect.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log(name + " hub attach failed: " + ex.Message);
            }
        }

        private async Task DetachOneAsync(string name, Task disconnect)
        {
            try
            {
                await disconnect.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log(name + " hub detach failed: " + ex.Message);
            }
        }

        private void Log(string message)
        {
            _client.Options.Log?.Invoke("[backgammon-client] Stage2Clients: " + message);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(Stage2Clients));
            }
        }
    }
}
