using System;
using System.Globalization;

namespace Backgammon.Contracts.Protocol
{
    /// <summary>
    /// gRPC trailer keys that carry a machine-readable error code and a safe message.
    /// Shared by the server and every client so the wire format has a single definition.
    /// </summary>
    public static class GameErrorTrailerKeys
    {
        public const string CodeKey = "bg-error-code";

        public const string MessageKey = "bg-error-message";
    }

    /// <summary>
    /// Wire format for a game error carried in a gRPC status detail.
    /// </summary>
    /// <remarks>
    /// MagicOnion streaming hubs discard trailers: any exception thrown by a hub method is
    /// replaced with a generic <c>Internal</c> status unless it is a
    /// <c>MagicOnion.ReturnStatusException</c>, whose <c>Detail</c> string is forwarded
    /// verbatim. The detail therefore carries the error code and the safe message, joined by
    /// <see cref="Separator"/>. Unary services use the same format so both paths behave alike.
    /// </remarks>
    public static class GameErrorDetail
    {
        public const char Separator = '|';

        public static string Format(ErrorCode code, string message)
        {
            return ((int)code).ToString(CultureInfo.InvariantCulture) + Separator + (message ?? string.Empty);
        }

        public static bool TryParse(string? detail, out ErrorCode code, out string message)
        {
            code = ErrorCode.None;
            message = string.Empty;

            if (string.IsNullOrEmpty(detail))
            {
                return false;
            }

            var index = detail!.IndexOf(Separator);
            if (index <= 0)
            {
                return false;
            }

            if (!int.TryParse(detail.Substring(0, index), NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
            {
                return false;
            }

            if (!Enum.IsDefined(typeof(ErrorCode), numeric))
            {
                return false;
            }

            code = (ErrorCode)numeric;
            message = detail.Substring(index + 1);
            return true;
        }
    }

    /// <summary>
    /// A failure reported by the server with a stable <see cref="ErrorCode"/>. The message
    /// is short, non-localised and safe to log; it is never a stack trace.
    /// </summary>
    public sealed class GameErrorException : Exception
    {
        public GameErrorException(ErrorCode code, string message)
            : base(message)
        {
            Code = code;
        }

        public GameErrorException(ErrorCode code, string message, Exception innerException)
            : base(message, innerException)
        {
            Code = code;
        }

        public ErrorCode Code { get; }

        public ErrorInfo ToErrorInfo(string? correlationId = null)
        {
            return ErrorInfo.Create(Code, Message, correlationId);
        }
    }
}
