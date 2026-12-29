# Architecture

This repository is a Windows desktop application targeting .NET Framework 4.8 x64 without requiring Visual Studio. The solution is built with the .NET SDK pinned in `global.json` (`10.0.405`, with roll-forward to the latest patch) and `Microsoft.NETFramework.ReferenceAssemblies.net48` `1.0.3` as a private, build-time package reference in every project.

## Project dependencies

```text
OracleTracer.Desktop (WPF WinExe, net48, x64, assembly OracleTracer.exe)
  -> OracleTracer.Core
  -> OracleTracer.Oracle
  -> OracleTracer.TraceEngine

OracleTracer.Oracle (net48 class library)
  -> OracleTracer.Core
  -> Oracle.ManagedDataAccess 19.33.0 (bundled managed Oracle driver)

OracleTracer.TraceEngine (net48 class library)
  -> OracleTracer.Core

OracleTracer.Core (net48 class library)
  -> no project or runtime package dependencies

OracleTracer.Tests (console Exe, net48, x64, UseWPF)
  -> OracleTracer.Desktop (and transitively Core, Oracle, TraceEngine)
  -> no additional packages
```

`OracleTracer.Core` and `OracleTracer.TraceEngine` have no WPF or Oracle driver references. Only `OracleTracer.Oracle` references the Oracle managed driver. Only `OracleTracer.Desktop` and the WPF STA test check use WPF.

## Responsibilities

### `src/OracleTracer.Core`

Shared connection and session contracts and validated input models, with no I/O:

