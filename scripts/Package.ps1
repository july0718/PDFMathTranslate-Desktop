[CmdletBinding()]
param(
    [string]$Version,
    [string]$BuildDir,
    [string]$DistDir,
    [string]$DevRoot
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $Version = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
}
if (-not $BuildDir) { $BuildDir = Join-Path $repoRoot 'build' }
if (-not $DistDir) { $DistDir = Join-Path $repoRoot 'dist' }
if (-not $DevRoot) {
    if ($env:PMT_DEV_ROOT) { $DevRoot = $env:PMT_DEV_ROOT }
    else { $DevRoot = Join-Path $repoRoot '.devenv' }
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

    # Publish v2 WPF App (framework-dependent, app-relative ..\..\dotnet) into app\<Version>\
    $appPublishDir = Join-Path $stageDir ("app\" + $Version)
    [void][IO.Directory]::CreateDirectory($appPublishDir)
    $appProj = Join-Path $repoRoot 'src\App\PDFMathTranslate.App.csproj'
    & $dotnet publish $appProj -c Release -r win-x64 --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $appPublishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish for PDFMathTranslate.App failed with exit code $LASTEXITCODE"
    }

    # Strip debug symbols / stamp / IntelliSense XML docs from staged app payload
    Get-ChildItem -LiteralPath $appPublishDir -Recurse -File -Filter '*.pdb' -ErrorAction SilentlyContinue | Remove-Item -Force
    $stampInApp = Join-Path $appPublishDir 'web\pdfviewer\.pmt-pdfjs-stamp.json'
    if ([IO.File]::Exists($stampInApp)) { Remove-Item -LiteralPath $stampInApp -Force }

    # Generate deterministic app-files.json covering every file in $stageDir
    $stagedFiles = Get-ChildItem -LiteralPath $stageDir -Recurse -File | Sort-Object { $_.FullName.Substring($stageDir.Length + 1).Replace('\', '/').ToLowerInvariant() }
    $manifestEntries = New-Object 'System.Collections.Generic.List[object]'
    foreach ($f in $stagedFiles) {
        $rel = $f.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
        if ($rel -ieq 'app-files.json') { continue }
        $sha = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $manifestEntries.Add([ordered]@{
            path = $rel
            size = [long]$f.Length
            sha256 = $sha
        })
    }
    $appFilesManifest = [ordered]@{
        format = 1
        appVersion = $Version
        files = $manifestEntries.ToArray()
    }
    $appFilesPath = Join-Path $stageDir 'app-files.json'
    [IO.File]::WriteAllText($appFilesPath, ($appFilesManifest | ConvertTo-Json -Depth 4 -Compress), (New-Object System.Text.UTF8Encoding($false)))

    # Always emit POSIX forward-slash ZIP entry names (Windows PowerShell 5.1's CreateFromDirectory emits backslashes, which violate v1.3.0 UnsafeZipRegex)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $allZipFiles = Get-ChildItem -LiteralPath $stageDir -Recurse -File | Sort-Object { $_.FullName.Substring($stageDir.Length + 1).Replace('\', '/').ToLowerInvariant() }
    $zipArchive = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($zf in $allZipFiles) {
            $entryName = $zf.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zipArchive, $zf.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {
        $zipArchive.Dispose()
    }

    # Validate packaged release ZIP against MIG-02 rules (v1.3.0 UnsafeZipRegex, <100MB uncompressed, FileVersion, app-files.json)
    $pkgRulesScript = Join-Path $PSScriptRoot 'Test-PackageRules.ps1'
    & $pkgRulesScript -ZipPath $zipPath -ExpectedVersion $Version
    if ($LASTEXITCODE -ne 0) {
        throw "Test-PackageRules.ps1 failed for $zipPath ($LASTEXITCODE)"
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
            (Join-Path $repoRoot 'src\Lifecycle\Update\PackageManifest.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Activity\ActivityRegistry.cs') `
            (Join-Path $repoRoot 'src\Lifecycle\Runtime\RuntimeManager.cs') `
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
