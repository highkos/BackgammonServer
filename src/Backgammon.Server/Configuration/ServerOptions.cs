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

    /// <summary>Which <c>IGameRules</c> / <c>IBotBrain</c> implementation the server uses.</summary>
    public sealed class RulesOptions
    {
        public const string SectionName = "Rules";

        /// <summary>
        /// <c>Placeholder</c> (default) or <c>TavlaAI</c>. The placeholder is a stub rule set
        /// and must not be used in production; <c>TavlaAI</c> requires the real engine to have
        /// been available at build time.
        /// </summary>
        public string Provider { get; set; } = "Placeholder";

        /// <summary>
        /// Path to the ONNX policy/value model the bot plays with. Relative paths are resolved
        /// against the content root. When the file is missing the bot falls back to the
        /// heuristic scorer and logs a warning; it never fails the match.
        /// </summary>
        public string? ModelPath { get; set; } = "models/model.onnx";

        /// <summary>
        /// Path to the ONNX doubling-cube model. When present the bot's cube decisions come
        /// from the network (measured cube ER 0.0026 versus 0.0642 for the closed-form
        /// adviser). When it is missing the server falls back to the pip heuristic.
        /// </summary>
        public string? CubeModelPath { get; set; } = "models/cube.onnx";

        /// <summary>
        /// Optional path to the one-sided bearoff database. When present the bot uses exact
        /// bearoff values, exactly like the offline client.
        /// </summary>
        public string? BearoffPath { get; set; } = "models/bearoff1_v1.bin";
    }

    public sealed class MatchOptions
    {
        public const string SectionName = "Match";

            /// <summary>Points needed to win a match when the player did not choose a length.</summary>
        [Range(1, 25)]
        public int TargetPoints { get; set; } = 5;

            /// <summary>Largest point target a client may request.</summary>
            [Range(1, 25)]
            public int MaxTargetPoints { get; set; } = 25;

            /// <summary>Largest best-of game count a client may request.</summary>
            [Range(1, 21)]
            public int MaxGameCount { get; set; } = 21;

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

        /// <summary>
        /// Delay before the server automatically passes a turn whose player has no legal
        /// move at all (e.g. on the bar against a closed home board), in milliseconds.
        /// Gives the player time to see the rolled dice before the turn passes.
        /// </summary>
        [Range(0, 60000)]
        public int NoMovePassDelayMs { get; set; } = 1500;

        /// <summary>Hard cap on how long a bot may compute a turn, in milliseconds.</summary>
        [Range(100, 120000)]
        public int BotComputeTimeoutMs { get; set; } = 10000;

        /// <summary>
        /// How long a player has to answer a doubling cube offer, in seconds. When the timer
        /// expires the cube is accepted automatically, so stalling cannot avoid the raise.
        /// </summary>
        [Range(5, 600)]
        public int CubeOfferSeconds { get; set; } = 20;

        /// <summary>
        /// How long a human keeps the "double before the roll" window open in auto-roll mode,
        /// in seconds. The server waits this long before rolling, so the player can offer the
        /// cube before seeing the dice. 0 disables the window (dice appear immediately).
        /// </summary>
        [Range(0, 60)]
        public int PreRollCubeWindowSeconds { get; set; } = 2;

        /// <summary>
        /// When true (tournament rules) each side rolls one die at the start of a match and the
        /// higher die starts. Turn it off to always start with white, which keeps deterministic
        /// test harnesses and legacy behaviour working.
        /// </summary>
        public bool OpeningRollEnabled { get; set; } = true;

        /// <summary>Rating change is skipped for matches that involve a bot.</summary>
        public bool RateBotMatches { get; set; }

        /// <summary>What to do with unfinished matches found at startup.</summary>
        public RestartPolicy RestartPolicy { get; set; } = RestartPolicy.Resume;

        /// <summary>
        /// How long a finished match stays in the registry so a reconnecting client can still
        /// read the final state. After this window the session is evicted and disposed.
        /// </summary>
        [Range(0, 3600)]
        public int FinishedRetentionSeconds { get; set; } = 300;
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

        /// <summary>Master switch for free-text chat. Quick chat is unaffected.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>User-content terms version a player must accept before sending free text.</summary>
        [Range(0, 1000)]
        public int RequiredTermsVersion { get; set; } = 1;

        /// <summary>Maximum accepted message length in characters, after trimming.</summary>
        [Range(1, 2000)]
        public int MaxContentLength { get; set; } = 500;

        /// <summary>Sustained send rate per player per channel, in messages per second.</summary>
        [Range(0.01, 100)]
        public double MaxMessagesPerChannelPerSecond { get; set; } = 0.5;

        /// <summary>Burst allowance for the per-channel send limiter.</summary>
        [Range(1, 100)]
        public int ChannelBurst { get; set; } = 3;

        /// <summary>Hard cap on messages a player may send in any 60-second window.</summary>
        [Range(1, 600)]
        public int MaxMessagesPerMinute { get; set; } = 20;

        /// <summary>How many undelivered direct messages are returned on reconnect.</summary>
        [Range(1, 1000)]
        public int MaxPendingMessages { get; set; } = 100;

        /// <summary>Window used to coalesce channel writes into one transaction.</summary>
        [Range(0, 1000)]
        public int BatchWindowMs { get; set; } = 50;

        public ChatRetentionOptions Retention { get; set; } = new ChatRetentionOptions();

        public ChatFilterOptions Filter { get; set; } = new ChatFilterOptions();

        /// <summary>Public rooms. Seeded into the database at startup; users cannot create rooms.</summary>
        public ChatRoomOptions[] Rooms { get; set; } = Array.Empty<ChatRoomOptions>();
    }

    public sealed class ChatRetentionOptions
    {
        /// <summary>Days a match-channel message is kept.</summary>
        [Range(1, 3650)]
        public int MatchDays { get; set; } = 90;

        /// <summary>Days a direct message is kept.</summary>
        [Range(1, 3650)]
        public int DirectDays { get; set; } = 90;

        /// <summary>Days a room message is kept. Rooms are high volume, so this is short.</summary>
        [Range(1, 3650)]
        public int RoomDays { get; set; } = 7;
    }

    public sealed class ChatFilterOptions
    {
        /// <summary>
        /// Filter implementation to use. <c>Profanity</c> (default) is the real filter;
        /// <c>Placeholder</c> is kept for tests and for comparing behaviour.
        /// </summary>
        [Required]
        public string Provider { get; set; } = "Profanity";

        /// <summary>
        /// Extra terms appended to the built-in list, matched as word prefixes and masked.
        /// Use this to react to abuse without shipping a new build.
        /// </summary>
        public string[] AdditionalTerms { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Words that must never be masked even when they contain a term (place names,
        /// legitimate words that collide with a short term).
        /// </summary>
        public string[] Whitelist { get; set; } = Array.Empty<string>();
    }

    public sealed class ChatRoomOptions
    {
        [Required]
        [MinLength(1)]
        [MaxLength(32)]
        public string Id { get; set; } = string.Empty;

        [Required]
        [MinLength(1)]
        [MaxLength(64)]
        public string DisplayName { get; set; } = string.Empty;

        [Required]
        [MinLength(2)]
        [MaxLength(8)]
        public string Language { get; set; } = "tr";

        [Range(2, 5000)]
        public int MaxMembers { get; set; } = 200;
    }

    public sealed class SocialOptions
    {
        public const string SectionName = "Social";

        /// <summary>Maximum accepted friends per player.</summary>
        [Range(1, 5000)]
        public int MaxFriends { get; set; } = 200;

        /// <summary>Maximum unanswered outgoing friend requests per player.</summary>
        [Range(1, 1000)]
        public int MaxPendingOutgoing { get; set; } = 50;

        /// <summary>Friend requests a player may send in any 24-hour window.</summary>
        [Range(1, 1000)]
        public int FriendRequestsPerDay { get; set; } = 20;

        /// <summary>Debounce applied to presence fan-out, in milliseconds.</summary>
        [Range(0, 60000)]
        public int PresenceDebounceMs { get; set; } = 1000;
    }

    public sealed class ModerationOptions
    {
        public const string SectionName = "Moderation";

        /// <summary>Reports a player may file in any 24-hour window.</summary>
        [Range(1, 1000)]
        public int ReportsPerDay { get; set; } = 10;

        /// <summary>Distinct reporters needed before a message is hidden automatically.</summary>
        [Range(1, 100)]
        public int AutoHideReportThreshold { get; set; } = 3;

        /// <summary>Rolling window in which filter rejections are counted, in minutes.</summary>
        [Range(1, 1440)]
        public int ViolationWindowMinutes { get; set; } = 10;

        /// <summary>Escalating mutes applied as the violation count grows.</summary>
        public MuteEscalationRule[] MuteEscalation { get; set; } = Array.Empty<MuteEscalationRule>();
    }

    public sealed class MuteEscalationRule
    {
        /// <summary>Violation count at or above which this rule applies.</summary>
        [Range(1, 1000)]
        public int Violations { get; set; }

        /// <summary>Mute duration in minutes.</summary>
        [Range(1, 525600)]
        public int Minutes { get; set; }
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

        /// <summary>When false, <c>ISpectatorHub</c> rejects every join.</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// Broadcast delay applied to spectator events, in milliseconds. Must be at least
        /// <see cref="MatchOptions.TurnSeconds"/> seconds so a spectator can never relay
        /// information to a seated player.
        /// </summary>
        [Range(0, 600000)]
        public int BroadcastDelayMs { get; set; } = 30000;

        /// <summary>Maximum concurrent spectators per match.</summary>
        [Range(1, 10000)]
        public int MaxSpectatorsPerMatch { get; set; } = 50;

        /// <summary>Maximum matches one player may watch at the same time.</summary>
        [Range(1, 100)]
        public int MaxWatchedMatchesPerPlayer { get; set; } = 3;

        /// <summary>Spectator joins allowed per player per minute.</summary>
        [Range(1, 600)]
        public int JoinPerMinute { get; set; } = 5;
    }

    public sealed class LeaderboardOptions
    {
        public const string SectionName = "Leaderboard";

        /// <summary>How often the leaderboard snapshot is regenerated, in seconds.</summary>
        [Range(10, 86400)]
        public int SnapshotIntervalSeconds { get; set; } = 60;

        /// <summary>Rows materialised per scope.</summary>
        [Range(1, 10000)]
        public int TopCount { get; set; } = 100;

        /// <summary>Season length in days.</summary>
        [Range(1, 3650)]
        public int SeasonLengthDays { get; set; } = 90;
    }

    public sealed class DatabaseOptions
    {
        public const string SectionName = "Database";

        /// <summary>
        /// When true the server applies pending EF Core migrations at startup. Production
        /// keeps this false and runs <c>dotnet ef database update</c> by hand (RUNBOOK §12).
        /// </summary>
        public bool AutoMigrate { get; set; } = true;

        /// <summary>
        /// When true and <see cref="AutoMigrate"/> is false, the server refuses to start if
        /// migrations are pending. Prevents running against a stale schema.
        /// </summary>
        public bool FailOnPendingMigrations { get; set; } = true;
    }
}
