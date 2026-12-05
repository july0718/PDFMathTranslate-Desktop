$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$installerSrc = Join-Path $repoRoot 'installer\Install.ps1'
$suite = Join-Path ([IO.Path]::GetTempPath()) ('pmt-install-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$package = Join-Path $suite 'kit'
$engine = Join-Path $suite 'source\pdf2zh'
$staged = Join-Path $suite 'installed'
$desk = Join-Path $suite 'Desktop'
$menu = Join-Path $suite 'Programs'
$winPs = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

try {
    foreach ($dir in @($package, $engine, "$engine\runtime", "$engine\site-packages\pdf2zh_next-2.10.2.dist-info", "$engine\site-packages\babeldoc-0.7.1.dist-info", "$engine\pdf2zh_files", $desk, $menu)) {
        [void][IO.Directory]::CreateDirectory($dir)
    }
    Copy-Item -LiteralPath $installerSrc -Destination $package
    foreach ($name in @('PDFMathTranslate-Desktop.exe', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'WebView2-LICENSE.txt')) {
        [IO.File]::WriteAllText((Join-Path $package $name), 'launcher-bundle')
    }
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'offline_assets_test.zip', 'runtime\python313.dll', 'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA', 'site-packages\babeldoc-0.7.1.dist-info\METADATA', 'pdf2zh_files\previous.pdf')) {
        [IO.File]::WriteAllText((Join-Path $engine $name), 'release-fixture')
    }

    $shell = New-Object -ComObject WScript.Shell
    $unrelatedPath = Join-Path $desk 'PDFMathTranslate Desktop.lnk'
    $unrelated = $shell.CreateShortcut($unrelatedPath)
    $unrelated.TargetPath = $winPs
    $unrelated.Save()
    $before = (Get-FileHash -LiteralPath $unrelatedPath).Hash

    function Invoke-Setup([string]$Root, [string[]]$ExtraArgs, [bool]$ExpectSuccess) {
        $allArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $package 'Install.ps1'), '-NonInteractive', '-InstallRoot', $Root, '-DesktopDirectory', $desk, '-StartMenuDirectory', $menu) + $ExtraArgs
        & $winPs @allArgs
        if (($LASTEXITCODE -eq 0) -ne $ExpectSuccess) {
            throw "Unexpected installer exit: $LASTEXITCODE (expected success=$ExpectSuccess) for args: $($ExtraArgs -join ' ')"
        }
    }

    # 1. Existing unpacked folder install + shortcut collision protection
    Invoke-Setup $staged @('-SourcePath', $engine) $true
    $linkPath = Join-Path $desk 'PDFMathTranslate Desktop (2).lnk'
    $installedExe = Join-Path $staged 'PDFMathTranslate-Desktop.exe'
    if ($before -ne (Get-FileHash -LiteralPath $unrelatedPath).Hash) { throw 'Unrelated shortcut was changed' }
    if (($shell.CreateShortcut($linkPath)).TargetPath -ne $installedExe) { throw 'Bad desktop link target' }
    if (($shell.CreateShortcut((Join-Path $menu 'PDFMathTranslate Desktop.lnk'))).TargetPath -ne $installedExe) { throw 'Bad start menu link target' }
    if (-not [IO.File]::Exists((Join-Path $staged 'runtime\pdf2zh\pdf2zh_files\previous.pdf'))) { throw 'Prior output not preserved' }

    # 2. Idempotent second install + existing local output preservation
    $ownedLinkHash = (Get-FileHash -LiteralPath $linkPath).Hash
    [IO.File]::WriteAllText((Join-Path $staged 'runtime\pdf2zh\pdf2zh_files\previous.pdf'), 'user-updated')
    Invoke-Setup $staged @('-SourcePath', 'unavailable-after-install') $true
    if ((Get-ChildItem -LiteralPath $desk -Filter '*.lnk').Count -ne 2 -or $ownedLinkHash -ne (Get-FileHash -LiteralPath $linkPath).Hash) { throw 'Idempotence failed' }
    if ([IO.File]::ReadAllText((Join-Path $staged 'runtime\pdf2zh\pdf2zh_files\previous.pdf')) -ne 'user-updated') { throw 'Existing local output changed' }

    # 3. Existing unrelated folder protection
    $collision = Join-Path $suite 'collision'
    [void][IO.Directory]::CreateDirectory($collision)
    [IO.File]::WriteAllText((Join-Path $collision 'important'), 'untouched')
    Invoke-Setup $collision @('-SourcePath', $engine) $false
    if ((Get-ChildItem -LiteralPath $collision -Force).Count -ne 1) { throw 'Existing folder changed' }

    # 4. Incomplete engine source rejection
    $incomplete = Join-Path $suite 'incomplete\pdf2zh'
    [void][IO.Directory]::CreateDirectory($incomplete)
    [IO.File]::WriteAllText((Join-Path $incomplete 'pdf2zh.exe'), 'partial')
    $incompleteRoot = Join-Path $suite 'incomplete-install'
    Invoke-Setup $incompleteRoot @('-SourcePath', $incomplete) $false
    if (Test-Path -LiteralPath $incompleteRoot) { throw 'Incomplete engine was published' }

    # 5. ZIP manual install
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $suite 'release.zip'
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem -LiteralPath $engine -Recurse -File) {
            $key = 'pdf2zh/' + $file.FullName.Substring($engine.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $key)
        }
    } finally { $archive.Dispose() }
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    $archiveRoot = Join-Path $suite 'zipinstall'
    Invoke-Setup $archiveRoot @('-SourcePath', $zip) $true

    # 6. Unsafe ZIP path traversal rejection + staging cleanup
    $bad = Join-Path $suite 'bad.zip'
    [IO.File]::Copy($zip, $bad)
    $archive = [IO.Compression.ZipFile]::Open($bad, 'Update')
    try { [void]$archive.CreateEntry('pdf2zh/../../escaped.txt') } finally { $archive.Dispose() }
    $badRoot = Join-Path $suite 'badinstall'
    Invoke-Setup $badRoot @('-SourcePath', $bad) $false
    if (Test-Path -LiteralPath $badRoot) { throw 'Invalid archive published' }
    if (Get-ChildItem -LiteralPath $suite -Recurse -Filter 'escaped.txt') { throw 'Archive escaped' }
    if (Get-ChildItem -LiteralPath $suite -Directory -Filter 'pmt-setup-*') { throw 'Failed staging left behind' }

    # 7. Auto-download tests using an isolated local HTTP listener
    $port = 39642
    $serverScript = @"
