using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Infrastructure.Persistence;

/// <summary>
/// Atomic JSON store for userdata\settings.json preserving unknown fields (JsonExtensionData)
/// and backing up corrupt files to settings.invalid-<ts>.json (09_DATA_AND_SETTINGS.md §2).
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;
    private readonly string _backupPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool LastLoadWasCorrupt { get; private set; }
    public string? LastCorruptBackupPath { get; private set; }

    public JsonSettingsStore(string userDataRoot)
    {
        string root = Path.GetFullPath(userDataRoot);
        _settingsPath = Path.Combine(root, "settings.json");
        _backupPath = Path.Combine(root, "settings.json.bak");
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LastLoadWasCorrupt = false;
            LastCorruptBackupPath = null;

            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            try
            {
                string json = await File.ReadAllTextAsync(_settingsPath, Encoding.UTF8, ct).ConfigureAwait(false);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
            {
                // Corrupt settings file: move aside to settings.invalid-<ts>.json and fall back to defaults.
                string ts = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff");
                string invalidPath = Path.Combine(
                    Path.GetDirectoryName(_settingsPath)!,
                    $"settings.invalid-{ts}.json");
                try
                {
                    File.Copy(_settingsPath, invalidPath, overwrite: true);
                    LastLoadWasCorrupt = true;
                    LastCorruptBackupPath = invalidPath;
                }
                catch
                {
                    // Best-effort backup.
                }
            }

            return new AppSettings();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string dir = Path.GetDirectoryName(_settingsPath)!;
            Directory.CreateDirectory(dir);

            string tmpPath = _settingsPath + $".{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(tmpPath, json, Utf8NoBom, ct).ConfigureAwait(false);

            if (File.Exists(_settingsPath))
            {
                File.Replace(tmpPath, _settingsPath, _backupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tmpPath, _settingsPath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
