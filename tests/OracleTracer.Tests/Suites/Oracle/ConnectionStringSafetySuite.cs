using Oracle.ManagedDataAccess.Client;
using OracleTracer.Connection;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class ConnectionStringSafetySuite
{
    public static void TestPasswordStaysData()
    {
        const string password = "S3cret!Value;Pooling=true\"X";
        OracleConnectionSettings settings = SyntheticConnectionData.CreateSettings(password);
        string connectionString = settings.BuildConnectionString();

        var parsed = new OracleConnectionStringBuilder(connectionString);
        TestAssert.Equal(password, parsed.Password);
        TestAssert.Equal(false, parsed.Pooling);
        TestAssert.Equal("tester", parsed.UserID);
    }
}
