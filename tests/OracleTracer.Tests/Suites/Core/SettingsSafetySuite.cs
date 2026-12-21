using OracleTracer.Connection;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Core;

internal static class SettingsSafetySuite
{
    public static void TestSettingsTextOmitsPassword()
    {
        const string password = "S3cret!Value;Pooling=true\"X";
        OracleConnectionSettings settings = SyntheticConnectionData.CreateSettings(password);

        string text = settings.ToString();
        TestAssert.True(!text.Contains(password), "Password must not appear in settings text.");
        TestAssert.True(!text.Contains("Pooling"), "Connection string details must not appear in settings text.");
    }
}
