using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Auth;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Matchmaking
{
    /// <summary>
    /// Rating-based matchmaking queue with a widening rating window and a bot fallback.
    /// </summary>
    /// <remarks>
    /// The queue is a plain in-memory structure guarded by a single lock; pairing runs on
    /// one background loop. Match creation itself is awaited outside the lock so a slow
    /// database write cannot stall other players' pairing.
    /// </remarks>
    public sealed class MatchmakingService : BackgroundService
    {
        private readonly MatchmakingOptions _options;
        private readonly MatchOptions _matchOptions;
        private readonly MatchSessionRegistry _matches;
        private readonly IMatchNotifier _notifier;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IClock _clock;
        private readonly ILogger<MatchmakingService> _log;

        private readonly object _gate = new object();
        private readonly Dictionary<string, Ticket> _byPlayer = new Dictionary<string, Ticket>(StringComparer.Ordinal);
        private readonly Dictionary<string, Ticket> _byTicket = new Dictionary<string, Ticket>(StringComparer.Ordinal);

        public MatchmakingService(
            IOptions<MatchmakingOptions> options,
            IOptions<MatchOptions> matchOptions,
            MatchSessionRegistry matches,
            IMatchNotifier notifier,
            IServiceScopeFactory scopeFactory,
            IClock clock,
            ILogger<MatchmakingService> log)
        {
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _matchOptions = (matchOptions ?? throw new ArgumentNullException(nameof(matchOptions))).Value;
            _matches = matches ?? throw new ArgumentNullException(nameof(matches));
            _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public MatchmakingTicketDto Enqueue(PlayerDto player)
        {
            return Enqueue(player, null);
        }

        /// <summary>Queues the player with the preferences they chose before pressing play.</summary>
        public MatchmakingTicketDto Enqueue(PlayerDto player, MatchPreferencesDto? preferences)
        {
            if (player is null)
            {
                throw new ArgumentNullException(nameof(player));
            }

            if (!_options.Enabled)
            {
                throw new GameException(ErrorCode.MatchmakingDisabled, "Matchmaking is disabled on this server.");
            }

            if (player.IsBot)
            {
                throw new GameException(ErrorCode.InvalidRequest, "Bot accounts cannot queue.");
            }

            var active = _matches.GetForPlayer(player.PlayerId);
            if (active is not null && active.Phase == MatchPhase.Playing)
            {
                throw new GameException(ErrorCode.AlreadyInMatch, "You are already in a match.");
            }

            var normalized = Normalize(preferences);

            lock (_gate)
            {
                if (_byPlayer.TryGetValue(player.PlayerId, out var existing))
                {
                    return ToDto(existing);
                }

                var ticket = new Ticket
                {
                    TicketId = "t_" + Guid.NewGuid().ToString("N"),
                    Player = player,
                    Preferences = normalized,
                    EnqueuedAt = _clock.UtcNow,
                };

                _byPlayer[player.PlayerId] = ticket;
                _byTicket[ticket.TicketId] = ticket;
                _log.LogInformation(
                    "Player {PlayerId} ({Rating}) queued as {TicketId} (mode={Mode} points={Points} games={Games}).",
                    player.PlayerId,
                    player.Rating,
                    ticket.TicketId,
                    normalized.Mode,
                    normalized.TargetPoints,
                    normalized.GameCount);
                return ToDto(ticket);
            }
        }

        public MatchmakingTicketDto Cancel(string playerId, string? ticketId)
        {
            lock (_gate)
            {
                if (!_byPlayer.TryGetValue(playerId, out var ticket))
                {
                    throw new GameException(ErrorCode.NotQueued, "You are not in the matchmaking queue.");
                }

                if (!string.IsNullOrEmpty(ticketId) && !string.Equals(ticketId, ticket.TicketId, StringComparison.Ordinal))
                {
                    throw new GameException(ErrorCode.NotQueued, "Ticket does not belong to you.");
                }

                RemoveLocked(ticket);
                _log.LogInformation("Player {PlayerId} left the queue.", playerId);

                var dto = ToDto(ticket);
                dto.Status = MatchmakingStatus.Cancelled;
                return dto;
            }
        }

        public MatchmakingTicketDto? GetStatus(string playerId)
        {
            lock (_gate)
            {
                return _byPlayer.TryGetValue(playerId, out var ticket) ? ToDto(ticket) : null;
            }
        }

        /// <summary>Drops a player from the queue, e.g. when their connection is lost.</summary>
        public void Forget(string playerId)
        {
            lock (_gate)
            {
                if (_byPlayer.TryGetValue(playerId, out var ticket))
                {
                    RemoveLocked(ticket);
                }
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _log.LogInformation("Matchmaking is disabled; the pairing loop will not run.");
                return;
            }

            var interval = TimeSpan.FromMilliseconds(_options.TickIntervalMs);
            using var timer = new PeriodicTimer(interval);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Matchmaking tick failed.");
                }
            }
        }

        private async Task TickAsync(CancellationToken cancellationToken)
        {
            List<(Ticket First, Ticket Second)> humanPairs = new List<(Ticket, Ticket)>();
            List<Ticket> botFallbacks = new List<Ticket>();

            lock (_gate)
            {
                var now = _clock.UtcNow;
                var waiting = _byPlayer.Values.OrderBy(t => t.EnqueuedAt).ToList();
                var taken = new HashSet<string>(StringComparer.Ordinal);

                for (var i = 0; i < waiting.Count; i++)
                {
                    var first = waiting[i];
                    if (taken.Contains(first.Player.PlayerId))
                    {
                        continue;
                    }

                    var waited = now - first.EnqueuedAt;
                    var window = WindowFor(waited);

                    Ticket? best = null;
                    var bestDelta = int.MaxValue;
                    for (var j = i + 1; j < waiting.Count; j++)
                    {
                        var second = waiting[j];
                        if (taken.Contains(second.Player.PlayerId))
                        {
                            continue;
                        }

                        var delta = Math.Abs(second.Player.Rating - first.Player.Rating);
                        if (delta <= window && delta < bestDelta && SameMatchRules(first.Preferences, second.Preferences))
                        {
                            best = second;
                            bestDelta = delta;
                        }
                    }

                    if (best is not null)
                    {
                        taken.Add(first.Player.PlayerId);
                        taken.Add(best.Player.PlayerId);
                        humanPairs.Add((first, best));
                        continue;
                    }

                    if (waited.TotalSeconds >= _options.BotFallbackSeconds)
                    {
                        taken.Add(first.Player.PlayerId);
                        botFallbacks.Add(first);
                    }
                }
            }

            foreach (var (first, second) in humanPairs)
            {
                await PairHumansAsync(first, second, cancellationToken).ConfigureAwait(false);
            }

            foreach (var ticket in botFallbacks)
            {
                await PairWithBotAsync(ticket, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task PairHumansAsync(Ticket first, Ticket second, CancellationToken cancellationToken)
        {
            try
            {
                var session = await _matches.CreateMatchAsync(first.Player, second.Player, first.Preferences, cancellationToken).ConfigureAwait(false);

                lock (_gate)
                {
                    RemoveLocked(first);
                    RemoveLocked(second);
                }

                NotifyMatched(first, session.MatchId, second.Player, MatchmakingStatus.Matched);
                NotifyMatched(second, session.MatchId, first.Player, MatchmakingStatus.Matched);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to pair {FirstId} with {SecondId}.", first.Player.PlayerId, second.Player.PlayerId);
            }
        }

        private async Task PairWithBotAsync(Ticket ticket, CancellationToken cancellationToken)
        {
            try
            {
                PlayerDto botPlayer;
                using (var scope = _scopeFactory.CreateScope())
                {
                    var players = scope.ServiceProvider.GetRequiredService<PlayerService>();
                    var botEntity = await players.GetOrCreateBotAsync("placeholder", cancellationToken).ConfigureAwait(false);
                    botPlayer = PlayerService.ToDto(botEntity);
                }

                var session = await _matches.CreateMatchAsync(ticket.Player, botPlayer, ticket.Preferences, cancellationToken).ConfigureAwait(false);

                lock (_gate)
                {
                    RemoveLocked(ticket);
                }

                NotifyMatched(ticket, session.MatchId, botPlayer, MatchmakingStatus.MatchedWithBot);
                _log.LogInformation("Player {PlayerId} fell back to a bot match {MatchId}.", ticket.Player.PlayerId, session.MatchId);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to create a bot match for {PlayerId}.", ticket.Player.PlayerId);
            }
        }

        private void NotifyMatched(Ticket ticket, string matchId, PlayerDto opponent, MatchmakingStatus status)
        {
            var dto = ToDto(ticket);
            dto.Status = status;
            dto.MatchId = matchId;
            dto.Opponent = opponent;
            _notifier.MatchmakingUpdate(ticket.Player.PlayerId, dto);
        }

        private int WindowFor(TimeSpan waited)
        {
            var grown = _options.InitialRatingWindow + (int)(waited.TotalSeconds * _options.RatingWindowGrowthPerSecond);
            return Math.Min(grown, _options.MaxRatingWindow);
        }

        private void RemoveLocked(Ticket ticket)
        {
            _byPlayer.Remove(ticket.Player.PlayerId);
            _byTicket.Remove(ticket.TicketId);
        }

        private MatchmakingTicketDto ToDto(Ticket ticket)
        {
            var waited = _clock.UtcNow - ticket.EnqueuedAt;
            return new MatchmakingTicketDto
            {
                TicketId = ticket.TicketId,
                Status = MatchmakingStatus.Searching,
                WaitedMs = (long)waited.TotalMilliseconds,
                RatingWindow = WindowFor(waited),
                Preferences = Copy(ticket.Preferences),
            };
        }

        /// <summary>Copies and clamps the requested preferences so the ticket owns a stable value.</summary>
        private MatchPreferencesDto Normalize(MatchPreferencesDto? preferences)
        {
            var source = preferences ?? new MatchPreferencesDto();
            return new MatchPreferencesDto
            {
                Mode = source.Mode,
                TargetPoints = source.TargetPoints < 1 ? 1 : source.TargetPoints > _matchOptions.MaxTargetPoints ? _matchOptions.MaxTargetPoints : source.TargetPoints,
                GameCount = source.GameCount < 1 ? 1 : source.GameCount > _matchOptions.MaxGameCount ? _matchOptions.MaxGameCount : source.GameCount,
                AutoRoll = source.AutoRoll,
                AutoPlayForcedMoves = source.AutoPlayForcedMoves,
            };
        }

        private static MatchPreferencesDto Copy(MatchPreferencesDto preferences)
        {
            return new MatchPreferencesDto
            {
                Mode = preferences.Mode,
                TargetPoints = preferences.TargetPoints,
                GameCount = preferences.GameCount,
                AutoRoll = preferences.AutoRoll,
                AutoPlayForcedMoves = preferences.AutoPlayForcedMoves,
            };
        }

        /// <summary>
        /// Two players may only be paired when they agreed on the match length. Automation
        /// flags are each player's own preference, so they are not compared.
        /// </summary>
        private static bool SameMatchRules(MatchPreferencesDto first, MatchPreferencesDto second)
        {
            if (first.Mode != second.Mode)
            {
                return false;
            }

            return first.Mode == MatchLengthMode.GameCount
                ? first.GameCount == second.GameCount
                : first.TargetPoints == second.TargetPoints;
        }

        private sealed class Ticket
        {
            public string TicketId { get; set; } = string.Empty;

            public PlayerDto Player { get; set; } = new PlayerDto();

            public MatchPreferencesDto Preferences { get; set; } = new MatchPreferencesDto();

            public DateTimeOffset EnqueuedAt { get; set; }
        }
    }
}
