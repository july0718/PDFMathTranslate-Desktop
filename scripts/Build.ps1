[CmdletBinding()]
param(
    [string]$OutputDir,
    [string]$WebView2Dir,
    [string]$WebView2Version = '1.0.3537.50',
    [string]$DevRoot,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'build' }
if (-not $DevRoot) {
    if ($env:PMT_DEV_ROOT) { $DevRoot = $env:PMT_DEV_ROOT }
    else { $DevRoot = Join-Path $repoRoot '.devenv' }
}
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

function Resolve-DotNet([string]$Root) {
    $devDotNet = Join-Path $Root 'sdk\dotnet.exe'
    if ([IO.File]::Exists($devDotNet)) {
        $env:DOTNET_CLI_HOME = Join-Path $Root 'clihome'
        $env:NUGET_PACKAGES = Join-Path $Root 'nuget'
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:DOTNET_NOLOGO = '1'
        return $devDotNet
    }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:DOTNET_NOLOGO = '1'
        return $cmd.Source
    }
    throw "dotnet SDK not found at '$devDotNet' or on PATH."
}

$dotnet = Resolve-DotNet -Root $DevRoot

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

# Restore and SHA-256 verify PDF.js viewer assets into vendor\pdfviewer
$restorePdfJs = Join-Path $PSScriptRoot 'Restore-PdfJs.ps1'
if ([IO.File]::Exists($restorePdfJs)) {
    & $restorePdfJs -DevRoot $DevRoot
}

$slnPath = Join-Path $repoRoot 'PDFMathTranslate-Desktop.sln'
& $dotnet build $slnPath -c $Configuration "-p:WebView2Dir=$resolvedWebView2" "-p:WebView2Version=$WebView2Version"
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

$launcherOut = Join-Path $repoRoot "src\Launcher\bin\$Configuration\net48\PDFMathTranslate-Desktop.exe"
$updaterOut = Join-Path $repoRoot "src\Updater\bin\$Configuration\net48\PDFMathTranslate-Updater.exe"
if (-not [IO.File]::Exists($launcherOut)) { throw "Missing built Launcher EXE: $launcherOut" }
if (-not [IO.File]::Exists($updaterOut)) { throw "Missing built Updater EXE: $updaterOut" }

$outDesktop = Join-Path $OutputDir 'PDFMathTranslate-Desktop.exe'
$outUpdater = Join-Path $OutputDir 'PDFMathTranslate-Updater.exe'
Copy-Item -LiteralPath $launcherOut -Destination $outDesktop -Force
Copy-Item -LiteralPath $updaterOut -Destination $outUpdater -Force

$b1 = Get-Item -LiteralPath $outDesktop
$b2 = Get-Item -LiteralPath $outUpdater
Write-Host "Built: $($b1.FullName) ($($b1.Length) bytes, v$($b1.VersionInfo.FileVersion))"
Write-Host "Built: $($b2.FullName) ($($b2.Length) bytes, v$($b2.VersionInfo.FileVersion))"
