param([switch]$Offline, [switch]$Run)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
$oldPath = $env:Path
$oldRoot = $env:DOTNET_ROOT
try {
    $localSdk = Join-Path $PSScriptRoot '.tools\dotnet'
    if (Test-Path "$localSdk\dotnet.exe") {
        $env:DOTNET_ROOT = $localSdk
        $env:Path = "$localSdk;$oldPath"
    }
    if (!$Offline) {
        dotnet restore OracleTracer.sln --locked-mode
        if ($LASTEXITCODE) { throw 'Restore failed' }
    }
    dotnet build OracleTracer.sln --configuration Release --no-restore
    if ($LASTEXITCODE) { throw 'Build failed' }
    $app = Join-Path $PSScriptRoot 'src\OracleTracer.Desktop\bin\Release\net48\OracleTracer.exe'
    $check = Start-Process -FilePath $app -ArgumentList '--check' -WindowStyle Hidden -PassThru -Wait
    if ($check.ExitCode -ne 0) { throw "WPF startup check failed ($($check.ExitCode))" }
    Write-Host "WPF x64 and Oracle driver startup check passed. $app"
    if ($Run) { Start-Process -FilePath $app }
} finally {
    $env:Path = $oldPath
    $env:DOTNET_ROOT = $oldRoot
    Pop-Location
}
