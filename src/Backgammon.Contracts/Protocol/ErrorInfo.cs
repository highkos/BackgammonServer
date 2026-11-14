using MessagePack;

namespace Backgammon.Contracts.Protocol
{
    /// <summary>
    /// Error payload returned to the client. Never contains a stack trace or any
    /// server-internal detail; <see cref="Message"/> is a short, safe, human-readable
    /// string and <see cref="CorrelationId"/> can be quoted to support.
    /// </summary>
    [MessagePackObject]
    public sealed class ErrorInfo
    {
        [Key(0)]
        public ErrorCode Code { get; set; }

        [Key(1)]
        public string Message { get; set; } = string.Empty;

        /// <summary>Server-side correlation id for log lookup. Safe to expose.</summary>
        [Key(2)]
        public string? CorrelationId { get; set; }

        public static ErrorInfo Create(ErrorCode code, string message, string? correlationId = null)
        {
            return new ErrorInfo { Code = code, Message = message, CorrelationId = correlationId };
        }
    }
}
