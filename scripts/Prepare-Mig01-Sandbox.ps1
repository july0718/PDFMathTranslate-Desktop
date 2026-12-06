<#
.SYNOPSIS
    Prepares the local Windows Sandbox staging folder (.devenv\work\mig01-sandbox\) and renders
    Mig01-Sandbox.wsb with absolute host paths so the user can double-click or launch it
    after enabling Windows Sandbox and creating july0718/PDFMathTranslate-Desktop-MigrationTest.
#>
[CmdletBinding()]
param(
    [string]$TestRepo = 'july0718/PDFMathTranslate-Desktop-MigrationTest',
    [string]$WorkDir
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $WorkDir) {
    $WorkDir = Join-Path $repoRoot '.devenv\work\mig01-sandbox'
}

$inDir = Join-Path $WorkDir 'in'
$outDir = Join-Path $WorkDir 'out'
[void][IO.Directory]::CreateDirectory($inDir)
[void][IO.Directory]::CreateDirectory($outDir)

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Run-Mig01-Sandbox.ps1') -Destination (Join-Path $inDir 'Run-Mig01-Sandbox.ps1') -Force

$template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Mig01-Sandbox.template.wsb') -Raw
$rendered = $template.Replace('{{HOST_INPUT_DIR}}', $inDir).Replace('{{HOST_OUTPUT_DIR}}', $outDir).Replace('{{MIG_TEST_REPO}}', $TestRepo)
$wsbPath = Join-Path $WorkDir 'Mig01-Sandbox.wsb'
[IO.File]::WriteAllText($wsbPath, $rendered, [Text.UTF8Encoding]::new($false))

Write-Host "Prepared Windows Sandbox MIG-01 bundle:"
Write-Host "  WSB File:      $wsbPath"
Write-Host "  Input (RO):    $inDir"
Write-Host "  Output (RW):   $outDir"
Write-Host "  Test Repo:     $TestRepo"
Write-Host ""
Write-Host "After enabling Windows Sandbox and publishing v2.0.0-migtest.1 to $TestRepo,"
Write-Host "run:  Start-Process `"$wsbPath`""
