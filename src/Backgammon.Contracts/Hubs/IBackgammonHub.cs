using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using MagicOnion;

namespace Backgammon.Contracts.Hubs
{
    /// <summary>
    /// Server-to-client callbacks. Implemented by the client, invoked by the server.
    /// </summary>
    public interface IBackgammonHubReceiver
    {
        /// <summary>Matchmaking ticket changed (searching, matched, cancelled).</summary>
        void OnMatchmakingUpdate(MatchmakingTicketDto ticket);

        /// <summary>A match event happened. <c>State</c> is authoritative when present.</summary>
        void OnMatchEvent(MatchEventDto matchEvent);

        /// <summary>A non-fatal error. Fatal errors surface as exceptions on the call.</summary>
        void OnError(ErrorInfo error);
    }

    /// <summary>
    /// The single realtime hub. Everything that needs server push goes through here.
    /// </summary>
    /// <remarks>
    /// Session recovery is <b>not</b> provided by MagicOnion StreamingHub: when the
    /// connection drops the hub instance and its group membership are gone. The
    /// client therefore re-authenticates, calls <see cref="GetActiveMatchAsync"/>,
    /// re-joins with <see cref="JoinMatchAsync"/> and finally calls
    /// <see cref="RequestSnapshotAsync"/> to rebuild its view. See
    /// <c>docs/ARCHITECTURE.md</c> §9 and <c>docs/PROTOCOL.md</c> §8.
    /// </remarks>
    public interface IBackgammonHub : IStreamingHub<IBackgammonHub, IBackgammonHubReceiver>
    {
        /// <summary>Joins the matchmaking queue. Idempotent while queued.</summary>
        Task<MatchmakingTicketDto> EnqueueAsync(EnqueueRequest request);

        /// <summary>Leaves the matchmaking queue.</summary>
        Task<MatchmakingTicketDto> CancelMatchmakingAsync(CancelMatchmakingRequest request);

        /// <summary>Current ticket, or a <see cref="MatchmakingStatus.Cancelled"/> ticket when not queued.</summary>
        Task<MatchmakingTicketDto> GetMatchmakingStatusAsync();

        /// <summary>Finds the caller's unfinished match, if any. First step of reconnect.</summary>
        Task<ActiveMatchDto> GetActiveMatchAsync();

        /// <summary>Joins the match group and returns a full snapshot.</summary>
        Task<MatchSnapshotDto> JoinMatchAsync(JoinMatchRequest request);

        /// <summary>Returns a full snapshot. Used after a stale-version rejection.</summary>
        Task<MatchSnapshotDto> RequestSnapshotAsync(RequestSnapshotRequest request);

        /// <summary>Submits one atomic turn (all sub-moves for the rolled dice).</summary>
        Task<TurnResultDto> SubmitTurnAsync(TurnSubmissionDto submission);

        /// <summary>Sends a predefined quick-chat message to the opponent.</summary>
        Task SendQuickChatAsync(QuickChatMessageDto message);

        /// <summary>Leaves the match group without forfeiting.</summary>
        Task LeaveMatchAsync(LeaveMatchRequest request);
    }
}
