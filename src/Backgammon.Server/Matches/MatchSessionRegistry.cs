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
        private readonly ICubeAdvisor _cubeAdvisor;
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
            ICubeAdvisor cubeAdvisor,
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
            _cubeAdvisor = cubeAdvisor ?? new HeuristicCubeAdvisor();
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

        /// <summary>Creates a fresh match with the server defaults.</summary>
        public Task<MatchSession> CreateMatchAsync(PlayerDto white, PlayerDto black, CancellationToken cancellationToken)
        {
            return CreateMatchAsync(white, black, null, cancellationToken);
        }

        /// <summary>
        /// Creates a fresh match, applies the agreed preferences and rolls the opening dice.
        /// Every requested value is clamped to the server range.
        /// </summary>
        public async Task<MatchSession> CreateMatchAsync(
            PlayerDto white,
            PlayerDto black,
            MatchPreferencesDto? preferences,
            CancellationToken cancellationToken)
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

            var config = ResolveConfig(preferences);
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
                TargetPoints = config.TargetPoints,
                MatchMode = config.Mode,
                GameCount = config.GameCount,
                GamesToWin = config.GamesToWin,
                GamesWon = new[] { 0, 0 },
                AutoRoll = config.AutoRoll,
                AutoPlayForcedMoves = config.AutoPlayForcedMoves,
                CubeValue = 1,
                CubeOwner = CheckerColor.None,
                CubeOffer = null,
                IsCrawfordGame = false,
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
                "Match {MatchId} created: white={WhiteId} black={BlackId} bot={IsBotMatch} mode={Mode} points={Points} games={Games} autoRoll={AutoRoll} autoForced={AutoForced}",
                matchId,
                white.PlayerId,
                black.PlayerId,
                white.IsBot || black.IsBot,
                config.Mode,
                config.TargetPoints,
                config.GameCount,
                config.AutoRoll,
                config.AutoPlayForcedMoves);

            return session;
        }

        /// <summary>
        /// Normalises the client's preferences into a server range. A missing request falls
        /// back to the configured defaults; out-of-range values are clamped, never rejected,
        /// so an older or hostile client cannot break pairing.
        /// </summary>
        private ResolvedConfig ResolveConfig(MatchPreferencesDto? preferences)
        {
            var mode = preferences?.Mode ?? MatchLengthMode.Points;
            var autoRoll = preferences?.AutoRoll ?? true;
            var autoForced = preferences?.AutoPlayForcedMoves ?? false;

            var targetPoints = Clamp(preferences?.TargetPoints ?? _options.TargetPoints, 1, _options.MaxTargetPoints);
            var gameCount = Clamp(preferences?.GameCount ?? 3, 1, _options.MaxGameCount);

            // Best-of must have an odd total so a side can actually win; keep the configured
            // target-points value untouched in points mode.
            if (mode == MatchLengthMode.GameCount)
            {
                if (gameCount % 2 == 0)
                {
                    gameCount = gameCount < _options.MaxGameCount ? gameCount + 1 : gameCount - 1;
                }

                targetPoints = gameCount / 2 + 1;
            }
            else
            {
                gameCount = 0;
            }

            return new ResolvedConfig
            {
                Mode = mode,
                TargetPoints = targetPoints,
                GameCount = gameCount,
                GamesToWin = mode == MatchLengthMode.GameCount ? gameCount / 2 + 1 : 0,
                AutoRoll = autoRoll,
                AutoPlayForcedMoves = autoForced,
            };
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : value > max ? max : value;
        }

        private sealed class ResolvedConfig
        {
            public MatchLengthMode Mode { get; set; }

            public int TargetPoints { get; set; }

            public int GameCount { get; set; }

            public int GamesToWin { get; set; }

            public bool AutoRoll { get; set; }

            public bool AutoPlayForcedMoves { get; set; }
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

                // State written before the cube existed has no value; normalize it.
                if (state.CubeValue <= 0)
                {
                    state.CubeValue = 1;
                }

                state.CubeOffer = null;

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
                _cubeAdvisor,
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
