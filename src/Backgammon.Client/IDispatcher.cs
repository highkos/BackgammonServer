using System;

namespace Backgammon.Client
{
    /// <summary>
    /// Marshals callbacks onto the caller's thread. Unity passes an implementation that
    /// queues the action and drains it from <c>Update()</c>; headless clients can use
    /// <see cref="ImmediateDispatcher"/>.
    /// </summary>
    /// <remarks>
    /// This is the only seam between the client library and a UI framework. It contains
    /// no Unity types on purpose.
    /// </remarks>
    public interface IDispatcher
    {
        /// <summary>Runs <paramref name="action"/> on the target thread.</summary>
        void Post(Action action);
    }

    /// <summary>Runs the action inline on whatever thread raised the event.</summary>
    public sealed class ImmediateDispatcher : IDispatcher
    {
        public static readonly ImmediateDispatcher Instance = new ImmediateDispatcher();

        public void Post(Action action)
        {
            if (action is null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            action();
        }
    }
}
