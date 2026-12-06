<#
.SYNOPSIS
    Prepares the separate Windows Sandbox MIG-03 staging folder (.devenv\work\mig03-sandbox\)
    and renders Mig03-Sandbox.wsb with absolute host paths.
#>
[CmdletBinding()]
param(
    [string]$TestRepo = 'july0718/PDFMathTranslate-Desktop-MigrationTest',
    [string]$EngineDir,
    [string]$WorkDir
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $WorkDir) {
    $WorkDir = Join-Path $repoRoot '.devenv\work\mig03-sandbox'
}
if (-not $EngineDir) {
    $EngineDir = Join-Path $repoRoot '.devenv\runtime\versions\v2.10.2\pdf2zh'
}

if (-not [IO.File]::Exists((Join-Path $EngineDir 'pdf2zh.exe'))) {
    throw "Real engine directory missing pdf2zh.exe: $EngineDir"
}

$inDir = Join-Path $WorkDir 'in'
$outDir = Join-Path $WorkDir 'out'
[void][IO.Directory]::CreateDirectory($inDir)
[void][IO.Directory]::CreateDirectory($outDir)

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Run-Mig03-Sandbox.ps1') -Destination (Join-Path $inDir 'Run-Mig03-Sandbox.ps1') -Force

$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mig03-Sandbox.template.wsb'), [Text.UTF8Encoding]::new($false))
$rendered = $template.Replace('{{HOST_INPUT_DIR}}', $inDir).Replace('{{HOST_OUTPUT_DIR}}', $outDir).Replace('{{HOST_ENGINE_DIR}}', $EngineDir).Replace('{{MIG_TEST_REPO}}', $TestRepo)
$wsbPath = Join-Path $WorkDir 'Mig03-Sandbox.wsb'
[IO.File]::WriteAllText($wsbPath, $rendered, [Text.UTF8Encoding]::new($false))

Write-Host "Prepared Windows Sandbox MIG-03 bundle:"
Write-Host "  WSB File:      $wsbPath"
Write-Host "  Input (RO):    $inDir"
Write-Host "  Output (RW):   $outDir"
Write-Host "  Engine (RO):   $EngineDir -> C:\MigTest\engine\pdf2zh"
Write-Host "  Test Repo:     $TestRepo"
Write-Host ""
Write-Host "Run:  Start-Process `"$wsbPath`""
