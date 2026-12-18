using System;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Hubs;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Auth;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Backgammon.Server.Matchmaking;
using Grpc.Core;
using MagicOnion;
using MagicOnion.Server;
using MagicOnion.Server.Hubs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Hubs
{
    /// <summary>
    /// Tracks which connection currently owns a player account. A second login from
    /// another device supersedes the first: the older connection keeps working at the
    /// transport level but every hub call is rejected with
    /// <see cref="ErrorCode.SessionSuperseded"/>.
    /// </summary>
    public sealed class ConnectionRegistry
    {
        private readonly ConcurrentDictionary<string, Guid> _byPlayer = new ConcurrentDictionary<string, Guid>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<Guid, string> _byConnection = new ConcurrentDictionary<Guid, string>();
        private readonly ConcurrentDictionary<Guid, byte> _superseded = new ConcurrentDictionary<Guid, byte>();

        public Guid Register(string playerId, Guid connectionId)
        {
            _byConnection[connectionId] = playerId;
            _superseded.TryRemove(connectionId, out _);

            var previous = _byPlayer.AddOrUpdate(playerId, connectionId, (_, _) => connectionId);
            if (previous != connectionId)
            {
                _superseded[previous] = 0;
            }

            return previous;
        }

        public bool IsSuperseded(Guid connectionId)
        {
            return _superseded.ContainsKey(connectionId);
        }

        public void Unregister(Guid connectionId)
        {
            _superseded.TryRemove(connectionId, out _);
            if (_byConnection.TryRemove(connectionId, out var playerId))
            {
                _byPlayer.TryRemove(new System.Collections.Generic.KeyValuePair<string, Guid>(playerId, connectionId));
            }
        }
    }

    /// <summary>
    /// The single realtime hub. Every method re-checks authorization: a player may only
    /// act on a match they are seated in.
    /// </summary>
    [GameErrorFilter]
    public sealed class BackgammonHub : StreamingHubBase<IBackgammonHub, IBackgammonHubReceiver>, IBackgammonHub
    {
        private readonly MatchSessionRegistry _matches;
        private readonly MatchmakingService _matchmaking;
        private readonly MatchGroupRegistry _groups;
        private readonly ConnectionRegistry _connections;
        private readonly TokenBucketRateLimiter _rateLimiter;
        private readonly QuickChatRateLimiter _chatLimiter;
        private readonly ILogger<BackgammonHub> _log;

        private string? _playerId;
        private Guid _connectionId;

        public BackgammonHub(
            MatchSessionRegistry matches,
            MatchmakingService matchmaking,
            MatchGroupRegistry groups,
            ConnectionRegistry connections,
            TokenBucketRateLimiter rateLimiter,
            QuickChatRateLimiter chatLimiter,
            ILogger<BackgammonHub> log)
        {
            _matches = matches ?? throw new ArgumentNullException(nameof(matches));
            _matchmaking = matchmaking ?? throw new ArgumentNullException(nameof(matchmaking));
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
            _chatLimiter = chatLimiter ?? throw new ArgumentNullException(nameof(chatLimiter));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override ValueTask OnConnected()
        {
            _connectionId = ConnectionId;
            _playerId = ReadPlayerId();

            if (string.IsNullOrEmpty(_playerId))
            {
                throw new GameException(ErrorCode.Unauthenticated, "A valid access token is required.");
            }

            var previous = _connections.Register(_playerId, _connectionId);
            if (previous != _connectionId)
            {
                _log.LogInformation(
                    "Player {PlayerId} connected from a new connection; superseding {PreviousConnectionId}.",
                    _playerId,
                    previous);
            }

            _groups.AddPlayer(_playerId, Client);
            return default;
        }

        protected override async ValueTask OnDisconnected()
        {
            if (string.IsNullOrEmpty(_playerId))
            {
                return;
            }

            _connections.Unregister(_connectionId);
            _groups.RemovePlayer(_playerId);
            _matchmaking.Forget(_playerId);
            _rateLimiter.Forget(_connectionId.ToString("N"));

            var session = _matches.GetForPlayer(_playerId);
            if (session is not null)
            {
                _groups.RemoveMatchMember(session.MatchId, _playerId);
                await session.NotifyDisconnectedAsync(_playerId).ConfigureAwait(false);
            }
        }

        public async Task<MatchmakingTicketDto> EnqueueAsync(EnqueueRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            if (request.ProtocolVersion != ProtocolVersion.Current)
            {
                throw new GameException(ErrorCode.ProtocolVersionMismatch, "Unsupported client protocol version.");
            }

            var player = await LoadPlayerAsync(playerId).ConfigureAwait(false);
            return _matchmaking.Enqueue(player, request.Preferences);
        }

        public Task<MatchmakingTicketDto> CancelMatchmakingAsync(CancelMatchmakingRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            return Task.FromResult(_matchmaking.Cancel(playerId, request?.TicketId));
        }

        public Task<MatchmakingTicketDto> GetMatchmakingStatusAsync()
        {
            var playerId = RequirePlayerId();
            Guard();

            var status = _matchmaking.GetStatus(playerId);
            return Task.FromResult(status ?? new MatchmakingTicketDto
            {
                TicketId = string.Empty,
                Status = MatchmakingStatus.Cancelled,
            });
        }

        public async Task<ActiveMatchDto> GetActiveMatchAsync()
        {
            var playerId = RequirePlayerId();
            Guard();

            return await _matches.GetActiveMatchAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<MatchSnapshotDto> JoinMatchAsync(JoinMatchRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            _groups.AddMatchMember(session.MatchId, playerId, Client);

            var snapshot = await session.JoinAsync(playerId, CancellationToken.None).ConfigureAwait(false);
            _log.LogInformation("Player {PlayerId} joined match {MatchId} at version {Version}.", playerId, session.MatchId, snapshot.State.StateVersion);
            return snapshot;
        }

        public async Task<MatchSnapshotDto> RequestSnapshotAsync(RequestSnapshotRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.GetSnapshotAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<TurnResultDto> SubmitTurnAsync(TurnSubmissionDto submission)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (submission is null || string.IsNullOrEmpty(submission.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(submission.MatchId);
            return await session.SubmitTurnAsync(playerId, submission, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task<MatchStateDto> OfferDoubleAsync(CubeOfferRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.OfferDoubleAsync(playerId, request.ExpectedStateVersion, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<MatchStateDto> RespondToDoubleAsync(CubeResponseRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.RespondToDoubleAsync(playerId, request.ExpectedStateVersion, request.Accept, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<MatchStateDto> RollDiceAsync(RollDiceRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.RollDiceAsync(playerId, request.ExpectedStateVersion, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<MatchStateDto> ResignAsync(ResignRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.ResignAsync(playerId, request.ExpectedStateVersion, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task<MatchStateDto> SetAutoRollAsync(SetAutoRollRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            return await session.SetAutoRollAsync(playerId, request.ExpectedStateVersion, request.AutoRoll, CancellationToken.None)
                .ConfigureAwait(false);
        }

        public async Task SendQuickChatAsync(QuickChatMessageDto message)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (message is null || string.IsNullOrEmpty(message.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            if (!QuickChatCatalog.IsKnown(message.QuickChatId))
            {
                throw new GameException(ErrorCode.UnknownQuickChatId, "Unknown quick-chat identifier.");
            }

            var session = _matches.GetRequired(message.MatchId);
            _chatLimiter.Enforce(playerId, session.MatchId);

            await session.QuickChatAsync(playerId, message.QuickChatId, CancellationToken.None).ConfigureAwait(false);
        }

        public async Task LeaveMatchAsync(LeaveMatchRequest request)
        {
            var playerId = RequirePlayerId();
            Guard();

            if (request is null || string.IsNullOrEmpty(request.MatchId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "matchId is required.");
            }

            var session = _matches.GetRequired(request.MatchId);
            _groups.RemoveMatchMember(session.MatchId, playerId);
            await session.LeaveAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------------

        private string RequirePlayerId()
        {
            if (string.IsNullOrEmpty(_playerId))
            {
                throw new GameException(ErrorCode.Unauthenticated, "A valid access token is required.");
            }

            if (_connections.IsSuperseded(_connectionId))
            {
                throw new GameException(ErrorCode.SessionSuperseded, "This account signed in from another device.");
            }

            return _playerId;
        }

        private void Guard()
        {
            if (!_rateLimiter.TryAcquire(_connectionId.ToString("N")))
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

        private Task<PlayerDto> LoadPlayerAsync(string playerId)
        {
            var session = _matches.GetForPlayer(playerId);
            if (session is not null)
            {
                if (string.Equals(session.White.PlayerId, playerId, StringComparison.Ordinal))
                {
                    return Task.FromResult(session.White);
                }

                if (string.Equals(session.Black.PlayerId, playerId, StringComparison.Ordinal))
                {
                    return Task.FromResult(session.Black);
                }
            }

            var name = Context.CallContext.GetHttpContext()?.User?.FindFirst(PlayerClaims.DisplayName)?.Value ?? playerId;
            return Task.FromResult(new PlayerDto
            {
                PlayerId = playerId,
                DisplayName = name,
                IsBot = false,
            });
        }
    }
}
