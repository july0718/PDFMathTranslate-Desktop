[CmdletBinding()]
param(
    [string]$OutputDir,
    [string]$WebView2Dir,
    [string]$WebView2Version = '1.0.3537.50'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'build' }
$vendorDir = Join-Path $repoRoot ("vendor\webview2-$WebView2Version")

$versionFile = Join-Path $repoRoot 'VERSION'
$manifestSrc = Join-Path $repoRoot 'engine-manifest.json'
$appVersion = (Get-Content -LiteralPath $versionFile -Raw).Trim()
if ($appVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid VERSION format: '$appVersion' (expected X.Y.Z)"
}
if ([IO.File]::Exists($manifestSrc)) {
    $manifestObj = Get-Content -LiteralPath $manifestSrc -Raw | ConvertFrom-Json
    if ([string]$manifestObj.desktopAppVersion -ne $appVersion) {
        throw "Version mismatch: VERSION is '$appVersion' but engine-manifest.json desktopAppVersion is '$($manifestObj.desktopAppVersion)'"
    }
}

$requiredWebViewFiles = @(
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'WebView2Loader.dll',
    'WebView2-LICENSE.txt'
)

function Test-WebView2Files([string]$Dir) {
    if (-not $Dir -or -not (Test-Path -LiteralPath $Dir)) { return $false }
    foreach ($name in $requiredWebViewFiles) {
        if (-not [IO.File]::Exists((Join-Path $Dir $name))) { return $false }
    }
    return $true
}

function Restore-WebView2([string]$TargetDir, [string]$Version) {
    [void][IO.Directory]::CreateDirectory($TargetDir)
    $nupkgPath = Join-Path $TargetDir "Microsoft.Web.WebView2.$Version.nupkg"
    $url = "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$Version"
    Write-Host "Downloading Microsoft.Web.WebView2 $Version from NuGet..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $url -OutFile $nupkgPath -UseBasicParsing

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($nupkgPath)
    try {
        $map = @{
            'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
            'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
            'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.dll'
            'LICENSE.txt' = 'WebView2-LICENSE.txt'
        }
        foreach ($entryPath in $map.Keys) {
            $entry = $zip.GetEntry($entryPath)
            if ($null -eq $entry) {
                throw "Expected entry '$entryPath' not found in Microsoft.Web.WebView2.$Version.nupkg"
            }
            $dest = Join-Path $TargetDir $map[$entryPath]
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
        }
    } finally {
        $zip.Dispose()
        if ([IO.File]::Exists($nupkgPath)) { [IO.File]::Delete($nupkgPath) }
    }
}

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not [IO.File]::Exists($compiler)) {
    throw ".NET Framework 4.x C# compiler not found at: $compiler"
}

$resolvedWebView2 = $null
if (Test-WebView2Files $WebView2Dir) {
    $resolvedWebView2 = (Get-Item -LiteralPath $WebView2Dir).FullName
} elseif (Test-WebView2Files $vendorDir) {
    $resolvedWebView2 = $vendorDir
} else {
    Restore-WebView2 -TargetDir $vendorDir -Version $WebView2Version
    $resolvedWebView2 = $vendorDir
}

[void][IO.Directory]::CreateDirectory($OutputDir)
foreach ($name in $requiredWebViewFiles) {
    Copy-Item -LiteralPath (Join-Path $resolvedWebView2 $name) -Destination (Join-Path $OutputDir $name) -Force
}
if ([IO.File]::Exists($manifestSrc)) {
    Copy-Item -LiteralPath $manifestSrc -Destination (Join-Path $OutputDir 'engine-manifest.json') -Force
}

$asmInfoPath = Join-Path ([IO.Path]::GetTempPath()) ("pmt-asminfo-" + [Guid]::NewGuid().ToString('N').Substring(0, 8) + ".cs")
$asmInfoCode = @"
using System.Reflection;
[assembly: AssemblyTitle("PDFMathTranslate Desktop")]
[assembly: AssemblyProduct("PDFMathTranslate Desktop")]
[assembly: AssemblyVersion("$appVersion.0")]
[assembly: AssemblyFileVersion("$appVersion.0")]
[assembly: AssemblyInformationalVersion("$appVersion")]
"@
[IO.File]::WriteAllText($asmInfoPath, $asmInfoCode, [Text.UTF8Encoding]::new($false))

try {
    $iconPath = Join-Path $repoRoot 'assets\desktop.ico'
    $outDesktop = Join-Path $OutputDir 'PDFMathTranslate-Desktop.exe'
    $outUpdater = Join-Path $OutputDir 'PDFMathTranslate-Updater.exe'
    $coreDll = Join-Path $OutputDir 'Microsoft.Web.WebView2.Core.dll'
    $winFormsDll = Join-Path $OutputDir 'Microsoft.Web.WebView2.WinForms.dll'

    & $compiler `
        /nologo `
        /target:winexe `
        /platform:x64 `
        /optimize+ `
        /codepage:65001 `
        "/win32icon:$iconPath" `
        "/out:$outDesktop" `
        /r:System.Windows.Forms.dll `
        /r:System.Drawing.dll `
        /r:System.Web.Extensions.dll `
        /r:System.IO.Compression.dll `
        /r:System.IO.Compression.FileSystem.dll `
        "/r:$coreDll" `
        "/r:$winFormsDll" `
        $asmInfoPath `
        (Join-Path $repoRoot 'src\Launcher\Desktop.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\UpdateCoordinator.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Engine\EngineManager.cs') `
        (Join-Path $repoRoot 'src\Launcher\EngineDialog.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\AppUpdateManager.cs') `
        (Join-Path $repoRoot 'src\Launcher\AppUpdateDialog.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Maintenance\MaintenanceCore.cs') `
        (Join-Path $repoRoot 'src\Lifecycle.WinForms\MaintenanceDialog.cs')
    if ($LASTEXITCODE -ne 0) { throw "Desktop C# compiler failed with exit code $LASTEXITCODE" }

    & $compiler `
        /nologo `
        /target:winexe `
        /platform:x64 `
        /optimize+ `
        /codepage:65001 `
        "/win32icon:$iconPath" `
        "/out:$outUpdater" `
        /r:System.Windows.Forms.dll `
        /r:System.Drawing.dll `
        /r:System.Web.Extensions.dll `
        /r:System.IO.Compression.dll `
        /r:System.IO.Compression.FileSystem.dll `
        $asmInfoPath `
        (Join-Path $repoRoot 'src\Updater\UpdaterProgram.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\UpdateCoordinator.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Engine\EngineManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\AppUpdateManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Maintenance\MaintenanceCore.cs') `
        (Join-Path $repoRoot 'src\Lifecycle.WinForms\MaintenanceDialog.cs')
    if ($LASTEXITCODE -ne 0) { throw "Updater C# compiler failed with exit code $LASTEXITCODE" }

    $b1 = Get-Item -LiteralPath $outDesktop
    $b2 = Get-Item -LiteralPath $outUpdater
    Write-Host "Built: $($b1.FullName) ($($b1.Length) bytes, v$($b1.VersionInfo.FileVersion))"
    Write-Host "Built: $($b2.FullName) ($($b2.Length) bytes, v$($b2.VersionInfo.FileVersion))"
} finally {
    if ([IO.File]::Exists($asmInfoPath)) { [IO.File]::Delete($asmInfoPath) }
}
