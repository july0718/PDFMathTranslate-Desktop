using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#if !NET
using System.Web.Script.Serialization;
#endif

public sealed class AppUpdateRelease
{
    public string InstalledVersion { get; set; }
    public string LatestVersion { get; set; }
    public string PreviousVersion { get; set; }
    public string PublishedAt { get; set; }
    public string ReleaseNotes { get; set; }
    public string HtmlUrl { get; set; }
    public string AssetName { get; set; }
    public string DownloadUrl { get; set; }
    public string Sha256 { get; set; }
    public long SizeBytes { get; set; }
    public bool HasUpdate { get; set; }
    public bool FromCache { get; set; }
    public string CheckedAt { get; set; }
    public string ErrorMessage { get; set; }

    public string DisplaySize
    {
        get
        {
            if (SizeBytes <= 0) return "알 수 없음";
            if (SizeBytes < 1024 * 1024) return string.Format("{0:N1} KB", SizeBytes / 1024.0);
            return string.Format("{0:N2} MB", SizeBytes / (1024.0 * 1024.0));
        }
    }
}

public sealed class StagedAppUpdate
{
    public string TargetVersion { get; set; }
    public string StagingDir { get; set; }
    public string ZipPath { get; set; }
    public string VerifiedSha256 { get; set; }
}

