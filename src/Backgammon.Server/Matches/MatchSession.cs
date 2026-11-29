using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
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
    /// Authoritative, single-threaded match actor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All state mutation happens inside one <see cref="Channel{T}"/> consumer loop, so
    /// there is no lock and no race. Everything that can happen to a match — a client
    /// turn, a timer expiry, a disconnect, a bot move — is expressed as a message on that
    /// channel. Timers never touch state directly: they only post a message.
    /// </para>
    /// <para>
    /// The bot is deliberately kept off the channel. Its delay and its computation run on
    /// the thread pool; only the finished move is posted back, where it is validated
    /// exactly like a human turn. A slow bot therefore cannot block turn timers,
    /// disconnects or other matches.
    /// </para>
    /// </remarks>
    public sealed class MatchSession : IAsyncDisposable
    {
        private readonly MatchOptions _options;
        private readonly IGameRules _rules;
        private readonly IBotBrain _bot;
        private readonly IMatchNotifier _notifier;
        private readonly MatchRepository _repository;
        private readonly IClock _clock;
        private readonly IDiceRoller _dice;
        private readonly ILogger _log;

        private readonly Channel<MatchMessage> _channel;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly object _lifecycleGate = new object();
        private readonly TaskCompletionSource<bool> _finished =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly PlayerDto _white;
        private readonly PlayerDto _black;

        private MatchStateDto _state;
        private bool _whiteConnected;
        private bool _blackConnected;
        private int _consecutiveTimeoutsWhite;
        private int _consecutiveTimeoutsBlack;
        private long _botClientSeq;
        private long _turnTimerGeneration;
        private long _graceWhiteGeneration;
        private long _graceBlackGeneration;
        private long _botTimerGeneration;
        private bool _started;
        private bool _disposed;
        private bool _ratingApplied;
        private DateTimeOffset _createdAtUtc;
        private Task? _loop;

        public MatchSession(
            MatchStateDto initialState,
            PlayerDto white,
            PlayerDto black,
            IGameRules rules,
            IBotBrain bot,
            IMatchNotifier notifier,
            MatchRepository repository,
            IClock clock,
            IDiceRoller dice,
            IOptions<MatchOptions> options,
            ILogger log)
        {
            _state = initialState ?? throw new ArgumentNullException(nameof(initialState));
            _white = white ?? throw new ArgumentNullException(nameof(white));
            _black = black ?? throw new ArgumentNullException(nameof(black));
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
            _bot = bot ?? throw new ArgumentNullException(nameof(bot));
            _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _dice = dice ?? throw new ArgumentNullException(nameof(dice));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _createdAtUtc = _clock.UtcNow;

            _channel = Channel.CreateUnbounded<MatchMessage>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            });
        }

        public string MatchId => _state.MatchId;

        public MatchPhase Phase => Volatile.Read(ref _state).Phase;

        public int StateVersion => Volatile.Read(ref _state).StateVersion;

        public PlayerDto White => _white;

        public PlayerDto Black => _black;

        public bool InvolvesBot => _white.IsBot || _black.IsBot;

        /// <summary>
        /// Completes once the match has reached <see cref="MatchPhase.Finished"/> or
        /// <see cref="MatchPhase.Aborted"/>, or once the session is disposed. The registry
        /// uses it to evict the session instead of keeping every finished match in memory.
        /// </summary>
        public Task Finished => _finished.Task;

        /// <summary>Starts the actor loop. Safe to call once.</summary>
        public void Start()
        {
            lock (_lifecycleGate)
            {
                if (_started || _disposed)
                {
                    return;
                }

                _started = true;
                _loop = Task.Run(ProcessLoopAsync);
            }
        }

        /// <summary>Rolls the opening dice and starts the first turn. New matches only.</summary>
        public Task BeginAsync()
        {
            _channel.Writer.TryWrite(new StartMessage());
            return Task.CompletedTask;
        }

        /// <summary>
        /// Marks both seats as disconnected and pauses the match. Used when a match is
        /// restored from the database after a server restart: nobody is connected yet.
        /// </summary>
        public Task MarkRestoredAsync()
        {
            _channel.Writer.TryWrite(new RestoredMessage());
            return Task.CompletedTask;
        }

        // ---------------------------------------------------------------------
        // Public API — every method only posts a message and awaits the answer.
        // ---------------------------------------------------------------------

        public Task<MatchSnapshotDto> JoinAsync(string playerId, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchSnapshotDto>(new JoinMessage(playerId), cancellationToken);
        }

        public Task<MatchSnapshotDto> GetSnapshotAsync(string playerId, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchSnapshotDto>(new SnapshotMessage(playerId), cancellationToken);
        }

        public Task<TurnResultDto> SubmitTurnAsync(string playerId, TurnSubmissionDto submission, CancellationToken cancellationToken)
        {
            return RequestAsync<TurnResultDto>(new TurnMessage(playerId, submission), cancellationToken);
        }

        public Task<MatchSnapshotDto> LeaveAsync(string playerId, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchSnapshotDto>(new LeaveMessage(playerId), cancellationToken);
        }

        public Task NotifyDisconnectedAsync(string playerId)
        {
            _channel.Writer.TryWrite(new DisconnectMessage(playerId));
            return Task.CompletedTask;
        }

        public Task<MatchEventDto> QuickChatAsync(string playerId, string quickChatId, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchEventDto>(new QuickChatMessage(playerId, quickChatId), cancellationToken);
        }

        /// <summary>Aborts the match because the server is shutting down or restarting.</summary>
        public Task AbortAsync(MatchEndReason reason)
        {
            _channel.Writer.TryWrite(new AbortMessage(reason));
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _channel.Writer.TryComplete();
            _shutdown.Cancel();
            _finished.TrySetResult(true);

            if (_loop is not null)
            {
                try
                {
                    await _loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            _shutdown.Dispose();
        }

        // ---------------------------------------------------------------------
        // Actor loop
        // ---------------------------------------------------------------------

        private async Task ProcessLoopAsync()
        {
            try
            {
                while (await _channel.Reader.WaitToReadAsync(_shutdown.Token).ConfigureAwait(false))
                {
                    while (_channel.Reader.TryRead(out var message))
                    {
                        try
                        {
                            await HandleAsync(message).ConfigureAwait(false);
                        }
                        catch (GameException ex)
                        {
                            message.Fail(ex);
                        }
                        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                        {
                            message.Fail(new GameException(ErrorCode.ServerShuttingDown, "Server is shutting down."));
                        }
                        catch (Exception ex)
                        {
                            _log.LogError(ex, "Unhandled error in match {MatchId} while processing {Message}.", MatchId, message.GetType().Name);
                            message.Fail(new GameException(ErrorCode.InternalError, "Unexpected server error."));
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                CancelAllTimers();
            }
        }

        private async Task HandleAsync(MatchMessage message)
        {
            switch (message)
            {
                case JoinMessage join:
                    await HandleJoinAsync(join).ConfigureAwait(false);
                    break;
                case SnapshotMessage snapshot:
                    snapshot.Complete(BuildSnapshot(snapshot.PlayerId));
                    break;
                case TurnMessage turn:
                    await HandleTurnAsync(turn).ConfigureAwait(false);
                    break;
                case LeaveMessage leave:
                    await HandleLeaveAsync(leave).ConfigureAwait(false);
                    break;
                case DisconnectMessage disconnect:
                    await HandleDisconnectAsync(disconnect.PlayerId).ConfigureAwait(false);
                    break;
                case QuickChatMessage chat:
                    HandleQuickChat(chat);
                    break;
                case TurnTimeoutMessage timeout:
                    await HandleTurnTimeoutAsync(timeout).ConfigureAwait(false);
                    break;
                case GraceExpiredMessage grace:
                    await HandleGraceExpiredAsync(grace).ConfigureAwait(false);
                    break;
                case BotTurnMessage botTurn:
                    await HandleBotTurnAsync(botTurn).ConfigureAwait(false);
                    break;
                case AbortMessage abort:
                    await FinishMatchAsync(CheckerColor.None, abort.Reason).ConfigureAwait(false);
                    break;
                case StartMessage _:
                    await BeginTurnAsync().ConfigureAwait(false);
                    break;
                case RestoredMessage _:
                    await HandleRestoredAsync().ConfigureAwait(false);
                    break;
                default:
                    throw new GameException(ErrorCode.InternalError, "Unknown match message.");
            }
        }

        // ---------------------------------------------------------------------
        // Handlers
        // ---------------------------------------------------------------------

        private async Task HandleJoinAsync(JoinMessage message)
        {
            var color = ColorOf(message.PlayerId);
            if (color == CheckerColor.White)
            {
                _whiteConnected = true;
            }
            else
            {
                _blackConnected = true;
            }

            CancelGraceTimer(color);

            if (_state.IsPaused)
            {
                _state.IsPaused = false;
                _state.StateVersion++;
                StartTurnTimer();
                Broadcast(MatchEventKind.PlayerReconnected, message.PlayerId, includeState: true);

                // The disconnect cancelled the pending bot turn / no-move pass; the
                // current player's turn continuation must be scheduled again or the
                // turn would hang until the timer expires.
                ScheduleTurnContinuation();
            }
            else
            {
                Broadcast(MatchEventKind.PlayerReconnected, message.PlayerId, includeState: false);
            }

            message.Complete(BuildSnapshot(message.PlayerId));
            await PersistAsync().ConfigureAwait(false);
        }

        private async Task HandleLeaveAsync(LeaveMessage message)
        {
            ColorOf(message.PlayerId);
            message.Complete(BuildSnapshot(message.PlayerId));
            await HandleDisconnectAsync(message.PlayerId).ConfigureAwait(false);
        }

        private async Task HandleDisconnectAsync(string playerId)
        {
            var color = ColorOf(playerId);
            if (color == CheckerColor.White)
            {
                if (!_whiteConnected)
                {
                    return;
                }

                _whiteConnected = false;
            }
            else
            {
                if (!_blackConnected)
                {
                    return;
                }

                _blackConnected = false;
            }

            if (_state.Phase != MatchPhase.Playing)
            {
                return;
            }

            CancelTurnTimer();
            CancelBotTimer();

            _state.IsPaused = true;
            _state.TurnDeadlineUnixMs = 0;
            _state.StateVersion++;

            Broadcast(MatchEventKind.PlayerDisconnected, playerId, includeState: true);
            StartGraceTimer(playerId);
            await PersistAsync().ConfigureAwait(false);
        }

        private async Task HandleGraceExpiredAsync(GraceExpiredMessage message)
        {
            var color = ColorOf(message.PlayerId);
            var current = color == CheckerColor.White
                ? Volatile.Read(ref _graceWhiteGeneration)
                : Volatile.Read(ref _graceBlackGeneration);

            if (message.Generation != current)
            {
                return;
            }

            if (_state.Phase != MatchPhase.Playing || !_state.IsPaused)
            {
                return;
            }

            var stillGone = color == CheckerColor.White ? !_whiteConnected : !_blackConnected;
            if (!stillGone)
            {
                return;
            }

            var winner = color == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            Broadcast(MatchEventKind.PlayerForfeited, message.PlayerId, includeState: false);
            await FinishMatchAsync(winner, MatchEndReason.DisconnectForfeit).ConfigureAwait(false);
        }

        private async Task HandleRestoredAsync()
        {
            _whiteConnected = false;
            _blackConnected = false;

            if (_state.Phase != MatchPhase.Playing)
            {
                return;
            }

            CancelTurnTimer();
            CancelBotTimer();

            _state.IsPaused = true;
            _state.TurnDeadlineUnixMs = 0;
            _state.StateVersion++;

            StartGraceTimer(_white.PlayerId);
            StartGraceTimer(_black.PlayerId);
            await PersistAsync().ConfigureAwait(false);
        }

        private async Task HandleTurnAsync(TurnMessage message)
        {
            var color = ColorOf(message.PlayerId);
            var submission = message.Submission ?? throw new GameException(ErrorCode.InvalidRequest, "Turn submission is required.");

            if (_state.Phase == MatchPhase.Finished)
            {
                throw new GameException(ErrorCode.MatchFinished, "The match has already finished.");
            }

            if (_state.Phase == MatchPhase.Aborted)
            {
                throw new GameException(ErrorCode.MatchAborted, "The match was aborted.");
            }

            if (_state.Phase != MatchPhase.Playing)
            {
                throw new GameException(ErrorCode.InvalidRequest, "The match is not in progress.");
            }

            // Idempotency: a replayed ClientSeq returns the previous answer untouched.
            // Server-generated turns (bot moves, no-move passes) are exempt: they carry
            // the shared bot sequence counter, which is not comparable to the player's
            // own counter. Honoring it here would poison the player's LastClientSeq and
            // silently swallow every later client submission as a duplicate.
            if (!message.IsServerGenerated)
            {
                var lastSeq = color == CheckerColor.White ? _state.LastClientSeqWhite : _state.LastClientSeqBlack;
                if (submission.ClientSeq <= lastSeq)
                {
                    message.Complete(new TurnResultDto
                    {
                        MatchId = MatchId,
                        ClientSeq = submission.ClientSeq,
                        StateVersion = _state.StateVersion,
                        WasDuplicate = true,
                        State = CloneState(),
                    });
                    return;
                }
            }

            if (color != _state.Turn)
            {
                throw new GameException(ErrorCode.NotYourTurn, "It is not your turn.");
            }

            if (_state.IsPaused)
            {
                throw new GameException(ErrorCode.OpponentDisconnected, "Play is paused while a player is disconnected.");
            }

            if (submission.ExpectedStateVersion != _state.StateVersion)
            {
                _notifier.MatchEvent(MatchId, new MatchEventDto
                {
                    MatchId = MatchId,
                    Kind = MatchEventKind.StateResync,
                    StateVersion = _state.StateVersion,
                    PlayerId = message.PlayerId,
                    State = CloneState(),
                    ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
                });

                throw new GameException(ErrorCode.StaleStateVersion, "Your view of the match is out of date; a snapshot follows.");
            }

            var dice = _state.Dice?.Remaining ?? Array.Empty<byte>();
            var result = _rules.ApplyTurn(_state.Board, color, dice, submission.Moves ?? Array.Empty<MoveDto>());
            if (!result.IsValid)
            {
                throw new GameException(result.ErrorCode == ErrorCode.None ? ErrorCode.IllegalMove : result.ErrorCode, result.ErrorDetail ?? "Illegal move.");
            }

            var now = _clock.UtcNow;
            _state.Board = result.Board;
            _state.StateVersion++;
            if (color == CheckerColor.White)
            {
                if (!message.IsServerGenerated)
                {
                    _state.LastClientSeqWhite = submission.ClientSeq;
                }
                _consecutiveTimeoutsWhite = 0;
            }
            else
            {
                if (!message.IsServerGenerated)
                {
                    _state.LastClientSeqBlack = submission.ClientSeq;
                }
                _consecutiveTimeoutsBlack = 0;
            }

            if (_state.Dice is not null)
            {
                _state.Dice.Remaining = result.RemainingDice.ToArray();
            }

            // A finished game has no playable dice left. Clear them before the state
            // is persisted and broadcast so clients never see "moves pending" on a
            // terminal board (the match phase stays Playing until the next game starts).
            var outcome = _rules.EvaluateOutcome(_state.Board);
            if (outcome is not null && _state.Dice is not null)
            {
                _state.Dice.Remaining = Array.Empty<byte>();
            }

            CancelTurnTimer();

            await _repository.SaveTurnAsync(BuildEntity(now, finished: false), message.PlayerId, submission.ClientSeq, submission.Moves ?? Array.Empty<MoveDto>(), _shutdown.Token).ConfigureAwait(false);

            var turnResult = new TurnResultDto
            {
                MatchId = MatchId,
                ClientSeq = submission.ClientSeq,
                StateVersion = _state.StateVersion,
                WasDuplicate = false,
                State = CloneState(),
            };

            Broadcast(MatchEventKind.TurnApplied, message.PlayerId, includeState: true);
            message.Complete(turnResult);

            if (outcome is not null)
            {
                await FinishGameAsync(outcome).ConfigureAwait(false);
                return;
            }

            await StartNextTurnAsync().ConfigureAwait(false);
        }

        private async Task HandleTurnTimeoutAsync(TurnTimeoutMessage message)
        {
            if (message.Generation != Volatile.Read(ref _turnTimerGeneration))
            {
                return;
            }

            if (_state.Phase != MatchPhase.Playing || _state.IsPaused)
            {
                return;
            }

            var color = _state.Turn;
            var playerId = color == CheckerColor.White ? _white.PlayerId : _black.PlayerId;

            Broadcast(MatchEventKind.TurnTimedOut, playerId, includeState: false);

            if (_options.TurnTimeoutRule == TurnTimeoutRule.Forfeit)
            {
                var winner = color == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
                await FinishMatchAsync(winner, MatchEndReason.TurnTimeout).ConfigureAwait(false);
                return;
            }

            var timeouts = color == CheckerColor.White
                ? ++_consecutiveTimeoutsWhite
                : ++_consecutiveTimeoutsBlack;

            if (timeouts > _options.MaxConsecutiveTimeouts)
            {
                var winner = color == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
                await FinishMatchAsync(winner, MatchEndReason.TurnTimeout).ConfigureAwait(false);
                return;
            }

            // AutoPass: let the bot brain pick a legal turn, off the channel, then feed
            // it back as a normal turn message.
            ScheduleBotTurn(playerId, color, isAutoPass: true);
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private async Task HandleBotTurnAsync(BotTurnMessage message)
        {
            if (message.Generation != Volatile.Read(ref _botTimerGeneration))
            {
                return;
            }

            if (_state.Phase != MatchPhase.Playing || _state.IsPaused)
            {
                return;
            }

            if (message.ExpectedStateVersion != _state.StateVersion)
            {
                _log.LogDebug("Discarding stale bot turn for match {MatchId}.", MatchId);
                return;
            }

            var color = ColorOf(message.PlayerId);
            if (color != _state.Turn)
            {
                return;
            }

            var submission = new TurnSubmissionDto
            {
                MatchId = MatchId,
                ClientSeq = message.ClientSeq,
                ExpectedStateVersion = message.ExpectedStateVersion,
                Moves = message.Moves,
            };

            var turn = new TurnMessage(message.PlayerId, submission, isServerGenerated: true);
            await HandleTurnAsync(turn).ConfigureAwait(false);
        }

        private void HandleQuickChat(QuickChatMessage message)
        {
            var color = ColorOf(message.PlayerId);
            if (_state.Phase != MatchPhase.Playing && _state.Phase != MatchPhase.WaitingForOpponent)
            {
                throw new GameException(ErrorCode.ChatNotAllowed, "Quick chat is only available during a match.");
            }

            if (!QuickChatCatalog.IsKnown(message.QuickChatId))
            {
                throw new GameException(ErrorCode.UnknownQuickChatId, "Unknown quick-chat identifier.");
            }

            var matchEvent = new MatchEventDto
            {
                MatchId = MatchId,
                Kind = MatchEventKind.QuickChat,
                StateVersion = _state.StateVersion,
                PlayerId = message.PlayerId,
                Detail = message.QuickChatId,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
            };

            _notifier.MatchEvent(MatchId, matchEvent);
            message.Complete(matchEvent);
            _ = color;
        }

        // ---------------------------------------------------------------------
        // Turn / game / match progression
        // ---------------------------------------------------------------------

        private async Task StartNextTurnAsync()
        {
            _state.Turn = _state.Turn == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            await BeginTurnAsync().ConfigureAwait(false);
        }

        private async Task BeginTurnAsync()
        {
            var (die1, die2) = _dice.Roll();
            var isDouble = die1 == die2;
            var remaining = isDouble
                ? new[] { die1, die1, die1, die1 }
                : new[] { die1, die2 };

            _state.Dice = new DiceRollDto
            {
                Die1 = die1,
                Die2 = die2,
                IsDouble = isDouble,
                Remaining = remaining,
            };

            _state.StateVersion++;
            _state.IsPaused = false;
            StartTurnTimer();

            var now = _clock.UtcNow;
            await _repository.SaveDiceAsync(BuildEntity(now, finished: false), die1, die2, isDouble, _shutdown.Token).ConfigureAwait(false);

            Broadcast(MatchEventKind.TurnStarted, null, includeState: true);

            ScheduleTurnContinuation();
        }

        private async Task FinishGameAsync(MatchOutcome outcome)
        {
            var winnerIndex = outcome.Winner == CheckerColor.White ? 0 : 1;
            _state.Score[winnerIndex] += outcome.Points;
            _state.StateVersion++;

            Broadcast(MatchEventKind.TurnApplied, null, includeState: true);

            if (_state.Score[winnerIndex] >= _state.TargetPoints)
            {
                await FinishMatchAsync(outcome.Winner, MatchEndReason.CheckersBorneOff).ConfigureAwait(false);
                return;
            }

            // Next game in the same match: reset the board, loser starts.
            _state.Board = _rules.CreateInitialBoard();
            _state.Turn = outcome.Winner == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            _state.Dice = null;
            _state.StateVersion++;

            await BeginTurnAsync().ConfigureAwait(false);
        }

        private async Task FinishMatchAsync(CheckerColor winner, MatchEndReason reason)
        {
            if (_state.Phase == MatchPhase.Finished || _state.Phase == MatchPhase.Aborted)
            {
                return;
            }

            CancelAllTimers();

            _state.Phase = reason == MatchEndReason.ServerAborted ? MatchPhase.Aborted : MatchPhase.Finished;
            _state.Winner = winner;
            _state.EndReason = reason;
            _state.IsPaused = false;
            _state.TurnDeadlineUnixMs = 0;
            _state.StateVersion++;

            Broadcast(
                _state.Phase == MatchPhase.Aborted ? MatchEventKind.MatchAborted : MatchEventKind.MatchFinished,
                null,
                includeState: true);

            var now = _clock.UtcNow;
            await PersistAsync(now, finished: true).ConfigureAwait(false);

            if (_state.Phase == MatchPhase.Finished && winner != CheckerColor.None)
            {
                _ratingApplied = true;
                await _repository.ApplyRatingsAsync(
                    MatchId,
                    _white.PlayerId,
                    _black.PlayerId,
                    _white.IsBot,
                    _black.IsBot,
                    winner,
                    _options.RateBotMatches,
                    now,
                    _shutdown.Token).ConfigureAwait(false);
            }

            _finished.TrySetResult(true);
        }

        // ---------------------------------------------------------------------
        // Timers — they only post messages, never mutate state
        // ---------------------------------------------------------------------

        private void StartTurnTimer()
        {
            var generation = Interlocked.Increment(ref _turnTimerGeneration);
            var delay = TimeSpan.FromSeconds(_options.TurnSeconds);
            _state.TurnDeadlineUnixMs = _clock.UtcNow.Add(delay).ToUnixTimeMilliseconds();

            var token = _shutdown.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                _channel.Writer.TryWrite(new TurnTimeoutMessage(generation));
            });
        }

        private void CancelTurnTimer()
        {
            Interlocked.Increment(ref _turnTimerGeneration);
            _state.TurnDeadlineUnixMs = 0;
        }

        private void StartGraceTimer(string playerId)
        {
            var color = ColorOf(playerId);
            var generation = color == CheckerColor.White
                ? Interlocked.Increment(ref _graceWhiteGeneration)
                : Interlocked.Increment(ref _graceBlackGeneration);

            var delay = TimeSpan.FromSeconds(_options.DisconnectGraceSeconds);
            var token = _shutdown.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                _channel.Writer.TryWrite(new GraceExpiredMessage(playerId, generation));
            });
        }

        private void CancelGraceTimer()
        {
            Interlocked.Increment(ref _graceWhiteGeneration);
            Interlocked.Increment(ref _graceBlackGeneration);
        }

        private void CancelGraceTimer(CheckerColor color)
        {
            if (color == CheckerColor.White)
            {
                Interlocked.Increment(ref _graceWhiteGeneration);
            }
            else
            {
                Interlocked.Increment(ref _graceBlackGeneration);
            }
        }

        /// <summary>
        /// Schedules whatever must happen for the current player's turn: the bot's move
        /// when the player is a bot, or an automatic pass when the player is a human who
        /// has no legal move at all (e.g. on the bar against a closed home board).
        /// </summary>
        private void ScheduleTurnContinuation()
        {
            if (_state.Phase != MatchPhase.Playing || _state.IsPaused)
            {
                return;
            }

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            if (currentPlayer.IsBot)
            {
                ScheduleBotTurn(currentPlayer.PlayerId, _state.Turn, isAutoPass: false);
            }
            else if (HasNoLegalMoves())
            {
                ScheduleNoMovePass(currentPlayer.PlayerId);
            }
        }

        /// <summary>True when the player on turn cannot play any of the remaining dice.</summary>
        private bool HasNoLegalMoves()
        {
            var dice = _state.Dice?.Remaining;
            if (dice is null || dice.Length == 0)
            {
                return false;
            }

            return _rules.GetLegalMoves(_state.Board, _state.Turn, dice).Count == 0;
        }

        /// <summary>
        /// Passes the current turn for a human player who has no legal move. The empty
        /// turn travels the normal <see cref="BotTurnMessage"/> path so every guard
        /// (generation, phase, pause, state version, turn) applies, and
        /// <see cref="HandleTurnAsync"/> validates it like any other submission.
        /// </summary>
        private void ScheduleNoMovePass(string playerId)
        {
            var generation = Interlocked.Increment(ref _botTimerGeneration);
            var expectedVersion = _state.StateVersion;
            var clientSeq = Interlocked.Increment(ref _botClientSeq);
            var delayMs = _options.NoMovePassDelayMs;
            var token = _shutdown.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                _channel.Writer.TryWrite(
                    new BotTurnMessage(playerId, Array.Empty<MoveDto>(), expectedVersion, clientSeq, generation));
            });
        }

        private void ScheduleBotTurn(string playerId, CheckerColor color, bool isAutoPass)
        {
            var generation = Interlocked.Increment(ref _botTimerGeneration);
            var expectedVersion = _state.StateVersion;
            var board = _state.Board.Clone();
            var dice = _state.Dice?.Remaining?.ToArray() ?? Array.Empty<byte>();
            var clientSeq = Interlocked.Increment(ref _botClientSeq);
            var delayMs = isAutoPass ? 0 : _options.BotDelayMs;
            var computeTimeoutMs = _options.BotComputeTimeoutMs;
            var token = _shutdown.Token;
            var matchContext = CreateBotMatchContext();

            _ = Task.Run(async () =>
            {
                MoveDto[] moves;
                try
                {
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token).ConfigureAwait(false);
                    }

                    using var computeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    computeCts.CancelAfter(computeTimeoutMs);

                    // The offline client evaluates positions with a match-aware evaluator, so the
                    // bot must see the score too or it would pick different moves.
                    var chosen = _bot is IMatchAwareBotBrain matchAware
                        ? await matchAware.ChooseTurnAsync(board, color, dice, _rules, matchContext, computeCts.Token)
                                      .ConfigureAwait(false)
                        : await _bot.ChooseTurnAsync(board, color, dice, _rules, computeCts.Token)
                                   .ConfigureAwait(false);

                    moves = chosen?.ToArray() ?? Array.Empty<MoveDto>();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Bot brain failed for match {MatchId}; playing an empty turn.", MatchId);
                    moves = Array.Empty<MoveDto>();
                }

                _channel.Writer.TryWrite(new BotTurnMessage(playerId, moves, expectedVersion, clientSeq, generation));
            });
        }

        private void CancelBotTimer()
        {
            Interlocked.Increment(ref _botTimerGeneration);
        }

        /// <summary>
        /// Snapshot of the match context the bot needs to evaluate a position the same way the
        /// offline client does. Only the score and the target are read by the brain.
        /// </summary>
        private MatchStateDto CreateBotMatchContext()
        {
            return new MatchStateDto
            {
                MatchId = MatchId,
                StateVersion = _state.StateVersion,
                Score = new[] { _state.Score[0], _state.Score[1] },
                TargetPoints = _state.TargetPoints,
            };
        }

        private void CancelAllTimers()
        {
            CancelTurnTimer();
            CancelGraceTimer();
            CancelBotTimer();
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private CheckerColor ColorOf(string playerId)
        {
            if (string.Equals(playerId, _white.PlayerId, StringComparison.Ordinal))
            {
                return CheckerColor.White;
            }

            if (string.Equals(playerId, _black.PlayerId, StringComparison.Ordinal))
            {
                return CheckerColor.Black;
            }

            throw new GameException(ErrorCode.NotAMatchParticipant, "You are not a participant of this match.");
        }

        private MatchStateDto CloneState()
        {
            return new MatchStateDto
            {
                MatchId = _state.MatchId,
                StateVersion = _state.StateVersion,
                Phase = _state.Phase,
                Board = _state.Board.Clone(),
                Turn = _state.Turn,
                Dice = _state.Dice is null
                    ? null
                    : new DiceRollDto
                    {
                        Die1 = _state.Dice.Die1,
                        Die2 = _state.Dice.Die2,
                        IsDouble = _state.Dice.IsDouble,
                        Remaining = _state.Dice.Remaining.ToArray(),
                    },
                Score = new[] { _state.Score[0], _state.Score[1] },
                TargetPoints = _state.TargetPoints,
                Winner = _state.Winner,
                EndReason = _state.EndReason,
                TurnDeadlineUnixMs = _state.TurnDeadlineUnixMs,
                TimeRemainingMs = new[] { _state.TimeRemainingMs[0], _state.TimeRemainingMs[1] },
                LastClientSeqWhite = _state.LastClientSeqWhite,
                LastClientSeqBlack = _state.LastClientSeqBlack,
                IsPaused = _state.IsPaused,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
            };
        }

        private MatchSnapshotDto BuildSnapshot(string playerId)
        {
            var color = ColorOf(playerId);
            return new MatchSnapshotDto
            {
                State = CloneState(),
                White = _white,
                Black = _black,
                YouAreWhite = color == CheckerColor.White,
                IsSpectator = false,
            };
        }

        private void Broadcast(MatchEventKind kind, string? playerId, bool includeState)
        {
            _notifier.MatchEvent(MatchId, new MatchEventDto
            {
                MatchId = MatchId,
                Kind = kind,
                StateVersion = _state.StateVersion,
                PlayerId = playerId,
                State = includeState ? CloneState() : null,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
            });
        }

        private Task PersistAsync()
        {
            return PersistAsync(_clock.UtcNow, finished: false);
        }

        private Task PersistAsync(DateTimeOffset now, bool finished)
        {
            return _repository.SaveMatchAsync(BuildEntity(now, finished), _shutdown.Token);
        }

        private MatchEntity BuildEntity(DateTimeOffset now, bool finished)
        {
            return new MatchEntity
            {
                Id = MatchId,
                WhitePlayerId = _white.PlayerId,
                BlackPlayerId = _black.PlayerId,
                WhiteIsBot = _white.IsBot,
                BlackIsBot = _black.IsBot,
                Phase = _state.Phase,
                StateVersion = _state.StateVersion,
                TargetPoints = _state.TargetPoints,
                ScoreWhite = _state.Score[0],
                ScoreBlack = _state.Score[1],
                Winner = _state.Winner,
                EndReason = _state.EndReason,
                StateJson = MatchRepository.SerializeState(_state),
                CreatedAtUtc = _createdAtUtc,
                UpdatedAtUtc = now,
                FinishedAtUtc = finished ? now : (DateTimeOffset?)null,
                RatingApplied = _ratingApplied,
            };
        }

        private Task<T> RequestAsync<T>(MatchMessage<T> message, CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return Task.FromException<T>(new GameException(ErrorCode.ServerShuttingDown, "The match is no longer available."));
            }

            if (!_channel.Writer.TryWrite(message))
            {
                return Task.FromException<T>(new GameException(ErrorCode.ServerShuttingDown, "The match is no longer available."));
            }

            return message.Completion.WaitAsync(cancellationToken);
        }
    }
}
