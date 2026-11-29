using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;

namespace Backgammon.Rules
{
    /// <summary>
    /// Optional extension of <see cref="IBotBrain"/> for brains that need the match context
    /// (match length, score) to evaluate a position.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists:</b> the offline client evaluates positions with a match-aware
    /// evaluator, so the same board is worth different amounts at 0-0 and at 4-4 in a
    /// 5-point match. A brain that only sees the board would play a different move than the
    /// offline AI. The server therefore hands the match context to brains that ask for it.
    /// </para>
    /// <para>
    /// The interface is additive: <see cref="IBotBrain"/> is unchanged, so existing brains
    /// (and the Unity client) keep working. The server checks for this interface and falls
    /// back to <see cref="IBotBrain.ChooseTurnAsync"/> when it is not implemented.
    /// </para>
    /// </remarks>
    public interface IMatchAwareBotBrain : IBotBrain
    {
        /// <summary>
        /// Chooses a complete turn for <paramref name="player"/> using the match context in
        /// <paramref name="match"/>.
        /// </summary>
        /// <param name="board">The position to move from. Never mutated.</param>
        /// <param name="player">The side to move.</param>
        /// <param name="dice">Remaining dice for this turn.</param>
        /// <param name="rules">The active rule set.</param>
        /// <param name="match">Match context: <see cref="MatchStateDto.Score"/> and <see cref="MatchStateDto.TargetPoints"/>.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            MatchStateDto match,
            CancellationToken cancellationToken);
    }
}
