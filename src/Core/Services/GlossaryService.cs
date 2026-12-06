using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

public sealed record GlossaryFileRecord(
    string Name,
    string FilePath,
    bool IsManagedInUserData,
    bool Exists,
    int EntryCount,
    Guid Id = default,
    bool EnabledByDefault = false)
{
    public string LocationLabel => IsManagedInUserData ? "앱 관리" : "외부 파일";
}

/// <summary>
/// Manages both app-managed CSV glossaries under userdata\glossaries\ and user-referenced
/// external glossary paths, keeping the managed list synchronized in settings.json glossaries[]
/// (09_DATA_AND_SETTINGS.md §1–§2).
/// </summary>
public sealed class GlossaryService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _glossariesDir;
    private readonly string _indexPath;
    private readonly SettingsService? _settingsService;
    private readonly Action<string> _deleteManagedFileAction;

    public string GlossariesDirectory => _glossariesDir;

    public GlossaryService(
        string userDataRoot,
        SettingsService? settingsService = null,
        Action<string>? deleteManagedFileAction = null)
    {
        _glossariesDir = Path.Combine(Path.GetFullPath(userDataRoot), "glossaries");
        _indexPath = Path.Combine(_glossariesDir, "external-index.json");
        _settingsService = settingsService;
        _deleteManagedFileAction = deleteManagedFileAction ?? File.Delete;
    }

    public IReadOnlyList<GlossaryFileRecord> ListGlossaries()
    {
        var results = new List<GlossaryFileRecord>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var settingsByPath = new Dictionary<string, GlossaryInfo>(StringComparer.OrdinalIgnoreCase);

        if (_settingsService is not null)
        {
            foreach (GlossaryInfo info in _settingsService.Current.Glossaries)
            {
                if (string.IsNullOrWhiteSpace(info.Path)) continue;
                string full = NormalizePathSafe(info.Path);
                settingsByPath[full] = info;
                if (!seenPaths.Add(full)) continue;
                bool exists = File.Exists(full);
                int count = exists ? GlossaryCsvValidator.ValidateFile(full).Entries.Count : 0;
                bool isManaged = IsPathInManagedDir(full);
                results.Add(new GlossaryFileRecord(
                    string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileNameWithoutExtension(full) : info.Name,
                    full,
                    IsManagedInUserData: isManaged,
                    Exists: exists,
                    EntryCount: count,
                    Id: info.Id,
                    EnabledByDefault: info.EnabledByDefault));
            }
        }

        if (Directory.Exists(_glossariesDir))
        {
            foreach (string file in Directory.EnumerateFiles(_glossariesDir, "*.csv").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string full = NormalizePathSafe(file);
                if (!seenPaths.Add(full)) continue;
                GlossaryValidationResult res = GlossaryCsvValidator.ValidateFile(full);
                settingsByPath.TryGetValue(full, out GlossaryInfo? existingInfo);
                results.Add(new GlossaryFileRecord(
                    existingInfo?.Name ?? Path.GetFileNameWithoutExtension(full),
                    full,
                    IsManagedInUserData: true,
                    Exists: true,
                    EntryCount: res.Entries.Count,
                    Id: existingInfo?.Id ?? Guid.Empty,
                    EnabledByDefault: existingInfo?.EnabledByDefault ?? false));
            }
        }

        foreach (string extPath in LoadExternalPaths())
        {
            string full = NormalizePathSafe(extPath);
            if (!seenPaths.Add(full)) continue;
            bool exists = File.Exists(full);
            int count = exists ? GlossaryCsvValidator.ValidateFile(full).Entries.Count : 0;
            settingsByPath.TryGetValue(full, out GlossaryInfo? existingInfo);
            results.Add(new GlossaryFileRecord(
                existingInfo?.Name ?? Path.GetFileNameWithoutExtension(full),
                full,
                IsManagedInUserData: false,
                Exists: exists,
                EntryCount: count,
                Id: existingInfo?.Id ?? Guid.Empty,
                EnabledByDefault: existingInfo?.EnabledByDefault ?? false));
        }

        return results;
    }

    public GlossaryFileRecord SaveManagedGlossary(string name, IEnumerable<GlossaryEntry> entries, bool? enabledByDefault = null)
        => SaveManagedGlossaryAsync(name, entries, enabledByDefault, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<GlossaryFileRecord> SaveManagedGlossaryAsync(
        string name,
        IEnumerable<GlossaryEntry> entries,
        bool? enabledByDefault = null,
        CancellationToken ct = default)
    {
        string safeName = SanitizeFileName(name);
        Directory.CreateDirectory(_glossariesDir);
        string path = Path.GetFullPath(Path.Combine(_glossariesDir, safeName + ".csv"));
        string csv = GlossaryCsvValidator.SerializeToCsv(entries);
        await File.WriteAllTextAsync(path, csv, Utf8NoBom, ct).ConfigureAwait(false);
        GlossaryValidationResult res = GlossaryCsvValidator.ValidateContent(csv);

        GlossaryInfo? synced = await UpsertGlossaryInSettingsAsync(safeName, path, enabledByDefault, ct).ConfigureAwait(false);
        return new GlossaryFileRecord(
            safeName,
            path,
            IsManagedInUserData: true,
            Exists: true,
            EntryCount: res.Entries.Count,
            Id: synced?.Id ?? Guid.Empty,
            EnabledByDefault: synced?.EnabledByDefault ?? (enabledByDefault ?? false));
    }

    public GlossaryValidationResult RegisterExternalGlossary(string filePath, bool enabledByDefault = false)
        => RegisterExternalGlossaryAsync(filePath, enabledByDefault, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<GlossaryValidationResult> RegisterExternalGlossaryAsync(
        string filePath,
        bool enabledByDefault = false,
        CancellationToken ct = default)
    {
        GlossaryValidationResult validation = GlossaryCsvValidator.ValidateFile(filePath);
        if (!validation.IsValid) return validation;

        string full = Path.GetFullPath(filePath);
        string name = Path.GetFileNameWithoutExtension(full);

        if (_settingsService is not null)
        {
            await UpsertGlossaryInSettingsAsync(name, full, enabledByDefault, ct).ConfigureAwait(false);
        }
        else
        {
            List<string> paths = LoadExternalPaths();
            if (!paths.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
            {
                paths.Add(full);
                SaveExternalPaths(paths);
            }
        }

        return validation;
    }

    public async Task SetEnabledByDefaultAsync(string filePath, bool enabledByDefault, CancellationToken ct = default)
    {
        if (_settingsService is null || string.IsNullOrWhiteSpace(filePath)) return;
        string full = Path.GetFullPath(filePath);
        string name = Path.GetFileNameWithoutExtension(full);
        await UpsertGlossaryInSettingsAsync(name, full, enabledByDefault, ct).ConfigureAwait(false);
    }

    public void RemoveGlossary(string filePath, bool deleteManagedFile = true)
        => RemoveGlossaryAsync(filePath, deleteManagedFile, CancellationToken.None).GetAwaiter().GetResult();

    public async Task RemoveGlossaryAsync(string filePath, bool deleteManagedFile = true, CancellationToken ct = default)
    {
        string full = Path.GetFullPath(filePath);
        bool isManaged = IsPathInManagedDir(full);
        if (isManaged && deleteManagedFile && File.Exists(full))
        {
            _deleteManagedFileAction(full);
        }

        if (_settingsService is not null)
        {
            await _settingsService.UpdateAsync(s =>
            {
                var remaining = s.Glossaries
                    .Where(g => !string.Equals(NormalizePathSafe(g.Path), full, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return s with { Glossaries = remaining };
            }, ct).ConfigureAwait(false);
        }

        List<string> paths = LoadExternalPaths();
        if (paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            SaveExternalPaths(paths);
        }
    }

    public static string? ValidateAttachedPathsExist(IReadOnlyList<string>? glossaryPaths)
    {
        if (glossaryPaths is null || glossaryPaths.Count == 0) return null;
        foreach (string p in glossaryPaths)
        {
            if (string.IsNullOrWhiteSpace(p) || !File.Exists(p))
            {
                return $"첨부된 용어집 파일을 찾을 수 없습니다: {p}";
            }
        }
        return null;
    }

    private async Task<GlossaryInfo?> UpsertGlossaryInSettingsAsync(
        string name,
        string fullPath,
        bool? enabledByDefault,
        CancellationToken ct)
    {
        if (_settingsService is null) return null;

        GlossaryInfo? updated = null;
        await _settingsService.UpdateAsync(s =>
        {
            var list = s.Glossaries.ToList();
            int idx = list.FindIndex(g => string.Equals(NormalizePathSafe(g.Path), fullPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                GlossaryInfo prev = list[idx];
                updated = prev with
                {
                    Name = string.IsNullOrWhiteSpace(name) ? prev.Name : name,
                    Path = fullPath,
                    EnabledByDefault = enabledByDefault ?? prev.EnabledByDefault
                };
                list[idx] = updated;
            }
            else
            {
                updated = new GlossaryInfo(
                    Guid.NewGuid(),
                    string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(fullPath) : name,
                    fullPath,
                    enabledByDefault ?? false);
                list.Add(updated);
            }
            return s with { Glossaries = list };
        }, ct).ConfigureAwait(false);

        return updated;
    }

    private bool IsPathInManagedDir(string fullPath)
    {
        string prefix = _glossariesDir.EndsWith(Path.DirectorySeparatorChar)
            ? _glossariesDir
            : _glossariesDir + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private List<string> LoadExternalPaths()
    {
        if (!File.Exists(_indexPath)) return new List<string>();
        try
        {
            string json = File.ReadAllText(_indexPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private void SaveExternalPaths(List<string> paths)
    {
        Directory.CreateDirectory(_glossariesDir);
        string json = JsonSerializer.Serialize(paths, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_indexPath, json, Utf8NoBom);
    }

    private static string SanitizeFileName(string name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        foreach (char bad in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(bad, '_');
        }
        return string.IsNullOrWhiteSpace(trimmed) ? "glossary" : trimmed;
    }
}
