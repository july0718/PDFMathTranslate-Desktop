using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
#if !NET
using System.Web.Script.Serialization;
#endif
using Microsoft.Win32;

public enum DiagSeverity { Ok, Warning, Error }

public sealed class DiagItem
{
    public string Name { get; set; }
    public DiagSeverity Severity { get; set; }
    public string Detail { get; set; }
    public string Remediation { get; set; }

    public string SeverityLabel
    {
        get
        {
            switch (Severity)
            {
                case DiagSeverity.Ok: return "정상";
                case DiagSeverity.Warning: return "주의";
                default: return "오류";
            }
        }
    }
}

public sealed class StorageBreakdown
{
    public long CurrentAppBytes { get; set; }
    public long AppRuntimeBytes { get; set; }
    public long ActiveEngineBytes { get; set; }
    public long InactiveEnginesBytes { get; set; }
    public int InactiveEnginesCount { get; set; }
    public long AppBackupsBytes { get; set; }
    public int AppBackupsCount { get; set; }
    public long DownloadCacheBytes { get; set; }
    public long TempStagingBytes { get; set; }
    public long LogsBytes { get; set; }
    public long WebView2Bytes { get; set; }
    public long UserDataBytes { get; set; }
    public long TranslatedPdfsBytes { get; set; }
    public long TotalBytes
    {
        get
        {
            return CurrentAppBytes + AppRuntimeBytes + ActiveEngineBytes + InactiveEnginesBytes +
                   AppBackupsBytes + DownloadCacheBytes + TempStagingBytes +
                   LogsBytes + WebView2Bytes + UserDataBytes + TranslatedPdfsBytes;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024L * 1024L) return string.Format("{0:N1} KB", bytes / 1024.0);
        if (bytes < 1024L * 1024L * 1024L) return string.Format("{0:N1} MB", bytes / (1024.0 * 1024.0));
        return string.Format("{0:N2} GB", bytes / (1024.0 * 1024.0 * 1024.0));
    }
}

public enum UninstallMode { AppOnly, AppAndEngine, CustomFull }

public sealed class UninstallOptions
{
    public UninstallMode Mode { get; set; }
    public bool RemoveEngine { get; set; }
    public bool RemoveBackups { get; set; }
    public bool RemoveCache { get; set; }
    public bool RemoveLogs { get; set; }
    public bool RemoveWebView2 { get; set; }
    public bool RemoveUserData { get; set; }
    public bool RemoveUserConfig { get; set; }
    public bool RemoveTranslatedPdfs { get; set; }
    public string DesktopDirectory { get; set; }
    public string StartMenuDirectory { get; set; }
    public string RegistrySubKey { get; set; }
    public bool SkipRegistry { get; set; }
    public string PreservedOutputsDir { get; set; }
}

public sealed class UninstallResult
{
    public bool Success { get; set; }
    public string PreservedOutputsPath { get; set; }
    public List<string> RemovedItems { get; set; }
    public List<string> RemainingItems { get; set; }
    public string Message { get; set; }
}

public static class InstallRegistry
{
    public const string DefaultUninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop";
    public const string PublisherName = "PDFMathTranslate Desktop Contributors (Unofficial)";
    public const string ProjectUrl = "https://github.com/july0718/PDFMathTranslate-Desktop";

    public static void Register(string installRoot, string appVersion, string subKeyOverride)
    {
        string subKey = string.IsNullOrWhiteSpace(subKeyOverride) ? DefaultUninstallSubKey : subKeyOverride;
        string root = Path.GetFullPath(installRoot).TrimEnd('\\');
        string desktopExe = Path.Combine(root, "PDFMathTranslate-Desktop.exe");
        string updaterExe = Path.Combine(root, "PDFMathTranslate-Updater.exe");
        string ver = UpdateCoordinator.NormalizeVersion(appVersion);
        long sizeKb = Math.Max(1, StorageManager.CalculateDirectorySizeSafe(root) / 1024L);

        using (var key = Registry.CurrentUser.CreateSubKey(subKey))
        {
            if (key == null) throw new InvalidOperationException("HKCU 설치 등록 키를 생성할 수 없습니다.");
            key.SetValue("DisplayName", "PDFMathTranslate Desktop (Unofficial)", RegistryValueKind.String);
            key.SetValue("DisplayVersion", ver, RegistryValueKind.String);
            key.SetValue("Publisher", PublisherName, RegistryValueKind.String);
            key.SetValue("InstallLocation", root, RegistryValueKind.String);
            key.SetValue("DisplayIcon", desktopExe + ",0", RegistryValueKind.String);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
            key.SetValue("UninstallString", "\"" + updaterExe + "\" --uninstall --install-root \"" + root + "\"", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", "\"" + updaterExe + "\" --uninstall --silent --install-root \"" + root + "\"", RegistryValueKind.String);
            key.SetValue("ModifyPath", "\"" + updaterExe + "\" --maintenance --install-root \"" + root + "\"", RegistryValueKind.String);
            key.SetValue("URLInfoAbout", ProjectUrl, RegistryValueKind.String);
            key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
            key.SetValue("NoModify", 0, RegistryValueKind.DWord);
        }
    }

