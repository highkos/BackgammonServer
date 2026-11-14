using System;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Server.Matches;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Backgammon.Server.Services
{
    /// <summary>
    /// Rebuilds live match sessions from the database on startup so that a restart does not
    /// silently drop running games. The behaviour is governed by <c>Match:RestartPolicy</c>.
    /// </summary>
    public sealed class MatchRestoreService : IHostedService
    {
        private readonly MatchSessionRegistry _registry;
        private readonly ILogger<MatchRestoreService> _log;

        public MatchRestoreService(MatchSessionRegistry registry, ILogger<MatchRestoreService> log)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _registry.RestoreAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Match restore failed; the server will start with no live matches.");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
