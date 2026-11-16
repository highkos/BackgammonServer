using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Client
{
    /// <summary>
    /// UI-independent wrapper around <see cref="ISpectatorHub"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Spectators receive every match event delayed by at least one turn (ADR-031), so the
    /// stream is safe to show to a third party without leaking a seated player's dice.
    /// The delay is applied on the server; this wrapper never re-orders or re-times events.
    /// </para>
    /// <para>
    /// The hub connection is independent of the match hub (ADR-027) and is rebuilt whenever
    /// <see cref="BackgammonClient.SessionEstablished"/> fires.
    /// </para>
    /// </remarks>
    public sealed class SpectatorClient : Stage2HubClient<ISpectatorHub, ISpectatorHubReceiver>
    {
        public SpectatorClient(ClientOptions options, IDispatcher dispatcher)
            : base(options, dispatcher)
        {
        }

        /// <summary>A delayed match event for a match this client is watching.</summary>
        public event Action<SpectatorEventDto>? SpectatorEvent;

        /// <summary>The watched match finished; the server has already removed this client from the group.</summary>
        public event Action<SpectatorMatchEndedDto>? MatchEnded;

        /// <summary>The spectator count of a watched match changed.</summary>
        public event Action<string, int>? SpectatorCountChanged;

        protected internal override ISpectatorHubReceiver CreateReceiver() => new Receiver(this);

        /// <summary>Lists matches that are currently live and open to spectators.</summary>
        public Task<LiveMatchesDto> ListLiveMatchesAsync(ListLiveMatchesRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.ListLiveMatchesAsync(request));
        }

        /// <summary>Joins a match as a spectator and returns the delayed snapshot to render first.</summary>
        public Task<SpectatorJoinResultDto> JoinAsync(SpectatorJoinRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.JoinAsync(request));
        }

        /// <summary>Leaves a match. Idempotent.</summary>
        public Task LeaveAsync(LeaveSpectatorRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.LeaveAsync(request));
        }

        private sealed class Receiver : ISpectatorHubReceiver
        {
            private readonly SpectatorClient _owner;

            public Receiver(SpectatorClient owner) => _owner = owner;

            public void OnSpectatorEvent(SpectatorEventDto matchEvent)
            {
                if (matchEvent is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.SpectatorEvent?.Invoke(matchEvent));
            }

            public void OnSpectatorMatchEnded(SpectatorMatchEndedDto ended)
            {
                if (ended is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.MatchEnded?.Invoke(ended));
            }

            public void OnSpectatorCountChanged(string matchId, int spectatorCount)
            {
                _owner.Dispatch(() => _owner.SpectatorCountChanged?.Invoke(matchId, spectatorCount));
            }
        }
    }
}
