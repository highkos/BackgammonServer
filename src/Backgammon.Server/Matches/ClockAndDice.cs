using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Backgammon.Server.Matches
{
    /// <summary>Abstraction over the wall clock so tests can control time.</summary>
    public interface IClock
    {
        DateTimeOffset UtcNow { get; }
    }

    public sealed class SystemClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Server-side dice. The client never supplies dice; it only echoes the values the
    /// server rolled. Uses a cryptographic RNG so rolls are not predictable.
    /// </summary>
    public interface IDiceRoller
    {
        (byte Die1, byte Die2) Roll();
    }

    public sealed class CryptoDiceRoller : IDiceRoller
    {
        public (byte Die1, byte Die2) Roll()
        {
            var d1 = (byte)(RandomNumberGenerator.GetInt32(6) + 1);
            var d2 = (byte)(RandomNumberGenerator.GetInt32(6) + 1);
            return (d1, d2);
        }
    }

    /// <summary>Deterministic dice source for tests.</summary>
    public sealed class FixedDiceRoller : IDiceRoller
    {
        private readonly (byte, byte)[] _sequence;
        private int _index;

        public FixedDiceRoller(params (byte Die1, byte Die2)[] sequence)
        {
            _sequence = sequence ?? throw new ArgumentNullException(nameof(sequence));
        }

        public (byte Die1, byte Die2) Roll()
        {
            if (_sequence.Length == 0)
            {
                return (3, 4);
            }

            var value = _sequence[(Interlocked.Increment(ref _index) - 1) % _sequence.Length];
            return value;
        }
    }
}
