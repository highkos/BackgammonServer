using System;
using System.ComponentModel.DataAnnotations;

namespace Backgammon.Server.Configuration
{
    /// <summary>How the Kestrel endpoints are configured.</summary>
    public enum TransportMode
    {
        /// <summary>Cleartext HTTP/2 (h2c). Development only.</summary>
        H2C = 0,

        /// <summary>TLS with HTTP/2. Mandatory in Production.</summary>
        Tls = 1,
    }

    public sealed class TransportOptions
    {
        public const string SectionName = "Transport";

        public TransportMode Mode { get; set; } = TransportMode.H2C;

        /// <summary>Port that serves the MagicOnion/gRPC endpoint.</summary>
        [Range(1, 65535)]
        public int GrpcPort { get; set; } = 5001;

        /// <summary>Port that serves the HTTP/1.1 health endpoint. Bound to loopback only.</summary>
        [Range(1, 65535)]
        public int HealthPort { get; set; } = 5003;

        public TlsOptions Tls { get; set; } = new TlsOptions();
    }

    public sealed class TlsOptions
    {
        /// <summary>PFX path. Used in development. In production the certificate is read from a store.</summary>
        public string? CertificatePath { get; set; }

        /// <summary>PFX password. Supply through user-secrets or an environment variable, never in a file.</summary>
        public string? CertificatePassword { get; set; }

        /// <summary>Certificate store name, e.g. <c>WebHosting</c>.</summary>
        public string StoreName { get; set; } = "WebHosting";

        public string StoreLocation { get; set; } = "LocalMachine";

        /// <summary>Subject distinguished name to look up, e.g. <c>CN=game.koseli.com.tr</c>.</summary>
        public string? SubjectDistinguishedName { get; set; }
    }

    public sealed class AuthOptions
    {
        public const string SectionName = "Auth";

        /// <summary>HMAC-SHA256 signing key for access tokens. Minimum 32 bytes.</summary>
        [Required]
        [MinLength(32)]
        public string SigningKey { get; set; } = string.Empty;

        /// <summary>Pepper used to derive the account id from the device identifier.</summary>
        [Required]
        [MinLength(32)]
        public string DeviceIdPepper { get; set; } = string.Empty;

        public string Issuer { get; set; } = "backgammon";

        public string Audience { get; set; } = "backgammon-client";

        [Range(1, 1440)]
        public int AccessTokenMinutes { get; set; } = 15;

        /// <summary>Minimum display-name length.</summary>
        [Range(1, 32)]
        public int DisplayNameMinLength { get; set; } = 3;

        /// <summary>Maximum display-name length.</summary>
        [Range(1, 32)]
        public int DisplayNameMaxLength { get; set; } = 20;
    }

    public enum TurnTimeoutRule
    {
        /// <summary>The player who ran out of turn time loses the match.</summary>
        Forfeit = 0,

        /// <summary>The server plays a random legal turn on the player's behalf.</summary>
        AutoPass = 1,
    }

    public sealed class MatchOptions
    {
        public const string SectionName = "Match";

        /// <summary>Points needed to win a match.</summary>
        [Range(1, 25)]
        public int TargetPoints { get; set; } = 5;

        /// <summary>Per-turn time limit in seconds.</summary>
        [Range(5, 600)]
        public int TurnSeconds { get; set; } = 30;

        /// <summary>Total time pool per player in seconds.</summary>
        [Range(30, 7200)]
        public int TotalTimeSeconds { get; set; } = 600;

        /// <summary>Grace period after a disconnect before the player forfeits, in seconds.</summary>
        [Range(5, 600)]
        public int DisconnectGraceSeconds { get; set; } = 60;

        public TurnTimeoutRule TurnTimeoutRule { get; set; } = TurnTimeoutRule.Forfeit;

        /// <summary>Consecutive turn timeouts tolerated when <see cref="TurnTimeoutRule"/> is AutoPass.</summary>
        [Range(1, 20)]
        public int MaxConsecutiveTimeouts { get; set; } = 3;

        /// <summary>Artificial delay before the bot plays, in milliseconds.</summary>
        [Range(0, 60000)]
        public int BotDelayMs { get; set; } = 1200;

        /// <summary>Hard cap on how long a bot may compute a turn, in milliseconds.</summary>
        [Range(100, 120000)]
        public int BotComputeTimeoutMs { get; set; } = 10000;

        /// <summary>Rating change is skipped for matches that involve a bot.</summary>
        public bool RateBotMatches { get; set; }

        /// <summary>What to do with unfinished matches found at startup.</summary>
        public RestartPolicy RestartPolicy { get; set; } = RestartPolicy.Resume;
    }

    public enum RestartPolicy
    {
        /// <summary>Restore the match, pause it and wait for the players to reconnect.</summary>
        Resume = 0,

        /// <summary>Abort the match without changing ratings.</summary>
        Abort = 1,
    }

    public sealed class MatchmakingOptions
    {
        public const string SectionName = "Matchmaking";

        public bool Enabled { get; set; } = true;

        /// <summary>Initial rating window.</summary>
        [Range(0, 5000)]
        public int InitialRatingWindow { get; set; } = 100;

        /// <summary>How much the window widens per second of waiting.</summary>
        [Range(0, 1000)]
        public int RatingWindowGrowthPerSecond { get; set; } = 50;

        /// <summary>Upper bound for the rating window.</summary>
        [Range(0, 10000)]
        public int MaxRatingWindow { get; set; } = 2000;

        /// <summary>After this many seconds in the queue the player is paired with a bot.</summary>
        [Range(1, 600)]
        public int BotFallbackSeconds { get; set; } = 10;

        /// <summary>How often the queue is evaluated.</summary>
        [Range(50, 5000)]
        public int TickIntervalMs { get; set; } = 250;

        /// <summary>Rating assigned to a brand-new account.</summary>
        [Range(0, 5000)]
        public int StartingRating { get; set; } = 1200;

        /// <summary>Elo K-factor.</summary>
        [Range(1, 100)]
        public int EloKFactor { get; set; } = 32;
    }

    public sealed class ChatOptions
    {
        public const string SectionName = "Chat";

        /// <summary>Minimum milliseconds between two quick-chat messages from the same player.</summary>
        [Range(0, 60000)]
        public int MinIntervalMs { get; set; } = 2000;

        /// <summary>Maximum quick-chat messages allowed per match per player.</summary>
        [Range(1, 1000)]
        public int MaxPerMatch { get; set; } = 30;
    }

    public sealed class LimitsOptions
    {
        public const string SectionName = "Limits";

        /// <summary>Maximum accepted inbound message size in bytes.</summary>
        [Range(1024, 4 * 1024 * 1024)]
        public int MaxMessageBytes { get; set; } = 64 * 1024;

        /// <summary>Hub calls allowed per connection per second.</summary>
        [Range(1, 1000)]
        public int CallsPerSecond { get; set; } = 20;

        /// <summary>Burst allowance for the per-connection rate limiter.</summary>
        [Range(1, 1000)]
        public int Burst { get; set; } = 40;
    }

    public sealed class SpectatorOptions
    {
        public const string SectionName = "Spectator";

        /// <summary>Reserved for Stage 2. Spectator join is not implemented yet.</summary>
        public bool Enabled { get; set; }

        /// <summary>Broadcast delay applied to spectator events, in milliseconds.</summary>
        [Range(0, 600000)]
        public int BroadcastDelayMs { get; set; } = 30000;
    }
}
