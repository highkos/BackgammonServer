using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Configuration;
using Backgammon.Server.Infrastructure;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Two-layer free-text chat throttle.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Layer 1 is a token bucket per (player, channel): it stops a single player from
    /// flooding one room. Layer 2 is a hard per-player cap over a rolling 60-second
    /// window: it stops a player from spreading the same flood across many channels.
    /// </para>
    /// <para>
    /// The limiter lives in a singleton so a reconnect does not reset the counters.
    /// </para>
    /// </remarks>
    public sealed class ChatRateLimiter
    {
        private const long WindowMs = 60_000;

        private readonly ConcurrentDictionary<string, Bucket> _buckets = new ConcurrentDictionary<string, Bucket>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Window> _windows = new ConcurrentDictionary<string, Window>(StringComparer.Ordinal);
        private readonly double _refillPerSecond;
        private readonly int _capacity;
        private readonly int _perMinute;

        public ChatRateLimiter(IOptions<ChatOptions> options)
        {
            var value = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _refillPerSecond = value.MaxMessagesPerChannelPerSecond;
            _capacity = Math.Max(1, value.ChannelBurst);
            _perMinute = Math.Max(1, value.MaxMessagesPerMinute);
        }

        /// <summary>Throws <see cref="ErrorCode.ChatRateLimited"/> when the caller must wait.</summary>
        public void Enforce(string playerId, string channelId)
        {
            if (string.IsNullOrEmpty(playerId) || string.IsNullOrEmpty(channelId))
            {
                throw new ArgumentException("playerId and channelId are required.");
            }

            var now = Environment.TickCount64;

            var bucket = _buckets.GetOrAdd(playerId + "|" + channelId, _ => new Bucket(_capacity, now));
            if (!bucket.TryTake(_capacity, _refillPerSecond, now))
            {
                throw new GameException(ErrorCode.ChatRateLimited, "You are sending messages too quickly.");
            }

            var window = _windows.GetOrAdd(playerId, _ => new Window());
            if (!window.TryTake(_perMinute, now))
            {
                throw new GameException(ErrorCode.ChatRateLimited, "You have reached the per-minute message limit.");
            }
        }

        /// <summary>Drops all state for a player. Called when the account disconnects for good.</summary>
        public void Forget(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return;
            }

            _windows.TryRemove(playerId, out _);

            var prefix = playerId + "|";
            foreach (var key in _buckets.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    _buckets.TryRemove(key, out _);
                }
            }
        }

        private sealed class Bucket
        {
            private readonly object _gate = new object();
            private double _tokens;
            private long _lastTicks;

            public Bucket(int capacity, long now)
            {
                _tokens = capacity;
                _lastTicks = now;
            }

            public bool TryTake(int capacity, double refillPerSecond, long now)
            {
                lock (_gate)
                {
                    var elapsedSeconds = (now - _lastTicks) / 1000.0;
                    _lastTicks = now;
                    _tokens = Math.Min(capacity, _tokens + (elapsedSeconds * refillPerSecond));

                    if (_tokens < 1.0)
                    {
                        return false;
                    }

                    _tokens -= 1.0;
                    return true;
                }
            }
        }

        private sealed class Window
        {
            private readonly object _gate = new object();
            private readonly Queue<long> _timestamps = new Queue<long>();

            public bool TryTake(int limit, long now)
            {
                lock (_gate)
                {
                    while (_timestamps.Count > 0 && now - _timestamps.Peek() >= WindowMs)
                    {
                        _timestamps.Dequeue();
                    }

                    if (_timestamps.Count >= limit)
                    {
                        return false;
                    }

                    _timestamps.Enqueue(now);
                    return true;
                }
            }
        }
    }
}
