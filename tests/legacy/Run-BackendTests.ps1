$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('pmt-backend-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($tmp)

try {
    # Compile Backend.cs against isolated test port 39641 without touching src/Backend.cs
    $backendSource = [IO.File]::ReadAllText((Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs'), [Text.UTF8Encoding]::new($false))
    $backendTestSource = $backendSource.Replace('public const int DefaultPort = 7860;', 'public const int DefaultPort = 39641;').Replace('http://localhost:7860/', 'http://localhost:39641/')
    $backendCs = Join-Path $tmp 'Backend39641.cs'
    [IO.File]::WriteAllText($backendCs, $backendTestSource, [Text.UTF8Encoding]::new($false))

    $fixtureExe = Join-Path $tmp 'DeskTranslatorFixture.exe'
    $integrationExe = Join-Path $tmp 'Integration.exe'

    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 "/out:$fixtureExe" (Join-Path $PSScriptRoot 'BackendFixture.cs')
    if ($LASTEXITCODE -ne 0) { throw "Fixture compile failed ($LASTEXITCODE)" }

    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 "/out:$integrationExe" /r:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'BackendIntegration.cs') (Join-Path $repoRoot 'src\Lifecycle\Json\JsonCompat.cs') (Join-Path $repoRoot 'src\Lifecycle\Process\JobObjectProcess.cs') $backendCs
    if ($LASTEXITCODE -ne 0) { throw "Integration compile failed ($LASTEXITCODE)" }

    & $integrationExe
    if ($LASTEXITCODE -ne 0) { throw "Backend integration test failed ($LASTEXITCODE)" }
    Write-Output 'PASS: All Backend integration tests passed on isolated port 39641.'
} finally {
    if (Test-Path -LiteralPath $tmp) {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Run-BackendTests.ps1'
