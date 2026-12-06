using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

/// <summary>
/// One downloadable .NET runtime archive entry (windowsdesktop-runtime or dotnet-runtime)
/// verified strictly by SHA-512 from Microsoft official releases.json metadata.
/// Pure C# 5 compatible for net48 (csc.exe) and net10.0-windows.
/// </summary>
public sealed class RuntimePackageSpec
{
    public string Name { get; set; }
    public string Url { get; set; }
    public string Sha512 { get; set; }
    public long SizeBytes { get; set; }
}

public sealed class DotNetRuntimeSpec
{
    public string Channel { get; set; }
    public string Version { get; set; }
    public List<RuntimePackageSpec> Packages { get; set; }

    public DotNetRuntimeSpec()
    {
        Channel = "10.0";
        Version = "10.0.15";
        Packages = new List<RuntimePackageSpec>();
    }
}

public sealed class RuntimeProvisionResult
{
    public bool ReusedExisting { get; set; }
    public string RuntimeDir { get; set; }
    public string InstalledVersion { get; set; }
    public int DownloadedPackages { get; set; }
    public int OfflinePackages { get; set; }
}

/// <summary>
/// Manages app-private .NET 10 WindowsDesktop + Core runtime under &lt;installRoot&gt;\dotnet\.
/// Downloads ONLY from official Microsoft domains verified by SHA-512 before atomic extraction.
/// </summary>
public static class RuntimeManager
{
    public const string DefaultChannel = "10.0";
    public const string DefaultVersion = "10.0.15";

    public static readonly string[] AllowedRuntimeHosts = new[]
    {
        "builds.dotnet.microsoft.com",
        "dotnetcli.azureedge.net"
    };

    private static readonly Regex UnsafeZipRegex = new Regex(
        @"[\\:\x00-\x1f<>""|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|(^|/)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Sha512Regex = new Regex("^[0-9a-fA-F]{128}$", RegexOptions.Compiled);

    public static DotNetRuntimeSpec CreateDefaultSpec()
    {
        return new DotNetRuntimeSpec
        {
            Channel = DefaultChannel,
            Version = DefaultVersion,
            Packages = new List<RuntimePackageSpec>
            {
                new RuntimePackageSpec
                {
                    Name = "windowsdesktop-runtime-10.0.15-win-x64.zip",
                    Url = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip",
                    Sha512 = "d82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4",
                    SizeBytes = 39170881
                },
                new RuntimePackageSpec
                {
                    Name = "dotnet-runtime-10.0.15-win-x64.zip",
                    Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip",
                    Sha512 = "06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd",
                    SizeBytes = 36980907
                }
            }
        };
    }

    public static DotNetRuntimeSpec LoadFromManifest(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            return CreateDefaultSpec();

        try
        {
            string raw = File.ReadAllText(manifestPath, Encoding.UTF8);
            var root = JsonCompat.DeserializeDictionary(raw);
            if (root == null) return CreateDefaultSpec();

            object rtObj;
            if (!root.TryGetValue("dotnetRuntime", out rtObj)) return CreateDefaultSpec();
            var rt = rtObj as Dictionary<string, object>;
            if (rt == null) return CreateDefaultSpec();

            var spec = new DotNetRuntimeSpec
            {
                Channel = GetStr(rt, "channel", DefaultChannel),
                Version = GetStr(rt, "version", DefaultVersion),
                Packages = new List<RuntimePackageSpec>()
            };

            object pkgsObj;
            if (rt.TryGetValue("packages", out pkgsObj) && pkgsObj is object[])
            {
                object[] arr = (object[])pkgsObj;
                for (int i = 0; i < arr.Length; i++)
                {
                    var p = arr[i] as Dictionary<string, object>;
                    if (p == null) continue;
                    string name = GetStr(p, "name", "");
                    string url = GetStr(p, "url", "");
                    string sha512 = GetStr(p, "sha512", "").Trim().ToLowerInvariant();
                    long size = GetLong(p, "sizeBytes", 0);
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(sha512))
                    {
                        spec.Packages.Add(new RuntimePackageSpec
                        {
                            Name = name,
                            Url = url,
                            Sha512 = sha512,
                            SizeBytes = size
                        });
                    }
                }
            }

            if (spec.Packages.Count == 0) return CreateDefaultSpec();
            return spec;
        }
        catch
        {
            return CreateDefaultSpec();
        }
    }

    public static bool IsAllowedRuntimeUrl(string url, bool allowLocalHttp)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;

