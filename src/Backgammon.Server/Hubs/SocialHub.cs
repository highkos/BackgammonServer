using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Social;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Friends, blocks, reports, terms and presence visibility.
    /// </summary>
    public sealed class SocialHub : PlayerHubBase<ISocialHub, ISocialHubReceiver>, ISocialHub
    {
        private readonly SocialGroupRegistry _groups;
        private readonly PresenceService _presence;
        private readonly ILogger<SocialHub> _log;

        public SocialHub(
            ConnectionRegistry connections,
            TokenBucketRateLimiter rateLimiter,
            SocialGroupRegistry groups,
            PresenceService presence,
            ILogger<SocialHub> log)
            : base(connections, rateLimiter)
        {
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _presence = presence ?? throw new ArgumentNullException(nameof(presence));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override ValueTask OnConnected()
        {
            var result = base.OnConnected();
            var playerId = PlayerId;

            if (!string.IsNullOrEmpty(playerId))
            {
                _groups.AddPlayer(playerId, Client);
                _presence.SetOnline(playerId);
            }

            return result;
        }

        protected override ValueTask OnDisconnected()
        {
            var playerId = PlayerId;

            if (!string.IsNullOrEmpty(playerId))
            {
                _groups.RemovePlayer(playerId);
                _presence.SetOffline(playerId);
            }

            return base.OnDisconnected();
        }

        public async Task<FriendListDto> GetFriendsAsync()
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.GetFriendsAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<FriendRequestDto> SendFriendRequestAsync(SendFriendRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.SendFriendRequestAsync(playerId, request.TargetPlayerId, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<FriendRequestDto> RespondFriendRequestAsync(RespondFriendRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.RespondFriendRequestAsync(playerId, request.FriendshipId, request.Accept, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task RemoveFriendAsync(RemoveFriendRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            await social.RemoveFriendAsync(playerId, request.TargetPlayerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task BlockPlayerAsync(BlockPlayerRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            await social.BlockPlayerAsync(playerId, request.TargetPlayerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task UnblockPlayerAsync(BlockPlayerRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            await social.UnblockPlayerAsync(playerId, request.TargetPlayerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<BlockedPlayersDto> GetBlockedPlayersAsync()
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.GetBlockedPlayersAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<ReportResultDto> SubmitReportAsync(SubmitReportRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
            return await reports.SubmitAsync(
                playerId,
                request.TargetType,
                request.TargetId,
                request.Reason,
                request.Note,
                CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<AcceptTermsResultDto> AcceptTermsAsync(AcceptTermsRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.AcceptTermsAsync(playerId, request.TermsVersion, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task SetPresenceVisibilityAsync(SetPresenceVisibilityRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            await social.SetPresenceVisibilityAsync(playerId, request.HidePresence, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<PlayerSummaryDto?> FindPlayerAsync(string displayName)
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var social = scope.ServiceProvider.GetRequiredService<SocialService>();
            return await social.FindPlayerAsync(playerId, displayName, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
