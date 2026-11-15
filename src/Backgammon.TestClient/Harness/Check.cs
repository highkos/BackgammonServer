using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Backgammon.TestClient.Harness
{
    /// <summary>Thrown when a scenario assertion fails.</summary>
    internal sealed class CheckFailedException : Exception
    {
        public CheckFailedException(string message)
            : base(message)
        {
        }
    }

    /// <summary>Minimal assertion helpers so scenarios read as a checklist.</summary>
    internal static class Check
    {
        public static void True(bool condition, string message)
        {
            if (!condition)
            {
                throw new CheckFailedException(message);
            }
        }

        public static void False(bool condition, string message)
        {
            True(!condition, message);
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new CheckFailedException(message + " (expected: " + expected + ", actual: " + actual + ")");
            }
        }

        public static void NotEqual<T>(T unexpected, T actual, string message)
        {
            if (EqualityComparer<T>.Default.Equals(unexpected, actual))
            {
                throw new CheckFailedException(message + " (value was unexpectedly " + unexpected + ")");
            }
        }

        public static void NotNull(object? value, string message)
        {
            if (value is null)
            {
                throw new CheckFailedException(message);
            }
        }

        public static void LessThan(TimeSpan limit, TimeSpan actual, string message)
        {
            if (actual >= limit)
            {
                throw new CheckFailedException(
                    message + " (took " + actual.TotalMilliseconds.ToString("F0") + " ms, limit " +
                    limit.TotalMilliseconds.ToString("F0") + " ms)");
            }
        }
    }

    /// <summary>Per-scenario logging and notes.</summary>
    internal sealed class ScenarioContext
    {
        private readonly Action<string> _write;
        private readonly List<string> _notes = new List<string>();

        public ScenarioContext(string name, Action<string> write)
        {
            Name = name;
            _write = write;
        }

        public string Name { get; }

        public IReadOnlyList<string> Notes => _notes;

        public void Log(string message)
        {
            _write("      " + message);
        }

        public void Note(string message)
        {
            _notes.Add(message);
            _write("    - " + message);
        }
    }

    /// <summary>Outcome of one scenario.</summary>
    internal sealed class ScenarioResult
    {
        public ScenarioResult(string name, bool passed, TimeSpan duration, string? failure, IReadOnlyList<string> notes)
        {
            Name = name;
            Passed = passed;
            Duration = duration;
            Failure = failure;
            Notes = notes;
        }

        public string Name { get; }

        public bool Passed { get; }

        public TimeSpan Duration { get; }

        public string? Failure { get; }

        public IReadOnlyList<string> Notes { get; }
    }

    /// <summary>A runnable scenario.</summary>
    internal sealed class Scenario
    {
        public Scenario(string name, string description, Func<ScenarioContext, Task> run, TimeSpan? timeout = null)
        {
            Name = name;
            Description = description;
            Run = run;
            Timeout = timeout ?? TimeSpan.FromMinutes(5);
        }

        public string Name { get; }

        public string Description { get; }

        public Func<ScenarioContext, Task> Run { get; }

        public TimeSpan Timeout { get; }
    }
}
