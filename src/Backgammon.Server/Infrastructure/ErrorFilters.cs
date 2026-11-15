using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Protocol;
using Grpc.Core;
using MagicOnion;
using MagicOnion.Server;
using MagicOnion.Server.Filters;
using MagicOnion.Server.Hubs;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Infrastructure
{
    /// <summary>Trailer keys used to carry a machine-readable error code back to the client.</summary>
    public static class GameErrorTrailers
    {
        public const string CodeKey = GameErrorTrailerKeys.CodeKey;

        public const string MessageKey = GameErrorTrailerKeys.MessageKey;
    }

    /// <summary>
    /// Converts server exceptions into <see cref="ReturnStatusException"/> so the client
    /// receives a stable <see cref="ErrorCode"/> instead of a generic internal error.
    /// Unexpected exceptions are logged and replaced with a generic message, so no stack
    /// trace or internal detail ever reaches a client.
    /// </summary>
    /// <remarks>
    /// MagicOnion streaming hubs do not forward gRPC trailers; they only forward the status
    /// code and detail of a <see cref="ReturnStatusException"/>. The detail therefore carries
    /// the error code using <see cref="GameErrorDetail"/>.
    /// </remarks>
    internal static class GameErrorTranslator
    {
        public static ReturnStatusException Translate(Exception exception, ILogger? logger, string? path)
        {
            if (exception is ReturnStatusException status)
            {
                return status;
            }

            if (exception is GameException game)
            {
                return Build(game.Code, game.Message);
            }

            logger?.LogError(exception, "Unhandled error while processing {Path}.", path);
            return Build(ErrorCode.InternalError, "An unexpected server error occurred.");
        }

        private static ReturnStatusException Build(ErrorCode code, string message)
        {
            return new ReturnStatusException(MapStatus(code), GameErrorDetail.Format(code, message));
        }

        private static StatusCode MapStatus(ErrorCode code)
        {
            switch (code)
            {
                case ErrorCode.Unauthenticated:
                case ErrorCode.SessionSuperseded:
                    return StatusCode.Unauthenticated;
                case ErrorCode.RateLimited:
                case ErrorCode.ChatRateLimited:
                case ErrorCode.ReportRateLimited:
                    return StatusCode.ResourceExhausted;
                case ErrorCode.InvalidRequest:
                case ErrorCode.ProtocolVersionMismatch:
                case ErrorCode.UnknownQuickChatId:
                case ErrorCode.ChatContentInvalid:
                case ErrorCode.ChatContentRejected:
                case ErrorCode.FriendSelfNotAllowed:
                    return StatusCode.InvalidArgument;
                case ErrorCode.NotAMatchParticipant:
                case ErrorCode.NotFriends:
                case ErrorCode.FriendBlocked:
                case ErrorCode.SpectatorNotAllowed:
                    return StatusCode.PermissionDenied;
                case ErrorCode.ChatChannelNotFound:
                case ErrorCode.ReportTargetNotFound:
                case ErrorCode.FriendRequestNotFound:
                case ErrorCode.SpectatorMatchNotLive:
                    return StatusCode.NotFound;
                case ErrorCode.InternalError:
                case ErrorCode.ServerShuttingDown:
                    return StatusCode.Internal;
                default:
                    return StatusCode.FailedPrecondition;
            }
        }
    }

    /// <summary>Applies <see cref="GameErrorTranslator"/> to every streaming hub method.</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class GameErrorFilterAttribute : StreamingHubFilterAttribute
    {
        public override async ValueTask Invoke(StreamingHubContext context, Func<StreamingHubContext, ValueTask> next)
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var logger = context.ServiceContext.ServiceProvider.GetService(typeof(ILogger<GameErrorFilterAttribute>))
                    as ILogger<GameErrorFilterAttribute>;
                throw GameErrorTranslator.Translate(ex, logger, context.Path);
            }
        }
    }

    /// <summary>Applies <see cref="GameErrorTranslator"/> to every unary service method.</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class ServiceErrorFilterAttribute : MagicOnionFilterAttribute
    {
        public override async ValueTask Invoke(ServiceContext context, Func<ServiceContext, ValueTask> next)
        {
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                var logger = context.ServiceProvider.GetService(typeof(ILogger<ServiceErrorFilterAttribute>))
                    as ILogger<ServiceErrorFilterAttribute>;
                throw GameErrorTranslator.Translate(ex, logger, context.CallContext?.Method);
            }
        }
    }
}
