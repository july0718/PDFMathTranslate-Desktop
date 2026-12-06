$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$ver = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
$setupExe = Join-Path $repoRoot "dist\PDFMathTranslate-Desktop-Setup-v$ver-win64.exe"
$releaseZip = Join-Path $repoRoot "dist\PDFMathTranslate-Desktop-v$ver-win64.zip"
if (-not [IO.File]::Exists($setupExe)) { throw "Setup EXE not found: $setupExe. Run scripts/Package.ps1 first." }
if (-not [IO.File]::Exists($releaseZip)) { throw "Release ZIP not found: $releaseZip. Run scripts/Package.ps1 first." }

$suite = Join-Path ([IO.Path]::GetTempPath()) ('pmt-setup-smoke-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$engine = Join-Path $suite 'source\pdf2zh'
$instRoot = Join-Path $suite 'installed'
$desk = Join-Path $suite 'Desktop'
$menu = Join-Path $suite 'Programs'
$testRegKey = "Software\PDFMathTranslate-Desktop-SetupTest-" + [Guid]::NewGuid().ToString('N').Substring(0, 8)

try {
    foreach ($d in @($engine, "$engine\runtime", "$engine\site-packages\pdf2zh_next-2.10.2.dist-info", "$engine\site-packages\babeldoc-0.7.1.dist-info", "$engine\pdf2zh_files", $desk, $menu)) {
        [void][IO.Directory]::CreateDirectory($d)
    }
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'offline_assets_test.zip', 'runtime\python313.dll', 'pdf2zh_files\sample.dual.pdf')) {
        [IO.File]::WriteAllText((Join-Path $engine $name), 'fixture')
    }
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA'), "Name: pdf2zh-next`nVersion: 2.10.2`n")
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\babeldoc-0.7.1.dist-info\METADATA'), "Name: BabelDOC`nVersion: 0.7.1`n")

    # 1. Setup.exe --silent new install
    $p = Start-Process -FilePath $setupExe -ArgumentList @('--silent', '--install-root', "`"$instRoot`"", '--source-path', "`"$engine`"", '--desktop-dir', "`"$desk`"", '--startmenu-dir', "`"$menu`"", '--reg-subkey', "`"$testRegKey`"") -Wait -PassThru -NoNewWindow
    if ($p.ExitCode -ne 0) { throw "Setup.exe silent install failed ($($p.ExitCode))" }
    if ((Get-Item (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')).VersionInfo.FileVersion -ne "$ver.0") { throw 'Installed Desktop.exe version mismatch' }
    if ((Get-Item (Join-Path $instRoot 'PDFMathTranslate-Updater.exe')).VersionInfo.FileVersion -ne "$ver.0") { throw 'Installed Updater.exe version mismatch' }
    $regVer = (Get-ItemProperty -LiteralPath "HKCU:\$testRegKey" -Name 'DisplayVersion').DisplayVersion
    if ($regVer -ne $ver) { throw "HKCU DisplayVersion mismatch: $regVer != $ver" }
    Write-Output "PASS: Setup.exe silent install + HKCU registration verified (v$ver)"

    # 2. Setup.exe --silent --repair after deleting Desktop.exe
    Remove-Item -LiteralPath (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe') -Force
    $p2 = Start-Process -FilePath $setupExe -ArgumentList @('--silent', '--repair', '--install-root', "`"$instRoot`"", '--desktop-dir', "`"$desk`"", '--startmenu-dir', "`"$menu`"", '--reg-subkey', "`"$testRegKey`"") -Wait -PassThru -NoNewWindow
    if ($p2.ExitCode -ne 0 -or -not (Test-Path (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe'))) { throw 'Setup.exe silent repair failed' }
    Write-Output 'PASS: Setup.exe silent repair restored missing Desktop.exe'

    # 3. Setup.exe --silent --uninstall (AppOnly default: preserves engine & PDFs, removes app & registry)
    $p3 = Start-Process -FilePath $setupExe -ArgumentList @('--silent', '--uninstall', '--install-root', "`"$instRoot`"", '--desktop-dir', "`"$desk`"", '--startmenu-dir', "`"$menu`"", '--reg-subkey', "`"$testRegKey`"") -Wait -PassThru -NoNewWindow
    if ($p3.ExitCode -ne 0) { throw "Setup.exe silent uninstall failed ($($p3.ExitCode))" }
    if (Test-Path (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe')) { throw 'Desktop.exe still present after uninstall' }
    if (Test-Path "HKCU:\$testRegKey") { throw 'HKCU registry key still present after uninstall' }
    if (-not (Test-Path (Join-Path $instRoot 'runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\sample.dual.pdf'))) { throw 'User PDF lost during AppOnly uninstall' }
    Write-Output 'PASS: Setup.exe silent uninstall removed app & registry while preserving engine & user PDFs'

    # 4. Verify v1.2.0 self-update compatibility with the actual built v1.3.0 release ZIP
    $zipName = [IO.Path]::GetFileName($releaseZip)
    if ($zipName -notmatch '^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$') { throw "v1.2.0 asset regex rejected $zipName" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($releaseZip)
    try {
        foreach ($req in @('PDFMathTranslate-Desktop.exe','PDFMathTranslate-Updater.exe','engine-manifest.json','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','WebView2-LICENSE.txt','LICENSE')) {
            if ($null -eq $z.GetEntry($req)) { throw "v1.2.0 required entry missing from v$ver ZIP: $req" }
        }
    } finally { $z.Dispose() }
    Write-Output "PASS: v1.2.0 AppUpdateManager compatibility contract verified for $zipName"
} finally {
    if (Test-Path "HKCU:\$testRegKey") { Remove-Item -LiteralPath "HKCU:\$testRegKey" -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $suite) { Remove-Item -LiteralPath $suite -Recurse -Force -ErrorAction SilentlyContinue }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Test-Setup.ps1'
exit 0
