using System;
using Backgammon.Contracts.Protocol;
using Grpc.Core;

namespace Backgammon.Client
{
    /// <summary>
    /// Turns a gRPC failure into a <see cref="GameErrorException"/> carrying the server's
    /// stable error code. Shared by every hub client so the wire format is decoded in one
    /// place.
    /// </summary>
    internal static class GameErrorTranslator
    {
        public static GameErrorException Translate(RpcException exception)
        {
            if (exception is null)
            {
                throw new ArgumentNullException(nameof(exception));
            }

            var code = ErrorCode.InternalError;
            var message = exception.Status.Detail;

            // Streaming hubs forward only the status detail of a ReturnStatusException, so the
            // error code travels inside it. Trailers are still honoured for unary services.
            if (GameErrorDetail.TryParse(exception.Status.Detail, out var parsedCode, out var parsedMessage))
            {
                code = parsedCode;
                message = parsedMessage;
            }
            else
            {
                var codeValue = FindTrailer(exception.Trailers, GameErrorTrailerKeys.CodeKey);
                if (codeValue is not null && int.TryParse(codeValue, out var numeric))
                {
                    code = (ErrorCode)numeric;
                }

                var messageValue = FindTrailer(exception.Trailers, GameErrorTrailerKeys.MessageKey);
                if (!string.IsNullOrEmpty(messageValue))
                {
                    message = messageValue;
                }
                else
                {
                    // A newer server may send a code this client does not know yet. Keep the
                    // human-readable half instead of showing the raw "<code>|<message>" wire form.
                    message = ExtractMessagePart(exception.Status.Detail) ?? message;
                }
            }

            if (string.IsNullOrEmpty(message))
            {
                message = "The server rejected the request.";
            }

            return new GameErrorException(code, message, exception);
        }

        private static string? ExtractMessagePart(string? detail)
        {
            if (string.IsNullOrEmpty(detail))
            {
                return null;
            }

            var index = detail!.IndexOf(GameErrorDetail.Separator);
            if (index <= 0 || index == detail.Length - 1)
            {
                return null;
            }

            for (var i = 0; i < index; i++)
            {
                if (!char.IsDigit(detail[i]))
                {
                    return null;
                }
            }

            return detail.Substring(index + 1);
        }

        private static string? FindTrailer(Metadata? trailers, string key)
        {
            if (trailers is null)
            {
                return null;
            }

            foreach (var entry in trailers)
            {
                if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Value;
                }
            }

            return null;
        }
    }
}
