using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;

namespace Backgammon.Client
{
    /// <summary>
    /// UI-independent wrapper around <see cref="ISocialHub"/>: friends, blocks, reports,
    /// presence and terms acceptance.
    /// </summary>
    /// <remarks>
    /// Social calls are rare and must not share chat's rate-limit budget, so they get their
    /// own hub connection. The wrapper rebuilds it whenever
    /// <see cref="BackgammonClient.SessionEstablished"/> fires.
    /// </remarks>
    public sealed class SocialClient : Stage2HubClient<ISocialHub, ISocialHubReceiver>
    {
        public SocialClient(ClientOptions options, IDispatcher dispatcher)
            : base(options, dispatcher)
        {
        }

        /// <summary>Someone sent this client a friend request.</summary>
        public event Action<FriendRequestDto>? FriendRequestReceived;

        /// <summary>A request this client sent was accepted or declined.</summary>
        public event Action<FriendRequestDto>? FriendRequestAnswered;

        /// <summary>A friend removed this client, or this client's own removal was confirmed.</summary>
        public event Action<string>? FriendRemoved;

        /// <summary>A friend came online or went offline.</summary>
        public event Action<PresenceChangedDto>? PresenceChanged;

        protected internal override ISocialHubReceiver CreateReceiver() => new Receiver(this);

        /// <summary>Returns friends plus pending requests in both directions.</summary>
        public Task<FriendListDto> GetFriendsAsync() => CallAsync(hub => hub.GetFriendsAsync());

        /// <summary>Sends a friend request. Fails when either side has blocked the other.</summary>
        public Task<FriendRequestDto> SendFriendRequestAsync(SendFriendRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.SendFriendRequestAsync(request));
        }

        /// <summary>Accepts or declines an incoming request.</summary>
        public Task<FriendRequestDto> RespondFriendRequestAsync(RespondFriendRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.RespondFriendRequestAsync(request));
        }

        /// <summary>Removes an existing friend. Idempotent.</summary>
        public Task RemoveFriendAsync(RemoveFriendRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.RemoveFriendAsync(request));
        }

        /// <summary>Blocks a player. Also drops any friendship and pending requests.</summary>
        public Task BlockPlayerAsync(BlockPlayerRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.BlockPlayerAsync(request));
        }

        /// <summary>Unblocks a player. Does not restore the friendship.</summary>
        public Task UnblockPlayerAsync(BlockPlayerRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.UnblockPlayerAsync(request));
        }

        /// <summary>Lists everyone this client has blocked.</summary>
        public Task<BlockedPlayersDto> GetBlockedPlayersAsync() => CallAsync(hub => hub.GetBlockedPlayersAsync());

        /// <summary>Files a report against a message, player or match.</summary>
        public Task<ReportResultDto> SubmitReportAsync(SubmitReportRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.SubmitReportAsync(request));
        }

        /// <summary>Records acceptance of the user-content terms. Required before chatting.</summary>
        public Task<AcceptTermsResultDto> AcceptTermsAsync(AcceptTermsRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.AcceptTermsAsync(request));
        }

        /// <summary>Toggles whether friends can see this client's online state.</summary>
        public Task SetPresenceVisibilityAsync(SetPresenceVisibilityRequest request)
        {
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            return CallAsync(hub => hub.SetPresenceVisibilityAsync(request));
        }

        /// <summary>Looks a player up by exact display name, for the "add friend" screen.</summary>
        public Task<PlayerSummaryDto?> FindPlayerAsync(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                throw new ArgumentException("A display name is required.", nameof(displayName));
            }

            return CallAsync(hub => hub.FindPlayerAsync(displayName));
        }

        private sealed class Receiver : ISocialHubReceiver
        {
            private readonly SocialClient _owner;

            public Receiver(SocialClient owner) => _owner = owner;

            public void OnFriendRequestReceived(FriendRequestDto request)
            {
                if (request is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.FriendRequestReceived?.Invoke(request));
            }

            public void OnFriendRequestAnswered(FriendRequestDto request)
            {
                if (request is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.FriendRequestAnswered?.Invoke(request));
            }

            public void OnFriendRemoved(string playerId)
            {
                _owner.Dispatch(() => _owner.FriendRemoved?.Invoke(playerId));
            }

            public void OnPresenceChanged(PresenceChangedDto presence)
            {
                if (presence is null)
                {
                    return;
                }

                _owner.Dispatch(() => _owner.PresenceChanged?.Invoke(presence));
            }
        }
    }
}