    public static void Unregister(string subKeyOverride)
    {
        string subKey = string.IsNullOrWhiteSpace(subKeyOverride) ? DefaultUninstallSubKey : subKeyOverride;
        try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); }
        catch { }
    }

    public static string ReadDisplayVersion(string subKeyOverride)
    {
        string subKey = string.IsNullOrWhiteSpace(subKeyOverride) ? DefaultUninstallSubKey : subKeyOverride;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(subKey))
                return key != null ? (key.GetValue("DisplayVersion") as string) : null;
        }
        catch { return null; }
    }

    public static string ReadInstallLocation(string subKeyOverride)
    {
        string subKey = string.IsNullOrWhiteSpace(subKeyOverride) ? DefaultUninstallSubKey : subKeyOverride;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(subKey))
                return key != null ? (key.GetValue("InstallLocation") as string) : null;
        }
        catch { return null; }
    }
}

public static class RuntimeEnvironmentCheck
{
    public static string GetWebView2Version()
    {
        const string guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        string[] paths = new[]
        {
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + guid,
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid
        };
        foreach (var p in paths)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(p))
                {
                    string pv = k != null ? k.GetValue("pv") as string : null;
                    if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0") return pv;
                }
            }
            catch { }
        }
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\EdgeUpdate\Clients\" + guid))
            {
                string pv = k != null ? k.GetValue("pv") as string : null;
                if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0") return pv;
            }
        }
        catch { }
        return null;
    }

    public static string GetVcRedistX64Version()
    {
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64"))
            {
                if (k == null) return null;
                object installed = k.GetValue("Installed");
                if (installed != null && Convert.ToInt32(installed) == 1)
                    return (k.GetValue("Version") as string) ?? "설치됨";
            }
        }
        catch { }
        return null;
    }

    public static bool IsPortInUse(int port)
    {
        try
        {
            foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (ep.Port == port) return true;
        }
        catch { }
        return false;
    }

    public static bool IsSystemCriticalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string full = Path.GetFullPath(path).TrimEnd('\\');
        string root = Path.GetPathRoot(full).TrimEnd('\\');
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return true;

        string[] critical = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        foreach (var c in critical)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            string cf = Path.GetFullPath(c).TrimEnd('\\');
            if (string.Equals(full, cf, StringComparison.OrdinalIgnoreCase)) return true;
            if (cf == Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\') &&
                (full + "\\").StartsWith(cf + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

public static class ShortcutHelper
{
    public static string CreateOrKeepShortcut(string directory, string targetExe, string workingDir, string baseName, string description)
    {
        Directory.CreateDirectory(directory);
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        for (int i = 1; i <= 99; i++)
        {
            string name = i == 1 ? baseName + ".lnk" : baseName + " (" + i + ").lnk";
            string path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                try
                {
                    object existing = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                    string existingTarget = (string)existing.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, existing, null);
                    if (string.Equals(existingTarget, targetExe, StringComparison.OrdinalIgnoreCase)) return path;
                }
                catch { }
                continue;
            }
            object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { targetExe });
            link.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workingDir });
            link.GetType().InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { targetExe + ",0" });
            link.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { description });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            return path;
        }
        throw new InvalidOperationException("바로가기를 생성할 수 없습니다: " + directory);
    }

    public static int RemoveOwnedShortcuts(string directory, string targetExe)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        int removed = 0;
        foreach (var file in Directory.GetFiles(directory, "*.lnk"))
        {
            try
            {
                object existing = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
                string existingTarget = (string)existing.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, existing, null);
                if (string.Equals(existingTarget, targetExe, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    removed++;
                }
            }
            catch { }
        }
        return removed;
    }
}

public static class StorageManager
{
    public static long CalculateDirectorySizeSafe(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return 0;
        }
        catch { return 0; }

