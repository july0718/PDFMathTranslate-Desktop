using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Backend;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

/// <summary>
/// Verifies ProviderCatalogService (describe disk cache + engine-tag invalidation + DPAPI multi-profile CRUD
/// with zero plaintext secrets in cache/settings.json), GlossaryService (managed + external),
/// SqliteJobStore job_glossaries persistence, and missing-glossary pre-check.
/// </summary>
public sealed class ProviderCatalogAndGlossaryStoreTests
{
    private sealed class FakeDescribeBackend : ITranslationBackend
    {
        public int DescribeCallCount { get; private set; }
        public EngineDescriptor Engine { get; }
        public FakeDescribeBackend(string tag) => Engine = new(tag, @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");

        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();
        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct) => throw new NotImplementedException();

        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct)
        {
            DescribeCallCount++;
            return Task.FromResult(new ProviderSchema(
                Engine.Tag,
                new[]
                {
                    new ProviderEntrySchema("OpenAI", "OpenAI", new[]
                    {
                        new ProviderFieldSchema("openai_api_key", "str", true, true, null, "API Key"),
                        new ProviderFieldSchema("openai_model", "str", false, false, JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone(), "Model")
                    }),
                    new ProviderEntrySchema("CLITranslator", "CLI Translator", Array.Empty<ProviderFieldSchema>())
                }));
        }
    }

    [Fact]
    public async Task ProviderCatalogService_CachesDescribeByEngineTag_InvalidatesOnChange_AndNeverLeaksSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsStore = new JsonSettingsStore(tempDir);
            var settingsService = new SettingsService(settingsStore, Path.Combine(tempDir, "out"));
            await settingsService.LoadAsync(CancellationToken.None);
            var secretStore = new DpapiSecretStore(tempDir);

            // 1. First describe hits backend and writes userdata\cache\describe-v2.10.2.json
            var backend1 = new FakeDescribeBackend("v2.10.2");
            var catalog1 = new ProviderCatalogService(tempDir, backend1, settingsService, secretStore);
            ProviderSchema s1 = await catalog1.GetSchemaAsync();
            Assert.Equal(1, backend1.DescribeCallCount);
            Assert.Equal(2, s1.Providers.Count);
            Assert.True(File.Exists(catalog1.GetCacheFilePath("v2.10.2")));

            // 2. Second catalog instance with same engine tag reads from disk cache without calling backend
            var backend1b = new FakeDescribeBackend("v2.10.2");
            var catalog1b = new ProviderCatalogService(tempDir, backend1b, settingsService, secretStore);
            ProviderSchema s1b = await catalog1b.GetSchemaAsync();
            Assert.Equal(0, backend1b.DescribeCallCount);
            Assert.Equal(2, s1b.Providers.Count);

            // 3. Engine tag change invalidates old cache file
            var backend2 = new FakeDescribeBackend("v2.11.0");
            var catalog2 = new ProviderCatalogService(tempDir, backend2, settingsService, secretStore);
            await catalog2.GetSchemaAsync();
            Assert.Equal(1, backend2.DescribeCallCount);
            Assert.False(File.Exists(catalog1.GetCacheFilePath("v2.10.2")));
            Assert.True(File.Exists(catalog2.GetCacheFilePath("v2.11.0")));

            // 4. Multi-profile CRUD: secret stored ONLY in DPAPI, masked display, never in settings.json or describe cache
            const string fakeSecret = "sk-phase6-secret-value-9876";
            var nonSecrets = new Dictionary<string, JsonElement>
            {
                ["openai_model"] = JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone()
            };
            ProviderProfile saved = await catalog2.SaveProfileAsync(
                null,
                "My OpenAI",
                "OpenAI",
                nonSecrets,
                new Dictionary<string, string> { ["openai_api_key"] = fakeSecret });

            Assert.Equal("••••••••9876", await catalog2.GetMaskedSecretDisplayAsync(saved, "openai_api_key"));
            string settingsJson = await File.ReadAllTextAsync(Path.Combine(tempDir, "settings.json"));
            string cacheJson = await File.ReadAllTextAsync(catalog2.GetCacheFilePath("v2.11.0"));
            Assert.DoesNotContain(fakeSecret, settingsJson, StringComparison.Ordinal);
            Assert.DoesNotContain(fakeSecret, cacheJson, StringComparison.Ordinal);
            Assert.True(ProviderCatalogService.RequiresExternalCommandWarning("CLITranslator"));
            Assert.True(ProviderCatalogService.RequiresExternalCommandWarning("ClaudeCode"));
            Assert.False(ProviderCatalogService.RequiresExternalCommandWarning("OpenAI"));

            // Delete profile removes its DPAPI secret too
            Assert.True(await catalog2.DeleteProfileAsync(saved.Id));
            Assert.Null(await secretStore.GetAsync(saved.SecretRefs["openai_api_key"], CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GlossaryService_JobGlossariesTable_AndMissingGlossaryPreCheck()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-glstore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var glService = new GlossaryService(tempDir);
            GlossaryFileRecord managed = glService.SaveManagedGlossary("ai-terms", new[]
            {
                new GlossaryEntry("Transformer", "트랜스포머", "ko")
            });
            Assert.True(managed.IsManagedInUserData);
            Assert.True(File.Exists(managed.FilePath));

            string extPath = Path.Combine(tempDir, "external.csv");
            await File.WriteAllTextAsync(extPath, "source,target,tgt_lng\nAttention,어텐션,ko\n", Encoding.UTF8);
            Assert.True(glService.RegisterExternalGlossary(extPath).IsValid);

            IReadOnlyList<GlossaryFileRecord> list = glService.ListGlossaries();
            Assert.Equal(2, list.Count);

            // Persist job with attached glossary paths -> stored in job_glossaries table
            var store = new SqliteJobStore(tempDir);
            await store.InitializeAsync(CancellationToken.None);
            var opts = new TranslationOptions { GlossaryPaths = new[] { managed.FilePath, extPath } };
            var payload = new PersistedJobPayload(opts);
            string optsJson = JsonSerializer.Serialize(payload);
            var snap = new TranslationJobSnapshot(
                "job-gl-1", 1, null, JobState.Queued, 0, Path.Combine(tempDir, "in.pdf"),
                100, null, 1, tempDir, "v2.10.2", SettingsService.DefaultSiliconFlowProfileId,
                "SiliconFlowFree", "SiliconFlow Free", DateTimeOffset.UtcNow, null, null, 0, null, null, null, optsJson);
            await store.UpsertAsync(snap, optsJson, CancellationToken.None);

            IReadOnlyList<string> persistedGlossaries = await store.ListJobGlossariesAsync("job-gl-1", CancellationToken.None);
            Assert.Equal(2, persistedGlossaries.Count);
            Assert.Contains(managed.FilePath, persistedGlossaries);
            Assert.Contains(extPath, persistedGlossaries);

            // Missing glossary file triggers clear error before translation starts
            File.Delete(extPath);
            string? err = GlossaryService.ValidateAttachedPathsExist(opts.GlossaryPaths);
            Assert.NotNull(err);
            Assert.Contains("첨부된 용어집 파일을 찾을 수 없습니다", err);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
