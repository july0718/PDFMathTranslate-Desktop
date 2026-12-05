[CmdletBinding()]
param(
    [string]$SourcePath,
    [string]$InstallRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PDFMathTranslate-Desktop'),
    [string]$DesktopDirectory = [Environment]::GetFolderPath('DesktopDirectory'),
    [string]$StartMenuDirectory = [Environment]::GetFolderPath('Programs'),
    [string]$AppDir,
    [string]$DownloadUrl = 'https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/download/v2.10.2/pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip',
    [string]$ExpectedSha256 = '7AC1811B0F82078A86BCCE88E185EFFF75FC55A3752C7F9C015186E5214B3C0B',
    [switch]$AutoDownload,
    [switch]$SkipWebView2Check,
    [switch]$NonInteractive
)

$ErrorActionPreference = 'Stop'
$releaseTag = 'v2.10.2'
$releaseName = 'pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64'
$releaseAsset = $releaseName + '.zip'
$releasePageUrl = 'https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/tag/' + $releaseTag
$webView2DownloadUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'
$launcher = 'PDFMathTranslate-Desktop.exe'
$appFiles = @($launcher, 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'WebView2-LICENSE.txt')
$relativeEngine = 'runtime\pdf2zh\pdf2zh.exe'
$marker = 'desktop-install.json'

function Get-FullPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw '폴더 경로를 확인해 주세요.' }
    return [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path))
}

function Resolve-AppDir {
    if ($AppDir) { return (Get-FullPath $AppDir) }
    if ([IO.File]::Exists((Join-Path $PSScriptRoot $launcher))) { return $PSScriptRoot }
    $repoBuild = Join-Path (Split-Path -Parent $PSScriptRoot) 'build'
    if ([IO.File]::Exists((Join-Path $repoBuild $launcher))) { return $repoBuild }
    return $PSScriptRoot
}

function Test-WebView2Runtime {
    $clientGuid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $regPaths = @(
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$clientGuid",
        "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$clientGuid",
        "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$clientGuid"
    )
    foreach ($regPath in $regPaths) {
        try {
            $item = Get-ItemProperty -LiteralPath $regPath -Name 'pv' -ErrorAction SilentlyContinue
            if ($item -and -not [string]::IsNullOrWhiteSpace($item.pv) -and $item.pv -ne '0.0.0.0') {
                return $item.pv
            }
        } catch {}
    }
    return $null
}