        long total = 0;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            string current = stack.Pop();
            try
            {
                foreach (var f in Directory.GetFiles(current))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if ((fi.Attributes & FileAttributes.ReparsePoint) == 0) total += fi.Length;
                    }
                    catch { }
                }
                foreach (var sub in Directory.GetDirectories(current))
                {
                    try
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) stack.Push(sub);
                    }
                    catch { }
                }
            }
            catch { }
        }
        return total;
    }

    public static StorageBreakdown Analyze(string installRoot)
    {
        var b = new StorageBreakdown();
        string root = Path.GetFullPath(installRoot);
        if (!Directory.Exists(root)) return b;

        foreach (var f in Directory.GetFiles(root))
        {
            try { b.CurrentAppBytes += new FileInfo(f).Length; } catch { }
        }

        var em = new EngineManager(root);
        var active = em.GetInstalledEngine();
        string activeVersionRoot = (!string.IsNullOrEmpty(active.VersionDir) && !active.IsLegacyLayout)
            ? Path.GetFullPath(Path.GetDirectoryName(active.VersionDir))
            : null;

        string versionsDir = Path.Combine(root, @"runtime\versions");
        if (Directory.Exists(versionsDir))
        {
            foreach (var dir in Directory.GetDirectories(versionsDir))
            {
                string full = Path.GetFullPath(dir);
                string pdfFilesDir = Path.Combine(full, @"pdf2zh\pdf2zh_files");
                long pdfBytes = CalculateDirectorySizeSafe(pdfFilesDir);
                b.TranslatedPdfsBytes += pdfBytes;
                long dirBytes = Math.Max(0, CalculateDirectorySizeSafe(full) - pdfBytes);
                if (activeVersionRoot != null && string.Equals(full, activeVersionRoot, StringComparison.OrdinalIgnoreCase))
                    b.ActiveEngineBytes += dirBytes;
                else
                {
                    b.InactiveEnginesBytes += dirBytes;
                    b.InactiveEnginesCount++;
                }
            }
        }
        else
        {
            string legacy = Path.Combine(root, @"runtime\pdf2zh");
            if (Directory.Exists(legacy))
            {
                long pdfBytes = CalculateDirectorySizeSafe(Path.Combine(legacy, "pdf2zh_files"));
                b.TranslatedPdfsBytes += pdfBytes;
                b.ActiveEngineBytes += Math.Max(0, CalculateDirectorySizeSafe(legacy) - pdfBytes);
            }
        }

        string appBackups = Path.Combine(root, @"backups\app");
        if (Directory.Exists(appBackups))
        {
            b.AppBackupsBytes = CalculateDirectorySizeSafe(appBackups);
            b.AppBackupsCount = Directory.GetDirectories(appBackups).Length;
        }
        b.AppRuntimeBytes = CalculateDirectorySizeSafe(Path.Combine(root, "app"))
                          + CalculateDirectorySizeSafe(Path.Combine(root, "dotnet"));
        b.DownloadCacheBytes = CalculateDirectorySizeSafe(Path.Combine(root, @"updates\app\cache"));
        b.TempStagingBytes = CalculateDirectorySizeSafe(Path.Combine(root, @"updates\app\staging"))
                           + CalculateDirectorySizeSafe(Path.Combine(root, @"updates\app\runner"));
        b.LogsBytes = CalculateDirectorySizeSafe(Path.Combine(root, "logs"));
        b.WebView2Bytes = CalculateDirectorySizeSafe(Path.Combine(root, "WebView2"));
        b.UserDataBytes = CalculateDirectorySizeSafe(Path.Combine(root, "userdata"));
        return b;
    }

    public static long CleanupTempAndCache(string installRoot)
    {
        var state = UpdateCoordinator.ReadState(installRoot);
        if (state != null && (state.State == "Replacing" || state.State == "Verifying"))
            throw new InvalidOperationException("미완료 업데이트 트랜잭션이 있어 임시 파일을 정리할 수 없습니다.");

        long freed = 0;
        foreach (var rel in new[] { @"updates\app\staging", @"updates\app\runner", @"updates\app\cache" })
        {
            string dir = Path.Combine(installRoot, rel);
            if (!Directory.Exists(dir)) continue;
            freed += CalculateDirectorySizeSafe(dir);
            foreach (var sub in Directory.GetDirectories(dir)) try { Directory.Delete(sub, true); } catch { }
            foreach (var f in Directory.GetFiles(dir)) try { File.Delete(f); } catch { }
        }
        return freed;
    }

    public static long CleanupOldLogs(string installRoot, int keepNewestCount)
    {
        string logDir = Path.Combine(installRoot, "logs");
        if (!Directory.Exists(logDir)) return 0;
        var files = new List<FileInfo>();
        foreach (var f in Directory.GetFiles(logDir, "*.log")) files.Add(new FileInfo(f));
        files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        long freed = 0;
        for (int i = keepNewestCount; i < files.Count; i++)
        {
            try { long len = files[i].Length; files[i].Delete(); freed += len; } catch { }
        }
        return freed;
    }
}

