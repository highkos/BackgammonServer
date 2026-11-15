using System;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Order-independent key for a pair of players, so a friendship can only ever have one
    /// row regardless of who sent the request.
    /// </summary>
    public static class FriendshipPair
    {
        /// <summary>Builds the canonical <c>low:high</c> key for two player ids.</summary>
        public static string Key(string playerA, string playerB)
        {
            if (string.IsNullOrEmpty(playerA) || string.IsNullOrEmpty(playerB))
            {
                throw new ArgumentException("Both player ids are required.");
            }

            return string.CompareOrdinal(playerA, playerB) <= 0
                ? playerA + ":" + playerB
                : playerB + ":" + playerA;
        }
    }
}