- `Connection/IOracleConnector.cs` - `IOracleConnector.OpenAsync` and `IOracleDatabaseConnection` (`Identity`, `IsOpen`, `ListSessionsAsync`, `QuerySessionStateAsync`, `EnableSessionTraceAsync`, `DisableSessionTraceAsync`, `Close`, `Dispose`).
- `Connection/OracleConnectionSettings.cs` - immutable validated settings; trims inputs, rejects invalid values, stores the password without exposing it in `ToString()`.
- `Connection/OracleInputValidator.cs` - host, port, service name/SID, and user name validation, including length limits and allowed characters.
- `Connection/OracleIdentifierKind.cs` - service name versus SID selection.
- `Connection/DatabaseIdentity.cs` - database and instance display identity with `Unknown` fallback.
- `Connection/ConnectionAttemptResult.cs` - statuses (`Success`, `Canceled`, `TimedOut`, `Failed`, `Busy`, `AlreadyConnected`) and safe result messages.
- `Sessions/OracleSessionInfo.cs` - immutable normalized session row data (SID, serial#, username, machine, program, module, status, SQL ID, SQL trace state, optional trace file path).
- `Sessions/SessionSelectionKey.cs` - case-insensitive database/instance identity plus SID and serial# key used to restore session selection safely and reject reused SIDs or cross-instance matches.
- `Sessions/SessionQueryResult.cs` - statuses (`Success`, `NotConnected`, `Busy`, `Canceled`, `Stale`, `TimedOut`, `Failed`), connection generation tag, session list, and safe result messages.
- `Sessions/OracleSessionServerState.cs` - `OracleSessionStateRow` (including `TYPE`, `SERVER`, `SQL_TRACE`, and `TRACEFILE`) and `SessionServerSnapshot` (`USERENV` identity plus rows returned for a bound `SID` lookup).
- `Tracing/TraceControlModels.cs` - `TraceControlPhase`, `TraceStopReason`, `TraceControlOperationStatus`, `TraceTargetPin`, `TraceStartOptions`, `TraceBaselineInfo`, `TraceControlOperationResult` (including manual DBA recovery SQL builder), and `TraceControlStateSnapshot`.
- `Tracing/LiveTraceStreamModels.cs` - `LiveTraceStreamStatus` and `LiveTraceStreamSnapshot` (pinned target, baseline metadata, elapsed-time formatting, byte/offset/event counters, warning/incomplete/error/finalized states, preserved `TraceExportSourceMetadata`, and plain-text summary/tooltip builders).
- `Tracing/TraceExportModels.cs` - `TraceExportKind`, `TraceExportStatus`, `TraceExportSourceKind`, `TraceExportFileIdentity`, `TraceExportSourceMetadata`, `TraceExportProgress`, and `TraceExportResult` (pure immutable export contracts with no I/O).

### `src/OracleTracer.Oracle`

Connection and read-only session query mechanics built on the Core contracts:

- `Connection/OracleConnector.cs` - opens an `OracleConnection` with the built connection string, reads `SYS_CONTEXT('USERENV','DB_NAME')` and `SYS_CONTEXT('USERENV','INSTANCE_NAME')` from `DUAL`, disposes the raw connection on failure, and wraps the open connection as `IOracleDatabaseConnection`. Implements `ListSessionsAsync`, bound `QuerySessionStateAsync` (filtering `WHERE s.SID = :p_sid` without hiding reused/non-dedicated/ambiguous rows), `EnableSessionTraceAsync`, and `DisableSessionTraceAsync` through a shared command helper that sets `BindByName = true`, rejects concurrent commands on the same connection, and tracks cancellation via `WorkerCancellationBridge`.
- `Connection/OracleTraceCommands.cs` - Oracle 11g R2 compatible bound SQL/PL/SQL specs (`SessionStateQuery`, `EnableSessionTraceBlock`, `DisableSessionTraceBlock`) using `OracleDbType.Int32` parameters and PL/SQL numeric-to-`BOOLEAN` conversion with zero string interpolation.
- `Connection/OracleOperationResult.cs` - safe outcome wrapper for exclusive database operations (including connection-loss, session-missing, and definitive-enable-rejection flags without leaking raw exceptions).
- `Connection/OracleDataSourceBuilder.cs` - validates inputs and assembles `(DESCRIPTION=...)` descriptors for service name (`SERVICE_NAME`) or SID (`SID`).
- `Connection/OracleConnectionStringExtensions.cs` - builds the managed-driver connection string with `Pooling=false`, `PersistSecurityInfo=false`, and the 15-second default timeout.
- `Connection/OracleConnectionErrorMapper.cs` - maps Oracle error numbers to safe text and maps connection, session-query, and trace-control exceptions (including `ORA-00030`, `ORA-00031`, `ORA-00942`, `ORA-01031`, `ORA-06550`, `ORA-03113`/`03114`/`03135`) plus error classifiers (`IsConnectionLossNumber`, `IsSessionMissingNumber`, `IsDefinitiveEnableRejectionNumber`) to safe messages without raw exception text, endpoints, or passwords.
- `Connection/ConnectionCoordinator.cs` - owns the current connection lease, connection generation, in-flight connect/refresh/exclusive trace operations, timeout, linked cancellation, disconnect state, and background cleanup. Serializes all commands on the same connection via `_isOperationActive` (overlapping commands return `Busy`; `WaitForIdleSlotAsync` supports bounded cleanup after canceling a refresh); stale results after disconnect/reconnect are discarded via connection generation; connection disposal is deferred via `ConnectionLease` until any in-flight command exits, preventing unsafe concurrent disposal races.

### `src/OracleTracer.TraceEngine`

Independent trace engine library boundary referencing Core only (no WPF or Oracle driver dependencies):

- `Parsing/` - streaming `TraceParser` (`Feed`/`Flush`/`Parse`), `TraceEvent`, `TraceEventKind`, `TraceBind`, `TraceBindValueState`, syntax/field helpers, and cursor/bind tracking.
- `Paths/` - `TracePathAccessMode` (`Unselected`, `LocalAccess`, `PathMapping`), mutually exclusive `TracePathAccessPolicy`, `TracePathValidator` (including blocking built-in Windows administrative shares), and `TracePathResolver` (no local fallback in `PathMapping`, no mapping use in `LocalAccess`, and no automatic UNC/share probing).
- `Reading/` - `ITraceFileSource`, `FileSystemTraceFileSource`, `StreamingSha256`, `IncrementalTraceReader`/`IncrementalTraceSession` (tailing from baseline offset with streaming interval SHA-256 and `CaptureExportMetadata`), and `OfflineTraceFileLoader` (read-only loading from byte 0 with split-safe UTF-8/BOM decoding, streaming SHA-256/prefix/anchor export metadata capture, incremental `TraceParser.Feed`/`Flush`, progress reporting, responsive cancellation, and safe error mapping).
- `Export/` - `TraceExportData` (`TraceExportBindRecord`, `TraceExportEventRecord`, `TraceExportRequest`), `TraceCsvFormatter` (UTF-8 BOM, RFC 4180 escaping, formula-injection guard across leading whitespace/control/format chars), `TraceSqlFormatter` (UTF-8 no BOM, original source-order SQL without bind substitution, episode deduplication, safe `;`/comment termination), `ITraceExportFileSystem`/`FileSystemTraceExportFileSystem` (same-directory `CreateNew` temp files, `File.Replace`/`File.Move` atomic commit refusing unexpectedly created targets via `OverwriteConfirmationRequired`, Win32 handle-identity/final-path/long-path source alias guard), and `TraceExporter` (byte-exact verified `.trc` export, filtered CSV/SQL export, cancellation, temp cleanup, and sanitized error mapping).

### `src/OracleTracer.Desktop`

WPF composition, presentation state, and views:

- `App.xaml` / `App.xaml.cs` - application resources and startup. `--check` creates an Oracle connection and command without opening a connection, constructs and lays out `MainWindow` at 640x360, and exits `0` only on x64 when the driver objects were created; exceptions in check mode exit `1`.
- `MainWindow.xaml` / `MainWindow.xaml.cs` - single-screen workspace, window clamp to the work area, keyboard shortcuts (`Ctrl+O`, `Ctrl+F`, `F5`), transient notice banner, offline `.trc` open/cancel orchestration, selected-text copy, and dialog orchestration.
- `MainViewModel.cs` - composes the feature view models and `ConnectionCoordinator`, triggers session loading after connecting and on manual refresh, discards stale refresh results across disconnect/reconnect via request version and connection generation, marshals coordinator refresh-state changes back to the UI context, forwards connection/session state and offline trace-file loading/cancellation, and exposes connect/cancel/disconnect/refresh operations.
- `Models.cs` - session, trace event (`TraceEventRow.FromTraceEvent`), bind variable (`BindVariableRow.FromTraceBind`), and trace option presentation models plus formatting displays distinguishing missing vs zero and `SessionRow.FromOracleSession`.
- `Features/Toolbar` - connection, manual refresh, live `Start trace`/`Stop` actions wired to `LiveTraceController`, `Export` dropdown wired to `Trace file (.trc)`, `Visible events (.csv)`, and `SQL statements (.sql)` (#14), trace options, and offline `Open .trc` action (no login required, disabled while live capture is starting/active/draining or exporting) with plain-text status.
- `Features/TraceControl` - `LiveTraceController` (target pinning, initial validation, authorized `TracePathResolver` + `IncrementalTraceReader` baseline capture before enable, immediate final revalidation, bound enable/disable, post-op verification, pre-existing trace protection, positively confirmed ownership gating all disable paths including timeout/close/disconnect/retry/stuck transitions/late completions with no inference from later `Enabled` checks, ownership preserved for stop retries on confirmed traces and revoked once known stopped, unconfirmed state + manual DBA recovery guidance, client-only auto-stop timer, session-exit/connection-loss detection, bounded disconnect/close cleanup, starting `LiveTraceEventStream` only after confirmed enable, coordinating reader shutdown/drain before baseline disposal, and keeping reading failures isolated from server tracing and uncertain-stop recovery warnings), `LiveTraceBaseline` (retains `IncrementalTraceReader` and `TraceBaselineInfo` consumed by live event streaming), `LiveTraceEventStream` (serialized off-UI-thread polling over `IncrementalTraceSession` and `TraceParser` reusing the exact pre-enable baseline reader, handling absent-file waiting, delayed/split/multibyte UTF-8 writes, transient and partial access failures, terminal truncation/replacement/missing discontinuities without mixing or duplication, parser-guarded single final drain and flush with bounded waits, and stale-capture isolation), and `TraceControlViewModel` (UI-marshaled plain-text status/recovery state).
- `Features/Sessions` - sessions DataGrid (SID, Serial #, Username, Machine, Program, Module, Status, SQL ID, SQL trace, Trace file), live search and status filtering, parenthesized visible count, plain-text inline loading/error status, instance + SID + serial# selection restoration, read-only trace-path strip (`Copy path`, `Retry`), compact `Trace access` dropdown (neutral unselected placeholder on first use, mutually exclusive `Local access` and `Path mapping` choices, conditional `Configure` action shown only for `Path mapping` reusing `TracePathMappingDialog` without the duplicate checkbox), and plain-text `Trace control` status/recovery strip with `Check status` and `Clear warning` actions.
- `Features/TracePaths` - `TracePathConnectionEndpoint` (host, port, identifier type, database name only — no credentials), `ITracePathAccessStore` / `InMemoryTracePathAccessStore` / `FileTracePathAccessStore` (per-Windows-user version 2 JSON store `trace-path-endpoint-access.json` saving mode and confirmed mappings per endpoint with strict schema validation and atomic replace; never reads the legacy global `trace-path-access.json` flag), `SessionTracePathViewModel` (clears stale resolution on endpoint or mode changes and cancels in-flight probes safely), and `TracePathMappingDialogViewModel` (draft-only validation with pending-input guard).
- `Features/TraceEvents`, `Features/EventDetails` - offline `.trc` loading off the UI thread via `OfflineTraceFileLoader`, live SQL event streaming from `LiveTraceEventStream` into the existing lower grid with bounded dispatcher batches (preserving selected row, details tab, active filters, and user scroll position while inspecting prior events), pinned-target/elapsed/source/waiting plain-text live capture strip, plain-text export progress/cancel strip (#14), immutable original-order filtered export event snapshots independent of UI sort descriptions, responsive cancellation, capture-ID/generation-guarded stale-callback prevention, filename and plain-text progress/status strip, ordered grid (type, SQL preview, elapsed with units, rows distinguishing missing vs zero), text search and type filtering, and details/raw tabs showing original SQL, bind metadata/values (including null, empty, missing, and truncated states), wait/error details, metrics, raw event/bind records, and selectable/copyable text. Starting a live trace while an offline file is displayed keeps the offline file visible until the first live event arrives and then switches cleanly without mixing captures; opening or clearing files is blocked while a live capture is active/draining or exporting.
- `Features/Connection/ConnectDialogViewModel.cs`, `LastConnectionProfileStore.cs`, and `ConnectDialog.xaml(.cs)` - connection form validation, password-free prefill from the last successful connection profile (`host`, `port`, `identifierKind`, `databaseName`, `username` only), empty focused password when restored, and dialog result. `FileLastConnectionProfileStore` persists to `%LocalAppData%\OracleTracer\last-connection.json` using built-in `DataContractJsonSerializer` / `JsonReaderWriterFactory`, separate from trace-path preferences; `MainViewModel` and `--check` default to `InMemoryLastConnectionProfileStore`.
- `Features/TraceOptions/TraceOptionsDialogViewModel.cs` and `TraceOptionsDialog.xaml(.cs)` - live trace options (`waits` on by default, `binds` off by default with sensitive-data warning, optional positive `1–60` minute time limit with client-only crash disclaimer).
- `Converters.cs`, `Resources/*.xaml` - value converters (including case-insensitive session-status foreground coloring), shared brushes/typography/icons/control styles, focus visuals, and design conventions.
- `Features/Shared/*` - `ObservableObject` and byte-size formatting.

The Desktop layer contains no SQL or Oracle driver calls outside `App.xaml.cs`'s `--check` driver smoke test. Connection and session query work is delegated through `MainViewModel` to Core and Oracle abstractions.

### `tests/OracleTracer.Tests`

A dependency-free console runner preserving the existing pass/fail output and nonzero exit code on failure. `Program.cs` registers 192 checks (including the 6 last-connection profile checks for #50 and endpoint-isolation checks for #45); suites and doubles are grouped by responsibility:

- `Suites/Core` - input/injection and port validation, settings text safety.
- `Suites/Oracle` - service/SID descriptors, connection-string data safety, safe error mapping (connection, session queries, trace control), coordinator lifecycle, session refresh safety, bound `DBMS_MONITOR` command specs without interpolation/direct `BOOLEAN` binding, and exclusive command serialization.
- `Suites/Desktop` - WPF STA connection dialog validation, sessions grid/toolbar STA binding, offline `SessionsViewModel`/`MainViewModel`/trace-file checks, trace-control fake-controller lifecycle/order/protection/timeout/disconnect/close/conflict/recovery checks, live-trace-events streaming/waiting/partial-access/discontinuity/race/drain/stale-isolation checks, and STA toolbar/sessions/live-capture strip/options dialog checks.
- `TestDoubles/Oracle` - reusable fake connections (with configurable `ListSessionsAsync` and concurrent-disposal tracking), fake connectors, a synchronously blocking connector, and a blocking-close connection.
- `TestDoubles/Desktop` - STA application/control lookup host.
- `Support` - runner, assertions, bounded waits, single-threaded test `SynchronizationContext` pump, and synthetic settings data (`db.example.test`, `tester`, synthetic password text only).

## Extension points

- **Connection contracts (`Core`)**: swap or extend `IOracleConnector` implementations without referencing WPF. New database operations require extending `IOracleDatabaseConnection` and every implementation/test double.
- **Oracle transport (`Oracle`)**: add session listing or trace capture in `OracleConnector`/`OracleDatabaseConnection`, and map new errors in `OracleConnectionErrorMapper`; keep raw exception text, credentials, and endpoints out of messages. `ConnectionCoordinator` remains the single owner of connection lifecycle.
- **Validation and descriptors (`Core`/`Oracle`)**: add new connection forms in `OracleInputValidator` and `OracleDataSourceBuilder`, preserving exact allow-list validation that prevents descriptor/connection-string injection.
- **Trace engine (`TraceEngine`)**: introduce parser/live-trace contracts and implementations without adding Oracle driver or WPF dependencies to Core. Add a dedicated test project only once TraceEngine exposes behavior.
- **Desktop composition (`Desktop`)**: populate `SessionsViewModel` and `TraceEventsViewModel` through `MainViewModel`, wire trace parsing through the TraceEngine boundary, and add new feature views/view models under `Features`. Keep feature views free of direct database/network calls and retain the plain-text, single-screen design rules in `docs/design-guidelines.md`.
- **Tests**: add suites under the matching Core/Oracle/Desktop folder with reusable doubles under `TestDoubles`; keep WPF STA checks in the Desktop suite and synthetic data only.

## Offline versus live Oracle limits

- **Offline automated tests** use synthetic values and in-memory test doubles only. They do not open sockets, start Oracle, read credentials, or prove driver/server interoperability. They do verify input validation, descriptor construction, credential-safe text, error mapping, cancellation/timeout/cleanup behavior, and XAML dialog validation on STA.
- **`--check`** is a build/startup smoke check. It instantiates the managed Oracle driver objects and lays out the main window, but never opens a connection. It exits nonzero if the driver or WPF layout fails or the process is not x64.
- **Prototype (`docs/prototype/index.html`)** is a static browser mock using simulated sessions and local previews. It is not connected to the WPF application or Oracle.
- **Offline trace-file opening** in WPF reads the selected `.trc`/`.txt` file strictly read-only from byte 0 off the UI thread using `OfflineTraceFileLoader` and `TraceParser.Feed`/`Flush` (no database login required), populates ordered events, bind metadata/values, waits/errors, and raw event/bind records in memory only, supports search/filtering and responsive cancellation, and discards stale callbacks on file switch, cancellation, or window close. File contents are never logged or persisted.
- **Live Oracle mode** uses the bundled `Oracle.ManagedDataAccess` 19.33.0 driver with the Oracle 11g R2 target. Connecting executes the `USERENV` identity query (requires `CREATE SESSION`), runs the read-only local-instance session query against `V$SESSION` and `LEFT JOIN V$PROCESS` for `s.TYPE = 'USER'` (requires `SELECT` on `SYS.V_$SESSION` and `SYS.V_$PROCESS`, or `SELECT_CATALOG_ROLE`), and enables/disables SQL trace on a pinned dedicated user session via bound `DBMS_MONITOR.SESSION_TRACE_ENABLE` / `SESSION_TRACE_DISABLE` (requires `EXECUTE` on `SYS.DBMS_MONITOR`). The status filter matches `V$SESSION.STATUS` values only and does not query `BLOCKING_SESSION` for lock-wait detection. Optional auto-stop timers run in the client process only and do not survive crashes, forced exits, sleep, or connection loss. Live SQL event streaming (#13) consumes appended bytes from the exact pre-enable `IncrementalTraceReader` baseline only after confirmed enable and retains parsed events in memory. Export (#14) writes `.trc` byte-for-byte from the imported file or exact live captured interval only (preserving metadata after stop/disconnect, verifying identity/hashes, blocking source/alias overwrites, using safe temp files and overwrite confirmation, warning about sensitive data, and exporting filtered CSV/SQL in original source order without bind substitution). Trace access mode and confirmed path mappings (#45) persist per Windows user and connection endpoint (`host`, `port`, `identifierKind`, `databaseName`) in `%LocalAppData%\OracleTracer\trace-path-endpoint-access.json` (version 2); passwords, usernames, connection strings, and trace contents are never stored, new endpoints require explicit selection before access, and the legacy global `trace-path-access.json` flag is never read to grant access. Real connectivity, identity/session query results, `DBMS_MONITOR` execution, trace file write timing/permissions, and Oracle error codes against a live Oracle 11.2 R2 server are **untested in this repository**; manual verification requires an authorized test environment (see `README.md`). Other Oracle versions are untested.
- **Credential handling** keeps passwords in-memory for one connection attempt only: passwords, connection strings, full connection settings, and trace data are never saved, logged, or persisted. Only the five non-secret fields from the last successful connection (`host`, `port`, `identifierKind`, `databaseName`, `username`) are stored per Windows user in `%LocalAppData%\OracleTracer\last-connection.json` (separate from trace-path preferences); missing, corrupt, or unwritable storage is tolerated without blocking connections. Settings and profile `ToString()` omit passwords and connection-string details; error text is mapped to safe messages; pooling and `PersistSecurityInfo` are disabled. The offline tests cannot verify external server audit/log behavior.
