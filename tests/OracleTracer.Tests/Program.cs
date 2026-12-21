using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Oracle.ManagedDataAccess.Client;
using OracleTracer.Connection;

namespace OracleTracer.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Run("Service name descriptor", TestServiceNameDescriptor);
        Run("SID descriptor", TestSidDescriptor);
        Run("Injection inputs are rejected", TestInjectionInputsRejected);
        Run("Port range is validated", TestPortValidation);
        Run("Settings text omits password", TestSettingsTextOmitsPassword);
        Run("Password stays data in the connection string", TestPasswordStaysData);
        Run("Oracle error numbers map to safe text", TestOracleErrorMapping);
        Run("Unexpected errors do not echo their message", TestUnexpectedErrorIsSafe);
        Run("Connect dialog creates and validates on STA", TestConnectDialogCreationAndValidation);
        RunAsync("Connect success exposes identity and disconnect disposes", TestConnectSuccess);
        RunAsync("Connection failure stays safe", TestConnectionFailure);
        RunAsync("Cancel during pending open disposes late connection", TestCancelDuringPendingOpen);
        RunAsync("Timeout during pending open disposes late connection", TestTimeoutDuringPendingOpen);
        RunAsync("Disconnect during pending open cancels and disposes late connection", TestDisconnectDuringPendingOpen);
        RunAsync("Concurrent connect reports busy", TestConcurrentConnect);
        RunAsync("Dispose while connected releases the connection", TestDisposeWhileConnected);
        RunAsync("Synchronous blocking open times out without blocking caller", TestSynchronousBlockingOpenTimesOut);
        RunAsync("Cancel during synchronous blocking open disposes late connection", TestCancelDuringSynchronousBlockingOpen);
        RunAsync("Pre-canceled token cancels without timeout", TestPreCanceledToken);
        RunAsync("Dispose does not synchronously close database connection", TestDisposeDoesNotBlockOnSynchronousClose);
        RunAsync("Connect is rejected while disconnecting", TestConnectRejectedWhileDisconnecting);

        Console.WriteLine();
        Console.WriteLine(_passed.ToString() + " passed, " + _failed.ToString() + " failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestServiceNameDescriptor()
    {
        string descriptor = OracleDataSourceBuilder.Build(
            OracleIdentifierKind.ServiceName,
            "db.example.test",
            1521,
            "ORCL");

        AssertEqual(
            "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db.example.test)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=ORCL)))",
            descriptor);
    }

    private static void TestSidDescriptor()
    {
        string descriptor = OracleDataSourceBuilder.Build(
            OracleIdentifierKind.Sid,
            "db.example.test",
            1522,
            "TEST11G");

        AssertEqual(
            "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db.example.test)(PORT=1522))(CONNECT_DATA=(SID=TEST11G)))",
            descriptor);
    }

    private static void TestInjectionInputsRejected()
    {
        AssertThrows<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test)(CONNECT_DATA=(SID=EVIL",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));

        AssertThrows<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL)(SID=EVIL",
            "tester",
            "value"));

        AssertThrows<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester;Pooling=true",
            "value"));

        AssertThrows<ArgumentException>(() => new OracleConnectionSettings(
            "db example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));

        AssertThrows<ArgumentException>(() => OracleDataSourceBuilder.Build(
            OracleIdentifierKind.Sid,
            "db.example.test",
            1521,
            "TEST\n)(SID=EVIL"));
    }

    private static void TestPortValidation()
    {
        AssertTrue(OracleInputValidator.ValidatePort(1) is null, "Port 1 should be valid.");
        AssertTrue(OracleInputValidator.ValidatePort(65535) is null, "Port 65535 should be valid.");
        AssertTrue(OracleInputValidator.ValidatePort(0) is not null, "Port 0 should be invalid.");
        AssertTrue(OracleInputValidator.ValidatePort(65536) is not null, "Port 65536 should be invalid.");

        AssertThrows<ArgumentOutOfRangeException>(() => new OracleConnectionSettings(
            "db.example.test",
            0,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));
    }

    private static void TestConnectDialogCreationAndValidation()
    {
        EnsureApplication();
        var dialog = new ConnectDialog();
        try
        {
            TextBox portBox = RequireControl<TextBox>(dialog, "PortTextBox");
            AssertEqual("1521", portBox.Text);

            ComboBox identifierKind = RequireControl<ComboBox>(dialog, "IdentifierKindComboBox");
            AssertEqual(2, identifierKind.Items.Count);
            AssertEqual(0, identifierKind.SelectedIndex);

            TextBlock databaseNameLabel = RequireControl<TextBlock>(dialog, "DatabaseNameLabel");
            identifierKind.SelectedIndex = 1;
            AssertEqual("SID", databaseNameLabel.Text);

            Button connectButton = RequireControl<Button>(dialog, "ConnectButton");
            TextBlock validationError = RequireControl<TextBlock>(dialog, "ValidationErrorTextBlock");

            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AssertEqual(Visibility.Visible, validationError.Visibility);
            AssertTrue(validationError.Text.Length > 0, "Validation error text should be shown.");
            AssertTrue(dialog.Result is null, "Invalid input must not produce settings.");

            RequireControl<TextBox>(dialog, "HostTextBox").Text = "db.example.test";
            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AssertTrue(validationError.Visibility == Visibility.Visible, "Empty database name should be rejected.");
            AssertTrue(
                validationError.Text.Contains("service", StringComparison.OrdinalIgnoreCase) ||
                validationError.Text.Contains("SID", StringComparison.OrdinalIgnoreCase),
                "Database name validation message should be shown.");
            AssertTrue(dialog.Result is null, "Invalid input must not produce settings.");
        }
        finally
        {
            dialog.Close();
        }
    }

    private static void EnsureApplication()
    {
        if (Application.Current is null)
        {
            var application = new OracleTracer.App();
            application.InitializeComponent();
        }
    }

    private static T RequireControl<T>(FrameworkElement root, string name) where T : class
    {
        object? found = root.FindName(name);
        if (found is not T control)
        {
            throw new Exception("Could not find control '" + name + "'.");
        }

        return control;
    }

    private static void TestSettingsTextOmitsPassword()
    {
        const string password = "S3cret!Value;Pooling=true\"X";
        OracleConnectionSettings settings = CreateSettings(password);

        string text = settings.ToString();
        AssertTrue(!text.Contains(password), "Password must not appear in settings text.");
        AssertTrue(!text.Contains("Pooling"), "Connection string details must not appear in settings text.");
    }

    private static void TestPasswordStaysData()
    {
        const string password = "S3cret!Value;Pooling=true\"X";
        OracleConnectionSettings settings = CreateSettings(password);
        string connectionString = settings.BuildConnectionString();

        var parsed = new OracleConnectionStringBuilder(connectionString);
        AssertEqual(password, parsed.Password);
        AssertEqual(false, parsed.Pooling);
        AssertEqual("tester", parsed.UserID);
    }

    private static void TestOracleErrorMapping()
    {
        AssertTrue(OracleConnectionErrorMapper.MapOracleNumber(1017).Contains("ORA-01017"), "Authentication error mapping missing.");
        AssertTrue(OracleConnectionErrorMapper.MapOracleNumber(12514).Contains("ORA-12514"), "Service error mapping missing.");
        AssertTrue(OracleConnectionErrorMapper.MapOracleNumber(12505).Contains("ORA-12505"), "SID error mapping missing.");
        AssertTrue(OracleConnectionErrorMapper.MapOracleNumber(28000).Contains("locked"), "Locked account mapping missing.");
        AssertTrue(OracleConnectionErrorMapper.MapOracleNumber(99999).Contains("ORA-99999"), "Fallback error mapping missing.");
    }

    private static void TestUnexpectedErrorIsSafe()
    {
        const string rawMessage = "password=S3cret!Value host=db.example.test";
        string mapped = OracleConnectionErrorMapper.ToSafeMessage(new InvalidOperationException(rawMessage));
        AssertTrue(!mapped.Contains("S3cret"), "Mapped error must not include a password.");
        AssertTrue(!mapped.Contains("db.example.test"), "Mapped error must not include raw endpoint details.");

        string networkMapped = OracleConnectionErrorMapper.ToSafeMessage(new IOException(rawMessage));
        AssertTrue(!networkMapped.Contains("S3cret"), "Network error must not include a password.");
    }

    private static async Task TestConnectSuccess()
    {
        var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "TESTINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        AssertEqual(ConnectionAttemptStatus.Success, result.Status);
        AssertTrue(coordinator.IsConnected, "Coordinator should be connected.");
        AssertEqual("TESTDB", coordinator.Identity!.DatabaseName);
        AssertEqual("TESTINST", coordinator.Identity!.InstanceName);

        await WithTimeout(coordinator.DisconnectAsync(), 2000);

        AssertTrue(!coordinator.IsConnected, "Coordinator should be disconnected.");
        AssertEqual(1, connection.DisposeCount);
        AssertEqual(1, connection.CloseCount);
    }

    private static async Task TestConnectionFailure()
    {
        var connector = new FakeOracleConnector((_, _) =>
            Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException(
                "login failed for tester with password=S3cret!Value on db.example.test")));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        AssertEqual(ConnectionAttemptStatus.Failed, result.Status);
        AssertTrue(!result.Message.Contains("S3cret"), "Failure message must not include a password.");
        AssertTrue(!result.Message.Contains("db.example.test"), "Failure message must not include raw endpoint details.");
        AssertTrue(!coordinator.IsConnected, "Coordinator should remain disconnected.");
    }

    private static async Task TestCancelDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);
        using var cancellation = new CancellationTokenSource();

        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            CreateSettings(),
            TimeSpan.FromSeconds(10),
            cancellation.Token);

        await Task.Delay(30);
        AssertTrue(coordinator.IsConnecting, "Coordinator should be connecting.");

        cancellation.Cancel();
        ConnectionAttemptResult result = await WithTimeout(connectTask, 2000);

        AssertEqual(ConnectionAttemptStatus.Canceled, result.Status);
        AssertTrue(!coordinator.IsConnected, "Cancelled attempt must not connect.");

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await WithTimeout(coordinator.PendingCleanup, 2000);

        AssertEqual(1, lateConnection.DisposeCount);
        AssertTrue(!coordinator.IsConnected, "Late completion must not leave a connection open.");
    }

    private static async Task TestTimeoutDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromMilliseconds(70), CancellationToken.None),
            2000);

        AssertEqual(ConnectionAttemptStatus.TimedOut, result.Status);
        AssertTrue(!coordinator.IsConnected, "Timed out attempt must not connect.");

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await WithTimeout(coordinator.PendingCleanup, 2000);

        AssertEqual(1, lateConnection.DisposeCount);
        AssertTrue(!coordinator.IsConnected, "Late completion after timeout must not leak.");
    }

    private static async Task TestDisconnectDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        await Task.Delay(30);
        await WithTimeout(coordinator.DisconnectAsync(), 2000);

        ConnectionAttemptResult result = await WithTimeout(connectTask, 2000);
        AssertEqual(ConnectionAttemptStatus.Canceled, result.Status);

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await WithTimeout(coordinator.PendingCleanup, 2000);

        AssertEqual(1, lateConnection.DisposeCount);
        AssertTrue(!coordinator.IsConnected, "Disconnect must prevent late connection use.");
    }

    private static async Task TestConcurrentConnect()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        Task<ConnectionAttemptResult> firstTask = coordinator.ConnectAsync(
            CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        await Task.Delay(30);
        ConnectionAttemptResult secondResult = await coordinator.ConnectAsync(
            CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        AssertEqual(ConnectionAttemptStatus.Busy, secondResult.Status);

        coordinator.Cancel();
        ConnectionAttemptResult firstResult = await WithTimeout(firstTask, 2000);
        AssertEqual(ConnectionAttemptStatus.Canceled, firstResult.Status);

        source.TrySetCanceled();
        await WithTimeout(coordinator.PendingCleanup, 2000);
    }

    private static async Task TestDisposeWhileConnected()
    {
        var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "TESTINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        AssertEqual(ConnectionAttemptStatus.Success, result.Status);

        coordinator.Dispose();

        AssertTrue(!coordinator.IsConnected, "Disposed coordinator must not report connected.");
        await WithTimeout(coordinator.PendingCleanup, 2000);

        AssertEqual(1, connection.DisposeCount);
    }

    private static async Task TestSynchronousBlockingOpenTimesOut()
    {
        using var release = new ManualResetEventSlim(false);
        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new SynchronouslyBlockingConnector(lateConnection, release, 5000);
        using var coordinator = new ConnectionCoordinator(connector);

        var stopwatch = Stopwatch.StartNew();
        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(
                CreateSettings(),
                TimeSpan.FromMilliseconds(120),
                CancellationToken.None),
            2000);
        stopwatch.Stop();

        AssertEqual(ConnectionAttemptStatus.TimedOut, result.Status);
        AssertTrue(stopwatch.ElapsedMilliseconds < 1500, "ConnectAsync must not block on a synchronous open.");
        AssertTrue(connector.WaitForOpenStart(2000), "OpenAsync should start on a background thread.");
        AssertTrue(!coordinator.IsConnected, "Timed out attempt must not connect.");

        release.Set();
        await WithTimeout(coordinator.PendingCleanup, 3000);

        AssertEqual(1, connector.OpenCallCount);
        AssertEqual(1, lateConnection.DisposeCount);
        AssertTrue(!coordinator.IsConnected, "Late completion after timeout must not leak.");
    }

    private static async Task TestCancelDuringSynchronousBlockingOpen()
    {
        using var release = new ManualResetEventSlim(false);
        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new SynchronouslyBlockingConnector(lateConnection, release, 5000);
        using var coordinator = new ConnectionCoordinator(connector);
        using var cancellation = new CancellationTokenSource();

        var stopwatch = Stopwatch.StartNew();
        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            CreateSettings(),
            TimeSpan.FromSeconds(10),
            cancellation.Token);

        AssertTrue(connector.WaitForOpenStart(2000), "OpenAsync should start on a background thread.");
        cancellation.Cancel();

        ConnectionAttemptResult result = await WithTimeout(connectTask, 2000);
        stopwatch.Stop();

        AssertEqual(ConnectionAttemptStatus.Canceled, result.Status);
        AssertTrue(stopwatch.ElapsedMilliseconds < 1500, "Cancel must return while the open call is synchronously blocked.");
        AssertTrue(!coordinator.IsConnected, "Cancelled attempt must not connect.");

        release.Set();
        await WithTimeout(coordinator.PendingCleanup, 3000);

        AssertEqual(1, lateConnection.DisposeCount);
        AssertTrue(!coordinator.IsConnected, "Late completion after cancel must not leak.");
    }

    private static async Task TestPreCanceledToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var connection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(
                CreateSettings(),
                TimeSpan.FromMilliseconds(50),
                cancellation.Token),
            2000);

        AssertEqual(ConnectionAttemptStatus.Canceled, result.Status);
        AssertTrue(!coordinator.IsConnected, "Pre-canceled attempt must not connect.");

        await WithTimeout(coordinator.PendingCleanup, 2000);
        AssertEqual(1, connection.DisposeCount);
    }

    private static async Task TestDisposeDoesNotBlockOnSynchronousClose()
    {
        using var releaseClose = new ManualResetEventSlim(false);
        var connection = new BlockingCloseConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            releaseClose,
            5000);
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        AssertEqual(ConnectionAttemptStatus.Success, result.Status);

        var stopwatch = Stopwatch.StartNew();
        coordinator.Dispose();
        stopwatch.Stop();

        AssertTrue(stopwatch.ElapsedMilliseconds < 1500, "Dispose must not synchronously close the database connection.");
        AssertTrue(!coordinator.IsConnected, "Disposed coordinator must not report connected.");

        releaseClose.Set();
        await WithTimeout(coordinator.PendingCleanup, 3000);

        AssertEqual(1, connection.CloseCount);
        AssertEqual(1, connection.DisposeCount);
    }

    private static async Task TestConnectRejectedWhileDisconnecting()
    {
        using var releaseClose = new ManualResetEventSlim(false);
        var connection = new BlockingCloseConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            releaseClose,
            5000);
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        AssertEqual(ConnectionAttemptStatus.Success, result.Status);

        Task firstDisconnect = coordinator.DisconnectAsync();
        AssertTrue(coordinator.IsDisconnecting, "Disconnect should be marked in progress.");
        AssertTrue(!coordinator.IsConnected, "Disconnecting coordinator must not report connected.");

        ConnectionAttemptResult connectResult = await WithTimeout(
            coordinator.ConnectAsync(CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        AssertEqual(ConnectionAttemptStatus.Busy, connectResult.Status);

        Task secondDisconnect = coordinator.DisconnectAsync();
        releaseClose.Set();

        await WithTimeout(firstDisconnect, 3000);
        await WithTimeout(secondDisconnect, 3000);

        AssertTrue(!coordinator.IsDisconnecting, "Disconnecting state should clear after close completes.");
        AssertEqual(1, connection.DisposeCount);
    }

    private static OracleConnectionSettings CreateSettings(string password = "S3cret!Value") =>
        new("db.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL", "tester", password);

    private static async Task<T> WithTimeout<T>(Task<T> task, int milliseconds)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(milliseconds));
        if (!ReferenceEquals(completed, task))
        {
            throw new Exception("Timed out waiting for task.");
        }

        return await task;
    }

    private static async Task WithTimeout(Task task, int milliseconds)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(milliseconds));
        if (!ReferenceEquals(completed, task))
        {
            throw new Exception("Timed out waiting for task.");
        }

        await task;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private static void RunAsync(string name, Func<Task> test) =>
        Run(name, () => test().GetAwaiter().GetResult());

    private static void AssertEqual<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception("Expected '" + expected + "' but got '" + actual + "'.");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new Exception("Expected " + typeof(TException).Name + ".");
    }
}

