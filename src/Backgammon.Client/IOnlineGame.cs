using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;

namespace Backgammon.Client
{
    /// <summary>Lifecycle of the client's connection to the server.</summary>
    public enum ConnectionState
    {
        /// <summary>Never connected, or explicitly closed by the caller.</summary>
        Disconnected = 0,

        /// <summary>First connection attempt in progress.</summary>
        Connecting = 1,

        /// <summary>Hub is connected and the session has been recovered.</summary>
        Connected = 2,

        /// <summary>Connection was lost; the backoff loop is retrying.</summary>
        Reconnecting = 3,

        /// <summary>The caller closed the client. No further reconnects will happen.</summary>
        Closed = 4,
    }

    /// <summary>
    /// The game-facing seam. The Unity game implements this; the client library never
    /// references the game. Every callback is delivered through <see cref="IDispatcher"/>.
    /// </summary>
    public interface IOnlineGame
    {
        /// <summary>Connection state changed.</summary>
        void OnConnectionStateChanged(ConnectionState state);

        /// <summary>Matchmaking ticket changed.</summary>
        void OnMatchmakingUpdate(MatchmakingTicketDto ticket);

        /// <summary>
        /// A match was joined or recovered. <paramref name="snapshot"/> is authoritative;
        /// the game must rebuild its view from it.
        /// </summary>
        void OnMatchStarted(MatchSnapshotDto snapshot);

        /// <summary>
        /// A match event arrived. <paramref name="snapshot"/> is the client's current view
        /// after applying the event; it is authoritative whenever the event carried state.
        /// </summary>
        void OnMatchEvent(MatchEventDto matchEvent, MatchSnapshotDto snapshot);

        /// <summary>A predefined quick-chat message was received.</summary>
        void OnQuickChat(QuickChatMessageDto message);

        /// <summary>A non-fatal error was pushed by the server.</summary>
        void OnError(ErrorInfo error);
    }
}
