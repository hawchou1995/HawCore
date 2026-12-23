using System;
using System.Collections.Concurrent;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// Main-thread hand-off for callbacks that arrive on another thread (the config file watcher raises its
    /// events on a pool thread). The queue is drained from the game's own main-thread tick
    /// (<c>CM_PageBase.Update</c>), from every page hook and before a press - never from a thread of our own,
    /// and never by polling game state.
    /// </summary>
    internal static class MainThreadQueue
    {
        private static readonly ConcurrentQueue<Action> Pending = new ConcurrentQueue<Action>();

        internal static void Enqueue(Action action)
        {
            if (action == null) return;
            Pending.Enqueue(action);
        }

        /// <summary>Runs everything queued so far; bounded so a broken action cannot stall a frame.</summary>
        internal static void Drain()
        {
            const int budget = 8;
            for (int i = 0; i < budget; i++)
            {
                if (!Pending.TryDequeue(out Action action)) return;
                try
                {
                    action();
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce("main-thread", error);
                }
            }
        }
    }
}
