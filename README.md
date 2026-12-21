# Advanced Oracle Tracer

A Windows desktop tool in development for tracing selected Oracle sessions and inspecting SQL trace files.

[Open the HTML prototype](index.html) locally in a browser. It uses simulated sessions and supports basic local trace previews. The WPF application currently checks startup and driver loading only.

![Single-screen prototype with simulated sessions and SQL events](preview.png)

## Build and verify

Use Windows x64 with .NET Framework 4.8 or later and the .NET 10 SDK specified in [global.json](global.json). Install the SDK on PATH or extract it into `.tools/dotnet`. The first restore requires NuGet access.

```powershell
.\build.ps1
```

This builds Release and runs the hidden startup check without opening a database connection. Add `-Run` to show the startup window. Use `-Offline` after a successful restore on the same machine.

## Contributing

[Open an issue](https://github.com/watheek-div/advanced-oracle-tracer/issues/new) before starting work. Follow the [branch and pull request workflow](AGENTS.md). Use synthetic data in public examples.
