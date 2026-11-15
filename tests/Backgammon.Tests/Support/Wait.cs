using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Backgammon.Tests.Support
{
    /// <summary>Polling helpers so tests never depend on a fixed sleep.</summary>
    internal static class Wait
    {
        public static async Task UntilAsync(Func<bool> condition, string because, int timeoutMs = 10000)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (condition())
                {
                    return;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            throw new TimeoutException("Timed out after " + timeoutMs + " ms waiting until " + because + ".");
        }

        public static async Task UntilAsync(Func<Task<bool>> condition, string because, int timeoutMs = 10000)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (await condition().ConfigureAwait(false))
                {
                    return;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            throw new TimeoutException("Timed out after " + timeoutMs + " ms waiting until " + because + ".");
        }
    }
}
