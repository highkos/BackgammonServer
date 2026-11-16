using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Matches
{
    /// <summary>
    /// Owns every live <see cref="MatchSession"/> and the player-to-match index.
    /// </summary>
    /// <remarks>
    /// The index is keyed by player id, not by connection id. That is the whole point of
    /// the session-recovery design: a match survives a dropped connection, and a
    /// reconnecting client finds its match again through <see cref="GetActiveMatchAsync"/>.
    /// </remarks>
    public sealed class MatchSessionRegistry : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<string, MatchSession> _sessions =
            new ConcurrentDictionary<string, MatchSession>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, string> _playerToMatch =
            new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        private readonly IGameRules _rules;
        private readonly IBotBrain _bot;
        private readonly IMatchNotifier _notifier;
        private readonly MatchRepository _repository;
        private readonly IClock _clock;
        private readonly IDiceRoller _dice;
        private readonly MatchOptions _options;
        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger<MatchSessionRegistry> _log;

        public MatchSessionRegistry(
            IGameRules rules,
            IBotBrain bot,
            IMatchNotifier notifier,
            MatchRepository repository,
            IClock clock,
            IDiceRoller dice,
            IOptions<MatchOptions> options,
            ILoggerFactory loggerFactory,
            ILogger<MatchSessionRegistry> log)
        {
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
            _bot = bot ?? throw new ArgumentNullException(nameof(bot));
            _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _dice = dice ?? throw new ArgumentNullException(nameof(dice));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public int ActiveMatchCount => _sessions.Values.Count(IsLive);

        /// <summary>Snapshot of the live sessions, for read-only consumers such as the spectator list.</summary>
        public IReadOnlyCollection<MatchSession> ActiveSessions => _sessions.Values.Where(IsLive).ToList();

        private static bool IsLive(MatchSession session)
        {
            var phase = session.Phase;
            return phase != MatchPhase.Finished && phase != MatchPhase.Aborted;
        }

        /// <summary>Creates a fresh match, starts it and rolls the opening dice.</summary>
        public async Task<MatchSession> CreateMatchAsync(PlayerDto white, PlayerDto black, CancellationToken cancellationToken)
        {
            if (white is null)
            {
                throw new ArgumentNullException(nameof(white));
            }

            if (black is null)
            {
                throw new ArgumentNullException(nameof(black));
            }

            if (string.Equals(white.PlayerId, black.PlayerId, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.InvalidRequest, "A player cannot play against themselves.");
            }

            var matchId = "m_" + Guid.NewGuid().ToString("N");
            var state = new MatchStateDto
            {
                MatchId = matchId,
                StateVersion = 0,
                Phase = MatchPhase.Playing,
                Board = _rules.CreateInitialBoard(),
                Turn = CheckerColor.White,
                Dice = null,
                Score = new[] { 0, 0 },
                TargetPoints = _options.TargetPoints,
                Winner = CheckerColor.None,
                EndReason = MatchEndReason.None,
                TurnDeadlineUnixMs = 0,
                TimeRemainingMs = new[] { _options.TotalTimeSeconds * 1000L, _options.TotalTimeSeconds * 1000L },
                LastClientSeqWhite = 0,
                LastClientSeqBlack = 0,
                IsPaused = false,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
            };

            var session = BuildSession(state, white, black);
            Register(session);
            session.Start();
            await session.BeginAsync().ConfigureAwait(false);

            _log.LogInformation(
                "Match {MatchId} created: white={WhiteId} black={BlackId} bot={IsBotMatch}",
                matchId,
                white.PlayerId,
                black.PlayerId,
                white.IsBot || black.IsBot);

            return session;
        }

        /// <summary>Rebuilds live sessions for matches that were still running at shutdown.</summary>
        public async Task RestoreAsync(CancellationToken cancellationToken)
        {
            var unfinished = await _repository.LoadUnfinishedAsync(cancellationToken).ConfigureAwait(false);
            if (unfinished.Count == 0)
            {
                return;
            }

            if (_options.RestartPolicy == RestartPolicy.Abort)
            {
                foreach (var entity in unfinished)
                {
                    entity.Phase = MatchPhase.Aborted;
                    entity.EndReason = MatchEndReason.ServerAborted;
                    entity.UpdatedAtUtc = _clock.UtcNow;
                    await _repository.SaveMatchAsync(entity, cancellationToken).ConfigureAwait(false);
                }

                _log.LogWarning("Restart policy is Abort: {Count} unfinished match(es) were aborted.", unfinished.Count);
                return;
            }

            foreach (var entity in unfinished)
            {
                var state = MatchRepository.DeserializeState(entity.StateJson);
                if (state is null)
                {
                    _log.LogWarning("Match {MatchId} has an unreadable state blob; aborting it.", entity.Id);
                    entity.Phase = MatchPhase.Aborted;
                    entity.EndReason = MatchEndReason.ServerAborted;
                    await _repository.SaveMatchAsync(entity, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var white = new PlayerDto
                {
                    PlayerId = entity.WhitePlayerId,
                    DisplayName = entity.WhitePlayerId,
                    IsBot = entity.WhiteIsBot,
                };

                var black = new PlayerDto
                {
                    PlayerId = entity.BlackPlayerId,
                    DisplayName = entity.BlackPlayerId,
                    IsBot = entity.BlackIsBot,
                };

                var session = BuildSession(state, white, black);
                Register(session);
                session.Start();
                await session.MarkRestoredAsync().ConfigureAwait(false);
            }

            _log.LogInformation("Restored {Count} unfinished match(es) after restart.", unfinished.Count);
        }

        public MatchSession? Get(string matchId)
        {
            if (string.IsNullOrEmpty(matchId))
            {
                return null;
            }

            return _sessions.TryGetValue(matchId, out var session) ? session : null;
        }

        public MatchSession GetRequired(string matchId)
        {
            return Get(matchId) ?? throw new GameException(ErrorCode.MatchNotFound, "Match not found.");
        }

        public MatchSession? GetForPlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return null;
            }

            return _playerToMatch.TryGetValue(playerId, out var matchId) ? Get(matchId) : null;
        }

        public Task<ActiveMatchDto> GetActiveMatchAsync(string playerId, CancellationToken cancellationToken)
        {
            var session = GetForPlayer(playerId);
            if (session is null || session.Phase == MatchPhase.Finished || session.Phase == MatchPhase.Aborted)
            {
                return Task.FromResult(new ActiveMatchDto
                {
                    HasActiveMatch = false,
                    ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
                });
            }

            return Task.FromResult(new ActiveMatchDto
            {
                HasActiveMatch = true,
                MatchId = session.MatchId,
                StateVersion = session.StateVersion,
                Phase = session.Phase,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
            });
        }

        public async Task RemoveAsync(string matchId)
        {
            if (string.IsNullOrEmpty(matchId))
            {
                return;
            }

            if (!_sessions.TryRemove(matchId, out var session))
            {
                return;
            }

            foreach (var pair in _playerToMatch.Where(p => string.Equals(p.Value, matchId, StringComparison.Ordinal)).ToList())
            {
                _playerToMatch.TryRemove(pair.Key, out _);
            }

            await session.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>Graceful shutdown: persist and stop every live match.</summary>
        public async Task ShutdownAsync()
        {
            var sessions = _sessions.Values.ToList();
            _log.LogInformation("Shutting down {Count} live match(es).", sessions.Count);

            foreach (var session in sessions)
            {
                try
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Failed to stop match {MatchId} cleanly.", session.MatchId);
                }
            }

            _sessions.Clear();
            _playerToMatch.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            await ShutdownAsync().ConfigureAwait(false);
        }

        private MatchSession BuildSession(MatchStateDto state, PlayerDto white, PlayerDto black)
        {
            return new MatchSession(
                state,
                white,
                black,
                _rules,
                _bot,
                _notifier,
                _repository,
                _clock,
                _dice,
                Options.Create(_options),
                _loggerFactory.CreateLogger("Backgammon.Server.Matches.MatchSession"));
        }

        private void Register(MatchSession session)
        {
            _sessions[session.MatchId] = session;
            _playerToMatch[session.White.PlayerId] = session.MatchId;
            _playerToMatch[session.Black.PlayerId] = session.MatchId;

            // A finished match must not stay in the registry: it would leak memory and
            // inflate the active-match health metric. Eviction runs off the actor loop
            // because DisposeAsync awaits that loop.
            _ = EvictWhenFinishedAsync(session);
        }

        private async Task EvictWhenFinishedAsync(MatchSession session)
        {
            try
            {
                await session.Finished.ConfigureAwait(false);

                // Keep the finished session around briefly so a client that was disconnected
                // when the match ended can still rejoin and read the final state.
                if (_options.FinishedRetentionSeconds > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(_options.FinishedRetentionSeconds))
                        .ConfigureAwait(false);
                }

                await RemoveAsync(session.MatchId).ConfigureAwait(false);
                _log.LogInformation("Evicted finished match {MatchId}.", session.MatchId);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to evict finished match {MatchId}.", session.MatchId);
            }
        }
    }
}
