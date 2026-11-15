using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Leaderboard
{
    /// <summary>
    /// Owns the ranked season lifecycle: creating the first season, closing an expired one
    /// and opening the next.
    /// </summary>
    /// <remarks>
    /// A season reset is a soft reset: <c>newRating = (oldRating + 1200) / 2</c>. A hard
    /// reset would throw away every player's history and make the first week of a season
    /// meaningless; a soft reset keeps relative strength while compressing the spread.
    /// </remarks>
    public sealed class SeasonService
    {
        private const int ResetAnchorRating = 1200;

        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly LeaderboardOptions _options;
        private readonly ILogger<SeasonService> _log;

        public SeasonService(
            IDbContextFactory<BackgammonDbContext> factory,
            IOptions<LeaderboardOptions> options,
            ILogger<SeasonService> log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <summary>Returns the active season, creating or rolling one over when needed.</summary>
        public async Task<SeasonEntity?> EnsureActiveSeasonAsync(CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var active = await db.Seasons
                .FirstOrDefaultAsync(s => s.IsActive, ct)
                .ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow;

            if (active is not null && active.EndsAtUtc > now)
            {
                return active;
            }

            if (active is not null)
            {
                await CloseSeasonAsync(db, active, now, ct).ConfigureAwait(false);
            }

            var season = new SeasonEntity
            {
                Id = "s_" + Guid.NewGuid().ToString("N"),
                Name = "Season " + now.ToString("yyyy-MM"),
                StartsAtUtc = now,
                EndsAtUtc = now.AddDays(_options.SeasonLengthDays),
                IsActive = true,
            };

            db.Seasons.Add(season);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _log.LogInformation("Opened season {SeasonId} ({Name}) until {EndsAt}.", season.Id, season.Name, season.EndsAtUtc);
            return season;
        }

        public async Task<SeasonInfoDto?> GetActiveSeasonAsync(CancellationToken ct)
        {
            var season = await EnsureActiveSeasonAsync(ct).ConfigureAwait(false);
            return season is null ? null : ToDto(season);
        }

        public static SeasonInfoDto ToDto(SeasonEntity season)
        {
            return new SeasonInfoDto
            {
                SeasonId = season.Id,
                Name = season.Name,
                StartsAtUnixMs = season.StartsAtUtc.ToUnixTimeMilliseconds(),
                EndsAtUnixMs = season.EndsAtUtc.ToUnixTimeMilliseconds(),
                IsActive = season.IsActive,
            };
        }

        private async Task CloseSeasonAsync(BackgammonDbContext db, SeasonEntity season, DateTimeOffset now, CancellationToken ct)
        {
            season.IsActive = false;

            var stats = await db.PlayerSeasonStats
                .Where(s => s.SeasonId == season.Id)
                .OrderByDescending(s => s.Rating)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            for (var i = 0; i < stats.Count; i++)
            {
                stats[i].FinalRank = i + 1;
            }

            var players = await db.Players
                .Where(p => !p.IsBot)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var player in players)
            {
                player.Rating = (player.Rating + ResetAnchorRating) / 2;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _log.LogInformation(
                "Closed season {SeasonId} with {Count} ranked players; ratings soft-reset.",
                season.Id,
                stats.Count);
        }
    }
}
