using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;

namespace Backgammon.Rules
{
    /// <summary>
    /// Bot decision contract. The real backgammon AI is plugged in later through an
    /// adapter that implements this interface; nothing else in the solution changes.
    /// </summary>
    /// <remarks>
    /// Implementations may be slow. The server always calls this off the match
    /// processing channel (on the thread pool, with a cancellation token) and feeds
    /// the result back into the channel as an ordinary turn submission.
    /// </remarks>
    public interface IBotBrain
    {
        /// <summary>Stable identifier, e.g. <c>placeholder-random</c>.</summary>
        string Name { get; }

        /// <summary>
        /// Chooses a complete turn (all sub-moves for <paramref name="dice"/>) for
        /// <paramref name="player"/>. Must return a turn that
        /// <see cref="IGameRules.ApplyTurn"/> accepts, or an empty array to pass.
        /// </summary>
        Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            CancellationToken cancellationToken);
    }
}
