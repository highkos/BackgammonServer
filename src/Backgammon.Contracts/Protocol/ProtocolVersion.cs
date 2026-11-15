using System;

namespace Backgammon.Contracts.Protocol
{
    /// <summary>
    /// Wire protocol version. Bumped whenever a breaking change is made to any
    /// hub interface or DTO. The server rejects clients whose version differs.
    /// </summary>
    public static class ProtocolVersion
    {
        /// <summary>Current protocol version.</summary>
        /// <remarks>
        /// 2 added the Stage 2 chat, social and spectator hubs. The Stage 1 match hub is
        /// unchanged, but the version is bumped because a Stage 1 client cannot use the
        /// new features and must be told to update.
        /// </remarks>
        public const int Current = 2;

        /// <summary>Oldest protocol version the server still accepts.</summary>
        public const int MinimumSupported = 1;
    }
}
