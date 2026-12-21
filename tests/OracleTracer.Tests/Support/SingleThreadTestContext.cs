using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace OracleTracer.Tests.Support;

internal static class SingleThreadTestContext
{
    public static void Run(Func<Task> action, int timeoutMilliseconds = 5000)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        using var context = new PumpingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            Task task = action();
            task.ContinueWith(
                static (_, state) => ((PumpingSynchronizationContext)state!).Complete(),
                context,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            DateTime deadlineUtc = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            while (!task.IsCompleted)
            {
                int remainingMs = (int)(deadlineUtc - DateTime.UtcNow).TotalMilliseconds;
                if (remainingMs <= 0)
                {
                    throw new Exception("Timed out waiting for async test on single-threaded context.");
                }

                if (context.TryTake(out WorkItem? item, remainingMs) && item is not null)
                {
                    item.Callback(item.State);
                }
            }

            while (context.TryTake(out WorkItem? remaining, 0) && remaining is not null)
            {
                remaining.Callback(remaining.State);
            }

            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class WorkItem
    {
        public WorkItem(SendOrPostCallback callback, object? state)
        {
            Callback = callback;
            State = state;
        }

        public SendOrPostCallback Callback { get; }
        public object? State { get; }
    }

    private sealed class PumpingSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<WorkItem> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add(new WorkItem(d, state));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            d(state);

        public bool TryTake(out WorkItem? item, int timeoutMilliseconds)
        {
            if (_queue.IsCompleted)
            {
                item = null;
                return false;
            }

            try
            {
                return _queue.TryTake(out item, timeoutMilliseconds);
            }
            catch (InvalidOperationException)
            {
                item = null;
                return false;
            }
        }

        public void Complete()
        {
            try
            {
                _queue.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            Complete();
            _queue.Dispose();
        }
    }
}
