using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Rules.Social;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Leaderboard
{
    /// <summary>
    /// Read side of the leaderboard. Serves the materialised snapshot, never the live table.
    /// </summary>
    public sealed class LeaderboardService
    {
        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly SeasonService _seasons;
        private readonly LeaderboardOptions _options;

        public LeaderboardService(
            IDbContextFactory<BackgammonDbContext> factory,
            SeasonService seasons,
            IOptions<LeaderboardOptions> options)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _seasons = seasons ?? throw new ArgumentNullException(nameof(seasons));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        }

        public async Task<LeaderboardDto> GetLeaderboardAsync(
            string playerId,
            LeaderboardScope scope,
            int limit,
            CancellationToken ct)
        {
            var take = limit <= 0 ? _options.TopCount : Math.Min(limit, _options.TopCount);

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            string? seasonId = null;
            if (scope == LeaderboardScope.Season)
            {
                var season = await _seasons.EnsureActiveSeasonAsync(ct).ConfigureAwait(false);
                seasonId = season?.Id;
            }

            var rows = await db.LeaderboardSnapshots
                .AsNoTracking()
                .Where(s => s.Scope == scope && s.SeasonId == seasonId)
                .OrderBy(s => s.Rank)
                .Take(take)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var entries = rows.Select(ToDto).ToArray();

            var me = await db.LeaderboardSnapshots
                .AsNoTracking()
                .Where(s => s.Scope == scope && s.SeasonId == seasonId && s.PlayerId == playerId)
                .Select(s => new LeaderboardEntryDto
                {
                    Rank = s.Rank,
                    PlayerId = s.PlayerId,
                    DisplayName = s.DisplayName,
                    Rating = s.Rating,
                    GamesPlayed = s.GamesPlayed,
                })
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            if (me is not null)
            {
                me.LeagueTier = LeagueTier.FromRating(me.Rating);
            }

            return new LeaderboardDto
            {
                Scope = scope,
                SeasonId = seasonId,
                Entries = entries,
                Me = me,
                GeneratedAtUnixMs = rows.Count > 0
                    ? rows[0].GeneratedAtUtc.ToUnixTimeMilliseconds()
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
        }

        private static LeaderboardEntryDto ToDto(LeaderboardSnapshotEntity row)
        {
            return new LeaderboardEntryDto
            {
                Rank = row.Rank,
                PlayerId = row.PlayerId,
                DisplayName = row.DisplayName,
                Rating = row.Rating,
                GamesPlayed = row.GamesPlayed,
                LeagueTier = LeagueTier.FromRating(row.Rating),
            };
        }
    }
}
