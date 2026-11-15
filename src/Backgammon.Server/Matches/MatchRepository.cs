using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Matches
{
    /// <summary>
    /// Persistence boundary for matches. The match actor calls this at the end of every
    /// turn; failures are logged and swallowed so a database hiccup can never stall a
    /// live match.
    /// </summary>
    public sealed class MatchRepository
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
        };

        private readonly IDbContextFactory<BackgammonDbContext> _contextFactory;
        private readonly MatchmakingOptions _matchmaking;
        private readonly ILogger<MatchRepository> _log;

        public MatchRepository(
            IDbContextFactory<BackgammonDbContext> contextFactory,
            IOptions<MatchmakingOptions> matchmaking,
            ILogger<MatchRepository> log)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _matchmaking = (matchmaking ?? throw new ArgumentNullException(nameof(matchmaking))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public static string SerializeState(MatchStateDto state)
        {
            return JsonSerializer.Serialize(state, JsonOptions);
        }

        public static MatchStateDto? DeserializeState(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<MatchStateDto>(json, JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public async Task SaveMatchAsync(MatchEntity entity, CancellationToken cancellationToken)
        {
            if (entity is null)
            {
                throw new ArgumentNullException(nameof(entity));
            }

            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                await UpsertAsync(db, entity, cancellationToken).ConfigureAwait(false);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Failed to persist match {MatchId}.", entity.Id);
            }
        }

        /// <summary>
        /// Persists the match row and the moves of one turn in a single transaction. The
        /// match actor calls this on the hot path, so it must stay one round-trip.
        /// </summary>
        public async Task SaveTurnAsync(
            MatchEntity entity,
            string playerId,
            long clientSeq,
            IReadOnlyList<MoveDto> moves,
            CancellationToken cancellationToken)
        {
            if (entity is null)
            {
                throw new ArgumentNullException(nameof(entity));
            }

            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                await UpsertAsync(db, entity, cancellationToken).ConfigureAwait(false);

                if (moves is not null)
                {
                    for (var i = 0; i < moves.Count; i++)
                    {
                        db.MatchMoves.Add(new MatchMoveEntity
                        {
                            MatchId = entity.Id,
                            StateVersion = entity.StateVersion,
                            PlayerId = playerId,
                            ClientSeq = clientSeq,
                            MoveIndex = i,
                            From = moves[i].From,
                            To = moves[i].To,
                            Die = moves[i].Die,
                            CreatedAtUtc = entity.UpdatedAtUtc,
                        });
                    }
                }

                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Failed to persist turn for match {MatchId}.", entity.Id);
            }
        }

        /// <summary>Persists the match row and the dice roll of one turn in a single transaction.</summary>
        public async Task SaveDiceAsync(
            MatchEntity entity,
            byte die1,
            byte die2,
            bool isDouble,
            CancellationToken cancellationToken)
        {
            if (entity is null)
            {
                throw new ArgumentNullException(nameof(entity));
            }

            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                await UpsertAsync(db, entity, cancellationToken).ConfigureAwait(false);

                db.MatchDiceRolls.Add(new MatchDiceRollEntity
                {
                    MatchId = entity.Id,
                    StateVersion = entity.StateVersion,
                    Die1 = die1,
                    Die2 = die2,
                    IsDouble = isDouble,
                    CreatedAtUtc = entity.UpdatedAtUtc,
                });

                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Failed to persist dice roll for match {MatchId}.", entity.Id);
            }
        }

        private static async Task UpsertAsync(BackgammonDbContext db, MatchEntity entity, CancellationToken cancellationToken)
        {
            var existing = await db.Matches.FindAsync(new object[] { entity.Id }, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                db.Matches.Add(entity);
            }
            else
            {
                db.Entry(existing).CurrentValues.SetValues(entity);
            }
        }

        public async Task<IReadOnlyList<MatchEntity>> LoadUnfinishedAsync(CancellationToken cancellationToken)
        {
            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var rows = await db.Matches
                    .AsNoTracking()
                    .Where(m => m.Phase == MatchPhase.Playing || m.Phase == MatchPhase.WaitingForOpponent)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                // SQLite cannot ORDER BY a DateTimeOffset column, so the sort happens in memory.
                return rows.OrderBy(m => m.CreatedAtUtc).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Failed to load unfinished matches.");
                return Array.Empty<MatchEntity>();
            }
        }

        /// <summary>
        /// Applies Elo to both seats and records the history rows. Idempotent: a match
        /// whose <see cref="MatchEntity.RatingApplied"/> flag is already set is skipped.
        /// </summary>
        public async Task ApplyRatingsAsync(
            string matchId,
            string whitePlayerId,
            string blackPlayerId,
            bool whiteIsBot,
            bool blackIsBot,
            CheckerColor winner,
            bool rateBotMatches,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            if (winner == CheckerColor.None)
            {
                return;
            }

            if ((whiteIsBot || blackIsBot) && !rateBotMatches)
            {
                return;
            }

            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var match = await db.Matches.FindAsync(new object[] { matchId }, cancellationToken).ConfigureAwait(false);
                if (match is null || match.RatingApplied)
                {
                    return;
                }

                var white = await db.Players.FindAsync(new object[] { whitePlayerId }, cancellationToken).ConfigureAwait(false);
                var black = await db.Players.FindAsync(new object[] { blackPlayerId }, cancellationToken).ConfigureAwait(false);
                if (white is null || black is null)
                {
                    return;
                }

                var whiteBefore = white.Rating;
                var blackBefore = black.Rating;

                var whiteScore = winner == CheckerColor.White ? 1.0 : 0.0;
                var expectedWhite = 1.0 / (1.0 + Math.Pow(10.0, (blackBefore - whiteBefore) / 400.0));
                var k = _matchmaking.EloKFactor;

                var whiteDelta = (int)Math.Round(k * (whiteScore - expectedWhite), MidpointRounding.AwayFromZero);
                if (whiteDelta == 0)
                {
                    whiteDelta = whiteScore > 0.5 ? 1 : -1;
                }

                white.Rating = Math.Max(0, whiteBefore + whiteDelta);
                black.Rating = Math.Max(0, blackBefore - whiteDelta);

                db.RatingHistory.Add(new RatingHistoryEntity
                {
                    PlayerId = white.Id,
                    MatchId = matchId,
                    RatingBefore = whiteBefore,
                    RatingAfter = white.Rating,
                    CreatedAtUtc = now,
                });

                db.RatingHistory.Add(new RatingHistoryEntity
                {
                    PlayerId = black.Id,
                    MatchId = matchId,
                    RatingBefore = blackBefore,
                    RatingAfter = black.Rating,
                    CreatedAtUtc = now,
                });

                match.RatingApplied = true;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Failed to apply ratings for match {MatchId}.", matchId);
            }
        }
    }
}
