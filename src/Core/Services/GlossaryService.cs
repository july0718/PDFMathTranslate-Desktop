using System.Text;
using System.Text.Json;

namespace PDFMathTranslate.Core.Services;

public sealed record GlossaryFileRecord(
    string Name,
    string FilePath,
    bool IsManagedInUserData,
    bool Exists,
    int EntryCount);

/// <summary>
/// Manages both app-managed CSV glossaries under userdata\glossaries\ and user-referenced
/// external glossary paths (09_DATA_AND_SETTINGS.md §5).
/// </summary>
public sealed class GlossaryService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _glossariesDir;
    private readonly string _indexPath;

    public string GlossariesDirectory => _glossariesDir;

    public GlossaryService(string userDataRoot)
    {
        _glossariesDir = Path.Combine(Path.GetFullPath(userDataRoot), "glossaries");
        _indexPath = Path.Combine(_glossariesDir, "external-index.json");
    }

    public IReadOnlyList<GlossaryFileRecord> ListGlossaries()
    {
        var results = new List<GlossaryFileRecord>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(_glossariesDir))
        {
            foreach (string file in Directory.EnumerateFiles(_glossariesDir, "*.csv").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string full = Path.GetFullPath(file);
                if (!seenPaths.Add(full)) continue;
                GlossaryValidationResult res = GlossaryCsvValidator.ValidateFile(full);
                results.Add(new GlossaryFileRecord(
                    Path.GetFileNameWithoutExtension(full),
                    full,
                    IsManagedInUserData: true,
                    Exists: true,
                    EntryCount: res.Entries.Count));
            }
        }

        foreach (string extPath in LoadExternalPaths())
        {
            string full = Path.GetFullPath(extPath);
            if (!seenPaths.Add(full)) continue;
            bool exists = File.Exists(full);
            int count = exists ? GlossaryCsvValidator.ValidateFile(full).Entries.Count : 0;
            results.Add(new GlossaryFileRecord(
                Path.GetFileNameWithoutExtension(full),
                full,
                IsManagedInUserData: false,
                Exists: exists,
                EntryCount: count));
        }

        return results;
    }

    public GlossaryFileRecord SaveManagedGlossary(string name, IEnumerable<GlossaryEntry> entries)
    {
        string safeName = SanitizeFileName(name);
        Directory.CreateDirectory(_glossariesDir);
        string path = Path.Combine(_glossariesDir, safeName + ".csv");
        string csv = GlossaryCsvValidator.SerializeToCsv(entries);
        File.WriteAllText(path, csv, Utf8NoBom);
        GlossaryValidationResult res = GlossaryCsvValidator.ValidateContent(csv);
        return new GlossaryFileRecord(safeName, path, IsManagedInUserData: true, Exists: true, EntryCount: res.Entries.Count);
    }

    public GlossaryValidationResult RegisterExternalGlossary(string filePath)
    {
        GlossaryValidationResult validation = GlossaryCsvValidator.ValidateFile(filePath);
        if (!validation.IsValid) return validation;

        string full = Path.GetFullPath(filePath);
        List<string> paths = LoadExternalPaths();
        if (!paths.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
        {
            paths.Add(full);
            SaveExternalPaths(paths);
        }
        return validation;
    }

    public void RemoveGlossary(string filePath, bool deleteManagedFile = true)
    {
        string full = Path.GetFullPath(filePath);
        bool isManaged = full.StartsWith(_glossariesDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (isManaged && deleteManagedFile && File.Exists(full))
        {
            File.Delete(full);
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
