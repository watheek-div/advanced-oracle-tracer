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

Shared connection contracts and validated input models, with no I/O:

- `Connection/IOracleConnector.cs` - `IOracleConnector.OpenAsync` and `IOracleDatabaseConnection` (`Identity`, `IsOpen`, `Close`, `Dispose`).
- `Connection/OracleConnectionSettings.cs` - immutable validated settings; trims inputs, rejects invalid values, stores the password without exposing it in `ToString()`.
- `Connection/OracleInputValidator.cs` - host, port, service name/SID, and user name validation, including length limits and allowed characters.
- `Connection/OracleIdentifierKind.cs` - service name versus SID selection.
- `Connection/DatabaseIdentity.cs` - database and instance display identity with `Unknown` fallback.
- `Connection/ConnectionAttemptResult.cs` - statuses (`Success`, `Canceled`, `TimedOut`, `Failed`, `Busy`, `AlreadyConnected`) and safe result messages.

### `src/OracleTracer.Oracle`

Connection mechanics built on the Core contracts:

- `Connection/OracleConnector.cs` - opens an `OracleConnection` with the built connection string, reads `SYS_CONTEXT('USERENV','DB_NAME')` and `SYS_CONTEXT('USERENV','INSTANCE_NAME')` from `DUAL`, disposes the raw connection on failure, and wraps the open connection as `IOracleDatabaseConnection`.
- `Connection/OracleDataSourceBuilder.cs` - validates inputs and assembles `(DESCRIPTION=...)` descriptors for service name (`SERVICE_NAME`) or SID (`SID`).
- `Connection/OracleConnectionStringExtensions.cs` - builds the managed-driver connection string with `Pooling=false`, `PersistSecurityInfo=false`, and the 15-second default timeout.
- `Connection/OracleConnectionErrorMapper.cs` - maps Oracle error numbers to safe text and maps exceptions to safe messages without raw exception text, endpoints, or passwords.
- `Connection/ConnectionCoordinator.cs` - owns the current connection, in-flight attempt, timeout, linked cancellation, disconnect state, and background cleanup. Opening is invoked through a `LongRunning` task so a synchronous driver block cannot block the caller; superseded, canceled, timed-out, disconnected, or late connections are disposed in the background and tracked by `PendingCleanup`.

### `src/OracleTracer.TraceEngine`

An intentionally empty library boundary for future offline trace parsing and live trace processing. It currently contains only the project file and package lock, references Core only, and exposes no types. No empty test project is created for it.

### `src/OracleTracer.Desktop`

WPF composition, presentation state, and views:

- `App.xaml` / `App.xaml.cs` - application resources and startup. `--check` creates an Oracle connection and command without opening a connection, constructs and lays out `MainWindow` at 640x360, and exits `0` only on x64 when the driver objects were created; exceptions in check mode exit `1`.
- `MainWindow.xaml` / `MainWindow.xaml.cs` - single-screen workspace, window clamp to the work area, keyboard shortcuts, transient notice banner, file picker, and dialog orchestration.
- `MainViewModel.cs` - composes the feature view models and `ConnectionCoordinator`, forwards connection state and trace-file metadata, and exposes connect/cancel/disconnect operations.
- `Models.cs` - session, trace event, bind variable, and trace option presentation models plus formatting displays.
- `Features/Toolbar`, `Features/Sessions`, `Features/TraceEvents`, `Features/EventDetails` - feature view models and views; sessions and trace events are currently empty collections with honest offline/empty-state text.
- `Features/Connection/ConnectDialogViewModel.cs` and `ConnectDialog.xaml(.cs)` - connection form validation, focus target selection, and dialog result.
- `Features/TraceOptions/TraceOptionsDialogViewModel.cs` and `TraceOptionsDialog.xaml(.cs)` - trace preference validation for future live tracing.
- `Converters.cs`, `Resources/*.xaml` - value converters, shared brushes/typography/icons/control styles, focus visuals, and design conventions.
- `Features/Shared/*` - `ObservableObject` and byte-size formatting.

The Desktop layer contains no SQL or Oracle driver calls outside `App.xaml.cs`'s `--check` driver smoke test. Connection work is delegated through `MainViewModel` to Core and Oracle abstractions.

### `tests/OracleTracer.Tests`

A dependency-free console runner preserving the existing pass/fail output and nonzero exit code on failure. `Program.cs` only registers the 21 checks; suites and doubles are grouped by responsibility:

- `Suites/Core` - input/injection and port validation, settings text safety.
- `Suites/Oracle` - service/SID descriptors, connection-string data safety, safe error mapping, and coordinator lifecycle (blocking open, timeout, cancellation, disconnect, cleanup, disposal, busy handling).
- `Suites/Desktop` - the WPF STA connection dialog validation check, isolated from non-UI checks.
- `TestDoubles/Oracle` - reusable fake connections, fake connectors, a synchronously blocking connector, and a blocking-close connection.
- `TestDoubles/Desktop` - STA application/control lookup host.
- `Support` - runner, assertions, bounded waits, and synthetic settings data (`db.example.test`, `tester`, synthetic password text only).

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
- **Offline trace-file selection** in WPF records the selected `.trc`/`.txt` path, file name, and file size metadata only. File contents are not read or parsed, raw trace output stays empty, and the UI states that the parser is pending.
- **Live Oracle mode** uses the bundled `Oracle.ManagedDataAccess` 19.33.0 driver with the Oracle 11g R2 target. Connecting executes only the `USERENV` identity query and requires `CREATE SESSION`; session listing, refresh, filtering, live tracing, trace parsing, and export are not implemented. Real connectivity, identity query results, and Oracle error codes against a live Oracle 11.2 R2 server are **untested in this repository**; manual verification requires an authorized test environment (see `README.md`). Other Oracle versions are untested.
- **Credential handling** is in-memory for one connection attempt: credentials are not saved, logged, or persisted; the settings `ToString()` omits the password and connection-string details; error text is mapped to safe messages; pooling and `PersistSecurityInfo` are disabled. The offline tests cannot verify external server audit/log behavior.
