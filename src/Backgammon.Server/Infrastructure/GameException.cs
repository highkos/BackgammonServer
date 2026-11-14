using System;
using System.Collections.Concurrent;
using System.Threading;
using Backgammon.Contracts.Protocol;

namespace Backgammon.Server.Infrastructure
{
    /// <summary>
    /// A failure that is safe to report to the client. The message is short,
    /// non-localised and never contains a stack trace or server internals.
    /// </summary>
    public sealed class GameException : Exception
    {
        public GameException(ErrorCode code, string message)
            : base(message)
        {
            Code = code;
        }

        public GameException(ErrorCode code, string message, Exception innerException)
            : base(message, innerException)
        {
            Code = code;
        }

        public ErrorCode Code { get; }

        public ErrorInfo ToErrorInfo(string? correlationId = null)
        {
            return ErrorInfo.Create(Code, Message, correlationId);
        }
    }

    /// <summary>
    /// Fixed-window token bucket, one bucket per key. Used to bound hub call rate per
    /// connection. Not a security boundary on its own; it exists to stop accidental
    /// or malicious floods from saturating the match channels.
    /// </summary>
    public sealed class TokenBucketRateLimiter
    {
        private readonly ConcurrentDictionary<string, Bucket> _buckets = new ConcurrentDictionary<string, Bucket>();
        private readonly int _capacity;
        private readonly double _refillPerSecond;

        public TokenBucketRateLimiter(int callsPerSecond, int burst)
        {
            if (callsPerSecond <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(callsPerSecond));
            }

            _capacity = Math.Max(1, burst);
            _refillPerSecond = callsPerSecond;
        }

        public bool TryAcquire(string key)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            var bucket = _buckets.GetOrAdd(key, _ => new Bucket(_capacity));
            return bucket.TryTake(_capacity, _refillPerSecond);
        }

        public void Forget(string key)
        {
            _buckets.TryRemove(key, out _);
        }

        private sealed class Bucket
        {
            private readonly object _gate = new object();
            private double _tokens;
            private long _lastTicks;

            public Bucket(int capacity)
            {
                _tokens = capacity;
                _lastTicks = Environment.TickCount64;
            }

            public bool TryTake(int capacity, double refillPerSecond)
            {
                lock (_gate)
                {
                    var now = Environment.TickCount64;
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
    }

    /// <summary>Monotonic, thread-safe sequence source for server-generated client sequences.</summary>
    public sealed class SequenceGenerator
    {
        private long _value;

        public long Next()
        {
            return Interlocked.Increment(ref _value);
        }
    }
}
