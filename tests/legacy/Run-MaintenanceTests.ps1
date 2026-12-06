$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('pmt-maint-runner-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($tmp)

try {
    $testExe = Join-Path $tmp 'MaintenanceTests.exe'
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
        (Join-Path $PSScriptRoot 'MaintenanceTests.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Json\JsonCompat.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Maintenance\MaintenanceCore.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\UpdateCoordinator.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\PackageManifest.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Activity\ActivityRegistry.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Runtime\RuntimeManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\JobObjectProcess.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Engine\EngineManager.cs') `
        (Join-Path $repoRoot 'src\Lifecycle\Update\AppUpdateManager.cs')
    if ($LASTEXITCODE -ne 0) { throw "MaintenanceTests compile failed ($LASTEXITCODE)" }

    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "MaintenanceTests failed ($LASTEXITCODE)" }
} finally {
    if (Test-Path -LiteralPath $tmp) {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Run-MaintenanceTests.ps1'
exit 0
