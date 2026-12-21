using System;
using OracleTracer.Connection;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Core;

internal static class InputValidationSuite
{
    public static void TestInjectionInputsRejected()
    {
        TestAssert.Throws<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test)(CONNECT_DATA=(SID=EVIL",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));

        TestAssert.Throws<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL)(SID=EVIL",
            "tester",
            "value"));

        TestAssert.Throws<ArgumentException>(() => new OracleConnectionSettings(
            "db.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester;Pooling=true",
            "value"));

        TestAssert.Throws<ArgumentException>(() => new OracleConnectionSettings(
            "db example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));

        TestAssert.Throws<ArgumentException>(() => OracleDataSourceBuilder.Build(
            OracleIdentifierKind.Sid,
            "db.example.test",
            1521,
            "TEST\n)(SID=EVIL"));
    }

    public static void TestPortValidation()
    {
        TestAssert.True(OracleInputValidator.ValidatePort(1) is null, "Port 1 should be valid.");
        TestAssert.True(OracleInputValidator.ValidatePort(65535) is null, "Port 65535 should be valid.");
        TestAssert.True(OracleInputValidator.ValidatePort(0) is not null, "Port 0 should be invalid.");
        TestAssert.True(OracleInputValidator.ValidatePort(65536) is not null, "Port 65536 should be invalid.");

        TestAssert.Throws<ArgumentOutOfRangeException>(() => new OracleConnectionSettings(
            "db.example.test",
            0,
            OracleIdentifierKind.ServiceName,
            "ORCL",
            "tester",
            "value"));
    }
}
