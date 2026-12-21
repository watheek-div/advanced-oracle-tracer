using System;
using System.IO;
using OracleTracer.Connection;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class ErrorMappingSuite
{
    public static void TestOracleErrorMapping()
    {
        TestAssert.True(OracleConnectionErrorMapper.MapOracleNumber(1017).Contains("ORA-01017"), "Authentication error mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapOracleNumber(12514).Contains("ORA-12514"), "Service error mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapOracleNumber(12505).Contains("ORA-12505"), "SID error mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapOracleNumber(28000).Contains("locked"), "Locked account mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapOracleNumber(99999).Contains("ORA-99999"), "Fallback error mapping missing.");
    }

    public static void TestUnexpectedErrorIsSafe()
    {
        const string rawMessage = "password=S3cret!Value host=db.example.test";
        string mapped = OracleConnectionErrorMapper.ToSafeMessage(new InvalidOperationException(rawMessage));
        TestAssert.True(!mapped.Contains("S3cret"), "Mapped error must not include a password.");
        TestAssert.True(!mapped.Contains("db.example.test"), "Mapped error must not include raw endpoint details.");

        string networkMapped = OracleConnectionErrorMapper.ToSafeMessage(new IOException(rawMessage));
        TestAssert.True(!networkMapped.Contains("S3cret"), "Network error must not include a password.");
    }
}