function Find-LocalSource {
    if ($SourcePath) {
        return (Get-Item -LiteralPath $SourcePath -ErrorAction Stop).FullName
    }
    $localZip = Join-Path $PSScriptRoot $releaseAsset
    if ([IO.File]::Exists($localZip)) { return $localZip }

    $desktopExe = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($releaseName + '\pdf2zh\pdf2zh.exe')
    if ([IO.File]::Exists($desktopExe)) { return $desktopExe }

    $downloads = @(Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads')
    $knownFolders = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -ErrorAction SilentlyContinue
    $redirected = $knownFolders.'{374DE290-123F-4565-9164-39C4925E467B}'
    if ($redirected) { $downloads += [Environment]::ExpandEnvironmentVariables($redirected) }
    $downloads = @($downloads | Select-Object -Unique)

    foreach ($suffix in @('\pdf2zh\pdf2zh.exe', '.zip')) {
        foreach ($folder in $downloads) {
            $candidate = Join-Path $folder ($releaseName + $suffix)
            if ([IO.File]::Exists($candidate)) { return $candidate }
        }
    }
    return $null
}

function Invoke-EngineDownload([string]$Url, [string]$DestinationZip, [string]$Sha256) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $maxAttempts = 3
    $lastError = $null

    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
        if ($attempt -gt 1) {
            Write-Host "다운로드 재시도 ($attempt/$maxAttempts)..."
            Start-Sleep -Seconds 2
        }
        if ([IO.File]::Exists($DestinationZip)) { [IO.File]::Delete($DestinationZip) }
        try {
            Write-Host "공식 배포본 다운로드 중: $Url"
            $request = [Net.HttpWebRequest]::Create($Url)
            $request.UserAgent = 'PDFMathTranslate-Desktop-Installer/1.0'
            $request.Timeout = 30000
            $request.ReadWriteTimeout = 60000
            $request.AllowAutoRedirect = $true

            $response = $request.GetResponse()
            try {
                $totalBytes = $response.ContentLength
                $inStream = $response.GetResponseStream()
                $outStream = [IO.File]::Create($DestinationZip)
                try {
                    $buffer = New-Object byte[] 131072
                    $downloaded = [long]0
                    $lastReportedPct = -10
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    while (($read = $inStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                        $outStream.Write($buffer, 0, $read)
                        $downloaded += $read
                        if ($totalBytes -gt 0) {
                            $pct = [int][Math]::Floor(($downloaded * 100.0) / $totalBytes)
                            $mbDone = [Math]::Round($downloaded / 1MB, 1)
                            $mbTotal = [Math]::Round($totalBytes / 1MB, 1)
                            Write-Progress -Activity 'PDFMathTranslate 공식 배포본 다운로드 중' -Status "$mbDone MB / $mbTotal MB ($pct%)" -PercentComplete $pct
                            if ($pct -ge $lastReportedPct + 10 -or $pct -eq 100) {
                                $lastReportedPct = $pct
                                Write-Host ("  진행률: {0,3}% ({1:N1} MB / {2:N1} MB)" -f $pct, $mbDone, $mbTotal)
                            }
                        } elseif ($sw.Elapsed.TotalSeconds -ge 3) {
                            $mbDone = [Math]::Round($downloaded / 1MB, 1)
                            Write-Host ("  다운로드 중: {0:N1} MB" -f $mbDone)
                            $sw.Restart()
                        }
                    }
                    Write-Progress -Activity 'PDFMathTranslate 공식 배포본 다운로드 중' -Completed
                } finally {
                    $outStream.Dispose()
                    $inStream.Dispose()
                }
            } finally {
                $response.Dispose()
            }

            if (-not [string]::IsNullOrWhiteSpace($Sha256)) {
                Write-Host '다운로드 파일 무결성(SHA-256) 검증 중...'
                $actualHash = (Get-FileHash -LiteralPath $DestinationZip -Algorithm SHA256).Hash
                if ($actualHash -ne $Sha256.Trim().ToUpperInvariant()) {
                    [IO.File]::Delete($DestinationZip)
                    throw "다운로드한 파일의 SHA-256 해시가 공식 배포본과 일치하지 않습니다. (예상: $($Sha256.Trim().ToUpperInvariant()), 실제: $actualHash)"
                }
                Write-Host "무결성 검증 통과 (SHA-256: $actualHash)"
            }
            return
        } catch {
            Write-Progress -Activity 'PDFMathTranslate 공식 배포본 다운로드 중' -Completed
            $lastError = $_.Exception.Message
            Write-Warning "다운로드 시도 $attempt 실패: $lastError"
            if ([IO.File]::Exists($DestinationZip)) {
                try { [IO.File]::Delete($DestinationZip) } catch {}
            }
        }
    }

    throw "공식 배포본 다운로드에 실패했습니다 ($lastError). 네트워크 상태를 확인하거나 다음 주소에서 '$releaseAsset'을 직접 다운로드한 뒤 -SourcePath 또는 파일 선택으로 수동 설치해 주세요: $releasePageUrl"
}

