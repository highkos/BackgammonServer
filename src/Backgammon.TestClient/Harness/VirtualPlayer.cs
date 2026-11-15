using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;

namespace Backgammon.TestClient.Harness
{
    /// <summary>
    /// A scripted player: owns a <see cref="BackgammonClient"/> and records everything the
    /// server pushes so scenarios can assert on it.
    /// </summary>
    internal sealed class VirtualPlayer : IOnlineGame, IAsyncDisposable
    {
        private readonly object _gate = new object();
        private readonly List<MatchEventDto> _events = new List<MatchEventDto>();
        private readonly List<ErrorInfo> _errors = new List<ErrorInfo>();
        private readonly List<QuickChatMessageDto> _chats = new List<QuickChatMessageDto>();
        private readonly List<ConnectionState> _connectionStates = new List<ConnectionState>();
        private readonly List<string> _clientErrors = new List<string>();

        private MatchSnapshotDto? _snapshot;
        private MatchmakingTicketDto? _ticket;
        private ConnectionState _state = ConnectionState.Disconnected;
        private int _matchStartedCount;

        public VirtualPlayer(string name, string deviceId, string serverAddress, Action<string>? log = null)
        {
            Name = name;
            DeviceId = deviceId;
            Client = new BackgammonClient(
                new ClientOptions
                {
                    ServerAddress = serverAddress,
                    DeviceId = deviceId,
                    PreferredDisplayName = name,
                    InitialReconnectDelay = TimeSpan.FromMilliseconds(200),
                    MaxReconnectDelay = TimeSpan.FromSeconds(3),
                    ConnectTimeout = TimeSpan.FromSeconds(20),
                    HeartbeatInterval = TimeSpan.FromSeconds(5),
                    HeartbeatTimeout = TimeSpan.FromSeconds(20),
                    Log = log,
                },
                ImmediateDispatcher.Instance,
                this);
        }

        public string Name { get; }

        public string DeviceId { get; }

        public BackgammonClient Client { get; }

        public MatchSnapshotDto? Snapshot
        {
            get { lock (_gate) { return _snapshot; } }
        }

        public MatchmakingTicketDto? Ticket
        {
            get { lock (_gate) { return _ticket; } }
        }

        public ConnectionState ConnectionState
        {
            get { lock (_gate) { return _state; } }
        }

        /// <summary>How many times a full snapshot has been delivered (join, reconnect, resync).</summary>
        public int MatchStartedCount
        {
            get { lock (_gate) { return _matchStartedCount; } }
        }

        public IReadOnlyList<MatchEventDto> Events
        {
            get { lock (_gate) { return _events.ToArray(); } }
        }

        public IReadOnlyList<ErrorInfo> Errors
        {
            get { lock (_gate) { return _errors.ToArray(); } }
        }

        public IReadOnlyList<QuickChatMessageDto> Chats
        {
            get { lock (_gate) { return _chats.ToArray(); } }
        }

        public IReadOnlyList<string> ClientErrors
        {
            get { lock (_gate) { return _clientErrors.ToArray(); } }
        }

        public CheckerColor MyColor
        {
            get
            {
                var snapshot = Snapshot;
                if (snapshot is null)
                {
                    throw new InvalidOperationException(Name + " has no snapshot yet.");
                }

                return snapshot.YouAreWhite ? CheckerColor.White : CheckerColor.Black;
            }
        }

        public async Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            await Client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        public int Mark()
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }

        public async Task<MatchmakingTicketDto> WaitForMatchedAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                MatchmakingTicketDto? ticket;
                lock (_gate)
                {
                    ticket = _ticket;
                }

                if (ticket is not null &&
                    (ticket.Status == MatchmakingStatus.Matched || ticket.Status == MatchmakingStatus.MatchedWithBot))
                {
                    return ticket;
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " was not matched within " + timeout + ".");
        }

        public async Task<MatchSnapshotDto> WaitForMatchStartedAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                MatchSnapshotDto? snapshot;
                lock (_gate)
                {
                    snapshot = _snapshot;
                }

                if (snapshot is not null)
                {
                    return snapshot;
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " did not receive a match snapshot within " + timeout + ".");
        }

        /// <summary>Waits until a snapshot has been delivered at least <paramref name="count"/> times.</summary>
        public async Task<MatchSnapshotDto> WaitForMatchStartedCountAsync(int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (_gate)
                {
                    if (_matchStartedCount >= count && _snapshot is not null)
                    {
                        return _snapshot;
                    }
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(
                Name + " did not receive snapshot #" + count + " within " + timeout + " (got " + MatchStartedCount + ").");
        }

        public async Task<MatchSnapshotDto> WaitForFinishedAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                MatchSnapshotDto? snapshot;
                lock (_gate)
                {
                    snapshot = _snapshot;
                }

                if (snapshot is not null &&
                    (snapshot.State.Phase == MatchPhase.Finished || snapshot.State.Phase == MatchPhase.Aborted))
                {
                    return snapshot;
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " did not see the match finish within " + timeout + ".");
        }

        public async Task<MatchEventDto> WaitForEventAsync(MatchEventKind kind, TimeSpan timeout, int fromIndex = 0)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (_gate)
                {
                    for (var i = fromIndex; i < _events.Count; i++)
                    {
                        if (_events[i].Kind == kind)
                        {
                            return _events[i];
                        }
                    }
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " did not receive a " + kind + " event within " + timeout + ".");
        }

        public async Task<ErrorInfo> WaitForErrorAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (_gate)
                {
                    if (_errors.Count > 0)
                    {
                        return _errors[0];
                    }
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " did not receive an error within " + timeout + ".");
        }

        public async Task WaitForConnectionStateAsync(ConnectionState state, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (ConnectionState == state)
                {
                    return;
                }

                await Task.Delay(25).ConfigureAwait(false);
            }

            throw new TimeoutException(Name + " did not reach connection state " + state + " within " + timeout + ".");
        }

        public void RecordClientError(string message)
        {
            lock (_gate)
            {
                _clientErrors.Add(message);
            }
        }

        // ---------------------------------------------------------------------
        // IOnlineGame
        // ---------------------------------------------------------------------

        public void OnConnectionStateChanged(ConnectionState state)
        {
            lock (_gate)
            {
                _state = state;
                _connectionStates.Add(state);
            }
        }

        public void OnMatchmakingUpdate(MatchmakingTicketDto ticket)
        {
            lock (_gate)
            {
                _ticket = ticket;
            }
        }

        public void OnMatchStarted(MatchSnapshotDto snapshot)
        {
            lock (_gate)
            {
                _snapshot = snapshot;
                _matchStartedCount++;
            }
        }

        public void OnMatchEvent(MatchEventDto matchEvent, MatchSnapshotDto snapshot)
        {
            lock (_gate)
            {
                _events.Add(matchEvent);
                _snapshot = snapshot;
            }
        }

        public void OnQuickChat(QuickChatMessageDto message)
        {
            lock (_gate)
            {
                _chats.Add(message);
            }
        }

        public void OnError(ErrorInfo error)
        {
            lock (_gate)
            {
                _errors.Add(error);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
