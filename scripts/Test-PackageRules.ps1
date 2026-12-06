[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ZipPath,
    [string]$ExpectedVersion,
    [double]$WarnUncompressedMB = 90.0,
    [double]$MaxUncompressedMB = 100.0
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ExpectedVersion) {
    $ExpectedVersion = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
}

if (-not [IO.File]::Exists($ZipPath)) {
    throw "Release ZIP not found: $ZipPath"
}
$resolvedZip = (Get-Item -LiteralPath $ZipPath).FullName
$zipName = [IO.Path]::GetFileName($resolvedZip)

# 1. Asset filename contract (v1.2.0 / v1.3.0 AppUpdateManager regex)
if ($zipName -notmatch '^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$') {
    throw "MIG-02 FAIL: ZIP filename '$zipName' violates v1.3.0 AppUpdateManager asset regex."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$unsafeZipRegex = '[\\:\x00-\x1f<>"|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|(^|/)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)'
$requiredRootFiles = @(
    'PDFMathTranslate-Desktop.exe',
    'PDFMathTranslate-Updater.exe',
    'engine-manifest.json',
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'WebView2Loader.dll',
    'WebView2-LICENSE.txt',
    'LICENSE',
    'Install.ps1',
    'Install.cmd',
    'app-files.json'
)
$requiredV2Entries = @(
    "app/$ExpectedVersion/PDFMathTranslate.App.exe",
    "app/$ExpectedVersion/backend/pmt_bridge/pmt_bridge.py",
    "app/$ExpectedVersion/web/pdfviewer/web/viewer.html"
)

[long]$totalUncompressed = 0
$entryNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

$zip = [IO.Compression.ZipFile]::OpenRead($resolvedZip)
try {
    foreach ($entry in $zip.Entries) {
        $name = $entry.FullName
        if ($name -cmatch $unsafeZipRegex -or $name -match $unsafeZipRegex) {
            throw "MIG-02 FAIL: Unsafe ZIP entry matching v1.3.0 UnsafeZipRegex: '$name'"
        }
        if ($name -like '*.pdf' -or $name -like '*.log' -or $name -like '*config.v3.toml*' -or $name -like '*.pdb') {
            throw "MIG-02 FAIL: Forbidden file in release ZIP: '$name'"
        }
        if (-not $name.EndsWith('/')) {
            [void]$entryNames.Add($name)
            $totalUncompressed += $entry.Length
        }
    }
} finally {
    $zip.Dispose()
}

foreach ($req in $requiredRootFiles) {
    if (-not $entryNames.Contains($req)) {
        throw "MIG-02 FAIL: Missing required root file in ZIP: '$req'"
    }
}
foreach ($req in $requiredV2Entries) {
    if (-not $entryNames.Contains($req)) {
        throw "MIG-02 FAIL: Missing required v2 app file in ZIP: '$req'"
    }
}

# 2. Uncompressed size budget (C5 / R-4: v1.3.0 ExtractAppZipSafely limit is 100 MB)
$uncompressedMB = [Math]::Round($totalUncompressed / 1MB, 2)
$compressedMB = [Math]::Round((Get-Item -LiteralPath $resolvedZip).Length / 1MB, 2)
if ($totalUncompressed -gt [long]($MaxUncompressedMB * 1MB)) {
    throw "MIG-02 FAIL: Total uncompressed size ($uncompressedMB MB) exceeds v1.3.0 hard limit ($MaxUncompressedMB MB)."
}
if ($totalUncompressed -gt [long]($WarnUncompressedMB * 1MB)) {
    Write-Warning "MIG-02 WARN: Total uncompressed size ($uncompressedMB MB) exceeds warning threshold ($WarnUncompressedMB MB; hard limit $MaxUncompressedMB MB)."
}

# 3. Extract and verify versions + app-files.json SHA-256 & extra-file check
$tempExtract = Join-Path ([IO.Path]::GetTempPath()) ('pmt-pkg-rules-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($tempExtract)
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($resolvedZip, $tempExtract)

    $manifestObj = Get-Content -LiteralPath (Join-Path $tempExtract 'engine-manifest.json') -Raw | ConvertFrom-Json
    if ([string]$manifestObj.desktopAppVersion -ne $ExpectedVersion) {
        throw "MIG-02 FAIL: engine-manifest.json desktopAppVersion ('$($manifestObj.desktopAppVersion)') != expected '$ExpectedVersion'."
    }
    if (-not $manifestObj.dotnetRuntime -or -not $manifestObj.dotnetRuntime.packages -or $manifestObj.dotnetRuntime.packages.Count -lt 2) {
        throw "MIG-02 FAIL: engine-manifest.json missing dotnetRuntime.packages (windowsdesktop + core runtime)."
    }

    $expectedFvi = "$ExpectedVersion.0"
    foreach ($binRel in @('PDFMathTranslate-Desktop.exe', 'PDFMathTranslate-Updater.exe', "app\$ExpectedVersion\PDFMathTranslate.App.exe")) {
        $binPath = Join-Path $tempExtract $binRel
        $fvi = (Get-Item -LiteralPath $binPath).VersionInfo.FileVersion
        if ($fvi -ne $expectedFvi) {
            throw "MIG-02 FAIL: $binRel FileVersion ('$fvi') != '$expectedFvi'."
        }
    }

    $appFilesObj = Get-Content -LiteralPath (Join-Path $tempExtract 'app-files.json') -Raw | ConvertFrom-Json
    if ([int]$appFilesObj.format -ne 1) {
        throw "MIG-02 FAIL: app-files.json unsupported format: $($appFilesObj.format)"
    }
    if ([string]$appFilesObj.appVersion -ne $ExpectedVersion) {
        throw "MIG-02 FAIL: app-files.json appVersion ('$($appFilesObj.appVersion)') != '$ExpectedVersion'."
    }

    $listed = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($f in $appFilesObj.files) {
        $rel = [string]$f.path
        if (-not $listed.Add($rel)) {
            throw "MIG-02 FAIL: Duplicate entry in app-files.json: $rel"
        }
        $diskPath = Join-Path $tempExtract ($rel.Replace('/', '\'))
        if (-not [IO.File]::Exists($diskPath)) {
            throw "MIG-02 FAIL: Missing file listed in app-files.json: $rel"
        }
        $actualLen = (Get-Item -LiteralPath $diskPath).Length
        if ($actualLen -ne [long]$f.size) {
            throw "MIG-02 FAIL: Size mismatch for ${rel}: expected $($f.size), got $actualLen"
        }
        $actualSha = (Get-FileHash -LiteralPath $diskPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualSha -ne ([string]$f.sha256).ToLowerInvariant()) {
            throw "MIG-02 FAIL: SHA-256 mismatch for $rel"
        }
    }

    # Ensure zero unlisted files exist
    $allDiskFiles = Get-ChildItem -LiteralPath $tempExtract -Recurse -File
    foreach ($df in $allDiskFiles) {
        $rel = $df.FullName.Substring($tempExtract.Length + 1).Replace('\', '/')
        if ($rel -ieq 'app-files.json') { continue }
        if (-not $listed.Contains($rel)) {
            throw "MIG-02 FAIL: Unexpected unlisted file in ZIP: $rel"
        }
    }

    Write-Host "PASS [MIG-02]: $zipName verified (files=$($listed.Count), compressed=${compressedMB} MB, uncompressed=${uncompressedMB} MB / limit ${MaxUncompressedMB} MB, version=v$ExpectedVersion)."
} finally {
    if (Test-Path -LiteralPath $tempExtract) {
        Remove-Item -LiteralPath $tempExtract -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit 0
