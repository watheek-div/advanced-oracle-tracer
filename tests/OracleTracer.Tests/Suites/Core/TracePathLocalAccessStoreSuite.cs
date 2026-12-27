using System;
using System.IO;
using OracleTracer.Connection;
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Core;

internal static class TracePathLocalAccessStoreSuite
{
    private static readonly TracePathConnectionEndpoint EndpointA =
        new("db-a.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL");

    private static readonly TracePathConnectionEndpoint EndpointB =
        new("db-a.example.test", 1521, OracleIdentifierKind.Sid, "ORCL");

    private static readonly TracePathConnectionEndpoint EndpointC =
        new("db-a.example.test", 1522, OracleIdentifierKind.ServiceName, "ORCL");

    private static readonly TracePathConnectionEndpoint EndpointD =
        new("db-b.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL");

    private static readonly TracePathConnectionEndpoint EndpointE =
        new("db-a.example.test", 1521, OracleIdentifierKind.ServiceName, "PDB1");

    public static void TestFirstUseCorruptAndRestartPersistence()
    {
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue45-store-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, FileTracePathAccessStore.FileName);
        try
        {
            var store = new FileTracePathAccessStore(path);
            TestAssert.True(
                store.TryLoad(EndpointA, out TracePathEndpointSettings loaded, out string? warning),
                "First use with a missing settings file should load the neutral unselected default.");
            TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
            TestAssert.Equal(0, loaded.Mappings.Count);
            TestAssert.True(warning is null, "A missing settings file on first use should not warn.");
            TestAssert.True(!File.Exists(path), "Loading first-use defaults must not create a settings file.");

            // Legacy global flag JSON must be rejected and never grant access.
            Directory.CreateDirectory(directory);
            const string legacyGlobalFlag = "{\"allowDirectLocalAccess\":true}";
            File.WriteAllText(path, legacyGlobalFlag);
            var legacyStore = new FileTracePathAccessStore(path);
            TestAssert.True(
                !legacyStore.TryLoad(EndpointA, out loaded, out warning),
                "Legacy global flag file must not load as valid per-endpoint settings.");
            TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
            TestAssert.Equal(0, loaded.Mappings.Count);
            TestAssert.True(!string.IsNullOrWhiteSpace(warning), "Legacy global flag rejection must return a safe warning.");
            TestAssert.Equal(legacyGlobalFlag, File.ReadAllText(path));

            // Extra secret fields must be rejected by strict schema validation.
            const string secretInjected =
                "{\"version\":2,\"endpoints\":[{\"host\":\"db-a.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"orcl\",\"mode\":\"LocalAccess\",\"mappings\":[],\"password\":\"S3cret!Value\"}]}";
            File.WriteAllText(path, secretInjected);
            TestAssert.True(!legacyStore.TryLoad(EndpointA, out loaded, out warning), "Unexpected secret field must fail validation.");
            TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
            TestAssert.True(!string.IsNullOrWhiteSpace(warning) && warning!.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Load warning must stay safe and never echo file contents.");

            // Admin share mappings in JSON must be rejected safely.
            const string adminShareJson =
                "{\"version\":2,\"endpoints\":[{\"host\":\"db-a.example.test\",\"port\":1521,\"identifierKind\":\"ServiceName\",\"databaseName\":\"orcl\",\"mode\":\"PathMapping\",\"mappings\":[{\"serverDirectory\":\"/u01/trace\",\"targetDirectory\":\"\\\\\\\\srv\\\\C$\\\\trace\"}]}]}";
            File.WriteAllText(path, adminShareJson);
            TestAssert.True(!legacyStore.TryLoad(EndpointA, out loaded, out warning), "Admin share mapping in JSON must fail validation.");
            TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);

            // Corrupt JSON stays untouched on load and yields unselected + safe warning.
            File.WriteAllText(path, "not-json");
            TestAssert.True(!legacyStore.TryLoad(EndpointA, out loaded, out warning), "Corrupt JSON should fail load.");
            TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
            TestAssert.Equal("not-json", File.ReadAllText(path));

            // Round-trip LocalAccess on EndpointA and PathMapping with confirmed mappings on EndpointB.
            var saveStore = new FileTracePathAccessStore(path);
            TestAssert.True(
                saveStore.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.LocalAccess), out string? saveWarning),
                "Saving LocalAccess for EndpointA should succeed.");
            TestAssert.True(string.IsNullOrEmpty(saveWarning), "Successful save should not warn.");

            var mapping = TracePathMapping.Create("/u01/oracle/trace", @"Z:\oracle\trace");
            TestAssert.True(
                saveStore.TrySave(EndpointB, new TracePathEndpointSettings(TracePathAccessMode.PathMapping, new[] { mapping }), out saveWarning),
                "Saving PathMapping for EndpointB should succeed.");
            TestAssert.True(string.IsNullOrEmpty(saveWarning), "Successful save should not warn.");

            string content = File.ReadAllText(path);
            TestAssert.True(
                content.IndexOf("password", StringComparison.OrdinalIgnoreCase) < 0 &&
                content.IndexOf("username", StringComparison.OrdinalIgnoreCase) < 0 &&
                content.IndexOf("connectionString", StringComparison.OrdinalIgnoreCase) < 0 &&
                content.IndexOf("allowDirectLocalAccess", StringComparison.OrdinalIgnoreCase) < 0,
                "Persisted settings must never contain credentials, connection strings, or the legacy global flag.");

            // Verify restart persistence and strict isolation across host, port, identifier type, and database name.
            var restarted = new FileTracePathAccessStore(path);
            var endpointACaseVariant = new TracePathConnectionEndpoint("DB-A.EXAMPLE.TEST", 1521, OracleIdentifierKind.ServiceName, "orcl");
            TestAssert.True(restarted.TryLoad(endpointACaseVariant, out loaded, out warning), "EndpointA should reload case-insensitively.");
            TestAssert.Equal(TracePathAccessMode.LocalAccess, loaded.Mode);
            TestAssert.Equal(0, loaded.Mappings.Count);
            TestAssert.True(warning is null, "Valid load must not warn.");

            TestAssert.True(restarted.TryLoad(EndpointB, out loaded, out warning), "EndpointB should reload independently.");
            TestAssert.Equal(TracePathAccessMode.PathMapping, loaded.Mode);
            TestAssert.Equal(1, loaded.Mappings.Count);
            TestAssert.Equal("/u01/oracle/trace", loaded.Mappings[0].NormalizedServerDirectory);
            TestAssert.Equal(@"Z:\oracle\trace", loaded.Mappings[0].NormalizedTargetDirectory);

            foreach (TracePathConnectionEndpoint unseen in new[] { EndpointC, EndpointD, EndpointE })
            {
                TestAssert.True(restarted.TryLoad(unseen, out loaded, out warning), "Unseen endpoint should load safely.");
                TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
                TestAssert.Equal(0, loaded.Mappings.Count);
                TestAssert.True(warning is null, "Unseen endpoint must not warn.");
            }

            // Switching EndpointB to LocalAccess preserves confirmed mappings for switching back, while active policy has zero mappings.
            TestAssert.True(
                restarted.TrySave(EndpointB, new TracePathEndpointSettings(TracePathAccessMode.LocalAccess, new[] { mapping }), out saveWarning),
                "Updating EndpointB mode to LocalAccess should succeed.");
            TestAssert.True(restarted.TryLoad(EndpointB, out loaded, out warning), "EndpointB should reload.");
            TestAssert.Equal(TracePathAccessMode.LocalAccess, loaded.Mode);
            TestAssert.Equal(1, loaded.Mappings.Count);
            TracePathAccessPolicy activePolicy = loaded.ToPolicy();
            TestAssert.Equal(TracePathAccessMode.LocalAccess, activePolicy.Mode);
            TestAssert.True(activePolicy.AllowDirectLocalAccess, "LocalAccess policy must enable direct local access.");
            TestAssert.Equal(0, activePolicy.Mappings.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    public static void TestUnreadableAndWriteFailureStaySafe()
    {
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue45-store-" + Guid.NewGuid().ToString("N"));
        string readOnlyPath = Path.Combine(directory, FileTracePathAccessStore.FileName);
        try
        {
            Directory.CreateDirectory(directory);
            var seedStore = new FileTracePathAccessStore(readOnlyPath);
            TestAssert.True(
                seedStore.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.LocalAccess), out _),
                "Seed settings file should save.");
            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);

            var store = new FileTracePathAccessStore(readOnlyPath);
            TestAssert.True(
                !store.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.PathMapping), out string? saveWarning),
                "Saving to a read-only file should fail.");
            TestAssert.True(
                !string.IsNullOrWhiteSpace(saveWarning) &&
                saveWarning!.IndexOf("save", StringComparison.OrdinalIgnoreCase) >= 0,
                "Save failure should provide a clear warning.");
            TestAssert.True(store.TryLoad(EndpointA, out TracePathEndpointSettings loaded, out string? loadWarning),
                "Existing readable setting should still load.");
            TestAssert.Equal(TracePathAccessMode.LocalAccess, loaded.Mode);
            TestAssert.True(loadWarning is null, "Valid read-only file should load cleanly.");
            TestAssert.Equal(1, Directory.GetFiles(directory).Length);

            string lockedPath = Path.Combine(directory, "locked.json");
            var lockedStore = new FileTracePathAccessStore(lockedPath);
            TestAssert.True(
                lockedStore.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.LocalAccess), out _),
                "Locked seed file should save.");
            using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                TestAssert.True(!lockedStore.TryLoad(EndpointA, out loaded, out loadWarning),
                    "Inaccessible settings should report load failure.");
                TestAssert.Equal(TracePathAccessMode.Unselected, loaded.Mode);
                TestAssert.True(!string.IsNullOrWhiteSpace(loadWarning), "Inaccessible settings should provide a safe warning.");

                TestAssert.True(
                    !lockedStore.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.PathMapping), out saveWarning),
                    "Saving over a locked file should fail safely.");
                TestAssert.True(!string.IsNullOrWhiteSpace(saveWarning), "Locked save should provide a safe warning.");
            }

            string blockingFile = Path.Combine(directory, "not-a-directory");
            File.WriteAllText(blockingFile, "synthetic");
            var badPathStore = new FileTracePathAccessStore(Path.Combine(blockingFile, FileTracePathAccessStore.FileName));
            TestAssert.True(
                !badPathStore.TrySave(EndpointA, new TracePathEndpointSettings(TracePathAccessMode.LocalAccess), out saveWarning),
                "Inaccessible save parent should fail safely.");
            TestAssert.True(!string.IsNullOrWhiteSpace(saveWarning), "Inaccessible save parent should provide a safe warning.");
        }
        finally
        {
            if (File.Exists(readOnlyPath))
            {
                File.SetAttributes(readOnlyPath, FileAttributes.Normal);
            }

            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
