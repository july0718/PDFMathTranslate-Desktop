using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#if !NET
using System.Web.Script.Serialization;
#endif

public enum CompatibilityStatus
{
    Compatible,
    Unverified,
    Incompatible
}

public sealed class EngineReleaseInfo
{
    public string Tag { get; set; }
    public string BabelDocVersion { get; set; }
    public string PublishedAt { get; set; }
    public string ReleaseNotes { get; set; }
    public string HtmlUrl { get; set; }
    public string AssetName { get; set; }
    public string DownloadUrl { get; set; }
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; }
    public bool IsPrerelease { get; set; }
    public bool IsDraft { get; set; }
    public CompatibilityStatus Compatibility { get; set; }

    public string DisplaySize
    {
        get
        {
            if (SizeBytes <= 0) return "알 수 없음";
            return string.Format("{0:N1} MB", SizeBytes / (1024.0 * 1024.0));
        }
    }

    public string CompatibilityLabel
    {
        get
        {
            switch (Compatibility)
            {
                case CompatibilityStatus.Compatible: return "검증 완료 (Compatible)";
                case CompatibilityStatus.Incompatible: return "비호환 (Incompatible)";
                default: return "미검증 (Unverified)";
            }
        }
    }

    public override string ToString()
    {
        string babel = string.IsNullOrEmpty(BabelDocVersion) ? "" : " / BabelDOC " + BabelDocVersion;
        return Tag + babel + " [" + CompatibilityLabel + "]";
    }
}

public sealed class AppReleaseInfo
{
    public string CurrentVersion { get; set; }
    public string LatestVersion { get; set; }
    public string PublishedAt { get; set; }
    public string ReleaseNotes { get; set; }
    public string HtmlUrl { get; set; }
    public bool HasUpdate { get; set; }
    public string CheckedAt { get; set; }
    public string ErrorMessage { get; set; }
}

public sealed class InstalledEngineInfo
{
    public string Tag { get; set; }
    public string BabelDocVersion { get; set; }
    public string ExePath { get; set; }
    public string VersionDir { get; set; }
    public string PreviousTag { get; set; }
    public string PreviousExePath { get; set; }
    public CompatibilityStatus Compatibility { get; set; }
    public bool IsLegacyLayout { get; set; }
}

public sealed class UpdateCheckResult
{
    public EngineReleaseInfo Stable { get; set; }
    public EngineReleaseInfo Latest { get; set; }
    public List<EngineReleaseInfo> AvailableReleases { get; set; }
    public string CheckedAt { get; set; }
    public bool FromCache { get; set; }
    public bool HasNewerVersion { get; set; }
    public string ErrorMessage { get; set; }
}

public sealed class EngineManager
{
    public const string DefaultAppVersion = "2.0.0";
    public const string DefaultDesktopRepo = "july0718/PDFMathTranslate-Desktop";
    public const string DefaultEngineRepo = "PDFMathTranslate-next/PDFMathTranslate-next";
    public const string DefaultStableTag = "v2.10.2";
    public const string DefaultStableBabelDoc = "v0.7.1";
    public const string DefaultStableAsset = "pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip";
    public const string DefaultStableUrl = "https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/download/v2.10.2/pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip";
    public const string DefaultStableSha256 = "7AC1811B0F82078A86BCCE88E185EFFF75FC55A3752C7F9C015186E5214B3C0B";
    public const long DefaultStableSize = 607049119;

