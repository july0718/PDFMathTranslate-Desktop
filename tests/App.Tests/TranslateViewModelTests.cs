using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PDFMathTranslate.App;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// UT-VM-01: TranslateViewModel validation, CanExecute gating, progress stage/percent reporting,
/// DPAPI secret handoff, cancellation, and error display using purely in-memory/temp fakes.
/// </summary>
public sealed class TranslateViewModelTests
{
    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public AppSettings Stored { get; private set; } = new();
        public Task<AppSettings> LoadAsync(CancellationToken ct) => Task.FromResult(Stored);
        public Task SaveAsync(AppSettings settings, CancellationToken ct) { Stored = settings; return Task.CompletedTask; }
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key, CancellationToken ct) => Task.FromResult(_map.TryGetValue(key, out string? v) ? v : null);
        public Task SetAsync(string key, string value, CancellationToken ct) { _map[key] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string key, CancellationToken ct) { _map.Remove(key); return Task.CompletedTask; }
        public Task<IReadOnlyList<string>> ListKeysAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(_map.Keys.ToList());
    }

    private sealed class FakeFileSystem : IFileSystem
    {
        public bool FileExists(string path) => true;
        public bool DirectoryExists(string path) => true;
        public void CreateDirectory(string path) { }
        public long GetFileLength(string path) => 2048;
        public DateTimeOffset GetLastWriteTimeUtc(string path) => DateTimeOffset.UtcNow;
        public bool IsReparsePoint(string path) => false;
        public long GetAvailableFreeSpaceBytes(string path) => 10_000_000_000;
    }

    private sealed class FakePdfInspector : IPdfInspector
    {
        public int? PageCount { get; set; } = 5;
        public Task<PdfDocumentInfo> InspectAsync(string filePath, CancellationToken ct)
            => Task.FromResult(new PdfDocumentInfo(filePath, true, false, PageCount, 2048));
    }

    private sealed class FakeSession : ITranslationSession
    {
        private readonly IReadOnlyList<BackendEvent> _events;
        public bool CancelRequested { get; private set; }
        public string JobId { get; }
        public FakeSession(string jobId, IReadOnlyList<BackendEvent> events) { JobId = jobId; _events = events; }

        public async IAsyncEnumerable<BackendEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
        {
            foreach (BackendEvent ev in _events)
            {
                await Task.Yield();
                yield return ev;
            }
        }

        public Task RequestCancelAsync(TimeSpan grace, CancellationToken ct) { CancelRequested = true; return Task.CompletedTask; }
        public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(0);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeBackend : ITranslationBackend
    {
        public TranslationRequest? LastRequest { get; private set; }
        public IReadOnlyList<BackendEvent> NextEvents { get; set; } = Array.Empty<BackendEvent>();
        public EngineDescriptor Engine { get; } = new("v2.10.2-fake", @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");

        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();

        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult<ITranslationSession>(new FakeSession(request.JobId, NextEvents));
        }
    }

    private static (TranslateViewModel Vm, FakeBackend Backend, InMemorySecretStore Secrets, string TempDir) CreateSut(bool withBackend = true)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utvm01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsStore = new InMemorySettingsStore();
        var settingsService = new SettingsService(settingsStore, Path.Combine(tempDir, "out"));
        var secrets = new InMemorySecretStore();
        var docService = new DocumentService(new FakeFileSystem(), new FakePdfInspector());
        var backend = new FakeBackend();
        var shell = new ShellViewModel(new ShellContext("1.3.0", tempDir, tempDir, withBackend ? backend.Engine : null));
        var vm = new TranslateViewModel(
            docService,
            settingsService,
            secrets,
            withBackend ? backend : null,
            (res, outDir, _) => new[] { res.MonoPath ?? "", res.DualPath ?? "" }.Where(s => !string.IsNullOrEmpty(s)).ToList(),
            shell,
            Path.Combine(tempDir, "jobs"));
        return (vm, backend, secrets, tempDir);
    }

    [Fact]
    public async Task UT_VM_01_CanStartTranslation_GatesOnEngineDocumentsOptionsAndApiKey()
    {
        var (vmNoEngine, _, _, temp1) = CreateSut(withBackend: false);
        var (vm, _, _, temp2) = CreateSut(withBackend: true);
        try
        {
            Assert.False(vmNoEngine.IsEngineAvailable);
            Assert.True(vmNoEngine.HasError);
            Assert.False(vmNoEngine.StartTranslationCommand.CanExecute(null));

            // No documents yet
            Assert.False(vm.StartTranslationCommand.CanExecute(null));

            await vm.AddFilesAsync(new[] { Path.Combine(temp2, "sample.pdf") });
            Assert.Single(vm.Documents);
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Uncheck both Mono & Dual -> blocked
            vm.OutputMono = false;
            vm.OutputDual = false;
            Assert.False(vm.StartTranslationCommand.CanExecute(null));
            vm.OutputMono = true;
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Switch to OpenAI without key -> blocked
            vm.SelectedProvider = vm.Providers.First(p => p.EngineType == "OpenAI");
            Assert.False(vm.StartTranslationCommand.CanExecute(null));

            // Provide key -> enabled
            vm.ApiKeyInput = "sk-fake-vm-test-123456";
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Swap languages
            vm.SwapLanguagesCommand.Execute(null);
            Assert.Equal("ko", vm.LangIn);
            Assert.Equal("en", vm.LangOut);
        }
        finally
        {
            if (Directory.Exists(temp1)) Directory.Delete(temp1, true);
            if (Directory.Exists(temp2)) Directory.Delete(temp2, true);
        }
    }

    [Fact]
    public async Task UT_VM_01_StartTranslation_UpdatesStageProgress_AndPassesSecretViaStartSecretsOnly()
    {
        var (vm, backend, secrets, tempDir) = CreateSut(withBackend: true);
        try
        {
            await vm.AddFilesAsync(new[] { Path.Combine(tempDir, "paper.pdf") });
            vm.SelectedProvider = vm.Providers.First(p => p.EngineType == "OpenAI");
            vm.ApiKeyInput = "sk-vm-secret-xyz9876";

            backend.NextEvents = new BackendEvent[]
            {
                new ProgressEvent(new TranslationProgress("Translate Paragraphs", 1, 2, 5, 10, 42.5, 1, 1, DateTimeOffset.UtcNow)),
                new ResultEvent(new TranslationResult(
                    Path.Combine(tempDir, "paper.ko.mono.pdf"),
                    Path.Combine(tempDir, "paper.ko.dual.pdf"),
                    null, null, null, 2.0, null, null)),
                new ExitedEvent(0, false)
            };

            await vm.StartTranslationCommand.ExecuteAsync(null);

            Assert.False(vm.HasError);
            Assert.Equal(100.0, vm.ProgressOverall);
            Assert.Equal(2, vm.LastOutputPaths.Count);
            Assert.Equal(string.Empty, vm.ApiKeyInput); // Cleared from UI input after DPAPI save
            Assert.True(vm.HasSavedApiKey);
            Assert.Equal("••••••••9876", vm.SavedApiKeyMask);
            Assert.Equal("sk-vm-secret-xyz9876", backend.LastRequest?.Secrets?["openai_api_key"]);
            Assert.Equal("sk-vm-secret-xyz9876", await secrets.GetAsync("provider/openai/openai_api_key", CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void StageNameLocalizer_MapsKnownAndPreservesUnknown_WithoutPageNumbers()
    {
        Assert.Equal("문단 번역 중", StageNameLocalizer.Localize("Translate Paragraphs", "ko"));
        Assert.Equal("CustomUnknownStage", StageNameLocalizer.Localize("CustomUnknownStage", "ko"));
        Assert.DoesNotContain("페이지", StageNameLocalizer.Localize("Translate Paragraphs", "ko"));
    }
}
