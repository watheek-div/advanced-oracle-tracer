using OracleTracer.Connection;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class DataSourceDescriptorSuite
{
    public static void TestServiceNameDescriptor()
    {
        string descriptor = OracleDataSourceBuilder.Build(
            OracleIdentifierKind.ServiceName,
            "db.example.test",
            1521,
            "ORCL");

        TestAssert.Equal(
            "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db.example.test)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=ORCL)))",
            descriptor);
    }

    public static void TestSidDescriptor()
    {
        string descriptor = OracleDataSourceBuilder.Build(
            OracleIdentifierKind.Sid,
            "db.example.test",
            1522,
            "TEST11G");

        TestAssert.Equal(
            "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db.example.test)(PORT=1522))(CONNECT_DATA=(SID=TEST11G)))",
            descriptor);
    }
}