public static class EnvironmentDiagnostics
{
    public static List<DiagItem> RunAll(string installRoot, bool checkNetwork, string regSubKeyOverride)
    {
        var items = new List<DiagItem>();
        string root = Path.GetFullPath(installRoot);

        // 1. OS x64
        items.Add(new DiagItem
        {
            Name = "운영체제 (Windows x64)",
            Severity = Environment.Is64BitOperatingSystem ? DiagSeverity.Ok : DiagSeverity.Error,
            Detail = Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (x64)" : " (32-bit)"),
            Remediation = Environment.Is64BitOperatingSystem ? "" : "64비트 Windows가 필요합니다."
        });

        // 2. WebView2 Runtime
        string wv2 = RuntimeEnvironmentCheck.GetWebView2Version();
        items.Add(new DiagItem
        {
            Name = "Microsoft Edge WebView2 Runtime",
            Severity = !string.IsNullOrEmpty(wv2) ? DiagSeverity.Ok : DiagSeverity.Error,
            Detail = !string.IsNullOrEmpty(wv2) ? "설치됨 (v" + wv2 + ")" : "미설치",
            Remediation = !string.IsNullOrEmpty(wv2) ? "" : "https://go.microsoft.com/fwlink/p/?LinkId=2124703 에서 설치해 주세요."
        });

        // 2b. App-Private .NET 10 Runtime
        bool dotnetOk = RuntimeManager.IsRuntimeInstalled(root);
        string dotnetVer = RuntimeManager.GetInstalledRuntimeVersion(root);
        items.Add(new DiagItem
        {
            Name = ".NET 10 앱 전용 런타임",
            Severity = dotnetOk ? DiagSeverity.Ok : DiagSeverity.Warning,
            Detail = dotnetOk ? "설치됨 (v" + dotnetVer + ", <설치폴더>\\dotnet)" : "미설치 또는 불완전",
            Remediation = dotnetOk ? "" : "PDFMathTranslate-Updater.exe --provision-runtime 또는 유지보수 복구를 실행해 주세요."
        });

        // 2c. Activity Lock Status
        string busyReason;
        bool idle = ActivityRegistry.EnsureIdle(root, Path.Combine(root, "userdata"), out busyReason);
        items.Add(new DiagItem
        {
            Name = "번역 작업 활동 상태",
            Severity = idle ? DiagSeverity.Ok : DiagSeverity.Warning,
            Detail = idle ? "유휴 (안전하게 업데이트·복구·제거 가능)" : "활성 (" + busyReason + ")",
            Remediation = idle ? "" : "진행 중인 번역 작업을 마친 뒤 유지보수를 진행해 주세요."
        });

        // 3. VC++ Runtime x64
        string vc = RuntimeEnvironmentCheck.GetVcRedistX64Version();
        items.Add(new DiagItem
        {
            Name = "Visual C++ 2015-2022 Runtime (x64)",
            Severity = !string.IsNullOrEmpty(vc) ? DiagSeverity.Ok : DiagSeverity.Warning,
            Detail = !string.IsNullOrEmpty(vc) ? "설치됨 (" + vc + ")" : "감지되지 않음 (원본 엔진 실행에 필요할 수 있음)",
            Remediation = !string.IsNullOrEmpty(vc) ? "" : "https://aka.ms/vs/17/release/vc_redist.x64.exe 설치를 권장합니다."
        });

        // 4. App files & version consistency
        bool receiptExists = File.Exists(Path.Combine(root, "desktop-install.json"));
        var missingFiles = new List<string>();
        foreach (var f in UpdateCoordinator.RequiredAppFiles)
            if (!File.Exists(Path.Combine(root, f))) missingFiles.Add(f);
        items.Add(new DiagItem
        {
            Name = "데스크톱 앱 필수 파일",
            Severity = (receiptExists && missingFiles.Count == 0) ? DiagSeverity.Ok : DiagSeverity.Error,
            Detail = (receiptExists && missingFiles.Count == 0) ? "필수 EXE·DLL·매니페스트 정상" : "누락: " + string.Join(", ", missingFiles.ToArray()),
            Remediation = (receiptExists && missingFiles.Count == 0) ? "" : "유지보수 관리자의 ‘복구’ 기능을 실행해 주세요."
        });

        // 5. Windows Installed Apps Registration
        string regVer = InstallRegistry.ReadDisplayVersion(regSubKeyOverride);
        items.Add(new DiagItem
        {
            Name = "Windows 설치된 앱 등록",
            Severity = !string.IsNullOrEmpty(regVer) ? DiagSeverity.Ok : DiagSeverity.Warning,
            Detail = !string.IsNullOrEmpty(regVer) ? "등록됨 (DisplayVersion " + regVer + ")" : "미등록 (복구로 등록 가능)",
            Remediation = !string.IsNullOrEmpty(regVer) ? "" : "복구 기능에서 바로가기 및 등록 복구를 실행하세요."
        });

        // 6. Active Engine
        var em = new EngineManager(root);
        var eng = em.GetInstalledEngine();
        bool engValid = false;
        string engErr = "";
        try { EngineManager.ValidateEngineDirectory(eng.VersionDir); engValid = true; }
        catch (Exception ex) { engErr = ex.Message; }
        items.Add(new DiagItem
        {
            Name = "활성 번역 엔진",
            Severity = engValid ? DiagSeverity.Ok : DiagSeverity.Error,
            Detail = engValid ? eng.Tag + " / BabelDOC " + eng.BabelDocVersion : "오류: " + engErr,
            Remediation = engValid ? "" : "번역 엔진 복구 또는 안정 버전 재설치를 실행해 주세요."
        });

        // 7. Port 7860
        bool portBusy = RuntimeEnvironmentCheck.IsPortInUse(Backend.DefaultPort);
        items.Add(new DiagItem
        {
            Name = "로컬 번역 포트 (7860)",
            Severity = portBusy ? DiagSeverity.Warning : DiagSeverity.Ok,
            Detail = portBusy ? "7860 포트 사용 중 (실행 중인 pdf2zh 또는 다른 프로그램)" : "사용 가능",
            Remediation = portBusy ? "다른 프로그램이 7860 포트를 점유한 경우 종료해 주세요." : ""
        });

        // 8. Disk space & Write permission
        bool writable = false;
        long freeGb = 0;
        try
        {
            Directory.CreateDirectory(root);
            string probe = Path.Combine(root, ".diag-write-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            writable = true;
            freeGb = new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace / (1024L * 1024L * 1024L);
        }
        catch { }
        items.Add(new DiagItem
        {
            Name = "설치 경로 쓰기 권한 및 여유 공간",
            Severity = !writable ? DiagSeverity.Error : (freeGb < 2 ? DiagSeverity.Warning : DiagSeverity.Ok),
            Detail = writable ? "쓰기 가능 (여유 공간 약 " + freeGb + " GB)" : "쓰기 권한 없음",
            Remediation = writable ? (freeGb < 2 ? "저장공간 관리에서 오래된 엔진이나 로그를 정리하세요." : "") : "사용자 쓰기 권한이 있는 폴더에 설치해 주세요."
        });

        // 9. Update transaction state
        var tx = UpdateCoordinator.ReadState(root);
        bool incompleteTx = tx != null && (tx.State == "Replacing" || tx.State == "Verifying" || tx.State == "Failed");
        items.Add(new DiagItem
        {
            Name = "업데이트 트랜잭션 상태",
            Severity = incompleteTx ? DiagSeverity.Warning : DiagSeverity.Ok,
            Detail = tx == null ? "정상 (진행 중인 트랜잭션 없음)" : tx.State + (string.IsNullOrEmpty(tx.ErrorMessage) ? "" : " — " + tx.ErrorMessage),
            Remediation = incompleteTx ? "‘업데이트 중단 상태 복구(--recover)’를 실행해 주세요." : ""
        });

        // 10. Network / GitHub API
        if (checkNetwork)
        {
            try
            {
#if !NET
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + em.DesktopRepo + "/releases/latest");
                req.UserAgent = "PDFMathTranslate-Desktop/" + em.DesktopAppVersion;
                req.Timeout = 6000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    items.Add(new DiagItem { Name = "GitHub Releases 연결", Severity = DiagSeverity.Ok, Detail = "연결 정상 (HTTP " + (int)resp.StatusCode + ")" });
                }
            }
            catch (Exception ex)
            {
                items.Add(new DiagItem
                {
                    Name = "GitHub Releases 연결",
                    Severity = DiagSeverity.Warning,
                    Detail = "연결 실패 (오프라인 또는 요청 제한): " + ex.Message,
                    Remediation = "기존 설치된 앱과 엔진은 오프라인에서도 정상 작동합니다."
                });
            }
        }
        return items;
    }

    public static string ExportSanitizedReport(List<DiagItem> items)
    {
        string user = Environment.UserName;
        var sb = new StringBuilder();
        sb.AppendLine("=== PDFMathTranslate Desktop Diagnostics Report (Sanitized) ===");
        sb.AppendLine("Generated: " + DateTime.UtcNow.ToString("O"));
        foreach (var item in items)
        {
            string detail = (item.Detail ?? "").Replace(user, "<USER>");
            sb.AppendFormat("[{0}] {1}: {2}", item.SeverityLabel, item.Name, detail).AppendLine();
            if (!string.IsNullOrEmpty(item.Remediation))
                sb.AppendLine("    -> " + item.Remediation);
        }
        return sb.ToString();
    }
}

