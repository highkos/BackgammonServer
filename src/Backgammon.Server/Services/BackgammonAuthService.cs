using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Contracts.Services;
using Backgammon.Server.Auth;
using Backgammon.Server.Infrastructure;
using Grpc.Core;
using MagicOnion;
using MagicOnion.Server;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Services
{
    /// <summary>
    /// Unary identity service. <see cref="GuestLoginAsync"/> is anonymous; the other two
    /// require a bearer token.
    /// </summary>
    [ServiceErrorFilter]
    public sealed class BackgammonAuthService : ServiceBase<IBackgammonAuthService>, IBackgammonAuthService
    {
        private readonly PlayerService _players;
        private readonly ILogger<BackgammonAuthService> _log;

        public BackgammonAuthService(PlayerService players, ILogger<BackgammonAuthService> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        [AllowAnonymous]
        public async UnaryResult<LoginResponse> GuestLoginAsync(GuestLoginRequest request)
        {
            return await ExecuteAsync(() => _players.GuestLoginAsync(request, Context.CallContext.CancellationToken)).ConfigureAwait(false);
        }

        [Authorize]
        public async UnaryResult<SetDisplayNameResponse> SetDisplayNameAsync(SetDisplayNameRequest request)
        {
            var playerId = RequirePlayerId();
            return await ExecuteAsync(() => _players.SetDisplayNameAsync(playerId, request, Context.CallContext.CancellationToken)).ConfigureAwait(false);
        }

        [Authorize]
        public async UnaryResult<DeleteAccountResponse> DeleteAccountAsync(DeleteAccountRequest request)
        {
            var playerId = RequirePlayerId();
            return await ExecuteAsync(() => _players.DeleteAccountAsync(playerId, request, Context.CallContext.CancellationToken)).ConfigureAwait(false);
        }

        private string RequirePlayerId()
        {
            var playerId = Context.CallContext.GetHttpContext()?.User?.FindFirst(PlayerClaims.PlayerId)?.Value;
            if (string.IsNullOrEmpty(playerId))
            {
                throw new GameException(ErrorCode.Unauthenticated, "A valid access token is required.");
            }

            return playerId;
        }

        private async Task<T> ExecuteAsync<T>(Func<Task<T>> action)
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (GameException ex)
            {
                _log.LogInformation("Auth call rejected: {Code} {Message}", ex.Code, ex.Message);
                throw;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Unexpected failure in the auth service.");
                throw new GameException(ErrorCode.InternalError, "Unexpected server error.");
            }
        }
    }
}
