using System;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Infrastructure;

namespace Backgammon.Server.Matches
{
    /// <summary>
    /// Base type for everything the match actor can process. Messages that expect an
    /// answer derive from <see cref="MatchMessage{T}"/>; fire-and-forget messages
    /// (timers, disconnects) derive from this type directly.
    /// </summary>
    public abstract class MatchMessage
    {
        internal void Fail(GameException exception)
        {
            if (this is ICompletable completable)
            {
                completable.Fail(exception);
            }
        }
    }

    internal interface ICompletable
    {
        void Fail(GameException exception);
    }

    public abstract class MatchMessage<T> : MatchMessage, ICompletable
    {
        private readonly TaskCompletionSource<T> _completion =
            new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Completion => _completion.Task;

        public void Complete(T value)
        {
            _completion.TrySetResult(value);
        }

        void ICompletable.Fail(GameException exception)
        {
            _completion.TrySetException(exception);
        }
    }

    internal sealed class JoinMessage : MatchMessage<MatchSnapshotDto>
    {
        public JoinMessage(string playerId)
        {
            PlayerId = playerId;
        }

        public string PlayerId { get; }
    }

    internal sealed class SnapshotMessage : MatchMessage<MatchSnapshotDto>
    {
        public SnapshotMessage(string playerId)
        {
            PlayerId = playerId;
        }

        public string PlayerId { get; }
    }

    internal sealed class TurnMessage : MatchMessage<TurnResultDto>
    {
        public TurnMessage(string playerId, TurnSubmissionDto submission, bool isServerGenerated = false)
        {
            PlayerId = playerId;
            Submission = submission;
            IsServerGenerated = isServerGenerated;
        }

        public string PlayerId { get; }

        public TurnSubmissionDto Submission { get; }

        /// <summary>
        /// True when the submission originates from the server itself (a bot turn or a
        /// no-move pass) rather than from a client. Server-generated turns carry the
        /// shared bot sequence counter, which is not comparable to a player's own
        /// counter, so they must neither consult nor advance the per-player
        /// idempotency sequence.
        /// </summary>
        public bool IsServerGenerated { get; }
    }

    internal sealed class LeaveMessage : MatchMessage<MatchSnapshotDto>
    {
        public LeaveMessage(string playerId)
        {
            PlayerId = playerId;
        }

        public string PlayerId { get; }
    }

    internal sealed class QuickChatMessage : MatchMessage<MatchEventDto>
    {
        public QuickChatMessage(string playerId, string quickChatId)
        {
            PlayerId = playerId;
            QuickChatId = quickChatId;
        }

        public string PlayerId { get; }

        public string QuickChatId { get; }
    }

    internal sealed class DisconnectMessage : MatchMessage
    {
        public DisconnectMessage(string playerId)
        {
            PlayerId = playerId;
        }

        public string PlayerId { get; }
    }

    internal sealed class TurnTimeoutMessage : MatchMessage
    {
        public TurnTimeoutMessage(long generation)
        {
            Generation = generation;
        }

        public long Generation { get; }
    }

    internal sealed class GraceExpiredMessage : MatchMessage
    {
        public GraceExpiredMessage(string playerId, long generation)
        {
            PlayerId = playerId;
            Generation = generation;
        }

        public string PlayerId { get; }

        public long Generation { get; }
    }

    internal sealed class BotTurnMessage : MatchMessage
    {
        public BotTurnMessage(string playerId, MoveDto[] moves, int expectedStateVersion, long clientSeq, long generation)
        {
            PlayerId = playerId;
            Moves = moves ?? Array.Empty<MoveDto>();
            ExpectedStateVersion = expectedStateVersion;
            ClientSeq = clientSeq;
            Generation = generation;
        }

        public string PlayerId { get; }

        public MoveDto[] Moves { get; }

        public int ExpectedStateVersion { get; }

        public long ClientSeq { get; }

        public long Generation { get; }
    }

    internal sealed class AbortMessage : MatchMessage
    {
        public AbortMessage(MatchEndReason reason)
        {
            Reason = reason;
        }

        public MatchEndReason Reason { get; }
    }

    internal sealed class StartMessage : MatchMessage
    {
    }

    internal sealed class RestoredMessage : MatchMessage
    {
    }
}
