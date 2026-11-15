using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Chat;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Social;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Free-text chat hub. Every call re-derives channel membership on the server; the
    /// client only ever supplies a channel identifier.
    /// </summary>
    public sealed class ChatHub : PlayerHubBase<IChatHub, IChatHubReceiver>, IChatHub
    {
        private readonly ChatGroupRegistry _groups;
        private readonly ChatRateLimiter _limiter;
        private readonly PresenceService _presence;
        private readonly ILogger<ChatHub> _log;

        public ChatHub(
            ConnectionRegistry connections,
            TokenBucketRateLimiter rateLimiter,
            ChatGroupRegistry groups,
            ChatRateLimiter limiter,
            PresenceService presence,
            ILogger<ChatHub> log)
            : base(connections, rateLimiter)
        {
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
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
                _groups.RemoveFromAllChannels(playerId);
                _groups.RemovePlayer(playerId);
                _limiter.Forget(playerId);
            }

            return base.OnDisconnected();
        }

        public async Task<HelloResultDto> HelloAsync()
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            return await chat.HelloAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<SendMessageResultDto> SendMessageAsync(SendMessageRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);
            _limiter.Enforce(playerId, channel.Value);

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            return await chat.SendMessageAsync(playerId, request, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<GetMessagesResultDto> GetMessagesAsync(GetMessagesRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            return await chat.GetMessagesAsync(playerId, request, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<ChannelMembersDto> JoinChannelAsync(JoinChannelRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            var members = await chat.JoinChannelAsync(playerId, request, CancellationToken.None).ConfigureAwait(false);

            _groups.AddChannelMember(channel.Value, playerId, Client);
            _log.LogInformation("Player {PlayerId} joined chat channel {ChannelId}.", playerId, channel.Value);

            return members;
        }

        public async Task LeaveChannelAsync(LeaveChannelRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            await chat.LeaveChannelAsync(playerId, request).ConfigureAwait(false);
        }

        public async Task<ChatRoomsDto> ListRoomsAsync()
        {
            RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            return await chat.ListRoomsAsync(CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<PendingMessagesResultDto> GetPendingMessagesAsync(GetPendingMessagesRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            using var scope = Context.ServiceProvider.CreateScope();
            var chat = scope.ServiceProvider.GetRequiredService<ChatService>();
            return await chat.GetPendingMessagesAsync(playerId, request, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
