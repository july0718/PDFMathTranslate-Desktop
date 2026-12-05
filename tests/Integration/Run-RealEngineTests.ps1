[CmdletBinding()]
param(
    [string]$DevRoot,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $DevRoot) {
    if ($env:PMT_DEV_ROOT) { $DevRoot = $env:PMT_DEV_ROOT }
    else { $DevRoot = Join-Path $repoRoot '.devenv' }
}

$env:PMT_DEV_ROOT = $DevRoot
$dotnet = Join-Path $DevRoot 'sdk\dotnet.exe'
if ([IO.File]::Exists($dotnet)) {
    $env:DOTNET_CLI_HOME = Join-Path $DevRoot 'clihome'
    $env:NUGET_PACKAGES = Join-Path $DevRoot 'nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
} else {
    $dotnet = (Get-Command dotnet).Source
}

$cfg = Join-Path $env:USERPROFILE '.config\pdf2zh\config.v3.toml'
$hashBefore = if (Test-Path $cfg) { (Get-FileHash -LiteralPath $cfg -Algorithm SHA256).Hash.ToLowerInvariant() } else { '<absent>' }
Write-Host "config.v3.toml SHA-256 BEFORE: $hashBefore"

$proj = Join-Path $repoRoot 'tests\Integration\PDFMathTranslate.Integration.Tests.csproj'
& $dotnet test $proj -c $Configuration --filter "Category=RealEngine" --verbosity normal
$rc = $LASTEXITCODE

$hashAfter = if (Test-Path $cfg) { (Get-FileHash -LiteralPath $cfg -Algorithm SHA256).Hash.ToLowerInvariant() } else { '<absent>' }
Write-Host "config.v3.toml SHA-256 AFTER:  $hashAfter"
if ($hashBefore -ne $hashAfter) {
    throw "PROTECTION VIOLATION: config.v3.toml SHA-256 changed ($hashBefore -> $hashAfter)!"
}

exit $rc
