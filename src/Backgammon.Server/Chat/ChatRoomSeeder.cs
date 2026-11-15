using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// Seeds the configured public rooms into the database at startup.
    /// </summary>
    /// <remarks>
    /// Rooms are configuration, not user data: a room that disappears from
    /// <c>Chat:Rooms</c> is disabled rather than deleted, so its history stays readable for
    /// the retention window.
    /// </remarks>
    public sealed class ChatRoomSeeder : IHostedService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ChatOptions _options;
        private readonly ILogger<ChatRoomSeeder> _log;

        public ChatRoomSeeder(
            IServiceScopeFactory scopeFactory,
            IOptions<ChatOptions> options,
            ILogger<ChatRoomSeeder> log)
        {
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BackgammonDbContext>>();

            await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var configured = _options.Rooms ?? Array.Empty<ChatRoomOptions>();
            var configuredIds = configured.Select(r => r.Id).ToList();

            var existing = await db.ChatRooms.ToListAsync(cancellationToken).ConfigureAwait(false);

            foreach (var room in configured)
            {
                var row = existing.FirstOrDefault(r => string.Equals(r.Id, room.Id, StringComparison.Ordinal));
                if (row is null)
                {
                    db.ChatRooms.Add(new ChatRoomEntity
                    {
                        Id = room.Id,
                        DisplayName = room.DisplayName,
                        Language = room.Language,
                        IsEnabled = true,
                        MaxMembers = room.MaxMembers,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    });

                    continue;
                }

                row.DisplayName = room.DisplayName;
                row.Language = room.Language;
                row.MaxMembers = room.MaxMembers;
                row.IsEnabled = true;
            }

            foreach (var row in existing.Where(r => !configuredIds.Contains(r.Id, StringComparer.Ordinal)))
            {
                row.IsEnabled = false;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _log.LogInformation("Seeded {Count} chat room(s).", configured.Length);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
