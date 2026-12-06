using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Per-file integrity entry recorded inside app-files.json for v2.0.0+ release packages.
/// Pure C# 5 compatible so it compiles cleanly under both net48 (csc.exe) and net10.0-windows.
/// </summary>
public sealed class PackageManifestEntry
{
    public string Path { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; }
}

/// <summary>
/// Generates and verifies app-files.json covering every file in a staged/packaged v2 release.
/// Rejects missing files, SHA-256 or size mismatches, unexpected extra files, reparse points,
/// and unsafe relative paths.
/// </summary>
public sealed class PackageManifest
{
    public const string ManifestFileName = "app-files.json";
    public const int CurrentFormat = 1;

    private static readonly Regex UnsafePathRegex = new Regex(
        @"[\\:\x00-\x1f<>""|?*]|(^|/)\.{1,2}(/|$)|//|[ .](/|$)|(^|/)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([./]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public int Format { get; set; }
    public string AppVersion { get; set; }
    public List<PackageManifestEntry> Files { get; set; }

    public PackageManifest()
    {
        Format = CurrentFormat;
        AppVersion = "";
        Files = new List<PackageManifestEntry>();
    }

    public static bool IsSafeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        if (relativePath.StartsWith("/") || relativePath.EndsWith("/")) return false;
        if (UnsafePathRegex.IsMatch(relativePath)) return false;
        return true;
    }

    public static PackageManifest GenerateForDirectory(string rootDir, string appVersion)
    {
        if (string.IsNullOrWhiteSpace(rootDir)) throw new ArgumentException("rootDir is required.", "rootDir");
        string fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException("Package directory not found: " + fullRoot);
        }

        var manifest = new PackageManifest
        {
            Format = CurrentFormat,
            AppVersion = appVersion ?? "",
            Files = new List<PackageManifestEntry>()
        };

        string[] allFiles = Directory.GetFiles(fullRoot, "*", SearchOption.AllDirectories);
        var entries = new List<PackageManifestEntry>();
        foreach (string file in allFiles)
        {
            string rel = MakeRelativePath(fullRoot, file);
            if (string.Equals(rel, ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsSafeRelativePath(rel))
            {
                throw new InvalidOperationException("Unsafe package relative path: " + rel);
            }
            var fi = new FileInfo(file);
            entries.Add(new PackageManifestEntry
            {
                Path = rel,
                Size = fi.Length,
                Sha256 = ComputeSha256Lower(file)
            });
        }

        entries.Sort(delegate(PackageManifestEntry a, PackageManifestEntry b)
        {
            return StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
        });
        manifest.Files = entries;
        return manifest;
    }

    public static string WriteToDirectory(string rootDir, string appVersion)
    {
        PackageManifest manifest = GenerateForDirectory(rootDir, appVersion);
        string manifestPath = Path.Combine(Path.GetFullPath(rootDir), ManifestFileName);
        var fileItems = new List<Dictionary<string, object>>();
        foreach (PackageManifestEntry e in manifest.Files)
        {
            fileItems.Add(new Dictionary<string, object>
            {
                { "path", e.Path },
                { "size", e.Size },
                { "sha256", e.Sha256 }
            });
        }

        var rootObj = new Dictionary<string, object>
        {
            { "format", manifest.Format },
            { "appVersion", manifest.AppVersion },
            { "files", fileItems.ToArray() }
        };

        File.WriteAllText(manifestPath, JsonCompat.Serialize(rootObj), new UTF8Encoding(false));
        return manifestPath;
    }

    public static PackageManifest Load(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            throw new FileNotFoundException("Package manifest not found.", manifestPath);
        }

        string raw = File.ReadAllText(manifestPath, Encoding.UTF8);
        Dictionary<string, object> dict = JsonCompat.DeserializeDictionary(raw, 16 * 1024 * 1024);
        if (dict == null)
        {
            throw new InvalidDataException("app-files.json is not a valid JSON object.");
        }

        int fmt = GetInt(dict, "format", 0);
        if (fmt != CurrentFormat)
        {
            throw new InvalidDataException("Unsupported app-files.json format: " + fmt);
        }

        var manifest = new PackageManifest
        {
            Format = fmt,
            AppVersion = GetString(dict, "appVersion"),
            Files = new List<PackageManifestEntry>()
        };

        object filesObj;
        if (!dict.TryGetValue("files", out filesObj) || !(filesObj is object[]))
        {
            throw new InvalidDataException("app-files.json missing 'files' array.");
        }