internal sealed class FakeOracleConnector : IOracleConnector
{
    private readonly Func<OracleConnectionSettings, CancellationToken, Task<IOracleDatabaseConnection>> _handler;

    public FakeOracleConnector(Func<OracleConnectionSettings, CancellationToken, Task<IOracleDatabaseConnection>> handler)
    {
        _handler = handler;
    }

    public Task<IOracleDatabaseConnection> OpenAsync(OracleConnectionSettings settings, CancellationToken cancellationToken) =>
        _handler(settings, cancellationToken);
}

internal sealed class SynchronouslyBlockingConnector : IOracleConnector
{
    private readonly IOracleDatabaseConnection _connection;
    private readonly ManualResetEventSlim _release;
    private readonly ManualResetEventSlim _started = new(false);
    private readonly int _boundedWaitMilliseconds;
    private int _openCallCount;

    public SynchronouslyBlockingConnector(
        IOracleDatabaseConnection connection,
        ManualResetEventSlim release,
        int boundedWaitMilliseconds)
    {
        _connection = connection;
        _release = release;
        _boundedWaitMilliseconds = boundedWaitMilliseconds;
    }

    public int OpenCallCount => Volatile.Read(ref _openCallCount);

    public bool WaitForOpenStart(int milliseconds) => _started.Wait(milliseconds);

