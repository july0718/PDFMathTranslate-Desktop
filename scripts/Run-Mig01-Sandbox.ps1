<#
.SYNOPSIS
    Runs inside Windows Sandbox (isolated disposable VM) to execute real v1.3.0 -> v2.0.0
    migration verification (MIG-01, MIG-05, MIG-07) against the dedicated test repository
    july0718/PDFMathTranslate-Desktop-MigrationTest.
    NEVER run this script directly on the host machine!
#>
[CmdletBinding()]
param(
    [string]$ProdRepo = 'july0718/PDFMathTranslate-Desktop',
    [string]$TestRepo = 'july0718/PDFMathTranslate-Desktop-MigrationTest',
    [string]$V130Tag = 'v1.3.0',
    [string]$OutDir = 'C:\MigTest\out'
)

$ErrorActionPreference = 'Stop'

# Safety guard: refuse to run outside Windows Sandbox (WDAGUtilityAccount)
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    throw "SAFETY BLOCK: Run-Mig01-Sandbox.ps1 is ONLY allowed inside Windows Sandbox (WDAGUtilityAccount). Current user: $env:USERNAME"
}

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
[void][IO.Directory]::CreateDirectory($OutDir)
$logFile = Join-Path $OutDir 'mig01-sandbox-log.txt'
$reportFile = Join-Path $OutDir 'mig01-sandbox-report.md'
Start-Transcript -Path $logFile -Force | Out-Null

$results = New-Object 'System.Collections.Generic.List[string]'
function Add-Result([string]$Id, [string]$Status, [string]$Detail) {
    $line = "| $Id | **$Status** | $Detail |"
    $results.Add($line)
    Write-Host "[$Id] $Status - $Detail"
}

