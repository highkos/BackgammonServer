using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Infrastructure
{
    /// <summary>
    /// Logs the negotiated HTTP protocol, TLS version and cipher suite once per connection so
    /// operators can prove that gRPC really runs over HTTP/2 + TLS in production
    /// (RUNBOOK §2.5). Logging once per connection keeps the log free of per-request noise.
    /// </summary>
    public static class TransportDiagnostics
    {
        private const int MaxTrackedConnections = 4096;

        private static readonly ConcurrentDictionary<string, byte> Seen = new ConcurrentDictionary<string, byte>();

        public static Task InvokeAsync(HttpContext context, Func<Task> next, ILogger logger)
        {
            if (Seen.Count > MaxTrackedConnections)
            {
                Seen.Clear();
            }

            if (Seen.TryAdd(context.Connection.Id, 0))
            {
                var handshake = context.Features.Get<ITlsHandshakeFeature>();

                logger.LogInformation(
                    "Connection {ConnectionId} from {RemoteIp}: http={Protocol} tls={TlsVersion} cipher={CipherSuite}",
                    context.Connection.Id,
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    context.Request.Protocol,
                    handshake is null ? "none" : handshake.Protocol.ToString(),
                    handshake is null ? "none" : handshake.NegotiatedCipherSuite.ToString());
            }

            return next();
        }
    }
}