public sealed class AppUpdateManager
{
    private const long MaxExtractedBytes = 100L * 1024L * 1024L;
    private static readonly Regex UnsafeZipRegex = new Regex(
        @"[\\:\x00-\x1f<>""|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|(^|/)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] AllowedDownloadHosts = new[]
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    private readonly string rootDir;
    private readonly string desktopRepo;
    private readonly string installedVersion;
    private readonly string apiBaseUrl;
    private readonly bool allowLocalHttp;
    private readonly string cacheFile;
    private readonly string stagingRoot;
    private readonly string runnerRoot;

    public string InstalledVersion { get { return installedVersion; } }
    public string DesktopRepo { get { return desktopRepo; } }

    public AppUpdateManager(string rootDir, string installedVersion, string desktopRepo)
        : this(rootDir, installedVersion, desktopRepo, "https://api.github.com", false) { }

    public AppUpdateManager(string rootDir, string installedVersion, string desktopRepo, string apiBaseUrl, bool allowLocalHttp)
    {
        this.rootDir = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        this.installedVersion = UpdateCoordinator.NormalizeVersion(installedVersion);
        this.desktopRepo = string.IsNullOrWhiteSpace(desktopRepo) ? EngineManager.DefaultDesktopRepo : desktopRepo;
        this.apiBaseUrl = (apiBaseUrl ?? "https://api.github.com").TrimEnd('/');
        this.allowLocalHttp = allowLocalHttp;
        this.cacheFile = Path.Combine(this.rootDir, @"updates\app\cache\latest-release.json");
        this.stagingRoot = Path.Combine(this.rootDir, @"updates\app\staging");
        this.runnerRoot = Path.Combine(this.rootDir, @"updates\app\runner");
    }

    public string GetPreviousBackupDir(out string previousVersion)
    {
        previousVersion = "";
        string backupsRoot = UpdateCoordinator.GetAppBackupsRoot(rootDir);
        if (!Directory.Exists(backupsRoot)) return null;

        // Check receipt previousAppVersion first
        string receiptPath = Path.Combine(rootDir, "desktop-install.json");
        if (File.Exists(receiptPath))
        {
            try
            {
                var dict = DeserializeDict(File.ReadAllText(receiptPath, Encoding.UTF8));
                string prev = GetStr(dict, "previousAppVersion");
                if (!string.IsNullOrEmpty(prev))
                {
                    string candidate = Path.Combine(backupsRoot, "v" + UpdateCoordinator.NormalizeVersion(prev));
                    if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "PDFMathTranslate-Desktop.exe")))
                    {
                        previousVersion = "v" + UpdateCoordinator.NormalizeVersion(prev);
                        return candidate;
                    }
                }
            }
            catch { }
        }

        // Fallback: latest backup directory with PDFMathTranslate-Desktop.exe
        string bestDir = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (var dir in Directory.GetDirectories(backupsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "PDFMathTranslate-Desktop.exe"))) continue;
            DateTime t = Directory.GetLastWriteTimeUtc(dir);
            if (t > bestTime)
            {
                bestTime = t;
                bestDir = dir;
                previousVersion = Path.GetFileName(dir);
            }
        }
        return bestDir;
    }

    public string RecoverInterruptedUpdateIfNeeded()
    {
        var state = UpdateCoordinator.ReadState(rootDir);
        if (state == null) return null;
        if (state.State != "Replacing" && state.State != "Verifying") return null;

        // Only recover if no Updater holds the update lock
        using (var lockHandle = UpdateLock.TryAcquire(rootDir, 0))
        {
            if (lockHandle == null) return null;
            UpdateCoordinator.LogAppUpdate(rootDir, "미완료 앱 업데이트 트랜잭션 감지 (상태: " + state.State + "), 백업에서 복구 시도: " + state.BackupDir);
            if (!string.IsNullOrEmpty(state.BackupDir) && Directory.Exists(state.BackupDir))
            {
                try
                {
                    foreach (var name in UpdateCoordinator.ExplicitAppFiles)
                    {
                        if (string.Equals(name, "PDFMathTranslate-Desktop.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        string src = Path.Combine(state.BackupDir, name);
                        if (File.Exists(src)) UpdateCoordinator.CopyFileWithRetry(src, Path.Combine(rootDir, name));
                    }
                    string bakReceipt = Path.Combine(state.BackupDir, "desktop-install.json");
                    if (File.Exists(bakReceipt)) UpdateCoordinator.CopyFileWithRetry(bakReceipt, Path.Combine(rootDir, "desktop-install.json"));
                    state.State = "RolledBack";
                    state.ErrorMessage = "이전 업데이트가 중단되어 백업(" + state.FromVersion + ")으로 자동 복구되었습니다.";
                    UpdateCoordinator.WriteState(rootDir, state);
                    UpdateCoordinator.LogAppUpdate(rootDir, "미완료 트랜잭션 복구 완료.");
                    return state.ErrorMessage;
                }
                catch (Exception ex)
                {
                    state.State = "Failed";
                    state.ErrorMessage = "미완료 업데이트 복구 실패: " + ex.Message + " (백업 위치: " + state.BackupDir + ")";
                    UpdateCoordinator.WriteState(rootDir, state);
                    UpdateCoordinator.LogAppUpdate(rootDir, state.ErrorMessage);
                    return state.ErrorMessage;
                }
            }
            state.State = "Failed";
            state.ErrorMessage = "미완료 업데이트 상태가 감지되었으나 백업 폴더를 찾을 수 없습니다.";
            UpdateCoordinator.WriteState(rootDir, state);
            return state.ErrorMessage;
        }
    }

    public AppUpdateRelease CheckForUpdates(bool forceRefresh)
    {
        string prevVer;
        GetPreviousBackupDir(out prevVer);

        if (!forceRefresh)
        {
            var cached = TryReadCache(TimeSpan.FromHours(24), prevVer);
            if (cached != null) return cached;
        }

        try
        {
            EnableTls12();
            string url = apiBaseUrl + "/repos/" + desktopRepo + "/releases?per_page=10";
            string json = HttpGetString(url, 15000);
            var rawList = JsonCompat.DeserializeArray(json, 8 * 1024 * 1024);
            if (rawList == null) throw new InvalidOperationException("GitHub Releases 응답을 해석할 수 없습니다.");

            Dictionary<string, object> chosenRel = null;
            Dictionary<string, object> chosenZip = null;
            Dictionary<string, object> chosenShaAsset = null;

            foreach (var item in rawList)
            {
                var rel = item as Dictionary<string, object>;
                if (rel == null) continue;
                if (GetBool(rel, "draft") || GetBool(rel, "prerelease")) continue;

                var assets = rel.ContainsKey("assets") ? rel["assets"] as object[] : null;
                Dictionary<string, object> zipAsset, shaAsset;
                SelectDesktopWindowsAssets(assets, out zipAsset, out shaAsset);
                if (zipAsset != null)
                {
                    chosenRel = rel;
                    chosenZip = zipAsset;
                    chosenShaAsset = shaAsset;
                    break;
                }
            }

            if (chosenRel == null || chosenZip == null)
            {
                return new AppUpdateRelease
                {
                    InstalledVersion = "v" + installedVersion,
                    PreviousVersion = prevVer,
                    HtmlUrl = "https://github.com/" + desktopRepo + "/releases",
                    HasUpdate = false,
                    CheckedAt = DateTime.UtcNow.ToString("O"),
                    ErrorMessage = "호환 가능한 Windows x64 데스크톱 앱 배포 ZIP을 찾지 못했습니다."
                };
            }

            string latestTag = GetStr(chosenRel, "tag_name");
            string sha256 = ParseSha256(GetStr(chosenZip, "digest"));
            if (string.IsNullOrEmpty(sha256) && chosenShaAsset != null)
            {
                string shaUrl = GetStr(chosenShaAsset, "browser_download_url");
                if (IsAllowedDownloadUrl(shaUrl))
                {
                    try { sha256 = ParseSha256FromChecksumFile(HttpGetString(shaUrl, 10000)); }
                    catch { }
                }
            }

            bool hasUpdate = UpdateCoordinator.CompareSemver(latestTag, installedVersion) > 0;
            var result = new AppUpdateRelease
            {
                InstalledVersion = "v" + installedVersion,
                LatestVersion = latestTag,
                PreviousVersion = prevVer,
                PublishedAt = GetStr(chosenRel, "published_at"),
                ReleaseNotes = GetStr(chosenRel, "body"),
                HtmlUrl = GetStr(chosenRel, "html_url"),
                AssetName = GetStr(chosenZip, "name"),
                DownloadUrl = GetStr(chosenZip, "browser_download_url"),
                Sha256 = sha256,
                SizeBytes = GetLong(chosenZip, "size"),
                HasUpdate = hasUpdate,
                FromCache = false,
                CheckedAt = DateTime.UtcNow.ToString("O")
            };
            WriteCache(result);
            return result;
        }
        catch (Exception ex)
        {
            var stale = TryReadCache(TimeSpan.FromDays(365), prevVer);
            if (stale != null)
            {
                stale.ErrorMessage = FormatApiError(ex) + " (캐시된 이전 조회 결과를 표시합니다.)";
                return stale;
            }
            return new AppUpdateRelease
            {
                InstalledVersion = "v" + installedVersion,
                PreviousVersion = prevVer,
                HtmlUrl = "https://github.com/" + desktopRepo + "/releases/latest",
                HasUpdate = false,
                CheckedAt = DateTime.UtcNow.ToString("O"),
                ErrorMessage = FormatApiError(ex)
            };
        }
    }

    public static void SelectDesktopWindowsAssets(object[] assets, out Dictionary<string, object> zipAsset, out Dictionary<string, object> shaAsset)
    {
        zipAsset = null;
        shaAsset = null;
        if (assets == null) return;

        foreach (var item in assets)
        {
            var a = item as Dictionary<string, object>;
            if (a == null) continue;
            string name = GetStr(a, "name");
            if (string.IsNullOrEmpty(name)) continue;
            string lower = name.ToLowerInvariant();
            if (lower.StartsWith("source code")) continue;
            if (Regex.IsMatch(name, @"^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$", RegexOptions.IgnoreCase))
            {
                zipAsset = a;
                break;
            }
        }
        if (zipAsset != null)
        {
            string expectedShaName = GetStr(zipAsset, "name") + ".sha256";
            foreach (var item in assets)
            {
                var a = item as Dictionary<string, object>;
                if (a == null) continue;
                if (string.Equals(GetStr(a, "name"), expectedShaName, StringComparison.OrdinalIgnoreCase))
                {
                    shaAsset = a;
                    break;
                }
            }
        }
    }

    public bool IsAllowedDownloadUrl(string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
        if (allowLocalHttp && uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "127.0.0.1" || uri.Host == "localhost"))
            return true;
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        string host = uri.Host.ToLowerInvariant();
        foreach (var allowed in AllowedDownloadHosts)
            if (host == allowed || host.EndsWith("." + allowed)) return true;
        return false;
    }

    public StagedAppUpdate DownloadAndStageUpdate(AppUpdateRelease release, Action<string> status, Action<int> progress, CancellationToken cancel)
    {
        if (release == null) throw new ArgumentNullException("release");
        if (UpdateCoordinator.CompareSemver(release.LatestVersion, installedVersion) <= 0)
            throw new InvalidOperationException("현재 버전(" + release.InstalledVersion + ")과 같거나 이전 버전(" + release.LatestVersion + ")으로는 자동 업데이트할 수 없습니다.");
        if (!IsAllowedDownloadUrl(release.DownloadUrl))
            throw new InvalidOperationException("허용되지 않은 다운로드 URL입니다: " + release.DownloadUrl);
        string expectedSha = ParseSha256(release.Sha256);
        if (string.IsNullOrEmpty(expectedSha))
            throw new InvalidOperationException("신뢰 가능한 SHA-256 무결성 검증 정보가 없어 업데이트를 중단합니다.");

        // Disk space check (at least 50 MB or 3x archive size)
        long requiredBytes = Math.Max(50L * 1024L * 1024L, release.SizeBytes * 3L);
        var drive = new DriveInfo(Path.GetPathRoot(rootDir));
        if (drive.AvailableFreeSpace < requiredBytes)
            throw new InvalidOperationException("업데이트에 필요한 디스크 여유 공간이 부족합니다.");

        Directory.CreateDirectory(stagingRoot);
        string stageDir = Path.Combine(stagingRoot, "v-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        Directory.CreateDirectory(stageDir);
        string zipPath = Path.Combine(stageDir, string.IsNullOrEmpty(release.AssetName) ? "update.zip" : release.AssetName);
        string extractDir = Path.Combine(stageDir, "extracted");
        Directory.CreateDirectory(extractDir);

        try
        {
            if (status != null) status("신규 데스크톱 앱 다운로드 중: " + release.LatestVersion);
            DownloadFileWithRetry(release.DownloadUrl, zipPath, release.SizeBytes, expectedSha, progress, cancel);

            cancel.ThrowIfCancellationRequested();
            if (status != null) status("SHA-256 무결성 검증 통과. 안전한 압축 해제 중...");
            ExtractAppZipSafely(zipPath, extractDir);

            if (status != null) status("신규 앱 필수 파일 및 버전 검증 중...");
            ValidateStagedAppDirectory(extractDir, release.LatestVersion);

            if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch { }
            UpdateCoordinator.LogAppUpdate(rootDir, "앱 업데이트 스테이징 완료: " + release.LatestVersion + " (SHA-256: " + expectedSha + ")");
            return new StagedAppUpdate
            {
                TargetVersion = release.LatestVersion,
                StagingDir = extractDir,
                ZipPath = zipPath,
                VerifiedSha256 = expectedSha
            };
        }
        catch
        {
            if (Directory.Exists(stageDir)) try { Directory.Delete(stageDir, true); } catch { }
            throw;
        }
    }

    public Process LaunchUpdaterForStagedUpdate(StagedAppUpdate staged, int parentPid, string customVerifyArgs)
    {
        if (staged == null || !Directory.Exists(staged.StagingDir))
            throw new InvalidOperationException("스테이징된 업데이트 폴더를 찾을 수 없습니다.");

        string updaterSource = Path.Combine(staged.StagingDir, "PDFMathTranslate-Updater.exe");
        if (!File.Exists(updaterSource)) updaterSource = Path.Combine(rootDir, "PDFMathTranslate-Updater.exe");
        if (!File.Exists(updaterSource))
            throw new FileNotFoundException("업데이트 실행기(PDFMathTranslate-Updater.exe)를 찾을 수 없습니다.");

        Directory.CreateDirectory(runnerRoot);
        CleanupOldRunners();
        string runnerCopy = Path.Combine(runnerRoot, "PDFMathTranslate-Updater-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
        File.Copy(updaterSource, runnerCopy, true);

        string args = string.Format(
            "--install-root \"{0}\" --staging-dir \"{1}\" --target-version \"{2}\" --from-version \"{3}\" --parent-pid {4}{5}",
            rootDir,
            staged.StagingDir,
            UpdateCoordinator.NormalizeVersion(staged.TargetVersion),
            installedVersion,
            parentPid,
            string.IsNullOrEmpty(customVerifyArgs) ? "" : " " + customVerifyArgs);

        UpdateCoordinator.LogAppUpdate(rootDir, "독립 업데이트 실행기 시작: " + runnerCopy);
        return Process.Start(new ProcessStartInfo(runnerCopy, args)
        {
            UseShellExecute = false,
            WorkingDirectory = runnerRoot,
            CreateNoWindow = true
        });
    }

    public Process LaunchUpdaterForRollback(string backupDir, string backupVersion, int parentPid)
    {
        return LaunchUpdaterForRollback(backupDir, backupVersion, parentPid, null);
    }

    public Process LaunchUpdaterForRollback(string backupDir, string backupVersion, int parentPid, string extraArgs)
    {
        if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir))
            throw new InvalidOperationException("복구할 이전 버전 백업 폴더를 찾을 수 없습니다.");
        string updaterSource = Path.Combine(rootDir, "PDFMathTranslate-Updater.exe");
        if (!File.Exists(updaterSource)) updaterSource = Path.Combine(backupDir, "PDFMathTranslate-Updater.exe");
        if (!File.Exists(updaterSource))
            throw new FileNotFoundException("업데이트 실행기(PDFMathTranslate-Updater.exe)를 찾을 수 없습니다.");

        Directory.CreateDirectory(runnerRoot);
        CleanupOldRunners();
        string runnerCopy = Path.Combine(runnerRoot, "PDFMathTranslate-Updater-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
        File.Copy(updaterSource, runnerCopy, true);

        string args = string.Format(
            "--rollback --install-root \"{0}\" --backup-dir \"{1}\" --target-version \"{2}\" --from-version \"{3}\" --parent-pid {4}",
            rootDir,
            backupDir,
            UpdateCoordinator.NormalizeVersion(backupVersion),
            installedVersion,
            parentPid);
        if (!string.IsNullOrWhiteSpace(extraArgs))
            args += " " + extraArgs;

        UpdateCoordinator.LogAppUpdate(rootDir, "이전 버전 수동 복구 실행기 시작: " + backupVersion);
        return Process.Start(new ProcessStartInfo(runnerCopy, args)
        {
            UseShellExecute = false,
            WorkingDirectory = runnerRoot,
            CreateNoWindow = true
        });
    }

    private void CleanupOldRunners()
    {
        try
        {
            foreach (var f in Directory.GetFiles(runnerRoot, "PDFMathTranslate-Updater-*.exe"))
                try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private void DownloadFileWithRetry(string url, string destPath, long expectedSize, string expectedSha256, Action<int> progress, CancellationToken cancel)
    {
        EnableTls12();
        const int maxAttempts = 3;
        Exception lastError = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            if (attempt > 1) Thread.Sleep(2000);
            if (File.Exists(destPath)) File.Delete(destPath);
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "PDFMathTranslate-Desktop/" + installedVersion;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 60000;
                req.AllowAutoRedirect = true;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var inStream = resp.GetResponseStream())
                using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long total = resp.ContentLength > 0 ? resp.ContentLength : expectedSize;
                    byte[] buf = new byte[65536];
                    long downloaded = 0;
                    int read;
                    while ((read = inStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        outStream.Write(buf, 0, read);
                        downloaded += read;
                        if (progress != null && total > 0)
                            progress((int)Math.Min(100, (downloaded * 100L) / total));
                    }
                }

                long actualSize = new FileInfo(destPath).Length;
                if (expectedSize > 0 && actualSize != expectedSize)
                {
                    File.Delete(destPath);
                    throw new InvalidOperationException("다운로드 파일 크기가 일치하지 않습니다 (예상: " + expectedSize + ", 실제: " + actualSize + ").");
                }

                string actualSha = EngineManager.ComputeSha256(destPath);
                if (!string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(destPath);
                    throw new InvalidOperationException("SHA-256 무결성 검증 실패 (예상: " + expectedSha256 + ", 실제: " + actualSha + ").");
                }
                return;
            }
            catch (OperationCanceledException)
            {
                if (File.Exists(destPath)) try { File.Delete(destPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (File.Exists(destPath)) try { File.Delete(destPath); } catch { }
            }
        }
        throw new InvalidOperationException("앱 업데이트 다운로드 실패: " + (lastError != null ? lastError.Message : "알 수 없는 오류"), lastError);
    }

    public static void ExtractAppZipSafely(string zipPath, string destinationDir)
    {
        UpdateCoordinator.AssertNotReparsePoint(destinationDir);
        string destFull = Path.GetFullPath(destinationDir).TrimEnd('\\') + "\\";
        long totalBytes = 0;

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName;
                if (string.IsNullOrEmpty(name) || UnsafeZipRegex.IsMatch(name))
                    throw new InvalidOperationException("ZIP에 안전하지 않은 경로 또는 예약 파일명이 포함되어 있습니다: " + name);
                if (name.EndsWith("/")) continue;

                totalBytes += entry.Length;
                if (totalBytes > MaxExtractedBytes)
                    throw new InvalidOperationException("ZIP 압축 해제 용량이 허용 한도(100 MB)를 초과합니다.");

                string target = Path.GetFullPath(Path.Combine(destinationDir, name.Replace('/', '\\')));
                if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("ZIP 경로 탈출 시도가 감지되었습니다: " + name);

                string targetDir = Path.GetDirectoryName(target);
                Directory.CreateDirectory(targetDir);
                UpdateCoordinator.AssertNotReparsePoint(targetDir);
                entry.ExtractToFile(target, false);
            }
        }
    }

    public static void ValidateStagedAppDirectory(string extractDir, string expectedVersion)
    {
        foreach (var req in UpdateCoordinator.RequiredAppFiles)
        {
            if (!File.Exists(Path.Combine(extractDir, req)))
                throw new InvalidOperationException("신규 앱 배포본에 필수 파일이 누락되었습니다: " + req);
        }
        string manifestPath = Path.Combine(extractDir, "engine-manifest.json");
        var manifest = DeserializeDict(File.ReadAllText(manifestPath, Encoding.UTF8));
        string manifestVer = GetStr(manifest, "desktopAppVersion");
        if (string.IsNullOrEmpty(manifestVer) || UpdateCoordinator.CompareSemver(manifestVer, expectedVersion) != 0)
            throw new InvalidOperationException("배포본 매니페스트 버전(" + manifestVer + ")이 목표 버전(" + expectedVersion + ")과 일치하지 않습니다.");

        var fvi = FileVersionInfo.GetVersionInfo(Path.Combine(extractDir, "PDFMathTranslate-Desktop.exe"));
        if (!string.IsNullOrEmpty(fvi.FileVersion) && UpdateCoordinator.CompareSemver(fvi.FileVersion, expectedVersion) != 0)
            throw new InvalidOperationException("신규 EXE 버전(" + fvi.FileVersion + ")이 목표 버전(" + expectedVersion + ")과 일치하지 않습니다.");

        string appFilesPath = Path.Combine(extractDir, PackageManifest.ManifestFileName);
        if (File.Exists(appFilesPath))
        {
            string pkgErr;
            if (!PackageManifest.VerifyDirectory(extractDir, out pkgErr))
                throw new InvalidOperationException("v2 패키지 무결성 검증 실패: " + pkgErr);
        }
    }

    public static string ParseSha256(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7).Trim();
        return Regex.IsMatch(s, "^[0-9a-fA-F]{64}$") ? s.ToUpperInvariant() : null;
    }

    public static string ParseSha256FromChecksumFile(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var m = Regex.Match(content.Trim(), @"^([0-9a-fA-F]{64})\b");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    private AppUpdateRelease TryReadCache(TimeSpan maxAge, string prevVer)
    {
        if (!File.Exists(cacheFile)) return null;
        try
        {
            var dict = DeserializeDict(File.ReadAllText(cacheFile, Encoding.UTF8));
            if (dict == null) return null;
            DateTime dt;
            if (!DateTime.TryParse(GetStr(dict, "checkedAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out dt))
                return null;
            if (DateTime.UtcNow - dt > maxAge) return null;
            string latest = GetStr(dict, "latestVersion");
            return new AppUpdateRelease
            {
                InstalledVersion = "v" + installedVersion,
                LatestVersion = latest,
                PreviousVersion = prevVer,
                PublishedAt = GetStr(dict, "publishedAt"),
                ReleaseNotes = GetStr(dict, "releaseNotes"),
                HtmlUrl = GetStr(dict, "htmlUrl"),
                AssetName = GetStr(dict, "assetName"),
                DownloadUrl = GetStr(dict, "downloadUrl"),
                Sha256 = GetStr(dict, "sha256"),
                SizeBytes = GetLong(dict, "sizeBytes"),
                HasUpdate = UpdateCoordinator.CompareSemver(latest, installedVersion) > 0,
                FromCache = true,
                CheckedAt = dt.ToString("O")
            };
        }
        catch { return null; }
    }

    private void WriteCache(AppUpdateRelease r)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
            var payload = new Dictionary<string, object>
            {
                { "checkedAt", r.CheckedAt },
                { "latestVersion", r.LatestVersion ?? "" },
                { "publishedAt", r.PublishedAt ?? "" },
                { "releaseNotes", r.ReleaseNotes ?? "" },
                { "htmlUrl", r.HtmlUrl ?? "" },
                { "assetName", r.AssetName ?? "" },
                { "downloadUrl", r.DownloadUrl ?? "" },
                { "sha256", r.Sha256 ?? "" },
                { "sizeBytes", r.SizeBytes }
            };
            File.WriteAllText(cacheFile, JsonCompat.Serialize(payload, 4 * 1024 * 1024), Encoding.UTF8);
        }
        catch { }
    }

    private string HttpGetString(string url, int timeoutMs)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "PDFMathTranslate-Desktop/" + installedVersion;
        req.Accept = "application/vnd.github+json";
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var stream = resp.GetResponseStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            return reader.ReadToEnd();
    }

    private static string FormatApiError(Exception ex)
    {
        var webEx = ex as WebException;
        if (webEx != null && webEx.Response is HttpWebResponse)
        {
            var resp = (HttpWebResponse)webEx.Response;
            if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429)
                return "GitHub API 요청 제한에 도달했습니다. 잠시 후 다시 시도해 주세요.";
            return "GitHub API 오류 (HTTP " + (int)resp.StatusCode + ")";
        }
        return "업데이트 서버에 연결할 수 없습니다: " + ex.Message;
    }

    private static void EnableTls12()
    {
#if !NET
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
    }

    private static Dictionary<string, object> DeserializeDict(string json)
    {
        return JsonCompat.DeserializeDictionary(json, 8 * 1024 * 1024);
    }

    private static string GetStr(Dictionary<string, object> d, string k)
    {
        object v; return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
    }

    private static long GetLong(Dictionary<string, object> d, string k)
    {
        object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToInt64(v); } catch { } return 0;
    }

    private static bool GetBool(Dictionary<string, object> d, string k)
    {
        object v; return d != null && d.TryGetValue(k, out v) && v != null && Convert.ToBoolean(v);
    }
}
