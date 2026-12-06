[CmdletBinding()]
param(
    [string]$SourcePath,
    [string]$InstallRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PDFMathTranslate-Desktop'),
    [string]$DesktopDirectory = [Environment]::GetFolderPath('DesktopDirectory'),
    [string]$StartMenuDirectory = [Environment]::GetFolderPath('Programs'),
    [string]$AppDir,
    [ValidateSet('Stable', 'Latest', 'Specific')][string]$EngineChannel = 'Stable',
    [string]$EngineVersion,
    [string]$ApiBaseUrl = 'https://api.github.com',
    [string]$DownloadUrl,
    [string]$ExpectedSha256,
    [switch]$AutoDownload,
    [switch]$Upgrade,
    [switch]$SkipWebView2Check,
    [switch]$SkipRegistry,
    [string]$RegistrySubKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop',
    [switch]$ProvisionRuntime,
    [switch]$SkipRuntimeProvision,
    [string]$LocalRuntimeDir,
    [switch]$NonInteractive
)

$ErrorActionPreference = 'Stop'
$webView2DownloadUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'
$launcher = 'PDFMathTranslate-Desktop.exe'
$updater = 'PDFMathTranslate-Updater.exe'
$manifestName = 'engine-manifest.json'
$appFiles = @($launcher, $updater, $manifestName, 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'WebView2-LICENSE.txt')
$marker = 'desktop-install.json'

# Built-in fallback defaults (overridden by engine-manifest.json when present)
$appVersion = '2.0.0'
$engineRepo = 'PDFMathTranslate-next/PDFMathTranslate-next'
$stableTag = 'v2.10.2'
$stableBabelDoc = 'v0.7.1'
$stableReleaseName = 'pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64'
$stableAsset = $stableReleaseName + '.zip'
$stableDownloadUrl = 'https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/download/v2.10.2/pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip'
$stableSha256 = '7AC1811B0F82078A86BCCE88E185EFFF75FC55A3752C7F9C015186E5214B3C0B'
$knownCompatibility = @{ 'v2.10.2' = 'Compatible' }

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

