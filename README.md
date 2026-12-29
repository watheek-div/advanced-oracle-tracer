English | [العربية](README.ar.md)

# Advanced Oracle Tracer

A Windows x64 desktop app for inspecting Oracle SQL trace files offline and tracing selected live sessions.

[Download v1.0.0 for Windows x64 (ZIP)](https://github.com/watheek-div/advanced-oracle-tracer/releases/download/v1.0.0/Advanced-Oracle-Tracer-v1.0.0-win-x64.zip) | [v1.0.0 release notes](https://github.com/watheek-div/advanced-oracle-tracer/releases/tag/v1.0.0)

![Advanced Oracle Tracer showing synthetic demo sessions, trace events, and event details](docs/screenshots/advanced-oracle-tracer.png)

*Screenshot uses synthetic demo data.*

## Quick start

1. Use Windows x64 with .NET Framework 4.8 or later. Visual Studio and the .NET SDK are not needed.
2. Extract the ZIP to a local folder.
3. Run `OracleTracer.exe`.
4. Choose **Open .trc** (`Ctrl+O`) for an offline trace file, or **Connect** for a live Oracle session.

## Example workflow

For offline review, click **Open .trc**, pick a `.trc` or `.txt` file, inspect the events, filter as needed, and choose **Export**.

For a live dedicated user session, follow these steps.

1. Click **Connect** and enter your database details.
2. Select your session in **Sessions** using the **Module** column, search, or status filter.
3. Set **Trace access** to **Local access** or **Path mapping**. In **Path mapping**, click **Configure** to add explicit folder mappings.
4. Click **Start trace** and confirm tracing is active, then run the activity you want to capture.
5. Click **Stop** when you finish.
6. Inspect SQL, waits, errors, binds, and raw lines, and filter events by search or type.
7. Click **Export** to save `.trc`, filtered `.csv`, or filtered `.sql` files.

## Shortcuts, theme, and privacy

Use `Ctrl+O` to open a trace file, `Ctrl+F` to focus search, `F5` to refresh sessions, `Esc` to clear search or cancel a dialog, and `Ctrl+C` to copy selected text. Switch between **Light** and **Dark** themes from the title bar.

Passwords are never stored or logged, and the saved profile for your last successful connection excludes the password. Bind capture stays off by default. Trace files and exported `.trc`, `.csv`, and `.sql` files can contain sensitive data, so handle them carefully.

## Permissions and validation status

Ask a DBA for least-privilege access on a test account. Connecting requires only `CREATE SESSION`. Listing sessions needs read access to `SYS.V_$SESSION` and `SYS.V_$PROCESS` (or `SELECT_CATALOG_ROLE`), and live tracing needs `EXECUTE` on `SYS.DBMS_MONITOR`.

Automated tests use synthetic data only. Live Oracle 11g R2 validation and clean-machine validation are still pending, and other Oracle versions are untested. Verify live tracing in an authorized test environment first.

## Build and test from source

On Windows x64 with .NET Framework 4.8 or later and the .NET 10 SDK listed in [global.json](global.json), run these commands from the repository root.

```powershell
.\build.ps1
```

Add `-Run` to launch the app after building. Run the offline tests next.

```powershell
.\tests\OracleTracer.Tests\bin\Release\net48\OracleTracer.Tests.exe
```

See [docs/technical-reference.md](docs/technical-reference.md) for architecture notes, file storage, Oracle behavior details, and the manual verification checklist.