        object[] arr = (object[])filesObj;
        for (int i = 0; i < arr.Length; i++)
        {
            var item = arr[i] as Dictionary<string, object>;
            if (item == null) throw new InvalidDataException("Invalid entry in app-files.json.");
            string relPath = GetString(item, "path");
            long size = GetLong(item, "size", -1);
            string sha256 = GetString(item, "sha256").Trim().ToLowerInvariant();
            if (!IsSafeRelativePath(relPath))
            {
                throw new InvalidDataException("Unsafe path in app-files.json: " + relPath);
            }
            if (size < 0 || !Regex.IsMatch(sha256, "^[0-9a-f]{64}$"))
            {
                throw new InvalidDataException("Invalid size or sha256 in app-files.json for: " + relPath);
            }
            manifest.Files.Add(new PackageManifestEntry
            {
                Path = relPath,
                Size = size,
                Sha256 = sha256
            });
        }

        return manifest;
    }

    public static bool VerifyDirectory(string rootDir, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rootDir))
        {
            error = "패키지 폴더 경로가 비어 있습니다.";
            return false;
        }

        string fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        if (!Directory.Exists(fullRoot))
        {
            error = "패키지 폴더를 찾을 수 없습니다: " + fullRoot;
            return false;
        }

        string manifestPath = Path.Combine(fullRoot, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            error = "패키지 무결성 매니페스트(app-files.json)가 누락되었습니다.";
            return false;
        }

        PackageManifest manifest;
        try
        {
            manifest = Load(manifestPath);
        }
        catch (Exception ex)
        {
            error = "app-files.json 파싱 실패: " + ex.Message;
            return false;
        }

        if (manifest.Files == null || manifest.Files.Count == 0)
        {
            error = "app-files.json에 등록된 파일이 없습니다.";
            return false;
        }

        string rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        var expectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (PackageManifestEntry entry in manifest.Files)
        {
            if (!expectedPaths.Add(entry.Path))
            {
                error = "app-files.json에 중복된 파일 항목이 있습니다: " + entry.Path;
                return false;
            }

            string targetPath = Path.GetFullPath(Path.Combine(fullRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                error = "패키지 경로 탈출이 감지되었습니다: " + entry.Path;
                return false;
            }

            if (!File.Exists(targetPath))
            {
                error = "패키지 필수 파일이 누락되었습니다: " + entry.Path;
                return false;
            }

            FileAttributes attrs = File.GetAttributes(targetPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                error = "패키지 내부에 허용되지 않는 심볼릭 링크가 있습니다: " + entry.Path;
                return false;
            }

            var fi = new FileInfo(targetPath);
            if (fi.Length != entry.Size)
            {
                error = "파일 크기가 매니페스트와 일치하지 않습니다: " + entry.Path + " (예상: " + entry.Size + ", 실제: " + fi.Length + ")";
                return false;
            }

            string actualSha = ComputeSha256Lower(targetPath);
            if (!string.Equals(actualSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                error = "파일 SHA-256 해시가 일치하지 않습니다: " + entry.Path;
                return false;
            }
        }

        // Reject any unexpected extra files in rootDir
        string[] actualFiles = Directory.GetFiles(fullRoot, "*", SearchOption.AllDirectories);
        foreach (string actual in actualFiles)
        {
            string rel = MakeRelativePath(fullRoot, actual);
            if (string.Equals(rel, ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!expectedPaths.Contains(rel))
            {
                error = "app-files.json에 등록되지 않은 예기치 않은 파일이 존재합니다: " + rel;
                return false;
            }
        }

        return true;
    }

    public static string ComputeSha256Lower(string filePath)
    {
        using (var sha = SHA256.Create())
        using (var fs = File.OpenRead(filePath))
        {
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(64);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }

    private static string MakeRelativePath(string fullRoot, string fullFilePath)
    {
        string normalizedRoot = fullRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(fullFilePath);
        if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Path is outside root directory: " + fullFilePath);
        }
        return full.Substring(normalizedRoot.Length).Replace('\\', '/');
    }

    private static string GetString(Dictionary<string, object> dict, string key)
    {
        object v;
        if (dict != null && dict.TryGetValue(key, out v) && v != null) return Convert.ToString(v);
        return "";
    }

    private static int GetInt(Dictionary<string, object> dict, string key, int fallback)
    {
        object v;
        if (dict != null && dict.TryGetValue(key, out v) && v != null)
        {
            try { return Convert.ToInt32(v); } catch { }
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