    private static readonly Regex UnsafeZipRegex = new Regex(
        @"[\\:\x00-\x1f<>""|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|/(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BabelDocRegex = new Regex(
        @"BabelDOC[-_](v?\d+(?:\.\d+)*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string rootDir;
    private readonly string runtimeDir;
    private readonly string versionsDir;
    private readonly string activeFile;
    private readonly string updatesDir;
    private readonly string cacheFile;
    private readonly string appCacheFile;
    private readonly string logsDir;
    private readonly string manifestFile;
    private readonly string apiBaseUrl;

    public string DesktopAppVersion { get; private set; }
    public string DesktopRepo { get; private set; }
    public string EngineRepo { get; private set; }
    public EngineReleaseInfo StableEngine { get; private set; }
    private readonly Dictionary<string, CompatibilityStatus> knownCompatibility =
        new Dictionary<string, CompatibilityStatus>(StringComparer.OrdinalIgnoreCase);

    public EngineManager(string rootDir) : this(rootDir, "https://api.github.com") { }

    public EngineManager(string rootDir, string apiBaseUrl)
    {
        this.rootDir = Path.GetFullPath(rootDir);
        this.apiBaseUrl = (apiBaseUrl ?? "https://api.github.com").TrimEnd('/');
        this.runtimeDir = Path.Combine(this.rootDir, "runtime");
        this.versionsDir = Path.Combine(this.runtimeDir, "versions");
        this.activeFile = Path.Combine(this.runtimeDir, "active-engine.json");
        this.updatesDir = Path.Combine(this.rootDir, "updates");
        this.cacheFile = Path.Combine(this.updatesDir, "engine-release-cache.json");
        this.appCacheFile = Path.Combine(this.updatesDir, "app-release-cache.json");
        this.logsDir = Path.Combine(this.rootDir, "logs");
        this.manifestFile = Path.Combine(this.rootDir, "engine-manifest.json");

        LoadManifest();
    }

    private void LoadManifest()
    {
        DesktopAppVersion = DefaultAppVersion;
        DesktopRepo = DefaultDesktopRepo;
        EngineRepo = DefaultEngineRepo;
        StableEngine = new EngineReleaseInfo
        {
            Tag = DefaultStableTag,
            BabelDocVersion = DefaultStableBabelDoc,
            AssetName = DefaultStableAsset,
            DownloadUrl = DefaultStableUrl,
            Sha256 = DefaultStableSha256,
            SizeBytes = DefaultStableSize,
            PublishedAt = "2026-11-07T22:30:41Z",
            HtmlUrl = "https://github.com/" + DefaultEngineRepo + "/releases/tag/" + DefaultStableTag,
            Compatibility = CompatibilityStatus.Compatible
        };
        knownCompatibility[DefaultStableTag] = CompatibilityStatus.Compatible;

        if (!File.Exists(manifestFile)) return;
        try
        {
            var data = DeserializeDict(File.ReadAllText(manifestFile, Encoding.UTF8));
            if (data == null) return;
            string v = GetString(data, "desktopAppVersion");
            if (!string.IsNullOrEmpty(v)) DesktopAppVersion = v;
            string dr = GetString(data, "desktopRepo");
            if (!string.IsNullOrEmpty(dr)) DesktopRepo = dr;
            string er = GetString(data, "engineRepo");
            if (!string.IsNullOrEmpty(er)) EngineRepo = er;

            var stable = GetDict(data, "stableEngine");
            if (stable != null)
            {
                string tag = GetString(stable, "tag");
                if (!string.IsNullOrEmpty(tag)) StableEngine.Tag = tag;
                string babel = GetString(stable, "babelDocVersion");
                if (!string.IsNullOrEmpty(babel)) StableEngine.BabelDocVersion = babel;
                string asset = GetString(stable, "assetName");
                if (!string.IsNullOrEmpty(asset)) StableEngine.AssetName = asset;
                string url = GetString(stable, "downloadUrl");
                if (!string.IsNullOrEmpty(url)) StableEngine.DownloadUrl = url;
                string sha = GetString(stable, "sha256");
                if (!string.IsNullOrEmpty(sha)) StableEngine.Sha256 = sha.Trim().ToUpperInvariant();
                long sz = GetLong(stable, "sizeBytes");
                if (sz > 0) StableEngine.SizeBytes = sz;
                string pub = GetString(stable, "publishedAt");
                if (!string.IsNullOrEmpty(pub)) StableEngine.PublishedAt = pub;
                StableEngine.HtmlUrl = "https://github.com/" + EngineRepo + "/releases/tag/" + StableEngine.Tag;
                StableEngine.Compatibility = ParseCompatibility(GetString(stable, "compatibility"));
                knownCompatibility[StableEngine.Tag] = StableEngine.Compatibility;
            }

            var compatMap = GetDict(data, "knownCompatibility");
            if (compatMap != null)
            {
                foreach (var kv in compatMap)
                {
                    knownCompatibility[kv.Key] = ParseCompatibility(kv.Value as string);
                }
            }
        }
        catch { /* Fall back to built-in defaults if manifest is unreadable. */ }
    }

    public CompatibilityStatus GetCompatibility(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return CompatibilityStatus.Unverified;
        CompatibilityStatus status;
        if (knownCompatibility.TryGetValue(tag.Trim(), out status)) return status;
        return CompatibilityStatus.Unverified;
    }

    public InstalledEngineInfo GetInstalledEngine()
    {
        // 1. Check v1.1.0 active-engine.json first
        if (File.Exists(activeFile))
        {
            try
            {
                var data = DeserializeDict(File.ReadAllText(activeFile, Encoding.UTF8));
                if (data != null)
                {
                    string activeTag = GetString(data, "activeTag");
                    string activeExe = GetString(data, "activeExePath");
                    if (!string.IsNullOrEmpty(activeExe) && !Path.IsPathRooted(activeExe))
                        activeExe = Path.GetFullPath(Path.Combine(rootDir, activeExe));
                    if (!string.IsNullOrEmpty(activeExe) && File.Exists(activeExe))
                    {
                        string prevTag = GetString(data, "previousTag");
                        string prevExe = GetString(data, "previousExePath");
                        if (!string.IsNullOrEmpty(prevExe) && !Path.IsPathRooted(prevExe))
                            prevExe = Path.GetFullPath(Path.Combine(rootDir, prevExe));
                        if (!string.IsNullOrEmpty(prevExe) && !File.Exists(prevExe))
                        {
                            prevTag = null;
                            prevExe = null;
                        }
                        string dir = Path.GetDirectoryName(activeExe);
                        string detectedTag = activeTag;
                        string detectedBabel = GetString(data, "babelDocVersion");
                        if (string.IsNullOrEmpty(detectedTag) || string.IsNullOrEmpty(detectedBabel))
                        {
                            string t, b;
                            DetectVersionsFromDirectory(dir, out t, out b);
                            if (string.IsNullOrEmpty(detectedTag)) detectedTag = t;
                            if (string.IsNullOrEmpty(detectedBabel)) detectedBabel = b;
                        }
                        return new InstalledEngineInfo
                        {
                            Tag = string.IsNullOrEmpty(detectedTag) ? "알 수 없음" : detectedTag,
                            BabelDocVersion = string.IsNullOrEmpty(detectedBabel) ? "알 수 없음" : detectedBabel,
                            ExePath = activeExe,
                            VersionDir = dir,
                            PreviousTag = prevTag,
                            PreviousExePath = prevExe,
                            Compatibility = GetCompatibility(detectedTag),
                            IsLegacyLayout = false
                        };
                    }
                }
            }
            catch { }
        }

        // 2. Fallback to v1.0.0 legacy layout (runtime\pdf2zh\pdf2zh.exe)
        string legacyExe = Path.Combine(runtimeDir, @"pdf2zh\pdf2zh.exe");
        if (File.Exists(legacyExe))
        {
            string dir = Path.GetDirectoryName(legacyExe);
            string tag, babel;
            DetectVersionsFromDirectory(dir, out tag, out babel);
            return new InstalledEngineInfo
            {
                Tag = string.IsNullOrEmpty(tag) ? DefaultStableTag : tag,
                BabelDocVersion = string.IsNullOrEmpty(babel) ? DefaultStableBabelDoc : babel,
                ExePath = legacyExe,
                VersionDir = dir,
                Compatibility = GetCompatibility(string.IsNullOrEmpty(tag) ? DefaultStableTag : tag),
                IsLegacyLayout = true
            };
        }

        return new InstalledEngineInfo
        {
            Tag = "미설치",
            BabelDocVersion = "-",
            ExePath = legacyExe,
            VersionDir = Path.GetDirectoryName(legacyExe),
            Compatibility = CompatibilityStatus.Unverified,
            IsLegacyLayout = true
        };
    }

    public string GetActiveExePath()
    {
        return GetInstalledEngine().ExePath;
    }

    public List<string> GetInstalledVersionTags()
    {
        var list = new List<string>();
        if (Directory.Exists(versionsDir))
        {
            foreach (var dir in Directory.GetDirectories(versionsDir))
            {
                string exe = Path.Combine(dir, @"pdf2zh\pdf2zh.exe");
                if (File.Exists(exe)) list.Add(Path.GetFileName(dir));
            }
        }
        return list;
    }

    public static void DetectVersionsFromDirectory(string engineDir, out string pdf2zhTag, out string babelDocVersion)
    {
        pdf2zhTag = null;
        babelDocVersion = null;
        if (string.IsNullOrEmpty(engineDir) || !Directory.Exists(engineDir)) return;
        string sp = Path.Combine(engineDir, "site-packages");
        if (!Directory.Exists(sp)) return;

        foreach (var d in Directory.GetDirectories(sp, "pdf2zh_next-*.dist-info"))
        {
            string meta = Path.Combine(d, "METADATA");
            string ver = ReadMetadataVersion(meta);
            if (!string.IsNullOrEmpty(ver)) { pdf2zhTag = ver.StartsWith("v") ? ver : "v" + ver; break; }
        }
        foreach (var d in Directory.GetDirectories(sp, "babeldoc-*.dist-info"))
        {
            string meta = Path.Combine(d, "METADATA");
            string ver = ReadMetadataVersion(meta);
            if (!string.IsNullOrEmpty(ver)) { babelDocVersion = ver.StartsWith("v") ? ver : "v" + ver; break; }
        }
    }

    private static string ReadMetadataVersion(string metadataFile)
    {
        if (!File.Exists(metadataFile)) return null;
        try
        {
            foreach (var line in File.ReadLines(metadataFile))
            {
                if (line.StartsWith("Version:", StringComparison.OrdinalIgnoreCase))
                    return line.Substring(8).Trim();
                if (string.IsNullOrWhiteSpace(line)) break;
            }
        }
        catch { }
        return null;
    }

    public UpdateCheckResult CheckEngineUpdates(bool forceRefresh)
    {
        var installed = GetInstalledEngine();
        if (!forceRefresh)
        {
            var cached = TryReadEngineCache(TimeSpan.FromHours(24));
            if (cached != null)
            {
                cached.HasNewerVersion = cached.Latest != null && IsNewerTag(cached.Latest.Tag, installed.Tag);
                return cached;
            }
        }

        try
        {
            EnableTls12();
            string url = apiBaseUrl + "/repos/" + EngineRepo + "/releases?per_page=15";
            string json = HttpGetString(url, 15000);
            var rawList = JsonCompat.DeserializeArray(json, 8 * 1024 * 1024);
            if (rawList == null) throw new InvalidOperationException("GitHub Releases 응답 형식을 해석할 수 없습니다.");

            var releases = new List<EngineReleaseInfo>();
            foreach (var item in rawList)
            {
                var relDict = item as Dictionary<string, object>;
                if (relDict == null) continue;
                var info = ParseRelease(relDict);
                if (info == null) continue;
                if (info.IsDraft || info.IsPrerelease) continue;
                releases.Add(info);
            }

            EngineReleaseInfo latest = releases.Count > 0 ? releases[0] : null;
            var result = new UpdateCheckResult
            {
                Stable = StableEngine,
                Latest = latest,
                AvailableReleases = releases,
                CheckedAt = DateTime.UtcNow.ToString("O"),
                FromCache = false,
                HasNewerVersion = latest != null && IsNewerTag(latest.Tag, installed.Tag)
            };
            WriteEngineCache(result);
            return result;
        }
        catch (Exception ex)
        {
            var stale = TryReadEngineCache(TimeSpan.FromDays(365));
            if (stale != null)
            {
                stale.ErrorMessage = FormatApiError(ex) + " (캐시된 이전 조회 결과를 표시합니다.)";
                stale.HasNewerVersion = stale.Latest != null && IsNewerTag(stale.Latest.Tag, installed.Tag);
                return stale;
            }
            return new UpdateCheckResult
            {
                Stable = StableEngine,
                Latest = null,
                AvailableReleases = new List<EngineReleaseInfo> { StableEngine },
                CheckedAt = DateTime.UtcNow.ToString("O"),
                FromCache = false,
                HasNewerVersion = false,
                ErrorMessage = FormatApiError(ex)
            };
        }
    }

    public EngineReleaseInfo GetReleaseByTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) throw new ArgumentException("버전 태그를 입력해 주세요.");
        string normalized = tag.Trim();
        if (!normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase)) normalized = "v" + normalized;

        EnableTls12();
        string url = apiBaseUrl + "/repos/" + EngineRepo + "/releases/tags/" + Uri.EscapeDataString(normalized);
        string json = HttpGetString(url, 15000);
        var dict = DeserializeDict(json);
        if (dict == null) throw new InvalidOperationException("릴리스 정보를 찾을 수 없습니다: " + normalized);
        var info = ParseRelease(dict);
        if (info == null) throw new InvalidOperationException("해당 릴리스에서 호환 가능한 Windows x64 with-assets 배포본을 찾을 수 없습니다: " + normalized);
        return info;
    }

    public AppReleaseInfo CheckDesktopAppUpdate(bool forceRefresh)
    {
        if (!forceRefresh)
        {
            var cached = TryReadAppCache(TimeSpan.FromHours(24));
            if (cached != null) return cached;
        }

        try
        {
            EnableTls12();
            string url = apiBaseUrl + "/repos/" + DesktopRepo + "/releases/latest";
            string json = HttpGetString(url, 12000);
            var dict = DeserializeDict(json);
            if (dict == null) throw new InvalidOperationException("데스크톱 앱 릴리스 응답을 해석할 수 없습니다.");
            string latestTag = GetString(dict, "tag_name");
            var info = new AppReleaseInfo
            {
                CurrentVersion = "v" + DesktopAppVersion.TrimStart('v', 'V'),
                LatestVersion = latestTag,
                PublishedAt = GetString(dict, "published_at"),
                ReleaseNotes = GetString(dict, "body"),
                HtmlUrl = GetString(dict, "html_url"),
                HasUpdate = IsNewerTag(latestTag, DesktopAppVersion),
                CheckedAt = DateTime.UtcNow.ToString("O")
            };
            WriteAppCache(info);
            return info;
        }
        catch (Exception ex)
        {
            return new AppReleaseInfo
            {
                CurrentVersion = "v" + DesktopAppVersion.TrimStart('v', 'V'),
                LatestVersion = null,
                HtmlUrl = "https://github.com/" + DesktopRepo + "/releases/latest",
                HasUpdate = false,
                CheckedAt = DateTime.UtcNow.ToString("O"),
                ErrorMessage = FormatApiError(ex)
            };
        }
    }

    private EngineReleaseInfo ParseRelease(Dictionary<string, object> rel)
    {
        string tag = GetString(rel, "tag_name");
        if (string.IsNullOrEmpty(tag)) return null;
        bool isDraft = GetBool(rel, "draft");
        bool isPre = GetBool(rel, "prerelease");

        var assets = rel.ContainsKey("assets") ? rel["assets"] as object[] : null;
        Dictionary<string, object> bestAsset = SelectCompatibleWindowsAsset(assets);
        if (bestAsset == null) return null;

        string assetName = GetString(bestAsset, "name");
        string downloadUrl = GetString(bestAsset, "browser_download_url");
        long size = GetLong(bestAsset, "size");
        string digest = ParseSha256Digest(GetString(bestAsset, "digest"));
        if (string.IsNullOrEmpty(digest) && string.Equals(tag, StableEngine.Tag, StringComparison.OrdinalIgnoreCase))
            digest = StableEngine.Sha256;

        string babelVer = ExtractBabelDocVersion(assetName);
        return new EngineReleaseInfo
        {
            Tag = tag,
            BabelDocVersion = babelVer,
            PublishedAt = GetString(rel, "published_at"),
            ReleaseNotes = GetString(rel, "body"),
            HtmlUrl = GetString(rel, "html_url"),
            AssetName = assetName,
            DownloadUrl = downloadUrl,
            SizeBytes = size,
            Sha256 = digest,
            IsDraft = isDraft,
            IsPrerelease = isPre,
            Compatibility = GetCompatibility(tag)
        };
    }

    public static Dictionary<string, object> SelectCompatibleWindowsAsset(object[] assets)
    {
        if (assets == null) return null;
        Dictionary<string, object> best = null;
        Version bestBabel = null;

        foreach (var item in assets)
        {
            var asset = item as Dictionary<string, object>;
            if (asset == null) continue;
            string name = GetString(asset, "name");
            if (string.IsNullOrEmpty(name)) continue;
            string lower = name.ToLowerInvariant();
            if (!lower.EndsWith(".zip")) continue;
            if (!lower.Contains("win64")) continue;
            if (!lower.Contains("with-assets")) continue;
            if (!lower.StartsWith("pdf2zh")) continue;

            Version babel = TryParseSemver(ExtractBabelDocVersion(name));
            if (best == null || (babel != null && (bestBabel == null || babel > bestBabel)))
            {
                best = asset;
                bestBabel = babel;
            }
        }
        return best;
    }

    public static string ExtractBabelDocVersion(string assetName)
    {
        if (string.IsNullOrEmpty(assetName)) return "";
        var m = BabelDocRegex.Match(assetName);
        if (!m.Success) return "";
        string v = m.Groups[1].Value;
        return v.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? "v" + v.Substring(1) : "v" + v;
    }

    public static string ParseSha256Digest(string digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        string s = digest.Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7).Trim();
        if (Regex.IsMatch(s, "^[0-9a-fA-F]{64}$")) return s.ToUpperInvariant();
        return null;
    }

    public static void ValidateEngineDirectory(string engineDir)
    {
        if (string.IsNullOrEmpty(engineDir) || !Directory.Exists(engineDir))
            throw new InvalidOperationException("엔진 디렉터리가 존재하지 않습니다: " + engineDir);
        if (!File.Exists(Path.Combine(engineDir, "pdf2zh.exe")))
            throw new InvalidOperationException("엔진 배포본이 불완전합니다. 누락된 파일: pdf2zh.exe");
        if (!File.Exists(Path.Combine(engineDir, "_pystand_static.int")))
            throw new InvalidOperationException("엔진 배포본이 불완전합니다. 누락된 파일: _pystand_static.int");

        string rtDir = Path.Combine(engineDir, "runtime");
        if (!Directory.Exists(rtDir) || Directory.GetFiles(rtDir, "python3*.dll").Length == 0)
            throw new InvalidOperationException("엔진 배포본이 불완전합니다. Python 런타임 DLL이 없습니다.");

        string spDir = Path.Combine(engineDir, "site-packages");
        if (!Directory.Exists(spDir) ||
            Directory.GetDirectories(spDir, "pdf2zh_next-*.dist-info").Length == 0 ||
            Directory.GetDirectories(spDir, "babeldoc-*.dist-info").Length == 0)
            throw new InvalidOperationException("엔진 배포본이 불완전합니다. pdf2zh_next 또는 babeldoc 메타데이터가 없습니다.");

        if (Directory.GetFiles(engineDir, "offline_assets_*.zip").Length == 0)
            throw new InvalidOperationException("with-assets 배포본의 오프라인 에셋 ZIP이 없습니다.");
    }

    public static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            if (zip.GetEntry("pdf2zh/pdf2zh.exe") == null)
                throw new InvalidOperationException("ZIP 내부에 pdf2zh/pdf2zh.exe가 없습니다.");
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName;
                if (!name.StartsWith("pdf2zh/", StringComparison.Ordinal) || UnsafeZipRegex.IsMatch(name))
                    throw new InvalidOperationException("예상한 배포본 폴더 밖의 항목 또는 안전하지 않은 파일명이 ZIP에 포함되어 있습니다: " + name);
            }
            zip.ExtractToDirectory(destinationDir);
        }
    }

    public void DownloadWithRetry(string url, string destPath, string expectedSha256,
        Action<int, long, long> onProgress, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new InvalidOperationException("신뢰 가능한 SHA-256 검증 정보가 없어 자동 다운로드를 중단합니다.");
        string normalizedExpected = ParseSha256Digest(expectedSha256);
        if (string.IsNullOrEmpty(normalizedExpected))
            throw new InvalidOperationException("유효하지 않은 SHA-256 해시 형식입니다.");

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
                req.UserAgent = "PDFMathTranslate-Desktop/" + DesktopAppVersion;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 60000;
                req.AllowAutoRedirect = true;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var inStream = resp.GetResponseStream())
                using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long total = resp.ContentLength;
                    byte[] buf = new byte[131072];
                    long downloaded = 0;
                    int read;
                    while ((read = inStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        outStream.Write(buf, 0, read);
                        downloaded += read;
                        if (onProgress != null)
                        {
                            int pct = total > 0 ? (int)Math.Min(100, (downloaded * 100L) / total) : -1;
                            onProgress(pct, downloaded, total);
                        }
                    }
                }

                string actual = ComputeSha256(destPath);
                if (!string.Equals(actual, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(destPath);
                    throw new InvalidOperationException(
                        "SHA-256 무결성 검증 실패 (예상: " + normalizedExpected + ", 실제: " + actual + ")");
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
        throw new InvalidOperationException("다운로드 실패: " + (lastError != null ? lastError.Message : "알 수 없는 오류"), lastError);
    }

    public void ProbeEngine(string exePath, Action<string> status, CancellationToken cancel)
    {
        int probePort = FindFreeTcpPort();
        if (status != null) status("격리 포트(" + probePort + ")에서 신규 엔진 실행 및 응답 검증 중...");
        Directory.CreateDirectory(logsDir);
        using (var probe = new Backend(exePath, logsDir, probePort))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                probe.EnsureReady(status, timeout.Token);
                if (!probe.OwnsServer)
                    throw new InvalidOperationException("격리 테스트 서버 소유권 확인에 실패했습니다.");
            }
            finally
            {
                try
                {
                    probe.StopOwned();
                    var wait = Stopwatch.StartNew();
                    while (probe.OwnsServer && wait.ElapsedMilliseconds < 5000) Thread.Sleep(50);
                }
                catch { }
            }
        }
    }

    private static void MoveDirectoryWithRetry(string source, string destination)
    {
        for (int attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException)
            {
                if (attempt == 15) throw;
                Thread.Sleep(150);
            }
            catch (UnauthorizedAccessException)
            {
                if (attempt == 15) throw;
                Thread.Sleep(150);
            }
        }
    }

    public void InstallOrUpdateEngine(
        EngineReleaseInfo target,
        Action stopActiveBackend,
        Action startActiveBackend,
        Action<string> status,
        Action<int> progress,
        CancellationToken cancel)
    {
        if (target == null) throw new ArgumentNullException("target");
        if (string.IsNullOrWhiteSpace(target.Tag)) throw new InvalidOperationException("대상 엔진 버전이 비어 있습니다.");
        if (string.IsNullOrWhiteSpace(target.DownloadUrl)) throw new InvalidOperationException("다운로드 URL이 없습니다.");
        if (string.IsNullOrWhiteSpace(target.Sha256))
            throw new InvalidOperationException("공식 SHA-256 무결성 해시가 제공되지 않아 자동 설치를 중단합니다.");

        using (var updateLock = UpdateLock.TryAcquire(rootDir, 0))
        {
            if (updateLock == null)
                throw new InvalidOperationException("다른 앱 또는 번역 엔진 업데이트 작업이 이미 진행 중입니다.");
            InstallOrUpdateEngineCore(target, stopActiveBackend, startActiveBackend, status, progress, cancel);
        }
    }

    private void InstallOrUpdateEngineCore(
        EngineReleaseInfo target,
        Action stopActiveBackend,
        Action startActiveBackend,
        Action<string> status,
        Action<int> progress,
        CancellationToken cancel)
    {
        string busyReason;
        if (!ActivityRegistry.EnsureIdle(rootDir, Path.Combine(rootDir, "userdata"), out busyReason))
            throw new InvalidOperationException("번역 작업이 진행 중이어서 엔진을 변경할 수 없습니다: " + busyReason);

        string safeTag = SanitizeTag(target.Tag);
        Directory.CreateDirectory(updatesDir);
        Directory.CreateDirectory(versionsDir);
        Directory.CreateDirectory(logsDir);

        string stagingDir = Path.Combine(updatesDir, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        string zipPath = Path.Combine(stagingDir, string.IsNullOrEmpty(target.AssetName) ? safeTag + ".zip" : target.AssetName);
        string extractDir = Path.Combine(stagingDir, "extract");
        Directory.CreateDirectory(extractDir);

        InstalledEngineInfo previous = GetInstalledEngine();
        string targetVersionDir = Path.Combine(versionsDir, safeTag);
        string stagedVersionDir = null;

        try
        {
            LogUpdate("엔진 업데이트 시작: " + previous.Tag + " -> " + target.Tag);
            if (status != null) status("신규 엔진 다운로드 중: " + target.Tag);
            DownloadWithRetry(target.DownloadUrl, zipPath, target.Sha256,
                delegate(int pct, long done, long total)
                {
                    if (progress != null && pct >= 0) progress(pct);
                }, cancel);

            cancel.ThrowIfCancellationRequested();
            if (status != null) status("압축 해제 및 보안 검증 중...");
            ExtractZipSafely(zipPath, extractDir);

            string extractedEngine = Path.Combine(extractDir, "pdf2zh");
            ValidateEngineDirectory(extractedEngine);

            string detectedTag, detectedBabel;
            DetectVersionsFromDirectory(extractedEngine, out detectedTag, out detectedBabel);
            string probeExe = Path.Combine(extractedEngine, "pdf2zh.exe");
            ProbeEngine(probeExe, status, cancel);

            // Place new version into runtime/versions/<safeTag> (if already exists, replace atomically via sibling temp)
            if (Directory.Exists(targetVersionDir))
            {
                stagedVersionDir = targetVersionDir + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                MoveDirectoryWithRetry(targetVersionDir, stagedVersionDir);
            }
            MoveDirectoryWithRetry(extractDir, targetVersionDir);

            string newExe = Path.Combine(targetVersionDir, @"pdf2zh\pdf2zh.exe");
            if (status != null) status("기존 서버 종료 및 신규 엔진 활성화 중...");
            if (stopActiveBackend != null) stopActiveBackend();

            WriteActiveEngineState(
                target.Tag,
                !string.IsNullOrEmpty(detectedBabel) ? detectedBabel : target.BabelDocVersion,
                newExe,
                previous.Tag != "미설치" && !string.Equals(previous.ExePath, newExe, StringComparison.OrdinalIgnoreCase) ? previous.Tag : previous.PreviousTag,
                previous.Tag != "미설치" && !string.Equals(previous.ExePath, newExe, StringComparison.OrdinalIgnoreCase) ? previous.ExePath : previous.PreviousExePath
            );

            try
            {
                if (startActiveBackend != null) startActiveBackend();
            }
            catch (Exception activationEx)
            {
                LogUpdate("신규 엔진 활성화 실패, 자동 롤백 수행: " + activationEx.Message);
                if (previous.Tag != "미설치" && File.Exists(previous.ExePath))
                {
                    WriteActiveEngineState(previous.Tag, previous.BabelDocVersion, previous.ExePath, previous.PreviousTag, previous.PreviousExePath);
                    if (startActiveBackend != null) { try { startActiveBackend(); } catch { } }
                }
                throw new InvalidOperationException("신규 엔진 시작에 실패하여 이전 버전(" + previous.Tag + ")으로 자동 복구했습니다: " + activationEx.Message, activationEx);
            }

            if (stagedVersionDir != null && Directory.Exists(stagedVersionDir))
                try { Directory.Delete(stagedVersionDir, true); } catch { }

            LogUpdate("엔진 업데이트 완료: " + target.Tag + " (이전 버전 보존: " + previous.Tag + ")");
            if (status != null) status("엔진 업데이트 완료: " + target.Tag);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                try { Directory.Delete(stagingDir, true); } catch { }
        }
    }

    public void RollbackToPrevious(Action stopActiveBackend, Action startActiveBackend, Action<string> status)
    {
        using (var updateLock = UpdateLock.TryAcquire(rootDir, 0))
        {
            if (updateLock == null)
                throw new InvalidOperationException("다른 앱 또는 번역 엔진 업데이트 작업이 이미 진행 중입니다.");
            RollbackToPreviousCore(stopActiveBackend, startActiveBackend, status);
        }
    }

    private void RollbackToPreviousCore(Action stopActiveBackend, Action startActiveBackend, Action<string> status)
    {
        string busyReason;
        if (!ActivityRegistry.EnsureIdle(rootDir, Path.Combine(rootDir, "userdata"), out busyReason))
            throw new InvalidOperationException("번역 작업이 진행 중이어서 엔진을 복구할 수 없습니다: " + busyReason);

        var current = GetInstalledEngine();
        if (string.IsNullOrEmpty(current.PreviousTag) || string.IsNullOrEmpty(current.PreviousExePath) || !File.Exists(current.PreviousExePath))
            throw new InvalidOperationException("복구할 수 있는 이전 정상 작동 엔진 버전이 없습니다.");

        if (status != null) status("이전 버전(" + current.PreviousTag + ")으로 복구 중...");
        string prevDir = Path.GetDirectoryName(current.PreviousExePath);
        ValidateEngineDirectory(prevDir);
        string pTag, pBabel;
        DetectVersionsFromDirectory(prevDir, out pTag, out pBabel);

        if (stopActiveBackend != null) stopActiveBackend();
        WriteActiveEngineState(current.PreviousTag, pBabel, current.PreviousExePath, current.Tag, current.ExePath);
        if (startActiveBackend != null) startActiveBackend();
        LogUpdate("이전 버전으로 수동 복구 완료: " + current.Tag + " -> " + current.PreviousTag);
        if (status != null) status("이전 버전(" + current.PreviousTag + ") 복구 완료.");
    }

    public int CleanupOldVersions()
    {
        var current = GetInstalledEngine();
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(current.VersionDir))
        {
            string parent = Path.GetDirectoryName(current.VersionDir);
            if (!string.IsNullOrEmpty(parent)) keep.Add(Path.GetFullPath(parent));
        }
        if (!string.IsNullOrEmpty(current.PreviousExePath))
        {
            string parent = Path.GetDirectoryName(Path.GetDirectoryName(current.PreviousExePath));
            if (!string.IsNullOrEmpty(parent)) keep.Add(Path.GetFullPath(parent));
        }
        int removed = 0;
        if (!Directory.Exists(versionsDir)) return 0;
        foreach (var dir in Directory.GetDirectories(versionsDir))
        {
            string full = Path.GetFullPath(dir);
            if (keep.Contains(full)) continue;
            // D-02: Preserve any user outputs in <ver>\pdf2zh\pdf2zh_files into <root>\userdata\legacy-results\<ver>\ BEFORE deleting
            string verName = Path.GetFileName(full);
            string pdfFilesDir = Path.Combine(full, @"pdf2zh\pdf2zh_files");
            if (Directory.Exists(pdfFilesDir))
            {
                string[] outputFiles = Directory.GetFiles(pdfFilesDir, "*", SearchOption.AllDirectories);
                if (outputFiles.Length > 0)
                {
                    string preserveDest = Path.Combine(rootDir, @"userdata\legacy-results", verName);
                    foreach (string srcFile in outputFiles)
                    {
                        string rel = srcFile.Substring(pdfFilesDir.Length).TrimStart('\\');
                        string destFile = Path.Combine(preserveDest, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(destFile));
                        File.Copy(srcFile, destFile, true);
                        if (!File.Exists(destFile) || new FileInfo(destFile).Length != new FileInfo(srcFile).Length)
                            throw new IOException("이전 엔진 결과물 보존 검증 실패: " + destFile);
                    }
                    LogUpdate("이전 엔진(" + verName + ") 결과물 " + outputFiles.Length + "건을 userdata\\legacy-results\\" + verName + " 로 안전 이관했습니다.");
                }
            }
            try { Directory.Delete(full, true); removed++; } catch { }
        }
        return removed;
    }

    public void WriteActiveEngineState(string activeTag, string babelDocVersion, string activeExePath, string previousTag, string previousExePath)
    {
        Directory.CreateDirectory(runtimeDir);
        var state = new Dictionary<string, object>
        {
            { "format", 1 },
            { "activeTag", activeTag ?? "" },
            { "babelDocVersion", babelDocVersion ?? "" },
            { "activeExePath", MakeRelativeIfUnderRoot(activeExePath) },
            { "previousTag", previousTag ?? "" },
            { "previousExePath", MakeRelativeIfUnderRoot(previousExePath) },
            { "updatedAt", DateTime.UtcNow.ToString("O") }
        };
        string json = JsonCompat.Serialize(state);
        string temp = activeFile + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        UpdateCoordinator.ReplaceFileWithRetry(temp, activeFile);
    }

    private string MakeRelativeIfUnderRoot(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string full = Path.GetFullPath(path);
        string prefix = rootDir.TrimEnd('\\') + "\\";
        if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return full.Substring(prefix.Length);
        return full;
    }

    private void LogUpdate(string message)
    {
        try
        {
            Directory.CreateDirectory(logsDir);
            string logPath = Path.Combine(logsDir, "engine-updates.log");
            File.AppendAllText(logPath, DateTime.Now.ToString("O") + " " + message + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    private static int FindFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string SanitizeTag(string tag)
    {
        string cleaned = Regex.Replace(tag.Trim(), @"[^a-zA-Z0-9._-]", "_");
        if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..")
            throw new InvalidOperationException("유효하지 않은 버전 태그입니다: " + tag);
        return cleaned;
    }

    public static string ComputeSha256(string filePath)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(filePath))
        {
            byte[] hash = sha.ComputeHash(stream);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("X2"));
            return sb.ToString();
        }
    }

    private string HttpGetString(string url, int timeoutMs)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "PDFMathTranslate-Desktop/" + DesktopAppVersion;
        req.Accept = "application/vnd.github+json";
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var stream = resp.GetResponseStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            return reader.ReadToEnd();
        }
    }

    private UpdateCheckResult TryReadEngineCache(TimeSpan maxAge)
    {
        if (!File.Exists(cacheFile)) return null;
        try
        {
            var dict = DeserializeDict(File.ReadAllText(cacheFile, Encoding.UTF8));
            if (dict == null) return null;
            DateTime checkedAt;
            if (!DateTime.TryParse(GetString(dict, "checkedAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out checkedAt))
                return null;
            if (DateTime.UtcNow - checkedAt > maxAge) return null;

            var list = new List<EngineReleaseInfo>();
            var raw = dict.ContainsKey("releases") ? dict["releases"] as object[] : null;
            if (raw != null)
            {
                foreach (var item in raw)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    string tag = GetString(d, "tag");
                    list.Add(new EngineReleaseInfo
                    {
                        Tag = tag,
                        BabelDocVersion = GetString(d, "babelDocVersion"),
                        PublishedAt = GetString(d, "publishedAt"),
                        ReleaseNotes = GetString(d, "releaseNotes"),
                        HtmlUrl = GetString(d, "htmlUrl"),
                        AssetName = GetString(d, "assetName"),
                        DownloadUrl = GetString(d, "downloadUrl"),
                        SizeBytes = GetLong(d, "sizeBytes"),
                        Sha256 = GetString(d, "sha256"),
                        Compatibility = GetCompatibility(tag)
                    });
                }
            }
            return new UpdateCheckResult
            {
                Stable = StableEngine,
                Latest = list.Count > 0 ? list[0] : null,
                AvailableReleases = list,
                CheckedAt = checkedAt.ToString("O"),
                FromCache = true
            };
        }
        catch { return null; }
    }

    private void WriteEngineCache(UpdateCheckResult result)
    {
        try
        {
            Directory.CreateDirectory(updatesDir);
            var list = new List<Dictionary<string, object>>();
            foreach (var r in result.AvailableReleases)
            {
                list.Add(new Dictionary<string, object>
                {
                    { "tag", r.Tag },
                    { "babelDocVersion", r.BabelDocVersion },
                    { "publishedAt", r.PublishedAt },
                    { "releaseNotes", r.ReleaseNotes },
                    { "htmlUrl", r.HtmlUrl },
                    { "assetName", r.AssetName },
                    { "downloadUrl", r.DownloadUrl },
                    { "sizeBytes", r.SizeBytes },
                    { "sha256", r.Sha256 }
                });
            }
            var payload = new Dictionary<string, object>
            {
                { "checkedAt", result.CheckedAt },
                { "releases", list }
            };
            File.WriteAllText(cacheFile, JsonCompat.Serialize(payload, 8 * 1024 * 1024), Encoding.UTF8);
        }
        catch { }
    }

    private AppReleaseInfo TryReadAppCache(TimeSpan maxAge)
    {
        if (!File.Exists(appCacheFile)) return null;
        try
        {
            var dict = DeserializeDict(File.ReadAllText(appCacheFile, Encoding.UTF8));
            if (dict == null) return null;
            DateTime checkedAt;
            if (!DateTime.TryParse(GetString(dict, "checkedAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out checkedAt))
                return null;
            if (DateTime.UtcNow - checkedAt > maxAge) return null;
            string latest = GetString(dict, "latestVersion");
            return new AppReleaseInfo
            {
                CurrentVersion = "v" + DesktopAppVersion.TrimStart('v', 'V'),
                LatestVersion = latest,
                PublishedAt = GetString(dict, "publishedAt"),
                ReleaseNotes = GetString(dict, "releaseNotes"),
                HtmlUrl = GetString(dict, "htmlUrl"),
                HasUpdate = IsNewerTag(latest, DesktopAppVersion),
                CheckedAt = checkedAt.ToString("O")
            };
        }
        catch { return null; }
    }

    private void WriteAppCache(AppReleaseInfo info)
    {
        try
        {
            Directory.CreateDirectory(updatesDir);
            var payload = new Dictionary<string, object>
            {
                { "checkedAt", info.CheckedAt },
                { "latestVersion", info.LatestVersion },
                { "publishedAt", info.PublishedAt },
                { "releaseNotes", info.ReleaseNotes },
                { "htmlUrl", info.HtmlUrl }
            };
            File.WriteAllText(appCacheFile, JsonCompat.Serialize(payload), Encoding.UTF8);
        }
        catch { }
    }

    public static bool IsNewerTag(string candidateTag, string currentTag)
    {
        Version cand = TryParseSemver(candidateTag);
        Version curr = TryParseSemver(currentTag);
        if (cand == null || curr == null) return false;
        return cand > curr;
    }

    public static Version TryParseSemver(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = Regex.Match(tag.Trim(), @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        int major = int.Parse(m.Groups[1].Value);
        int minor = int.Parse(m.Groups[2].Value);
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(major, minor, patch);
    }

    private static CompatibilityStatus ParseCompatibility(string value)
    {
        if (string.Equals(value, "Compatible", StringComparison.OrdinalIgnoreCase)) return CompatibilityStatus.Compatible;
        if (string.Equals(value, "Incompatible", StringComparison.OrdinalIgnoreCase)) return CompatibilityStatus.Incompatible;
        return CompatibilityStatus.Unverified;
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

    private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
    {
        object v;
        return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
    }

    private static string GetString(Dictionary<string, object> d, string key)
    {
        object v;
        return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
    }

    private static long GetLong(Dictionary<string, object> d, string key)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
        try { return Convert.ToInt64(v); } catch { return 0; }
    }

    private static bool GetBool(Dictionary<string, object> d, string key)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return false;
        try { return Convert.ToBoolean(v); } catch { return false; }
    }
}