        if (allowLocalHttp &&
            string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (string allowed in AllowedRuntimeHosts)
        {
            if (string.Equals(uri.Host, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string GetRuntimeRoot(string installRoot)
    {
        return Path.Combine(Path.GetFullPath(installRoot), "dotnet");
    }

    public static bool IsRuntimeInstalled(string installRoot, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(installRoot)) return false;
        return IsRuntimeDirectoryValid(GetRuntimeRoot(installRoot), expectedVersion);
    }

    public static bool IsRuntimeInstalled(string installRoot)
    {
        return IsRuntimeInstalled(installRoot, null);
    }

    public static string GetInstalledRuntimeVersion(string installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot)) return "";
        string desktopRoot = Path.Combine(GetRuntimeRoot(installRoot), @"shared\Microsoft.WindowsDesktop.App");
        if (!Directory.Exists(desktopRoot)) return "";

        string best = "";
        foreach (string dir in Directory.GetDirectories(desktopRoot))
        {
            string name = Path.GetFileName(dir);
            if (name.StartsWith("10.", StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(best) || UpdateCoordinator.CompareSemver(name, best) > 0)
                    best = name;
            }
        }
        return best;
    }

    public static bool IsRuntimeDirectoryValid(string dotnetDir, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(dotnetDir) || !Directory.Exists(dotnetDir))
            return false;

        string majorPrefix = "10.";
        if (!string.IsNullOrWhiteSpace(expectedVersion))
        {
            int dot = expectedVersion.IndexOf('.');
            if (dot > 0) majorPrefix = expectedVersion.Substring(0, dot + 1);
        }

        // R-1: Both hostfxr, Microsoft.NETCore.App, and Microsoft.WindowsDesktop.App MUST exist.
        if (!HasMatchingRuntimeSubdir(Path.Combine(dotnetDir, @"host\fxr"), majorPrefix, expectedVersion, "hostfxr.dll"))
            return false;
        if (!HasMatchingRuntimeSubdir(Path.Combine(dotnetDir, @"shared\Microsoft.NETCore.App"), majorPrefix, expectedVersion, "coreclr.dll"))
            return false;
        if (!HasMatchingRuntimeSubdir(Path.Combine(dotnetDir, @"shared\Microsoft.WindowsDesktop.App"), majorPrefix, expectedVersion, "PresentationFramework.dll"))
            return false;

        return true;
    }

    private static bool HasMatchingRuntimeSubdir(string parentDir, string majorPrefix, string expectedVersion, string markerFile)
    {
        if (!Directory.Exists(parentDir)) return false;

        if (!string.IsNullOrWhiteSpace(expectedVersion))
        {
            string exactDir = Path.Combine(parentDir, expectedVersion);
            if (Directory.Exists(exactDir) && File.Exists(Path.Combine(exactDir, markerFile)))
                return true;
        }

        foreach (string dir in Directory.GetDirectories(parentDir))
        {
            string name = Path.GetFileName(dir);
            if (!name.StartsWith(majorPrefix, StringComparison.Ordinal)) continue;
            if (!string.IsNullOrWhiteSpace(expectedVersion) && UpdateCoordinator.CompareSemver(name, expectedVersion) < 0)
                continue;
            if (File.Exists(Path.Combine(dir, markerFile)))
                return true;
        }
        return false;
    }

    public static RuntimeProvisionResult ProvisionRuntime(
        string installRoot,
        DotNetRuntimeSpec spec,
        string localSearchDir,
        Action<string> onStatus,
        Action<int> onProgress,
        CancellationToken ct,
        bool allowLocalHttp)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new ArgumentException("installRoot is required.", "installRoot");
        if (spec == null) spec = CreateDefaultSpec();
        if (spec.Packages == null || spec.Packages.Count == 0)
            throw new InvalidOperationException(".NET 런타임 매니페스트에 패키지 목록이 없습니다.");

        string fullRoot = Path.GetFullPath(installRoot);
        string dotnetDir = GetRuntimeRoot(fullRoot);

        if (IsRuntimeDirectoryValid(dotnetDir, spec.Version))
        {
            string ver = GetInstalledRuntimeVersion(fullRoot);
            if (onStatus != null) onStatus(".NET " + (string.IsNullOrEmpty(ver) ? spec.Version : ver) + " 앱 전용 런타임이 이미 설치되어 있어 재사용합니다.");
            if (onProgress != null) onProgress(100);
            return new RuntimeProvisionResult
            {
                ReusedExisting = true,
                RuntimeDir = dotnetDir,
                InstalledVersion = string.IsNullOrEmpty(ver) ? spec.Version : ver,
                DownloadedPackages = 0,
                OfflinePackages = 0
            };
        }

