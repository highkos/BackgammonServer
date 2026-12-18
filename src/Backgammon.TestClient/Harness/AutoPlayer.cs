using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;

namespace Backgammon.TestClient.Harness
{
    /// <summary>
    /// Plays a <see cref="VirtualPlayer"/>'s turns automatically using the shared rule
    /// library, so scenarios can drive a whole match without a human.
    /// </summary>
    internal sealed class AutoPlayer
    {
        private readonly VirtualPlayer _player;
        private readonly IGameRules _rules = new PlaceholderGameRules();
        private readonly int _pollIntervalMs;
        private readonly System.Collections.Concurrent.ConcurrentBag<double> _latencies =
            new System.Collections.Concurrent.ConcurrentBag<double>();

        private CancellationTokenSource? _cts;
        private Task? _loop;
        private int _lastSubmittedVersion = -1;
        private int _lastCubeAnswerVersion = -1;
        private int _turnsPlayed;
        private int _cubeAnswers;

        public AutoPlayer(VirtualPlayer player, int pollIntervalMs = 15)
        {
            _player = player;
            _pollIntervalMs = pollIntervalMs;
        }

        public int TurnsPlayed => Volatile.Read(ref _turnsPlayed);

        /// <summary>How many cube offers this player has answered.</summary>
        public int CubeAnswers => Volatile.Read(ref _cubeAnswers);

        /// <summary>Round-trip time of every accepted turn submission, in milliseconds.</summary>
        public IReadOnlyCollection<double> Latencies => _latencies;

        public void Start()
        {
            if (_loop is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunAsync(_cts.Token));
        }

        public async Task StopAsync()
        {
            if (_cts is null || _loop is null)
            {
                return;
            }

            _cts.Cancel();

            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }

            _cts.Dispose();
            _cts = null;
            _loop = null;
        }

        /// <summary>Plays exactly one turn if it is this player's turn. Returns false otherwise.</summary>
        public async Task<bool> TryPlayTurnAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = _player.Snapshot;
            if (snapshot is null)
            {
                return false;
            }

            var state = snapshot.State;
            if (state.Phase != MatchPhase.Playing || state.IsPaused || state.Dice is null)
            {
                return false;
            }

            if (state.CubeOffer is not null)
            {
                return false;
            }

            var color = snapshot.YouAreWhite ? CheckerColor.White : CheckerColor.Black;            if (state.Turn != color)
            {
                return false;
            }

            var moves = ChooseTurn(state.Board, color, state.Dice.Remaining);
            await _player.Client.SubmitTurnAsync(moves.ToArray(), cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _turnsPlayed);
            return true;
        }

        /// <summary>Greedily builds a legal turn from the shared rule library.</summary>
        public IReadOnlyList<MoveDto> ChooseTurn(BoardStateDto board, CheckerColor color, IReadOnlyList<byte> dice)
        {
            var chosen = new List<MoveDto>();
            var current = board.Clone();
            var remaining = new List<byte>(dice);

            while (remaining.Count > 0)
            {
                var legal = _rules.GetLegalMoves(current, color, remaining);
                if (legal.Count == 0)
                {
                    break;
                }

                var move = legal[0];
                var result = _rules.ApplyTurn(current, color, remaining, new[] { move });
                if (!result.IsValid)
                {
                    break;
                }

                chosen.Add(move);
                current = result.Board;
                remaining = new List<byte>(result.RemainingDice);
            }

            return chosen;
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var snapshot = _player.Snapshot;
                    if (snapshot is not null)
                    {
                        var state = snapshot.State;
                        if (state.Phase == MatchPhase.Finished || state.Phase == MatchPhase.Aborted)
                        {
                            return;
                        }

                        var color = snapshot.YouAreWhite ? CheckerColor.White : CheckerColor.Black;

                        // Answer a pending cube offer addressed to this player first.
                        if (state.CubeOffer is not null &&
                            state.CubeOffer.OfferedBy != color &&
                            state.StateVersion != _lastCubeAnswerVersion)
                        {
                            _lastCubeAnswerVersion = state.StateVersion;
                            try
                            {
                                await _player.Client.RespondToDoubleAsync(accept: true, cancellationToken).ConfigureAwait(false);
                                Interlocked.Increment(ref _cubeAnswers);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                            catch (Exception ex)
                            {
                                _lastCubeAnswerVersion = -1;
                                _player.RecordClientError(ex.Message);
                            }

                            continue;
                        }

                        if (state.Turn == color &&
                            state.CubeOffer is null &&
                            !state.IsPaused &&
                            state.Dice is not null &&
                            state.StateVersion != _lastSubmittedVersion)
                        {
                            _lastSubmittedVersion = state.StateVersion;
                            var moves = ChooseTurn(state.Board, color, state.Dice.Remaining);

                            try
                            {
                                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                                await _player.Client.SubmitTurnAsync(moves.ToArray(), cancellationToken).ConfigureAwait(false);
                                _latencies.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                                Interlocked.Increment(ref _turnsPlayed);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                            catch (Exception ex)
                            {
                                // Retry on the next state version; a stale submission is expected
                                // when the server resynchronises us.
                                _lastSubmittedVersion = -1;
                                _player.RecordClientError(ex.Message);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _player.RecordClientError(ex.Message);
                }

                try
                {
                    await Task.Delay(_pollIntervalMs, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
