using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#if !NET
using System.Web.Script.Serialization;
#endif

public sealed class UpdateTransactionState
{
    public string State { get; set; } // Idle, Staged, Preparing, Replacing, Verifying, Committed, RolledBack, Failed
    public string Phase { get; set; }
    public string FromVersion { get; set; }
    public string ToVersion { get; set; }
    public string BackupDir { get; set; }
    public string MigrationBackup { get; set; }
    public string StagingDir { get; set; }
    public string HandshakeFile { get; set; }
    public string ErrorMessage { get; set; }
    public string UpdatedAt { get; set; }
}

public sealed class UpdateLock : IDisposable
{
    private static readonly object inProcGate = new object();
    private static readonly HashSet<string> inProcHeld = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private readonly Mutex mutex;
    private readonly string lockKey;
    private bool acquired;

    private UpdateLock(Mutex mutex, string lockKey, bool acquired)
    {
        this.mutex = mutex;
        this.lockKey = lockKey;
        this.acquired = acquired;
    }

    public static UpdateLock TryAcquire(string installRoot, int waitMs)
    {
        string key = Path.GetFullPath(installRoot).TrimEnd('\\').ToLowerInvariant();
        lock (inProcGate)
        {
            if (inProcHeld.Contains(key)) return null;
            inProcHeld.Add(key);
        }
        string name = @"Local\PDFMathTranslateDesktop.UpdateLock." + UpdateCoordinator.ShortHash(key);
        var m = new Mutex(false, name);
        bool ok = false;
        try { ok = m.WaitOne(waitMs); }
        catch (AbandonedMutexException) { ok = true; }
        if (!ok)
        {
            m.Dispose();
            lock (inProcGate) { inProcHeld.Remove(key); }
            return null;
        }
        return new UpdateLock(m, key, true);
    }

    public void Dispose()
    {
        if (acquired)
        {
            acquired = false;
            try { mutex.ReleaseMutex(); } catch { }
            lock (inProcGate) { inProcHeld.Remove(lockKey); }
        }
        mutex.Dispose();
    }
}

public static class UpdateCoordinator
{
    public static readonly string[] ExplicitAppFiles = new[]
    {
        "PDFMathTranslate-Desktop.exe",
        "PDFMathTranslate-Updater.exe",
        "engine-manifest.json",
        "app-files.json",
        "Microsoft.Web.WebView2.Core.dll",
        "Microsoft.Web.WebView2.WinForms.dll",
        "WebView2Loader.dll",
        "WebView2-LICENSE.txt",
        "LICENSE",
        "THIRD_PARTY_NOTICES.md",
        "README.md",
        "README_ko.md"
    };

    public static readonly string[] RequiredAppFiles = new[]
    {
        "PDFMathTranslate-Desktop.exe",
        "PDFMathTranslate-Updater.exe",
        "engine-manifest.json",
        "Microsoft.Web.WebView2.Core.dll",
        "Microsoft.Web.WebView2.WinForms.dll",
        "WebView2Loader.dll",
        "WebView2-LICENSE.txt",
        "LICENSE"
    };

    public static string ShortHash(string input)
    {
        using (var sha = SHA256.Create())
        {
            byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }
    }

    public static string GetAppUpdateStatePath(string installRoot)
    {
        return Path.Combine(Path.GetFullPath(installRoot), @"updates\app\update-state.json");
    }

    public static string GetAppBackupsRoot(string installRoot)
    {
        return Path.Combine(Path.GetFullPath(installRoot), @"backups\app");
    }

    public static string GetAppUpdateLogPath(string installRoot)
    {
        return Path.Combine(Path.GetFullPath(installRoot), @"logs\app-updates.log");
    }

    public static void LogAppUpdate(string installRoot, string message)
    {
        TryLogAppUpdate(installRoot, message);
    }