        // Validate all package specs up-front before touching filesystem or network
        foreach (RuntimePackageSpec pkg in spec.Packages)
        {
            if (string.IsNullOrWhiteSpace(pkg.Name))
                throw new InvalidOperationException("런타임 패키지 이름이 비어 있습니다.");
            if (string.IsNullOrWhiteSpace(pkg.Sha512) || !Sha512Regex.IsMatch(pkg.Sha512.Trim()))
                throw new InvalidOperationException("런타임 패키지(" + pkg.Name + ")의 SHA-512 무결성 해시가 유효하지 않습니다.");
        }

        Directory.CreateDirectory(fullRoot);
        string token = Guid.NewGuid().ToString("N").Substring(0, 8);
        string workTemp = Path.Combine(Path.GetTempPath(), "pmt-dotnet-dl-" + token);
        string stagingDir = Path.Combine(fullRoot, "dotnet.staging-" + token);
        string prevDir = Path.Combine(fullRoot, "dotnet.prev-" + token);
        int downloadedCount = 0;
        int offlineCount = 0;

        Directory.CreateDirectory(workTemp);
        Directory.CreateDirectory(stagingDir);

        try
        {
            var verifiedZips = new List<string>();
            int totalPkgs = spec.Packages.Count;

            for (int i = 0; i < totalPkgs; i++)
            {
                ct.ThrowIfCancellationRequested();
                RuntimePackageSpec pkg = spec.Packages[i];
                string expectedSha512 = pkg.Sha512.Trim().ToLowerInvariant();
                string localCandidate = !string.IsNullOrWhiteSpace(localSearchDir)
                    ? Path.Combine(localSearchDir, pkg.Name)
                    : null;

                string zipToExtract;
                if (!string.IsNullOrEmpty(localCandidate) && File.Exists(localCandidate))
                {
                    if (onStatus != null) onStatus("로컬 .NET 런타임 패키지 검증 중: " + pkg.Name);
                    string actual = ComputeSha512Lower(localCandidate);
                    if (!string.Equals(actual, expectedSha512, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("로컬 런타임 패키지(" + pkg.Name + ")의 SHA-512 해시가 일치하지 않습니다.");
                    }
                    zipToExtract = localCandidate;
                    offlineCount++;
                }
                else
                {
                    if (!IsAllowedRuntimeUrl(pkg.Url, allowLocalHttp))
                    {
                        throw new InvalidOperationException("허용되지 않은 런타임 다운로드 도메인입니다: " + pkg.Url);
                    }

                    string destZip = Path.Combine(workTemp, pkg.Name);
                    if (onStatus != null) onStatus(".NET " + spec.Version + " 런타임 다운로드 중 (" + (i + 1) + "/" + totalPkgs + "): " + pkg.Name);
                    int pkgIndex = i;
                    DownloadWithRetry(pkg.Url, destZip, expectedSha512, delegate(int pct)
                    {
                        if (onProgress != null && pct >= 0)
                        {
                            int overall = (int)Math.Floor(((pkgIndex * 100.0) + pct) / (totalPkgs * 1.25));
                            onProgress(Math.Min(80, Math.Max(0, overall)));
                        }
                    }, ct);
                    zipToExtract = destZip;
                    downloadedCount++;
                }

                verifiedZips.Add(zipToExtract);
            }

            if (onStatus != null) onStatus(".NET " + spec.Version + " 앱 전용 런타임 압축 해제 및 검증 중...");
            if (onProgress != null) onProgress(85);

            foreach (string zipPath in verifiedZips)
            {
                ct.ThrowIfCancellationRequested();
                ExtractZipSafely(zipPath, stagingDir);
            }

            if (!IsRuntimeDirectoryValid(stagingDir, spec.Version))
            {
                throw new InvalidOperationException("압축 해제된 .NET 런타임에 필수 구성요소(hostfxr, Microsoft.NETCore.App, Microsoft.WindowsDesktop.App)가 누락되었습니다.");
            }

            if (onProgress != null) onProgress(95);

            // Atomic swap into <installRoot>\dotnet
            bool hadExisting = Directory.Exists(dotnetDir);
            if (hadExisting)
            {
                MoveDirectoryWithRetry(dotnetDir, prevDir);
            }

            try
            {
                MoveDirectoryWithRetry(stagingDir, dotnetDir);
            }
            catch
            {
                if (hadExisting && Directory.Exists(prevDir) && !Directory.Exists(dotnetDir))
                {
                    try { MoveDirectoryWithRetry(prevDir, dotnetDir); } catch { }
                }
                throw;
            }

            if (Directory.Exists(prevDir))
            {
                try { Directory.Delete(prevDir, true); } catch { }
            }

            string installedVer = GetInstalledRuntimeVersion(fullRoot);
            if (onStatus != null) onStatus(".NET " + (string.IsNullOrEmpty(installedVer) ? spec.Version : installedVer) + " 앱 전용 런타임 설치 완료.");
            if (onProgress != null) onProgress(100);

            return new RuntimeProvisionResult
            {
                ReusedExisting = false,
                RuntimeDir = dotnetDir,
                InstalledVersion = string.IsNullOrEmpty(installedVer) ? spec.Version : installedVer,
                DownloadedPackages = downloadedCount,
                OfflinePackages = offlineCount
            };
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, true); } catch { }
            }
            if (Directory.Exists(workTemp))
            {
                try { Directory.Delete(workTemp, true); } catch { }
            }
        }
    }

    public static string ComputeSha512Lower(string filePath)
    {
        using (var sha = SHA512.Create())
        using (var fs = File.OpenRead(filePath))
        {
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(128);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }

    private static void DownloadWithRetry(string url, string destinationPath, string expectedSha512, Action<int> onPct, CancellationToken ct)
    {
#if !NET
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
        Exception lastError = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 1) Thread.Sleep(1500);
            if (File.Exists(destinationPath))
            {
                try { File.Delete(destinationPath); } catch { }
            }

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "PDFMathTranslate-Desktop-RuntimeProvisioner/" + EngineManager.DefaultAppVersion;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 60000;
                req.AllowAutoRedirect = true;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var inStream = resp.GetResponseStream())
                using (var outStream = File.Create(destinationPath))
                {
                    long total = resp.ContentLength;
                    byte[] buf = new byte[131072];
                    long done = 0;
                    int lastPct = -1;
                    int read;
                    while ((read = inStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        outStream.Write(buf, 0, read);
                        done += read;
                        if (total > 0 && onPct != null)
                        {
                            int pct = (int)Math.Floor((done * 100.0) / total);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                onPct(pct);
                            }
                        }
                    }
                }

                string actualSha = ComputeSha512Lower(destinationPath);
                if (!string.Equals(actualSha, expectedSha512, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(destinationPath); } catch { }
                    throw new InvalidOperationException("다운로드한 .NET 런타임 파일의 SHA-512 해시가 일치하지 않습니다. (예상: " + expectedSha512 + ", 실제: " + actualSha + ")");
                }
                return;
            }
            catch (OperationCanceledException)
            {
                if (File.Exists(destinationPath)) { try { File.Delete(destinationPath); } catch { } }
                throw;
            }
            catch (InvalidOperationException ex)
            {
                // Hash mismatch -> fail immediately, do not retry silently forever unless transient; still stop on mismatch
                lastError = ex;
                if (ex.Message.Contains("SHA-512")) throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (File.Exists(destinationPath)) { try { File.Delete(destinationPath); } catch { } }
            }
        }

        throw new InvalidOperationException(".NET 런타임 다운로드에 실패했습니다: " + (lastError != null ? lastError.Message : "알 수 없는 오류"), lastError);
    }

    private static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        string fullDest = Path.GetFullPath(destinationDir).TrimEnd('\\') + "\\";
        Directory.CreateDirectory(fullDest);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName;
                if (string.IsNullOrEmpty(name)) continue;
                if (UnsafeZipRegex.IsMatch(name))
                    throw new InvalidOperationException("런타임 ZIP에 허용되지 않는 경로 항목이 있습니다: " + name);

                string targetPath = Path.GetFullPath(Path.Combine(fullDest, name.Replace('/', '\\')));
                if (!targetPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("런타임 ZIP 경로 탈출이 차단되었습니다: " + name);

                if (name.EndsWith("/"))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                string parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (File.Exists(targetPath))
                {
                    FileAttributes attrs = File.GetAttributes(targetPath);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("심볼릭 링크 대상 덮어쓰기가 차단되었습니다: " + targetPath);
                }
                entry.ExtractToFile(targetPath, true);
            }
        }
    }

    private static void MoveDirectoryWithRetry(string source, string destination)
    {
        for (int attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch
            {
                if (attempt == 10) throw;
                Thread.Sleep(150);
            }
        }
    }

    private static string GetStr(Dictionary<string, object> dict, string key, string fallback)
    {
        object v;
        if (dict != null && dict.TryGetValue(key, out v) && v != null)
        {
            string s = Convert.ToString(v);
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        return fallback;
    }

    private static long GetLong(Dictionary<string, object> dict, string key, long fallback)
    {
        object v;
        if (dict != null && dict.TryGetValue(key, out v) && v != null)
        {
            try { return Convert.ToInt64(v); } catch { }
        }
        return fallback;
    }
}
