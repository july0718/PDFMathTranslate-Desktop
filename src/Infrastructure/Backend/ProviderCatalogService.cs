using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Backend;

/// <summary>
/// Provides engine provider schemas via bridge --mode describe with disk caching at
/// userdata\cache\describe-&lt;engineTag&gt;.json (invalidated on engine tag change),
/// and manages multi-profile CRUD with DPAPI-backed secret references.
/// Never stores plaintext secrets in the describe cache or settings.json.
/// </summary>
public sealed class ProviderCatalogService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HashSet<string> ExternalCommandEngineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLITranslator",
        "ClaudeCode"
    };

    private readonly string _cacheDir;
    private readonly ITranslationBackend? _backend;
    private readonly SettingsService _settingsService;
    private readonly ISecretStore _secretStore;
    private readonly LogRedactor? _redactor;
    private ProviderSchema? _memoryCache;
    private string? _memoryCacheTag;

    public string CacheDirectory => _cacheDir;

    public ProviderCatalogService(
        string userDataRoot,
        ITranslationBackend? backend,
        SettingsService settingsService,
        ISecretStore secretStore,
        LogRedactor? redactor = null)
    {
        _cacheDir = Path.Combine(Path.GetFullPath(userDataRoot), "cache");
        _backend = backend;
        _settingsService = settingsService;
        _secretStore = secretStore;
        _redactor = redactor;
    }

    public static bool RequiresExternalCommandWarning(string? engineType)
        => !string.IsNullOrWhiteSpace(engineType) && ExternalCommandEngineTypes.Contains(engineType.Trim());

    public string GetCacheFilePath(string engineTag)
    {
        string safeTag = string.Concat((engineTag ?? "unknown").Select(c =>
            Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.Combine(_cacheDir, $"describe-{safeTag}.json");
    }

    public async Task<ProviderSchema> GetSchemaAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        string engineTag = _backend?.Engine.Tag ?? "none";
        if (!forceRefresh && _memoryCache is not null && string.Equals(_memoryCacheTag, engineTag, StringComparison.Ordinal))
        {
            return _memoryCache;
        }

        string cachePath = GetCacheFilePath(engineTag);
        if (!forceRefresh && File.Exists(cachePath))
        {
            try
            {
                string cachedJson = await File.ReadAllTextAsync(cachePath, Encoding.UTF8, ct).ConfigureAwait(false);
                ProviderSchema? cached = JsonSerializer.Deserialize<ProviderSchema>(cachedJson, JsonOpts);
                if (cached is not null && cached.Providers.Count > 0)
                {
                    _memoryCache = cached;
                    _memoryCacheTag = engineTag;
                    return cached;
                }
            }
            catch
            {
                // Re-fetch from bridge if cache is corrupt.
            }
        }

        if (_backend is null)
        {
            return new ProviderSchema("none", Array.Empty<ProviderEntrySchema>());
        }

        ProviderSchema fresh = await _backend.DescribeProvidersAsync(ct).ConfigureAwait(false);
        _memoryCache = fresh;
        _memoryCacheTag = engineTag;

        try
        {
            Directory.CreateDirectory(_cacheDir);
            // Invalidate stale describe-*.json files from older engine tags
            foreach (string old in Directory.EnumerateFiles(_cacheDir, "describe-*.json"))
            {
                if (!string.Equals(Path.GetFullPath(old), Path.GetFullPath(cachePath), StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(old); } catch { }
                }
            }
            string json = JsonSerializer.Serialize(fresh, JsonOpts);
            await File.WriteAllTextAsync(cachePath, json, Utf8NoBom, ct).ConfigureAwait(false);
        }
        catch
        {
            // Cache write failure is non-fatal.
        }

        return fresh;
    }

    public async Task<ProviderProfile> SaveProfileAsync(
        Guid? existingProfileId,
        string displayName,
        string engineType,
        IReadOnlyDictionary<string, JsonElement> nonSecretFields,
        IReadOnlyDictionary<string, string>? newSecrets,
        CancellationToken ct = default)
    {
        Guid profileId = existingProfileId ?? Guid.NewGuid();
        ProviderProfile? existing = _settingsService.Current.Providers.FirstOrDefault(p => p.Id == profileId);
        var secretRefs = existing is not null
            ? new Dictionary<string, string>(existing.SecretRefs, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        if (newSecrets is not null)
        {
            foreach (var kv in newSecrets)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                string secretKey = BuildProfileSecretKey(profileId, kv.Key);
                string trimmedSecret = kv.Value.Trim();
                _redactor?.RegisterSecret(trimmedSecret);
                await _secretStore.SetAsync(secretKey, trimmedSecret, ct).ConfigureAwait(false);
                secretRefs[kv.Key] = secretKey;
            }
        }

        var profile = new ProviderProfile(
            Id: profileId,
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? engineType : displayName.Trim(),
            EngineType: engineType,
            Fields: new Dictionary<string, JsonElement>(nonSecretFields, StringComparer.Ordinal),
            SecretRefs: secretRefs);

        await _settingsService.UpdateAsync(s =>
        {
            var list = s.Providers.Where(p => p.Id != profileId).ToList();
            list.Add(profile);
            return s with { Providers = list };
        }, ct).ConfigureAwait(false);

        return profile;
    }

    public async Task<bool> DeleteProfileAsync(Guid profileId, CancellationToken ct = default)
    {
        if (profileId == SettingsService.DefaultSiliconFlowProfileId) return false;
        ProviderProfile? existing = _settingsService.Current.Providers.FirstOrDefault(p => p.Id == profileId);
        if (existing is null) return false;

        foreach (string secretKey in existing.SecretRefs.Values)
        {
            await _secretStore.DeleteAsync(secretKey, ct).ConfigureAwait(false);
        }

        await _settingsService.UpdateAsync(s =>
        {
            var remaining = s.Providers.Where(p => p.Id != profileId).ToList();
            Guid? nextDefault = s.Translation.DefaultProviderProfileId == profileId
                ? (remaining.FirstOrDefault()?.Id ?? SettingsService.DefaultSiliconFlowProfileId)
                : s.Translation.DefaultProviderProfileId;
            return s with
            {
                Providers = remaining,
                Translation = s.Translation with { DefaultProviderProfileId = nextDefault }
            };
        }, ct).ConfigureAwait(false);

        return true;
    }

    public async Task<string> GetMaskedSecretDisplayAsync(ProviderProfile profile, string fieldName, CancellationToken ct = default)
    {
        if (!profile.SecretRefs.TryGetValue(fieldName, out string? secretKey)) return string.Empty;
        string? raw = await _secretStore.GetAsync(secretKey, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return raw.Length <= 4 ? "••••••••" : "••••••••" + raw[^4..];
    }

    public static string BuildProfileSecretKey(Guid profileId, string fieldName)
        => $"profile/{profileId:N}/{fieldName.ToLowerInvariant()}";
}
