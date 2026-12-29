[CmdletBinding()]
param(
    [string]$BuildOutputPath,
    [string]$AssetsPath,
    [string]$QuickstartPath,
    [string]$OutputRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

if ([string]::IsNullOrWhiteSpace($BuildOutputPath)) {
    $BuildOutputPath = Join-Path $repoRoot 'src\OracleTracer.Desktop\bin\Release\net48'
}
if ([string]::IsNullOrWhiteSpace($AssetsPath)) {
    $AssetsPath = Join-Path $repoRoot 'src\OracleTracer.Desktop\obj\project.assets.json'
}
if ([string]::IsNullOrWhiteSpace($QuickstartPath)) {
    $QuickstartPath = Join-Path $repoRoot 'docs\portable-quickstart.txt'
}
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot '.tools\packages'
}

$resolvedBuildDir = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BuildOutputPath))
$resolvedAssetsPath = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AssetsPath))
$resolvedQuickstartPath = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($QuickstartPath))
$resolvedOutputRoot = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot))

function Get-NormalizedDirectoryPrefix {
    param([string]$Path)
    $full = [System.IO.Path]::GetFullPath($Path)
    if (-not $full.EndsWith('\', [System.StringComparison]::Ordinal)) {
        $full = $full + '\'
    }
    return $full
}

function Get-RelativeForwardPath {
    param(
        [string]$BaseDirectory,
        [string]$FullPath
    )
    $prefix = Get-NormalizedDirectoryPrefix -Path $BaseDirectory
    $normalized = [System.IO.Path]::GetFullPath($FullPath)
    if (-not $normalized.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Path is outside the expected base directory.'
    }
    return $normalized.Substring($prefix.Length).Replace('\', '/')
}

function Assert-PathUnderDirectory {
    param(
        [string]$CandidatePath,
        [string]$RootDirectory,
        [string]$Label
    )
    $rootPrefix = Get-NormalizedDirectoryPrefix -Path $RootDirectory
    $candidateFull = [System.IO.Path]::GetFullPath($CandidatePath)
    if (-not $candidateFull.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label resolves outside its expected root directory."
    }
    return $candidateFull
}

function Get-PropertyIgnoreCase {
    param(
        [object]$Object,
        [string]$Name
    )
    if ($null -eq $Object) {
        return $null
    }
    foreach ($prop in $Object.PSObject.Properties) {
        if ($prop.Name.Equals($Name, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $prop
        }
    }
    return $null
}

function Find-TopLevelFileIgnoreCase {
    param(
        [string]$DirectoryPath,
        [string]$FileName
    )
    foreach ($file in [System.IO.Directory]::GetFiles($DirectoryPath)) {
        $leaf = [System.IO.Path]::GetFileName($file)
        if ($leaf.Equals($FileName, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $file
        }
    }
    return $null
}

function Get-Sha256Hex {
    param([string]$FilePath)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($FilePath)
    try {
        [byte[]]$hashBytes = $sha.ComputeHash($stream)
        return ([System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant())
    } finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

function Copy-FileVerbatimVerified {
    param(
        [string]$SourcePath,
        [string]$DestinationPath,
        [string]$Label
    )
    [System.IO.File]::Copy($SourcePath, $DestinationPath, $false)
    $sourceHash = Get-Sha256Hex -FilePath $SourcePath
    $destHash = Get-Sha256Hex -FilePath $DestinationPath
    if (-not $sourceHash.Equals($destHash, [System.StringComparison]::Ordinal)) {
        throw "Verbatim copy verification failed for $Label."
    }
}

function Assert-NoLocalPathLeaks {
    param(
        [string]$FilePath,
        [string[]]$ForbiddenValues,
        [string]$Label
    )
    $text = [System.IO.File]::ReadAllText($FilePath)
    foreach ($value in $ForbiddenValues) {
        if ([string]::IsNullOrWhiteSpace($value) -or $value.Length -lt 4) {
            continue
        }
        if ($text.IndexOf($value, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            throw "Unexpected local path detected in $Label."
        }
    }
}

function Add-ForbiddenPathVariants {
    param(
        [System.Collections.Generic.List[string]]$List,
        [string]$PathValue
    )
    if ([string]::IsNullOrWhiteSpace($PathValue)) {
        return
    }
    $trimmed = $PathValue.Trim().TrimEnd('\', '/')
    if ($trimmed.Length -lt 4) {
        return
    }
    $List.Add($trimmed)
    $List.Add($trimmed.Replace('\', '/'))
}

if (-not (Test-Path -LiteralPath $resolvedBuildDir -PathType Container)) {
    throw 'Release net48 build output directory not found. Run .\build.ps1 first.'
}
if (-not (Test-Path -LiteralPath $resolvedAssetsPath -PathType Leaf)) {
    throw 'Desktop project.assets.json not found. Run .\build.ps1 first.'
}
if (-not (Test-Path -LiteralPath $resolvedQuickstartPath -PathType Leaf)) {
    throw 'Quickstart file docs\portable-quickstart.txt not found.'
}

$allowedRuntimeFiles = @(
    'OracleTracer.exe',
    'OracleTracer.exe.config',
    'OracleTracer.Core.dll',
    'OracleTracer.Oracle.dll',
    'OracleTracer.TraceEngine.dll',
    'Oracle.ManagedDataAccess.dll',
    'Microsoft.Bcl.AsyncInterfaces.dll',
    'System.Buffers.dll',
    'System.Formats.Asn1.dll',
    'System.IO.Pipelines.dll',
    'System.Memory.dll',
    'System.Numerics.Vectors.dll',
    'System.Runtime.CompilerServices.Unsafe.dll',
    'System.Text.Encodings.Web.dll',
    'System.Text.Json.dll',
    'System.Threading.Tasks.Extensions.dll'
)

foreach ($fileName in $allowedRuntimeFiles) {
    $sourcePath = Join-Path $resolvedBuildDir $fileName
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "Required build output file is missing: $fileName"
    }
}

$exePath = Join-Path $resolvedBuildDir 'OracleTracer.exe'
$versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exePath)
$productVersion = $versionInfo.ProductVersion
if ([string]::IsNullOrWhiteSpace($productVersion)) {
    throw 'OracleTracer.exe does not expose a ProductVersion.'
}
$productVersion = $productVersion.Trim()
if ($productVersion.Contains('..') -or ($productVersion -notmatch '^[0-9]+(\.[0-9]+){1,3}(-[0-9A-Za-z.-]+)?$')) {
    throw "Unexpected ProductVersion '$productVersion' in OracleTracer.exe."
}

$packageBaseName = "Advanced-Oracle-Tracer-v$productVersion-win-x64"
$zipFileName = "$packageBaseName.zip"
$zipShaFileName = "$zipFileName.sha256"

$runtimePackages = @(
    [pscustomobject]@{ Id = 'Oracle.ManagedDataAccess'; IsMicrosoft = $false; RequireLicenseFile = $true },
    [pscustomobject]@{ Id = 'Microsoft.Bcl.AsyncInterfaces'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Buffers'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Formats.Asn1'; IsMicrosoft = $true; RequireLicenseFile = $true },
    [pscustomobject]@{ Id = 'System.IO.Pipelines'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Memory'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Numerics.Vectors'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Runtime.CompilerServices.Unsafe'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Text.Encodings.Web'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Text.Json'; IsMicrosoft = $true; RequireLicenseFile = $false },
    [pscustomobject]@{ Id = 'System.Threading.Tasks.Extensions'; IsMicrosoft = $true; RequireLicenseFile = $false }
)

$assets = [System.IO.File]::ReadAllText($resolvedAssetsPath) | ConvertFrom-Json
$packageFoldersProp = Get-PropertyIgnoreCase -Object $assets -Name 'packageFolders'
$librariesProp = Get-PropertyIgnoreCase -Object $assets -Name 'libraries'
$targetsProp = Get-PropertyIgnoreCase -Object $assets -Name 'targets'
if ($null -eq $packageFoldersProp -or $null -eq $librariesProp -or $null -eq $targetsProp) {
    throw 'project.assets.json is missing packageFolders, libraries, or targets.'
}

$targetProp = Get-PropertyIgnoreCase -Object $targetsProp.Value -Name 'net48'
if ($null -eq $targetProp) {
    $targetProp = Get-PropertyIgnoreCase -Object $targetsProp.Value -Name '.NETFramework,Version=v4.8'
}
if ($null -eq $targetProp) {
    throw 'project.assets.json does not contain target net48 or .NETFramework,Version=v4.8.'
}

$packageFolderPrefixes = New-Object 'System.Collections.Generic.List[string]'
foreach ($folderProp in $packageFoldersProp.Value.PSObject.Properties) {
    if (-not [string]::IsNullOrWhiteSpace($folderProp.Name)) {
        $packageFolderPrefixes.Add((Get-NormalizedDirectoryPrefix -Path $folderProp.Name))
    }
}
if ($packageFolderPrefixes.Count -eq 0) {
    throw 'project.assets.json does not list any NuGet packageFolders.'
}

$resolvedPackages = New-Object 'System.Collections.Generic.List[object]'
foreach ($pkgDef in $runtimePackages) {
    $pkgMatches = New-Object 'System.Collections.Generic.List[object]'
    foreach ($entry in $targetProp.Value.PSObject.Properties) {
        $slashIndex = $entry.Name.IndexOf('/')
        if ($slashIndex -le 0 -or $slashIndex -ge ($entry.Name.Length - 1)) {
            continue
        }
        $entryId = $entry.Name.Substring(0, $slashIndex)
        $entryVersion = $entry.Name.Substring($slashIndex + 1)
        if ($entryId.Equals($pkgDef.Id, [System.StringComparison]::OrdinalIgnoreCase)) {
            $pkgMatches.Add([pscustomobject]@{
                Key = $entry.Name
                Version = $entryVersion
            })
        }
    }
    if ($pkgMatches.Count -ne 1) {
        throw "Expected exactly 1 resolved version for package $($pkgDef.Id) in project.assets.json; found $($pkgMatches.Count)."
    }

    $match = $pkgMatches[0]
    $libProp = Get-PropertyIgnoreCase -Object $librariesProp.Value -Name $match.Key
    if ($null -eq $libProp) {
        throw "Library entry missing in project.assets.json for $($pkgDef.Id) $($match.Version)."
    }
    $libTypeProp = Get-PropertyIgnoreCase -Object $libProp.Value -Name 'type'
    $libPathProp = Get-PropertyIgnoreCase -Object $libProp.Value -Name 'path'
    if ($null -eq $libTypeProp -or -not ([string]$libTypeProp.Value).Equals('package', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Library entry for $($pkgDef.Id) $($match.Version) is not a NuGet package."
    }
    if ($null -eq $libPathProp -or [string]::IsNullOrWhiteSpace([string]$libPathProp.Value)) {
        throw "Library path missing in project.assets.json for $($pkgDef.Id) $($match.Version)."
    }

    $relPackagePath = ([string]$libPathProp.Value).Replace('/', '\')
    if ([System.IO.Path]::IsPathRooted($relPackagePath)) {
        throw "Library path for $($pkgDef.Id) $($match.Version) must be relative."
    }
    foreach ($segment in $relPackagePath.Split('\')) {
        if ($segment -eq '..') {
            throw "Library path for $($pkgDef.Id) $($match.Version) contains path traversal."
        }
    }

    $foundDir = $null
    foreach ($folderPrefix in $packageFolderPrefixes) {
        $candidate = Assert-PathUnderDirectory -CandidatePath (Join-Path $folderPrefix $relPackagePath) -RootDirectory $folderPrefix -Label "NuGet package $($pkgDef.Id)"
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            $foundDir = $candidate
            break
        }
    }
    if ($null -eq $foundDir) {
        throw "NuGet package directory not found in cache for $($pkgDef.Id) $($match.Version)."
    }

    $licenseSource = Find-TopLevelFileIgnoreCase -DirectoryPath $foundDir -FileName 'LICENSE.txt'
    if ($pkgDef.RequireLicenseFile -and $null -eq $licenseSource) {
        throw "Required LICENSE.txt not found for package $($pkgDef.Id) $($match.Version)."
    }
    $noticesSource = Find-TopLevelFileIgnoreCase -DirectoryPath $foundDir -FileName 'THIRD-PARTY-NOTICES.TXT'

    $resolvedPackages.Add([pscustomobject]@{
        Id = $pkgDef.Id
        Version = $match.Version
        IsMicrosoft = $pkgDef.IsMicrosoft
        LicenseSource = $licenseSource
        NoticesSource = $noticesSource
        LicenseRel = $null
        NoticesRel = $null
    })
}

$runId = '{0}-{1}' -f [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'), ([Guid]::NewGuid().ToString('N').Substring(0, 8))
$runDir = Join-Path $resolvedOutputRoot ("run-$runId")
if (Test-Path -LiteralPath $runDir) {
    throw 'Unique run directory already exists.'
}
$stageParent = Join-Path $runDir 'stage'
$stageDir = Join-Path $stageParent $packageBaseName
[void][System.IO.Directory]::CreateDirectory($stageDir)
if ([System.IO.Directory]::GetFileSystemEntries($stageDir).Length -ne 0) {
    throw 'Staging directory is not empty.'
}

$expectedRelativePaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

foreach ($fileName in $allowedRuntimeFiles) {
    $src = Join-Path $resolvedBuildDir $fileName
    $dst = Join-Path $stageDir $fileName
    [System.IO.File]::Copy($src, $dst, $false)
    [void]$expectedRelativePaths.Add($fileName)
}

$stagedQuickstartPath = Join-Path $stageDir 'portable-quickstart.txt'
[System.IO.File]::Copy($resolvedQuickstartPath, $stagedQuickstartPath, $false)
[void]$expectedRelativePaths.Add('portable-quickstart.txt')

$licensesDir = Join-Path $stageDir 'licenses'
[void][System.IO.Directory]::CreateDirectory($licensesDir)

foreach ($pkg in $resolvedPackages) {
    if ($null -eq $pkg.LicenseSource -and $null -eq $pkg.NoticesSource) {
        continue
    }
    $pkgLicensesDir = Join-Path $licensesDir $pkg.Id
    [void][System.IO.Directory]::CreateDirectory($pkgLicensesDir)

    if ($null -ne $pkg.LicenseSource) {
        $leaf = [System.IO.Path]::GetFileName($pkg.LicenseSource)
        $dst = Join-Path $pkgLicensesDir $leaf
        Copy-FileVerbatimVerified -SourcePath $pkg.LicenseSource -DestinationPath $dst -Label "$($pkg.Id) $leaf"
        $pkg.LicenseRel = "licenses/$($pkg.Id)/$leaf"
        [void]$expectedRelativePaths.Add($pkg.LicenseRel)
    }

    if ($null -ne $pkg.NoticesSource) {
        $leaf = [System.IO.Path]::GetFileName($pkg.NoticesSource)
        $dst = Join-Path $pkgLicensesDir $leaf
        Copy-FileVerbatimVerified -SourcePath $pkg.NoticesSource -DestinationPath $dst -Label "$($pkg.Id) $leaf"
        $pkg.NoticesRel = "licenses/$($pkg.Id)/$leaf"
        [void]$expectedRelativePaths.Add($pkg.NoticesRel)
    }
}

$oraclePkg = $null
$sysFormatsPkg = $null
$microsoftPkgs = New-Object 'System.Collections.Generic.List[object]'
foreach ($pkg in $resolvedPackages) {
    if ($pkg.Id.Equals('Oracle.ManagedDataAccess', [System.StringComparison]::OrdinalIgnoreCase)) {
        $oraclePkg = $pkg
    } elseif ($pkg.IsMicrosoft) {
        $microsoftPkgs.Add($pkg)
        if ($pkg.Id.Equals('System.Formats.Asn1', [System.StringComparison]::OrdinalIgnoreCase)) {
            $sysFormatsPkg = $pkg
        }
    }
}
if ($null -eq $oraclePkg -or $null -eq $oraclePkg.LicenseRel) {
    throw 'Oracle.ManagedDataAccess license was not staged.'
}
if ($null -eq $sysFormatsPkg -or $null -eq $sysFormatsPkg.LicenseRel) {
    throw 'System.Formats.Asn1 MIT license was not staged.'
}

$noticeLines = New-Object 'System.Collections.Generic.List[string]'
$noticeLines.Add("Advanced Oracle Tracer v$productVersion (win-x64)")
$noticeLines.Add('Third-Party Software Notices')
$noticeLines.Add('================================================')
$noticeLines.Add('')
$noticeLines.Add('This package redistributes only the required runtime assemblies and')
$noticeLines.Add('applicable license notices. No local paths, SDK files, credentials,')
$noticeLines.Add('debug symbols, or trace data are included.')
$noticeLines.Add('')
$noticeLines.Add('Oracle Managed Driver')
$noticeLines.Add('---------------------')
$oracleLine = "  - $($oraclePkg.Id) $($oraclePkg.Version) (license: $($oraclePkg.LicenseRel), copied verbatim)"
if ($null -ne $oraclePkg.NoticesRel) {
    $oracleLine = "$oracleLine; third-party notices: $($oraclePkg.NoticesRel)"
}
$noticeLines.Add($oracleLine)
$noticeLines.Add('')
$noticeLines.Add('Microsoft Runtime NuGet Packages (MIT License)')
$noticeLines.Add('----------------------------------------------')
$noticeLines.Add('The following bundled runtime packages are licensed under the MIT License.')
$noticeLines.Add("See $($sysFormatsPkg.LicenseRel) for the verbatim MIT license text")
$noticeLines.Add('included with System.Formats.Asn1.')
$noticeLines.Add('')
$noticeLines.Add('Copyright attributions (listed separately):')
$noticeLines.Add('  - Microsoft Corporation: Copyright (c) Microsoft Corporation. All rights reserved.')
$noticeLines.Add('  - .NET Foundation: Copyright (c) .NET Foundation and Contributors')
$noticeLines.Add('')
$noticeLines.Add('Included Microsoft runtime packages:')
foreach ($pkg in $microsoftPkgs) {
    $parts = New-Object 'System.Collections.Generic.List[string]'
    $parts.Add('license: MIT')
    if ($null -ne $pkg.LicenseRel) {
        $parts.Add("verbatim license: $($pkg.LicenseRel)")
    }
    if ($null -ne $pkg.NoticesRel) {
        $parts.Add("third-party notices: $($pkg.NoticesRel)")
    }
    $noticeLines.Add("  - $($pkg.Id) $($pkg.Version) ($($parts -join '; '))")
}
$noticeLines.Add('')

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$combinedNoticesPath = Join-Path $licensesDir 'THIRD-PARTY-NOTICES.txt'
$combinedNoticesText = [string]::Join("`r`n", $noticeLines)
[System.IO.File]::WriteAllText($combinedNoticesPath, $combinedNoticesText, $utf8NoBom)
[void]$expectedRelativePaths.Add('licenses/THIRD-PARTY-NOTICES.txt')

$forbiddenPathValues = New-Object 'System.Collections.Generic.List[string]'
Add-ForbiddenPathVariants -List $forbiddenPathValues -PathValue $repoRoot
foreach ($folderPrefix in $packageFolderPrefixes) {
    Add-ForbiddenPathVariants -List $forbiddenPathValues -PathValue $folderPrefix
}
Add-ForbiddenPathVariants -List $forbiddenPathValues -PathValue $env:USERPROFILE
Add-ForbiddenPathVariants -List $forbiddenPathValues -PathValue $env:LOCALAPPDATA
[string[]]$forbiddenArray = $forbiddenPathValues.ToArray()

Assert-NoLocalPathLeaks -FilePath $stagedQuickstartPath -ForbiddenValues $forbiddenArray -Label 'portable-quickstart.txt'
Assert-NoLocalPathLeaks -FilePath $combinedNoticesPath -ForbiddenValues $forbiddenArray -Label 'licenses/THIRD-PARTY-NOTICES.txt'

$stagedFiles = New-Object 'System.Collections.Generic.List[string]'
foreach ($file in [System.IO.Directory]::GetFiles($stageDir, '*', [System.IO.SearchOption]::AllDirectories)) {
    $relPath = Get-RelativeForwardPath -BaseDirectory $stageDir -FullPath $file
    if ($relPath.EndsWith('.pdb', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Unexpected debug symbol file in staging directory: $relPath"
    }
    if (-not $expectedRelativePaths.Contains($relPath)) {
        throw "Unexpected file in staging directory: $relPath"
    }
    $stagedFiles.Add($relPath)
}
if ($stagedFiles.Count -ne $expectedRelativePaths.Count) {
    throw "Staged file count mismatch: expected $($expectedRelativePaths.Count), found $($stagedFiles.Count)."
}

$stagedFiles.Sort([System.StringComparer]::Ordinal)
$manifestLines = New-Object 'System.Collections.Generic.List[string]'
foreach ($relPath in $stagedFiles) {
    $fullPath = Join-Path $stageDir ($relPath -replace '/', '\')
    $hash = Get-Sha256Hex -FilePath $fullPath
    $manifestLines.Add("$hash  $relPath")
}
$manifestText = ([string]::Join("`n", $manifestLines)) + "`n"
$manifestPath = Join-Path $stageDir 'SHA256SUMS.txt'
[System.IO.File]::WriteAllText($manifestPath, $manifestText, $utf8NoBom)
Assert-NoLocalPathLeaks -FilePath $manifestPath -ForbiddenValues $forbiddenArray -Label 'SHA256SUMS.txt'

$allArchiveEntries = New-Object 'System.Collections.Generic.List[string]'
foreach ($relPath in $stagedFiles) {
    $allArchiveEntries.Add($relPath)
}
$allArchiveEntries.Add('SHA256SUMS.txt')
$allArchiveEntries.Sort([System.StringComparer]::Ordinal)

$zipPath = Join-Path $runDir $zipFileName
$zipStream = New-Object System.IO.FileStream(
    $zipPath,
    [System.IO.FileMode]::CreateNew,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::None)
try {
    $archive = New-Object System.IO.Compression.ZipArchive(
        $zipStream,
        [System.IO.Compression.ZipArchiveMode]::Create,
        $false)
    try {
        foreach ($relPath in $allArchiveEntries) {
            $sourceFile = Join-Path $stageDir ($relPath -replace '/', '\')
            $entryName = "$packageBaseName/$relPath"
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $sourceFile,
                $entryName,
                [System.IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {
        $archive.Dispose()
    }
} finally {
    $zipStream.Dispose()
}

$zipHash = Get-Sha256Hex -FilePath $zipPath
$zipShaPath = Join-Path $runDir $zipShaFileName
[System.IO.File]::WriteAllText($zipShaPath, "$zipHash  $zipFileName`n", $utf8NoBom)

Write-Host "Package version: $productVersion"
Write-Host "Stage directory: $stageDir"
Write-Host "ZIP archive:     $zipPath"
Write-Host "ZIP SHA-256:     $zipShaPath"
Write-Host "SHA-256:         $zipHash"
Write-Host "Packaged files:  $($allArchiveEntries.Count)"
