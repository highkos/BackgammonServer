using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Leaderboard;
using Microsoft.Extensions.DependencyInjection;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Read-only ranking queries served from the materialised snapshot.
    /// </summary>
    public sealed class LeaderboardHub : PlayerHubBase<ILeaderboardHub, ILeaderboardHubReceiver>, ILeaderboardHub
    {
        public LeaderboardHub(ConnectionRegistry connections, TokenBucketRateLimiter rateLimiter)
            : base(connections, rateLimiter)
        {
        }

        public async Task<LeaderboardDto> GetLeaderboardAsync(LeaderboardRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var leaderboard = scope.ServiceProvider.GetRequiredService<LeaderboardService>();
            return await leaderboard
                .GetLeaderboardAsync(playerId, request?.Scope ?? LeaderboardScope.Global, request?.Limit ?? 100, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<SeasonInfoDto?> GetActiveSeasonAsync()
        {
            RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var seasons = scope.ServiceProvider.GetRequiredService<SeasonService>();
            return await seasons.GetActiveSeasonAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
