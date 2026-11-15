using System;
using System.Security.Claims;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Auth;
using Backgammon.Server.Infrastructure;
using Grpc.Core;
using MagicOnion;
using MagicOnion.Server;
using MagicOnion.Server.Hubs;
using Microsoft.AspNetCore.Http;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Shared plumbing for the Stage 2 hubs: identity from the bearer token, the
    /// superseded-connection check and the per-connection rate limit.
    /// </summary>
    /// <remarks>
    /// The player id always comes from the validated JWT, never from a message body. Every
    /// public hub method must call <see cref="RequirePlayerId"/> and <see cref="Guard"/>
    /// before doing anything else.
    /// </remarks>
    public abstract class PlayerHubBase<THub, TReceiver> : StreamingHubBase<THub, TReceiver>
        where THub : IStreamingHub<THub, TReceiver>
    {
        private readonly ConnectionRegistry _connections;
        private readonly TokenBucketRateLimiter _rateLimiter;
        private string? _playerId;

        protected PlayerHubBase(ConnectionRegistry connections, TokenBucketRateLimiter rateLimiter)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        }

        protected string? PlayerId => _playerId;

        protected Guid ConnectionIdValue { get; private set; }

        protected override ValueTask OnConnected()
        {
            ConnectionIdValue = ConnectionId;
            _playerId = ReadPlayerId();

            if (string.IsNullOrEmpty(_playerId))
            {
                throw new GameException(ErrorCode.Unauthenticated, "A valid access token is required.");
            }

            _connections.Register(_playerId, ConnectionIdValue);
            return default;
        }

        protected override ValueTask OnDisconnected()
        {
            if (!string.IsNullOrEmpty(_playerId))
            {
                _connections.Unregister(ConnectionIdValue);
            }

            _rateLimiter.Forget(ConnectionIdValue.ToString("N"));
            return default;
        }

        protected string RequirePlayerId()
        {
            if (string.IsNullOrEmpty(_playerId))
            {
                throw new GameException(ErrorCode.Unauthenticated, "A valid access token is required.");
            }

            if (_connections.IsSuperseded(ConnectionIdValue))
            {
                throw new GameException(ErrorCode.SessionSuperseded, "This account signed in from another device.");
            }

            return _playerId;
        }

        protected void Guard()
        {
            if (!_rateLimiter.TryAcquire(ConnectionIdValue.ToString("N")))
            {
                throw new GameException(ErrorCode.RateLimited, "Too many requests.");
            }
        }

        private string? ReadPlayerId()
        {
            HttpContext? httpContext = Context.CallContext.GetHttpContext();
            ClaimsPrincipal? user = httpContext?.User;
            return user?.FindFirst(PlayerClaims.PlayerId)?.Value;
        }
    }
}