public static class RepairManager
{
    public static string RepairAppFromDirectoryOrBackup(string installRoot, string sourceDir, string appVersion, string regSubKeyOverride, string desktopDir, string startMenuDir)
    {
        string root = Path.GetFullPath(installRoot);
        UpdateCoordinator.AssertNotReparsePoint(root);

        using (var lockHandle = UpdateLock.TryAcquire(root, 5000))
        {
            if (lockHandle == null) throw new InvalidOperationException("다른 설치·업데이트·복구 작업이 진행 중입니다.");

            string busyReason;
            if (!ActivityRegistry.EnsureIdle(root, Path.Combine(root, "userdata"), out busyReason))
                throw new InvalidOperationException("번역 작업이 진행 중이어서 복구할 수 없습니다: " + busyReason);

            string src = sourceDir;
            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
            {
                string prevVer;
                var am = new AppUpdateManager(root, appVersion, EngineManager.DefaultDesktopRepo);
                src = am.GetPreviousBackupDir(out prevVer);
            }
            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
                throw new InvalidOperationException("복구에 사용할 검증된 소스 또는 백업 폴더를 찾을 수 없습니다.");

            foreach (var name in UpdateCoordinator.ExplicitAppFiles)
            {
                string s = Path.Combine(src, name);
                if (File.Exists(s))
                    UpdateCoordinator.CopyFileWithRetry(s, Path.Combine(root, name));
            }

            // Copy v2 app\<ver> tree if present in repair source (fallback to first app\* dir for suffixed versions)
            string normVer = UpdateCoordinator.NormalizeVersion(appVersion);
            string resolvedAppSubdir = normVer;
            string srcAppVerDir = Path.Combine(src, Path.Combine("app", normVer));
            if (!Directory.Exists(srcAppVerDir) || !File.Exists(Path.Combine(srcAppVerDir, "PDFMathTranslate.App.exe")))
            {
                string appRoot = Path.Combine(src, "app");
                if (Directory.Exists(appRoot))
                {
                    foreach (string dir in Directory.GetDirectories(appRoot))
                    {
                        if (File.Exists(Path.Combine(dir, "PDFMathTranslate.App.exe")))
                        {
                            srcAppVerDir = dir;
                            resolvedAppSubdir = Path.GetFileName(dir);
                            break;
                        }
                    }
                }
            }
            bool hasV2App = Directory.Exists(srcAppVerDir) && File.Exists(Path.Combine(srcAppVerDir, "PDFMathTranslate.App.exe"));
            if (hasV2App)
            {
                string destAppVerDir = Path.Combine(root, Path.Combine("app", resolvedAppSubdir));
                CopyDirectorySafe(srcAppVerDir, destAppVerDir);
            }

            // Ensure receipt exists and is valid
            string receiptPath = Path.Combine(root, "desktop-install.json");
            if (!File.Exists(receiptPath))
            {
                var em = new EngineManager(root);
                var eng = em.GetInstalledEngine();
                var d = new Dictionary<string, object>
                {
                    { "product", "PDFMathTranslate-Desktop" },
                    { "format", hasV2App ? 3 : 2 },
                    { "appVersion", normVer },
                    { "activeTag", eng.Tag == "미설치" ? EngineManager.DefaultStableTag : eng.Tag },
                    { "release", "pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64" }
                };
                if (hasV2App)
                {
                    d["activeAppDir"] = "app/" + resolvedAppSubdir;
                    d["runtimeVersion"] = RuntimeManager.GetInstalledRuntimeVersion(root);
                }
                string tmp = receiptPath + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.WriteAllText(tmp, JsonCompat.Serialize(d), new UTF8Encoding(false));
                UpdateCoordinator.ReplaceFileWithRetry(tmp, receiptPath);
            }
            else if (hasV2App)
            {
                UpdateCoordinator.UpdateReceiptAppVersionV2(root, normVer, null, "app/" + resolvedAppSubdir, null, RuntimeManager.GetInstalledRuntimeVersion(root));
            }
            else
            {
                UpdateCoordinator.UpdateReceiptAppVersion(root, appVersion, null);
            }

            string targetExe = Path.Combine(root, "PDFMathTranslate-Desktop.exe");
            if (!string.IsNullOrEmpty(desktopDir))
                ShortcutHelper.CreateOrKeepShortcut(desktopDir, targetExe, root, "PDFMathTranslate Desktop", "PDFMathTranslate 데스크톱 번역기");
            if (!string.IsNullOrEmpty(startMenuDir))
                ShortcutHelper.CreateOrKeepShortcut(startMenuDir, targetExe, root, "PDFMathTranslate Desktop", "PDFMathTranslate 데스크톱 번역기");

            if (regSubKeyOverride != "SKIP")
                InstallRegistry.Register(root, appVersion, regSubKeyOverride);

            UpdateCoordinator.LogAppUpdate(root, "데스크톱 앱 복구 완료 (원본: " + src + ")");
            return "데스크톱 앱 파일, 바로가기 및 Windows 설치 등록을 복구했습니다.";
        }
    }