function Import-Manifest([string]$ResolvedAppDir) {
    $path = Join-Path $ResolvedAppDir $manifestName
    if (-not [IO.File]::Exists($path)) { return }
    $m = [IO.File]::ReadAllText($path, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json
    if ($m.desktopAppVersion) { $script:appVersion = [string]$m.desktopAppVersion }
    if ($m.engineRepo) { $script:engineRepo = [string]$m.engineRepo }
    if ($m.stableEngine) {
        if ($m.stableEngine.tag) { $script:stableTag = [string]$m.stableEngine.tag }
        if ($m.stableEngine.babelDocVersion) { $script:stableBabelDoc = [string]$m.stableEngine.babelDocVersion }
        if ($m.stableEngine.releaseName) { $script:stableReleaseName = [string]$m.stableEngine.releaseName }
        if ($m.stableEngine.assetName) { $script:stableAsset = [string]$m.stableEngine.assetName }
        if ($m.stableEngine.downloadUrl) { $script:stableDownloadUrl = [string]$m.stableEngine.downloadUrl }
        if ($m.stableEngine.sha256) { $script:stableSha256 = ([string]$m.stableEngine.sha256).Trim().ToUpperInvariant() }
    }
    if ($m.knownCompatibility) {
        foreach ($prop in $m.knownCompatibility.PSObject.Properties) {
            $script:knownCompatibility[$prop.Name] = [string]$prop.Value
        }
    }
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

function Parse-Sha256Digest([string]$Digest) {
    if ([string]::IsNullOrWhiteSpace($Digest)) { return $null }
    $s = $Digest.Trim()
    if ($s.StartsWith('sha256:', [StringComparison]::OrdinalIgnoreCase)) { $s = $s.Substring(7).Trim() }
    if ($s -match '^[0-9a-fA-F]{64}$') { return $s.ToUpperInvariant() }
    return $null
}

function Parse-Semver([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    if ($Text -match '(\d+)\.(\d+)(?:\.(\d+))?') {
        $patch = if ($Matches[3]) { [int]$Matches[3] } else { 0 }
        return New-Object Version ([int]$Matches[1]), ([int]$Matches[2]), $patch
    }
    return $null
}

function Select-CompatibleAsset($ReleaseObj) {
    if (-not $ReleaseObj -or -not $ReleaseObj.assets) { return $null }
    $best = $null
    $bestBabel = $null
    foreach ($asset in $ReleaseObj.assets) {
        $name = [string]$asset.name
        $lower = $name.ToLowerInvariant()
        if (-not ($lower.StartsWith('pdf2zh') -and $lower.EndsWith('.zip') -and $lower.Contains('win64') -and $lower.Contains('with-assets'))) {
            continue
        }
        $babelVer = $null
        if ($name -match 'BabelDOC[-_](v?\d+(?:\.\d+)*)') {
            $babelVer = Parse-Semver $Matches[1]
        }
        if ($null -eq $best -or ($babelVer -and (-not $bestBabel -or $babelVer -gt $bestBabel))) {
            $best = $asset
            $bestBabel = $babelVer
        }
    }
    return $best
}

function Get-GitHubReleaseTarget([string]$Channel, [string]$Tag) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $base = $ApiBaseUrl.TrimEnd('/')
    $headers = @{ 'User-Agent' = "PDFMathTranslate-Desktop-Installer/$appVersion"; 'Accept' = 'application/vnd.github+json' }

    if ($Channel -eq 'Latest') {
        $url = "$base/repos/$engineRepo/releases/latest"
        Write-Host "공식 최신 정식 릴리스 조회 중: $url"
        $rel = Invoke-RestMethod -Uri $url -Headers $headers -TimeoutSec 20
        if ($rel.draft -or $rel.prerelease) { throw '최신 릴리스가 정식 배포본이 아닙니다(Draft 또는 Prerelease).' }
    } elseif ($Channel -eq 'Specific') {
        if ([string]::IsNullOrWhiteSpace($Tag)) { throw '-EngineVersion에 설치할 버전 태그(예: v2.10.2)를 지정해 주세요.' }
        $normTag = $Tag.Trim()
        if (-not $normTag.StartsWith('v', [StringComparison]::OrdinalIgnoreCase)) { $normTag = 'v' + $normTag }
        $url = "$base/repos/$engineRepo/releases/tags/$([Uri]::EscapeDataString($normTag))"
        Write-Host "지정 버전 릴리스 조회 중: $url"
        $rel = Invoke-RestMethod -Uri $url -Headers $headers -TimeoutSec 20
        if ($rel.draft) { throw "지정한 릴리스($normTag)는 Draft 상태입니다." }
    } else {
        return @{
            Tag = $stableTag
            BabelDocVersion = $stableBabelDoc
            AssetName = $stableAsset
            DownloadUrl = if ($DownloadUrl) { $DownloadUrl } else { $stableDownloadUrl }
            Sha256 = if ($ExpectedSha256) { Parse-Sha256Digest $ExpectedSha256 } else { $stableSha256 }
            Compatibility = 'Compatible'
        }
    }

    $asset = Select-CompatibleAsset $rel
    if (-not $asset) {
        throw "릴리스 $($rel.tag_name)에서 호환 가능한 Windows x64 with-assets 배포본을 찾을 수 없습니다."
    }
    $digest = Parse-Sha256Digest ([string]$asset.digest)
    if (-not $digest -and $rel.tag_name -eq $stableTag) { $digest = $stableSha256 }
    if (-not $digest) {
        throw "릴리스 $($rel.tag_name)의 자산($($asset.name))에 신뢰 가능한 SHA-256 무결성 검증 정보가 없어 자동 설치를 중단합니다."
    }
    $babel = ''
    if ([string]$asset.name -match 'BabelDOC[-_](v?\d+(?:\.\d+)*)') {
        $babel = if ($Matches[1].StartsWith('v')) { $Matches[1] } else { 'v' + $Matches[1] }
    }
    $compat = if ($knownCompatibility.ContainsKey([string]$rel.tag_name)) { $knownCompatibility[[string]$rel.tag_name] } else { 'Unverified' }
    return @{
        Tag = [string]$rel.tag_name
        BabelDocVersion = $babel
        AssetName = [string]$asset.name
        DownloadUrl = [string]$asset.browser_download_url
        Sha256 = $digest
        Compatibility = $compat
    }
}

function Find-LocalSource {
    if ($SourcePath) {
        return (Get-Item -LiteralPath $SourcePath -ErrorAction Stop).FullName
    }
    $localZip = Join-Path $PSScriptRoot $stableAsset
    if ([IO.File]::Exists($localZip)) { return $localZip }

    $desktopExe = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($stableReleaseName + '\pdf2zh\pdf2zh.exe')
    if ([IO.File]::Exists($desktopExe)) { return $desktopExe }

    $downloads = @(Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads')
    $knownFolders = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -ErrorAction SilentlyContinue
    $redirected = $knownFolders.'{374DE290-123F-4565-9164-39C4925E467B}'
    if ($redirected) { $downloads += [Environment]::ExpandEnvironmentVariables($redirected) }
    $downloads = @($downloads | Select-Object -Unique)

    foreach ($suffix in @('\pdf2zh\pdf2zh.exe', '.zip')) {
        foreach ($folder in $downloads) {
            $candidate = Join-Path $folder ($stableReleaseName + $suffix)
            if ([IO.File]::Exists($candidate)) { return $candidate }
        }
    }
    return $null
}

function Invoke-EngineDownload([string]$Url, [string]$DestinationZip, [string]$Sha256) {
    $expected = Parse-Sha256Digest $Sha256
    if (-not $expected) {
        throw '신뢰 가능한 SHA-256 무결성 검증 정보가 없어 자동 다운로드를 중단합니다.'
    }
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
            $request.UserAgent = "PDFMathTranslate-Desktop-Installer/$appVersion"
            $request.Timeout = 30000
            $request.ReadWriteTimeout = 60000
            $request.AllowAutoRedirect = $true

            $response = $request.GetResponse()
            try {
                $totalBytes = $response.ContentLength
                $inStream = $response.GetResponseStream()
                $outStream = [IO.File]::Create($DestinationZip)
                try {
                    $buffer = New-Object byte[] 1048576
                    $downloaded = [long]0
                    $lastReportedPct = -5
                    $lastProgressPct = -1
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    while (($read = $inStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                        $outStream.Write($buffer, 0, $read)
                        $downloaded += $read
                        if ($totalBytes -gt 0) {
                            $pct = [int][Math]::Floor(($downloaded * 100.0) / $totalBytes)
                            if (-not $NonInteractive -and $pct -gt $lastProgressPct) {
                                $lastProgressPct = $pct
                                $mbDone = [Math]::Round($downloaded / 1MB, 1)
                                $mbTotal = [Math]::Round($totalBytes / 1MB, 1)
                                Write-Progress -Activity 'PDFMathTranslate 공식 배포본 다운로드 중' -Status "$mbDone MB / $mbTotal MB ($pct%)" -PercentComplete $pct
                            }
                            if ($pct -ge $lastReportedPct + 5 -or $pct -eq 100) {
                                $lastReportedPct = $pct
                                $mbDone = [Math]::Round($downloaded / 1MB, 1)
                                $mbTotal = [Math]::Round($totalBytes / 1MB, 1)
                                Write-Host ("  진행률: {0,3}% ({1:N1} MB / {2:N1} MB)" -f $pct, $mbDone, $mbTotal)
                            }
                        } elseif ($sw.Elapsed.TotalSeconds -ge 3) {
                            $mbDone = [Math]::Round($downloaded / 1MB, 1)
                            Write-Host ("  다운로드 중: {0:N1} MB" -f $mbDone)
                            $sw.Restart()
                        }
                    }
                    if (-not $NonInteractive) {
                        Write-Progress -Activity 'PDFMathTranslate 공식 배포본 다운로드 중' -Completed
                    }
                } finally {
                    $outStream.Dispose()
                    $inStream.Dispose()
                }
            } finally {
                $response.Dispose()
            }

            Write-Host '다운로드 파일 무결성(SHA-256) 검증 중...'
            $actualHash = (Get-FileHash -LiteralPath $DestinationZip -Algorithm SHA256).Hash
            if ($actualHash -ne $expected) {
                [IO.File]::Delete($DestinationZip)
                throw "다운로드한 파일의 SHA-256 해시가 공식 배포본과 일치하지 않습니다. (예상: $expected, 실제: $actualHash)"
            }
            Write-Host "무결성 검증 통과 (SHA-256: $actualHash)"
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

    throw "공식 배포본 다운로드에 실패했습니다 ($lastError). 네트워크 상태를 확인하거나 GitHub Releases(https://github.com/$engineRepo/releases)에서 직접 다운로드한 뒤 -SourcePath로 수동 설치해 주세요."
}

function Select-OrDownloadSource([string]$DownloadTempDir) {
    if ($SourcePath) {
        $found = Find-LocalSource
        Write-Host "지정 원본 사용: $found"
        return @{ Path = $found; Tag = $null; BabelDoc = $null }
    }

    if ($NonInteractive) {
        if ($AutoDownload -or $EngineChannel -ne 'Stable' -or $EngineVersion) {
            $ch = if ($EngineVersion) { 'Specific' } else { $EngineChannel }
            $target = Get-GitHubReleaseTarget -Channel $ch -Tag $EngineVersion
            if ($target.Compatibility -ne 'Compatible') {
                Write-Warning "주의: $($target.Tag) 버전은 호환성 $($target.Compatibility) 상태입니다."
            }
            [void][IO.Directory]::CreateDirectory($DownloadTempDir)
            $zipPath = Join-Path $DownloadTempDir $target.AssetName
            Invoke-EngineDownload -Url $target.DownloadUrl -DestinationZip $zipPath -Sha256 $target.Sha256
            return @{ Path = $zipPath; Tag = $target.Tag; BabelDoc = $target.BabelDocVersion }
        }
        $local = Find-LocalSource
        if ($local) {
            Write-Host "기존 호환 원본 발견: $local"
            return @{ Path = $local; Tag = $null; BabelDoc = $null }
        }
        throw '배포본을 찾을 수 없습니다. -SourcePath로 기존 배포본을 지정하거나 -AutoDownload를 사용해 주세요.'
    }

    $local = Find-LocalSource
    Write-Host ''
    Write-Host "=== PDFMathTranslate Desktop v$appVersion 설치 방식 선택 ==="
    Write-Host "  [1] 권장 안정 버전 자동 설치 ($stableTag / BabelDOC $stableBabelDoc) [기본]"
    Write-Host '  [2] 공식 최신 정식 버전 자동 설치 (호환성 미검증 시 경고)'
    Write-Host '  [3] 특정 버전 태그 선택 설치 (예: v2.10.2)'
    if ($local) {
        Write-Host "  [4] 기존 로컬 원본 재사용 ($local)"
    } else {
        Write-Host '  [4] 기존 로컬 pdf2zh.exe 또는 폴더 선택'
    }
    Write-Host '  [5] 로컬 ZIP 파일로 수동 설치'
    Write-Host '  [C] 취소'
    Write-Host ''
    $defaultChoice = if ($local) { '4' } else { '1' }
    $choice = Read-Host "선택해 주세요 (기본: $defaultChoice)"
    if ([string]::IsNullOrWhiteSpace($choice)) { $choice = $defaultChoice }
    $choice = $choice.Trim().ToUpperInvariant()

    if ($choice -eq '1') {
        $target = Get-GitHubReleaseTarget -Channel 'Stable' -Tag $null
        [void][IO.Directory]::CreateDirectory($DownloadTempDir)
        $zipPath = Join-Path $DownloadTempDir $target.AssetName
        Invoke-EngineDownload -Url $target.DownloadUrl -DestinationZip $zipPath -Sha256 $target.Sha256
        return @{ Path = $zipPath; Tag = $target.Tag; BabelDoc = $target.BabelDocVersion }
    } elseif ($choice -eq '2') {
        $target = Get-GitHubReleaseTarget -Channel 'Latest' -Tag $null
        if ($target.Compatibility -ne 'Compatible') {
            Write-Warning "주의: 공식 최신 버전 $($target.Tag)은 호환성 [$($target.Compatibility)] 상태입니다."
            $ok = Read-Host '계속 진행하시겠습니까? [Y/N] (기본: N)'
            if ($ok.Trim().ToUpperInvariant() -ne 'Y') { throw '설치를 취소했습니다.' }
        }
        [void][IO.Directory]::CreateDirectory($DownloadTempDir)
        $zipPath = Join-Path $DownloadTempDir $target.AssetName
        Invoke-EngineDownload -Url $target.DownloadUrl -DestinationZip $zipPath -Sha256 $target.Sha256
        return @{ Path = $zipPath; Tag = $target.Tag; BabelDoc = $target.BabelDocVersion }
    } elseif ($choice -eq '3') {
        $verInput = Read-Host '설치할 PDFMathTranslate-next 버전 태그를 입력하세요 (예: v2.10.2)'
        $target = Get-GitHubReleaseTarget -Channel 'Specific' -Tag $verInput
        if ($target.Compatibility -ne 'Compatible') {
            Write-Warning "주의: 선택한 버전 $($target.Tag)은 호환성 [$($target.Compatibility)] 상태입니다."
            $ok = Read-Host '계속 진행하시겠습니까? [Y/N] (기본: N)'
            if ($ok.Trim().ToUpperInvariant() -ne 'Y') { throw '설치를 취소했습니다.' }
        }
        [void][IO.Directory]::CreateDirectory($DownloadTempDir)
        $zipPath = Join-Path $DownloadTempDir $target.AssetName
        Invoke-EngineDownload -Url $target.DownloadUrl -DestinationZip $zipPath -Sha256 $target.Sha256
        return @{ Path = $zipPath; Tag = $target.Tag; BabelDoc = $target.BabelDocVersion }
    } elseif ($choice -eq '4' -and $local) {
        return @{ Path = $local; Tag = $null; BabelDoc = $null }
    } elseif ($choice -eq '4' -or $choice -eq '5') {
        Add-Type -AssemblyName System.Windows.Forms
        $picker = New-Object Windows.Forms.OpenFileDialog
        try {
            $picker.Title = if ($choice -eq '5') { 'with-assets ZIP 파일을 선택해 주세요' } else { '기존 pdf2zh.exe 또는 with-assets ZIP을 선택해 주세요' }
            $picker.Filter = if ($choice -eq '5') { 'ZIP 파일|*.zip|모든 파일|*.*' } else { 'PDFMathTranslate 배포본|pdf2zh.exe;*.zip|모든 파일|*.*' }
            if ($picker.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { throw '설치를 취소했습니다.' }
            return @{ Path = $picker.FileName; Tag = $null; BabelDoc = $null }
        } finally { $picker.Dispose() }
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

function Get-DetectedEngineVersions([string]$Directory) {
    $pdfTag = $null
    $babelVer = $null
    $sp = Join-Path $Directory 'site-packages'
    if ([IO.Directory]::Exists($sp)) {
        $pdfDirs = [IO.Directory]::GetDirectories($sp, 'pdf2zh_next-*.dist-info')
        if ($pdfDirs.Length -gt 0) {
            $pdfDist = $pdfDirs[0]
            $meta = Join-Path $pdfDist 'METADATA'
            if ([IO.File]::Exists($meta)) {
                foreach ($line in [IO.File]::ReadAllLines($meta)) {
                    if ($line.StartsWith('Version:', [StringComparison]::OrdinalIgnoreCase)) {
                        $v = $line.Substring(8).Trim()
                        $pdfTag = if ($v.StartsWith('v')) { $v } else { 'v' + $v }
                        break
                    }
                }
            }
            if (-not $pdfTag -and [IO.Path]::GetFileName($pdfDist) -match 'pdf2zh_next-([^-]+)\.dist-info') { $pdfTag = 'v' + $Matches[1] }
        }
        $babelDirs = [IO.Directory]::GetDirectories($sp, 'babeldoc-*.dist-info')
        if ($babelDirs.Length -gt 0) {
            $babelDist = $babelDirs[0]
            $meta = Join-Path $babelDist 'METADATA'
            if ([IO.File]::Exists($meta)) {
                foreach ($line in [IO.File]::ReadAllLines($meta)) {
                    if ($line.StartsWith('Version:', [StringComparison]::OrdinalIgnoreCase)) {
                        $v = $line.Substring(8).Trim()
                        $babelVer = if ($v.StartsWith('v')) { $v } else { 'v' + $v }
                        break
                    }
                }
            }
            if (-not $babelVer -and [IO.Path]::GetFileName($babelDist) -match 'babeldoc-([^-]+)\.dist-info') { $babelVer = 'v' + $Matches[1] }
        }
    }
    return @{ Tag = $pdfTag; BabelDoc = $babelVer }
}

function Assert-Engine([string]$Directory) {
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int')) {
        if (-not [IO.File]::Exists((Join-Path $Directory $name))) {
            throw "배포본이 불완전합니다. 누락된 파일: $name"
        }
    }
    $rt = Join-Path $Directory 'runtime'
    if (-not [IO.Directory]::Exists($rt) -or [IO.Directory]::GetFiles($rt, 'python3*.dll').Count -eq 0) {
        throw '배포본이 불완전합니다. 누락된 파일: runtime\python3*.dll'
    }
    $sp = Join-Path $Directory 'site-packages'
    if (-not [IO.Directory]::Exists($sp) -or
        [IO.Directory]::GetDirectories($sp, 'pdf2zh_next-*.dist-info').Count -eq 0 -or
        [IO.Directory]::GetDirectories($sp, 'babeldoc-*.dist-info').Count -eq 0) {
        throw '배포본이 불완전합니다. pdf2zh_next 또는 babeldoc 메타데이터가 없습니다.'
    }
    if ([IO.Directory]::GetFiles($Directory, 'offline_assets_*.zip').Count -eq 0) {
        throw 'with-assets 배포본의 오프라인 에셋 ZIP이 없습니다.'
    }
}

function Expand-Release([string]$Archive, [string]$TargetParent) {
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
        [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $TargetParent)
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

function Write-ActiveEngineFile([string]$RuntimeDir, [string]$Tag, [string]$BabelDoc, [string]$RelExePath, [string]$PrevTag, [string]$PrevExePath) {
    $state = [ordered]@{
        format = 1
        activeTag = $Tag
        babelDocVersion = $BabelDoc
        activeExePath = $RelExePath
        previousTag = if ($PrevTag) { $PrevTag } else { '' }
        previousExePath = if ($PrevExePath) { $PrevExePath } else { '' }
        updatedAt = [DateTime]::UtcNow.ToString('O')
    }
    [IO.File]::WriteAllText((Join-Path $RuntimeDir 'active-engine.json'), ($state | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
}

function Move-DirectoryWithRetry([string]$Source, [string]$Destination) {
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            [IO.Directory]::Move($Source, $Destination)
            return
        } catch {
            if ($attempt -eq 10) { throw }
            Start-Sleep -Milliseconds 150
        }
    }
}

function Publish-Install([string]$Root, $Selected, [string]$ResolvedAppDir) {
    $info = Resolve-Source $Selected.Path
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
    [void](New-Item -ItemType Directory -Path $scratch -ErrorAction Stop)
    try {
        $runtimeDir = Join-Path $scratch 'runtime'
        $tempExtract = Join-Path $runtimeDir '_staging'
        [void][IO.Directory]::CreateDirectory($tempExtract)
        Write-Host "배포본 준비 중: $($info.Path)"
        if ($info.Kind -eq 'zip') {
            Expand-Release $info.Path $tempExtract
        } else {
            Copy-Engine $info.Path (Join-Path $tempExtract 'pdf2zh')
        }
        $engineDir = Join-Path $tempExtract 'pdf2zh'
        Assert-Engine $engineDir
        $detected = Get-DetectedEngineVersions $engineDir
        $tag = if ($Selected.Tag) { $Selected.Tag } elseif ($detected.Tag) { $detected.Tag } else { $stableTag }
        $babel = if ($Selected.BabelDoc) { $Selected.BabelDoc } elseif ($detected.BabelDoc) { $detected.BabelDoc } else { $stableBabelDoc }
        $safeTag = [Regex]::Replace($tag, '[^a-zA-Z0-9._-]', '_')

        $versionsDir = Join-Path $runtimeDir 'versions'
        [void][IO.Directory]::CreateDirectory($versionsDir)
        $versionTarget = Join-Path $versionsDir $safeTag
        Move-DirectoryWithRetry $tempExtract $versionTarget

        $relExe = "runtime\versions\$safeTag\pdf2zh\pdf2zh.exe"
        Write-ActiveEngineFile -RuntimeDir $runtimeDir -Tag $tag -BabelDoc $babel -RelExePath $relExe -PrevTag '' -PrevExePath ''

        foreach ($name in $appFiles) {
            [IO.File]::Copy((Join-Path $ResolvedAppDir $name), (Join-Path $scratch $name), $false)
        }
        $pkgManifestSrc = Join-Path $ResolvedAppDir 'app-files.json'
        if ([IO.File]::Exists($pkgManifestSrc)) {
            [IO.File]::Copy($pkgManifestSrc, (Join-Path $scratch 'app-files.json'), $true)
        }
        $v2AppSrc = Join-Path $ResolvedAppDir ("app\" + $appVersion)
        $hasV2App = [IO.Directory]::Exists($v2AppSrc) -and [IO.File]::Exists((Join-Path $v2AppSrc 'PDFMathTranslate.App.exe'))
        if ($hasV2App) {
            $v2AppDest = Join-Path $scratch ("app\" + $appVersion)
            [void][IO.Directory]::CreateDirectory($v2AppDest)
            Copy-Item -Path (Join-Path $v2AppSrc '*') -Destination $v2AppDest -Recurse -Force
        }
        $receipt = [ordered]@{
            product = 'PDFMathTranslate-Desktop'
            format = if ($hasV2App) { 3 } else { 2 }
            appVersion = $appVersion
            activeTag = $tag
            release = $stableReleaseName
        }
        if ($hasV2App) {
            $receipt['activeAppDir'] = "app/$appVersion"
            $receipt['previousAppDir'] = ''
            $receipt['runtimeVersion'] = '10.0.15'
        }
        [IO.File]::WriteAllText((Join-Path $scratch $marker), ($receipt | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        Move-DirectoryWithRetry $scratch $Root
    } finally {
        if ([IO.Directory]::Exists($scratch)) {
            $actual = (Get-Item -LiteralPath $scratch -Force).FullName
            if ([IO.Path]::GetDirectoryName($actual) -eq $parent -and [IO.Path]::GetFileName($actual) -match '^pmt-setup-[a-f0-9]{32}$') {
                Remove-Item -LiteralPath $actual -Recurse -Force
            }
        }
    }
}

function Confirm-OrUpgradeExisting([string]$Root, [string]$ResolvedAppDir) {
    $receiptFile = Join-Path $Root $marker
    if (-not [IO.File]::Exists($receiptFile)) {
        throw "설치 경로를 다른 파일이 사용 중입니다. -InstallRoot로 새 폴더를 지정해 주세요. $Root"
    }
    $receipt = [IO.File]::ReadAllText($receiptFile) | ConvertFrom-Json
    if ($receipt.product -ne 'PDFMathTranslate-Desktop' -or ($receipt.format -ne 1 -and $receipt.format -ne 2 -and $receipt.format -ne 3)) {
        throw '다른 설치 기록이 있습니다. -InstallRoot로 새 폴더를 지정해 주세요.'
    }

    $isLegacyV1 = ($receipt.format -eq 1)
    $needsAppUpdate = $isLegacyV1 -or ($receipt.appVersion -ne $appVersion)
    if (-not $needsAppUpdate) {
        foreach ($name in $appFiles) {
            $existing = Join-Path $Root $name
            if (-not [IO.File]::Exists($existing) -or
                (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ne
                (Get-FileHash -LiteralPath (Join-Path $ResolvedAppDir $name) -Algorithm SHA256).Hash) {
                $needsAppUpdate = $true
                break
            }
        }
    }

    if (-not $needsAppUpdate) {
        Write-Host "기존 설치 확인 (최신 상태 v$appVersion): $Root"
        return
    }

    if (-not $Upgrade) {
        if ($NonInteractive) {
            throw "기존 설치(format $($receipt.format))를 v$appVersion 으로 업그레이드하려면 -Upgrade 스위치를 지정하거나 -InstallRoot로 별도 폴더를 지정해 주세요."
        }
        Write-Host "기존 PDFMathTranslate Desktop 설치가 감지되었습니다: $Root"
        $ans = Read-Host "기존 번역 엔진·결과물·설정을 보존하면서 v$appVersion 으로 업그레이드하시겠습니까? [Y/N] (기본: Y)"
        if (-not [string]::IsNullOrWhiteSpace($ans) -and $ans.Trim().ToUpperInvariant() -ne 'Y') {
            throw '업그레이드를 취소했습니다.'
        }
    }

    # Ensure launcher from this install root is not currently running
    $targetExe = Join-Path $Root $launcher
    $running = Get-Process -Name 'PDFMathTranslate-Desktop' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $targetExe }
    if ($running) {
        throw 'PDFMathTranslate Desktop이 실행 중입니다. 앱을 완전히 종료한 뒤 다시 업그레이드해 주세요.'
    }

    $runtimeDir = Join-Path $Root 'runtime'
    $activeFile = Join-Path $runtimeDir 'active-engine.json'
    $legacyEngine = Join-Path $runtimeDir 'pdf2zh'

    if ($isLegacyV1 -and [IO.Directory]::Exists($legacyEngine) -and -not [IO.File]::Exists($activeFile)) {
        Assert-Engine $legacyEngine
        $detected = Get-DetectedEngineVersions $legacyEngine
        $tag = if ($detected.Tag) { $detected.Tag } else { $stableTag }
        $babel = if ($detected.BabelDoc) { $detected.BabelDoc } else { $stableBabelDoc }
        $safeTag = [Regex]::Replace($tag, '[^a-zA-Z0-9._-]', '_')
        $versionsDir = Join-Path $runtimeDir 'versions'
        $versionParent = Join-Path $versionsDir $safeTag
        [void][IO.Directory]::CreateDirectory($versionParent)
        $migratedEngine = Join-Path $versionParent 'pdf2zh'
        if (-not [IO.Directory]::Exists($migratedEngine)) {
            Move-DirectoryWithRetry $legacyEngine $migratedEngine
        }
        Write-ActiveEngineFile -RuntimeDir $runtimeDir -Tag $tag -BabelDoc $babel -RelExePath "runtime\versions\$safeTag\pdf2zh\pdf2zh.exe" -PrevTag '' -PrevExePath ''
        Write-Host "v1.0.0 엔진을 버전 관리 구조로 안전 마이그레이션했습니다: $tag (기존 결과물 및 설정 보존)"
    } elseif ([IO.File]::Exists($activeFile)) {
        $activeObj = [IO.File]::ReadAllText($activeFile) | ConvertFrom-Json
        $tag = [string]$activeObj.activeTag
    } else {
        throw '기존 설치에서 유효한 번역 엔진을 찾을 수 없습니다.'
    }

    foreach ($name in $appFiles) {
        Copy-Item -LiteralPath (Join-Path $ResolvedAppDir $name) -Destination (Join-Path $Root $name) -Force
    }
    $pkgManifestSrc = Join-Path $ResolvedAppDir 'app-files.json'
    if ([IO.File]::Exists($pkgManifestSrc)) {
        Copy-Item -LiteralPath $pkgManifestSrc -Destination (Join-Path $Root 'app-files.json') -Force
    }
    $v2AppSrc = Join-Path $ResolvedAppDir ("app\" + $appVersion)
    $hasV2App = [IO.Directory]::Exists($v2AppSrc) -and [IO.File]::Exists((Join-Path $v2AppSrc 'PDFMathTranslate.App.exe'))
    if ($hasV2App) {
        $v2AppDest = Join-Path $Root ("app\" + $appVersion)
        [void][IO.Directory]::CreateDirectory($v2AppDest)
        Copy-Item -Path (Join-Path $v2AppSrc '*') -Destination $v2AppDest -Recurse -Force
    }

    $newReceipt = [ordered]@{
        product = 'PDFMathTranslate-Desktop'
        format = if ($hasV2App) { 3 } else { 2 }
        appVersion = $appVersion
        previousAppVersion = if ($receipt.appVersion) { [string]$receipt.appVersion } else { '1.0.0' }
        activeTag = $tag
        release = if ($receipt.release) { [string]$receipt.release } else { $stableReleaseName }
    }
    if ($hasV2App) {
        $newReceipt['activeAppDir'] = "app/$appVersion"
        $newReceipt['previousAppDir'] = if ($receipt.activeAppDir) { [string]$receipt.activeAppDir } else { '' }
        $newReceipt['runtimeVersion'] = '10.0.15'
    }
    [IO.File]::WriteAllText($receiptFile, ($newReceipt | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Write-Host "v$appVersion 업그레이드 완료: $Root"
}

function New-AppShortcut($Shell, [string]$Directory, [string]$Root) {
    [void][IO.Directory]::CreateDirectory($Directory)
    $target = Join-Path $Root $launcher
    for ($i = 1; $i -le 999; $i++) {
        $name = if ($i -eq 1) { 'PDFMathTranslate Desktop.lnk' } else { "PDFMathTranslate Desktop ($i).lnk" }
        $path = Join-Path $Directory $name
        if (Test-Path -LiteralPath $path) {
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
    Import-Manifest $resolvedAppDir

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
        Confirm-OrUpgradeExisting $rootPath $resolvedAppDir
    } else {
        $downloadTempDir = Join-Path ([IO.Path]::GetTempPath()) ('pmt-download-' + [Guid]::NewGuid().ToString('N'))
        $selected = Select-OrDownloadSource -DownloadTempDir $downloadTempDir
        Publish-Install $rootPath $selected $resolvedAppDir
    }

    $installedV2App = Join-Path $rootPath ("app\" + $appVersion + "\PDFMathTranslate.App.exe")
    $shouldProvisionRuntime = [IO.File]::Exists($installedV2App) -and (-not $SkipRuntimeProvision) -and ($ProvisionRuntime -or $AutoDownload -or (-not [string]::IsNullOrWhiteSpace($LocalRuntimeDir)) -or (-not $NonInteractive))
    if ($shouldProvisionRuntime) {
        $updPath = Join-Path $rootPath $updater
        if ([IO.File]::Exists($updPath)) {
            Write-Host '앱 전용 .NET 10 런타임 확인 및 구성 중...'
            $rtArgLine = '--provision-runtime --install-root "' + $rootPath.TrimEnd('\') + '"'
            if (-not [string]::IsNullOrWhiteSpace($LocalRuntimeDir)) {
                $rtArgLine += ' --local-runtime-dir "' + $LocalRuntimeDir.TrimEnd('\') + '"'
            }
            $pRt = Start-Process -FilePath $updPath -ArgumentList $rtArgLine -Wait -PassThru -WindowStyle Hidden
            if ($pRt.ExitCode -ne 0) {
                throw "앱 전용 .NET 10 런타임 구성에 실패했습니다 (종료 코드 $($pRt.ExitCode))."
            }
        }
    }

    $shell = New-Object -ComObject WScript.Shell
    $desktopShortcut = New-AppShortcut $shell $desktopPath $rootPath
    $menuShortcut = New-AppShortcut $shell $menuPath $rootPath
    if (-not $SkipRegistry) {
        try {
            $regFull = "HKCU:\$RegistrySubKey"
            [void](New-Item -Path $regFull -Force)
            $exePath = Join-Path $rootPath $launcher
            $updPath = Join-Path $rootPath $updater
            Set-ItemProperty -Path $regFull -Name 'DisplayName' -Value 'PDFMathTranslate Desktop (Unofficial)'
            Set-ItemProperty -Path $regFull -Name 'DisplayVersion' -Value $appVersion
            Set-ItemProperty -Path $regFull -Name 'Publisher' -Value 'PDFMathTranslate Desktop Contributors (Unofficial)'
            Set-ItemProperty -Path $regFull -Name 'InstallLocation' -Value $rootPath
            Set-ItemProperty -Path $regFull -Name 'DisplayIcon' -Value "$exePath,0"
            Set-ItemProperty -Path $regFull -Name 'InstallDate' -Value (Get-Date -Format 'yyyyMMdd')
            Set-ItemProperty -Path $regFull -Name 'UninstallString' -Value "`"$updPath`" --uninstall --install-root `"$rootPath`""
            Set-ItemProperty -Path $regFull -Name 'QuietUninstallString' -Value "`"$updPath`" --uninstall --silent --install-root `"$rootPath`""
            Set-ItemProperty -Path $regFull -Name 'ModifyPath' -Value "`"$updPath`" --maintenance --install-root `"$rootPath`""
            Set-ItemProperty -Path $regFull -Name 'URLInfoAbout' -Value 'https://github.com/july0718/PDFMathTranslate-Desktop'
        } catch {
            Write-Warning "Windows 설치된 앱 등록 중 경고: $($_.Exception.Message)"
        }
    }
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
