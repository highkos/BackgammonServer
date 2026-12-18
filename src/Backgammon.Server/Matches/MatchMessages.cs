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
        public BotTurnMessage(
            string playerId,
            MoveDto[] moves,
            int expectedStateVersion,
            long clientSeq,
            long generation,
            BoardStateDto? board = null,
            byte[]? dice = null)
        {
            PlayerId = playerId;
            Moves = moves ?? Array.Empty<MoveDto>();
            ExpectedStateVersion = expectedStateVersion;
            ClientSeq = clientSeq;
            Generation = generation;
            Board = board;
            Dice = dice ?? Array.Empty<byte>();
        }

        public string PlayerId { get; }

        public MoveDto[] Moves { get; }

        public int ExpectedStateVersion { get; }

        public long ClientSeq { get; }

        public long Generation { get; }

        /// <summary>Position captured before computation; distinguishes setting changes from game changes.</summary>
        public BoardStateDto? Board { get; }

        public byte[] Dice { get; }
    }

    internal sealed class AbortMessage : MatchMessage
    {
        public AbortMessage(MatchEndReason reason)
        {
            Reason = reason;
        }

        public MatchEndReason Reason { get; }
    }

    internal sealed class RollDiceMessage : MatchMessage<MatchStateDto>
    {
        public RollDiceMessage(string playerId, int expectedStateVersion)
        {
            PlayerId = playerId;
            ExpectedStateVersion = expectedStateVersion;
        }

        public string PlayerId { get; }

        public int ExpectedStateVersion { get; }
    }

    internal sealed class ResignMessage : MatchMessage<MatchStateDto>
    {
        public ResignMessage(string playerId, int expectedStateVersion)
        {
            PlayerId = playerId;
            ExpectedStateVersion = expectedStateVersion;
        }

        public string PlayerId { get; }

        public int ExpectedStateVersion { get; }
    }

    internal sealed class SetAutoRollMessage : MatchMessage<MatchStateDto>
    {
        public SetAutoRollMessage(string playerId, int expectedStateVersion, bool autoRoll)
        {
            PlayerId = playerId;
            ExpectedStateVersion = expectedStateVersion;
            AutoRoll = autoRoll;
        }

        public string PlayerId { get; }

        public int ExpectedStateVersion { get; }

        public bool AutoRoll { get; }
    }

    internal sealed class CubeOfferMessage : MatchMessage<MatchStateDto>    {
        public CubeOfferMessage(string playerId, int expectedStateVersion)
        {
            PlayerId = playerId;
            ExpectedStateVersion = expectedStateVersion;
        }

        public string PlayerId { get; }

        public int ExpectedStateVersion { get; }
    }

    internal sealed class CubeResponseMessage : MatchMessage<MatchStateDto>
    {
        public CubeResponseMessage(string playerId, int expectedStateVersion, bool accept)
        {
            PlayerId = playerId;
            ExpectedStateVersion = expectedStateVersion;
            Accept = accept;
        }

        public string PlayerId { get; }

        public int ExpectedStateVersion { get; }

        public bool Accept { get; }
    }

    /// <summary>
    /// Auto-accept posted when the answering player lets the cube offer timer expire. The
    /// generation guard discards the timer of an offer that was already answered.
    /// </summary>
    internal sealed class CubeOfferTimeoutMessage : MatchMessage
    {
        public CubeOfferTimeoutMessage(long generation)
        {
            Generation = generation;
        }

        public long Generation { get; }
    }

    internal sealed class PreRollWindowExpiredMessage : MatchMessage
    {
        public PreRollWindowExpiredMessage(long generation)
        {
            Generation = generation;
        }

        public long Generation { get; }
    }

    /// <summary>The bot's answer to a cube offer, posted off the actor channel.</summary>
    internal sealed class BotCubeResponseMessage : MatchMessage
    {
        public BotCubeResponseMessage(long generation, bool accept)
        {
            Generation = generation;
            Accept = accept;
        }

        public long Generation { get; }

        public bool Accept { get; }
    }

    internal sealed class StartMessage : MatchMessage
    {
    }

    internal sealed class RestoredMessage : MatchMessage
    {
    }
}
