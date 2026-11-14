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
        public const int Current = 1;

        /// <summary>Oldest protocol version the server still accepts.</summary>
        public const int MinimumSupported = 1;
    }
}
