<#
.SYNOPSIS
    Prepares the local Windows Sandbox staging folder (.devenv\work\mig01-sandbox\) and renders
    Mig01-Sandbox.wsb with absolute host paths, mapping the host's real .devenv engine read-only
    into C:\MigTest\engine\pdf2zh so v1.3.0 runs in a realistic healthy state inside Sandbox.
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
    $WorkDir = Join-Path $repoRoot '.devenv\work\mig01-sandbox'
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

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Run-Mig01-Sandbox.ps1') -Destination (Join-Path $inDir 'Run-Mig01-Sandbox.ps1') -Force

$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mig01-Sandbox.template.wsb'), [Text.UTF8Encoding]::new($false))
$rendered = $template.Replace('{{HOST_INPUT_DIR}}', $inDir).Replace('{{HOST_OUTPUT_DIR}}', $outDir).Replace('{{HOST_ENGINE_DIR}}', $EngineDir).Replace('{{MIG_TEST_REPO}}', $TestRepo)
$wsbPath = Join-Path $WorkDir 'Mig01-Sandbox.wsb'
[IO.File]::WriteAllText($wsbPath, $rendered, [Text.UTF8Encoding]::new($false))

Write-Host "Prepared Windows Sandbox MIG-01 bundle:"
Write-Host "  WSB File:      $wsbPath"
Write-Host "  Input (RO):    $inDir"
Write-Host "  Output (RW):   $outDir"
Write-Host "  Engine (RO):   $EngineDir -> C:\MigTest\engine\pdf2zh"
Write-Host "  Test Repo:     $TestRepo"
Write-Host ""
Write-Host "Run:  Start-Process `"$wsbPath`""
