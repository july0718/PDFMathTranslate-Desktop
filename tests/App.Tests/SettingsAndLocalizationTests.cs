using System.Collections.Concurrent;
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
using PDFMathTranslate.Infrastructure.Logging;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// UI-03 (SettingsViewModel dynamic provider form, DPAPI masking across save/reselect/restart,
/// TranslateViewModel profile & glossary synchronization, UI-thread-only SynchronizationContext safety,
/// per-secret legacy config import + env-var expansion, rate limit, enhance_compatibility link,
/// enqueue-time snapshot isolation) and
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
        public string? LastImportedPath { get; private set; }
        public bool LastIncludeSecrets { get; private set; }
        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct) => throw new NotImplementedException();

        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct)
            => ImportLegacyConfigAsync(tomlPath, includeSecrets: false, ct);

        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, bool includeSecrets, CancellationToken ct)
        {
            LastImportedPath = tomlPath;
            LastIncludeSecrets = includeSecrets;
            return Task.FromResult(new LegacyConfigImport(
                SourcePath: tomlPath,
                LangIn: "en",
                LangOut: "ko",
                Qps: 6,
                SelectedService: "openai", // Intentionally lowercase to verify canonical EngineType normalization
                NonSecretFields: new Dictionary<string, JsonElement>
                {
                    ["openai_model"] = JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone()
                },
                SecretFieldNames: new[] { "openai_api_key", "deepl_auth_key" },
                ConsentedSecrets: includeSecrets
                    ? new Dictionary<string, string>
                    {
                        ["openai_api_key"] = "sk-fixture-selected-1111",
                        ["deepl_auth_key"] = "dl-fixture-unselected-2222"
                    }
                    : null));
        }

        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct)
            => Task.FromResult(new ProviderSchema(
                Engine.Tag,
                new[]
                {
                    new ProviderEntrySchema("SiliconFlowFree", "SiliconFlow Free", Array.Empty<ProviderFieldSchema>()),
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

    /// <summary>
    /// Simulates WPF's single-threaded Dispatcher SynchronizationContext on a dedicated STA thread,
    /// enabling deterministic testing that ViewModel collection/command notifications never fire off-thread.
    /// </summary>
    private sealed class SingleThreadUiContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public int UiThreadId => _thread.ManagedThreadId;

        public SingleThreadUiContext()
        {
            _thread = new Thread(RunLoop) { IsBackground = true, Name = "UI-03-Test-Dispatcher" };
            _thread.Start();
        }

        private void RunLoop()
        {
            SetSynchronizationContext(this);
            foreach (var (cb, state) in _queue.GetConsumingEnumerable())
            {
                cb(state);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public Task RunOnUiThreadAsync(Func<Task> action)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        public Task FlushAsync() => RunOnUiThreadAsync(() => Task.CompletedTask);

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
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
    public async Task UI_03_SettingsDynamicProfile_MaskingPersistence_ProfileSync_GlossaryFlow_AndSnapshotIsolation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var uiCtx = new SingleThreadUiContext();
            await uiCtx.RunOnUiThreadAsync(async () =>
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

                var settingsVm = new SettingsViewModel(
                    settingsService, catalog, backend, loc, translateVm, ctx, autoDetectLegacyConfig: false);

                // Default profile is SiliconFlow Free
                Assert.Equal(SettingsService.DefaultSiliconFlowProfileId, translateVm.SelectedSavedProfile?.Id);

                // 1. Dynamic form save: secret cleared from input, masked immediately, HasMaskedSaved raises PropertyChanged,
                //    and never appears in settings.json or describe cache.
                await settingsVm.LoadProviderCatalogCommand.ExecuteAsync(null);
                Assert.Equal(2, settingsVm.AvailableProviders.Count);

                settingsVm.StartNewProfile();
                settingsVm.SelectedSchemaProvider = settingsVm.AvailableProviders.Single(p => p.EngineType == "OpenAI");
                settingsVm.ProfileDisplayName = "Work OpenAI";
                DynamicProviderFieldViewModel keyField = settingsVm.DynamicFields.Single(f => f.IsSecret);

                var changedProps = new List<string>();
                keyField.PropertyChanged += (_, e) => { if (e.PropertyName is not null) changedProps.Add(e.PropertyName); };

                const string secretVal = "sk-ui03-fake-secret-4321";
                keyField.Value = secretVal;

                await settingsVm.SaveProviderProfileCommand.ExecuteAsync(null);
                Assert.Equal(string.Empty, keyField.Value);
                Assert.Equal("••••••••4321", keyField.MaskedSavedDisplay);
                Assert.True(keyField.HasMaskedSaved);
                Assert.Contains(nameof(DynamicProviderFieldViewModel.HasMaskedSaved), changedProps);

                string settingsJson = await File.ReadAllTextAsync(Path.Combine(tempDir, "settings.json"));
                Assert.DoesNotContain(secretVal, settingsJson, StringComparison.Ordinal);

                // Drain posted UI SyncFromSettings cleanly on the single UI thread
                await uiCtx.FlushAsync();

                // Adding a new profile in Settings must NOT hijack TranslatePage's default selection (SiliconFlow Free)
                Assert.Equal(SettingsService.DefaultSiliconFlowProfileId, translateVm.SelectedSavedProfile?.Id);

                // 2. Re-selecting profile restores masked secret from DPAPI
                ProviderProfile siliconProfile = settingsVm.SavedProfiles.Single(p => p.EngineType == "SiliconFlowFree");
                ProviderProfile workProfile = settingsVm.SavedProfiles.Single(p => p.DisplayName == "Work OpenAI");
                await settingsVm.LoadProfileIntoFormAsync(siliconProfile);
                Assert.Empty(settingsVm.DynamicFields);
                await settingsVm.LoadProfileIntoFormAsync(workProfile);
                DynamicProviderFieldViewModel reloadedKeyField = settingsVm.DynamicFields.Single(f => f.IsSecret);
                Assert.Equal("••••••••4321", reloadedKeyField.MaskedSavedDisplay);
                Assert.True(reloadedKeyField.HasMaskedSaved);

                // 3. Simulated app restart: fresh SettingsService + fresh SettingsViewModel restores masked display
                var restartedSettingsSvc = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "out"));
                await restartedSettingsSvc.LoadAsync(CancellationToken.None);
                var restartedCatalog = new ProviderCatalogService(tempDir, backend, restartedSettingsSvc, new DpapiSecretStore(tempDir));
                var restartedSettingsVm = new SettingsViewModel(
                    restartedSettingsSvc, restartedCatalog, backend, loc, translateVm, ctx, autoDetectLegacyConfig: false);
                await restartedSettingsVm.LoadProviderCatalogCommand.ExecuteAsync(null);
                ProviderProfile restartedWork = restartedSettingsVm.SavedProfiles.Single(p => p.DisplayName == "Work OpenAI");
                await restartedSettingsVm.LoadProfileIntoFormAsync(restartedWork);
                DynamicProviderFieldViewModel restartedKeyField = restartedSettingsVm.DynamicFields.Single(f => f.IsSecret);
                Assert.Equal("••••••••4321", restartedKeyField.MaskedSavedDisplay);
                Assert.True(reloadedKeyField.HasMaskedSaved);
                Assert.True(restartedKeyField.HasMaskedSaved);

                // 4. TranslateViewModel.SavedProfiles strictly equals SettingsService.Current.Providers
                Assert.Equal(
                    settingsService.Current.Providers.Select(p => p.Id).OrderBy(x => x),
                    translateVm.SavedProfiles.Select(p => p.Id).OrderBy(x => x));
                Assert.Equal(
                    settingsService.Current.Providers.Select(p => p.DisplayName).OrderBy(x => x),
                    translateVm.SavedProfiles.Select(p => p.DisplayName).OrderBy(x => x));

                // 5. enhance_compatibility linked checkboxes
                translateVm.EnhanceCompatibility = true;
                Assert.True(translateVm.SkipClean);
                Assert.True(translateVm.DisableRichTextTranslate);

                // 6. Glossary registration -> settings.glossaries -> TranslateViewModel checklist -> job_glossaries
                string mockRecycleBin = Path.Combine(tempDir, "mock-recycle-bin");
                Directory.CreateDirectory(mockRecycleBin);
                var recycledPaths = new List<string>();
                var glService = new GlossaryService(tempDir, settingsService, deleteManagedFileAction: p =>
                {
                    recycledPaths.Add(p);
                    File.Move(p, Path.Combine(mockRecycleBin, Path.GetFileName(p)), overwrite: true);
                });
                var glVm = new GlossaryViewModel(glService);
                Assert.False(glVm.HasSelectedGlossary);
                Assert.False(glVm.DeleteSelectedGlossaryCommand.CanExecute(null));

                glVm.GlossaryNameInput = "physics";
                glVm.EnabledByDefaultInput = true;
                glVm.Entries.Add(new EditableGlossaryEntry { Source = "Photon", Target = "광자", TargetLanguage = "ko" });
                await glVm.SaveCurrentGlossaryCommand.ExecuteAsync(null);
                await uiCtx.FlushAsync();

                Assert.False(glVm.HasError);
                Assert.Single(glVm.Glossaries);
                Assert.Equal("앱 관리", glVm.Glossaries[0].LocationLabel);
                Assert.True(glVm.HasSelectedGlossary);
                Assert.True(glVm.DeleteSelectedGlossaryCommand.CanExecute(null));
                Assert.Single(settingsService.Current.Glossaries);
                Assert.True(settingsService.Current.Glossaries[0].EnabledByDefault);

                // TranslateViewModel immediately reflects the glossary with IsSelected == true (EnabledByDefault)
                SelectableGlossaryItem managedItem = Assert.Single(translateVm.ManagedGlossaries);
                Assert.Equal("physics", managedItem.Name);
                Assert.True(managedItem.IsSelected);

                // 7. Rate limit apply & snapshot isolation + job_glossaries persistence
                settingsVm.SelectedRateLimitMode = RateLimitMode.Rpm;
                settingsVm.RpmInput = 300; // qps = 5, pool = 50
                await settingsVm.ApplyRateLimitCommand.ExecuteAsync(null);
                await uiCtx.FlushAsync();
                Assert.Equal(5, translateVm.Qps);
                Assert.Equal(50, translateVm.PoolMaxWorkers);

                translateVm.SelectedSavedProfile = translateVm.SavedProfiles.Single(p => p.DisplayName == "Work OpenAI");
                await translateVm.AddFilesAsync(new[] { Path.Combine(tempDir, "snap.pdf") });
                await translateVm.StartTranslationCommand.ExecuteAsync(null);
                await uiCtx.FlushAsync();

                TranslationJobSnapshot enqueued = Assert.Single(queueSvc.GetSnapshots());
                Assert.Contains("\"Qps\":5", enqueued.OptionsJson ?? string.Empty);

                IReadOnlyList<string> recordedGlossaries = await jobStore.ListJobGlossariesAsync(enqueued.Id, CancellationToken.None);
                Assert.Single(recordedGlossaries);
                Assert.EndsWith("physics.csv", recordedGlossaries[0], StringComparison.OrdinalIgnoreCase);

                // Changing settings AFTER enqueue must NOT alter already-enqueued job snapshot
                settingsVm.RpmInput = 600; // qps = 10
                await settingsVm.ApplyRateLimitCommand.ExecuteAsync(null);
                await uiCtx.FlushAsync();
                TranslationJobSnapshot? persistedAfter = await jobStore.GetByIdAsync(enqueued.Id, CancellationToken.None);
                Assert.Contains("\"Qps\":5", persistedAfter?.OptionsJson ?? string.Empty);

                // 8. Deleting selected managed glossary invokes recycle-bin delegate rather than direct hard delete
                await glVm.DeleteSelectedGlossaryCommand.ExecuteAsync(null);
                await uiCtx.FlushAsync();
                Assert.Empty(glVm.Glossaries);
                Assert.Empty(settingsService.Current.Glossaries);
                Assert.Empty(translateVm.ManagedGlossaries);
                Assert.Single(recycledPaths);
                Assert.EndsWith("physics.csv", recycledPaths[0], StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UI_03_ViewModelUpdates_NeverTouchCollectionsOrCommandsOffUiThread()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui03-thread-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var uiCtx = new SingleThreadUiContext();
            var offThreadViolations = new ConcurrentBag<string>();

            await uiCtx.RunOnUiThreadAsync(async () =>
            {
                var settingsService = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "out"));
                await settingsService.LoadAsync(CancellationToken.None);
                var secretStore = new DpapiSecretStore(tempDir);
                var backend = new FakeBackend();
                var catalog = new ProviderCatalogService(tempDir, backend, settingsService, secretStore);
                var loc = new LocalizationService();
                var ctx = new ShellContext("1.3.0", tempDir, tempDir, backend.Engine);
                var shellVm = new ShellViewModel(ctx);

                var translateVm = new TranslateViewModel(
                    new DocumentService(new FakeFileSystem(), new FakePdfInspector()),
                    settingsService, secretStore, backend,
                    (r, _, _) => new[] { r.MonoPath! }, shellVm, Path.Combine(tempDir, "jobs"));

                void AssertUiThread(string source)
                {
                    if (Environment.CurrentManagedThreadId != uiCtx.UiThreadId)
                    {
                        offThreadViolations.Add($"{source} fired on thread {Environment.CurrentManagedThreadId} instead of UI thread {uiCtx.UiThreadId}");
                    }
                }

                translateVm.SavedProfiles.CollectionChanged += (_, _) => AssertUiThread("TranslateVM.SavedProfiles");
                translateVm.ManagedGlossaries.CollectionChanged += (_, _) => AssertUiThread("TranslateVM.ManagedGlossaries");
                translateVm.StartTranslationCommand.CanExecuteChanged += (_, _) => AssertUiThread("TranslateVM.StartTranslationCommand");

                var settingsVm = new SettingsViewModel(
                    settingsService, catalog, backend, loc, translateVm, ctx, autoDetectLegacyConfig: false);
                settingsVm.SavedProfiles.CollectionChanged += (_, _) => AssertUiThread("SettingsVM.SavedProfiles");
                settingsVm.DynamicFields.CollectionChanged += (_, _) => AssertUiThread("SettingsVM.DynamicFields");

                await settingsVm.LoadProviderCatalogCommand.ExecuteAsync(null);
                settingsVm.StartNewProfile();
                settingsVm.SelectedSchemaProvider = settingsVm.AvailableProviders.Single(p => p.EngineType == "OpenAI");
                settingsVm.ProfileDisplayName = "ThreadSafe OpenAI";
                settingsVm.DynamicFields.Single(f => f.IsSecret).Value = "sk-thread-check-9999";

                // SaveProviderProfileCommand awaits SettingsService.UpdateAsync (which uses ConfigureAwait(false))
                await settingsVm.SaveProviderProfileCommand.ExecuteAsync(null);

                var glVm = new GlossaryViewModel(new GlossaryService(tempDir, settingsService));
                glVm.GlossaryNameInput = "thread-glossary";
                glVm.EnabledByDefaultInput = true;
                glVm.Entries.Add(new EditableGlossaryEntry { Source = "Matrix", Target = "행렬", TargetLanguage = "ko" });
                await glVm.SaveCurrentGlossaryCommand.ExecuteAsync(null);
            });

            // Wait for any posted UI callbacks to drain
            await uiCtx.FlushAsync();
            Assert.Empty(offThreadViolations);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UI_03_LegacyConfigImport_ExpandsEnvVars_AndImportsOnlyCheckedSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui03-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        const string envVarName = "PMT_TEST_IMPORT_FIXTURE_DIR";
        try
        {
            string fixturePath = Path.Combine(tempDir, "fixture_config.v3.toml");
            await File.WriteAllTextAsync(fixturePath, "# fixture\nopenai = true\n");
            Environment.SetEnvironmentVariable(envVarName, tempDir);

            var settingsService = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "out"));
            await settingsService.LoadAsync(CancellationToken.None);
            var secretStore = new DpapiSecretStore(tempDir);
            var backend = new FakeBackend();
            var catalog = new ProviderCatalogService(tempDir, backend, settingsService, secretStore);
            var loc = new LocalizationService();
            var ctx = new ShellContext("1.3.0", tempDir, tempDir, backend.Engine);
            var shellVm = new ShellViewModel(ctx);
            var translateVm = new TranslateViewModel(
                new DocumentService(new FakeFileSystem(), new FakePdfInspector()),
                settingsService, secretStore, backend,
                (r, _, _) => new[] { r.MonoPath! }, shellVm, Path.Combine(tempDir, "jobs"));

            var settingsVm = new SettingsViewModel(
                settingsService, catalog, backend, loc, translateVm, ctx, autoDetectLegacyConfig: false);
            await settingsVm.LoadProviderCatalogCommand.ExecuteAsync(null);

            // Default selection on TranslateViewModel is SiliconFlow Free
            Assert.Equal(SettingsService.DefaultSiliconFlowProfileId, translateVm.SelectedSavedProfile?.Id);

            // Use %ENVVAR% syntax and verify expansion
            settingsVm.LegacyConfigPath = $"%{envVarName}%\\fixture_config.v3.toml";
            await settingsVm.PreviewLegacyConfigImportCommand.ExecuteAsync(null);

            Assert.False(settingsVm.HasError);
            Assert.True(settingsVm.HasImportPreview);
            Assert.Equal(fixturePath, backend.LastImportedPath);
            Assert.False(backend.LastIncludeSecrets);
            Assert.Equal(2, settingsVm.ImportedSecrets.Count);
            Assert.All(settingsVm.ImportedSecrets, item => Assert.False(item.IsSelected));

            // Select ONLY openai_api_key (leave deepl_auth_key unchecked)
            settingsVm.ImportedSecrets.Single(i => i.FieldName == "openai_api_key").IsSelected = true;
            await settingsVm.ExecuteLegacyConfigImportCommand.ExecuteAsync(null);

            Assert.False(settingsVm.HasError);
            Assert.True(backend.LastIncludeSecrets);
            Assert.Contains("평문", settingsVm.ImportPlaintextNotice);

            // EngineType normalized from "openai" -> canonical "OpenAI"
            ProviderProfile imported = settingsService.Current.Providers.Single(p => p.DisplayName == "OpenAI (가져옴)");
            Assert.Equal("OpenAI", imported.EngineType);
            Assert.True(imported.SecretRefs.ContainsKey("openai_api_key"));
            Assert.False(imported.SecretRefs.ContainsKey("deepl_auth_key"));

            // Re-importing the same source updates the existing "(가져옴)" profile instead of creating a duplicate
            await settingsVm.PreviewLegacyConfigImportCommand.ExecuteAsync(null);
            await settingsVm.ExecuteLegacyConfigImportCommand.ExecuteAsync(null);
            ProviderProfile[] allImported = settingsService.Current.Providers.Where(p => p.DisplayName == "OpenAI (가져옴)").ToArray();
            Assert.Single(allImported);
            Assert.Equal(imported.Id, allImported[0].Id);

            // Importing must NOT override TranslateViewModel's default SiliconFlow Free selection
            translateVm.SyncFromSettings();
            Assert.Equal(SettingsService.DefaultSiliconFlowProfileId, translateVm.SelectedSavedProfile?.Id);

            // Explicitly selecting the imported profile is preserved across subsequent settings updates
            translateVm.SelectedSavedProfile = translateVm.SavedProfiles.Single(p => p.Id == imported.Id);
            await settingsService.UpdateAsync(s => s with { Ui = s.Ui with { Theme = "Dark" } }, CancellationToken.None);
            translateVm.SyncFromSettings();
            Assert.Equal(imported.Id, translateVm.SelectedSavedProfile?.Id);

            string? storedOpenAi = await secretStore.GetAsync(imported.SecretRefs["openai_api_key"], CancellationToken.None);
            Assert.Equal("sk-fixture-selected-1111", storedOpenAi);
            IReadOnlyList<string> allKeys = await secretStore.ListKeysAsync(CancellationToken.None);
            Assert.Single(allKeys);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVarName, null);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ErrorMessageLocalizer_MapsCodesToConciseSummary_AndSeparatesRawDetail()
    {
        var err = new TranslationError(
            ErrorCode.InvalidProviderField,
            "Error.InvalidProviderField",
            "InvalidProviderFieldError",
            "usage: pmt_bridge.py [--very-long-argparse-dump]",
            Retryable: false);
        string? summary = ErrorMessageLocalizer.FormatSummary(err);
        string? detail = ErrorMessageLocalizer.FormatDetail(err);

        Assert.NotNull(summary);
        Assert.DoesNotContain("usage: pmt_bridge.py", summary!, StringComparison.Ordinal);
        Assert.Contains("허용되지 않은 필드", summary!, StringComparison.Ordinal);
        Assert.Equal("usage: pmt_bridge.py [--very-long-argparse-dump]", detail);
    }

    [Fact]
    public void GlobalExceptionFormatting_RedactsSecretsAndUserHomePaths()
    {
        var redactor = new LogRedactor();
        redactor.RegisterSecret("sk-super-secret-crash-9999");
        var ex = new InvalidOperationException(
            @"Crash at C:\Users\alice\docs\paper.pdf with key sk-proj-xxxx*****1234 and sk-super-secret-crash-9999");
        string safe = App.FormatRedactedException(ex, redactor);
        Assert.DoesNotContain(@"C:\Users\alice", safe, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-proj-xxxx*****1234", safe, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-super-secret-crash-9999", safe, StringComparison.Ordinal);
        Assert.Contains("<USER>", safe, StringComparison.Ordinal);
        Assert.Contains("sk-***", safe, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", safe, StringComparison.Ordinal);
    }
}
