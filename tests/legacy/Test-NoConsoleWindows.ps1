$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'HkcuGuard.ps1')
$hkcuBefore = Get-HkcuUninstallSnapshot
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$ver = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
$setupExe = Join-Path $repoRoot "dist\PDFMathTranslate-Desktop-Setup-v$ver-win64.exe"
if (-not [IO.File]::Exists($setupExe)) { throw "Setup EXE not found: $setupExe" }

$winPs = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$helperCs = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class ConsolePopupWatcher
{
    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    public static HashSet<IntPtr> SnapshotVisibleConsoles()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;
            var cls = new StringBuilder(128);
            GetClassName(h, cls, cls.Capacity);
            string c = cls.ToString();
            if (c == "ConsoleWindowClass" || c == "PseudoConsoleWindow" || c == "CASCADIA_HOSTING_WINDOW_CLASS")
                set.Add(h);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    public static List<string> RunAndWatch(string fileName, string arguments, int timeoutMs)
    {
        var baseline = SnapshotVisibleConsoles();
        var detected = new List<string>();
        var stop = new ManualResetEventSlim(false);
        var watcher = new Thread(() => {
            while (!stop.IsSet)
            {
                EnumWindows((h, l) => {
                    if (!IsWindowVisible(h) || baseline.Contains(h)) return true;
                    var cls = new StringBuilder(128);
                    GetClassName(h, cls, cls.Capacity);
                    string c = cls.ToString();
                    if (c == "ConsoleWindowClass" || c == "PseudoConsoleWindow" || c == "CASCADIA_HOSTING_WINDOW_CLASS")
                    {
                        uint pid; GetWindowThreadProcessId(h, out pid);
                        var title = new StringBuilder(256); GetWindowText(h, title, title.Capacity);
                        string procName = "";
                        try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
                        string entry = c + " | PID=" + pid + " (" + procName + ") | Title=" + title;
                        lock (detected) { if (!detected.Contains(entry)) detected.Add(entry); }
                    }
                    return true;
                }, IntPtr.Zero);
                Thread.Sleep(30);
            }
        });
        watcher.IsBackground = true;
        watcher.Start();

        try
        {
            using (var p = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false }))
            {
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } throw new TimeoutException("Process timed out: " + fileName); }
                if (p.ExitCode != 0) throw new Exception("Process exited " + p.ExitCode + ": " + fileName);
            }
        }
        finally
        {
            stop.Set();
            watcher.Join(1000);
        }
        return detected;
    }
}
'@

$suite = Join-Path ([IO.Path]::GetTempPath()) ('pmt-noconsole-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$engine = Join-Path $suite 'source\pdf2zh'
$instRoot = Join-Path $suite 'installed'
$desk = Join-Path $suite 'Desktop'
$menu = Join-Path $suite 'Programs'
$testRegKey = "Software\PDFMathTranslate-Desktop-NoConsoleTest-" + [Guid]::NewGuid().ToString('N').Substring(0, 8)

try {
    foreach ($d in @($engine, "$engine\runtime", "$engine\site-packages\pdf2zh_next-2.10.2.dist-info", "$engine\site-packages\babeldoc-0.7.1.dist-info", "$engine\pdf2zh_files", $desk, $menu)) {
        [void][IO.Directory]::CreateDirectory($d)
    }
    foreach ($name in @('pdf2zh.exe', '_pystand_static.int', 'offline_assets_test.zip', 'runtime\python313.dll')) {
        [IO.File]::WriteAllText((Join-Path $engine $name), 'fixture')
    }
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\pdf2zh_next-2.10.2.dist-info\METADATA'), "Version: 2.10.2`n")
    [IO.File]::WriteAllText((Join-Path $engine 'site-packages\babeldoc-0.7.1.dist-info\METADATA'), "Version: 0.7.1`n")

    Add-Type -TypeDefinition $helperCs

    $popups1 = [ConsolePopupWatcher]::RunAndWatch($setupExe, "--silent --install-root `"$instRoot`" --source-path `"$engine`" --desktop-dir `"$desk`" --startmenu-dir `"$menu`" --reg-subkey `"$testRegKey`"", 60000)
    if ($popups1.Count -gt 0) { throw ("Console popup detected during Setup install: " + ($popups1 -join '; ')) }
    Write-Output 'PASS: Zero visible console windows during Setup.exe install (hidden PowerShell + robocopy)'

    Remove-Item -LiteralPath (Join-Path $instRoot 'PDFMathTranslate-Desktop.exe') -Force
    $popups2 = [ConsolePopupWatcher]::RunAndWatch($setupExe, "--silent --repair --install-root `"$instRoot`" --desktop-dir `"$desk`" --startmenu-dir `"$menu`" --reg-subkey `"$testRegKey`"", 30000)
    if ($popups2.Count -gt 0) { throw ("Console popup detected during Setup repair: " + ($popups2 -join '; ')) }
    Write-Output 'PASS: Zero visible console windows during Setup.exe repair'

    $popups3 = [ConsolePopupWatcher]::RunAndWatch($setupExe, "--silent --uninstall --install-root `"$instRoot`" --desktop-dir `"$desk`" --startmenu-dir `"$menu`" --reg-subkey `"$testRegKey`"", 30000)
    if ($popups3.Count -gt 0) { throw ("Console popup detected during Setup uninstall: " + ($popups3 -join '; ')) }
    Write-Output 'PASS: Zero visible console windows during Setup.exe uninstall'

    # Also verify real installed pdf2zh.exe child process spawns 0 visible console windows if present on host
    $realEngine = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PDFMathTranslate-Desktop\runtime\versions\v2.10.2\pdf2zh\pdf2zh.exe'
    if ([IO.File]::Exists($realEngine)) {
        $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        $probeCs = Join-Path $suite 'Probe.cs'
        [IO.File]::WriteAllText($probeCs, 'using System; using System.Threading; class P { static int Main(string[] a) { using (var b = new Backend(a[0], a[1], 17867)) { using (var c = new CancellationTokenSource(TimeSpan.FromMinutes(3))) b.EnsureReady(null, c.Token); b.StopOwned(); return 0; } } }')
        $probeExe = Join-Path $suite 'Probe.exe'
        & $compiler /nologo /target:winexe /platform:x64 "/out:$probeExe" /r:System.Web.Extensions.dll $probeCs (Join-Path $repoRoot 'src\Lifecycle\Json\JsonCompat.cs') (Join-Path $repoRoot 'src\Lifecycle\Process\JobObjectProcess.cs') (Join-Path $repoRoot 'src\Lifecycle\Process\Backend.cs')
        $popups4 = [ConsolePopupWatcher]::RunAndWatch($probeExe, "`"$realEngine`" `"$suite`"", 180000)
        if ($popups4.Count -gt 0) { throw ("Console popup detected during real pdf2zh.exe startup/shutdown: " + ($popups4 -join '; ')) }
        Write-Output 'PASS: Zero visible console windows during real pdf2zh.exe startup, Python child processes, and shutdown'
    }
} finally {
    if (Test-Path "HKCU:\$testRegKey") { Remove-Item -LiteralPath "HKCU:\$testRegKey" -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $suite) { Remove-Item -LiteralPath $suite -Recurse -Force -ErrorAction SilentlyContinue }
}
Assert-HkcuUninstallUnchanged -BeforeSnapshot $hkcuBefore -ScriptName 'Test-NoConsoleWindows.ps1'
exit 0
