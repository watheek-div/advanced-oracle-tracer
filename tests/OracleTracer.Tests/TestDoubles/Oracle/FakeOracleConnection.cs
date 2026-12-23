using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Sessions;

namespace OracleTracer.Tests.TestDoubles.Oracle;

internal sealed class FakeOracleConnection : IOracleDatabaseConnection
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<OracleSessionInfo>>>? _listSessionsHandler;
    private readonly Func<int, CancellationToken, Task<SessionServerSnapshot>>? _queryStateHandler;
    private readonly Func<int, int, bool, bool, CancellationToken, Task>? _enableHandler;
    private readonly Func<int, int, CancellationToken, Task>? _disableHandler;
    private readonly object _logGate = new();
    private readonly List<string> _callLog = new();

    private int _closeCount;
    private int _disposeCount;
    private int _isOpen = 1;
    private int _listSessionsCallCount;
    private int _queryStateCallCount;
    private int _enableCallCount;
    private int _disableCallCount;
    private int _activeListSessionsCount;
    private int _activeCommandCount;
    private int _maxConcurrentCommands;
    private int _disposedDuringListSessions;
    private int _disposedDuringCommand;

    public FakeOracleConnection(
        DatabaseIdentity identity,
        Func<CancellationToken, Task<IReadOnlyList<OracleSessionInfo>>>? listSessionsHandler = null,
        Func<int, CancellationToken, Task<SessionServerSnapshot>>? queryStateHandler = null,
        Func<int, int, bool, bool, CancellationToken, Task>? enableHandler = null,
        Func<int, int, CancellationToken, Task>? disableHandler = null)
    {
        Identity = identity;
        _listSessionsHandler = listSessionsHandler;
        _queryStateHandler = queryStateHandler;
        _enableHandler = enableHandler;
        _disableHandler = disableHandler;
    }

    public DatabaseIdentity Identity { get; }
    public bool IsOpen => Volatile.Read(ref _isOpen) == 1;
    public int CloseCount => Volatile.Read(ref _closeCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);
    public int ListSessionsCallCount => Volatile.Read(ref _listSessionsCallCount);
    public int QueryStateCallCount => Volatile.Read(ref _queryStateCallCount);
    public int EnableCallCount => Volatile.Read(ref _enableCallCount);
    public int DisableCallCount => Volatile.Read(ref _disableCallCount);
    public int MaxConcurrentCommands => Volatile.Read(ref _maxConcurrentCommands);
    public bool DisposedDuringListSessions => Volatile.Read(ref _disposedDuringListSessions) == 1;
    public bool DisposedDuringCommand => Volatile.Read(ref _disposedDuringCommand) == 1;

    public IReadOnlyList<string> CallLog
    {
        get
        {
            lock (_logGate)
            {
                return _callLog.ToArray();
            }
        }
    }

    public void RecordExternalEvent(string label)
    {
        lock (_logGate)
        {
            _callLog.Add(label);
        }
    }

    public async Task<IReadOnlyList<OracleSessionInfo>> ListSessionsAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _listSessionsCallCount);
        Interlocked.Increment(ref _activeListSessionsCount);
        EnterCommand("ListSessions");
        try
        {
            if (_listSessionsHandler is not null)
            {
                return await _listSessionsHandler(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Array.Empty<OracleSessionInfo>();
        }
        finally
        {
            ExitCommand();
            Interlocked.Decrement(ref _activeListSessionsCount);
        }
    }

    public async Task<SessionServerSnapshot> QuerySessionStateAsync(int sid, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _queryStateCallCount);
        EnterCommand("QueryState:" + sid.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (_queryStateHandler is not null)
            {
                return await _queryStateHandler(sid, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new SessionServerSnapshot(Identity, Array.Empty<OracleSessionStateRow>());
        }
        finally
        {
            ExitCommand();
        }
    }

    public async Task EnableSessionTraceAsync(
        int sid,
        int serialNumber,
        bool waits,
        bool binds,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _enableCallCount);
        EnterCommand(
            "Enable:" +
            sid.ToString(CultureInfo.InvariantCulture) + ":" +
            serialNumber.ToString(CultureInfo.InvariantCulture) + ":" +
            (waits ? "1" : "0") + ":" +
            (binds ? "1" : "0"));
        try
        {
            if (_enableHandler is not null)
            {
                await _enableHandler(sid, serialNumber, waits, binds, cancellationToken).ConfigureAwait(false);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ExitCommand();
        }
    }

    public async Task DisableSessionTraceAsync(int sid, int serialNumber, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _disableCallCount);
        EnterCommand(
            "Disable:" +
            sid.ToString(CultureInfo.InvariantCulture) + ":" +
            serialNumber.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (_disableHandler is not null)
            {
                await _disableHandler(sid, serialNumber, cancellationToken).ConfigureAwait(false);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ExitCommand();
        }
    }

    public void Close()
    {
        if (Volatile.Read(ref _activeListSessionsCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringListSessions, 1);
        }

        if (Volatile.Read(ref _activeCommandCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringCommand, 1);
        }

        Interlocked.Increment(ref _closeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _activeListSessionsCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringListSessions, 1);
        }

        if (Volatile.Read(ref _activeCommandCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringCommand, 1);
        }

        Interlocked.Increment(ref _disposeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    private void EnterCommand(string entry)
    {
        int active = Interlocked.Increment(ref _activeCommandCount);
        while (true)
        {
            int observed = Volatile.Read(ref _maxConcurrentCommands);
            if (active <= observed ||
                Interlocked.CompareExchange(ref _maxConcurrentCommands, active, observed) == observed)
            {
                break;
            }
        }

        lock (_logGate)
        {
            _callLog.Add(entry);
        }
    }

    private void ExitCommand() =>
        Interlocked.Decrement(ref _activeCommandCount);
}
