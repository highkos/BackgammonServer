using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using MagicOnion;

namespace Backgammon.Contracts.Hubs
{
    /// <summary>
    /// Server-to-client leaderboard callbacks. The leaderboard is pull-only today, so the
    /// receiver is intentionally empty; it exists so the hub can grow a push channel
    /// (season rollover, rank change) without a breaking contract change.
    /// </summary>
    public interface ILeaderboardHubReceiver
    {
    }

    /// <summary>
    /// Read-only ranking queries. Kept apart from <see cref="ISocialHub"/> because the
    /// answers come from a periodically materialised snapshot (ADR-032) rather than from
    /// the live social graph, and because it is the only hub that is safe to poll.
    /// </summary>
    public interface ILeaderboardHub : IStreamingHub<ILeaderboardHub, ILeaderboardHubReceiver>
    {
        /// <summary>Returns one page of the requested ranking plus the caller's own row.</summary>
        Task<LeaderboardDto> GetLeaderboardAsync(LeaderboardRequest request);

        /// <summary>Returns the active season, or <c>null</c> when no season is running.</summary>
        Task<SeasonInfoDto?> GetActiveSeasonAsync();
    }
}
