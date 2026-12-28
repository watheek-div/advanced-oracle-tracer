using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OracleTracer.Connection;
using OracleTracer.Features.Connection;
using OracleTracer.Features.TracePaths;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class LastConnectionProfileSuite
{
    private const string SyntheticPasswordOne = "S3cret!FirstOnly";
    private const string SyntheticPasswordTwo = "S3cret!SecondOnly";

    private static OracleConnectionSettings MakeServiceSettings(
        string host = "db.example.test",
        int port = 1521,
        string database = "ORCL",
        string user = "tester",
        string password = SyntheticPasswordOne) =>
        new(host, port, OracleIdentifierKind.ServiceName, database, user, password);

    private static OracleConnectionSettings MakeSidSettings(
        string host = "sid-db.example.test",
        int port = 1522,
        string database = "SIDSAMPLE",
        string user = "sid_user",
        string password = SyntheticPasswordTwo) =>
        new(host, port, OracleIdentifierKind.Sid, database, user, password);

    public static void TestFirstUseDefaultsAndProfileValidation()
    {
        WithTempDirectory(directory =>
        {
            string missingPath = Path.Combine(directory, FileLastConnectionProfileStore.FileName);
            var store = new FileLastConnectionProfileStore(missingPath);
            TestAssert.True(store.Load() is null, "Missing profile file must return null.");
            TestAssert.True(
                !string.Equals(FileLastConnectionProfileStore.FileName, FileTracePathAccessStore.FileName, StringComparison.OrdinalIgnoreCase),
                "Last connection profile file must stay separate from trace-path preferences.");

            var firstUseVm = new ConnectDialogViewModel();
            TestAssert.Equal(string.Empty, firstUseVm.InitialHost);
            TestAssert.Equal(ConnectDialogViewModel.DefaultPortText, firstUseVm.InitialPortText);
            TestAssert.Equal(0, firstUseVm.SelectedIdentifierIndex);
            TestAssert.Equal(ConnectDialogViewModel.ServiceNameOption, firstUseVm.DatabaseNameLabel);
            TestAssert.Equal(string.Empty, firstUseVm.InitialDatabaseName);
            TestAssert.Equal(string.Empty, firstUseVm.InitialUsername);
            TestAssert.Equal(ConnectField.Host, firstUseVm.InitialFocusField);

            TestAssert.True(!LastConnectionProfile.TryCreate("bad host;x=1", 1521, OracleIdentifierKind.ServiceName, "ORCL", "tester", out _), "Invalid host must be rejected.");
            TestAssert.True(!LastConnectionProfile.TryCreate("db.example.test", 0, OracleIdentifierKind.ServiceName, "ORCL", "tester", out _), "Port 0 must be rejected.");
            TestAssert.True(!LastConnectionProfile.TryCreate("db.example.test", 65536, OracleIdentifierKind.ServiceName, "ORCL", "tester", out _), "Port above 65535 must be rejected.");
            TestAssert.True(!LastConnectionProfile.TryCreate("db.example.test", 1521, (OracleIdentifierKind)99, "ORCL", "tester", out _), "Invalid identifier kind must be rejected.");
            TestAssert.True(!LastConnectionProfile.TryCreate("db.example.test", 1521, OracleIdentifierKind.Sid, "bad/name", "tester", out _), "Invalid database name must be rejected.");
            TestAssert.True(!LastConnectionProfile.TryCreate("db.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL", string.Empty, out _), "Empty user name must be rejected.");

            string[] propertyNames = typeof(LastConnectionProfile)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            string[] expectedProperties = { "DatabaseName", "Host", "IdentifierKind", "Port", "Username" };
            TestAssert.Equal(string.Join(",", expectedProperties), string.Join(",", propertyNames));

            OracleConnectionSettings settings = MakeServiceSettings(password: "S3cret!NeverPersist\"");
            LastConnectionProfile profile = LastConnectionProfile.FromConnectionSettings(settings);
            string text = profile.ToString();
            TestAssert.True(!text.Contains("NeverPersist"), "Profile text must not contain a password.");
            TestAssert.True(text.IndexOf("Pooling", StringComparison.OrdinalIgnoreCase) < 0, "Profile text must not contain connection string details.");
        });
    }

    public static void TestFileStoreRoundTripsBothIdentifierTypesWithoutSecrets()
    {
        WithTempDirectory(directory =>
        {
            string path = Path.Combine(directory, FileLastConnectionProfileStore.FileName);
            var writer = new FileLastConnectionProfileStore(path);

            LastConnectionProfile serviceProfile = LastConnectionProfile.FromConnectionSettings(
                MakeServiceSettings(host: "DbOne.Example.Test", port: 1521, database: "AppSvc", user: "AppUser"));
            TestAssert.True(writer.TrySave(serviceProfile), "Saving service name profile should succeed.");

            string serviceJson = File.ReadAllText(path);
            AssertNoSecretsOrExtraFields(serviceJson, SyntheticPasswordOne);

            LastConnectionProfile? loadedService = new FileLastConnectionProfileStore(path).Load();
            TestAssert.True(loadedService is not null, "Restarted store should restore service name profile.");
            AssertProfileMatches(serviceProfile, loadedService!);

            LastConnectionProfile sidProfile = LastConnectionProfile.FromConnectionSettings(
                MakeSidSettings(host: "DbTwo.Example.Test", port: 1529, database: "SidDb", user: "SidUser"));
            TestAssert.True(writer.TrySave(sidProfile), "Saving SID profile should replace previous profile.");

            string sidJson = File.ReadAllText(path);
            AssertNoSecretsOrExtraFields(sidJson, SyntheticPasswordTwo);
            TestAssert.True(sidJson.IndexOf("DbOne.Example.Test", StringComparison.Ordinal) < 0, "Single profile must replace previous host.");

            LastConnectionProfile? loadedSid = new FileLastConnectionProfileStore(path).Load();
            TestAssert.True(loadedSid is not null, "Restarted store should restore SID profile.");
            AssertProfileMatches(sidProfile, loadedSid!);

            File.WriteAllText(path, sidJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            LastConnectionProfile? loadedWithBom = new FileLastConnectionProfileStore(path).Load();
            TestAssert.True(loadedWithBom is not null, "UTF-8 BOM valid JSON should still load cleanly.");
            AssertProfileMatches(sidProfile, loadedWithBom!);
        });
    }

    public static void TestFileStoreToleratesCorruptInvalidAndUnwritableStorage()
    {
        WithTempDirectory(directory =>
        {
            string path = Path.Combine(directory, FileLastConnectionProfileStore.FileName);
            var store = new FileLastConnectionProfileStore(path);

            string[] invalidPayloads =
            {
                string.Empty,
                "   \r\n  ",
                "{not json",
                "[]",
                "null",
                "{}",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"} trailing",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\"}",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\",\"password\":\"S3cret!\"}",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\",\"__type\":\"Evil\"}",
                "{\"host\":\"db.example.test\",\"host\":\"other.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test\",\"port\":\"1521\",\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test\",\"port\":1521.5,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test\",\"port\":70000,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"TnsName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test;x=1\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                "{\"host\":\"db.example.test\",\"port\":1521,\"identifierKind\":\"serviceName\",\"databaseName\":\"ORCL\",\"username\":\"tester\"}",
                new string('a', 17 * 1024)
            };

            foreach (string payload in invalidPayloads)
            {
                File.WriteAllText(path, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                TestAssert.True(store.Load() is null, "Invalid payload must be rejected safely: " + (payload.Length > 40 ? payload.Substring(0, 40) : payload));
            }

            File.WriteAllBytes(path, new byte[] { 0xFF, 0xFE, 0x00, 0x00 });
            TestAssert.True(store.Load() is null, "Invalid UTF-8 bytes must be rejected safely.");

            File.WriteAllBytes(path, new byte[] { 0xEF, 0xBB, 0xBF });
            TestAssert.True(store.Load() is null, "BOM-only file must be rejected safely.");

            string unwritableDir = Path.Combine(directory, "as-directory");
            Directory.CreateDirectory(unwritableDir);
            LastConnectionProfile sample = LastConnectionProfile.FromConnectionSettings(MakeServiceSettings());
            TestAssert.True(!new FileLastConnectionProfileStore(unwritableDir).TrySave(sample), "Directory target must fail TrySave safely.");
            TestAssert.True(new FileLastConnectionProfileStore(unwritableDir).Load() is null, "Directory target must return null from Load.");

            string fileAsParent = Path.Combine(directory, "parent-file");
            File.WriteAllText(fileAsParent, "x");
            string impossibleChild = Path.Combine(fileAsParent, FileLastConnectionProfileStore.FileName);
            TestAssert.True(!new FileLastConnectionProfileStore(impossibleChild).TrySave(sample), "File parent path must fail TrySave safely.");

            string readOnlyPath = Path.Combine(directory, "readonly-last-connection.json");
            var readOnlyStore = new FileLastConnectionProfileStore(readOnlyPath);
            TestAssert.True(readOnlyStore.TrySave(sample), "Initial write before read-only check should succeed.");
            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
            try
            {
                LastConnectionProfile replacement = LastConnectionProfile.FromConnectionSettings(MakeSidSettings());
                TestAssert.True(!readOnlyStore.TrySave(replacement), "Read-only target must return false without throwing.");
                LastConnectionProfile? preserved = readOnlyStore.Load();
                TestAssert.True(preserved is not null, "Existing read-only profile must remain readable.");
                AssertProfileMatches(sample, preserved!);
            }
            finally
            {
                File.SetAttributes(readOnlyPath, FileAttributes.Normal);
            }
        });
    }

    public static void TestMainViewModelSuccessOnlyReplacementAndRestartPersistence()
    {
        SingleThreadTestContext.Run(async () =>
        {
            // Default MainViewModel constructors must stay isolated in memory.
            var defaultConnector = new FakeOracleConnector((_, _) =>
                Task.FromResult<IOracleDatabaseConnection>(new FakeOracleConnection(new DatabaseIdentity("DB1", "INST1"))));
            using (var firstDefault = new MainViewModel(defaultConnector))
            {
                ConnectionAttemptResult connected = await TestWait.WithTimeout(
                    firstDefault.ConnectAsync(MakeServiceSettings(), TimeSpan.FromSeconds(2)),
                    2000);
                TestAssert.Equal(ConnectionAttemptStatus.Success, connected.Status);
                await TestWait.WithTimeout(firstDefault.LastRefreshTask, 2000);
            }

            using (var secondDefault = new MainViewModel(defaultConnector))
            {
                TestAssert.True(secondDefault.LoadLastConnectionProfile() is null, "Default constructors must not share or persist real user profiles.");
            }

            string directory = Path.Combine(Path.GetTempPath(), "aot-issue50-vm-" + Guid.NewGuid().ToString("N"));
            try
            {
                string path = Path.Combine(directory, FileLastConnectionProfileStore.FileName);
                Func<OracleConnectionSettings, CancellationToken, Task<IOracleDatabaseConnection>> handler = (_, _) =>
                    Task.FromResult<IOracleDatabaseConnection>(new FakeOracleConnection(new DatabaseIdentity("DB1", "INST1")));
                var connector = new FakeOracleConnector((settings, ct) => handler(settings, ct));

                OracleConnectionSettings firstSettings = MakeServiceSettings(host: "first.example.test", port: 1521, database: "FIRSTSVC", user: "first_user", password: SyntheticPasswordOne);
                OracleConnectionSettings secondSettings = MakeSidSettings(host: "second.example.test", port: 1522, database: "SECONDSID", user: "second_user", password: SyntheticPasswordTwo);

                using (var vm = new MainViewModel(connector, lastConnectionProfileStore: new FileLastConnectionProfileStore(path)))
                {
                    TestAssert.True(vm.LoadLastConnectionProfile() is null, "First use must have no saved profile.");

                    ConnectionAttemptResult ok1 = await TestWait.WithTimeout(vm.ConnectAsync(firstSettings, TimeSpan.FromSeconds(2)), 2000);
                    TestAssert.Equal(ConnectionAttemptStatus.Success, ok1.Status);
                    await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                    AssertNoSecretsOrExtraFields(File.ReadAllText(path), SyntheticPasswordOne);

                    // Already connected attempt must not replace saved profile.
                    ConnectionAttemptResult already = await TestWait.WithTimeout(vm.ConnectAsync(secondSettings, TimeSpan.FromSeconds(2)), 2000);
                    TestAssert.Equal(ConnectionAttemptStatus.AlreadyConnected, already.Status);
                    AssertProfileMatches(LastConnectionProfile.FromConnectionSettings(firstSettings), vm.LoadLastConnectionProfile()!);

                    await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);

                    // Failed attempt must leave saved profile intact.
                    handler = (_, _) => Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException("failed"));
                    ConnectionAttemptResult failed = await TestWait.WithTimeout(vm.ConnectAsync(secondSettings, TimeSpan.FromSeconds(2)), 2000);
                    TestAssert.Equal(ConnectionAttemptStatus.Failed, failed.Status);
                    AssertProfileMatches(LastConnectionProfile.FromConnectionSettings(firstSettings), vm.LoadLastConnectionProfile()!);

                    // Canceled attempt (plus overlapping Busy attempt) must leave saved profile intact.
                    var cancelTcs = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
                    handler = (_, _) => cancelTcs.Task;
                    Task<ConnectionAttemptResult> pendingCancel = vm.ConnectAsync(secondSettings, TimeSpan.FromSeconds(10));
                    TestAssert.True(vm.IsConnectionBusy, "Connect attempt should enter busy state.");
                    ConnectionAttemptResult busy = await TestWait.WithTimeout(vm.ConnectAsync(secondSettings, TimeSpan.FromSeconds(2)), 2000);
                    TestAssert.Equal(ConnectionAttemptStatus.Busy, busy.Status);
                    vm.CancelConnect();
                    ConnectionAttemptResult canceled = await TestWait.WithTimeout(pendingCancel, 2000);
                    cancelTcs.TrySetCanceled();
                    TestAssert.Equal(ConnectionAttemptStatus.Canceled, canceled.Status);
                    AssertProfileMatches(LastConnectionProfile.FromConnectionSettings(firstSettings), vm.LoadLastConnectionProfile()!);

                    // Timed out attempt must leave saved profile intact.
                    var timeoutTcs = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
                    handler = (_, _) => timeoutTcs.Task;
                    ConnectionAttemptResult timedOut = await TestWait.WithTimeout(vm.ConnectAsync(secondSettings, TimeSpan.FromMilliseconds(70)), 2000);
                    timeoutTcs.TrySetCanceled();
                    TestAssert.Equal(ConnectionAttemptStatus.TimedOut, timedOut.Status);
                    AssertProfileMatches(LastConnectionProfile.FromConnectionSettings(firstSettings), vm.LoadLastConnectionProfile()!);

                    // Successful SID connection replaces the single saved profile.
                    handler = (_, _) => Task.FromResult<IOracleDatabaseConnection>(new FakeOracleConnection(new DatabaseIdentity("DB2", "INST2")));
                    ConnectionAttemptResult ok2 = await TestWait.WithTimeout(vm.ConnectAsync(secondSettings, TimeSpan.FromSeconds(2)), 2000);
                    TestAssert.Equal(ConnectionAttemptStatus.Success, ok2.Status);
                    await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                    AssertNoSecretsOrExtraFields(File.ReadAllText(path), SyntheticPasswordTwo);
                }

                // Restart simulation: fresh MainViewModel and store must restore saved SID profile without auto-connecting.
                using var restarted = new MainViewModel(connector, lastConnectionProfileStore: new FileLastConnectionProfileStore(path));
                TestAssert.True(!restarted.IsConnected, "Restart must not connect automatically.");
                LastConnectionProfile? restored = restarted.LoadLastConnectionProfile();
                TestAssert.True(restored is not null, "Restart must restore the last successful connection profile.");
                AssertProfileMatches(LastConnectionProfile.FromConnectionSettings(secondSettings), restored!);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });
    }

    public static void TestUnwritableOrThrowingStoreDoesNotBlockConnections()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "aot-issue50-unwritable-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                var connector = new FakeOracleConnector((_, _) =>
                    Task.FromResult<IOracleDatabaseConnection>(new FakeOracleConnection(new DatabaseIdentity("DB1", "INST1"))));

                using (var unwritableVm = new MainViewModel(connector, lastConnectionProfileStore: new FileLastConnectionProfileStore(directory)))
                {
                    ConnectionAttemptResult result = await TestWait.WithTimeout(
                        unwritableVm.ConnectAsync(MakeServiceSettings(), TimeSpan.FromSeconds(2)),
                        2000);
                    TestAssert.Equal(ConnectionAttemptStatus.Success, result.Status);
                    TestAssert.True(unwritableVm.IsConnected, "Unwritable storage must not block connecting.");
                    TestAssert.True(unwritableVm.LoadLastConnectionProfile() is null, "Unwritable storage must return null safely on load.");
                    await TestWait.WithTimeout(unwritableVm.LastRefreshTask, 2000);
                }

                using var throwingVm = new MainViewModel(connector, lastConnectionProfileStore: new ThrowingProfileStore());
                TestAssert.True(throwingVm.LoadLastConnectionProfile() is null, "Throwing store load must return null safely.");
                ConnectionAttemptResult throwingResult = await TestWait.WithTimeout(
                    throwingVm.ConnectAsync(MakeSidSettings(), TimeSpan.FromSeconds(2)),
                    2000);
                TestAssert.Equal(ConnectionAttemptStatus.Success, throwingResult.Status);
                TestAssert.True(throwingVm.IsConnected, "Throwing store save must not block connecting.");
                await TestWait.WithTimeout(throwingVm.LastRefreshTask, 2000);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });
    }

    public static void TestConnectDialogPrefillPasswordFocusAndHintOnSta()
    {
        WpfStaHost.EnsureApplication();

        var firstUse = new ConnectDialog();
        try
        {
            TextBox hostBox = WpfStaHost.RequireControl<TextBox>(firstUse, "HostTextBox");
            TextBox portBox = WpfStaHost.RequireControl<TextBox>(firstUse, "PortTextBox");
            ComboBox kindCombo = WpfStaHost.RequireControl<ComboBox>(firstUse, "IdentifierKindComboBox");
            TextBlock dbLabel = WpfStaHost.RequireControl<TextBlock>(firstUse, "DatabaseNameLabel");
            TextBox dbBox = WpfStaHost.RequireControl<TextBox>(firstUse, "DatabaseNameTextBox");
            TextBox userBox = WpfStaHost.RequireControl<TextBox>(firstUse, "UsernameTextBox");
            PasswordBox passwordBox = WpfStaHost.RequireControl<PasswordBox>(firstUse, "PasswordInput");
            TextBlock hint = WpfStaHost.RequireControl<TextBlock>(firstUse, "DialogHintTextBlock");

            TestAssert.Equal(string.Empty, hostBox.Text);
            TestAssert.Equal("1521", portBox.Text);
            TestAssert.Equal(0, kindCombo.SelectedIndex);
            TestAssert.Equal("Service name", dbLabel.Text);
            TestAssert.Equal(string.Empty, dbBox.Text);
            TestAssert.Equal(string.Empty, userBox.Text);
            TestAssert.Equal(string.Empty, passwordBox.Password);
            TestAssert.True(hint.Text.IndexOf("last successful", StringComparison.OrdinalIgnoreCase) >= 0, "Hint must describe remembering last successful connection details.");
            TestAssert.True(hint.Text.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0, "Hint must clarify the password is not remembered.");
            TestAssert.True(hint.Text.IndexOf("11g", StringComparison.OrdinalIgnoreCase) < 0 && hint.Text.IndexOf("19c", StringComparison.OrdinalIgnoreCase) < 0, "Hint must avoid fixed Oracle version text.");
            TestAssert.True(hint.Text.IndexOf("are not saved", StringComparison.OrdinalIgnoreCase) < 0, "Hint must no longer say details are not saved.");

            firstUse.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            TestAssert.True(ReferenceEquals(FocusManager.GetFocusedElement(firstUse), hostBox), "First use must focus Host.");
        }
        finally
        {
            firstUse.Close();
        }

        LastConnectionProfile serviceProfile = LastConnectionProfile.FromConnectionSettings(MakeServiceSettings());
        var serviceDialog = new ConnectDialog(serviceProfile);
        try
        {
            TextBox hostBox = WpfStaHost.RequireControl<TextBox>(serviceDialog, "HostTextBox");
            TextBox portBox = WpfStaHost.RequireControl<TextBox>(serviceDialog, "PortTextBox");
            ComboBox kindCombo = WpfStaHost.RequireControl<ComboBox>(serviceDialog, "IdentifierKindComboBox");
            TextBlock dbLabel = WpfStaHost.RequireControl<TextBlock>(serviceDialog, "DatabaseNameLabel");
            TextBox dbBox = WpfStaHost.RequireControl<TextBox>(serviceDialog, "DatabaseNameTextBox");
            TextBox userBox = WpfStaHost.RequireControl<TextBox>(serviceDialog, "UsernameTextBox");
            PasswordBox passwordBox = WpfStaHost.RequireControl<PasswordBox>(serviceDialog, "PasswordInput");
            Button connectButton = WpfStaHost.RequireControl<Button>(serviceDialog, "ConnectButton");
            TextBlock errorText = WpfStaHost.RequireControl<TextBlock>(serviceDialog, "ValidationErrorTextBlock");

            TestAssert.Equal(serviceProfile.Host, hostBox.Text);
            TestAssert.Equal("1521", portBox.Text);
            TestAssert.Equal(0, kindCombo.SelectedIndex);
            TestAssert.Equal("Service name", dbLabel.Text);
            TestAssert.Equal(serviceProfile.DatabaseName, dbBox.Text);
            TestAssert.Equal(serviceProfile.Username, userBox.Text);
            TestAssert.Equal(string.Empty, passwordBox.Password);

            serviceDialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            TestAssert.True(ReferenceEquals(FocusManager.GetFocusedElement(serviceDialog), passwordBox), "Restored service name profile must focus Password.");

            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, errorText.Visibility);
            TestAssert.Equal("Enter the password.", errorText.Text);
            TestAssert.True(serviceDialog.Result is null, "Empty password must not produce settings.");
        }
        finally
        {
            serviceDialog.Close();
        }

        LastConnectionProfile sidProfile = LastConnectionProfile.FromConnectionSettings(MakeSidSettings());
        var sidDialog = new ConnectDialog(sidProfile);
        try
        {
            var content = (FrameworkElement)sidDialog.Content;
            TextBox hostBox = WpfStaHost.RequireControl<TextBox>(sidDialog, "HostTextBox");
            TextBox portBox = WpfStaHost.RequireControl<TextBox>(sidDialog, "PortTextBox");
            ComboBox kindCombo = WpfStaHost.RequireControl<ComboBox>(sidDialog, "IdentifierKindComboBox");
            TextBlock dbLabel = WpfStaHost.RequireControl<TextBlock>(sidDialog, "DatabaseNameLabel");
            TextBox dbBox = WpfStaHost.RequireControl<TextBox>(sidDialog, "DatabaseNameTextBox");
            TextBox userBox = WpfStaHost.RequireControl<TextBox>(sidDialog, "UsernameTextBox");
            PasswordBox passwordBox = WpfStaHost.RequireControl<PasswordBox>(sidDialog, "PasswordInput");

            TestAssert.Equal(sidProfile.Host, hostBox.Text);
            TestAssert.Equal("1522", portBox.Text);
            TestAssert.Equal(1, kindCombo.SelectedIndex);
            TestAssert.Equal("SID", dbLabel.Text);
            TestAssert.Equal(sidProfile.DatabaseName, dbBox.Text);
            TestAssert.Equal(sidProfile.Username, userBox.Text);
            TestAssert.Equal(string.Empty, passwordBox.Password);

            sidDialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            TestAssert.True(ReferenceEquals(FocusManager.GetFocusedElement(sidDialog), passwordBox), "Restored SID profile must focus Password.");

            content.Measure(new Size(sidDialog.Width, double.PositiveInfinity));
            content.Arrange(new Rect(0, 0, sidDialog.Width, content.DesiredSize.Height));
            content.UpdateLayout();
            WpfStaHost.PumpDispatcher();
            TestAssert.True(hostBox.ActualHeight > 0 && Math.Abs(passwordBox.ActualHeight - hostBox.ActualHeight) <= 1.0,
                "Dialog input layout must remain aligned with restored SID profile.");
        }
        finally
        {
            sidDialog.Close();
        }
    }

    private static void AssertProfileMatches(LastConnectionProfile expected, LastConnectionProfile actual)
    {
        TestAssert.Equal(expected.Host, actual.Host);
        TestAssert.Equal(expected.Port, actual.Port);
        TestAssert.Equal(expected.IdentifierKind, actual.IdentifierKind);
        TestAssert.Equal(expected.DatabaseName, actual.DatabaseName);
        TestAssert.Equal(expected.Username, actual.Username);
    }

    private static void AssertNoSecretsOrExtraFields(string json, string secretPassword)
    {
        TestAssert.True(json.IndexOf(secretPassword, StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must never contain password values.");
        TestAssert.True(json.IndexOf("\"password\"", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must never contain a password field.");
        TestAssert.True(json.IndexOf("connectionString", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must never contain connection strings.");
        TestAssert.True(json.IndexOf("Pooling", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must never contain driver options.");
        TestAssert.True(json.IndexOf("__type", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must never emit serializer type metadata.");
    }

    private static void WithTempDirectory(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue50-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class ThrowingProfileStore : ILastConnectionProfileStore
    {
        public LastConnectionProfile? Load() => throw new IOException("simulated read failure");

        public bool TrySave(LastConnectionProfile profile) => throw new IOException("simulated write failure");
    }
}