    private static void CopyDirectorySafe(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        UpdateCoordinator.AssertNotReparsePoint(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            UpdateCoordinator.CopyFileWithRetry(file, Path.Combine(destDir, Path.GetFileName(file)));
        }
        foreach (string sub in Directory.GetDirectories(sourceDir))
        {
            CopyDirectorySafe(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }
}

public static class UninstallManager
{
    public static UninstallResult Execute(string installRoot, UninstallOptions opts)
    {
        if (opts == null) throw new ArgumentNullException("opts");
        string root = Path.GetFullPath(installRoot).TrimEnd('\\');
        if (RuntimeEnvironmentCheck.IsSystemCriticalPath(root))
            throw new InvalidOperationException("시스템 중요 폴더는 제거 대상으로 허용되지 않습니다: " + root);

        UpdateCoordinator.AssertValidInstallRoot(root);

        var res = new UninstallResult
        {
            RemovedItems = new List<string>(),
            RemainingItems = new List<string>()
        };

        using (var lockHandle = UpdateLock.TryAcquire(root, 5000))
        {
            if (lockHandle == null)
                throw new InvalidOperationException("다른 설치·업데이트·복구 작업이 진행 중입니다.");

            string busyReason;
            if (!ActivityRegistry.EnsureIdle(root, Path.Combine(root, "userdata"), out busyReason))
                throw new InvalidOperationException("번역 작업이 진행 중이어서 제거할 수 없습니다: " + busyReason);

            // Block uninstall if Desktop.exe or v2 PDFMathTranslate.App.exe from this install root is currently running
            string targetExe = Path.Combine(root, "PDFMathTranslate-Desktop.exe");
            string rootPrefix = root.TrimEnd('\\') + "\\";
            foreach (string procName in new[] { "PDFMathTranslate-Desktop", "PDFMathTranslate.App" })
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    using (p)
                    {
                        try
                        {
                            if (!p.HasExited && p.MainModule != null &&
                                p.MainModule.FileName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("PDFMathTranslate Desktop이 실행 중입니다. 번역 작업을 마치고 앱을 완전히 종료한 뒤 제거해 주세요.");
                        }
                        catch (InvalidOperationException) { throw; }
                        catch { }
                    }
                }
            }

            bool removeEngine = opts.Mode == UninstallMode.AppAndEngine || (opts.Mode == UninstallMode.CustomFull && opts.RemoveEngine);
            bool removeBackups = opts.Mode == UninstallMode.AppAndEngine || (opts.Mode == UninstallMode.CustomFull && opts.RemoveBackups);
            bool removeCache = opts.Mode == UninstallMode.AppAndEngine || (opts.Mode == UninstallMode.CustomFull && opts.RemoveCache);
            bool removeLogs = opts.Mode == UninstallMode.CustomFull && opts.RemoveLogs;
            bool removeWebView2 = opts.Mode == UninstallMode.CustomFull && opts.RemoveWebView2;
            bool removeUserData = opts.Mode == UninstallMode.CustomFull && opts.RemoveUserData;
            bool preservePdfs = !(opts.Mode == UninstallMode.CustomFull && opts.RemoveTranslatedPdfs);

            // 1. Preserve translated PDFs out of engine folder BEFORE deleting engine
            if (removeEngine && preservePdfs)
            {
                string preservedDest = !string.IsNullOrWhiteSpace(opts.PreservedOutputsDir)
                    ? opts.PreservedOutputsDir
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "PDFMathTranslate-Preserved-PDFs-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                int copied = PreserveTranslatedPdfs(root, preservedDest);
                if (copied > 0) res.PreservedOutputsPath = preservedDest;
            }

            // 2. Remove shortcuts (owned targets only)
            string desk = opts.DesktopDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string menu = opts.StartMenuDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            ShortcutHelper.RemoveOwnedShortcuts(desk, targetExe);
            ShortcutHelper.RemoveOwnedShortcuts(menu, targetExe);

            // 3. Remove Windows Installed Apps registration
            if (!opts.SkipRegistry) InstallRegistry.Unregister(opts.RegistrySubKey);

            // 4. Delete ONLY allow-listed explicit app files + receipt
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            foreach (var name in UpdateCoordinator.ExplicitAppFiles)
            {
                string full = Path.Combine(root, name);
                if (!File.Exists(full)) continue;
                if (string.Equals(full, currentExe, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(full); res.RemovedItems.Add(name); }
                catch { res.RemainingItems.Add(full); }
            }
            string receipt = Path.Combine(root, "desktop-install.json");
            if (File.Exists(receipt))
            {
                try { File.Delete(receipt); res.RemovedItems.Add("desktop-install.json"); }
                catch { res.RemainingItems.Add(receipt); }
            }

            // 5. v2 app/ and dotnet/ binaries (always part of app payload, never user data) + optional allow-listed subdirectories
            DeleteSubdirSafe(root, "app", res);
            DeleteSubdirSafe(root, "dotnet", res);
            if (removeEngine) DeleteSubdirSafe(root, "runtime", res);
            if (removeBackups) DeleteSubdirSafe(root, "backups", res);
            if (removeCache) DeleteSubdirSafe(root, "updates", res);
            if (removeLogs) DeleteSubdirSafe(root, "logs", res);
            if (removeWebView2) DeleteSubdirSafe(root, "WebView2", res);
            if (removeUserData) DeleteSubdirSafe(root, "userdata", res);

            // 6. Remove root dir ONLY if completely empty (never force-delete unrelated files!)
            try
            {
                if (Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length == 0)
                    Directory.Delete(root, false);
            }
            catch { }

            res.Success = res.RemainingItems.Count == 0;
            res.Message = res.Success
                ? "PDFMathTranslate Desktop 제거가 완료되었습니다."
                : "일부 파일을 제거하지 못했습니다: " + string.Join(", ", res.RemainingItems.ToArray());
            return res;
        }
    }

    private static void DeleteSubdirSafe(string root, string relName, UninstallResult res)
    {
        string path = Path.Combine(root, relName);
        if (!Directory.Exists(path)) return;
        UpdateCoordinator.AssertNotReparsePoint(path);
        try
        {
            Directory.Delete(path, true);
            res.RemovedItems.Add(relName + "\\");
        }
        catch { res.RemainingItems.Add(path); }
    }

    private static int PreserveTranslatedPdfs(string root, string destRoot)
    {
        int count = 0;
        var searchDirs = new List<string>();
        string versionsDir = Path.Combine(root, @"runtime\versions");
        if (Directory.Exists(versionsDir))
        {
            foreach (var vDir in Directory.GetDirectories(versionsDir))
            {
                string pf = Path.Combine(vDir, @"pdf2zh\pdf2zh_files");
                if (Directory.Exists(pf)) searchDirs.Add(pf);
            }
        }
        string legacyPf = Path.Combine(root, @"runtime\pdf2zh\pdf2zh_files");
        if (Directory.Exists(legacyPf)) searchDirs.Add(legacyPf);

        foreach (var srcDir in searchDirs)
        {
            foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(srcDir.Length).TrimStart('\\');
                string dest = Path.Combine(destRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(file, dest, true);
                if (!File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(file).Length)
                    throw new IOException("번역 결과물 보존 검증 실패: " + dest);
                count++;
            }
        }
        return count;
    }
}
