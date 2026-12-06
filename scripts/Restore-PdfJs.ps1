[CmdletBinding()]
param(
    [string]$DevRoot,
    [string]$TargetDir,
    [switch]$AllowDownload,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $DevRoot) {
    $DevRoot = if ($env:PMT_DEV_ROOT) { $env:PMT_DEV_ROOT } else { Join-Path $repoRoot '.devenv' }
}
if (-not $TargetDir) {
    $TargetDir = Join-Path $repoRoot 'vendor\pdfviewer'
}

$version = (Get-Content -LiteralPath (Join-Path $repoRoot 'web\pdfviewer\VERSION') -Raw).Trim()
$expectedSha = (Get-Content -LiteralPath (Join-Path $repoRoot 'web\pdfviewer\SHA256') -Raw).Trim().ToLowerInvariant()
$zipName = "pdfjs-$version-dist.zip"
$localZip = Join-Path $DevRoot "downloads\pdfjs\$zipName"
$vendorZip = Join-Path $repoRoot "vendor\$zipName"
$bridgeSrc = Join-Path $repoRoot 'web\pdfviewer\pmt-bridge.js'
$stampPath = Join-Path $TargetDir '.pmt-pdfjs-stamp.json'

# Fast-path skip if already restored with matching version, SHA-256, and bridge hash
$bridgeHash = (Get-FileHash -LiteralPath $bridgeSrc -Algorithm SHA256).Hash.ToLowerInvariant()
if (-not $Force -and [IO.File]::Exists($stampPath) -and [IO.File]::Exists((Join-Path $TargetDir 'web\viewer.html'))) {
    try {
        $stamp = Get-Content -LiteralPath $stampPath -Raw | ConvertFrom-Json
        if ($stamp.version -eq $version -and $stamp.sha256 -eq $expectedSha -and $stamp.bridgeSha256 -eq $bridgeHash) {
            Write-Host "PDF.js $version already restored and verified at $TargetDir"
            return
        }
    } catch {
        # Re-restore on unreadable stamp.
    }
}

$zipPath = $null
if ([IO.File]::Exists($localZip)) {
    $zipPath = $localZip
} elseif ([IO.File]::Exists($vendorZip)) {
    $zipPath = $vendorZip
} elseif ($AllowDownload -or $env:CI -eq 'true' -or $env:GITHUB_ACTIONS -eq 'true') {
    $url = "https://github.com/mozilla/pdf.js/releases/download/v$version/$zipName"
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $vendorZip))
    Write-Host "Downloading official PDF.js release: $url"
    Invoke-WebRequest -Uri $url -OutFile $vendorZip -UseBasicParsing
    $zipPath = $vendorZip
} else {
    throw "PDF.js archive not found at '$localZip'. Place $zipName in DevRoot\downloads\pdfjs\ (or pass -AllowDownload in CI)."
}

$actualSha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha -ne $expectedSha) {
    throw "PDF.js SHA-256 mismatch for '$zipPath'. Expected: $expectedSha, Actual: $actualSha"
}
Write-Host "Verified PDF.js $version SHA-256: $actualSha"

# Excluded files: source maps, scripting sandbox (enableScripting=false), debugger, sample PDF, quickjs wasm
$excludedExact = @(
    'build/pdf.sandbox.mjs',
    'web/debugger.css',
    'web/debugger.mjs',
    'web/compressed.tracemonkey-pldi-09.pdf',
    'web/wasm/quickjs-eval.js',
    'web/wasm/quickjs-eval.wasm',
    'web/wasm/LICENSE_QUICKJS',
    'web/wasm/LICENSE_PDFJS_QUICKJS'
)

# v1.3.0 UnsafeZipRegex compliance check
$unsafeZipRegex = '^([A-Za-z]:|[\\/])|(^|[\\/])\.\.([\\/]|$)'

if (Test-Path -LiteralPath $TargetDir) {
    Remove-Item -LiteralPath $TargetDir -Recurse -Force
}
[void][IO.Directory]::CreateDirectory($TargetDir)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
$extractedCount = 0
$extractedBytes = [long]0
try {
    foreach ($entry in $archive.Entries) {
        $rel = $entry.FullName.Replace('\', '/')
        if ([string]::IsNullOrWhiteSpace($rel) -or $rel.EndsWith('/')) { continue }
        if ($rel -match $unsafeZipRegex) {
            throw "Unsafe ZIP entry rejected by UnsafeZipRegex: $rel"
        }
        if ($rel.EndsWith('.map', [StringComparison]::OrdinalIgnoreCase)) { continue }
        if ($excludedExact -contains $rel) { continue }

        $destPath = Join-Path $TargetDir ($rel.Replace('/', '\'))
        $destParent = Split-Path -Parent $destPath
        if ($destParent) { [void][IO.Directory]::CreateDirectory($destParent) }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destPath, $true)
        $extractedCount++
        $extractedBytes += $entry.Length
    }
} finally {
    $archive.Dispose()
}

# Copy our bridge script and favicon (prevents 404 console error on /favicon.ico)
Copy-Item -LiteralPath $bridgeSrc -Destination (Join-Path $TargetDir 'web\pmt-bridge.js') -Force
$icoSrc = Join-Path $repoRoot 'assets\desktop.ico'
if ([IO.File]::Exists($icoSrc)) {
    Copy-Item -LiteralPath $icoSrc -Destination (Join-Path $TargetDir 'favicon.ico') -Force
}

# Minimal 2-point patch to official web/viewer.html:
# Patch 1: Tighten CSP connect-src to same-origin https://pmt-viewer.local (no wildcard *) + object-src/frame-src 'none'
# Patch 2: Load pmt-bridge.js immediately before viewer.mjs so webviewerloaded sets AppOptions before run()
$viewerHtmlPath = Join-Path $TargetDir 'web\viewer.html'
$html = [IO.File]::ReadAllText($viewerHtmlPath, [Text.UTF8Encoding]::new($false))

$oldCspToken = 'connect-src * blob: data:;'
$newCspToken = "connect-src 'self' https://pmt-viewer.local https://pmt-doc.local blob: data:; object-src 'none'; frame-src 'none';"
if (-not $html.Contains($oldCspToken)) {
    throw "Expected CSP connect-src directive not found in web/viewer.html."
}
$html = $html.Replace($oldCspToken, $newCspToken)

$viewerScriptTag = '<script src="viewer.mjs" type="module"></script>'
$bridgeScriptTag = "<script src=`"pmt-bridge.js`" type=`"module`"></script>`n  $viewerScriptTag"
if (-not $html.Contains($viewerScriptTag)) {
    throw "Expected viewer.mjs script tag not found in web/viewer.html."
}
$html = $html.Replace($viewerScriptTag, $bridgeScriptTag)

[IO.File]::WriteAllText($viewerHtmlPath, $html, [Text.UTF8Encoding]::new($false))

$stampObj = @{
    version = $version
    sha256 = $expectedSha
    bridgeSha256 = $bridgeHash
    extractedFiles = $extractedCount
    extractedBytes = $extractedBytes
} | ConvertTo-Json
[IO.File]::WriteAllText($stampPath, $stampObj, [Text.UTF8Encoding]::new($false))

Write-Host ("Restored PDF.js {0} to {1} ({2} files, {3:N2} MB uncompressed)" -f $version, $TargetDir, $extractedCount, ($extractedBytes / 1MB))
