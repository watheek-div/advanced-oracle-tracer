using System;
using System.IO;
using OracleTracer.Features.TracePaths;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.Core;

internal static class TracePathLocalAccessStoreSuite
{
    public static void TestFirstUseCorruptAndRestartPersistence()
    {
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue33-store-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, FileTracePathLocalAccessStore.FileName);
        try
        {
            var store = new FileTracePathLocalAccessStore(path);
            TestAssert.True(
                store.TryLoad(out bool allowed, out string? warning),
                "First use with a missing settings file should load the safe default.");
            TestAssert.True(!allowed, "Direct local access must default off on first use.");
            TestAssert.True(warning is null, "A missing settings file on first use should not warn.");
            TestAssert.True(!File.Exists(path), "Loading first-use defaults must not create a settings file.");

            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "{\"allowDirectLocalAccess\":\"yes\"}");
            var corruptStore = new FileTracePathLocalAccessStore(path);
            TestAssert.True(
                !corruptStore.TryLoad(out allowed, out warning),
                "Corrupt settings should report a load failure.");
            TestAssert.True(!allowed, "Corrupt settings must default direct local access off.");
            TestAssert.True(!string.IsNullOrWhiteSpace(warning), "Corrupt settings should provide a safe warning.");

            var saveStore = new FileTracePathLocalAccessStore(path);
            TestAssert.True(saveStore.TrySave(true, out string? saveWarning), "Saving opt-in should succeed.");
            TestAssert.True(string.IsNullOrEmpty(saveWarning), "Successful save should not warn.");

            string content = File.ReadAllText(path);
            TestAssert.Equal("{\"allowDirectLocalAccess\":true}", content);
            TestAssert.True(
                content.IndexOf("session", StringComparison.OrdinalIgnoreCase) < 0 &&
                content.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) < 0 &&
                content.IndexOf("tracefile", StringComparison.OrdinalIgnoreCase) < 0,
                "Persisted settings must contain only the explicit direct-access bool.");

            var restarted = new FileTracePathLocalAccessStore(path);
            TestAssert.True(restarted.TryLoad(out allowed, out warning), "Saved opt-in should load after restart.");
            TestAssert.True(allowed && warning is null, "Restart should restore direct local access opt-in.");

            TestAssert.True(saveStore.TrySave(false, out saveWarning), "Saving opt-out should succeed.");
            TestAssert.Equal("{\"allowDirectLocalAccess\":false}", File.ReadAllText(path));
            var restartedAfterOptOut = new FileTracePathLocalAccessStore(path);
            TestAssert.True(
                restartedAfterOptOut.TryLoad(out allowed, out warning),
                "Saved opt-out should load after restart.");
            TestAssert.True(!allowed && warning is null, "Restart should restore direct local access opt-out.");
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
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue33-store-" + Guid.NewGuid().ToString("N"));
        string readOnlyPath = Path.Combine(directory, FileTracePathLocalAccessStore.FileName);
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(readOnlyPath, "{\"allowDirectLocalAccess\":true}");
            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);

            var store = new FileTracePathLocalAccessStore(readOnlyPath);
            TestAssert.True(!store.TrySave(false, out string? saveWarning), "Saving to a read-only file should fail.");
            TestAssert.True(
                !string.IsNullOrWhiteSpace(saveWarning) &&
                saveWarning!.IndexOf("save", StringComparison.OrdinalIgnoreCase) >= 0,
                "Save failure should provide a clear warning.");
            TestAssert.True(store.TryLoad(out bool allowed, out string? loadWarning), "Existing readable setting should still load.");
            TestAssert.True(allowed && loadWarning is null, "Failed save must not corrupt the existing setting.");

            string lockedPath = Path.Combine(directory, "locked.json");
            File.WriteAllText(lockedPath, "{\"allowDirectLocalAccess\":true}");
            var lockedStore = new FileTracePathLocalAccessStore(lockedPath);
            using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                TestAssert.True(!lockedStore.TryLoad(out allowed, out loadWarning), "Inaccessible settings should report load failure.");
                TestAssert.True(!allowed, "Inaccessible settings must default direct local access off.");
                TestAssert.True(!string.IsNullOrWhiteSpace(loadWarning), "Inaccessible settings should provide a safe warning.");
            }

            string blockingFile = Path.Combine(directory, "not-a-directory");
            File.WriteAllText(blockingFile, "synthetic");
            var badPathStore = new FileTracePathLocalAccessStore(Path.Combine(blockingFile, FileTracePathLocalAccessStore.FileName));
            TestAssert.True(!badPathStore.TrySave(true, out saveWarning), "Inaccessible save parent should fail safely.");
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
