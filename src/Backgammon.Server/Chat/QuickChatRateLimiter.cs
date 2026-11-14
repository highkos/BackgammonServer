using System;
using System.Collections.Concurrent;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Per-player, per-match quick-chat throttle. Lives in a singleton so a reconnect
    /// does not reset the counters.
    /// </summary>
    public sealed class QuickChatRateLimiter
    {
        private readonly ConcurrentDictionary<string, State> _states = new ConcurrentDictionary<string, State>(StringComparer.Ordinal);
        private readonly ChatOptions _options;

        public QuickChatRateLimiter(IOptions<ChatOptions> options)
        {
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        }

        public void Enforce(string playerId, string matchId)
        {
            var key = playerId + "|" + matchId;
            var state = _states.GetOrAdd(key, _ => new State());
            var now = Environment.TickCount64;

            lock (state)
            {
                if (now - state.LastTicks < _options.MinIntervalMs)
                {
                    throw new GameException(ErrorCode.RateLimited, "Please wait before sending another message.");
                }

                if (state.Count >= _options.MaxPerMatch)
                {
                    throw new GameException(ErrorCode.RateLimited, "Quick-chat limit for this match reached.");
                }

                state.Count++;
                state.LastTicks = now;
            }
        }

        public void ForgetMatch(string matchId)
        {
            var suffix = "|" + matchId;
            foreach (var key in _states.Keys)
            {
                if (key.EndsWith(suffix, StringComparison.Ordinal))
                {
                    _states.TryRemove(key, out _);
                }
            }
        }

        private sealed class State
        {
            public int Count { get; set; }

            public long LastTicks { get; set; }
        }
    }
}
