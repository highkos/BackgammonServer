using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Matches;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backgammon.Tests.Support
{
    /// <summary>Clock the tests drive by hand.</summary>
    internal sealed class ManualClock : IClock
    {
        private long _ticks;

        public ManualClock(DateTimeOffset? start = null)
        {
            _ticks = (start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).UtcTicks;
        }

        public DateTimeOffset UtcNow => new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public void Advance(TimeSpan delta)
        {
            Interlocked.Add(ref _ticks, delta.Ticks);
        }
    }

    /// <summary>Captures every push the match layer produces.</summary>
    internal sealed class RecordingNotifier : IMatchNotifier
    {
        private readonly ConcurrentQueue<MatchEventDto> _events = new ConcurrentQueue<MatchEventDto>();

        public IReadOnlyList<MatchEventDto> Events => _events.ToArray();

        public void MatchEvent(string matchId, MatchEventDto matchEvent)
        {
            _events.Enqueue(matchEvent);
        }

        public void MatchmakingUpdate(string playerId, MatchmakingTicketDto ticket)
        {
        }

        public void Error(string playerId, ErrorInfo error)
        {
        }

        public IReadOnlyList<MatchEventDto> OfKind(MatchEventKind kind)
        {
            return _events.Where(e => e.Kind == kind).ToArray();
        }

        public MatchEventDto Last(MatchEventKind kind)
        {
            return _events.Last(e => e.Kind == kind);
        }
    }

    /// <summary>
    /// A throw-away SQLite database plus the <see cref="MatchRepository"/> that writes to
    /// it. Disposing the instance deletes the file.
    /// </summary>
    internal sealed class TestDatabase : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly IDbContextFactory<BackgammonDbContext> _factory;

        private TestDatabase(string directory, IDbContextFactory<BackgammonDbContext> factory, MatchRepository repository)
        {
            _directory = directory;
            _factory = factory;
            Repository = repository;
        }

        public MatchRepository Repository { get; }

        public IDbContextFactory<BackgammonDbContext> Factory => _factory;

        public BackgammonDbContext CreateContext()
        {
            return _factory.CreateDbContext();
        }

        public static TestDatabase Create()
        {
            var directory = Path.Combine(Path.GetTempPath(), "bg-unit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "unit.db");

            var options = new DbContextOptionsBuilder<BackgammonDbContext>()
                .UseSqlite("Data Source=" + path)
                .Options;

            var factory = new PooledFactory(options);
            using (var db = factory.CreateDbContext())
            {
                // Migrate rather than EnsureCreated so every unit test run exercises the real
                // migration path; a model/migration drift then fails the suite immediately.
                db.Database.Migrate();
            }

            var repository = new MatchRepository(
                factory,
                Options.Create(new MatchmakingOptions()),
                NullLogger<MatchRepository>.Instance);

            return new TestDatabase(directory, factory, repository);
        }

        public async ValueTask DisposeAsync()
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (!Directory.Exists(_directory))
                    {
                        return;
                    }

                    Directory.Delete(_directory, recursive: true);
                    return;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private sealed class PooledFactory : IDbContextFactory<BackgammonDbContext>
        {
            private readonly DbContextOptions<BackgammonDbContext> _options;

            public PooledFactory(DbContextOptions<BackgammonDbContext> options)
            {
                _options = options;
            }

            public BackgammonDbContext CreateDbContext()
            {
                return new BackgammonDbContext(_options);
            }
        }
    }

    /// <summary>Builds a started <see cref="MatchSession"/> wired to test doubles.</summary>
    internal sealed class SessionBuilder
    {
        private readonly TestDatabase _database;
        private readonly ManualClock _clock = new ManualClock();
        private readonly RecordingNotifier _notifier = new RecordingNotifier();
        private readonly MatchOptions _options = new MatchOptions
        {
            TargetPoints = 1,
            TurnSeconds = 30,
            TotalTimeSeconds = 600,
            DisconnectGraceSeconds = 60,
            BotDelayMs = 0,
            TurnTimeoutRule = TurnTimeoutRule.Forfeit,
            // The general match tests assume white starts and the roller sequence is
            // deterministic; opening-roll behaviour has its own dedicated tests.
            OpeningRollEnabled = false,
        };

        private IDiceRoller _dice = new FixedDiceRoller((3, 4));
        private IBotBrain _bot = new PlaceholderBotBrain();
        private IGameRules _rules = new PlaceholderGameRules();
        private ICubeAdvisor _cubeAdvisor = new HeuristicCubeAdvisor();
        private Action<MatchStateDto>? _configureState;
        private bool _whiteIsBot;
        private bool _blackIsBot;

        public SessionBuilder(TestDatabase database)
        {
            _database = database;
        }

        public ManualClock Clock => _clock;

        public RecordingNotifier Notifier => _notifier;

        public MatchOptions Options => _options;

        public SessionBuilder WithDice(params (byte Die1, byte Die2)[] sequence)
        {
            _dice = new FixedDiceRoller(sequence);
            return this;
        }

        public SessionBuilder WithBot(IBotBrain bot)
        {
            _bot = bot;
            return this;
        }

        public SessionBuilder WithRules(IGameRules rules)
        {
            _rules = rules;
            return this;
        }

        public SessionBuilder WithCubeAdvisor(ICubeAdvisor cubeAdvisor)
        {
            _cubeAdvisor = cubeAdvisor;
            return this;
        }

        public SessionBuilder WithBlackBot()
        {
            _blackIsBot = true;
            return this;
        }

        public SessionBuilder WithWhiteBot()
        {
            _whiteIsBot = true;
            return this;
        }

        public SessionBuilder With(Action<MatchOptions> configure)
        {
            configure(_options);
            return this;
        }

        /// <summary>Sets the match-mode fields written into the initial state.</summary>
        public SessionBuilder WithState(Action<MatchStateDto> configure)
        {
            _configureState = configure;
            return this;
        }

        public MatchSession Build(string matchId = "m_test")
        {
            var white = new PlayerDto { PlayerId = "p_white", DisplayName = "White", IsBot = _whiteIsBot };
            var black = new PlayerDto { PlayerId = "p_black", DisplayName = "Black", IsBot = _blackIsBot };

            var state = new MatchStateDto
            {
                MatchId = matchId,
                Phase = MatchPhase.Playing,
                Board = _rules.CreateInitialBoard(),
                Turn = CheckerColor.White,
                TargetPoints = _options.TargetPoints,
                Score = new int[2],
                CubeValue = 1,
                CubeOwner = CheckerColor.None,
                GamesWon = new int[2],
                AutoRoll = true,
                TimeRemainingMs = new[] { _options.TotalTimeSeconds * 1000L, _options.TotalTimeSeconds * 1000L },
            };

            _configureState?.Invoke(state);

            var session = new MatchSession(
                state,
                white,
                black,
                _rules,
                _bot,
                _cubeAdvisor,
                _notifier,
                _database.Repository,
                _clock,
                _dice,
                Microsoft.Extensions.Options.Options.Create(_options),
                NullLogger.Instance);

            session.Start();
            return session;
        }

        /// <summary>Builds a registry wired to the same doubles, for eviction tests.</summary>
        public MatchSessionRegistry BuildRegistry()
        {
            return new MatchSessionRegistry(
                _rules,
                _bot,
                _cubeAdvisor,
                _notifier,
                _database.Repository,
                _clock,
                _dice,
                Microsoft.Extensions.Options.Options.Create(_options),
                NullLoggerFactory.Instance,
                NullLogger<MatchSessionRegistry>.Instance);
        }
    }

    /// <summary>A bot that waits once, then delegates to the complete-turn placeholder bot.</summary>
    internal sealed class HangingPlaceholderBotBrain : IBotBrain
    {
        private readonly TaskCompletionSource<bool> _release =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public string Name => "hanging-placeholder";

        public int Calls => Volatile.Read(ref _calls);

        public void Release() => _release.TrySetResult(true);

        public async Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await _release.Task.ConfigureAwait(false);
            var chosen = new List<MoveDto>();
            var working = board.Clone();
            var remaining = new List<byte>(dice);
            while (remaining.Count > 0)
            {
                var legal = rules.GetLegalMoves(working, player, remaining);
                if (legal.Count == 0)
                {
                    break;
                }

                var applied = rules.ApplyTurn(working, player, remaining, new[] { legal[0] });
                if (!applied.IsValid)
                {
                    throw new InvalidOperationException("The test bot selected an invalid move.");
                }

                chosen.Add(legal[0]);
                working = applied.Board;
                remaining = new List<byte>(applied.RemainingDice);
            }

            return chosen;
        }
    }

    /// <summary>A bot brain that never answers, used to prove the channel is not blocked.</summary>
    internal sealed class HangingBotBrain : IBotBrain
    {
        private readonly TaskCompletionSource<bool> _release =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _calls;

        public string Name => "hanging";

        public int Calls => Volatile.Read(ref _calls);

        public void Release()
        {
            _release.TrySetResult(true);
        }

        public async Task<IReadOnlyList<MoveDto>> ChooseTurnAsync(
            BoardStateDto board,
            CheckerColor player,
            IReadOnlyList<byte> dice,
            IGameRules rules,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await _release.Task.ConfigureAwait(false);
            return Array.Empty<MoveDto>();
        }
    }
}