function Select-OrDownloadSource([string]$DownloadTempDir) {
    $local = Find-LocalSource
    if ($local) {
        Write-Host "기존 호환 원본 발견: $local"
        return @{ Path = $local; Downloaded = $false }
    }

    if ($NonInteractive) {
        if ($AutoDownload) {
            [void][IO.Directory]::CreateDirectory($DownloadTempDir)
            $zipPath = Join-Path $DownloadTempDir $releaseAsset
            Invoke-EngineDownload -Url $DownloadUrl -DestinationZip $zipPath -Sha256 $ExpectedSha256
            return @{ Path = $zipPath; Downloaded = $true }
        }
        throw "배포본을 찾을 수 없습니다. -SourcePath에 기존 pdf2zh.exe 또는 with-assets ZIP 경로를 지정하거나 -AutoDownload를 사용해 주세요."
    }

    Write-Host ''
    Write-Host "로컬에서 호환되는 PDFMathTranslate 원본($releaseName)을 찾지 못했습니다."
    Write-Host "공식 GitHub Release($releaseTag, 약 579 MB)에서 자동 다운로드할 수 있습니다."
    Write-Host "  출처: $releasePageUrl"
    Write-Host ''
    $choice = Read-Host '진행 방법을 선택해 주세요 [D] 공식 배포본 자동 다운로드 (기본) / [B] 직접 파일 선택 / [C] 취소'
    if ([string]::IsNullOrWhiteSpace($choice)) { $choice = 'D' }
    $choice = $choice.Trim().ToUpperInvariant()

    if ($choice -eq 'D' -or $choice -eq 'Y') {
        [void][IO.Directory]::CreateDirectory($DownloadTempDir)
        $zipPath = Join-Path $DownloadTempDir $releaseAsset
        Invoke-EngineDownload -Url $DownloadUrl -DestinationZip $zipPath -Sha256 $ExpectedSha256
        return @{ Path = $zipPath; Downloaded = $true }
    } elseif ($choice -eq 'B') {
        Add-Type -AssemblyName System.Windows.Forms
        $picker = New-Object Windows.Forms.OpenFileDialog
        try {
            $picker.Title = '기존 pdf2zh.exe 또는 v2.10.2 with-assets ZIP을 선택해 주세요'
            $picker.Filter = 'PDFMathTranslate 배포본|pdf2zh.exe;*.zip|모든 파일|*.*'
            if ($picker.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { throw '설치를 취소했습니다.' }
            return @{ Path = $picker.FileName; Downloaded = $false }
        } finally {
            $picker.Dispose()
        }
    } else {
        throw '설치를 취소했습니다.'
    }
}

function Resolve-Source([string]$Path) {
    $item = Get-Item -LiteralPath $Path
    if (-not $item.PSIsContainer -and $item.Extension -eq '.zip') {
        return @{ Kind = 'zip'; Path = $item.FullName }
    }
    if ($item.PSIsContainer) {
        $exe = Join-Path $item.FullName 'pdf2zh.exe'
        if (-not [IO.File]::Exists($exe)) { $exe = Join-Path $item.FullName 'pdf2zh\pdf2zh.exe' }
    } elseif ($item.Name -eq 'pdf2zh.exe') {
        $exe = $item.FullName
    } else {
        throw 'pdf2zh.exe, 해당 배포 폴더 또는 with-assets ZIP을 선택해 주세요.'
    }
    if (-not [IO.File]::Exists($exe)) { throw '지정한 폴더에서 pdf2zh.exe를 찾을 수 없습니다.' }
    return @{ Kind = 'folder'; Path = [IO.Path]::GetDirectoryName($exe) }
}

function Assert-Engine([string]$Directory) {
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'runtime\python313.dll',
        'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA', 'site-packages\babeldoc-0.7.1.dist-info\METADATA')) {
        if (-not [IO.File]::Exists((Join-Path $Directory $name))) {
            throw "배포본이 불완전합니다. 누락된 파일: $name"
        }
    }
    if ([IO.Directory]::GetFiles($Directory, 'offline_assets_*.zip').Count -eq 0) {
        throw 'v2.10.2 with-assets 배포본의 오프라인 에셋 ZIP이 없습니다.'
    }
}

function Expand-Release([string]$Archive, [string]$RuntimeDir) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        if ($null -eq $zip.GetEntry('pdf2zh/pdf2zh.exe')) { throw 'ZIP 내부에 pdf2zh/pdf2zh.exe가 없습니다.' }
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if (-not $name.StartsWith('pdf2zh/', [StringComparison]::Ordinal) -or
                $name -match '[\\:\x00-\x1f<>"|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|/(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)') {
                throw '예상한 배포본 폴더 밖의 항목 또는 Windows에서 사용할 수 없는 파일명이 ZIP에 있습니다.'
            }
        }
        # The framework validates destination paths and creates files without overwriting.
        [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $RuntimeDir)
    } finally {
        $zip.Dispose()
    }
}

