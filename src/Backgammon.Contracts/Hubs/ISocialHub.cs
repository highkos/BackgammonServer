using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using MagicOnion;

namespace Backgammon.Contracts.Hubs
{
    /// <summary>Server-to-client social callbacks.</summary>
    public interface ISocialHubReceiver
    {
        /// <summary>Someone sent the caller a friend request.</summary>
        void OnFriendRequestReceived(FriendRequestDto request);

        /// <summary>A request the caller sent was accepted or declined.</summary>
        void OnFriendRequestAnswered(FriendRequestDto request);

        /// <summary>A friend removed the caller, or the caller's own removal was confirmed.</summary>
        void OnFriendRemoved(string playerId);

        /// <summary>A friend came online or went offline. Suppressed when either side hides presence.</summary>
        void OnPresenceChanged(PresenceChangedDto presence);
    }

    /// <summary>
    /// Friends, blocks, reports and terms acceptance. Kept out of <see cref="IChatHub"/>
    /// because these calls are rare, must not be batched, and must not share chat's
    /// rate-limit budget.
    /// </summary>
    public interface ISocialHub : IStreamingHub<ISocialHub, ISocialHubReceiver>
    {
        /// <summary>Returns friends plus pending requests in both directions.</summary>
        Task<FriendListDto> GetFriendsAsync();

        /// <summary>Sends a friend request. Fails when either side has blocked the other.</summary>
        Task<FriendRequestDto> SendFriendRequestAsync(SendFriendRequest request);

        /// <summary>Accepts or declines an incoming request.</summary>
        Task<FriendRequestDto> RespondFriendRequestAsync(RespondFriendRequest request);

        /// <summary>Removes an existing friend. Idempotent.</summary>
        Task RemoveFriendAsync(RemoveFriendRequest request);

        /// <summary>Blocks a player. Also drops any friendship and pending requests.</summary>
        Task BlockPlayerAsync(BlockPlayerRequest request);

        /// <summary>Unblocks a player. Does not restore the friendship.</summary>
        Task UnblockPlayerAsync(BlockPlayerRequest request);

        /// <summary>Lists everyone the caller has blocked.</summary>
        Task<BlockedPlayersDto> GetBlockedPlayersAsync();

        /// <summary>Files a report against a message, player or match.</summary>
        Task<ReportResultDto> SubmitReportAsync(SubmitReportRequest request);

        /// <summary>Records acceptance of the user-content terms. Required before chatting.</summary>
        Task<AcceptTermsResultDto> AcceptTermsAsync(AcceptTermsRequest request);

        /// <summary>Toggles whether friends can see the caller's online state.</summary>
        Task SetPresenceVisibilityAsync(SetPresenceVisibilityRequest request);

        /// <summary>Looks a player up by exact display name, for the "add friend" screen.</summary>
        Task<PlayerSummaryDto?> FindPlayerAsync(string displayName);
    }
}
