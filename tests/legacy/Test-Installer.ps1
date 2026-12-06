$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$expectedVer = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
$installerSrc = Join-Path $repoRoot 'installer\Install.ps1'
$manifestSrc = Join-Path $repoRoot 'engine-manifest.json'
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
    Copy-Item -LiteralPath $manifestSrc -Destination $package
    foreach ($name in @('PDFMathTranslate-Desktop.exe', 'PDFMathTranslate-Updater.exe', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'WebView2-LICENSE.txt')) {
        [IO.File]::WriteAllText((Join-Path $package $name), 'launcher-bundle-v1.3.0')
    }
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'offline_assets_test.zip', 'runtime\python313.dll', 'pdf2zh_files\previous.pdf')) {
        [IO.File]::WriteAllText((Join-Path $engine $name), 'release-fixture')
    }
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA'), "Name: pdf2zh-next`nVersion: 2.10.2`n")
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\babeldoc-0.7.1.dist-info\METADATA'), "Name: BabelDOC`nVersion: 0.7.1`n")

    $shell = New-Object -ComObject WScript.Shell
    $unrelatedPath = Join-Path $desk 'PDFMathTranslate Desktop.lnk'
    $unrelated = $shell.CreateShortcut($unrelatedPath)
    $unrelated.TargetPath = $winPs
    $unrelated.Save()
    $before = (Get-FileHash -LiteralPath $unrelatedPath).Hash

    function Invoke-Setup([string]$Root, [string[]]$ExtraArgs, [bool]$ExpectSuccess) {
        $allArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $package 'Install.ps1'), '-NonInteractive', '-SkipRegistry', '-InstallRoot', $Root, '-DesktopDirectory', $desk, '-StartMenuDirectory', $menu) + $ExtraArgs
        & $winPs @allArgs
        if (($LASTEXITCODE -eq 0) -ne $ExpectSuccess) {
            throw "Unexpected installer exit: $LASTEXITCODE (expected success=$ExpectSuccess) for args: $($ExtraArgs -join ' ')"
        }
    }

    # 1. Existing unpacked folder install -> versioned runtime + shortcut collision protection
    Invoke-Setup $staged @('-SourcePath', $engine) $true
    $linkPath = Join-Path $desk 'PDFMathTranslate Desktop (2).lnk'
    $installedExe = Join-Path $staged 'PDFMathTranslate-Desktop.exe'
    if ($before -ne (Get-FileHash -LiteralPath $unrelatedPath).Hash) { throw 'Unrelated shortcut was changed' }
    if (($shell.CreateShortcut($linkPath)).TargetPath -ne $installedExe) { throw 'Bad desktop link target' }
    if (($shell.CreateShortcut((Join-Path $menu 'PDFMathTranslate Desktop.lnk'))).TargetPath -ne $installedExe) { throw 'Bad start menu link target' }
    if (-not [IO.File]::Exists((Join-Path $staged 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\previous.pdf'))) { throw 'Prior output not preserved in versioned layout' }
    if (-not [IO.File]::Exists((Join-Path $staged 'runtime\active-engine.json'))) { throw 'active-engine.json not created' }

    # 2. Idempotent second install + existing local output preservation
    $ownedLinkHash = (Get-FileHash -LiteralPath $linkPath).Hash
    [IO.File]::WriteAllText((Join-Path $staged 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\previous.pdf'), 'user-updated')
    Invoke-Setup $staged @('-SourcePath', 'unavailable-after-install') $true
    if ((Get-ChildItem -LiteralPath $desk -Filter '*.lnk').Count -ne 2 -or $ownedLinkHash -ne (Get-FileHash -LiteralPath $linkPath).Hash) { throw 'Idempotence failed' }
    if ([IO.File]::ReadAllText((Join-Path $staged 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\previous.pdf')) -ne 'user-updated') { throw 'Existing local output changed' }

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

    # 7. Existing v1.0.0 installation migration (-Upgrade) preserving user files, logs, WebView2
    $v1Root = Join-Path $suite 'legacy-v1'
    foreach ($d in @("$v1Root\runtime\pdf2zh", "$v1Root\logs", "$v1Root\WebView2")) { [void][IO.Directory]::CreateDirectory($d) }
    Copy-Item -Path "$engine\*" -Destination "$v1Root\runtime\pdf2zh" -Recurse
    [IO.File]::WriteAllText((Join-Path $v1Root 'runtime\pdf2zh\pdf2zh_files\my-book.dual.pdf'), 'keep-me')
    [IO.File]::WriteAllText((Join-Path $v1Root 'logs\old.log'), 'keep-log')
    [IO.File]::WriteAllText((Join-Path $v1Root 'PDFMathTranslate-Desktop.exe'), 'old-v1.0.0-exe')
    [IO.File]::WriteAllText((Join-Path $v1Root 'desktop-install.json'), '{"product":"PDFMathTranslate-Desktop","format":1,"release":"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64"}')

    # Without -Upgrade in NonInteractive mode, refuses to overwrite silently
    Invoke-Setup $v1Root @() $false
    # With -Upgrade, safely migrates v1.0.0 to v1.3.0 layout
    Invoke-Setup $v1Root @('-Upgrade') $true
    if ([IO.File]::ReadAllText((Join-Path $v1Root 'PDFMathTranslate-Desktop.exe')) -ne 'launcher-bundle-v1.3.0') { throw 'v1.0.0 exe not upgraded' }
    if (-not [IO.File]::Exists((Join-Path $v1Root 'PDFMathTranslate-Updater.exe'))) { throw 'v1.0.0 upgrade missing Updater.exe' }
    if ([IO.File]::ReadAllText((Join-Path $v1Root 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\my-book.dual.pdf')) -ne 'keep-me') { throw 'v1.0.0 user output lost during migration' }
    if ([IO.File]::ReadAllText((Join-Path $v1Root 'logs\old.log')) -ne 'keep-log') { throw 'v1.0.0 logs lost during migration' }
    $migratedReceipt = [IO.File]::ReadAllText((Join-Path $v1Root 'desktop-install.json')) | ConvertFrom-Json
    if ($migratedReceipt.format -ne 2 -or $migratedReceipt.appVersion -ne $expectedVer) { throw "v1.0.0 receipt not upgraded to v$expectedVer" }

    # 7b. Existing v1.1.0 installation upgrade to v1.3.0 (-Upgrade) preserving versioned engine and user files
    $v11Root = Join-Path $suite 'legacy-v11'
    foreach ($d in @("$v11Root\runtime\versions\v2.10.2\pdf2zh", "$v11Root\logs", "$v11Root\WebView2")) { [void][IO.Directory]::CreateDirectory($d) }
    Copy-Item -Path "$engine\*" -Destination "$v11Root\runtime\versions\v2.10.2\pdf2zh" -Recurse
    [IO.File]::WriteAllText((Join-Path $v11Root 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\v11-doc.dual.pdf'), 'keep-v11')
    [IO.File]::WriteAllText((Join-Path $v11Root 'runtime\active-engine.json'), '{"format":1,"activeTag":"v2.10.2","babelDocVersion":"v0.7.1","activeExePath":"runtime\\versions\\v2.10.2\\pdf2zh\\pdf2zh.exe"}')
    [IO.File]::WriteAllText((Join-Path $v11Root 'PDFMathTranslate-Desktop.exe'), 'old-v1.1.0-exe')
    [IO.File]::WriteAllText((Join-Path $v11Root 'desktop-install.json'), '{"product":"PDFMathTranslate-Desktop","format":2,"appVersion":"1.1.0","activeTag":"v2.10.2","release":"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64"}')

    Invoke-Setup $v11Root @('-Upgrade') $true
    if ([IO.File]::ReadAllText((Join-Path $v11Root 'PDFMathTranslate-Desktop.exe')) -ne 'launcher-bundle-v1.3.0') { throw 'v1.1.0 exe not upgraded' }
    if (-not [IO.File]::Exists((Join-Path $v11Root 'PDFMathTranslate-Updater.exe'))) { throw 'v1.1.0 upgrade missing Updater.exe' }
    if ([IO.File]::ReadAllText((Join-Path $v11Root 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\v11-doc.dual.pdf')) -ne 'keep-v11') { throw 'v1.1.0 user output lost' }
    $v11Receipt = [IO.File]::ReadAllText((Join-Path $v11Root 'desktop-install.json')) | ConvertFrom-Json
    if ($v11Receipt.appVersion -ne $expectedVer -or $v11Receipt.previousAppVersion -ne '1.1.0') { throw 'v1.1.0 receipt not upgraded properly' }

    # 8. Auto-download, Latest/Specific version selection, SHA-256 verification & failure handling via local mock HTTP API
    $port = 39642
    $serverScript = @"
param([string]`$ZipFile, [string]`$ZipHash, [int]`$Port)
`$listener = New-Object Net.HttpListener
`$listener.Prefixes.Add("http://127.0.0.1:`$Port/")
`$listener.Start()
try {
    for (`$i = 0; `$i -lt 20; `$i++) {
        `$ctx = `$listener.GetContext()
        `$path = `$ctx.Request.Url.AbsolutePath
        if (`$path -eq '/release.zip') {
            `$bytes = [IO.File]::ReadAllBytes(`$ZipFile)
            `$ctx.Response.StatusCode = 200
            `$ctx.Response.ContentLength64 = `$bytes.Length
            `$ctx.Response.OutputStream.Write(`$bytes, 0, `$bytes.Length)
        } elseif (`$path -eq '/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases/latest') {
            `$json = '{"tag_name":"v2.10.2","prerelease":false,"draft":false,"assets":[{"name":"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip","browser_download_url":"http://127.0.0.1:' + `$Port + '/release.zip","digest":"sha256:' + `$ZipHash + '"}]}'
            `$bytes = [Text.Encoding]::UTF8.GetBytes(`$json)
            `$ctx.Response.ContentType = 'application/json'
            `$ctx.Response.OutputStream.Write(`$bytes, 0, `$bytes.Length)
        } elseif (`$path -eq '/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases/tags/v2.9.0') {
            `$json = '{"tag_name":"v2.9.0","prerelease":false,"draft":false,"assets":[{"name":"pdf2zh-v2.9.0-BabelDOC-v0.6.4-with-assets-win64.zip","browser_download_url":"http://127.0.0.1:' + `$Port + '/release.zip","digest":"sha256:' + `$ZipHash + '"}]}'
            `$bytes = [Text.Encoding]::UTF8.GetBytes(`$json)
            `$ctx.Response.ContentType = 'application/json'
            `$ctx.Response.OutputStream.Write(`$bytes, 0, `$bytes.Length)
        } elseif (`$path -eq '/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases/tags/v2.8.0') {
            `$json = '{"tag_name":"v2.8.0","prerelease":false,"draft":false,"assets":[{"name":"pdf2zh-v2.8.0-BabelDOC-v0.5.0-with-assets-win64.zip","browser_download_url":"http://127.0.0.1:' + `$Port + '/release.zip"}]}'
            `$bytes = [Text.Encoding]::UTF8.GetBytes(`$json)
            `$ctx.Response.ContentType = 'application/json'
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
    $httpProc = Start-Process -FilePath $winPs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $serverFile, $zip, $zipHash, $port) -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 600

    try {
        # 8a. Stable auto-download success
        $dlRoot = Join-Path $suite 'autodownload-ok'
        Invoke-Setup $dlRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/release.zip", '-ExpectedSha256', $zipHash) $true
        if (-not [IO.File]::Exists((Join-Path $dlRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh.exe'))) { throw 'Auto-download did not install versioned engine' }

        # 8b. Latest channel install via mock GitHub API
        $latestRoot = Join-Path $suite 'latest-ok'
        Invoke-Setup $latestRoot @('-EngineChannel', 'Latest', '-ApiBaseUrl', "http://127.0.0.1:$port") $true
        if (-not [IO.File]::Exists((Join-Path $latestRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh.exe'))) { throw 'Latest channel install failed' }

        # 8c. Specific version install via mock GitHub API
        $specRoot = Join-Path $suite 'specific-ok'
        Invoke-Setup $specRoot @('-EngineVersion', 'v2.9.0', '-ApiBaseUrl', "http://127.0.0.1:$port") $true
        if (-not [IO.File]::Exists((Join-Path $specRoot 'runtime\versions\v2.9.0\pdf2zh\pdf2zh.exe'))) { throw 'Specific version install failed' }

        # 8d. Refuse auto-install when SHA-256 digest is missing on release asset
        $noShaRoot = Join-Path $suite 'nosha-fail'
        Invoke-Setup $noShaRoot @('-EngineVersion', 'v2.8.0', '-ApiBaseUrl', "http://127.0.0.1:$port") $false
        if (Test-Path -LiteralPath $noShaRoot) { throw 'Asset without SHA-256 was installed' }

        # 8e. SHA-256 mismatch rejection
        $badHashRoot = Join-Path $suite 'autodownload-badhash'
        Invoke-Setup $badHashRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/release.zip", '-ExpectedSha256', ('0' * 64)) $false
        if (Test-Path -LiteralPath $badHashRoot) { throw 'Hash-mismatched download was published' }

        # 8f. HTTP 404 failure handling
        $failNetRoot = Join-Path $suite 'autodownload-failnet'
        Invoke-Setup $failNetRoot @('-AutoDownload', '-DownloadUrl', "http://127.0.0.1:$port/missing.zip", '-ExpectedSha256', $zipHash) $false
        if (Test-Path -LiteralPath $failNetRoot) { throw 'Failed download was published' }
    } finally {
        try { Invoke-WebRequest -Uri "http://127.0.0.1:$port/stop" -UseBasicParsing -TimeoutSec 2 | Out-Null } catch {}
        if ($httpProc -and -not $httpProc.HasExited) { $httpProc.Kill() }
    }

    Write-Output 'PASS: All Installer v1.1.0 tests passed (versioned install, shortcuts, collision, idempotence, existing folder protection, incomplete engine rejection, ZIP install, path-traversal rejection, v1.0.0 migration, Latest/Specific version selection, missing SHA-256 refusal, SHA-256 mismatch rejection, HTTP failure handling).'
} finally {
    if (Test-Path -LiteralPath $suite) {
        Remove-Item -LiteralPath $suite -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Test-Installer.ps1'
exit 0