function Copy-Engine([string]$Source, [string]$Target) {
    Assert-Engine $Source
    $robocopy = Join-Path $env:SystemRoot 'System32\robocopy.exe'
    & $robocopy $Source $Target /E /COPY:DAT /DCOPY:DAT /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "배포본 복사 실패 (robocopy $LASTEXITCODE). 사용 중인 파일 및 여유 공간을 확인해 주세요." }
}

function Publish-Install([string]$Root, [string]$Source, [string]$ResolvedAppDir) {
    $info = Resolve-Source $Source
    $parent = [IO.Path]::GetDirectoryName($Root)
    if (-not $parent -or $parent -eq $Root) { throw '설치 전용 폴더를 지정해 주세요.' }
    if ($info.Kind -eq 'folder') {
        $sourcePrefix = $info.Path.TrimEnd('\') + '\'
        if (($Root + '\').StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw '원본 폴더 밖에 설치 경로를 지정해 주세요.'
        }
    }
    [void][IO.Directory]::CreateDirectory($parent)
    $scratch = Join-Path $parent ('pmt-setup-' + [Guid]::NewGuid().ToString('N'))
    # Create a private working directory beside the final folder for an atomic same-volume rename.
    [void](New-Item -ItemType Directory -Path $scratch -ErrorAction Stop)
    try {
        $runtimeDir = Join-Path $scratch 'runtime'
        [void][IO.Directory]::CreateDirectory($runtimeDir)
        Write-Host "배포본 준비 중: $($info.Path)"
        if ($info.Kind -eq 'zip') {
            Expand-Release $info.Path $runtimeDir
        } else {
            Copy-Engine $info.Path (Join-Path $runtimeDir 'pdf2zh')
        }
        Assert-Engine (Join-Path $runtimeDir 'pdf2zh')
        foreach ($name in $appFiles) {
            [IO.File]::Copy((Join-Path $ResolvedAppDir $name), (Join-Path $scratch $name), $false)
        }
        $receipt = [ordered]@{ product = 'PDFMathTranslate-Desktop'; format = 1; release = $releaseName }
        [IO.File]::WriteAllText((Join-Path $scratch $marker), ($receipt | ConvertTo-Json))
        [IO.Directory]::Move($scratch, $Root)
    } finally {
        if ([IO.Directory]::Exists($scratch)) {
            $actual = (Get-Item -LiteralPath $scratch -Force).FullName
            if ([IO.Path]::GetDirectoryName($actual) -eq $parent -and [IO.Path]::GetFileName($actual) -match '^pmt-setup-[a-f0-9]{32}$') {
                Remove-Item -LiteralPath $actual -Recurse -Force
            }
        }
    }
}

function Confirm-Existing([string]$Root, [string]$ResolvedAppDir) {
    $receiptFile = Join-Path $Root $marker
    if (-not [IO.File]::Exists($receiptFile)) { throw "설치 경로를 다른 파일이 사용 중입니다. -InstallRoot로 새 폴더를 지정해 주세요. $Root" }
    $receipt = [IO.File]::ReadAllText($receiptFile) | ConvertFrom-Json
    if ($receipt.product -ne 'PDFMathTranslate-Desktop' -or $receipt.format -ne 1 -or $receipt.release -ne $releaseName) {
        throw '다른 설치 기록이 있습니다. -InstallRoot로 새 폴더를 지정해 주세요.'
    }
    Assert-Engine ([IO.Path]::GetDirectoryName((Join-Path $Root $relativeEngine)))
    foreach ($name in $appFiles) {
        $existing = Join-Path $Root $name
        if (-not [IO.File]::Exists($existing) -or
            (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $ResolvedAppDir $name) -Algorithm SHA256).Hash) {
            throw "설치 파일 $name 버전이 다르거나 누락되었습니다. -InstallRoot로 별도 폴더에 설치해 주세요."
        }
    }
    Write-Host "기존 설치 확인: $Root"
}

function New-AppShortcut($Shell, [string]$Directory, [string]$Root) {
    [void][IO.Directory]::CreateDirectory($Directory)
    $target = Join-Path $Root $launcher
    for ($i = 1; $i -le 999; $i++) {
        $name = if ($i -eq 1) { 'PDFMathTranslate Desktop.lnk' } else { "PDFMathTranslate Desktop ($i).lnk" }
        $path = Join-Path $Directory $name
        if (Test-Path -LiteralPath $path) {
            # Leave the existing shortcut, including its icon and display preferences, intact.
            try {
                $existingLink = $Shell.CreateShortcut($path)
                if ($existingLink.TargetPath -eq $target -and $existingLink.Arguments -eq '') { return $path }
            } catch {}
            continue
        }
        $tempLink = Join-Path $Directory ('.pmt-' + [Guid]::NewGuid().ToString('N') + '.lnk')
        try {
            $link = $Shell.CreateShortcut($tempLink)
            $link.TargetPath = $target
            $link.WorkingDirectory = $Root
            $link.IconLocation = "$target,0"
            $link.Description = 'PDFMathTranslate 데스크톱 번역기'
            $link.Save()
            # Move fails if another file appeared, without replacing that file.
            try { [IO.File]::Move($tempLink, $path) } catch {
                if (Test-Path -LiteralPath $path) { continue }
                throw
            }
            return $path
        } finally {
            if ([IO.File]::Exists($tempLink)) { [IO.File]::Delete($tempLink) }
        }
    }
    throw "새 바로가기 이름을 만들 수 없습니다. $Directory"
}

$downloadTempDir = $null
try {
    $rootPath = (Get-FullPath $InstallRoot).TrimEnd('\')
    $desktopPath = Get-FullPath $DesktopDirectory
    $menuPath = Get-FullPath $StartMenuDirectory
    $resolvedAppDir = Resolve-AppDir

    foreach ($name in $appFiles) {
        if (-not [IO.File]::Exists((Join-Path $resolvedAppDir $name))) {
            throw "설치 파일 $name 을 찾을 수 없습니다. 실행기 ZIP 전체를 먼저 풀어 주세요."
        }
    }

    $webView2Version = $null
    if (-not $SkipWebView2Check) {
        $webView2Version = Test-WebView2Runtime
        if ($webView2Version) {
            Write-Host "Microsoft Edge WebView2 Runtime 확인됨 (버전 $webView2Version)"
        } else {
            Write-Warning "Microsoft Edge WebView2 Runtime이 감지되지 않았습니다. 앱 실행을 위해 공식 설치가 필요합니다: $webView2DownloadUrl"
        }
    }

    if (Test-Path -LiteralPath $rootPath) {
        Confirm-Existing $rootPath $resolvedAppDir
    } else {
        $downloadTempDir = Join-Path ([IO.Path]::GetTempPath()) ('pmt-download-' + [Guid]::NewGuid().ToString('N'))
        $selected = Select-OrDownloadSource -DownloadTempDir $downloadTempDir
        Publish-Install $rootPath $selected.Path $resolvedAppDir
    }

    $shell = New-Object -ComObject WScript.Shell
    $desktopShortcut = New-AppShortcut $shell $desktopPath $rootPath
    $menuShortcut = New-AppShortcut $shell $menuPath $rootPath
    Write-Host "설치 완료: $rootPath"
    Write-Host "바탕화면: $desktopShortcut"
    Write-Host "시작 메뉴: $menuShortcut"
    if (-not $SkipWebView2Check -and -not $webView2Version) {
        Write-Warning "앱을 실행하기 전에 Microsoft Edge WebView2 Runtime을 설치해 주세요: $webView2DownloadUrl"
    }
} catch {
    [Console]::Error.WriteLine("설치 중단: " + $_.Exception.Message)
    exit 1
} finally {
    if ($downloadTempDir -and [IO.Directory]::Exists($downloadTempDir)) {
        try { Remove-Item -LiteralPath $downloadTempDir -Recurse -Force } catch {}
    }
}
exit 0
