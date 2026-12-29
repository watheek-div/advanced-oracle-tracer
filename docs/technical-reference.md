# Advanced Oracle Tracer technical reference

[English README](../README.md) · [العربية](../README.ar.md)

This guide covers the Windows desktop application, its build and test process, the Oracle permissions it uses and the steps for verifying a live connection. Run all PowerShell commands from the repository root.

[Build](#build-and-verify) · [Offline tests](#offline-tests) · [Connection](#connection) · [Session permissions](#session-listing-and-read-permissions) · [Trace file access](#trace-file-access) · [Trace control](#live-session-trace-control-and-privileges) · [Export](#export) · [Manual verification](#manual-verification)

## Project layout

- `src/OracleTracer.Desktop` - WPF entry point, composition, views, and presentation models. Builds the x64 .NET Framework 4.8 `OracleTracer.exe`.
- `src/OracleTracer.Core` - shared contracts and domain models. Builds without WPF or Oracle driver dependencies.
- `src/OracleTracer.Oracle` - the pinned `Oracle.ManagedDataAccess` 19.33.0 managed driver and Oracle connection implementation. References Core only.
- `src/OracleTracer.TraceEngine` - independent trace engine library with streaming `TraceParser` (`Feed`/`Flush`), trace-path resolution/validation, incremental tail reader, and offline read-only `.trc` loader. References Core only.
- `tests/OracleTracer.Tests` - dependency-free offline test executable with Core, Oracle, and Desktop suites and reusable synthetic test doubles.
- [Architecture](architecture.md) — actual project dependencies, responsibilities, extension points, and offline versus live Oracle limits.
- [Design guidelines](design-guidelines.md) — single-screen, plain-text status/counts, keyboard access, and resizing rules.

## Build and verify

Use Windows x64 with .NET Framework 4.8 or later and the .NET 10 SDK specified in [global.json](../global.json). Install the SDK on PATH or extract it into `.tools/dotnet`. The first restore requires NuGet access.

```powershell
.\build.ps1
```

This builds Release, including the offline tests, and runs the hidden `--check` startup check without opening a database connection. Add `-Run` to show the startup window. Use `-Offline` after a successful restore on the same machine. The build output is `src\OracleTracer.Desktop\bin\Release\net48\OracleTracer.exe`.

## App icon and version metadata

The selected application icon is variant 04 from [the icon comparison](icon-pulse.html), stored as the editable vector sources [AppIcon.svg](../src/OracleTracer.Desktop/Resources/AppIcon.svg) (`128` and `256` px, including the title bar) and [AppIcon.Small.svg](../src/OracleTracer.Desktop/Resources/AppIcon.Small.svg) (compact framing tuned for `16`–`64` px Windows taskbar/Explorer frames), and compiled into `src/OracleTracer.Desktop/Resources/AppIcon.ico` as a transparent 32-bit multi-frame PNG-compressed ICO (`16`, `20`, `24`, `32`, `40`, `48`, `64`, `128`, `256` px). It is wired as both `<ApplicationIcon>` and a WPF `<Resource>` in [OracleTracer.Desktop.csproj](../src/OracleTracer.Desktop/OracleTracer.Desktop.csproj), and applied to the main window, custom title bar system menu mark (including dialogs), and taskbar via `WindowChrome.xaml`.

After editing either SVG, regenerate the ICO offline in Windows PowerShell 5.1.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\New-AppIcon.ps1
```

(Pass `-SvgPath`, `-OutputPath`, or `-Sizes` to override defaults. A sibling `.Small.svg` is used automatically for `16`–`64` px frames when present, falling back to the main input SVG otherwise.)

Desktop product name (`Advanced Oracle Tracer`), description, and version metadata (`Version`/`InformationalVersion` `1.0.0`, `AssemblyVersion`/`FileVersion` `1.0.0.0`, with `<IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>` to omit the git commit suffix) live in `src/OracleTracer.Desktop/OracleTracer.Desktop.csproj`. To bump the version, update those four version properties together and rebuild.

## Offline tests

The test harness uses synthetic settings and test doubles only. It does not open a database connection, read credentials, or require a network. After building, run the complete offline suite in PowerShell.

```powershell
.\tests\OracleTracer.Tests\bin\Release\net48\OracleTracer.Tests.exe
```

The v1.0.0 suite runs 192 checks (including the 14 export tests, the 6 last-connection profile checks, per-endpoint trace access mode/UI/persistence/isolation checks, the separate WPF STA checks, and the non-UI Core/Oracle/TraceEngine checks), prints `PASS`/`FAIL` lines, and returns exit code `0` only when every check passes (nonzero on any failure). Suites live under `Suites/Core`, `Suites/Oracle`, `Suites/TraceEngine`, and `Suites/Desktop`. Reusable test doubles live under `TestDoubles`.

The tests cover service name and SID descriptors, input and injection validation, credential safety, safe error mapping (connection, session queries, and trace control including `ORA-00030`/`ORA-00942`/`ORA-01031`/`ORA-06550`/`ORA-03113`), connect success and failure, cancel, timeout, disconnect, late completion cleanup, concurrent attempts, blocking open/close/session-query behavior, deferred disposal race safety, exclusive connection command serialization, bound PL/SQL trace commands without interpolation or direct `BOOLEAN` binding, baseline-before-enable ordering, absent trace files (`WaitingForFile`), pre-existing/unknown trace protection, SID reuse/missing/ambiguous/cross-instance/non-dedicated rejection, uncertain enable/stop recovery guidance, auto-stop timeouts, session exit and connection loss handling, bounded disconnect/close cleanup, safe option defaults (`binds` off by default, optional time limit), missing process data, search and status filters, counts, empty results, selection changes during refresh, stale refresh after disconnect/reconnect, offline `.trc` selection preservation, and STA control bindings.

## Offline and live Oracle capabilities

- **Offline** — Automated tests and the `--check` startup check use no database or network connection. Tests use synthetic values. The `--check` command instantiates driver objects and lays out the main window without opening a connection. **Open .trc** (`Ctrl+O`) requires no Oracle login or database connection and reads the selected trace file strictly read-only from byte 0 off the UI thread, parses it incrementally in memory without logging or persisting contents, supports cancellation, search/filtering, bind/wait/error/raw inspection, and copyable text. Selecting a file on a mapped drive or UNC path may still access its backing network share.
- **Live Oracle** — real connection attempts use the bundled `Oracle.ManagedDataAccess` 19.33.0 driver against the stated Oracle 11g R2 target, run the `USERENV` identity query (requires `CREATE SESSION`), query local-instance user sessions from `V$SESSION` with `LEFT JOIN V$PROCESS` (requires read privileges on `SYS.V_$SESSION` and `SYS.V_$PROCESS`, or `SELECT_CATALOG_ROLE`), and enable/disable SQL trace on a pinned dedicated user session via bound `DBMS_MONITOR.SESSION_TRACE_ENABLE` / `SESSION_TRACE_DISABLE` (requires `EXECUTE` on `SYS.DBMS_MONITOR`). Live SQL event streaming ([#13](https://github.com/watheek-div/advanced-oracle-tracer/issues/13)) reads appended bytes off the UI thread from the exact pre-enable baseline reader after confirmed enable and retains parsed events in memory. Export ([#14](https://github.com/watheek-div/advanced-oracle-tracer/issues/14)) writes `.trc` byte-for-byte from the imported offline file or exact live captured interval (excluding older and subsequent bytes) and exports filtered events/SQL in original source order via safe temp files with sensitive-data warnings and source/alias overwrite protection. Per-endpoint trace access settings ([#45](https://github.com/watheek-div/advanced-oracle-tracer/issues/45)) store only the selected mode and confirmed directory mappings per Windows user and connection endpoint (`host`, `port`, `identifierKind`, `databaseName`) in `%LocalAppData%\OracleTracer\trace-path-endpoint-access.json` without credentials, connection strings, or trace contents. New endpoints start unselected and ignore the legacy global `trace-path-access.json` flag. Live connectivity, identity/session query results, `DBMS_MONITOR` execution, live file-access timing/permissions, and real Oracle error codes are untested in this repository. Verify them with the manual checklist below in an authorized environment.

See [docs/architecture.md](architecture.md) for the full dependency and limitation details.

## Connection

Use **Connect** to open the connection dialog. Enter a host, port (default 1521), identifier type (Service name or SID), identifier, user name, and password. Inputs are validated and the descriptor is assembled from validated components. Last successful connection details (`host`, `port`, `identifierKind`, `databaseName`, and `username`) are remembered for the current Windows user in `%LocalAppData%\OracleTracer\last-connection.json`, separate from trace-path preferences. Passwords, connection strings, and failed, canceled, or timed-out attempts are never saved, logged, or shown in errors, and the application never connects automatically. First use keeps defaults (port 1521, Service name, empty fields). When saved details are restored, the password stays empty and receives focus. Missing, corrupt, or unwritable storage is tolerated without blocking connections. **Cancel** stops an in-progress attempt. **Disconnect** closes the active connection. Closing the application cancels an in-progress attempt and releases resources.

The title bar shows the application version. When connected, the toolbar also shows the Oracle server version if the driver provides it. The toolbar and footer display the database and instance names returned by this query.

```sql
SELECT SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') FROM DUAL
```

Connection requires `CREATE SESSION`. Reading the built-in `USERENV` context requires no further grants.

## Session listing and read permissions

Once connected (and when clicking **Refresh** or pressing `F5`), the application executes this read-only Oracle 11g R2 compatible local-instance query for user sessions only.

```sql
SELECT s.SID, s.SERIAL#, s.USERNAME, s.MACHINE, s.PROGRAM, s.STATUS, s.SQL_ID, s.SQL_TRACE, p.TRACEFILE, s.SERVER, s.MODULE
FROM V$SESSION s
LEFT JOIN V$PROCESS p ON s.PADDR = p.ADDR
WHERE s.TYPE = 'USER'
ORDER BY s.SID, s.SERIAL#
```

- `LEFT JOIN V$PROCESS` keeps user sessions even when a matching process row or `TRACEFILE` is missing (`—` is displayed in the **Trace file** column).
- Selection is restored across refreshes by connected database/instance identity + `SID` + `SERIAL#` using the latest user selection at refresh completion. Selection is cleared when a session disappears, a `SID` is reused with a new `SERIAL#`, a filter hides it, or the connection disconnects.
- Search filters loaded rows by `SID`, `SERIAL#`, username, machine, program, module, status, SQL ID, SQL trace state, or trace file path (`Ctrl+F` focuses session search when no trace events are loaded). The status dropdown filters by `V$SESSION.STATUS` values (`Active`, `Inactive`, `Killed`, `Cached` and `Sniped`). It does not query `BLOCKING_SESSION` for lock-wait detection.
- **Required read permissions** — `V$SESSION` and `V$PROCESS` are public synonyms, so granting directly on `V$SESSION` fails with `ORA-02030`. Grant `SELECT` on the underlying fixed views (preferred least privilege) as shown below. The broader `SELECT_CATALOG_ROLE` is an alternative.

```sql
GRANT SELECT ON SYS.V_$SESSION TO <user>;
GRANT SELECT ON SYS.V_$PROCESS TO <user>;
```

Without these grants Oracle typically reports `ORA-00942` (or `ORA-01031`), which the UI displays as a safe plain-text error message. Offline `.trc` opening/parsing, export ([#14](https://github.com/watheek-div/advanced-oracle-tracer/issues/14)), and `--check` continue to work without a database.

## Trace file access

Under **Sessions**, the **Trace path** strip keeps **Copy path** and **Retry** and adds a compact **Trace access** selector directly above **Trace control**.

- **First use / new connection** — starts with a neutral unselected placeholder (`Select trace access…`). Trace files are never probed until you explicitly choose a mode for that connection endpoint. The legacy global `trace-path-access.json` flag is never read to grant access to any endpoint.
- **Local access** — allows direct read-only access to local Windows drive paths only (no UNC paths, no Linux paths, and no directory mappings).
- **Path mapping** — uses only explicitly configured directory mappings with no fallback to direct local access. **Configure** appears beside the selector only in **Path mapping** mode and opens the mapping editor without a duplicate local-access checkbox. Built-in Windows administrative shares (`A$`–`Z$`, `ADMIN$`, `IPC$`, `PRINT$`) and automatic network discovery are disallowed.
- **Persistence and isolation** — mode and confirmed mappings are saved per Windows user and connection endpoint (`host`, `port`, `identifierKind`, and `databaseName`) in `%LocalAppData%\OracleTracer\trace-path-endpoint-access.json` (version 2). The trace access file excludes passwords, usernames, connection strings and trace contents. The connection profile stores the username separately. Switching connections or modes clears stale resolution and cancels in-flight checks safely. Canceling **Configure** discards draft mapping edits.

## Live session trace control and privileges

**Start trace** and **Stop** control SQL trace on the selected **dedicated** `USER` session on the connected instance using Oracle 11g R2 compatible bound PL/SQL blocks (`BindByName = true`, `OracleDbType.Int32` parameters, zero string interpolation).

- `DBMS_MONITOR.SESSION_TRACE_ENABLE` converts numeric `:p_waits` and `:p_binds` (`1`/`0`) to PL/SQL `BOOLEAN` locals inside the anonymous block (avoiding direct `OracleDbType.Boolean` binding issues on Oracle 11g R2).
- `DBMS_MONITOR.SESSION_TRACE_DISABLE` accepts bound `:p_sid` and `:p_serial`.
- **Target pinning and revalidation** — the target is pinned to connection generation, `DB_NAME`, `INSTANCE_NAME`, `SID`, and `SERIAL#`, and revalidated via a bound `V$SESSION` / `V$PROCESS` query immediately before enable and disable. Missing, ambiguous, reused-SID, cross-instance, non-`USER`, non-`DEDICATED`, `KILLED`/`SNIPED`, and already-traced or unknown-state sessions are rejected. Existing traces are protected and never disabled.
- **Baseline capture and live streaming ([#13](https://github.com/watheek-div/advanced-oracle-tracer/issues/13))** — before enabling, the authorized `TracePathResolver` and `IncrementalTraceReader` capture the initial byte offset (or `WaitingForFile` at offset `0` if the trace file does not yet exist). Only after `SESSION_TRACE_ENABLE` succeeds and the immediate post-enable server check verifies `SQL_TRACE = ENABLED` does `LiveTraceEventStream` begin consuming from that exact pre-enable reader via `IncrementalTraceSession` and a fresh `TraceParser` — never recapturing offset or emitting earlier bytes. Reads run serialized off the UI thread and deliver bounded batches (200 rows per dispatcher flush) preserving the selected event, details tab, active filters, and scroll position while inspecting prior events. The plain-text **Live capture** strip pins database/instance, `SID`, `SERIAL#`, elapsed time, source file, and waiting/retry/incomplete status independently of the currently selected session row. Conflicting actions (overlapping starts, opening/clearing trace files during active capture/draining, or starting live capture during an active offline load) are blocked. Transient and partial access failures retry from the exact committed offset without orphaning server tracing. Truncation, replacement, or deletion stop reading immediately without mixing or duplication and leave server tracing stoppable. On manual stop, auto-stop, session exit, disconnect, or close, server tracing is stopped first (when owned) and final drain/parser flush runs once with bounded waits, retaining results for inspection and later export and reporting incomplete captures honestly without hiding uncertain-stop recovery guidance.
- **Options and privacy** — `waits` defaults to **On**, `binds` defaults to **Off** (because bind values written to server trace files can contain sensitive data), and the optional positive time limit (`1–60` minutes) is **Off** by default.
- **Serialization, ownership, and recovery** — `ConnectionCoordinator` prevents concurrent commands on the same `OracleConnection`. Post-enable and post-disable server checks verify `V$SESSION.SQL_TRACE`. Trace ownership (allowing automatic/manual **Stop** and bounded disconnect/close cleanup to call `DBMS_MONITOR.SESSION_TRACE_DISABLE`) is established **only** after `SESSION_TRACE_ENABLE` completes successfully **and** the immediate post-enable server check verifies a matching `SQL_TRACE = ENABLED` target session. Ownership is never inferred from a later `Enabled` status check alone. On uncertain/failed enable, timeout, cancellation, stuck transition, late completion after timeout/connection loss, post-enable `Disabled`/`Unknown`/mismatch, or failed post-enable check, the UI enters an explicit plain-text **Unconfirmed** state with automatic stop disabled, selectable `DBMS_MONITOR.SESSION_TRACE_DISABLE(...)` recovery guidance stating that ownership must be verified manually with a DBA before disabling, **Check status**, and **Clear warning**. Already-confirmed owned traces keep stop retry enabled after a failed stop until confirmed `Disabled` or session exit/reused `SID`, at which point ownership is revoked. Disconnect and window close perform bounded responsive cleanup only for confirmed owned traces (or cancel pending pre-enable validation) before releasing the connection.

The DBA must also grant the tracing account permission to execute the monitoring package.

```sql
GRANT EXECUTE ON SYS.DBMS_MONITOR TO <user>;
```

Oracle 11g R2 `SYS.DBMS_MONITOR` grants should be issued by a DBA to an authorized least-privilege test account only (or via an approved DBA/catalog role). Without `EXECUTE ON SYS.DBMS_MONITOR`, Oracle typically reports `ORA-01031` or `ORA-06550`.

### Known limitations

- **Untested live against Oracle 11g R2 (11.2)** — all automated checks use synthetic in-memory fakes. Real `DBMS_MONITOR` execution, privileges, `V$SESSION.SQL_TRACE` visibility timing, and file permissions must be verified manually in an authorized environment.
- **Client-side timer only** — the optional auto-stop time limit runs inside the WPF client process only. It does **not** survive a client crash, forced termination, OS sleep, or lost network connection.
- **Export and storage** — The application exports `.trc` (original imported bytes or exact live captured interval only), filtered `.csv` (UTF-8 with BOM, RFC 4180 escaping, spreadsheet formula guards), and filtered original `.sql` (UTF-8 without BOM, no bind substitution). Trace access settings ([#45](https://github.com/watheek-div/advanced-oracle-tracer/issues/45)) save mode and confirmed mappings per Windows user and connection endpoint only. Those settings exclude credentials, connection strings and trace contents.

## Export

Use **Export** in the toolbar after an offline `.trc` file finishes loading or after a live trace capture stops.

- **Trace file (.trc)** — copies original bytes verbatim for an imported file (`[0, loadedLength)`) or the exact live captured interval (`[preEnableOffset, finalConsumedOffset)`), excluding older pre-enable bytes and any subsequent growth after load/stop. Metadata (offsets, file identity, prefix/anchor hashes, streaming interval SHA-256, and completeness) is preserved after stop and disconnect. Replacement, truncation, mid-interval edits, deletion, or unsafe/incomplete live captures fail clearly without modifying any existing destination file.
- **Visible events (.csv)** — writes only currently filtered events in original source order independent of DataGrid sorting, encoded as UTF-8 with BOM, using RFC 4180 escaping for multiline fields, quotes, and commas, and guarding spreadsheet formula triggers (`=`, `+`, `-`, `@`, `\t`, `\r`, `\n`, leading whitespace, control characters, and Unicode format characters) with a leading `'`.
- **SQL statements (.sql)** — writes original SQL from currently filtered events in original source order independent of DataGrid sorting, encoded as UTF-8 without BOM, without substituting bind values. Deduplicates phase records within an active cursor episode while preserving distinct parses and single-phase filters (such as `EXEC`).
- **Export safeguards** — The application warns about sensitive unencrypted plain-text data before writing. It starts exports with `allowOverwrite: false` (without the native `SaveFileDialog` overwrite prompt or a UI-thread `File.Exists` check), shows a single explicit replacement confirmation prompt only on the `OverwriteConfirmationRequired` retry path, and refuses unexpected newly created targets at commit time. Writes to a unique temp file in the destination directory, flushes to disk, and commits atomically via `File.Replace`/`File.Move` so cancellation or write errors preserve the existing destination byte-for-byte. Blocks overwriting the source file or aliases (case, slashes, traversal, `\\?\`, trailing dots/spaces, 8.3 short names, hard links, symlinks/junctions via handle identity and final path checks) across all three formats. Runs off the UI thread with responsive **Cancel**, prevents conflicting operations during export, sanitizes errors, and retains selection, filters, sorting, details tab, and loaded events.

## Verification status

- The Windows v1.0.0 build passed all 192 offline checks, including a rerun against the extracted package binaries.
- The `--check` startup check runs via `.\build.ps1` without a database connection.
- Live Oracle verification remains pending. Real database connectivity, identity/session query results, `DBMS_MONITOR` calls, and Oracle error codes have not been verified against a live server. Other Oracle versions are also untested.

## Manual verification

Use only an authorized Oracle 11g R2 (11.2) test environment and a least-privilege test account. Do not record real hosts, credentials, or trace data in the repository.

1. Build with `.\build.ps1` and launch with `.\build.ps1 -Run`.
2. Before connecting, open a local synthetic `.trc` file with **Open .trc** (`Ctrl+O`) and confirm ordered events, elapsed with units, rows (missing vs zero), bind metadata/values, wait/error details, raw records, search/filtering, and cancellation work with no database connection.
3. Click **Connect** and confirm first use shows defaults (port 1521, Service name, empty fields) and masked password input. After a successful connection and restart, confirm the last successful host, port, identifier type, service name or SID, and user name are prefilled while the password stays empty and focused, and failed, canceled, or timed-out attempts leave the saved details unchanged.
4. Try an empty or malformed host, port, identifier, and user name. Confirm the dialog shows plain validation text and stays open.
5. Connect with an authorized account that has `CREATE SESSION` **without** `SELECT` on `SYS.V_$SESSION`/`SYS.V_$PROCESS`. Confirm the connection succeeds (`DB_NAME (INSTANCE_NAME)`), the sessions pane shows a safe privilege error (`ORA-00942` or `ORA-01031`) without raw exception text or credentials, and offline `.trc` selection remains intact.
6. Grant `SELECT ON SYS.V_$SESSION` and `SELECT ON SYS.V_$PROCESS` (or use an authorized read-only test account), click **Refresh** (or press `F5`), and confirm user sessions populate with **SID**, **Serial #**, **Username**, **Machine**, **Program**, **Module**, **Status**, **SQL ID**, **SQL trace**, and **Trace file** (`—` when unavailable), and verify background sessions are excluded. Without a selected session, **Start trace** should be disabled. **Export** is available after a successful offline import or a completed live capture.
7. Confirm the parenthesized `Sessions (N)` count updates when using search (e.g., SID, username, machine, module, SQL ID, `enabled`/`disabled`, trace file) and the status filter dropdown. When no trace events are loaded, confirm `Ctrl+F` focuses the session search box and `Esc` or the clear button clears search text.
8. Select a user session, click **Refresh**, and confirm the selection is restored when the same instance + `SID` + `SERIAL#` still exists. Change selection while a refresh is running (if slow enough) and verify the latest selection is kept. Disconnect and reconnect a test session so its `SID` disappears or is reused with a new `SERIAL#`. Refresh and confirm stale selection is cleared.
9. Verify layout at default size (1280x760) and minimum size (760x460). Confirm plain text only (no badges, pills, glowing indicators, or status dots), long values trim with tooltips, and header error text truncates cleanly with a tooltip while empty-state error text wraps cleanly.
10. Disconnect, reconnect using **SID**, and confirm sessions reload for the new connection while old rows/selection were cleared immediately on disconnect.
11. Enter a wrong password and confirm a safe authentication message such as `ORA-01017` appears without raw exception text or the password.
12. Enter a wrong service name or SID and an unreachable host/port in the authorized environment. Confirm safe connectivity messages such as `ORA-12514`, `ORA-12505`, or a reachability message without raw details.
13. Start a connection and click **Cancel** while it is pending. Confirm the UI stays responsive, returns to **Disconnected**, and can connect again.
14. If the authorized environment can simulate an unresponsive listener or slow query, confirm the attempt ends with a timeout message and the window remains responsive.
15. Close the application while connected, while a connection is pending, and while a refresh is pending. Confirm the process exits without hanging.
16. Confirm no passwords appear in the UI, logs, trace options, or any saved file.
17. Use an authorized test account with `EXECUTE ON SYS.DBMS_MONITOR`. In **Trace access**, confirm a new connection starts unselected (`Select trace access…`) with **Configure** hidden. Select `Path mapping` to reveal **Configure** and verify **Cancel** discards draft edits and the editor has no duplicate local-access checkbox. Open **Trace options** and confirm **Capture wait events** is checked, **Capture bind values** is unchecked with the sensitive-data warning visible, and the optional time limit is unchecked with the client-timer crash limitation visible. Try `0` or `-1` when enabled and confirm validation rejects it.
18. Select a non-dedicated session (if present) and a session whose `SQL_TRACE` is already `Enabled`. Confirm **Start trace** is disabled and pre-existing traces cannot be modified or stopped.
19. With a dedicated test user session whose `SQL_TRACE` is `Disabled` and whose `TRACEFILE` path resolves (existing or not-yet-created), click **Start trace**, verify `V$SESSION.SQL_TRACE` becomes `ENABLED` on the server, verify the `Trace control` status row reports the captured baseline offset (or absent file at offset `0`), and confirm **Open .trc** is disabled during capture.
20. Click **Stop** and confirm `V$SESSION.SQL_TRACE` returns to `DISABLED`. Repeat using a short time limit (1 min) to verify client-side auto-stop works when the client stays open and connected.
21. Test **Start trace** with an account lacking `EXECUTE ON SYS.DBMS_MONITOR` and confirm a safe privilege error (`ORA-01031` or `ORA-06550`) appears without raw exception details or credentials.
22. Disconnect or close the window while a trace is active and confirm bounded cleanup disables tracing on the server. Simulate connection loss (e.g., disable network in test lab) and confirm the UI shows the plain-text **Unconfirmed** warning with selectable `DBMS_MONITOR.SESSION_TRACE_DISABLE(...)` recovery SQL, **Check status**, and **Clear warning**.
23. Verify layout at minimum size (760x460) remains plain text only (no badges, chips, status dots, or glow) and that the **Trace control**, recovery guidance, and **Live capture** rows wrap/scroll cleanly without clipping.
24. For live SQL events, use an authorized session with a readable `TRACEFILE` path. With a dedicated untraced session that has existing trace content, click **Start trace** and verify the **Live capture** strip pins DB/instance, `SID`, `SERIAL#`, elapsed time, source file, and waiting state. Select a different session row and confirm the pinned target/elapsed/source do not change.
25. Run synthetic SQL in the traced session and confirm only post-enable events stream into the lower grid (earlier pre-enable lines do not appear), with SQL, binds (when enabled), waits, errors, raw records, search, type filter, and copy working identically to offline `.trc` files.
26. While live events continue arriving, select an earlier event, switch to **Raw trace**, apply a search filter, and scroll away from the top/bottom. Verify the selected row, tab, filter, and scroll position remain preserved.
27. Confirm **Open .trc** (`Ctrl+O`) and **Clear** are disabled while live capture is active/draining. Stop tracing and confirm final drain/flush completes, retained events remain inspectable, and **Open .trc** / **Clear** re-enable cleanly.
28. Repeat capture on the same session/file and verify events written while stopped are excluded and cursor/bind state resets cleanly. Test starting against an initially missing trace file, temporary file permission/network denial followed by recovery, and file truncation/replacement to verify reading failures never orphan server tracing or hide uncertain-stop recovery guidance.
29. After opening an offline `.trc` file or stopping a live capture, verify **Export** exposes **Trace file (.trc)**, **Visible events (.csv)**, and **SQL statements (.sql)**, warns about sensitive data before writing, prompts explicitly once before replacing an existing file (without a duplicate native dialog prompt), preserves the original `.trc` or exact captured interval despite subsequent growth, rejects overwriting the source/alias, exports filtered CSV/SQL in original source order independent of UI sorting without bind substitution, supports cancellation via the header strip, and leaves existing destination files untouched on cancel or error.
