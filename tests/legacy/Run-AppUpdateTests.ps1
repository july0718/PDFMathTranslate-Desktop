$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$updaterExe = Join-Path $repoRoot 'build\PDFMathTranslate-Updater.exe'
if (-not [IO.File]::Exists($updaterExe)) {
    throw "PDFMathTranslate-Updater.exe not found at $updaterExe. Run scripts/Build.ps1 first."
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('pmt-appupdate-runner-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($tmp)

try {
    $testExe = Join-Path $tmp 'AppUpdateTests.exe'
    & $compiler `
        /nologo `
        /target:exe `
        /platform:x64 `
        /optimize+ `
        /codepage:65001 `
        "/out:$testExe" `
        /r:System.Web.Extensions.dll `
        /r:System.IO.Compression.dll `
        /r:System.IO.Compression.FileSystem.dll `
        (Join-Path $PSScriptRoot 'AppUpdateTests.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Json\JsonCompat.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\UpdateCoordinator.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\PackageManifest.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Activity\ActivityRegistry.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Runtime\RuntimeManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\AppUpdateManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Engine\EngineManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\JobObjectProcess.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs')
    if ($LASTEXITCODE -ne 0) { throw "AppUpdateTests compile failed ($LASTEXITCODE)" }

    & $testExe $updaterExe $compiler
    if ($LASTEXITCODE -ne 0) { throw "AppUpdateTests failed ($LASTEXITCODE)" }
} finally {
    if (Test-Path -LiteralPath $tmp) {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Run-AppUpdateTests.ps1'
exit 0
