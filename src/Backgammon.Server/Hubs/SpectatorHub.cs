using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Spectator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Read-only match observation. Spectators receive a delayed stream, never live events.
    /// </summary>
    public sealed class SpectatorHub : PlayerHubBase<ISpectatorHub, ISpectatorHubReceiver>, ISpectatorHub
    {
        private readonly SpectatorService _spectators;
        private readonly ILogger<SpectatorHub> _log;

        public SpectatorHub(
            ConnectionRegistry connections,
            TokenBucketRateLimiter rateLimiter,
            SpectatorService spectators,
            ILogger<SpectatorHub> log)
            : base(connections, rateLimiter)
        {
            _spectators = spectators ?? throw new ArgumentNullException(nameof(spectators));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override ValueTask OnDisconnected()
        {
            var playerId = PlayerId;

            if (!string.IsNullOrEmpty(playerId))
            {
                _spectators.LeaveAll(playerId);
            }

            return base.OnDisconnected();
        }

        public async Task<LiveMatchesDto> ListLiveMatchesAsync(ListLiveMatchesRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            return await _spectators
                .ListLiveMatchesAsync(playerId, request?.Limit ?? 20, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<SpectatorJoinResultDto> JoinAsync(SpectatorJoinRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var result = await _spectators
                .JoinAsync(playerId, request.MatchId, Client, CancellationToken.None)
                .ConfigureAwait(false);

            _log.LogInformation("Player {PlayerId} joined match {MatchId} as a spectator.", playerId, request.MatchId);
            return result;
        }

        public async Task LeaveAsync(LeaveSpectatorRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            await _spectators.LeaveAsync(playerId, request.MatchId).ConfigureAwait(false);
        }
    }
}
