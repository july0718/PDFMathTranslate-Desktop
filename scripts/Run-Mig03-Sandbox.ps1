<#
.SYNOPSIS
    Runs inside a separate Windows Sandbox (isolated disposable VM) to execute interactive +
    automated MIG-03 verification:
    - Installs published v1.3.0 + real engine (v2.10.2) inside Sandbox
    - Allows v1.3.0 update check, ZIP download, SHA-256 verification, and staging against
      july0718/PDFMathTranslate-Desktop-MigrationTest (v2.0.0-migtest.3)
    - Blocks ONLY builds.dotnet.microsoft.com inside Sandbox so the update fails during
      Preparing (.NET 10.0.15 runtime download)
    - Verifies 100% preservation of all installed root app files, desktop-install.json,
      HKCU DisplayVersion, user PDF, config.v3.toml, and automatic relaunch of real v1.3.0 UI.
    NEVER run full execution directly on the host machine!
#>
[CmdletBinding()]
param(
    [string]$ProdRepo = 'july0718/PDFMathTranslate-Desktop',
    [string]$TestRepo = 'july0718/PDFMathTranslate-Desktop-MigrationTest',
    [string]$V130Tag = 'v1.3.0',
    [string]$EngineSourcePath = 'C:\MigTest\engine\pdf2zh',
    [string]$OutDir = 'C:\MigTest\out',
    [int]$FailureTimeoutSec = 300,
    [switch]$VerifySelfTestOnly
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

function Test-Mig03SelfTest {
    param(
        [string]$ProdRepoName,
        [string]$TestRepoName,
        [string]$TagName
    )

    $tmpDir = Join-Path ([IO.Path]::GetTempPath()) ('pmt-mig03-ps51-check-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    [void][IO.Directory]::CreateDirectory($tmpDir)
    try {
        Write-Host "=== Windows PowerShell $($PSVersionTable.PSVersion) MIG-03 Self-Test (No Install, No Hosts/Registry Touch) ==="
        $setupAssetName = "PDFMathTranslate-Desktop-Setup-$TagName-win64.exe"
        $v130SetupUrl = "https://github.com/$ProdRepoName/releases/download/$TagName/$setupAssetName"
        $setupSha = Invoke-DownloadAndVerifySha256 `
            -AssetUrl $v130SetupUrl `
            -Sha256Url "$v130SetupUrl.sha256" `
            -AssetDestPath (Join-Path $tmpDir $setupAssetName) `
            -ShaDestPath (Join-Path $tmpDir "$setupAssetName.sha256")
        Write-Host "PASS: $setupAssetName SHA-256 verified under PS $($PSVersionTable.PSVersion): $setupSha"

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

        $sampleLog = "2026-12-06 업데이트 중단(PreparingFailed) 후 이전 버전 재실행: C:\...\PDFMathTranslate-Desktop.exe"
        if (-not ($sampleLog -like '*PreparingFailed*' -and $sampleLog -like '*이전 버전 재실행*')) {
            throw 'UTF-8 Korean log match failed under PowerShell 5.1!'
        }
        Write-Host 'PASS: UTF-8 Korean string matching verified under PowerShell 5.1.'
    } finally {
        if (Test-Path -LiteralPath $tmpDir) {
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($VerifySelfTestOnly) {
    Test-Mig03SelfTest -ProdRepoName $ProdRepo -TestRepoName $TestRepo -TagName $V130Tag
    exit 0
}

# Safety guard: refuse full execution outside Windows Sandbox (WDAGUtilityAccount)
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    throw "SAFETY BLOCK: Run-Mig03-Sandbox.ps1 is ONLY allowed inside Windows Sandbox (WDAGUtilityAccount). Current user: $env:USERNAME"
}

[void][IO.Directory]::CreateDirectory($OutDir)
$diagDirInit = Join-Path $OutDir 'diag'
if (Test-Path -LiteralPath $diagDirInit) {
    Remove-Item -LiteralPath $diagDirInit -Recurse -Force -ErrorAction SilentlyContinue
}
$logFile = Join-Path $OutDir 'mig03-sandbox-log.txt'
$reportFile = Join-Path $OutDir 'mig03-sandbox-report.md'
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
    $work = 'C:\Users\WDAGUtilityAccount\Mig03Work'
    $instRoot = Join-Path $env:LOCALAPPDATA 'PDFMathTranslate-Desktop'
    [void][IO.Directory]::CreateDirectory($work)

    if (-not [IO.File]::Exists((Join-Path $EngineSourcePath 'pdf2zh.exe'))) {
        throw "실제 번역 엔진(pdf2zh.exe)이 마운트되지 않았습니다: $EngineSourcePath"
    }

    # 0) Ensure VC++ 2015-2022 x64 Redistributable inside clean Sandbox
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
            }
        }
    }

    # Seed isolated config.v3.toml inside Sandbox to verify zero modification
    $cfgDir = Join-Path $env:USERPROFILE '.config\pdf2zh'
    [void][IO.Directory]::CreateDirectory($cfgDir)
    $cfgPath = Join-Path $cfgDir 'config.v3.toml'
    [IO.File]::WriteAllText($cfgPath, "lang_in = `"en`"`nlang_out = `"ko`"`n", [Text.UTF8Encoding]::new($false))
    $cfgHashBefore = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash

    # 1) Download and verify official published v1.3.0 Setup.exe
    $setupAssetName = "PDFMathTranslate-Desktop-Setup-$V130Tag-win64.exe"
    $v130SetupUrl = "https://github.com/$ProdRepo/releases/download/$V130Tag/$setupAssetName"
    $v130SetupPath = Join-Path $work $setupAssetName
    $v130ShaPath = Join-Path $work "$setupAssetName.sha256"

    Write-Host "1) 공개 $V130Tag Setup 다운로드 및 SHA-256 검증"
    $actualSetupSha = Invoke-DownloadAndVerifySha256 `
        -AssetUrl $v130SetupUrl `
        -Sha256Url "$v130SetupUrl.sha256" `
        -AssetDestPath $v130SetupPath `
        -ShaDestPath $v130ShaPath
    Write-Host "   SHA-256 검증 통과: $actualSetupSha" -ForegroundColor Green

    Write-Host "2) Sandbox 내부에 공개 $V130Tag + 실제 엔진($EngineSourcePath) 설치 중: $instRoot"
    $pInst = Start-Process -FilePath $v130SetupPath -ArgumentList @('--silent', '--install-root', "`"$instRoot`"", '--source-path', "`"$EngineSourcePath`"") -Wait -PassThru
    if ($pInst.ExitCode -ne 0) { throw "v1.3.0 Setup 실패 (종료 코드 $($pInst.ExitCode))" }

    $v130Ver = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion
    if ($v130Ver -ne '1.3.0.0') { throw "설치된 버전 불일치: 예상 1.3.0.0, 실제 $v130Ver" }

    # Seed a user translated PDF inside the installed real engine output folder
    $pdfFilesDir = Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files'
    [void][IO.Directory]::CreateDirectory($pdfFilesDir)
    [IO.File]::WriteAllText((Join-Path $pdfFilesDir 'v130-output.dual.pdf'), 'preserved-user-pdf-mig03', [Text.UTF8Encoding]::new($false))

    # Redirect ONLY Sandbox's installed engine-manifest.json desktopRepo -> MigrationTest repo
    $manifestPath = Join-Path $instRoot 'engine-manifest.json'
    $mObj = Read-Utf8Text $manifestPath | ConvertFrom-Json
    $mObj.desktopRepo = $TestRepo
    [IO.File]::WriteAllText($manifestPath, ($mObj | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    Write-Host "   Sandbox engine-manifest.json desktopRepo -> $TestRepo 설정 완료"

    Add-ReportRow 'SETUP-v1.3.0' 'PASS' 'N/A (자동)' "공개 v1.3.0 Setup SHA-256 검증($($actualSetupSha.Substring(0,12))...) 및 실제 엔진(v2.10.2) Sandbox 설치 완료 (FileVersion=$v130Ver)"

    # 3) Snapshot ALL root app file SHA-256 hashes BEFORE update attempt
    $trackedRootFiles = @(
        'PDFMathTranslate-Desktop.exe',
        'PDFMathTranslate-Updater.exe',
        'engine-manifest.json',
        'Microsoft.Web.WebView2.Core.dll',
        'Microsoft.Web.WebView2.WinForms.dll',
        'WebView2Loader.dll',
        'WebView2-LICENSE.txt',
        'LICENSE',
        'desktop-install.json'
    )
    $beforeHashes = @{}
    foreach ($rf in $trackedRootFiles) {
        $fp = Join-Path $instRoot $rf
        if ([IO.File]::Exists($fp)) {
            $beforeHashes[$rf] = (Get-FileHash -LiteralPath $fp -Algorithm SHA256).Hash
        }
    }
    Write-Host "3) 업데이트 전 설치 루트 파일 $($beforeHashes.Count)건 SHA-256 스냅샷 완료"

    # 4) Block ONLY builds.dotnet.microsoft.com inside Sandbox via hosts file so:
    #    - GitHub API / Release ZIP + .sha256 download & staging SUCCEED
    #    - .NET 10.0.15 runtime download (Preparing) FAILS immediately with connection refused
    Write-Host "4) Sandbox 내부에서 .NET 런타임 다운로드 도메인(builds.dotnet.microsoft.com)만 네트워크 차단 설정"
    $hostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    $blockBlock = "`r`n# MIG-03 Sandbox test: block ONLY .NET runtime download host`r`n127.0.0.1 builds.dotnet.microsoft.com`r`n::1 builds.dotnet.microsoft.com`r`n"
    [IO.File]::AppendAllText($hostsPath, $blockBlock, [Text.UTF8Encoding]::new($false))
    & ipconfig /flushdns | Out-Null
    $resolved = @([Net.Dns]::GetHostAddresses('builds.dotnet.microsoft.com') | ForEach-Object { $_.IPAddressToString })
    Write-Host "   builds.dotnet.microsoft.com DNS 해석 결과: $($resolved -join ', ')"
    if (-not ($resolved -contains '127.0.0.1' -or $resolved -contains '::1')) {
        throw "builds.dotnet.microsoft.com 차단이 적용되지 않았습니다: $($resolved -join ', ')"
    }

    $receiptPath = Join-Path $instRoot 'desktop-install.json'
    $statePath = Join-Path $instRoot 'updates\app\update-state.json'
    $regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop'
    $updateLogPath = Join-Path $instRoot 'logs\app-updates.log'

    # 5) Launch real v1.3.0 UI and wait for PreparingFailed + automatic v1.3.0 relaunch
    Write-Host ''
    Write-Host '======================================================================' -ForegroundColor Green
    Write-Host '[MIG-03 사용자 조작 안내]' -ForegroundColor Yellow
    Write-Host '  곧 v1.3.0 PDFMathTranslate Desktop 창이 열립니다.'
    Write-Host '  1) 상단 메뉴 [도움말] -> [데스크톱 앱 업데이트 확인]을 클릭하세요.'
    Write-Host "  2) 테스트 저장소($TestRepo)의 최신 릴리스(v2.0.0-migtest.3)가 표시되면 [다운로드 및 업데이트]를 클릭하세요."
    Write-Host '  3) ZIP 다운로드·SHA-256 검증·스테이징은 정상 통과한 뒤, .NET 런타임 다운로드 단계에서만 차단되어 실패합니다.'
    Write-Host '  4) 기존 v1.3.0 앱 창이 자동으로 다시 열릴 때까지 바로가기를 누르지 말고 기다려 주세요.'
    Write-Host "  (스크립트가 PreparingFailed 상태 및 v1.3.0 자동 재실행을 최대 $FailureTimeoutSec 초 동안 자동 대기합니다.)"
    Write-Host '======================================================================' -ForegroundColor Green

    Start-Process -FilePath (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe') -WorkingDirectory $instRoot

    $mig03Done = Wait-UntilCondition -TimeoutSec $FailureTimeoutSec -WaitingLabel 'MIG-03 (PreparingFailed & v1.3.0 relaunch)' -Condition {
        $s = Read-JsonSafe $statePath
        if ($null -eq $s) { return $false }
        if ([string]$s.state -ne 'Failed' -or [string]$s.phase -ne 'PreparingFailed') { return $false }
        $v130Proc = @(Get-Process -Name 'PDFMathTranslate-Desktop' -ErrorAction SilentlyContinue)
        return ($v130Proc.Count -gt 0)
    }
    if (-not $mig03Done) {
        throw "MIG-03 시간 초과 ($FailureTimeoutSec 초 내에 Failed/PreparingFailed 및 v1.3.0 재실행 상태에 도달하지 못했습니다)."
    }

    Start-Sleep -Seconds 2

    # 6) Automated post-failure integrity verification
    $changedFiles = New-Object 'System.Collections.Generic.List[string]'
    foreach ($kv in $beforeHashes.GetEnumerator()) {
        $fp = Join-Path $instRoot $kv.Key
        if (-not [IO.File]::Exists($fp)) {
            $changedFiles.Add("$($kv.Key) (MISSING)")
        } else {
            $afterHash = (Get-FileHash -LiteralPath $fp -Algorithm SHA256).Hash
            if ($afterHash -ne $kv.Value) {
                $changedFiles.Add("$($kv.Key) (HASH CHANGED)")
            }
        }
    }

    $receiptAfter = Read-JsonSafe $receiptPath
    $stateAfter = Read-JsonSafe $statePath
    $regVerAfter = (Get-ItemProperty -LiteralPath $regPath -Name 'DisplayVersion').DisplayVersion
    $exeVerAfter = (Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion
    $pdfPreserved = (Read-Utf8Text (Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\v130-output.dual.pdf')) -eq 'preserved-user-pdf-mig03'
    $cfgHashAfter = (Get-FileHash -LiteralPath $cfgPath -Algorithm SHA256).Hash
    $dotnetInstalled = Test-Path (Join-Path $instRoot 'dotnet\host\fxr\10.0.15\hostfxr.dll')
    $appDirExists = Test-Path (Join-Path $instRoot 'app')
    $v130Running = @(Get-Process -Name 'PDFMathTranslate-Desktop' -ErrorAction SilentlyContinue).Count -gt 0

    $logText = if ([IO.File]::Exists($updateLogPath)) { Read-Utf8Text $updateLogPath } else { '' }
    $hasStaged = $logText -like '*앱 업데이트 스테이징 완료*'
    $hasRuntimeAttempt = $logText -like '*런타임 다운로드 중*'
    $hasRelaunchLog = $logText -like '*업데이트 중단(PreparingFailed) 후 이전 버전 재실행*'

    if ($changedFiles.Count -gt 0 -or [int]$receiptAfter.format -ne 2 -or [string]$receiptAfter.appVersion -ne '1.3.0' `
        -or $regVerAfter -ne '1.3.0' -or $exeVerAfter -ne '1.3.0.0' -or -not $pdfPreserved `
        -or $cfgHashAfter -ne $cfgHashBefore -or $dotnetInstalled -or $appDirExists -or -not $v130Running `
        -or -not $hasStaged -or -not $hasRuntimeAttempt -or -not $hasRelaunchLog) {
        throw ("MIG-03 자동 검증 실패: changedFiles=[{0}], format={1}, appVer={2}, reg={3}, exeVer={4}, pdf={5}, cfgSame={6}, dotnet={7}, appDir={8}, v130Running={9}, staged={10}, rtAttempt={11}, relaunchLog={12}" -f `
            ($changedFiles -join ', '), $receiptAfter.format, $receiptAfter.appVersion, $regVerAfter, $exeVerAfter, $pdfPreserved, ($cfgHashAfter -eq $cfgHashBefore), $dotnetInstalled, $appDirExists, $v130Running, $hasStaged, $hasRuntimeAttempt, $hasRelaunchLog)
    }

    $mig03User = Prompt-UserConfirm "런타임 다운로드 차단 실패 후 설치 루트 파일이 보존되고 실제 v1.3.0 UI 창이 정상적으로 다시 열렸습니까? (변경된 루트 파일 0/$($beforeHashes.Count)건, DisplayVersion=$regVerAfter)"
    Add-ReportRow 'MIG-03' 'PASS' $mig03User "ZIP 검증·스테이징 통과 후 builds.dotnet.microsoft.com 차단 -> State=Failed/Phase=PreparingFailed, 루트 파일 $($beforeHashes.Count)건 SHA-256 100% 불변, format=2, DisplayVersion=$regVerAfter, dotnet\ 미생성, app\ 미생성, v1.3.0 UI 자동 재실행=$v130Running, PDF·config.v3.toml 불변"

    Write-Host "`nMIG-03 SANDBOX VERIFICATION COMPLETED!" -ForegroundColor Green
} catch {
    Add-ReportRow 'ERROR' 'FAIL' 'N/A' $_.Exception.Message
    Write-Error $_
} finally {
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
        "# Windows Sandbox MIG-03 Verification Report",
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