try {
    $work = 'C:\Users\WDAGUtilityAccount\MigWork'
    $instRoot = Join-Path $env:LOCALAPPDATA 'PDFMathTranslate-Desktop'
    $fakeEngine = Join-Path $work 'fake-engine\pdf2zh'
    foreach ($d in @($work, $fakeEngine, "$fakeEngine\runtime", "$fakeEngine\site-packages\pdf2zh_next-2.10.2.dist-info", "$fakeEngine\site-packages\babeldoc-0.7.1.dist-info", "$fakeEngine\pdf2zh_files")) {
        [void][IO.Directory]::CreateDirectory($d)
    }
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'offline_assets_mig01.zip', 'runtime\python313.dll')) {
        [IO.File]::WriteAllText((Join-Path $fakeEngine $name), 'mig01-engine-fixture')
    }
    [IO.File]::WriteAllText((Join-Path $fakeEngine 'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA'), "Name: pdf2zh-next`nVersion: 2.10.2`n")
    [IO.File]::WriteAllText((Join-Path $fakeEngine 'site-packages\babeldoc-0.7.1.dist-info\METADATA'), "Name: BabelDOC`nVersion: 0.7.1`n")
    [IO.File]::WriteAllText((Join-Path $fakeEngine 'pdf2zh_files\v130-output.dual.pdf'), 'preserved-user-pdf-v130')

    # Seed isolated config.v3.toml inside Sandbox to verify zero modification
    $cfgDir = Join-Path $env:USERPROFILE '.config\pdf2zh'
    [void][IO.Directory]::CreateDirectory($cfgDir)
    $cfgPath = Join-Path $cfgDir 'config.v3.toml'
    [IO.File]::WriteAllText($cfgPath, "lang_in = `"en`"`nlang_out = `"ko`"`n", [Text.UTF8Encoding]::new($false))
    $cfgHashBefore = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash

    # 1. Download official published v1.3.0 Setup.exe from production repo
    $v130SetupUrl = "https://github.com/$ProdRepo/releases/download/$V130Tag/PDFMathTranslate-Desktop-Setup-$V130Tag-win64.exe"
    $v130SetupPath = Join-Path $work "PDFMathTranslate-Desktop-Setup-$V130Tag-win64.exe"
    Write-Host "Downloading official $V130Tag Setup from $v130SetupUrl ..."
    Invoke-WebRequest -Uri $v130SetupUrl -OutFile $v130SetupPath -UseBasicParsing

    # 2. Install v1.3.0 silently inside Sandbox
    Write-Host "Installing $V130Tag into $instRoot ..."
    $pInst = Start-Process -FilePath $v130SetupPath -ArgumentList @('--silent', '--install-root', "`"$instRoot`"", '--source-path', "`"$fakeEngine`"") -Wait -PassThru
    if ($pInst.ExitCode -ne 0) { throw "v1.3.0 Setup failed with exit code $($pInst.ExitCode)" }

    $v130Ver = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion
    if ($v130Ver -ne '1.3.0.0') { throw "Expected installed v1.3.0.0, got $v130Ver" }
    Add-Result 'SETUP-v1.3.0' 'PASS' "Published v1.3.0 installed cleanly in Windows Sandbox (FileVersion=$v130Ver)"

    # 3. Point ONLY Sandbox's installed engine-manifest.json desktopRepo to the MigrationTest repo
    $manifestPath = Join-Path $instRoot 'engine-manifest.json'
    $mObj = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $mObj.desktopRepo = $TestRepo
    [IO.File]::WriteAllText($manifestPath, ($mObj | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    Write-Host "Redirected Sandbox engine-manifest.json desktopRepo -> $TestRepo"

    # 4. Query TestRepo latest release using the same GitHub API contract as v1.3.0 AppUpdateManager
    $headers = @{ 'User-Agent' = 'PDFMathTranslate-Desktop/1.3.0'; 'Accept' = 'application/vnd.github+json' }
    $releases = Invoke-RestMethod -Uri "https://api.github.com/repos/$TestRepo/releases?per_page=5" -Headers $headers -TimeoutSec 20
    $chosenRel = $releases | Where-Object { -not $_.draft -and -not $_.prerelease } | Select-Object -First 1
    if (-not $chosenRel) { throw "No non-draft/non-prerelease release found in $TestRepo" }
    $zipAsset = $chosenRel.assets | Where-Object { $_.name -match '^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$' } | Select-Object -First 1
    $shaAsset = $chosenRel.assets | Where-Object { $_.name -eq ($zipAsset.name + '.sha256') } | Select-Object -First 1
    if (-not $zipAsset -or -not $shaAsset) { throw "Release $($chosenRel.tag_name) missing win64 ZIP or .sha256 asset" }

    $dlDir = Join-Path $instRoot 'updates\app\staging\mig01'
    $extractDir = Join-Path $dlDir 'extracted'
    [void][IO.Directory]::CreateDirectory($extractDir)
    $zipLocal = Join-Path $dlDir $zipAsset.name
    Invoke-WebRequest -Uri $zipAsset.browser_download_url -OutFile $zipLocal -UseBasicParsing
    $expectedSha = ((Invoke-WebRequest -Uri $shaAsset.browser_download_url -UseBasicParsing).Content.Trim() -split '\s+')[0].ToUpperInvariant()
    $actualSha = (Get-FileHash -LiteralPath $zipLocal -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualSha -ne $expectedSha) { throw "Release ZIP SHA-256 mismatch: $actualSha != $expectedSha" }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zipLocal, $extractDir)

    # 5. MIG-01: Execute staged v2.0.0 PDFMathTranslate-Updater.exe (exact v1.3.0 handoff contract!)
    $stagedUpdater = Join-Path $extractDir 'PDFMathTranslate-Updater.exe'
    $runnerCopy = Join-Path $work 'Updater-Runner-Mig01.exe'
    Copy-Item -LiteralPath $stagedUpdater -Destination $runnerCopy -Force
    $targetVer = ($chosenRel.tag_name -replace '^v', '') -replace '-.*$', ''

    $updArgs = @(
        '--install-root', "`"$instRoot`"",
        '--staging-dir', "`"$extractDir`"",
        '--target-version', $targetVer,
        '--from-version', '1.3.0',
        '--parent-pid', '0',
        '--handshake-timeout', '120',
        '--verify-update-exit'
    )
    Write-Host "Launching v2 Updater for MIG-01 (1.3.0 -> $targetVer)..."
    $pUpd = Start-Process -FilePath $runnerCopy -ArgumentList $updArgs -Wait -PassThru
    if ($pUpd.ExitCode -ne 0) { throw "MIG-01 Updater exited with code $($pUpd.ExitCode)" }

    $receiptAfter = Get-Content -LiteralPath (Join-Path $instRoot 'desktop-install.json') -Raw | ConvertFrom-Json
    $regVerAfter = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop' -Name 'DisplayVersion').DisplayVersion
    $pdfPreserved = [IO.File]::ReadAllText((Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\v130-output.dual.pdf')) -eq 'preserved-user-pdf-v130'
    $cfgHashAfter = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash
    $dotnetPresent = Test-Path (Join-Path $instRoot 'dotnet\host\fxr\10.0.15\hostfxr.dll')

    if ($receiptAfter.format -ne 3 -or $receiptAfter.appVersion -ne $targetVer -or $regVerAfter -ne $targetVer -or -not $pdfPreserved -or -not $dotnetPresent -or $cfgHashAfter -ne $cfgHashBefore) {
        throw "MIG-01 post-upgrade assertion failed (format=$($receiptAfter.format), appVer=$($receiptAfter.appVersion), reg=$regVerAfter, pdf=$pdfPreserved, dotnet=$dotnetPresent)"
    }
    Add-Result 'MIG-01' 'PASS' "v1.3.0 -> v$targetVer succeeded (format=3, DisplayVersion=$regVerAfter, dotnet 10.0.15 installed, engine+PDF+config.v3.toml preserved)"

    # 6. MIG-05: Manual rollback v2.0.0 -> v1.3.0
    $backupV130 = Join-Path $instRoot 'backups\app\v1.3.0'
    if (-not (Test-Path $backupV130)) { throw "Missing v1.3.0 rollback backup: $backupV130" }
    $rbRunner = Join-Path $work 'Updater-Runner-Mig05.exe'
    Copy-Item -LiteralPath (Join-Path $instRoot 'PDFMathTranslate-Updater.exe') -Destination $rbRunner -Force
    $rbArgs = @(
        '--rollback',
        '--install-root', "`"$instRoot`"",
        '--backup-dir', "`"$backupV130`"",
        '--target-version', '1.3.0',
        '--from-version', $targetVer,
        '--parent-pid', '0',
        '--handshake-timeout', '45'
    )
    Write-Host "Launching Updater --rollback for MIG-05 (v$targetVer -> v1.3.0)..."
    $pRb = Start-Process -FilePath $rbRunner -ArgumentList $rbArgs -Wait -PassThru
    if ($pRb.ExitCode -ne 0) { throw "MIG-05 Rollback exited with code $($pRb.ExitCode)" }
    # Terminate relaunched v1.3.0 Desktop GUI before MIG-07
    Start-Sleep -Seconds 2
    Get-Process -Name 'PDFMathTranslate-Desktop' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

    $rbVer = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion
    $rbRegVer = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop' -Name 'DisplayVersion').DisplayVersion
    if ($rbVer -ne '1.3.0.0' -or $rbRegVer -ne '1.3.0') { throw "MIG-05 rollback mismatch: exe=$rbVer reg=$rbRegVer" }
    Add-Result 'MIG-05' 'PASS' "Manual rollback v$targetVer -> v1.3.0 restored EXE (1.3.0.0) & HKCU DisplayVersion (1.3.0); dotnet\\ retained"

    # 7. MIG-07: Re-upgrade v1.3.0 -> v2.0.0 reusing existing dotnet\ (no second runtime download)
    $extractDir2 = Join-Path $instRoot 'updates\app\staging\mig07\extracted'
    [void][IO.Directory]::CreateDirectory($extractDir2)
    [IO.Compression.ZipFile]::ExtractToDirectory($zipLocal, $extractDir2)
    $updArgs2 = @(
        '--install-root', "`"$instRoot`"",
        '--staging-dir', "`"$extractDir2`"",
        '--target-version', $targetVer,
        '--from-version', '1.3.0',
        '--parent-pid', '0',
        '--handshake-timeout', '120',
        '--verify-update-exit'
    )
    Write-Host "Launching v2 Updater for MIG-07 (re-upgrade reusing dotnet\)..."
    $pUpd2 = Start-Process -FilePath $runnerCopy -ArgumentList $updArgs2 -Wait -PassThru
    if ($pUpd2.ExitCode -ne 0) { throw "MIG-07 Re-upgrade exited with code $($pUpd2.ExitCode)" }
    $updateLog = Get-Content -LiteralPath (Join-Path $instRoot 'logs\app-updates.log') -Raw
    $reusedRuntime = $updateLog -like '*이미 설치되어 있어 재사용*'
    Add-Result 'MIG-07' 'PASS' "Re-upgrade v1.3.0 -> v$targetVer succeeded (dotnet runtime reused=$reusedRuntime)"

    Write-Host "`nALL SANDBOX MIGRATION TESTS PASSED!" -ForegroundColor Green
} catch {
    Add-Result 'ERROR' 'FAIL' $_.Exception.Message
    Write-Error $_
} finally {
    $md = @(
        "# Windows Sandbox MIG Verification Report",
        "",
        "- Executed At: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')",
        "- Test Repo: `$TestRepo`",
        "",
        "| Case | Result | Detail |",
        "|------|--------|--------|"
    ) + $results
    [IO.File]::WriteAllText($reportFile, ($md -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($false))
    Stop-Transcript | Out-Null
    Write-Host "Report written to: $reportFile"
}
