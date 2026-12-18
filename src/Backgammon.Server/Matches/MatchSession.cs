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
        private readonly ICubeAdvisor _cubeAdvisor;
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
        private long _cubeOfferGeneration;
        private long _preRollGeneration;
        private bool _cubeOfferAutoRoll;
        private bool _turnMovesPlayed;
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
            ICubeAdvisor cubeAdvisor,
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
            _cubeAdvisor = cubeAdvisor ?? new HeuristicCubeAdvisor();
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

        /// <summary>Offers the doubling cube. Only the side on turn, before playing a checker, may offer.</summary>
        public Task<MatchStateDto> OfferDoubleAsync(string playerId, int expectedStateVersion, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchStateDto>(new CubeOfferMessage(playerId, expectedStateVersion), cancellationToken);
        }

        /// <summary>Accepts or declines the pending cube offer.</summary>
        public Task<MatchStateDto> RespondToDoubleAsync(string playerId, int expectedStateVersion, bool accept, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchStateDto>(new CubeResponseMessage(playerId, expectedStateVersion, accept), cancellationToken);
        }

        /// <summary>Rolls the dice for the caller when the match is in manual-roll mode.</summary>
        public Task<MatchStateDto> RollDiceAsync(string playerId, int expectedStateVersion, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchStateDto>(new RollDiceMessage(playerId, expectedStateVersion), cancellationToken);
        }

        /// <summary>Resigns the match; the opponent wins immediately.</summary>
        public Task<MatchStateDto> ResignAsync(string playerId, int expectedStateVersion, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchStateDto>(new ResignMessage(playerId, expectedStateVersion), cancellationToken);
        }

        /// <summary>Changes the roll mode while the match is running.</summary>
        public Task<MatchStateDto> SetAutoRollAsync(string playerId, int expectedStateVersion, bool autoRoll, CancellationToken cancellationToken)
        {
            return RequestAsync<MatchStateDto>(new SetAutoRollMessage(playerId, expectedStateVersion, autoRoll), cancellationToken);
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
                case CubeOfferMessage cubeOffer:
                    await HandleCubeOfferAsync(cubeOffer).ConfigureAwait(false);
                    break;
                case RollDiceMessage roll:
                    await HandleRollDiceAsync(roll).ConfigureAwait(false);
                    break;
                case PreRollWindowExpiredMessage preRoll:
                    await HandlePreRollWindowExpiredAsync(preRoll).ConfigureAwait(false);
                    break;
                case ResignMessage resign:
                    await HandleResignAsync(resign).ConfigureAwait(false);
                    break;
                case SetAutoRollMessage autoRoll:
                    await HandleSetAutoRollAsync(autoRoll).ConfigureAwait(false);
                    break;
                case CubeResponseMessage cubeResponse:
                    await HandleCubeResponseAsync(cubeResponse).ConfigureAwait(false);
                    break;
                case CubeOfferTimeoutMessage cubeTimeout:
                    await HandleCubeOfferTimeoutAsync(cubeTimeout).ConfigureAwait(false);
                    break;
                case BotCubeResponseMessage botCube:
                    await HandleBotCubeResponseAsync(botCube).ConfigureAwait(false);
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
                    await StartOpeningRollAsync().ConfigureAwait(false);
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

                // A pending cube offer owns the clock; only start the turn timer when the
                // offerer is actually free to roll and move.
                if (_state.CubeOffer is not null)
                {
                    StartCubeOfferTimer();
                    StartCubeOfferContinuation();
                }
                else
                {
                    StartTurnTimer();
                }

                Broadcast(MatchEventKind.PlayerReconnected, message.PlayerId, includeState: true);

                if (_state.AwaitingRoll)
                {
                    // Manual-roll mode: re-announce the pending roll so the client shows the button.
                    Broadcast(MatchEventKind.AwaitingRoll, PlayerIdOf(_state.Turn), includeState: false);
                }
                else if (!_state.HasRolled && _state.Dice is null && _state.CubeOffer is null)
                {
                    var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
                    if (_state.AutoRoll || currentPlayer.IsBot)
                    {
                        Broadcast(MatchEventKind.AwaitingCube, PlayerIdOf(_state.Turn), includeState: true);
                        SchedulePreRollRoll();
                    }
                }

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
            CancelCubeOfferTimer();
            CancelPreRollRoll();

            if (_state.CubeOffer is not null)
            {
                _state.CubeOffer.DeadlineUnixMs = 0;
            }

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
            CancelCubeOfferTimer();

            // A restored match resumes paused; an offer that was pending when the server stopped
            // is dropped so nobody answers a question whose deadline is long gone.
            if (_state.CubeOffer is not null)
            {
                _state.CubeOffer = null;
            }

            if (_state.CubeValue <= 0)
            {
                _state.CubeValue = 1;
            }

            if (_state.GamesWon is null || _state.GamesWon.Length < 2)
            {
                _state.GamesWon = new int[2];
            }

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

            if (_state.CubeOffer is not null)
            {
                throw new GameException(ErrorCode.CubeNotAllowed, "Answer the pending cube offer first.");
            }

            if (_state.AwaitingRoll)
            {
                throw new GameException(ErrorCode.RollNotRequired, "Roll the dice before playing a turn.");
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
            if ((submission.Moves?.Length ?? 0) > 0)
            {
                _turnMovesPlayed = true;
            }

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

        // ---------------------------------------------------------------------
        // Doubling cube
        // ---------------------------------------------------------------------

        private async Task HandleCubeOfferAsync(CubeOfferMessage message)
        {
            var color = ColorOf(message.PlayerId);
            RequireCubePhase();
            RequireCubeVersion(message.ExpectedStateVersion);

            if (color != _state.Turn)
            {
                throw new GameException(ErrorCode.NotYourTurn, "It is not your turn.");
            }

            if (_state.CubeOffer is not null)
            {
                throw new GameException(ErrorCode.CubeNotAllowed, "A cube offer is already pending.");
            }

            if (_state.IsPaused)
            {
                throw new GameException(ErrorCode.OpponentDisconnected, "Play is paused while a player is disconnected.");
            }

            if (!DoublingCube.CanOffer(_state, color))
            {
                throw new GameException(
                    ErrorCode.CubeNotAllowed,
                    _state.HasRolled
                        ? "The cube must be offered before the dice are rolled."
                        : "The cube cannot be offered now.");
            }

            await CreateCubeOfferAsync(color).ConfigureAwait(false);
            message.Complete(CloneState());
        }

        /// <summary>
        /// Opens a pending offer for <paramref name="offerer"/>. Shared by the human hub call
        /// and the bot's automatic double.
        /// </summary>
        private async Task CreateCubeOfferAsync(CheckerColor offerer)
        {
            _cubeOfferAutoRoll = _state.AutoRoll;
            _state.CubeOffer = new CubeOfferDto
            {
                OfferedBy = offerer,
                CurrentValue = _state.CubeValue <= 0 ? 1 : _state.CubeValue,
                OfferedValue = DoublingCube.OfferedValue(_state.CubeValue),
            };
            _state.StateVersion++;
            CancelTurnTimer();
            CancelPreRollRoll();
            StartCubeOfferTimer();
            StartCubeOfferContinuation();

            Broadcast(MatchEventKind.CubeOffered, PlayerIdOf(offerer), includeState: true);
            await PersistAsync().ConfigureAwait(false);
        }

        private async Task HandleCubeResponseAsync(CubeResponseMessage message)
        {
            var color = ColorOf(message.PlayerId);
            RequireCubePhase();
            RequireCubeVersion(message.ExpectedStateVersion);

            var offer = _state.CubeOffer;
            if (offer is null)
            {
                throw new GameException(ErrorCode.NoPendingCubeOffer, "There is no cube offer to answer.");
            }

            if (color == offer.OfferedBy)
            {
                throw new GameException(ErrorCode.CubeNotAllowed, "The offerer cannot answer their own offer.");
            }

            if (_state.IsPaused)
            {
                throw new GameException(ErrorCode.OpponentDisconnected, "Play is paused while a player is disconnected.");
            }

            var state = ResolveCubeOffer(offer, message.Accept);
            message.Complete(state);
            await PersistAsync().ConfigureAwait(false);

            if (!message.Accept)
            {
                // A pass ends the current game for the current stake; the offerer wins.
                await AwardGameAsync(offer.OfferedBy, offer.CurrentValue, MatchEndReason.CubeDeclined).ConfigureAwait(false);
                return;
            }

            // Taken: the cube doubled and the answerer owns it. The offerer rolled nothing yet
            // (the cube is offered pre-roll), so the turn starts with a fresh roll.
            await ResumeTurnAfterCubeAsync().ConfigureAwait(false);
        }

        private async Task HandleCubeOfferTimeoutAsync(CubeOfferTimeoutMessage message)
        {
            if (message.Generation != Volatile.Read(ref _cubeOfferGeneration))
            {
                return;
            }

            if (_state.CubeOffer is null || _state.IsPaused)
            {
                return;
            }

            // Stalling must not avoid the raise: the cube is taken on the responder's behalf.
            var offer = _state.CubeOffer;
            ResolveCubeOffer(offer, accept: true);
            await PersistAsync().ConfigureAwait(false);
            await ResumeTurnAfterCubeAsync().ConfigureAwait(false);
        }

        private async Task HandleBotCubeResponseAsync(BotCubeResponseMessage message)
        {
            if (message.Generation != Volatile.Read(ref _cubeOfferGeneration))
            {
                return;
            }

            var offer = _state.CubeOffer;
            if (offer is null || _state.IsPaused)
            {
                return;
            }

            var responder = ResponderOf(offer);
            var responderPlayer = responder == CheckerColor.White ? _white : _black;
            if (!responderPlayer.IsBot)
            {
                return;
            }

            ResolveCubeOffer(offer, message.Accept);
            await PersistAsync().ConfigureAwait(false);

            if (!message.Accept)
            {
                await AwardGameAsync(offer.OfferedBy, offer.CurrentValue, MatchEndReason.CubeDeclined).ConfigureAwait(false);
                return;
            }

            await ResumeTurnAfterCubeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Continues the offerer's turn after a cube was taken. The cube is offered before the
        /// dice are rolled, so the turn restarts: it rolls now (or waits for a manual roll).
        /// </summary>
        private async Task ResumeTurnAfterCubeAsync()
        {
            // Keep the roll mode in which the offer was made until the answer is resolved.
            // This prevents a settings toggle from changing the pending turn's semantics.
            _state.AutoRoll = _cubeOfferAutoRoll;
            _state.StateVersion++;

            // The cube is always offered before the dice are rolled, so a taken cube starts the
            // offerer's turn from scratch: BeginTurnAsync rolls (or waits for a manual roll).
            // No second pre-roll window: the player just doubled, rolling now is expected.
            await BeginTurnAsync(allowCubeOffer: false, allowPreRollWindow: false).ConfigureAwait(false);
        }

        /// <summary>
        /// Applies the answer to a pending offer: taking doubles the cube and hands it to the
        /// responder; passing leaves the value alone. Returns the resulting state snapshot.
        /// </summary>
        private MatchStateDto ResolveCubeOffer(CubeOfferDto offer, bool accept)
        {
            var responder = ResponderOf(offer);

            if (accept)
            {
                _state.CubeValue = offer.OfferedValue;
                _state.CubeOwner = responder;
            }

            _state.CubeOffer = null;
            _state.StateVersion++;
            CancelCubeOfferTimer();

            Broadcast(
                accept ? MatchEventKind.CubeAccepted : MatchEventKind.CubeDeclined,
                accept ? PlayerIdOf(responder) : PlayerIdOf(offer.OfferedBy),
                includeState: true);

            return CloneState();
        }

        private static CheckerColor ResponderOf(CubeOfferDto offer)
        {
            return offer.OfferedBy == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
        }

        private string PlayerIdOf(CheckerColor color)
        {
            return color == CheckerColor.White ? _white.PlayerId : _black.PlayerId;
        }

        private void RequireCubePhase()
        {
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
        }

        private void RequireCubeVersion(int expectedStateVersion)
        {
            if (expectedStateVersion != _state.StateVersion)
            {
                throw new GameException(ErrorCode.StaleStateVersion, "Your view of the match is out of date; a snapshot follows.");
            }
        }

        /// <summary>
        /// Drives the actor's side of a pending offer: a bot responder answers on its own, a
        /// disconnected responder has its offer auto-accepted, and a human is left to answer.
        /// </summary>
        private void StartCubeOfferContinuation()
        {
            var offer = _state.CubeOffer;
            if (offer is null)
            {
                return;
            }

            var responder = ResponderOf(offer);
            var responderPlayer = responder == CheckerColor.White ? _white : _black;

            if (responderPlayer.IsBot)
            {
                ScheduleBotCubeResponse(offer);
            }
        }

        private void ScheduleBotCubeResponse(CubeOfferDto offer)
        {
            var generation = _cubeOfferGeneration;
            var accept = ChooseBotCubeAnswer(offer);
            var delayMs = _options.BotDelayMs;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, _shutdown.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                _channel.Writer.TryWrite(new BotCubeResponseMessage(generation, accept));
            });
        }

        /// <summary>
        /// Bot's cube answer, delegated to the cube adviser. The board is a pre-roll position
        /// here, so the adviser sees exactly the position the offline client evaluates.
        /// </summary>
        private bool ChooseBotCubeAnswer(CubeOfferDto offer)
        {
            var responder = ResponderOf(offer);

            // ShouldTake is framed from the responder's side, which is the answering player.
            return _cubeAdvisor.ShouldTake(_state.Board, _state, responder);
        }

        private void StartCubeOfferTimer()
        {
            var generation = Interlocked.Increment(ref _cubeOfferGeneration);
            var delay = TimeSpan.FromSeconds(_options.CubeOfferSeconds);
            if (_state.CubeOffer is not null)
            {
                _state.CubeOffer.DeadlineUnixMs = _clock.UtcNow.Add(delay).ToUnixTimeMilliseconds();
            }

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

                _channel.Writer.TryWrite(new CubeOfferTimeoutMessage(generation));
            });
        }

        private void CancelCubeOfferTimer()
        {
            Interlocked.Increment(ref _cubeOfferGeneration);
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
                // Roll-mode changes do not change the position the bot evaluated. Accept that
                // result against the current version; HandleTurnAsync still validates every move.
                // A real board/dice change must take the normal stale-version rejection path.
                var sameDice = DiceEqual(_state.Dice?.Remaining, message.Dice);
                if (message.Board is null || !BoardEqual(_state.Board, message.Board) || !sameDice)
                {
                    _log.LogDebug("Discarding stale bot turn for match {MatchId}.", MatchId);
                    return;
                }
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
                ExpectedStateVersion = _state.StateVersion,
                Moves = message.Moves,
            };

            var turn = new TurnMessage(message.PlayerId, submission, isServerGenerated: true);
            await HandleTurnAsync(turn).ConfigureAwait(false);
        }

        private void HandleQuickChat(QuickChatMessage message)        {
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

        /// <summary>
        /// Tournament opening: both sides roll one die, the higher die starts and plays both
        /// dice; equal rolls are repeated. The winner's turn then begins normally.
        /// </summary>
        /// <remarks>
        /// Before this the server always started white, so the same seat moved first in every
        /// match. The opening roll is authoritative server-side (cryptographic RNG) and is
        /// published in <see cref="MatchStateDto.OpeningRoll"/> so the client can show it.
        /// </remarks>
        private async Task StartOpeningRollAsync()
        {
            _turnMovesPlayed = false;
            _state.HasRolled = false;
            _state.Dice = null;
            _state.AwaitingRoll = false;

            if (!_options.OpeningRollEnabled)
            {
                // Legacy/deterministic behaviour: white starts with a fresh roll.
                _state.Turn = CheckerColor.White;
                _state.OpeningRoll = null;
                await BeginTurnAsync().ConfigureAwait(false);
                return;
            }

            byte whiteDie = 1;
            byte blackDie = 1;
            for (var attempt = 0; attempt < 64 && whiteDie == blackDie; attempt++)
            {
                var roll = _dice.Roll();
                whiteDie = roll.Die1;
                blackDie = roll.Die2;
            }

            if (whiteDie == blackDie)
            {
                // A deterministic roller that keeps returning doubles must not hang the match;
                // fall back to alternating the starting seat.
                blackDie = (byte)(whiteDie == 6 ? 5 : whiteDie + 1);
            }

            var startingSide = whiteDie > blackDie ? CheckerColor.White : CheckerColor.Black;

            _state.Turn = startingSide;
            _state.OpeningRoll = new OpeningRollDto
            {
                WhiteDie = whiteDie,
                BlackDie = blackDie,
                StartingSide = startingSide,
            };
            _state.IsPaused = false;
            _state.StateVersion++;

            Broadcast(MatchEventKind.OpeningRolled, PlayerIdOf(startingSide), includeState: true);
            await PersistAsync().ConfigureAwait(false);

            // The opening dice are the winner's first turn: give them to the turn machinery by
            // marking the roll as done so BeginTurnAsync does not roll a fresh pair.
            await BeginTurnWithOpeningDiceAsync(whiteDie, blackDie).ConfigureAwait(false);
        }

        /// <summary>Starts the first turn using the dice produced by the opening roll.</summary>
        private async Task BeginTurnWithOpeningDiceAsync(byte lowDie, byte highDie)
        {
            _turnMovesPlayed = false;
            _state.HasRolled = false;

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            if (!_state.AutoRoll && !currentPlayer.IsBot)
            {
                // Manual mode: the starting player confirms the already published opening dice.
                _state.Dice = null;
                _state.AwaitingRoll = true;
                _state.StateVersion++;
                StartTurnTimer();
                Broadcast(MatchEventKind.AwaitingRoll, PlayerIdOf(_state.Turn), includeState: true);
                await PersistAsync().ConfigureAwait(false);
                return;
            }

            var isDouble = lowDie == highDie;
            _state.Dice = new DiceRollDto
            {
                Die1 = lowDie,
                Die2 = highDie,
                IsDouble = isDouble,
                Remaining = isDouble
                    ? new[] { lowDie, lowDie, lowDie, lowDie }
                    : new[] { lowDie, highDie },
            };
            _state.AwaitingRoll = false;
            _state.HasRolled = true;
            _state.StateVersion++;
            _state.IsPaused = false;
            StartTurnTimer();

            Broadcast(MatchEventKind.TurnStarted, null, includeState: true);
            await PersistAsync().ConfigureAwait(false);
            ScheduleTurnContinuation();
        }

        /// <summary>Confirms the published opening dice without rolling a second pair.</summary>
        private Task StartTurnWithOpeningDiceAsync()
        {
            var opening = _state.OpeningRoll;
            if (opening is null)
            {
                return Task.CompletedTask;
            }

            var isDouble = opening.WhiteDie == opening.BlackDie;
            _state.Dice = new DiceRollDto
            {
                Die1 = opening.WhiteDie,
                Die2 = opening.BlackDie,
                IsDouble = isDouble,
                Remaining = isDouble
                    ? new[] { opening.WhiteDie, opening.WhiteDie, opening.WhiteDie, opening.WhiteDie }
                    : new[] { opening.WhiteDie, opening.BlackDie },
            };
            _state.AwaitingRoll = false;
            _state.HasRolled = true;
            _state.StateVersion++;
            _state.IsPaused = false;
            StartTurnTimer();
            return PersistAsync();
        }

        private async Task BeginTurnAsync(bool allowCubeOffer = true, bool allowPreRollWindow = true)
        {
            _turnMovesPlayed = false;
            _state.HasRolled = false;

            // A bot doubles before rolling: the cube is offered on an unrolled position so no
            // dice are revealed while the opponent decides.
            if (allowCubeOffer && ShouldBotOfferNow())
            {
                await CreateCubeOfferAsync(_state.Turn).ConfigureAwait(false);
                return;
            }

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            var manualRoll = !_state.AutoRoll && !currentPlayer.IsBot;

            if (manualRoll)
            {
                // Manual mode: the side on turn must call RollDiceAsync. The turn timer still
                // runs, so stalling costs the same as stalling on a move.
                _state.Dice = null;
                _state.AwaitingRoll = true;
                _state.HasRolled = false;
                _state.StateVersion++;
                _state.IsPaused = false;
                StartTurnTimer();

                Broadcast(MatchEventKind.AwaitingRoll, PlayerIdOf(_state.Turn), includeState: true);
                await PersistAsync().ConfigureAwait(false);
                return;
            }

            _state.AwaitingRoll = false;

            // Auto-roll mode: hold a short pre-roll window for a human so the cube can still be
            // offered before the dice are seen. Without it, HasRolled is true from the first
            // moment of the turn and the player could never double.
            var current = _state.Turn == CheckerColor.White ? _white : _black;
            if (allowPreRollWindow &&
                !current.IsBot &&
                _options.PreRollCubeWindowSeconds > 0 &&
                DoublingCube.CanOffer(_state, _state.Turn))
            {
                await StartPreRollWindowAsync().ConfigureAwait(false);
                return;
            }

            await RollAndStartTurnAsync().ConfigureAwait(false);
            Broadcast(MatchEventKind.TurnStarted, null, includeState: true);

            ScheduleTurnContinuation();
        }

        /// <summary>
        /// Opens the short "double before the roll" window: the state stays pre-roll
        /// (<see cref="MatchStateDto.HasRolled"/> false, no dice) so the client may offer the
        /// cube, and the dice follow automatically unless an offer or a roll arrives first.
        /// </summary>
        private async Task StartPreRollWindowAsync()
        {
            _state.AwaitingRoll = false;
            _state.HasRolled = false;
            _state.Dice = null;
            _state.StateVersion++;
            _state.IsPaused = false;
            StartTurnTimer();

            Broadcast(MatchEventKind.AwaitingCube, PlayerIdOf(_state.Turn), includeState: true);
            SchedulePreRollRoll();
            await PersistAsync().ConfigureAwait(false);
        }

        /// <summary>Schedules the automatic roll that closes the pre-roll window.</summary>
        private void SchedulePreRollRoll()
        {
            var generation = Interlocked.Increment(ref _preRollGeneration);
            var delay = TimeSpan.FromSeconds(_options.PreRollCubeWindowSeconds);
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

                _channel.Writer.TryWrite(new PreRollWindowExpiredMessage(generation));
            });
        }

        private void CancelPreRollRoll()
        {
            Interlocked.Increment(ref _preRollGeneration);
        }

        /// <summary>Dice are rolled when the pre-roll window closes without a cube offer.</summary>
        private async Task HandlePreRollWindowExpiredAsync(PreRollWindowExpiredMessage message)
        {
            if (message.Generation != Volatile.Read(ref _preRollGeneration))
            {
                return;
            }

            if (_state.Phase != MatchPhase.Playing || _state.IsPaused || _state.AwaitingRoll)
            {
                return;
            }

            if (_state.HasRolled || _state.CubeOffer is not null || _state.Dice is not null)
            {
                return;
            }

            await RollAndStartTurnAsync().ConfigureAwait(false);
            Broadcast(MatchEventKind.TurnStarted, null, includeState: true);
            ScheduleTurnContinuation();
        }

        /// <summary>Rolls the dice and publishes the resulting position for the side on turn.</summary>
        private async Task RollAndStartTurnAsync()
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

            _state.AwaitingRoll = false;
            _state.HasRolled = true;
            _state.StateVersion++;
            _state.IsPaused = false;
            StartTurnTimer();
            var now = _clock.UtcNow;
            await _repository.SaveDiceAsync(BuildEntity(now, finished: false), die1, die2, isDouble, _shutdown.Token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles a manual roll. Rejects the call when the match auto-rolls, when it is not
        /// the caller's turn, or when the dice are already out.
        /// </summary>
        private async Task HandleRollDiceAsync(RollDiceMessage message)
        {
            var color = ColorOf(message.PlayerId);
            RequireCubePhase();
            RequireCubeVersion(message.ExpectedStateVersion);

            if (color != _state.Turn)
            {
                throw new GameException(ErrorCode.NotYourTurn, "It is not your turn.");
            }

            if (_state.IsPaused)
            {
                throw new GameException(ErrorCode.OpponentDisconnected, "Play is paused while a player is disconnected.");
            }

            if (!_state.AwaitingRoll || _state.Dice is not null)
            {
                throw new GameException(ErrorCode.RollNotRequired, "The dice are already rolled.");
            }

            if (_state.CubeOffer is not null)
            {
                throw new GameException(ErrorCode.CubeNotAllowed, "Answer the pending cube offer first.");
            }

            if (_state.OpeningRoll is not null)
            {
                await StartTurnWithOpeningDiceAsync().ConfigureAwait(false);
            }
            else
            {
                await RollAndStartTurnAsync().ConfigureAwait(false);
            }

            Broadcast(MatchEventKind.TurnStarted, null, includeState: true);

            message.Complete(CloneState());
            ScheduleTurnContinuation();
        }

        /// <summary>
        /// Handles a resignation: the opponent wins the <b>current game</b> for the current
        /// stake. In a multi-game match the match continues; the match only ends when the
        /// resignation also decides it. Allowed during play and while a cube offer is pending.
        /// </summary>
        private async Task HandleResignAsync(ResignMessage message)
        {
            var color = ColorOf(message.PlayerId);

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

            RequireCubeVersion(message.ExpectedStateVersion);

            var winner = color == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            var stake = CurrentStake();

            // A pending offer is dropped: the resigner concedes the game, not the cube.
            _state.CubeOffer = null;
            _state.StateVersion++;

            // AwardGameAsync keeps the match alive when more games are needed, so a resign in
            // a best-of match only ends the current game.
            await AwardGameAsync(winner, stake, MatchEndReason.Resignation).ConfigureAwait(false);

            message.Complete(CloneState());
        }

        /// <summary>
        /// Switches the roll mode at any point in the match. Turning auto-roll on while a
        /// manual roll is pending rolls right away so the game cannot stall.
        /// </summary>
        private async Task HandleSetAutoRollAsync(SetAutoRollMessage message)
        {
            ColorOf(message.PlayerId);
            RequireCubePhase();
            RequireCubeVersion(message.ExpectedStateVersion);

            if (_state.AutoRoll == message.AutoRoll)
            {
                message.Complete(CloneState());
                return;
            }

            _state.AutoRoll = message.AutoRoll;
            _state.StateVersion++;

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            var humanNeedsManualRoll = !_state.AutoRoll && !currentPlayer.IsBot;
            if (humanNeedsManualRoll &&
                !_state.HasRolled &&
                !_state.AwaitingRoll &&
                _state.CubeOffer is null &&
                _state.Dice is null)
            {
                CancelPreRollRoll();
                _state.AwaitingRoll = true;
                _state.StateVersion++;
                Broadcast(MatchEventKind.AwaitingRoll, PlayerIdOf(_state.Turn), includeState: true);
                message.Complete(CloneState());
                await PersistAsync().ConfigureAwait(false);
                return;
            }

            if (_state.AutoRoll &&
                _state.AwaitingRoll &&
                !_state.IsPaused &&
                _state.CubeOffer is null &&
                _state.Dice is null)
            {
                if (_state.OpeningRoll is not null)
                {
                    await StartTurnWithOpeningDiceAsync().ConfigureAwait(false);
                }
                else
                {
                    await RollAndStartTurnAsync().ConfigureAwait(false);
                }

                Broadcast(MatchEventKind.TurnStarted, null, includeState: true);
                message.Complete(CloneState());
                ScheduleTurnContinuation();
                return;
            }

            Broadcast(MatchEventKind.StateResync, message.PlayerId, includeState: true);
            message.Complete(CloneState());
        }

        private async Task FinishGameAsync(MatchOutcome outcome)
        {
            // The game is played for the cube: gammon/backgammon points are multiplied by it.
            await AwardGameAsync(outcome.Winner, outcome.Points * CurrentStake(), MatchEndReason.CheckersBorneOff).ConfigureAwait(false);
        }

        /// <summary>
        /// Awards <paramref name="points"/> to <paramref name="winner"/> and either finishes the
        /// match or resets the board and the cube for the next game. Used by a normal checker
        /// finish, a declined double and a resignation.
        /// </summary>
        private async Task AwardGameAsync(CheckerColor winner, int points, MatchEndReason gameEndReason)
        {
            if (winner == CheckerColor.None)
            {
                return;
            }

            var winnerIndex = winner == CheckerColor.White ? 0 : 1;

            // In best-of mode a game is won as a game, not as cube points: the point score is
            // kept equal to the games won so the client display can never show a score above
            // the match target while the match is still running.
            if (_state.MatchMode == MatchLengthMode.GameCount)
            {
                if (_state.GamesWon is null || _state.GamesWon.Length < 2)
                {
                    _state.GamesWon = new int[2];
                }

                _state.GamesWon[winnerIndex]++;
                _state.Score[winnerIndex] = _state.GamesWon[winnerIndex];
                _state.TargetPoints = _state.GamesToWin > 0 ? _state.GamesToWin : _state.TargetPoints;
            }
            else
            {
                _state.Score[winnerIndex] += points;
            }

            _state.CubeOffer = null;

            _state.StateVersion++;

            Broadcast(MatchEventKind.TurnApplied, null, includeState: true);

            if (MatchIsDecided(winnerIndex))
            {
                await FinishMatchAsync(winner, gameEndReason).ConfigureAwait(false);
                return;
            }

            // Next game in the same match: reset the board and the cube, loser starts.
            // Backgammon rules: the loser of a game moves first in the next one.
            var wasCrawford = _state.IsCrawfordGame;
            _state.Board = _rules.CreateInitialBoard();
            _state.Turn = winner == CheckerColor.White ? CheckerColor.Black : CheckerColor.White;
            _state.Dice = null;
            _state.HasRolled = false;
            _state.OpeningRoll = null;
            _state.CubeValue = 1;
            _state.CubeOwner = CheckerColor.None;
            _state.IsCrawfordGame = DetectCrawford(wasCrawford);
            _state.StateVersion++;

            await BeginTurnAsync().ConfigureAwait(false);
        }

        /// <summary>True when the given side has won the match under the configured rule.</summary>
        private bool MatchIsDecided(int winnerIndex)
        {
            if (_state.MatchMode == MatchLengthMode.GameCount)
            {
                return _state.GamesWon.Length > winnerIndex && _state.GamesWon[winnerIndex] >= _state.GamesToWin;
            }

            return _state.Score[winnerIndex] >= _state.TargetPoints;
        }

        /// <summary>Points the current game is played for.</summary>
        private int CurrentStake()
        {
            var value = _state.CubeOffer != null ? _state.CubeOffer.CurrentValue : _state.CubeValue;
            return value <= 0 ? 1 : value;
        }

        /// <summary>
        /// The game right after either side reaches target-1 is the Crawford game, where the
        /// cube may not be used. It is played exactly once per match.
        /// </summary>
        private bool DetectCrawford(bool wasCrawford)
        {
            if (wasCrawford)
            {
                _state.CrawfordPlayed = true;
            }

            if (_state.CrawfordPlayed)
            {
                return false;
            }

            var target = _state.TargetPoints;
            return target > 1 && (_state.Score[0] == target - 1 || _state.Score[1] == target - 1);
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

            // A pending cube offer blocks play until it is answered.
            if (_state.CubeOffer is not null)
            {
                return;
            }

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            if (currentPlayer.IsBot)
            {
                ScheduleBotTurn(currentPlayer.PlayerId, _state.Turn, isAutoPass: false);
            }
            else if (TryScheduleForcedMove(currentPlayer.PlayerId))
            {
                // A turn with exactly one legal move played itself; nothing else to do.
            }
            else if (HasNoLegalMoves())
            {
                ScheduleNoMovePass(currentPlayer.PlayerId);
            }
        }

        /// <summary>
        /// Plays a human turn automatically only when the whole turn is forced, i.e. at every
        /// step exactly one legal move exists, if the match was created with
        /// <see cref="MatchStateDto.AutoPlayForcedMoves"/>.
        /// </summary>
        /// <remarks>
        /// <b>Strict by design.</b> A bear-off is never chosen on the player's behalf while an
        /// alternative exists: with several legal moves the position carries a real decision
        /// (keep a checker, move inside the home board, hit or not), so the turn is left to the
        /// player. "Automatic collection" therefore means "nothing else can be played".
        /// </remarks>
        /// <returns>True when the turn was scheduled, so the caller must not schedule anything else.</returns>
        private bool TryScheduleForcedMove(string playerId)
        {
            if (!_state.AutoPlayForcedMoves || _state.Dice is null)
            {
                return false;
            }

            var remaining = _state.Dice.Remaining;
            if (remaining is null || remaining.Length == 0)
            {
                return false;
            }

            var moves = new List<MoveDto>();
            var board = _state.Board;
            var left = new List<byte>(remaining);

            while (left.Count > 0)
            {
                var legal = _rules.GetLegalMoves(board, _state.Turn, left);
                if (legal.Count == 0)
                {
                    break;
                }

                // Several dice entries may describe the *same* move: with dice 5 and 6 and a
                // single checker on the 1-point, "bear it off" appears twice (once per die).
                // Only genuinely different destinations count as a decision for the player.
                if (!TryPickAutoStep(legal, out var move) || move is null)
                {
                    return false;
                }

                var applied = _rules.ApplyTurn(board, _state.Turn, left, new[] { move });
                if (!applied.IsValid)
                {
                    return false;
                }

                moves.Add(move);
                board = applied.Board;
                left = new List<byte>(applied.RemainingDice);
            }

            if (moves.Count == 0)
            {
                return false;
            }

            ScheduleForcedTurn(playerId, moves.ToArray());
            return true;
        }

        /// <summary>
        /// Picks the step the server may play on the player's behalf.
        /// </summary>
        /// <remarks>
        /// Two situations are automatic:
        /// <list type="bullet">
        /// <item>every legal step bears a checker off — there is no positional decision left,
        /// only which die to spend, so collecting is safe;</item>
        /// <item>the position offers exactly one distinct move (several dice entries may
        /// describe it, e.g. dice 5 and 6 both bearing off the same single checker).</item>
        /// </list>
        /// Anything else is a real choice and is left to the player.
        /// </remarks>
        /// <returns>False when the player must decide.</returns>
        private static bool TryPickAutoStep(IReadOnlyList<MoveDto> legal, out MoveDto? move)
        {
            move = null;

            var allBearOff = true;
            for (var i = 0; i < legal.Count; i++)
            {
                if (legal[i].To != BoardStateDto.ToBorneOff)
                {
                    allBearOff = false;
                    break;
                }
            }

            if (allBearOff)
            {
                // Deterministic: spend the smallest die first so the larger one survives.
                var best = legal[0];
                for (var i = 1; i < legal.Count; i++)
                {
                    if (legal[i].Die < best.Die)
                    {
                        best = legal[i];
                    }
                }

                move = best;
                return true;
            }

            // Exactly one distinct (from, to) pair means no positional choice exists.
            var distinct = legal[0];
            for (var i = 1; i < legal.Count; i++)
            {
                if (legal[i].From != distinct.From || legal[i].To != distinct.To)
                {
                    return false;
                }
            }

            move = distinct;
            return true;
        }

        /// <summary>
        /// Feeds a single forced move through the ordinary bot-turn path so every guard and
        /// the normal validation still apply.
        /// </summary>
        private void ScheduleForcedTurn(string playerId, MoveDto[] moves)
        {
            var board = _state.Board.Clone();
            var dice = _state.Dice?.Remaining?.ToArray() ?? Array.Empty<byte>();
            var generation = Interlocked.Increment(ref _botTimerGeneration);
            var expectedVersion = _state.StateVersion;
            var clientSeq = Interlocked.Increment(ref _botClientSeq);
            var delayMs = _options.NoMovePassDelayMs;
            var token = _shutdown.Token;
            var captured = moves;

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
                    new BotTurnMessage(playerId, captured, expectedVersion, clientSeq, generation, board, dice));
            });
        }

        /// <summary>True when the side on turn is a bot with a big enough race lead to double.</summary>
        private bool ShouldBotOfferNow()
        {
            if (_state.CubeOffer is not null || !DoublingCube.CanOffer(_state, _state.Turn))
            {
                return false;
            }

            var currentPlayer = _state.Turn == CheckerColor.White ? _white : _black;
            if (!currentPlayer.IsBot)
            {
                return false;
            }

            var opponent = _state.Turn == CheckerColor.White ? _black : _white;
            var opponentConnected = _state.Turn == CheckerColor.White ? _blackConnected : _whiteConnected;

            // Never open an offer nobody can answer (opponent not seated yet).
            if (!opponent.IsBot && !opponentConnected)
            {
                return false;
            }

            // The neural-network cube adviser decides; doubling is only allowed before the
            // bot has rolled, i.e. while the board is a pre-roll position.
            var advice = _cubeAdvisor.AdviseOffer(_state.Board, _state, _state.Turn);
            return advice.ShouldOffer;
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
            var board = _state.Board.Clone();
            var dice = _state.Dice?.Remaining?.ToArray() ?? Array.Empty<byte>();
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
                    new BotTurnMessage(playerId, Array.Empty<MoveDto>(), expectedVersion, clientSeq, generation, board, dice));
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

                _channel.Writer.TryWrite(new BotTurnMessage(playerId, moves, expectedVersion, clientSeq, generation, board, dice));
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
            var score = new[] { _state.Score[0], _state.Score[1] };
            var target = _state.TargetPoints;

            // In best-of mode the point score can pass the point target, which the vectorizer
            // rejects ("away <= 0"). Stretch the target so each side still needs one point.
            var highest = Math.Max(score[0], score[1]);
            if (highest >= target)
            {
                target = highest + 1;
            }

            return new MatchStateDto
            {
                MatchId = MatchId,
                StateVersion = _state.StateVersion,
                CubeValue = _state.CubeValue,
                CubeOwner = _state.CubeOwner,
                IsCrawfordGame = _state.IsCrawfordGame,
                CrawfordPlayed = _state.CrawfordPlayed,
                Score = score,
                TargetPoints = target,
            };
        }

        private void CancelAllTimers()
        {
            CancelTurnTimer();
            CancelGraceTimer();
            CancelBotTimer();
            CancelCubeOfferTimer();
            CancelPreRollRoll();
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static bool BoardEqual(BoardStateDto left, BoardStateDto right)
        {
            if (left.Points.Length != right.Points.Length ||
                left.WhiteOnBar != right.WhiteOnBar ||
                left.BlackOnBar != right.BlackOnBar ||
                left.WhiteBorneOff != right.WhiteBorneOff ||
                left.BlackBorneOff != right.BlackBorneOff)
            {
                return false;
            }

            for (var i = 0; i < left.Points.Length; i++)
            {
                if (left.Points[i].Owner != right.Points[i].Owner ||
                    left.Points[i].Count != right.Points[i].Count)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool DiceEqual(byte[]? left, byte[] right)
        {
            if (left is null || left.Length != right.Length)
            {
                return false;
            }

            for (var i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                {
                    return false;
                }
            }

            return true;
        }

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
                CubeValue = _state.CubeValue <= 0 ? 1 : _state.CubeValue,
                CubeOwner = _state.CubeOwner,
                CubeOffer = _state.CubeOffer is null
                    ? null
                    : new CubeOfferDto
                    {
                        OfferedBy = _state.CubeOffer.OfferedBy,
                        CurrentValue = _state.CubeOffer.CurrentValue,
                        OfferedValue = _state.CubeOffer.OfferedValue,
                        DeadlineUnixMs = _state.CubeOffer.DeadlineUnixMs,
                    },
                IsCrawfordGame = _state.IsCrawfordGame,
                CrawfordPlayed = _state.CrawfordPlayed,
                MatchMode = _state.MatchMode,
                GameCount = _state.GameCount,
                GamesToWin = _state.GamesToWin,
                GamesWon = _state.GamesWon is null || _state.GamesWon.Length < 2
                    ? new int[2]
                    : new[] { _state.GamesWon[0], _state.GamesWon[1] },
                AwaitingRoll = _state.AwaitingRoll,
                HasRolled = _state.HasRolled,
                OpeningRoll = _state.OpeningRoll is null
                    ? null
                    : new OpeningRollDto
                    {
                        WhiteDie = _state.OpeningRoll.WhiteDie,
                        BlackDie = _state.OpeningRoll.BlackDie,
                        StartingSide = _state.OpeningRoll.StartingSide,
                    },
                AutoRoll = _state.AutoRoll,
                AutoPlayForcedMoves = _state.AutoPlayForcedMoves,
                TurnMovesPlayed = _turnMovesPlayed,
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