    public static bool TryLogAppUpdate(string installRoot, string message)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return false;
            string logPath = GetAppUpdateLogPath(installRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));
            File.AppendAllText(logPath, DateTime.Now.ToString("O") + " " + message + Environment.NewLine, Encoding.UTF8);
            return true;
        }
        catch { return false; }
    }

    public static UpdateTransactionState ReadState(string installRoot)
    {
        string path = GetAppUpdateStatePath(installRoot);
        if (!File.Exists(path)) return null;
        try
        {
            var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(path, Encoding.UTF8));
            if (dict == null) return null;
            return new UpdateTransactionState
            {
                State = GetStr(dict, "state"),
                Phase = GetStr(dict, "phase"),
                FromVersion = GetStr(dict, "fromVersion"),
                ToVersion = GetStr(dict, "toVersion"),
                BackupDir = GetStr(dict, "backupDir"),
                MigrationBackup = GetStr(dict, "migrationBackup"),
                StagingDir = GetStr(dict, "stagingDir"),
                HandshakeFile = GetStr(dict, "handshakeFile"),
                ErrorMessage = GetStr(dict, "errorMessage"),
                UpdatedAt = GetStr(dict, "updatedAt")
            };
        }
        catch { return null; }
    }

    public static void WriteState(string installRoot, UpdateTransactionState state)
    {
        string path = GetAppUpdateStatePath(installRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var payload = new Dictionary<string, object>
        {
            { "state", state.State ?? "Idle" },
            { "phase", state.Phase ?? "" },
            { "fromVersion", state.FromVersion ?? "" },
            { "toVersion", state.ToVersion ?? "" },
            { "backupDir", state.BackupDir ?? "" },
            { "migrationBackup", state.MigrationBackup ?? "" },
            { "stagingDir", state.StagingDir ?? "" },
            { "handshakeFile", state.HandshakeFile ?? "" },
            { "errorMessage", state.ErrorMessage ?? "" },
            { "updatedAt", DateTime.UtcNow.ToString("O") }
        };
        string json = JsonCompat.Serialize(payload);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        File.WriteAllText(tmp, json, Encoding.UTF8);
        ReplaceFileWithRetry(tmp, path);
    }

    public static void AssertNotReparsePoint(string path)
    {
        if (Directory.Exists(path) || File.Exists(path))
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("심볼릭 링크 또는 재분석 지점 경로는 허용되지 않습니다: " + path);
        }
    }

    public static void AssertValidInstallRoot(string installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new InvalidOperationException("설치 경로가 비어 있습니다.");
        string full = Path.GetFullPath(installRoot).TrimEnd('\\');
        string root = Path.GetPathRoot(full).TrimEnd('\\');
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("드라이브 루트는 설치 경로로 허용되지 않습니다.");
        AssertNotReparsePoint(full);
        string receiptPath = Path.Combine(full, "desktop-install.json");
        if (!File.Exists(receiptPath))
            throw new InvalidOperationException("유효한 PDFMathTranslate Desktop 설치 경로가 아닙니다 (desktop-install.json 누락): " + full);
        var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(receiptPath, Encoding.UTF8));
        if (dict == null || !string.Equals(GetStr(dict, "product"), "PDFMathTranslate-Desktop", StringComparison.Ordinal))
            throw new InvalidOperationException("desktop-install.json 제품 식별자가 일치하지 않습니다.");
    }

    public static void CopyFileWithRetry(string source, string destination)
    {
        AssertNotReparsePoint(destination);
        for (int attempt = 1; attempt <= 20; attempt++)
        {
            try
            {
                File.Copy(source, destination, true);
                return;
            }
            catch (IOException)
            {
                if (attempt == 20) throw;
                Thread.Sleep(150);
            }
            catch (UnauthorizedAccessException)
            {
                if (attempt == 20) throw;
                Thread.Sleep(150);
            }
        }
    }

    public static void ReplaceFileWithRetry(string tempSource, string destination)
    {
        AssertNotReparsePoint(destination);
        for (int attempt = 1; attempt <= 20; attempt++)
        {
            try
            {
                if (File.Exists(destination))
                    File.Replace(tempSource, destination, null);
                else
                    File.Move(tempSource, destination);
                return;
            }
            catch (IOException)
            {
                if (attempt == 20) throw;
                Thread.Sleep(150);
            }
            catch (UnauthorizedAccessException)
            {
                if (attempt == 20) throw;
                Thread.Sleep(150);
            }
        }
    }

    public static void UpdateReceiptAppVersion(string installRoot, string newAppVersion, string previousAppVersion)
    {
        string receiptPath = Path.Combine(Path.GetFullPath(installRoot), "desktop-install.json");
        Dictionary<string, object> dict = null;
        if (File.Exists(receiptPath))
            dict = JsonCompat.DeserializeDictionary(File.ReadAllText(receiptPath, Encoding.UTF8));
        if (dict == null) dict = new Dictionary<string, object>();

        dict["product"] = "PDFMathTranslate-Desktop";
        dict["format"] = 2;
        dict["appVersion"] = NormalizeVersion(newAppVersion);
        if (!string.IsNullOrEmpty(previousAppVersion))
            dict["previousAppVersion"] = NormalizeVersion(previousAppVersion);
        dict["updatedAt"] = DateTime.UtcNow.ToString("O");

        string tmp = receiptPath + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        File.WriteAllText(tmp, JsonCompat.Serialize(dict), Encoding.UTF8);
        ReplaceFileWithRetry(tmp, receiptPath);
    }

    public static void UpdateReceiptAppVersionV2(
        string installRoot,
        string newAppVersion,
        string previousAppVersion,
        string activeAppDir,
        string previousAppDir,
        string runtimeVersion)
    {
        string receiptPath = Path.Combine(Path.GetFullPath(installRoot), "desktop-install.json");
        Dictionary<string, object> dict = null;
        if (File.Exists(receiptPath))
            dict = JsonCompat.DeserializeDictionary(File.ReadAllText(receiptPath, Encoding.UTF8));
        if (dict == null) dict = new Dictionary<string, object>();

        string prevAppDirResolved = previousAppDir;
        if (string.IsNullOrEmpty(prevAppDirResolved))
        {
            string existingActiveDir = GetStr(dict, "activeAppDir");
            if (!string.IsNullOrEmpty(existingActiveDir) &&
                !string.Equals(existingActiveDir, activeAppDir, StringComparison.OrdinalIgnoreCase))
            {
                prevAppDirResolved = existingActiveDir;
            }
        }

        dict["product"] = "PDFMathTranslate-Desktop";
        dict["format"] = 3;
        dict["appVersion"] = NormalizeVersion(newAppVersion);
        if (!string.IsNullOrEmpty(previousAppVersion))
            dict["previousAppVersion"] = NormalizeVersion(previousAppVersion);
        dict["activeAppDir"] = (activeAppDir ?? ("app/" + NormalizeVersion(newAppVersion))).Replace('\\', '/');
        dict["previousAppDir"] = (prevAppDirResolved ?? "").Replace('\\', '/');
        dict["runtimeVersion"] = runtimeVersion ?? "";
        dict["updatedAt"] = DateTime.UtcNow.ToString("O");

        string tmp = receiptPath + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        File.WriteAllText(tmp, JsonCompat.Serialize(dict), new UTF8Encoding(false));
        ReplaceFileWithRetry(tmp, receiptPath);
    }

    public static string NormalizeVersion(string ver)
    {
        if (string.IsNullOrWhiteSpace(ver)) return "";
        return ver.Trim().TrimStart('v', 'V');
    }

    public static Version ParseSemver(string ver)
    {
        if (string.IsNullOrWhiteSpace(ver)) return null;
        var m = Regex.Match(ver.Trim(), @"^v?(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        int major = int.Parse(m.Groups[1].Value);
        int minor = int.Parse(m.Groups[2].Value);
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(major, minor, patch);
    }

    public static int CompareSemver(string a, string b)
    {
        var va = ParseSemver(a);
        var vb = ParseSemver(b);
        if (va == null && vb == null) return 0;
        if (va == null) return -1;
        if (vb == null) return 1;
        return va.CompareTo(vb);
    }

    private static string GetStr(Dictionary<string, object> d, string k)
    {
        object v;
        return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
    }
}
