using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Client
{
    /// <summary>
    /// UI-independent wrapper around <see cref="ILeaderboardHub"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Answers come from a periodically materialised snapshot (ADR-032), so this is the only
    /// hub that is safe to poll. The receiver is empty today; the wrapper still owns a hub
    /// connection so a future push channel (season rollover, rank change) needs no breaking
    /// change on the client side.
    /// </para>
    /// </remarks>
    public sealed class LeaderboardClient : Stage2HubClient<ILeaderboardHub, ILeaderboardHubReceiver>
    {
        public LeaderboardClient(ClientOptions options, IDispatcher dispatcher)
            : base(options, dispatcher)
        {
        }

        protected internal override ILeaderboardHubReceiver CreateReceiver() => new Receiver();

        /// <summary>Returns one page of the requested ranking plus the caller's own row.</summary>
        public Task<LeaderboardDto> GetLeaderboardAsync(LeaderboardRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.GetLeaderboardAsync(request));
        }

        /// <summary>Returns the active season, or <c>null</c> when no season is running.</summary>
        public Task<SeasonInfoDto?> GetActiveSeasonAsync() => CallAsync(hub => hub.GetActiveSeasonAsync());

        private sealed class Receiver : ILeaderboardHubReceiver
        {
        }
    }
}
