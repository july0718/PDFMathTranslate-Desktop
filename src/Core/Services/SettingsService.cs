using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

/// <summary>
/// Manages immutable AppSettings in memory, ensuring a default SiliconFlowFree profile
/// and default output folder exist on first run.
/// </summary>
public sealed class SettingsService
{
    public static readonly Guid DefaultSiliconFlowProfileId = new("11111111-1111-1111-1111-111111111111");

    private readonly ISettingsStore _store;
    private readonly string _defaultOutputFolder;
    private AppSettings _current;

    public AppSettings Current => _current;
    public event Action<AppSettings>? SettingsChanged;

    public SettingsService(ISettingsStore store, string? defaultOutputFolder = null)
    {
        _store = store;
        _defaultOutputFolder = defaultOutputFolder
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PDFMathTranslate");
        _current = CreateDefaultSettings(_defaultOutputFolder);
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct)
    {
        AppSettings loaded = await _store.LoadAsync(ct).ConfigureAwait(false);
        _current = EnsureDefaults(loaded, _defaultOutputFolder);
        SettingsChanged?.Invoke(_current);
        return _current;
    }

    public async Task UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken ct)
    {
        AppSettings next = EnsureDefaults(updater(_current), _defaultOutputFolder);
        await _store.SaveAsync(next, ct).ConfigureAwait(false);
        _current = next;
        SettingsChanged?.Invoke(_current);
    }

    public static AppSettings CreateDefaultSettings(string defaultOutputFolder)
    {
        var defaultProfile = new ProviderProfile(
            Id: DefaultSiliconFlowProfileId,
            DisplayName: "SiliconFlow Free",
            EngineType: "SiliconFlowFree",
            Fields: new Dictionary<string, JsonElement>(),
            SecretRefs: new Dictionary<string, string>());

        return new AppSettings
        {
            SchemaVersion = 1,
            Translation = new TranslationDefaults
            {
                DefaultLangIn = "en",
                DefaultLangOut = "ko",
                DefaultProviderProfileId = DefaultSiliconFlowProfileId,
                OutputFolder = defaultOutputFolder,
                MaxConcurrentJobs = 1,
                AutoStartQueue = true
            },
            Providers = new[] { defaultProfile }
        };
    }

    private static AppSettings EnsureDefaults(AppSettings settings, string defaultOutputFolder)
    {
        List<ProviderProfile> providers = settings.Providers.Count > 0
            ? settings.Providers.ToList()
            : new List<ProviderProfile>
            {
                new(
                    DefaultSiliconFlowProfileId,
                    "SiliconFlow Free",
                    "SiliconFlowFree",
                    new Dictionary<string, JsonElement>(),
                    new Dictionary<string, string>())
            };

        Guid defaultProfileId = settings.Translation.DefaultProviderProfileId is Guid pid &&
                                providers.Any(p => p.Id == pid)
            ? pid
            : providers[0].Id;

        string outputFolder = string.IsNullOrWhiteSpace(settings.Translation.OutputFolder)
            ? defaultOutputFolder
            : settings.Translation.OutputFolder;

        return settings with
        {
            Providers = providers,
            Translation = settings.Translation with
            {
                DefaultProviderProfileId = defaultProfileId,
                OutputFolder = outputFolder,
                MaxConcurrentJobs = Math.Clamp(settings.Translation.MaxConcurrentJobs, 1, 2)
            }
        };
    }
}
