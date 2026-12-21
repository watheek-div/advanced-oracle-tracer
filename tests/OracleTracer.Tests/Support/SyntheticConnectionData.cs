using OracleTracer.Connection;

namespace OracleTracer.Tests.Support;

internal static class SyntheticConnectionData
{
    public static OracleConnectionSettings CreateSettings(string password = "S3cret!Value") =>
        new("db.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL", "tester", password);
}
