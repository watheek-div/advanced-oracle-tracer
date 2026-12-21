using System;
using System.Threading;
using System.Threading.Tasks;

namespace OracleTracer.Connection;

internal sealed class WorkerCancellationBridge : IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _driverCts = new();
    private CancellationTokenRegistration _callerRegistration;
    private TaskCompletionSource<object?>? _cancelDone;
    private bool _completed;
    private bool _cancelRequested;

    public CancellationToken DriverToken => _driverCts.Token;

    public void Start(CancellationToken callerToken)
    {
        if (!callerToken.CanBeCanceled)
        {
            return;
        }

        _callerRegistration = callerToken.Register(
            static state => ((WorkerCancellationBridge)state!).RequestCancel(),
            this);
    }

    public void RequestCancel()
    {
        TaskCompletionSource<object?> cancelDone;
        lock (_gate)
        {
            if (_completed || _cancelRequested)
            {
                return;
            }

            _cancelRequested = true;
            cancelDone = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _cancelDone = cancelDone;
        }

        try
        {
            Task.Factory.StartNew(
                ExecuteDriverCancel,
                cancelDone,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
        catch
        {
            cancelDone.TrySetResult(null);
        }
    }

    public Task? BeginComplete()
    {
        _callerRegistration.Dispose();

        lock (_gate)
        {
            _completed = true;
            return _cancelDone?.Task;
        }
    }

    public Task CompleteAndWaitAsync() =>
        BeginComplete() ?? Task.CompletedTask;

    public void Dispose()
    {
        BeginComplete();
        _driverCts.Dispose();
    }

    private void ExecuteDriverCancel(object? state)
    {
        var done = (TaskCompletionSource<object?>)state!;
        try
        {
            _driverCts.Cancel();
        }
        catch
        {
        }
        finally
        {
            done.TrySetResult(null);
        }
    }
}
