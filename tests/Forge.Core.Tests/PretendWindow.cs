using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// The thread of a window. It runs one after the other what was posted to it, and each turn gets a context of its own, as in WPF. So a test
// can do something between two turns, as a person can.
internal static class PretendWindow {
    // Runs a step to its end on this thread. "Between" comes before each turn.
    public static T Run<T>(Func<Task<T>> step, Action between) {
        BlockingCollection<Action> turns = new();
        SynchronizationContext? before = SynchronizationContext.Current;
        try {
            SynchronizationContext.SetSynchronizationContext(new Turn(turns));
            Task<T> run = step();
            while (!run.IsCompleted) {
                Assert.True(turns.TryTake(out Action? next, TimeSpan.FromMinutes(1)), "The step did not end.");
                SynchronizationContext.SetSynchronizationContext(new Turn(turns));
                between();
                next!();
            }
            return run.GetAwaiter().GetResult();
        } finally {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private sealed class Turn(BlockingCollection<Action> turns) : SynchronizationContext {
        public override void Post(SendOrPostCallback call, object? state) => turns.Add(() => call(state));
    }
}
