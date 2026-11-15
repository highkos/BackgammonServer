using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Server.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Spectator
{
    /// <summary>
    /// Delays every match event by <see cref="SpectatorOptions.BroadcastDelayMs"/> before
    /// handing it to spectators.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The delay is the whole anti-cheat story for spectating: a spectator must never know
    /// more about the current turn than the players do, otherwise a spectator in a voice
    /// call with a player becomes an oracle. The delay is validated at startup to be at
    /// least one turn long.
    /// </para>
    /// <para>
    /// Each event gets its own <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; nothing
    /// blocks a thread and nothing is queued behind a slow spectator.
    /// </para>
    /// </remarks>
    public sealed class SpectatorBroadcastService : IDisposable
    {
        private readonly SpectatorGroupRegistry _groups;
        private readonly SpectatorOptions _options;
        private readonly ILogger<SpectatorBroadcastService> _log;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, byte> _ended = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private bool _disposed;

        public SpectatorBroadcastService(
            SpectatorGroupRegistry groups,
            IOptions<SpectatorOptions> options,
            ILogger<SpectatorBroadcastService> log)
        {
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public int DelayMs => _options.BroadcastDelayMs;

        /// <summary>Queues a match event for delayed delivery to the match's spectators.</summary>
        public void Enqueue(MatchEventDto matchEvent)
        {
            if (matchEvent is null || string.IsNullOrEmpty(matchEvent.MatchId) || _disposed || !_options.Enabled)
            {
                return;
            }

            if (_groups.CountFor(matchEvent.MatchId) == 0)
            {
                return;
            }

            var payload = new SpectatorEventDto
            {
                MatchId = matchEvent.MatchId,
                Kind = matchEvent.Kind,
                StateVersion = matchEvent.StateVersion,
                State = matchEvent.State,
                EmitAtUnixMs = DateTimeOffset.UtcNow.AddMilliseconds(_options.BroadcastDelayMs).ToUnixTimeMilliseconds(),
            };

            _ = Task.Run(() => DeliverAsync(payload, matchEvent));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shutdown.Cancel();
            _shutdown.Dispose();
        }

        private async Task DeliverAsync(SpectatorEventDto payload, MatchEventDto source)
        {
            try
            {
                if (_options.BroadcastDelayMs > 0)
                {
                    await Task.Delay(_options.BroadcastDelayMs, _shutdown.Token).ConfigureAwait(false);
                }

                _groups.Broadcast(payload.MatchId, receiver => receiver.OnSpectatorEvent(payload));

                if (source.Kind == MatchEventKind.MatchFinished || source.Kind == MatchEventKind.MatchAborted)
                {
                    EndMatch(payload.MatchId, source);
                }
            }
            catch (OperationCanceledException)
            {
                // Server is shutting down.
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to deliver spectator event for match {MatchId}.", payload.MatchId);
            }
        }

        private void EndMatch(string matchId, MatchEventDto source)
        {
            if (!_ended.TryAdd(matchId, 0))
            {
                return;
            }

            var state = source.State;
            var ended = new SpectatorMatchEndedDto
            {
                MatchId = matchId,
                Winner = state?.Winner ?? CheckerColor.None,
                EndReason = state?.EndReason ?? MatchEndReason.None,
                Score = state?.Score ?? Array.Empty<int>(),
            };

            _groups.Broadcast(matchId, receiver => receiver.OnSpectatorMatchEnded(ended));
            _groups.RemoveMatch(matchId);
        }
    }
}
