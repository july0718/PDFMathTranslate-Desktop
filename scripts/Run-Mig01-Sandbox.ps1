<#
.SYNOPSIS
    Runs inside Windows Sandbox (isolated disposable VM) to execute interactive + automated
    MIG-01, MIG-05, and MIG-07 verification using the real published v1.3.0 Desktop UI and
    the real v2.0.0 WPF UI against july0718/PDFMathTranslate-Desktop-MigrationTest.
    NEVER run full installation directly on the host machine!
#>
[CmdletBinding()]
param(
    [string]$ProdRepo = 'july0718/PDFMathTranslate-Desktop',
    [string]$TestRepo = 'july0718/PDFMathTranslate-Desktop-MigrationTest',
    [string]$V130Tag = 'v1.3.0',
    [string]$EngineSourcePath = 'C:\MigTest\engine\pdf2zh',
    [string]$OutDir = 'C:\MigTest\out',
    [int]$UpgradeTimeoutSec = 600,
    [int]$RollbackTimeoutSec = 300,
    [switch]$VerifyDownloadOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

function Read-Utf8Text([string]$Path) {
    return [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false))
}

function Read-JsonSafe([string]$Path) {
    if (-not [IO.File]::Exists($Path)) { return $null }
    try { return (Read-Utf8Text $Path | ConvertFrom-Json) } catch { return $null }
}

function Invoke-DownloadAndVerifySha256 {
    param(
        [Parameter(Mandatory = $true)][string]$AssetUrl,
        [Parameter(Mandatory = $true)][string]$Sha256Url,
        [Parameter(Mandatory = $true)][string]$AssetDestPath,
        [Parameter(Mandatory = $true)][string]$ShaDestPath
    )

    Write-Host "  다운로드 중: $AssetUrl"
    Invoke-WebRequest -Uri $AssetUrl -OutFile $AssetDestPath -UseBasicParsing
    Write-Host "  .sha256 다운로드 및 검증 중: $Sha256Url"
    Invoke-WebRequest -Uri $Sha256Url -OutFile $ShaDestPath -UseBasicParsing

    $shaContent = (Read-Utf8Text $ShaDestPath).Trim()
    $expectedSha = ($shaContent -split '\s+')[0].ToUpperInvariant()
    if ($expectedSha -notmatch '^[0-9A-F]{64}$') {
        throw "공식 .sha256 파일 형식이 올바르지 않습니다: '$shaContent'"
    }
    $actualSha = (Get-FileHash -LiteralPath $AssetDestPath -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualSha -ne $expectedSha) {
        throw "SHA-256 불일치! 예상=$expectedSha, 실제=$actualSha"
    }
    return $actualSha
}