    public Task<IOracleDatabaseConnection> OpenAsync(
        OracleConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _openCallCount);
        _started.Set();
        _release.Wait(_boundedWaitMilliseconds);
        return Task.FromResult(_connection);
    }
}

internal sealed class BlockingCloseConnection : IOracleDatabaseConnection
{
    private readonly ManualResetEventSlim _releaseClose;
    private readonly int _boundedWaitMilliseconds;
    private int _closeCount;
    private int _disposeCount;
    private int _isOpen = 1;

    public BlockingCloseConnection(
        DatabaseIdentity identity,
        ManualResetEventSlim releaseClose,
        int boundedWaitMilliseconds)
    {
        Identity = identity;
        _releaseClose = releaseClose;
        _boundedWaitMilliseconds = boundedWaitMilliseconds;
    }

    public DatabaseIdentity Identity { get; }
    public bool IsOpen => Volatile.Read(ref _isOpen) == 1;
    public int CloseCount => Volatile.Read(ref _closeCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public void Close()
    {
        Interlocked.Increment(ref _closeCount);
        _releaseClose.Wait(_boundedWaitMilliseconds);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }
}

internal sealed class FakeOracleConnection : IOracleDatabaseConnection
{
    private int _closeCount;
    private int _disposeCount;
    private int _isOpen = 1;

    public FakeOracleConnection(DatabaseIdentity identity)
    {
        Identity = identity;
    }

    public DatabaseIdentity Identity { get; }
    public bool IsOpen => Volatile.Read(ref _isOpen) == 1;
    public int CloseCount => Volatile.Read(ref _closeCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public void Close()
    {
        Interlocked.Increment(ref _closeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }
}