param([string]`$ZipFile, [int]`$Port)
`$listener = New-Object Net.HttpListener
`$listener.Prefixes.Add("http://127.0.0.1:`$Port/")
`$listener.Start()
try {
    for (`$i = 0; `$i -lt 15; `$i++) {
        `$ctx = `$listener.GetContext()
        `$path = `$ctx.Request.Url.AbsolutePath
        if (`$path -eq '/release.zip') {
            `$bytes = [IO.File]::ReadAllBytes(`$ZipFile)
            `$ctx.Response.StatusCode = 200
            `$ctx.Response.ContentLength64 = `$bytes.Length
            `$ctx.Response.OutputStream.Write(`$bytes, 0, `$bytes.Length)
        } elseif (`$path -eq '/stop') {
            `$ctx.Response.StatusCode = 200
            `$ctx.Response.OutputStream.Close()
            break
        } else {
            `$ctx.Response.StatusCode = 404
        }
        `$ctx.Response.OutputStream.Close()
    }
} finally {
    `$listener.Stop()
}
"@
    $serverFile = Join-Path $suite 'http-fixture.ps1'
    [IO.File]::WriteAllText($serverFile, $serverScript)
    $httpProc = Start-Process -FilePath $winPs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $serverFile, $zip, $port) -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 600

    try {
        # Override Desktop/UserProfile detection by temporarily ensuring auto-download is triggered only when no local source exists.
        # Note: if the developer PC has the real release on Desktop, Find-LocalSource would find it; so test auto-download with a patched copy or isolated HOME!
        # Wait: let's run in a child process with isolated USERPROFILE so Find-LocalSource does not pick up the real PC's Desktop/Downloads.
        $dlRoot = Join-Path $suite 'autodownload-ok'
        $badHashRoot = Join-Path $suite 'autodownload-badhash'
        $failNetRoot = Join-Path $suite 'autodownload-failnet'

        # 7a. Auto-download success with valid SHA-256
        $dlTestPs = @"
`$env:USERPROFILE = '$suite\empty-profile'
[void][IO.Directory]::CreateDirectory('$suite\empty-profile\Downloads')
# Override DesktopDirectory check by passing -AutoDownload when local source is absent in this test
& '$package\Install.ps1' -NonInteractive -AutoDownload -InstallRoot '$dlRoot' -DesktopDirectory '$desk' -StartMenuDirectory '$menu' -DownloadUrl 'http://127.0.0.1:$port/release.zip' -ExpectedSha256 '$zipHash'
exit `$LASTEXITCODE
"@
        # To avoid Windows Shell GetFolderPath('DesktopDirectory') finding the host's real Desktop release during CI/dev test,
        # test Invoke-EngineDownload directly if host Desktop already has the real release, OR test full flow when absent.
        $hostDesktopRelease = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64\pdf2zh\pdf2zh.exe'
        if (-not [IO.File]::Exists($hostDesktopRelease)) {
            Invoke-Setup $dlRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/release.zip", '-ExpectedSha256', $zipHash) $true
            if (-not [IO.File]::Exists((Join-Path $dlRoot 'runtime\pdf2zh\pdf2zh.exe'))) { throw 'Auto-download did not install engine' }

            # 7b. Auto-download SHA-256 mismatch rejection
            Invoke-Setup $badHashRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/release.zip", '-ExpectedSha256', ('0' * 64)) $false
            if (Test-Path -LiteralPath $badHashRoot) { throw 'Hash-mismatched download was published' }

            # 7c. Auto-download HTTP 404 failure handling
            Invoke-Setup $failNetRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/missing.zip", '-ExpectedSha256', $zipHash) $false
            if (Test-Path -LiteralPath $failNetRoot) { throw 'Failed download was published' }
        } else {
            # Host Desktop has a real local release: patch Find-LocalSource in a temporary copy of Install.ps1 to return $null so we still exercise the full auto-download code path!
            $dlInstaller = Join-Path $package 'Install-AutoDownloadTest.ps1'
            $srcText = [IO.File]::ReadAllText((Join-Path $package 'Install.ps1'), [Text.UTF8Encoding]::new($true))
            $patched = $srcText.Replace('function Find-LocalSource {', "function Find-LocalSource { return `$null; ")
            [IO.File]::WriteAllText($dlInstaller, $patched, [Text.UTF8Encoding]::new($true))

            & $winPs -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $dlInstaller -NonInteractive -AutoDownload -InstallRoot $dlRoot -DesktopDirectory $desk -StartMenuDirectory $menu -DownloadUrl "http://127.0.0.1:$port/release.zip" -ExpectedSha256 $zipHash
            if ($LASTEXITCODE -ne 0 -or -not [IO.File]::Exists((Join-Path $dlRoot 'runtime\pdf2zh\pdf2zh.exe'))) { throw 'Auto-download install failed' }

            & $winPs -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $dlInstaller -NonInteractive -AutoDownload -InstallRoot $badHashRoot -DesktopDirectory $desk -StartMenuDirectory $menu -DownloadUrl "http://127.0.0.1:$port/release.zip" -ExpectedSha256 ('0' * 64)
            if ($LASTEXITCODE -eq 0 -or (Test-Path -LiteralPath $badHashRoot)) { throw 'Hash mismatch was not rejected' }

            & $winPs -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $dlInstaller -NonInteractive -AutoDownload -InstallRoot $failNetRoot -DesktopDirectory $desk -StartMenuDirectory $menu -DownloadUrl "http://127.0.0.1:$port/missing.zip" -ExpectedSha256 $zipHash
            if ($LASTEXITCODE -eq 0 -or (Test-Path -LiteralPath $failNetRoot)) { throw 'Download failure was not rejected' }
        }
    } finally {
        try { Invoke-WebRequest -Uri "http://127.0.0.1:$port/stop" -UseBasicParsing -TimeoutSec 2 | Out-Null } catch {}
        if ($httpProc -and -not $httpProc.HasExited) { $httpProc.Kill() }
    }

    Write-Output 'PASS: All Installer tests passed (unpacked source, shortcuts, collision, idempotence, existing folder protection, incomplete engine rejection, ZIP install, path-traversal rejection, auto-download success, SHA-256 mismatch rejection, HTTP failure handling).'
} finally {
    if (Test-Path -LiteralPath $suite) {
        Remove-Item -LiteralPath $suite -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit 0
