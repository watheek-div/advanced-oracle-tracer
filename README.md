# Advanced Oracle Tracer

A Windows desktop tool in development for tracing selected Oracle sessions and inspecting SQL trace files.

[Open the HTML prototype](docs/prototype/index.html) locally in a browser. It uses simulated sessions and supports basic local trace previews. The WPF application supports connecting to an Oracle database, listing/searching/filtering/refreshing user sessions, session trace-path resolution/mapping, and opening/parsing local `.trc` files offline without logging in. Live tracing, trace control, and export are not yet implemented.

![Single-screen prototype with simulated sessions and SQL events](docs/prototype/preview.png)

## Project layout

- `src/OracleTracer.Desktop` - WPF entry point, composition, views, and presentation models; builds the x64 .NET Framework 4.8 `OracleTracer.exe`.
- `src/OracleTracer.Core` - shared contracts and domain models; builds without WPF or Oracle driver dependencies.
- `src/OracleTracer.Oracle` - the pinned `Oracle.ManagedDataAccess` 19.33.0 managed driver and Oracle connection implementation; references Core only.
- `src/OracleTracer.TraceEngine` - independent trace engine library with streaming `TraceParser` (`Feed`/`Flush`), trace-path resolution/validation, incremental tail reader, and offline read-only `.trc` loader; references Core only.
- `tests/OracleTracer.Tests` - dependency-free offline test executable with Core, Oracle, and Desktop suites and reusable synthetic test doubles.
- `docs/architecture.md` - actual project dependencies, responsibilities, extension points, and offline versus live Oracle limits.
- `docs/design-guidelines.md` - single-screen, plain-text status/counts, keyboard access, and resizing rules.
- `docs/prototype/` - unchanged HTML prototype and preview image.

## Build and verify

Use Windows x64 with .NET Framework 4.8 or later and the .NET 10 SDK specified in [global.json](global.json). Install the SDK on PATH or extract it into `.tools/dotnet`. The first restore requires NuGet access.

```powershell
.\build.ps1
```

This builds Release, including the offline tests, and runs the hidden `--check` startup check without opening a database connection. Add `-Run` to show the startup window. Use `-Offline` after a successful restore on the same machine. The build output is `src\OracleTracer.Desktop\bin\Release\net48\OracleTracer.exe`.

## Offline tests

The test harness uses synthetic settings and test doubles only. It does not open a database connection, read credentials, or require a network. Run every offline test after building with this single command:

```powershell
.\tests\OracleTracer.Tests\bin\Release\net48\OracleTracer.Tests.exe
```

The runner runs all 93 checks (the existing 83 checks plus 10 offline trace loading, view-model, stale-result, and STA binding checks), including the separate WPF STA checks and the non-UI Core/Oracle/TraceEngine checks, prints `PASS`/`FAIL` lines, and returns exit code `0` only when every check passes (nonzero on any failure). Suites live under `Suites/Core`, `Suites/Oracle`, `Suites/TraceEngine`, and `Suites/Desktop`; reusable test doubles live under `TestDoubles`.

The tests cover service name and SID descriptors, input and injection validation, credential safety, safe error mapping (connection and session queries including `ORA-00942`/`ORA-01031`), connect success and failure, cancel, timeout, disconnect, late completion cleanup, concurrent attempts, blocking open/close/session-query behavior, deferred disposal race safety, missing process data, search and status filters, counts, empty results, SID reuse, instance mismatch, selection changes during refresh, stale refresh after disconnect/reconnect, offline `.trc` selection preservation, and STA control bindings.

## Offline versus live Oracle limitations

- **Offline:** automated tests, the `--check` startup smoke check, and the browser prototype never contact a database or network. Tests use synthetic values; `--check` instantiates driver objects and lays out the main window without opening a connection. **Open .trc** (`Ctrl+O`) requires no Oracle login or database connection and reads the selected trace file strictly read-only from byte 0 off the UI thread, parses it incrementally in memory without logging or persisting contents, supports cancellation, search/filtering, bind/wait/error/raw inspection, and copyable text; selecting a file on a mapped drive or UNC path may still access its backing network share.
- **Live Oracle:** real connection attempts use the bundled `Oracle.ManagedDataAccess` 19.33.0 driver against the stated Oracle 11g R2 target, run the `USERENV` identity query (requires `CREATE SESSION`), and then query local-instance user sessions from `V$SESSION` with `LEFT JOIN V$PROCESS` (requires read privileges on `SYS.V_$SESSION` and `SYS.V_$PROCESS`, or `SELECT_CATALOG_ROLE`). Live connectivity, identity/session query results, and real Oracle error codes are untested in this repository; verify them with the manual checklist below in an authorized environment. Live tracing, trace control, and export remain unimplemented.

See [docs/architecture.md](docs/architecture.md) for the full dependency and limitation details.

## Connection

Use **Connect** to open the connection dialog. Enter a host, port (default 1521), identifier type (Service name or SID), identifier, user name, and password. Inputs are validated and the descriptor is assembled from validated components. Credentials are used for that connection only; they are not saved, logged, or shown in errors. **Cancel** stops an in-progress attempt. **Disconnect** closes the active connection. Closing the application cancels an in-progress attempt and releases resources.

After connecting, the toolbar and footer show the database and instance identity from:

```sql
SELECT SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') FROM DUAL
```

This query uses built-in `USERENV` context and requires only `CREATE SESSION`; no additional grants are needed for connecting itself.

## Session listing and read permissions

Once connected (and when clicking **Refresh** or pressing `F5`), the application executes this read-only Oracle 11g R2 compatible local-instance query for user sessions only:

```sql
SELECT s.SID, s.SERIAL#, s.USERNAME, s.MACHINE, s.PROGRAM, s.STATUS, s.SQL_ID, s.SQL_TRACE, p.TRACEFILE
FROM V$SESSION s
LEFT JOIN V$PROCESS p ON s.PADDR = p.ADDR
WHERE s.TYPE = 'USER'
ORDER BY s.SID, s.SERIAL#
```

- `LEFT JOIN V$PROCESS` keeps user sessions even when a matching process row or `TRACEFILE` is missing (`—` is displayed in the **Trace file** column).
- Selection is restored across refreshes by connected database/instance identity + `SID` + `SERIAL#` using the latest user selection at refresh completion. Selection is cleared when a session disappears, a `SID` is reused with a new `SERIAL#`, a filter hides it, or the connection disconnects.
- Search filters loaded rows by `SID`, `SERIAL#`, username, machine, program, status, SQL ID, SQL trace state, or trace file path (`Ctrl+F` focuses session search when no trace events are loaded). The status dropdown filters by `V$SESSION.STATUS` values (`Active`, `Inactive`, `Killed`, `Cached`, `Sniped`, and `Blocked`); it does not query `BLOCKING_SESSION` for lock-wait detection.
- **Required read permissions:** `V$SESSION` and `V$PROCESS` are public synonyms, so granting directly on `V$SESSION` fails with `ORA-02030`. Grant `SELECT` on the underlying fixed views (preferred least privilege) or grant `SELECT_CATALOG_ROLE`:

```sql
GRANT SELECT ON SYS.V_$SESSION TO <user>;
GRANT SELECT ON SYS.V_$PROCESS TO <user>;
```

Without these grants Oracle typically reports `ORA-00942` (or `ORA-01031`), which the UI displays as a safe plain-text error message. Live tracing, trace control, and export remain unavailable until later issues. Offline `.trc` opening/parsing and `--check` continue to work without a database.

### Verification status

- Offline automated tests: compile and run via `.\build.ps1` and `.\tests\OracleTracer.Tests\bin\Release\net48\OracleTracer.Tests.exe` (coordinator/local runner verifies results).
- `--check` startup check: runs via `.\build.ps1` without a database connection.
- Live Oracle 11.2 R2 connection and session listing: **untested in this repository**. Real database connectivity, identity/session query results, and Oracle error codes have not been verified against a live server. Other Oracle versions are also untested.

### Manual verification checklist (authorized Oracle 11.2 environment)

Use only an authorized test environment and a least-privilege test account. Do not record real hosts, credentials, or trace data in the repository.

1. Build with `.\build.ps1` and launch with `.\build.ps1 -Run`.
2. Before connecting, open a local synthetic `.trc` file with **Open .trc** (`Ctrl+O`) and confirm ordered events, elapsed with units, rows (missing vs zero), bind metadata/values, wait/error details, raw records, search/filtering, and cancellation work with no database connection.
3. Click **Connect** and confirm the dialog shows masked password input and no saved profile fields.
4. Try an empty or malformed host, port, identifier, and user name; confirm the dialog shows plain validation text and stays open.
5. Connect with an authorized account that has `CREATE SESSION` **without** `SELECT` on `SYS.V_$SESSION`/`SYS.V_$PROCESS`; confirm the connection succeeds (`DB_NAME (INSTANCE_NAME)`), the sessions pane shows a safe privilege error (`ORA-00942` or `ORA-01031`) without raw exception text or credentials, and offline `.trc` selection remains intact.
6. Grant `SELECT ON SYS.V_$SESSION` and `SELECT ON SYS.V_$PROCESS` (or use an authorized read-only test account), click **Refresh** (or press `F5`), and confirm user sessions populate with **SID**, **Serial #**, **Username**, **Machine**, **Program**, **Status**, **SQL ID**, **SQL trace**, and **Trace file** (`—` when unavailable), while background sessions are excluded and live trace/export controls remain disabled.
7. Confirm the parenthesized `Sessions (N)` count updates when using search (e.g., SID, username, machine, SQL ID, `enabled`/`disabled`, trace file) and the status filter dropdown; confirm `Ctrl+F` focuses the session search box and `Esc` or the clear button clears search text.
8. Select a user session, click **Refresh**, and confirm the selection is restored when the same instance + `SID` + `SERIAL#` still exists. Change selection while a refresh is running (if slow enough) and verify the latest selection is kept. Disconnect and reconnect a test session so its `SID` disappears or is reused with a new `SERIAL#`; refresh and confirm stale selection is cleared.
9. Verify layout at default size (1280x760) and minimum size (760x460): plain text only (no badges, pills, glowing indicators, or status dots), long values trim with tooltips, and header error text truncates cleanly with a tooltip while empty-state error text wraps cleanly.
10. Disconnect, reconnect using **SID**, and confirm sessions reload for the new connection while old rows/selection were cleared immediately on disconnect.
11. Enter a wrong password and confirm a safe authentication message such as `ORA-01017` appears without raw exception text or the password.
12. Enter a wrong service name or SID and an unreachable host/port in the authorized environment; confirm safe connectivity messages such as `ORA-12514`, `ORA-12505`, or a reachability message without raw details.
13. Start a connection and click **Cancel** while it is pending; confirm the UI stays responsive, returns to **Disconnected**, and can connect again.
14. If the authorized environment can simulate an unresponsive listener or slow query, confirm the attempt ends with a timeout message and the window remains responsive.
15. Close the application while connected, while a connection is pending, and while a refresh is pending; confirm the process exits without hanging.
16. Confirm no passwords appear in the UI, logs, trace options, or any saved file.
