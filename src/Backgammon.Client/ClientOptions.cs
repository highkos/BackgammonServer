using System;
using System.Net.Http;

namespace Backgammon.Client
{
    /// <summary>Client configuration. Nothing here is a secret.</summary>
    public sealed class ClientOptions
    {
        /// <summary>
        /// Base address of the server. <c>http://</c> means cleartext HTTP/2 (h2c) and is
        /// development only; <c>https://</c> is required in production because Android
        /// refuses cleartext HTTP/2.
        /// </summary>
        public string ServerAddress { get; set; } = "http://127.0.0.1:5001";

        /// <summary>Device identifier used for guest login. Persist it in platform-secure storage.</summary>
        public string DeviceId { get; set; } = string.Empty;

        /// <summary>Optional preferred display name sent on first login.</summary>
        public string? PreferredDisplayName { get; set; }

        /// <summary>Timeout for a single connection attempt.</summary>
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>Delay before the first reconnect attempt.</summary>
        public TimeSpan InitialReconnectDelay { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>Upper bound for the exponential backoff delay.</summary>
        public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Jitter fraction applied to each delay, e.g. 0.3 means +/-30%.</summary>
        public double ReconnectJitter { get; set; } = 0.3;

        /// <summary>Maximum reconnect attempts. 0 means retry forever.</summary>
        public int MaxReconnectAttempts { get; set; }

        /// <summary>Client heartbeat interval. Tuned for mobile network handovers.</summary>
        public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>How long the server may stay silent before the connection is considered dead.</summary>
        public TimeSpan HeartbeatTimeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Optional factory that supplies the HTTP handler used for the gRPC channel.
        /// Unity must set this to a factory returning <c>YetAnotherHttpHandler</c> with
        /// <c>Http2Only = true</c>, because the default <see cref="HttpClientHandler"/>
        /// cannot speak HTTP/2 on IL2CPP. When <c>null</c> a plain
        /// <see cref="HttpClientHandler"/> is used.
        /// </summary>
        public Func<HttpMessageHandler>? HttpHandlerFactory { get; set; }

        /// <summary>
        /// Optional hook to customise the HTTP handler, e.g. to trust a development
        /// certificate. Never disable validation in production. Runs after
        /// <see cref="HttpHandlerFactory"/> produced the handler.
        /// </summary>
        public Action<HttpMessageHandler>? ConfigureHttpHandler { get; set; }

        /// <summary>Optional sink for client-side diagnostics.</summary>
        public Action<string>? Log { get; set; }
    }
}
