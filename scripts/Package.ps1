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

    $pdfViewerVendor = Join-Path $repoRoot 'vendor\pdfviewer'
    if (Test-Path -LiteralPath $pdfViewerVendor) {
        $pdfViewerDest = Join-Path $stageDir 'web\pdfviewer'
        [void][IO.Directory]::CreateDirectory($pdfViewerDest)
        Copy-Item -Path (Join-Path $pdfViewerVendor '*') -Destination $pdfViewerDest -Recurse -Force
        $stampInStage = Join-Path $pdfViewerDest '.pmt-pdfjs-stamp.json'
        if ([IO.File]::Exists($stampInStage)) { Remove-Item -LiteralPath $stampInStage -Force }
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

    # Validate every packaged ZIP entry against v1.3.0 UnsafeZipRegex
    $unsafeZipRegex = '^([A-Za-z]:|[\\/])|(^|[\\/])\.\.([\\/]|$)'
    $verifyArchive = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($entry in $verifyArchive.Entries) {
            if ($entry.FullName -match $unsafeZipRegex) {
                throw "Packaged ZIP contains unsafe entry matching UnsafeZipRegex: $($entry.FullName)"
            }
        }
    } finally {
        $verifyArchive.Dispose()
    }

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($shaPath, "$hash  $($packageBase).zip`n", (New-Object System.Text.UTF8Encoding($false)))

    Write-Host "Packaged ZIP: $zipPath"
    Write-Host "ZIP SHA-256:  $hash"

    # Build single-file Setup EXE embedding the verified release ZIP as payload.zip
    $setupName = "PDFMathTranslate-Desktop-Setup-v$Version-win64.exe"
    $setupPath = Join-Path $DistDir $setupName
    $setupShaPath = $setupPath + '.sha256'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $iconPath = Join-Path $repoRoot 'assets\desktop.ico'
    $asmInfoPath = Join-Path ([IO.Path]::GetTempPath()) ("pmt-setup-asm-" + [Guid]::NewGuid().ToString('N').Substring(0, 8) + ".cs")
    $asmInfoCode = @"
using System.Reflection;
[assembly: AssemblyTitle("PDFMathTranslate Desktop Setup")]
[assembly: AssemblyProduct("PDFMathTranslate Desktop")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
[assembly: AssemblyInformationalVersion("$Version")]
"@
    [IO.File]::WriteAllText($asmInfoPath, $asmInfoCode, [Text.UTF8Encoding]::new($false))
    try {
        & $compiler `
            /nologo `
            /target:winexe `
            /platform:x64 `
            /optimize+ `
            /codepage:65001 `
            "/win32icon:$iconPath" `
            "/out:$setupPath" `
            "/resource:$zipPath,payload.zip" `
            /r:System.Windows.Forms.dll `
            /r:System.Drawing.dll `
            /r:System.Web.Extensions.dll `
            /r:System.IO.Compression.dll `
            /r:System.IO.Compression.FileSystem.dll `
            $asmInfoPath `
            (Join-Path $repoRoot 'src\Setup\SetupApp.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Json\JsonCompat.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Maintenance\MaintenanceCore.cs') `
            (Join-Path $repoRoot 'src\Lifecycle.WinForms\MaintenanceDialog.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Update\UpdateCoordinator.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Process\JobObjectProcess.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Engine\EngineManager.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Update\AppUpdateManager.cs')
        if ($LASTEXITCODE -ne 0) { throw "Setup EXE compile failed ($LASTEXITCODE)" }
    } finally {
        if ([IO.File]::Exists($asmInfoPath)) { [IO.File]::Delete($asmInfoPath) }
    }

    $setupHash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($setupShaPath, "$setupHash  $setupName`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Packaged Setup: $setupPath ($((Get-Item $setupPath).Length) bytes)"
    Write-Host "Setup SHA-256:  $setupHash"
} finally {
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
}
