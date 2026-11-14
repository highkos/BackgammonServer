namespace Backgammon.Contracts.Protocol
{
    /// <summary>
    /// Stable, client-facing error codes. The numeric values are part of the wire
    /// contract: never renumber an existing member, only append.
    /// </summary>
    public enum ErrorCode
    {
        /// <summary>No error.</summary>
        None = 0,

        // ---- 1xxx: authentication / identity ---------------------------------
        /// <summary>No bearer token was supplied.</summary>
        Unauthenticated = 1000,
        /// <summary>The bearer token is malformed, expired or has a bad signature.</summary>
        InvalidToken = 1001,
        /// <summary>The account referenced by the token no longer exists.</summary>
        AccountNotFound = 1002,
        /// <summary>The account is banned or otherwise not allowed to play.</summary>
        AccountDisabled = 1003,
        /// <summary>The display name failed validation.</summary>
        InvalidDisplayName = 1004,
        /// <summary>The display name is already taken.</summary>
        DisplayNameTaken = 1005,
        /// <summary>The device identifier is missing or malformed.</summary>
        InvalidDeviceId = 1006,
        /// <summary>The same account connected from another device; this session was dropped.</summary>
        SessionSuperseded = 1007,

        // ---- 2xxx: protocol / request shape ----------------------------------
        /// <summary>The client protocol version is not supported by this server.</summary>
        ProtocolVersionMismatch = 2000,
        /// <summary>A required field was null, empty or out of range.</summary>
        InvalidRequest = 2001,
        /// <summary>The message exceeded the configured size limit.</summary>
        MessageTooLarge = 2002,
        /// <summary>The caller exceeded the configured rate limit.</summary>
        RateLimited = 2003,
        /// <summary>The caller is not a participant of the referenced match.</summary>
        NotAMatchParticipant = 2004,
        /// <summary>The caller is not connected to the referenced match.</summary>
        NotInMatch = 2005,

        // ---- 3xxx: matchmaking ------------------------------------------------
        /// <summary>The player is already queued.</summary>
        AlreadyQueued = 3000,
        /// <summary>The player is not queued.</summary>
        NotQueued = 3001,
        /// <summary>The player is already in an active match.</summary>
        AlreadyInMatch = 3002,
        /// <summary>Matchmaking is disabled on this server.</summary>
        MatchmakingDisabled = 3003,

        // ---- 4xxx: match / rules ---------------------------------------------
        /// <summary>The referenced match does not exist.</summary>
        MatchNotFound = 4000,
        /// <summary>The match has already finished.</summary>
        MatchFinished = 4001,
        /// <summary>The match was aborted.</summary>
        MatchAborted = 4002,
        /// <summary>It is not this player's turn.</summary>
        NotYourTurn = 4003,
        /// <summary>The submitted move set is not legal under the current rules.</summary>
        IllegalMove = 4004,
        /// <summary>The submitted <c>ExpectedStateVersion</c> is stale; a snapshot follows.</summary>
        StaleStateVersion = 4005,
        /// <summary>The turn timer expired before the submission arrived.</summary>
        TurnTimedOut = 4006,
        /// <summary>The player's total time pool is exhausted.</summary>
        TimePoolExhausted = 4007,
        /// <summary>The opponent is currently disconnected; play is paused.</summary>
        OpponentDisconnected = 4008,
        /// <summary>The submitted dice do not match the dice the server rolled.</summary>
        DiceMismatch = 4009,

        // ---- 5xxx: chat -------------------------------------------------------
        /// <summary>The quick-chat identifier is not in the catalogue.</summary>
        UnknownQuickChatId = 5000,
        /// <summary>Quick chat is only allowed inside an active match.</summary>
        ChatNotAllowed = 5001,

        // ---- 9xxx: server -----------------------------------------------------
        /// <summary>An unexpected server-side failure occurred. Details are logged, not returned.</summary>
        InternalError = 9000,
        /// <summary>The server is shutting down.</summary>
        ServerShuttingDown = 9001,
    }
}
