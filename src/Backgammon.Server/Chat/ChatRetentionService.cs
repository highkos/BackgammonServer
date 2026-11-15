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

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Purges chat history past its retention window.
    /// </summary>
    /// <remarks>
    /// Retention is per channel kind because the volumes are wildly different: a public
    /// room produces orders of magnitude more rows than a private match, and keeping a
    /// week of room chatter is already generous. The window is part of the privacy
    /// inventory in <c>docs/PRIVACY.md</c>.
    /// </remarks>
    public sealed class ChatRetentionService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ChatRetentionOptions _options;
        private readonly ILogger<ChatRetentionService> _log;

        public ChatRetentionService(
            IServiceScopeFactory scopeFactory,
            IOptions<ChatOptions> options,
            ILogger<ChatRetentionService> log)
        {
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value.Retention;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(Interval);

            do
            {
                try
                {
                    await PurgeAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Chat retention purge failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }

        public async Task PurgeAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BackgammonDbContext>>();

            await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow;
            var removed = 0;

            removed += await PurgeKindAsync(db, ChatChannelKind.Match, now.AddDays(-_options.MatchDays), ct).ConfigureAwait(false);
            removed += await PurgeKindAsync(db, ChatChannelKind.Direct, now.AddDays(-_options.DirectDays), ct).ConfigureAwait(false);
            removed += await PurgeKindAsync(db, ChatChannelKind.Room, now.AddDays(-_options.RoomDays), ct).ConfigureAwait(false);

            if (removed > 0)
            {
                _log.LogInformation("Purged {Count} expired chat message(s).", removed);
            }
        }

        private static async Task<int> PurgeKindAsync(
            BackgammonDbContext db,
            ChatChannelKind kind,
            DateTimeOffset cutoff,
            CancellationToken ct)
        {
            var expired = await db.ChatMessages
                .Where(m => m.ChannelKind == kind && m.CreatedAtUtc < cutoff)
                .Select(m => m.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (expired.Count == 0)
            {
                return 0;
            }

            var deliveries = await db.MessageDeliveries
                .Where(d => expired.Contains(d.MessageId))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (deliveries.Count > 0)
            {
                db.MessageDeliveries.RemoveRange(deliveries);
            }

            var messages = await db.ChatMessages
                .Where(m => expired.Contains(m.Id))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            db.ChatMessages.RemoveRange(messages);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            return messages.Count;
        }
    }
}
