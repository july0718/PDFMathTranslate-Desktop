using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using PDFMathTranslate.App;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Backend;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// UI-03 (SettingsViewModel dynamic provider form, DPAPI masking, rate limit, GlossaryViewModel,
/// enhance_compatibility link, enqueue-time snapshot isolation) and
/// UI-12 (ko/en live switching + automated zero-missing-key parity check across Strings.{ko,en}.resx).
/// </summary>
public sealed class SettingsAndLocalizationTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 8, 20, 0, TimeSpan.Zero);
    }

    private sealed class FakeBackend : ITranslationBackend
    {
        public EngineDescriptor Engine { get; } = new("v2.10.2", @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");
        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();
        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct) => throw new NotImplementedException();

        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct)
            => Task.FromResult(new ProviderSchema(
                Engine.Tag,
                new[]
                {
                    new ProviderEntrySchema("OpenAI", "OpenAI", new[]
                    {
                        new ProviderFieldSchema("openai_api_key", "str", true, true, null, "API Key"),
                        new ProviderFieldSchema("openai_model", "str", false, false, JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone(), "Model")
                    })
                }));
    }

    private sealed class FakeFileSystem : IFileSystem
    {
        public bool FileExists(string path) => true;
        public bool DirectoryExists(string path) => true;
        public void CreateDirectory(string path) { }
        public long GetFileLength(string path) => 512;
        public DateTimeOffset GetLastWriteTimeUtc(string path) => DateTimeOffset.UtcNow;
        public bool IsReparsePoint(string path) => false;
        public long GetAvailableFreeSpaceBytes(string path) => 10_000_000_000;
    }

    private sealed class FakePdfInspector : IPdfInspector
    {
        public Task<PdfDocumentInfo> InspectAsync(string filePath, CancellationToken ct)
            => Task.FromResult(new PdfDocumentInfo(filePath, true, false, 3, 512));
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PDFMathTranslate-Desktop.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void UI_12_Localization_KoEnSwitching_AndZeroMissingResourceKeys()
    {
        string repoRoot = FindRepoRoot();
        string koPath = Path.Combine(repoRoot, "src", "App", "Resources", "Strings.ko.resx");
        string enPath = Path.Combine(repoRoot, "src", "App", "Resources", "Strings.en.resx");
        Assert.True(File.Exists(koPath));
        Assert.True(File.Exists(enPath));

        static Dictionary<string, string> ReadResx(string path) =>
            XDocument.Load(path)
                .Descendants("data")
                .ToDictionary(
                    e => e.Attribute("name")!.Value,
                    e => e.Element("value")?.Value ?? string.Empty,
                    StringComparer.Ordinal);

        Dictionary<string, string> ko = ReadResx(koPath);
        Dictionary<string, string> en = ReadResx(enPath);

        Assert.NotEmpty(ko);
        List<string> missingInEn = ko.Keys.Except(en.Keys).ToList();
        List<string> missingInKo = en.Keys.Except(ko.Keys).ToList();
        Assert.Empty(missingInEn);
        Assert.Empty(missingInKo);
        Assert.All(ko.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        Assert.All(en.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));

        var loc = new LocalizationService();
        Assert.Equal("ko", loc.CurrentLanguage);
        Assert.Equal("문서 번역", loc["NavTranslate"]);

        loc.SetLanguage("en");
        Assert.Equal("en", loc.CurrentLanguage);
        Assert.Equal("Translate", loc["NavTranslate"]);
        Assert.Equal("Settings", loc["NavSettings"]);

        loc.SetLanguage("ko");
        Assert.Equal("설정", loc["NavSettings"]);
    }

    [Fact]
    public async Task UI_03_SettingsDynamicProfile_Masking_EnhanceCompatibility_AndSnapshotIsolation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsStore = new JsonSettingsStore(tempDir);
            var settingsService = new SettingsService(settingsStore, Path.Combine(tempDir, "out"));
            await settingsService.LoadAsync(CancellationToken.None);
            var secretStore = new DpapiSecretStore(tempDir);
            var backend = new FakeBackend();
            var catalog = new ProviderCatalogService(tempDir, backend, settingsService, secretStore);
            var loc = new LocalizationService();
            var ctx = new ShellContext("1.3.0", tempDir, tempDir, backend.Engine);
            var shellVm = new ShellViewModel(ctx);

            var jobStore = new SqliteJobStore(tempDir);
            await jobStore.InitializeAsync(CancellationToken.None);
            await using var coord = new JobCoordinator(
                jobStore, secretStore, backend, new FakeClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1, startPaused: true);
            var queueSvc = new TranslationQueueService(coord);

            var translateVm = new TranslateViewModel(
                new DocumentService(new FakeFileSystem(), new FakePdfInspector()),
                settingsService, secretStore, backend,
                (r, _, _) => new[] { r.MonoPath! }, shellVm, Path.Combine(tempDir, "jobs"), queueSvc);

            var settingsVm = new SettingsViewModel(settingsService, catalog, backend, loc, translateVm, ctx);

            // 1. Dynamic form save: secret cleared from input, masked, never in settings.json or describe cache
            await settingsVm.LoadProviderCatalogCommand.ExecuteAsync(null);
            Assert.Single(settingsVm.AvailableProviders);
            settingsVm.ProfileDisplayName = "Work OpenAI";
            DynamicProviderFieldViewModel keyField = settingsVm.DynamicFields.Single(f => f.IsSecret);
            const string secretVal = "sk-ui03-fake-secret-4321";
            keyField.Value = secretVal;

            await settingsVm.SaveProviderProfileCommand.ExecuteAsync(null);
            Assert.Equal(string.Empty, keyField.Value);
            Assert.Equal("••••••••4321", keyField.MaskedSavedDisplay);
            string settingsJson = await File.ReadAllTextAsync(Path.Combine(tempDir, "settings.json"));
            Assert.DoesNotContain(secretVal, settingsJson, StringComparison.Ordinal);

            // 2. enhance_compatibility linked checkboxes
            translateVm.EnhanceCompatibility = true;
            Assert.True(translateVm.SkipClean);
            Assert.True(translateVm.DisableRichTextTranslate);

            // 3. Rate limit apply & snapshot isolation for already-enqueued job
            settingsVm.SelectedRateLimitMode = RateLimitMode.Rpm;
            settingsVm.RpmInput = 300; // qps = 5, pool = 50
            await settingsVm.ApplyRateLimitCommand.ExecuteAsync(null);
            Assert.Equal(5, translateVm.Qps);
            Assert.Equal(50, translateVm.PoolMaxWorkers);

            await translateVm.AddFilesAsync(new[] { Path.Combine(tempDir, "snap.pdf") });
            await translateVm.StartTranslationCommand.ExecuteAsync(null);
            TranslationJobSnapshot enqueued = Assert.Single(queueSvc.GetSnapshots());
            Assert.Contains("\"Qps\":5", enqueued.OptionsJson ?? string.Empty);

            // Changing settings AFTER enqueue must NOT alter already-enqueued job snapshot
            settingsVm.RpmInput = 600; // qps = 10
            await settingsVm.ApplyRateLimitCommand.ExecuteAsync(null);
            TranslationJobSnapshot? persistedAfter = await jobStore.GetByIdAsync(enqueued.Id, CancellationToken.None);
            Assert.Contains("\"Qps\":5", persistedAfter?.OptionsJson ?? string.Empty);

            // 4. GlossaryViewModel managed save
            var glVm = new GlossaryViewModel(new GlossaryService(tempDir));
            glVm.GlossaryNameInput = "physics";
            glVm.Entries.Add(new EditableGlossaryEntry { Source = "Photon", Target = "광자", TargetLanguage = "ko" });
            glVm.SaveCurrentGlossary();
            Assert.False(glVm.HasError);
            Assert.Single(glVm.Glossaries);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