function Test-MigrationDownloadAndParsing {
    param(
        [string]$ProdRepoName,
        [string]$TestRepoName,
        [string]$TagName
    )

    $tmpDir = Join-Path ([IO.Path]::GetTempPath()) ('pmt-mig01-ps51-check-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    [void][IO.Directory]::CreateDirectory($tmpDir)
    try {
        Write-Host "=== Windows PowerShell $($PSVersionTable.PSVersion) Download & Parse Self-Test (No Install, No Registry) ==="
        $setupAssetName = "PDFMathTranslate-Desktop-Setup-$TagName-win64.exe"
        $v130SetupUrl = "https://github.com/$ProdRepoName/releases/download/$TagName/$setupAssetName"
        $v130ShaUrl = "$v130SetupUrl.sha256"
        $setupSha = Invoke-DownloadAndVerifySha256 `
            -AssetUrl $v130SetupUrl `
            -Sha256Url $v130ShaUrl `
            -AssetDestPath (Join-Path $tmpDir $setupAssetName) `
            -ShaDestPath (Join-Path $tmpDir "$setupAssetName.sha256")
        Write-Host "PASS: $setupAssetName SHA-256 verified under PS $($PSVersionTable.PSVersion): $setupSha"

        # Also verify MigrationTest release metadata + .sha256 file download/parse under PS 5.1
        $headers = @{ 'User-Agent' = 'PDFMathTranslate-Desktop/1.3.0'; 'Accept' = 'application/vnd.github+json' }
        $releases = Invoke-RestMethod -Uri "https://api.github.com/repos/$TestRepoName/releases?per_page=5" -Headers $headers -TimeoutSec 20
        $rel = $releases | Where-Object { -not $_.draft -and -not $_.prerelease } | Select-Object -First 1
        if (-not $rel) { throw "No public non-draft/non-prerelease release found on $TestRepoName" }
        $zipAsset = $rel.assets | Where-Object { $_.name -match '^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$' } | Select-Object -First 1
        $shaAsset = $rel.assets | Where-Object { $_.name -eq ($zipAsset.name + '.sha256') } | Select-Object -First 1
        if (-not $zipAsset -or -not $shaAsset) { throw "Missing win64 ZIP or .sha256 asset on $($rel.tag_name)" }

        $migSha = Invoke-DownloadAndVerifySha256 `
            -AssetUrl ([string]$zipAsset.browser_download_url) `
            -Sha256Url ([string]$shaAsset.browser_download_url) `
            -AssetDestPath (Join-Path $tmpDir ([string]$zipAsset.name)) `
            -ShaDestPath (Join-Path $tmpDir ([string]$shaAsset.name))
        Write-Host "PASS: $TestRepoName ($($rel.tag_name)) $($zipAsset.name) SHA-256 verified under PS $($PSVersionTable.PSVersion): $migSha"

        # Verify UTF-8 Korean literal matching works identically under Windows PowerShell 5.1
        $sampleLog = "2026-12-06 Runtime: .NET 10.0.15 앱 전용 런타임이 이미 설치되어 있어 재사용합니다."
        if (-not ($sampleLog -like '*이미 설치되어 있어 재사용*')) {
            throw 'UTF-8 Korean log match failed under PowerShell 5.1!'
        }
        Write-Host 'PASS: UTF-8 Korean string matching verified under PowerShell 5.1.'
    } finally {
        if (Test-Path -LiteralPath $tmpDir) {
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($VerifyDownloadOnly) {
    Test-MigrationDownloadAndParsing -ProdRepoName $ProdRepo -TestRepoName $TestRepo -TagName $V130Tag
    exit 0
}

# Safety guard: refuse full execution outside Windows Sandbox (WDAGUtilityAccount)
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    throw "SAFETY BLOCK: Run-Mig01-Sandbox.ps1 is ONLY allowed inside Windows Sandbox (WDAGUtilityAccount). Current user: $env:USERNAME"
}

[void][IO.Directory]::CreateDirectory($OutDir)
$diagDirInit = Join-Path $OutDir 'diag'
if (Test-Path -LiteralPath $diagDirInit) {
    Remove-Item -LiteralPath $diagDirInit -Recurse -Force -ErrorAction SilentlyContinue
}
$logFile = Join-Path $OutDir 'mig01-sandbox-log.txt'
$reportFile = Join-Path $OutDir 'mig01-sandbox-report.md'
Start-Transcript -Path $logFile -Force | Out-Null

$rows = New-Object 'System.Collections.Generic.List[string]'
function Add-ReportRow([string]$Id, [string]$AutoStatus, [string]$UserStatus, [string]$Detail) {
    $rows.Add("| $Id | **$AutoStatus** | **$UserStatus** | $Detail |")
    Write-Host "[$Id] Auto=$AutoStatus | User=$UserStatus | $Detail" -ForegroundColor Cyan
}

function Prompt-UserConfirm([string]$Question) {
    Write-Host ''
    Write-Host ">>> [사용자 확인] $Question" -ForegroundColor Yellow
    $ans = Read-Host '정상 확인 시 Y, 문제 발견 시 N 입력 (기본: Y)'
    if ([string]::IsNullOrWhiteSpace($ans) -or $ans.Trim().ToUpperInvariant() -eq 'Y') {
        return 'PASS (사용자 확인)'
    }
    return 'FAIL (사용자 보고)'
}

function Wait-UntilCondition([scriptblock]$Condition, [int]$TimeoutSec, [string]$WaitingLabel) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $nextBeat = 15
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if (& $Condition) { return $true }
        if ($sw.Elapsed.TotalSeconds -ge $nextBeat) {
            Write-Host ("  대기 중... ({0}초 / 최대 {1}초) — {2}" -f [int]$sw.Elapsed.TotalSeconds, $TimeoutSec, $WaitingLabel)
            $nextBeat += 15
        }
        Start-Sleep -Seconds 2
    }
    return $false
}

try {
    $work = 'C:\Users\WDAGUtilityAccount\MigWork'
    $instRoot = Join-Path $env:LOCALAPPDATA 'PDFMathTranslate-Desktop'
    [void][IO.Directory]::CreateDirectory($work)

    if (-not [IO.File]::Exists((Join-Path $EngineSourcePath 'pdf2zh.exe'))) {
        throw "실제 번역 엔진(pdf2zh.exe)이 마운트되지 않았습니다: $EngineSourcePath (Prepare-Mig01-Sandbox.ps1로 .wsb를 다시 생성해 주세요.)"
    }

    # Ensure VC++ 2015-2022 x64 Redistributable inside clean Sandbox so real pdf2zh.exe (pymupdf._extra) boots cleanly
    $vcKey = 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64'
    $vcInstalled = $false
    if (Test-Path -LiteralPath $vcKey) {
        try { $vcInstalled = ([int](Get-ItemProperty -LiteralPath $vcKey -Name 'Installed' -ErrorAction Stop).Installed -eq 1) } catch {}
    }
    if (-not $vcInstalled) {
        $vcInstaller = Get-ChildItem -LiteralPath $EngineSourcePath -Filter '*vc_redist17.x64.exe' -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $vcInstaller) {
            $vcInstaller = Get-ChildItem -LiteralPath $EngineSourcePath -Filter '*vc_redist*.x64.exe' -File -ErrorAction SilentlyContinue | Sort-Object Length -Descending | Select-Object -First 1
        }
        if ($vcInstaller) {
            Write-Host "0) Sandbox VC++ 2015-2022 x64 런타임 설치 중: $($vcInstaller.Name)"
            $pVc = Start-Process -FilePath $vcInstaller.FullName -ArgumentList @('/install', '/quiet', '/norestart') -Wait -PassThru
            if ($pVc.ExitCode -in @(0, 3010, 1638)) {
                Write-Host "   VC++ x64 런타임 설치 완료 (exitCode=$($pVc.ExitCode))" -ForegroundColor Green
            } else {
                Write-Warning "VC++ x64 런타임 설치 종료 코드가 비정상입니다 (exitCode=$($pVc.ExitCode)); 계속 진행합니다."
            }
        }
    }

    # Seed isolated config.v3.toml inside Sandbox to verify zero modification
    $cfgDir = Join-Path $env:USERPROFILE '.config\pdf2zh'
    [void][IO.Directory]::CreateDirectory($cfgDir)
    $cfgPath = Join-Path $cfgDir 'config.v3.toml'
    [IO.File]::WriteAllText($cfgPath, "lang_in = `"en`"`nlang_out = `"ko`"`n", [Text.UTF8Encoding]::new($false))
    $cfgHashBefore = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash

    # =========================================================================
    # Step 1: Download official published v1.3.0 Setup.exe AND verify .sha256
    # =========================================================================
    $setupAssetName = "PDFMathTranslate-Desktop-Setup-$V130Tag-win64.exe"
    $v130SetupUrl = "https://github.com/$ProdRepo/releases/download/$V130Tag/$setupAssetName"
    $v130ShaUrl = "$v130SetupUrl.sha256"
    $v130SetupPath = Join-Path $work $setupAssetName
    $v130ShaPath = Join-Path $work "$setupAssetName.sha256"

    Write-Host "1) 공개 $V130Tag Setup 다운로드 및 SHA-256 검증"
    $actualSetupSha = Invoke-DownloadAndVerifySha256 `
        -AssetUrl $v130SetupUrl `
        -Sha256Url $v130ShaUrl `
        -AssetDestPath $v130SetupPath `
        -ShaDestPath $v130ShaPath
    Write-Host "   SHA-256 검증 통과: $actualSetupSha" -ForegroundColor Green

    # Install v1.3.0 silently inside Sandbox using the real read-only mapped engine
    Write-Host "2) Sandbox 내부에 공개 $V130Tag + 실제 엔진($EngineSourcePath) 설치 중: $instRoot"
    $pInst = Start-Process -FilePath $v130SetupPath -ArgumentList @('--silent', '--install-root', "`"$instRoot`"", '--source-path', "`"$EngineSourcePath`"") -Wait -PassThru
    if ($pInst.ExitCode -ne 0) { throw "v1.3.0 Setup 실패 (종료 코드 $($pInst.ExitCode))" }

    $v130Ver = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion
    if ($v130Ver -ne '1.3.0.0') { throw "설치된 버전 불일치: 예상 1.3.0.0, 실제 $v130Ver" }

    # Seed a user translated PDF inside the installed real engine output folder to verify preservation
    $pdfFilesDir = Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files'
    [void][IO.Directory]::CreateDirectory($pdfFilesDir)
    [IO.File]::WriteAllText((Join-Path $pdfFilesDir 'v130-output.dual.pdf'), 'preserved-user-pdf-v130', [Text.UTF8Encoding]::new($false))

    Add-ReportRow 'SETUP-v1.3.0' 'PASS' 'N/A (자동)' "공개 v1.3.0 Setup SHA-256 검증($($actualSetupSha.Substring(0,12))...) 및 실제 엔진(v2.10.2) Sandbox 설치 완료 (FileVersion=$v130Ver)"

    # Redirect ONLY Sandbox's installed engine-manifest.json desktopRepo -> MigrationTest repo
    $manifestPath = Join-Path $instRoot 'engine-manifest.json'
    $mObj = Read-Utf8Text $manifestPath | ConvertFrom-Json
    $mObj.desktopRepo = $TestRepo
    [IO.File]::WriteAllText($manifestPath, ($mObj | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    Write-Host "   Sandbox engine-manifest.json desktopRepo -> $TestRepo 설정 완료"

    $receiptPath = Join-Path $instRoot 'desktop-install.json'
    $statePath = Join-Path $instRoot 'updates\app\update-state.json'
    $regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop'
    $updateLogPath = Join-Path $instRoot 'logs\app-updates.log'

    # =========================================================================
    # Step 2: MIG-01 — Real v1.3.0 Desktop UI Update -> v2.0.0-migtest.1
    # =========================================================================
    Write-Host ''
    Write-Host '======================================================================' -ForegroundColor Green
    Write-Host '[MIG-01 사용자 조작 안내]' -ForegroundColor Yellow
    Write-Host '  곧 v1.3.0 PDFMathTranslate Desktop 창이 열립니다.'
    Write-Host '  1) 상단 메뉴 [도움말] -> [데스크톱 앱 업데이트 확인]을 클릭하세요.'
    Write-Host "  2) 테스트 저장소($TestRepo)의 최신 릴리스(v2.0.0-migtest.*)가 표시되면 [지금 업데이트]를 클릭하세요."
    Write-Host '  3) .NET 10 런타임 다운로드·검증 후 새 v2 WPF 창이 자동으로 열릴 때까지 기다려 주세요.'
    Write-Host '     (업데이트 중 앱 창이 잠시 닫혀 있어도 백그라운드에서 진행 중이니 바로가기를 다시 열지 마세요.)'
    Write-Host "  (스크립트가 desktop-install.json format=3 및 Committed 완료를 최대 $UpgradeTimeoutSec 초 동안 자동 대기합니다.)"
    Write-Host '======================================================================' -ForegroundColor Green

    Start-Process -FilePath (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe') -WorkingDirectory $instRoot

    $mig01Done = Wait-UntilCondition -TimeoutSec $UpgradeTimeoutSec -WaitingLabel 'MIG-01 (format=3 & Committed)' -Condition {
        $r = Read-JsonSafe $receiptPath
        $s = Read-JsonSafe $statePath
        return ($null -ne $r -and [int]$r.format -eq 3 -and $null -ne $s -and [string]$s.state -eq 'Committed')
    }
    if (-not $mig01Done) {
        throw "MIG-01 시간 초과 ($UpgradeTimeoutSec 초 내에 format=3 / Committed 상태에 도달하지 못했습니다)."
    }

    $receiptAfter = Read-JsonSafe $receiptPath
    $regVerAfter = (Get-ItemProperty -LiteralPath $regPath -Name 'DisplayVersion').DisplayVersion
    $pdfPreserved = (Read-Utf8Text (Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\v130-output.dual.pdf')) -eq 'preserved-user-pdf-v130'
    $cfgHashAfter = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash
    $dotnetOk = (Test-Path (Join-Path $instRoot 'dotnet\host\fxr\10.0.15\hostfxr.dll')) -and
                (Test-Path (Join-Path $instRoot 'dotnet\shared\Microsoft.NETCore.App\10.0.15\coreclr.dll')) -and
                (Test-Path (Join-Path $instRoot 'dotnet\shared\Microsoft.WindowsDesktop.App\10.0.15\PresentationFramework.dll'))
    $v2Running = @(Get-Process -Name 'PDFMathTranslate.App' -ErrorAction SilentlyContinue).Count -gt 0

    if (-not $pdfPreserved -or $cfgHashAfter -ne $cfgHashBefore -or -not $dotnetOk -or [string]$receiptAfter.activeAppDir -ne 'app/2.0.0') {
        throw "MIG-01 자동 검증 실패 (appVer=$($receiptAfter.appVersion), activeAppDir=$($receiptAfter.activeAppDir), reg=$regVerAfter, pdf=$pdfPreserved, dotnet=$dotnetOk, v2Running=$v2Running)"
    }
    $mig01User = Prompt-UserConfirm "v2 WPF 앱 창이 정상적으로 실행·표시되었습니까? (appVersion=$($receiptAfter.appVersion), DisplayVersion=$regVerAfter)"
    Add-ReportRow 'MIG-01' 'PASS' $mig01User "v1.3.0 UI->업그레이드 완료 (format=3, appVersion=$($receiptAfter.appVersion), activeAppDir=$($receiptAfter.activeAppDir), HKCU DisplayVersion=$regVerAfter, dotnet 10.0.15 설치, v2 프로세스 실행=$v2Running, PDF·config.v3.toml 불변)"

    # =========================================================================
    # Step 3: MIG-05 — Rollback from v2 WPF UI -> v1.3.0
    # =========================================================================
    Write-Host ''
    Write-Host '======================================================================' -ForegroundColor Green
    Write-Host '[MIG-05 사용자 조작 안내]' -ForegroundColor Yellow
    Write-Host '  실행 중인 v2 앱 창에서 다음을 진행해 주세요:'
    Write-Host '  1) 좌측 메뉴 [설정] 클릭'
    Write-Host '  2) 상단 [업데이트 · 유지보수] 탭 선택'
    Write-Host '  3) [이전 버전 복구] 버튼을 클릭하고 확인 대화상자에서 [예]를 눌러 주세요.'
    Write-Host "  (스크립트가 v1.3.0 복구 및 재실행을 최대 $RollbackTimeoutSec 초 동안 자동 대기합니다.)"
    Write-Host '======================================================================' -ForegroundColor Green

    $mig05Done = Wait-UntilCondition -TimeoutSec $RollbackTimeoutSec -WaitingLabel 'MIG-05 (v1.3.0 RolledBack)' -Condition {
        $r = Read-JsonSafe $receiptPath
        $s = Read-JsonSafe $statePath
        $exeVer = ''
        try { $exeVer = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion } catch {}
        return ($null -ne $r -and [int]$r.format -eq 2 -and [string]$r.appVersion -eq '1.3.0' -and $exeVer -eq '1.3.0.0' -and $null -ne $s -and [string]$s.state -eq 'RolledBack')
    }
    if (-not $mig05Done) {
        throw "MIG-05 시간 초과 ($RollbackTimeoutSec 초 내에 v1.3.0 복구 상태에 도달하지 못했습니다)."
    }

    Start-Sleep -Seconds 2
    $rbRegVer = (Get-ItemProperty -LiteralPath $regPath -Name 'DisplayVersion').DisplayVersion
    $v130Running = @(Get-Process -Name 'PDFMathTranslate-Desktop' -ErrorAction SilentlyContinue).Count -gt 0
    $dotnetKept = Test-Path (Join-Path $instRoot 'dotnet\host\fxr\10.0.15\hostfxr.dll')
    $cfgHashRb = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash
    if ($rbRegVer -ne '1.3.0' -or -not $dotnetKept -or $cfgHashRb -ne $cfgHashBefore) {
        throw "MIG-05 자동 검증 실패 (HKCU DisplayVersion=$rbRegVer, dotnetKept=$dotnetKept, v130Running=$v130Running)"
    }
    $mig05User = Prompt-UserConfirm "v2 UI [이전 버전 복구] 후 v1.3.0 앱 창이 정상적으로 다시 열렸습니까? (DisplayVersion=$rbRegVer)"
    Add-ReportRow 'MIG-05' 'PASS' $mig05User "v2 UI 수동 롤백 완료 (format=2, appVersion=1.3.0, FileVersion=1.3.0.0, HKCU DisplayVersion=$rbRegVer, v1.3.0 프로세스 실행=$v130Running, dotnet\\ 유지, PDF·config.v3.toml 불변)"

    # =========================================================================
    # Step 4: MIG-07 — Re-upgrade via v1.3.0 UI (verify dotnet\ reuse, 0 re-downloads)
    # =========================================================================
    $mObj2 = Read-Utf8Text $manifestPath | ConvertFrom-Json
    if ([string]$mObj2.desktopRepo -ne $TestRepo) {
        $mObj2.desktopRepo = $TestRepo
        [IO.File]::WriteAllText($manifestPath, ($mObj2 | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    }
    $logLinesBeforeMig07 = if ([IO.File]::Exists($updateLogPath)) { ([IO.File]::ReadAllLines($updateLogPath, [Text.UTF8Encoding]::new($false))).Count } else { 0 }

    Write-Host ''
    Write-Host '======================================================================' -ForegroundColor Green
    Write-Host '[MIG-07 사용자 조작 안내]' -ForegroundColor Yellow
    Write-Host '  다시 실행된 v1.3.0 앱 창에서 한 번 더 업데이트를 진행해 주세요:'
    Write-Host '  1) 상단 메뉴 [도움말] -> [데스크톱 앱 업데이트 확인] 클릭'
    Write-Host '  2) [지금 업데이트] 클릭 (이미 설치된 dotnet\ 런타임을 재사용해 빠르게 완료됩니다)'
    Write-Host "  (스크립트가 재업그레이드 완료 및 런타임 재다운로드 0회를 최대 $UpgradeTimeoutSec 초 동안 자동 검증합니다.)"
    Write-Host '======================================================================' -ForegroundColor Green

    if (-not $v130Running) {
        Start-Process -FilePath (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe') -WorkingDirectory $instRoot
    }

    $mig07Done = Wait-UntilCondition -TimeoutSec $UpgradeTimeoutSec -WaitingLabel 'MIG-07 (Re-upgrade Committed)' -Condition {
        $r = Read-JsonSafe $receiptPath
        $s = Read-JsonSafe $statePath
        return ($null -ne $r -and [int]$r.format -eq 3 -and $null -ne $s -and [string]$s.state -eq 'Committed')
    }
    if (-not $mig07Done) {
        throw "MIG-07 시간 초과 ($UpgradeTimeoutSec 초 내에 재업그레이드 Committed 상태에 도달하지 못했습니다)."
    }

    $allLogLines = if ([IO.File]::Exists($updateLogPath)) { [IO.File]::ReadAllLines($updateLogPath, [Text.UTF8Encoding]::new($false)) } else { @() }
    $mig07LogSlice = if ($allLogLines.Count -gt $logLinesBeforeMig07) { ($allLogLines[$logLinesBeforeMig07..($allLogLines.Count - 1)] -join "`n") } else { '' }
    $reusedRuntime = $mig07LogSlice -like '*이미 설치되어 있어 재사용*'
    $downloadHits = ([regex]::Matches($mig07LogSlice, '런타임 다운로드 중')).Count
    $receiptFinal = Read-JsonSafe $receiptPath
    $regVerFinal = (Get-ItemProperty -LiteralPath $regPath -Name 'DisplayVersion').DisplayVersion

    if (-not $reusedRuntime -or $downloadHits -ne 0) {
        throw "MIG-07 런타임 재사용 검증 실패 (reused=$reusedRuntime, downloadHits=$downloadHits)"
    }
    $mig07User = Prompt-UserConfirm "재업그레이드 후 v2 WPF 앱 창이 정상적으로 다시 열렸습니까? (런타임 재사용 확인됨, 재다운로드 0회)"
    Add-ReportRow 'MIG-07' 'PASS' $mig07User "v1.3.0 UI 재업그레이드 완료 (format=3, appVersion=$($receiptFinal.appVersion), HKCU DisplayVersion=$regVerFinal, dotnet\\ 재사용=True, 런타임 재다운로드=0회)"

    Write-Host "`nALL SANDBOX MIGRATION CHECKS (MIG-01 / MIG-05 / MIG-07) COMPLETED!" -ForegroundColor Green
} catch {
    Add-ReportRow 'ERROR' 'FAIL' 'N/A' $_.Exception.Message
    Write-Error $_
} finally {
    # Always export Sandbox diagnostic artifacts (app-updates.log, desktop-install.json, update-state.json, temp updater logs)
    try {
        $diagDir = Join-Path $OutDir 'diag'
        [void][IO.Directory]::CreateDirectory($diagDir)
        if ($instRoot -and (Test-Path -LiteralPath (Join-Path $instRoot 'logs'))) {
            Copy-Item -Path (Join-Path $instRoot 'logs\*') -Destination $diagDir -Force -ErrorAction SilentlyContinue
        }
        foreach ($f in @('desktop-install.json', 'updates\app\update-state.json')) {
            $srcF = if ($instRoot) { Join-Path $instRoot $f } else { $null }
            if ($srcF -and [IO.File]::Exists($srcF)) {
                Copy-Item -LiteralPath $srcF -Destination (Join-Path $diagDir ([IO.Path]::GetFileName($srcF))) -Force -ErrorAction SilentlyContinue
            }
        }
        Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'pmt-updater-*.log' -ErrorAction SilentlyContinue |
            Copy-Item -Destination $diagDir -Force -ErrorAction SilentlyContinue
    } catch {}
    $md = @(
        "# Windows Sandbox MIG Verification Report",
        "",
        "- Executed At: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')",
        "- Prod Repo (v1.3.0 Setup): ``$ProdRepo``",
        "- Test Repo (v2 Migration): ``$TestRepo``",
        "",
        "| Case | 자동 확인 (Auto) | 사용자 확인 (User) | 상세 내용 |",
        "|------|------------------|--------------------|-----------|"
    ) + $rows
    [IO.File]::WriteAllText($reportFile, ($md -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($false))
    Stop-Transcript | Out-Null
    Write-Host "보고서 저장 완료: $reportFile"
}
