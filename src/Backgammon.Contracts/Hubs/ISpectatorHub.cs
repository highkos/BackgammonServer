using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using MagicOnion;

namespace Backgammon.Contracts.Hubs
{
    /// <summary>Server-to-client spectator callbacks.</summary>
    public interface ISpectatorHubReceiver
    {
        /// <summary>
        /// A match event, already delayed by the configured broadcast delay. Spectators never
        /// receive live events, so they cannot relay information to a seated player.
        /// </summary>
        void OnSpectatorEvent(SpectatorEventDto matchEvent);

        /// <summary>The watched match finished. The spectator is removed from the group.</summary>
        void OnSpectatorMatchEnded(SpectatorMatchEndedDto ended);

        /// <summary>The spectator count for the watched match changed.</summary>
        void OnSpectatorCountChanged(string matchId, int spectatorCount);
    }

    /// <summary>
    /// Read-only match observation. Stage 2 ships the transport and the delay pipeline;
    /// the client UI is out of scope.
    /// </summary>
    public interface ISpectatorHub : IStreamingHub<ISpectatorHub, ISpectatorHubReceiver>
    {
        /// <summary>Lists matches that are currently live and open to spectators.</summary>
        Task<LiveMatchesDto> ListLiveMatchesAsync(ListLiveMatchesRequest request);

        /// <summary>Joins a match as a spectator and receives a delayed snapshot.</summary>
        Task<SpectatorJoinResultDto> JoinAsync(SpectatorJoinRequest request);

        /// <summary>Leaves a match. Idempotent.</summary>
        Task LeaveAsync(LeaveSpectatorRequest request);
    }
}
