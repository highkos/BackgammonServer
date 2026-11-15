using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Leaderboard
{
    /// <summary>
    /// Regenerates the materialised leaderboard on a timer (ADR-032).
    /// </summary>
    /// <remarks>
    /// Ranking every player on every request would put an <c>ORDER BY Rating</c> over the
    /// whole player table in the path of a mobile client. Instead the top page is
    /// materialised every <see cref="LeaderboardOptions.SnapshotIntervalSeconds"/> and reads
    /// are a plain indexed range scan.
    /// </remarks>
    public sealed class LeaderboardSnapshotService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly LeaderboardOptions _options;
        private readonly ILogger<LeaderboardSnapshotService> _log;

        public LeaderboardSnapshotService(
            IServiceScopeFactory scopeFactory,
            IOptions<LeaderboardOptions> options,
            ILogger<LeaderboardSnapshotService> log)
        {
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Let the host finish starting before the first pass.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.SnapshotIntervalSeconds));

            do
            {
                try
                {
                    await RegenerateAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Leaderboard snapshot regeneration failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }

        public async Task RegenerateAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BackgammonDbContext>>();
            var seasons = scope.ServiceProvider.GetRequiredService<SeasonService>();

            await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow;
            var season = await seasons.EnsureActiveSeasonAsync(ct).ConfigureAwait(false);

            await ReplaceScopeAsync(db, LeaderboardScope.Global, null, now, ct).ConfigureAwait(false);

            if (season is not null)
            {
                await ReplaceScopeAsync(db, LeaderboardScope.Season, season.Id, now, ct).ConfigureAwait(false);
            }
        }

        private async Task ReplaceScopeAsync(
            BackgammonDbContext db,
            LeaderboardScope scope,
            string? seasonId,
            DateTimeOffset now,
            CancellationToken ct)
        {
            var existing = await db.LeaderboardSnapshots
                .Where(s => s.Scope == scope && s.SeasonId == seasonId)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (existing.Count > 0)
            {
                db.LeaderboardSnapshots.RemoveRange(existing);
            }

            var rows = scope == LeaderboardScope.Season && seasonId is not null
                ? await BuildSeasonRowsAsync(db, seasonId, ct).ConfigureAwait(false)
                : await BuildGlobalRowsAsync(db, ct).ConfigureAwait(false);

            var rank = 1;
            foreach (var row in rows)
            {
                db.LeaderboardSnapshots.Add(new LeaderboardSnapshotEntity
                {
                    Scope = scope,
                    SeasonId = seasonId,
                    Rank = rank++,
                    PlayerId = row.PlayerId,
                    DisplayName = row.DisplayName,
                    Rating = row.Rating,
                    GamesPlayed = row.GamesPlayed,
                    GeneratedAtUtc = now,
                });
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        private async Task<Row[]> BuildGlobalRowsAsync(BackgammonDbContext db, CancellationToken ct)
        {
            var players = await db.Players
                .AsNoTracking()
                .Where(p => !p.IsBot)
                .OrderByDescending(p => p.Rating)
                .ThenBy(p => p.Id)
                .Take(_options.TopCount)
                .Select(p => new { p.Id, p.DisplayName, p.Rating })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var ids = players.Select(p => p.Id).ToList();
            var games = await db.Matches
                .AsNoTracking()
                .Where(m => m.FinishedAtUtc != null
                    && (ids.Contains(m.WhitePlayerId) || ids.Contains(m.BlackPlayerId)))
                .Select(m => new { m.WhitePlayerId, m.BlackPlayerId })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var counts = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var match in games)
            {
                counts.TryGetValue(match.WhitePlayerId, out var white);
                counts[match.WhitePlayerId] = white + 1;
                counts.TryGetValue(match.BlackPlayerId, out var black);
                counts[match.BlackPlayerId] = black + 1;
            }

            return players
                .Select(p => new Row(p.Id, p.DisplayName, p.Rating, counts.TryGetValue(p.Id, out var c) ? c : 0))
                .ToArray();
        }

        private async Task<Row[]> BuildSeasonRowsAsync(BackgammonDbContext db, string seasonId, CancellationToken ct)
        {
            var stats = await db.PlayerSeasonStats
                .AsNoTracking()
                .Where(s => s.SeasonId == seasonId)
                .OrderByDescending(s => s.Rating)
                .ThenBy(s => s.PlayerId)
                .Take(_options.TopCount)
                .Select(s => new { s.PlayerId, s.Rating, s.GamesPlayed })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var ids = stats.Select(s => s.PlayerId).ToList();
            var names = await db.Players
                .AsNoTracking()
                .Where(p => ids.Contains(p.Id) && !p.IsBot)
                .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct)
                .ConfigureAwait(false);

            return stats
                .Where(s => names.ContainsKey(s.PlayerId))
                .Select(s => new Row(s.PlayerId, names[s.PlayerId], s.Rating, s.GamesPlayed))
                .ToArray();
        }

        private readonly struct Row
        {
            public Row(string playerId, string displayName, int rating, int gamesPlayed)
            {
                PlayerId = playerId;
                DisplayName = displayName;
                Rating = rating;
                GamesPlayed = gamesPlayed;
            }

            public string PlayerId { get; }

            public string DisplayName { get; }

            public int Rating { get; }

            public int GamesPlayed { get; }
        }
    }
}
