using System;
using OracleTracer.Tests.Suites.Core;
using OracleTracer.Tests.Suites.Desktop;
using OracleTracer.Tests.Suites.Oracle;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var runner = new TestRunner();

        runner.Add("Service name descriptor", DataSourceDescriptorSuite.TestServiceNameDescriptor);
        runner.Add("SID descriptor", DataSourceDescriptorSuite.TestSidDescriptor);
        runner.Add("Injection inputs are rejected", InputValidationSuite.TestInjectionInputsRejected);
        runner.Add("Port range is validated", InputValidationSuite.TestPortValidation);
        runner.Add("Settings text omits password", SettingsSafetySuite.TestSettingsTextOmitsPassword);
        runner.Add("Password stays data in the connection string", ConnectionStringSafetySuite.TestPasswordStaysData);
        runner.Add("Oracle error numbers map to safe text", ErrorMappingSuite.TestOracleErrorMapping);
        runner.Add("Unexpected errors do not echo their message", ErrorMappingSuite.TestUnexpectedErrorIsSafe);
        runner.Add("Connect dialog creates and validates on STA", ConnectDialogStaSuite.TestConnectDialogCreationAndValidation);
        runner.AddAsync("Connect success exposes identity and disconnect disposes", ConnectionLifecycleSuite.TestConnectSuccess);
        runner.AddAsync("Connection failure stays safe", ConnectionLifecycleSuite.TestConnectionFailure);
        runner.AddAsync("Cancel during pending open disposes late connection", ConnectionLifecycleSuite.TestCancelDuringPendingOpen);
        runner.AddAsync("Timeout during pending open disposes late connection", ConnectionLifecycleSuite.TestTimeoutDuringPendingOpen);
        runner.AddAsync("Disconnect during pending open cancels and disposes late connection", ConnectionLifecycleSuite.TestDisconnectDuringPendingOpen);
        runner.AddAsync("Concurrent connect reports busy", ConnectionLifecycleSuite.TestConcurrentConnect);
        runner.AddAsync("Dispose while connected releases the connection", ConnectionLifecycleSuite.TestDisposeWhileConnected);
        runner.AddAsync("Synchronous blocking open times out without blocking caller", ConnectionLifecycleSuite.TestSynchronousBlockingOpenTimesOut);
        runner.AddAsync("Cancel during synchronous blocking open disposes late connection", ConnectionLifecycleSuite.TestCancelDuringSynchronousBlockingOpen);
        runner.AddAsync("Pre-canceled token cancels without timeout", ConnectionLifecycleSuite.TestPreCanceledToken);
        runner.AddAsync("Dispose does not synchronously close database connection", ConnectionLifecycleSuite.TestDisposeDoesNotBlockOnSynchronousClose);
        runner.AddAsync("Connect is rejected while disconnecting", ConnectionLifecycleSuite.TestConnectRejectedWhileDisconnecting);

        return runner.RunAll();
    }
}
