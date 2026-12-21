# Advanced Oracle Tracer

A Windows desktop tool in development for tracing selected Oracle sessions and inspecting SQL trace files.

[Open the HTML prototype](index.html) locally in a browser. It uses simulated sessions and supports basic local trace previews. The WPF application supports connecting to an Oracle database and selecting a local `.trc` file offline. Session listing, trace parsing, live tracing, and export are not yet implemented.

![Single-screen prototype with simulated sessions and SQL events](preview.png)

## Project layout

- `src/OracleTracer.Desktop` - WPF entry point, composition, views, and presentation models; builds the x64 .NET Framework 4.8 `OracleTracer.exe`.
- `src/OracleTracer.Core` - shared contracts and domain models; builds without WPF or Oracle driver dependencies.
- `src/OracleTracer.Oracle` - the pinned `Oracle.ManagedDataAccess` 19.33.0 managed driver and Oracle connection implementation; references Core only.
- `src/OracleTracer.TraceEngine` - independent trace engine library boundary with no parser features yet; references Core only.

## Build and verify

Use Windows x64 with .NET Framework 4.8 or later and the .NET 10 SDK specified in [global.json](global.json). Install the SDK on PATH or extract it into `.tools/dotnet`. The first restore requires NuGet access.

```powershell
.\build.ps1
```

This builds Release, including the offline tests, and runs the hidden `--check` startup check without opening a database connection. Add `-Run` to show the startup window. Use `-Offline` after a successful restore on the same machine. The build output is `src\OracleTracer.Desktop\bin\Release\net48\OracleTracer.exe`.

## Offline tests

The test harness uses synthetic settings and test doubles only. It does not open a database connection, read credentials, or require a network. Run it after building:

```powershell
.\tests\OracleTracer.Tests\bin\Release\net48\OracleTracer.Tests.exe
```

The tests cover service name and SID descriptors, input and injection validation, credential safety, safe error mapping, connect success and failure, cancel, timeout, disconnect, late completion cleanup, concurrent attempts, and disposal. The executable returns exit code `0` when all checks pass.

## Connection

Use **Connect** to open the connection dialog. Enter a host, port (default 1521), identifier type (Service name or SID), identifier, user name, and password. Inputs are validated and the descriptor is assembled from validated components. Credentials are used for that connection only; they are not saved, logged, or shown in errors. **Cancel** stops an in-progress attempt. **Disconnect** closes the active connection. Closing the application cancels an in-progress attempt and releases resources.

After connecting, the toolbar and footer show the database and instance identity from:

```sql
SELECT SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') FROM DUAL
```

This query uses built-in `USERENV` context and requires only `CREATE SESSION`; no additional grants are needed. Session data, refresh, filters, live tracing, and export remain unavailable until later issues. Offline `.trc` selection and `--check` continue to work without a database.

### Verification status

- Offline automated tests: run on Windows with .NET Framework 4.8; all checks pass.
- `--check` startup check: passes without a database connection.
- Live Oracle 11.2 R2 connection: **untested in this repository**. Real database connectivity, identity query results, and Oracle error codes have not been verified against a live server. Other Oracle versions are also untested.

### Manual verification checklist (authorized Oracle 11.2 environment)

Use only an authorized test environment and a least-privilege test account. Do not record real hosts, credentials, or trace data in the repository.

1. Build with `.\build.ps1` and launch with `.\build.ps1 -Run`.
2. Before connecting, select a local `.trc` file with **Open .trc** and confirm the file name appears with the parser-pending note; no database is needed.
3. Click **Connect** and confirm the dialog shows masked password input and no saved profile fields.
4. Try an empty or malformed host, port, identifier, and user name; confirm the dialog shows plain validation text and stays open.
5. Connect with the authorized account using **Service name**. Confirm the toolbar and footer show `DB_NAME (INSTANCE_NAME)`, the main button changes to **Disconnect**, and session/refresh/trace/export controls remain unavailable.
6. Disconnect, reconnect using **SID**, and confirm the identity again.
7. Enter a wrong password and confirm a safe authentication message such as `ORA-01017` appears without raw exception text or the password.
8. Enter a wrong service name or SID and an unreachable host/port in the authorized environment; confirm safe connectivity messages such as `ORA-12514`, `ORA-12505`, or a reachability message without raw details.
9. Start a connection and click **Cancel** while it is pending; confirm the UI stays responsive, returns to **Disconnected**, and can connect again.
10. If the authorized environment can simulate an unresponsive listener, confirm the attempt ends with a timeout message and the window remains responsive.
11. Close the application while connected and while a connection is pending; confirm the process exits without hanging.
12. Confirm no passwords appear in the UI, logs, trace options, or any saved file.
