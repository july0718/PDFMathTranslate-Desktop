[CmdletBinding()]
param(
    [string]$Version,
    [string]$BuildDir,
    [string]$DistDir
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $Version = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
}
if (-not $BuildDir) { $BuildDir = Join-Path $repoRoot 'build' }
if (-not $DistDir) { $DistDir = Join-Path $repoRoot 'dist' }

$packageBase = "PDFMathTranslate-Desktop-v$Version-win64"
$stageDir = Join-Path $DistDir $packageBase
$zipPath = Join-Path $DistDir ($packageBase + '.zip')
$shaPath = $zipPath + '.sha256'

$buildFiles = @(
    'PDFMathTranslate-Desktop.exe',
    'PDFMathTranslate-Updater.exe',
    'engine-manifest.json',
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'WebView2Loader.dll',
    'WebView2-LICENSE.txt'
)
foreach ($name in $buildFiles) {
    $full = Join-Path $BuildDir $name
    if (-not [IO.File]::Exists($full)) {
        throw "Required build artifact missing: $full. Run scripts/Build.ps1 first."
    }
}

[void][IO.Directory]::CreateDirectory($DistDir)
if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
if (Test-Path -LiteralPath $shaPath) { Remove-Item -LiteralPath $shaPath -Force }
[void][IO.Directory]::CreateDirectory($stageDir)

try {
    foreach ($name in $buildFiles) {
        Copy-Item -LiteralPath (Join-Path $BuildDir $name) -Destination (Join-Path $stageDir $name)
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'installer\Install.ps1') -Destination (Join-Path $stageDir 'Install.ps1')
    Copy-Item -LiteralPath (Join-Path $repoRoot 'installer\Install.cmd') -Destination (Join-Path $stageDir 'Install.cmd')
    foreach ($doc in @('README.md', 'README_ko.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        $docPath = Join-Path $repoRoot $doc
        if ([IO.File]::Exists($docPath)) {
            Copy-Item -LiteralPath $docPath -Destination (Join-Path $stageDir $doc)
        }
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($shaPath, "$hash  $($packageBase).zip`n", (New-Object System.Text.UTF8Encoding($false)))

    Write-Host "Packaged: $zipPath"
    Write-Host "SHA-256:  $hash"
} finally {
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
}
