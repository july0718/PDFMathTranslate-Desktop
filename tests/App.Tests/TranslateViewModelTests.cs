using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PDFMathTranslate.App;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.App.Views;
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

    private static (TranslateViewModel Vm, FakeBackend Backend, SettingsService Settings, InMemorySecretStore Secrets, string TempDir) CreateSut(bool withBackend = true)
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
        return (vm, backend, settingsService, secrets, tempDir);
    }

    [Fact]
    public async Task UT_VM_01_CanStartTranslation_GatesOnEngineDocumentsOptionsAndProfile()
    {
        var (vmNoEngine, _, _, _, temp1) = CreateSut(withBackend: false);
        var (vm, _, settings, _, temp2) = CreateSut(withBackend: true);
        try
        {
            Assert.False(vmNoEngine.IsEngineAvailable);
            Assert.True(vmNoEngine.HasError);
            Assert.False(vmNoEngine.StartTranslationCommand.CanExecute(null));

            // No documents yet
            Assert.False(vm.StartTranslationCommand.CanExecute(null));

            // Default profile from SettingsService is SiliconFlow Free
            Assert.Single(vm.SavedProfiles);
            Assert.Equal("SiliconFlowFree", vm.SelectedSavedProfile?.EngineType);

            await vm.AddFilesAsync(new[] { Path.Combine(temp2, "sample.pdf") });
            Assert.Single(vm.Documents);
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Uncheck both Mono & Dual -> blocked
            vm.OutputMono = false;
            vm.OutputDual = false;
            Assert.False(vm.StartTranslationCommand.CanExecute(null));
            vm.OutputMono = true;
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Clear selected profile -> blocked
            ProviderProfile? prev = vm.SelectedSavedProfile;
            vm.SelectedSavedProfile = null;
            Assert.False(vm.StartTranslationCommand.CanExecute(null));
            vm.SelectedSavedProfile = prev;
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Adding a new profile in SettingsService updates TranslateViewModel.SavedProfiles
            var openAiProfile = new ProviderProfile(
                Guid.NewGuid(),
                "My OpenAI",
                "OpenAI",
                new Dictionary<string, JsonElement>(),
                new Dictionary<string, string> { ["openai_api_key"] = "profile/test/openai_api_key" });
            await settings.UpdateAsync(s => s with { Providers = s.Providers.Append(openAiProfile).ToList() }, CancellationToken.None);
            Assert.Equal(2, vm.SavedProfiles.Count);
            Assert.Contains(vm.SavedProfiles, p => p.Id == openAiProfile.Id);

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
    public async Task UT_VM_01_StartTranslation_UpdatesStageProgress_AndPassesProfileSecretViaStartSecretsOnly()
    {
        var (vm, backend, settings, secrets, tempDir) = CreateSut(withBackend: true);
        try
        {
            Guid profileId = Guid.NewGuid();
            const string secretKey = "profile/utvm01/openai_api_key";
            await secrets.SetAsync(secretKey, "sk-vm-secret-xyz9876", CancellationToken.None);

            var openAiProfile = new ProviderProfile(
                profileId,
                "OpenAI Profile",
                "OpenAI",
                new Dictionary<string, JsonElement>
                {
                    ["openai_model"] = JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone()
                },
                new Dictionary<string, string> { ["openai_api_key"] = secretKey });

            await settings.UpdateAsync(s => s with { Providers = s.Providers.Append(openAiProfile).ToList() }, CancellationToken.None);
            vm.SelectedSavedProfile = vm.SavedProfiles.Single(p => p.Id == profileId);

            await vm.AddFilesAsync(new[] { Path.Combine(tempDir, "paper.pdf") });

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
            Assert.Equal(profileId, backend.LastRequest?.Provider.ProfileId);
            Assert.Equal("OpenAI", backend.LastRequest?.Provider.EngineType);
            Assert.Equal("sk-vm-secret-xyz9876", backend.LastRequest?.Secrets?["openai_api_key"]);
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

    private sealed class BlockingJobStore : IJobStore
    {
        private readonly ConcurrentDictionary<string, TranslationJobSnapshot> _map = new();
        public TaskCompletionSource<bool>? UpsertEntered { get; set; }
        public TaskCompletionSource<bool>? ReleaseUpsert { get; set; }

        public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;

        public async Task UpsertAsync(TranslationJobSnapshot job, string optionsJson, CancellationToken ct)
        {
            if (UpsertEntered is not null && ReleaseUpsert is not null)
            {
                UpsertEntered.TrySetResult(true);
                await ReleaseUpsert.Task.ConfigureAwait(false);
            }
            _map[job.Id] = job;
        }

        public Task<TranslationJobSnapshot?> GetByIdAsync(string jobId, CancellationToken ct)
            => Task.FromResult(_map.TryGetValue(jobId, out var j) ? j : null);
        public Task<IReadOnlyList<TranslationJobSnapshot>> ListAsync(JobState? stateFilter, int limit, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<TranslationJobSnapshot>>(_map.Values.Take(limit).ToList());
        public Task DeleteAsync(string jobId, CancellationToken ct) { _map.TryRemove(jobId, out _); return Task.CompletedTask; }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 6, 30, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task UT_VM_03_QueueEnqueue_ClearsDocuments_ShowsFeedback_UpdatesProgressCard_AndPreventsDuplicates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utvm03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsStore = new InMemorySettingsStore();
            var settingsService = new SettingsService(settingsStore, Path.Combine(tempDir, "out"));
            var secrets = new InMemorySecretStore();
            var docService = new DocumentService(new FakeFileSystem(), new FakePdfInspector());
            var backend = new FakeBackend
            {
                NextEvents = new BackendEvent[]
                {
                    new ProgressEvent(new TranslationProgress("Translate Paragraphs", 1, 1, 5, 10, 55.0, 1, 1, DateTimeOffset.UtcNow)),
                    new ResultEvent(new TranslationResult(Path.Combine(tempDir, "a.ko.mono.pdf"), null, null, null, null, 1.0, null, null)),
                    new ExitedEvent(0, false)
                }
            };
            var shell = new ShellViewModel(new ShellContext("1.3.0", tempDir, tempDir, backend.Engine));

            // Start queue paused so jobs remain Queued while we test duplicate rejection
            await using var coord = new JobCoordinator(
                new BlockingJobStore(), secrets, backend, new FixedClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1, startPaused: true);
            var queueSvc = new TranslationQueueService(coord);

            var vm = new TranslateViewModel(
                docService, settingsService, secrets, backend,
                (r, _, _) => new[] { r.MonoPath! }, shell, Path.Combine(tempDir, "jobs"), queueSvc);

            var notifications = new List<(string Title, string Message, bool IsWarning)>();
            vm.NotificationRequested += (t, m, w) => notifications.Add((t, m, w));

            string pdfA = Path.Combine(tempDir, "a.pdf");
            string pdfB = Path.Combine(tempDir, "b.pdf");
            await vm.AddFilesAsync(new[] { pdfA, pdfB });
            Assert.Equal(2, vm.Documents.Count);

            // 1. Enqueue 2 documents -> Documents cleared, success notification emitted
            await vm.StartTranslationCommand.ExecuteAsync(null);
            Assert.Empty(vm.Documents);
            Assert.True(vm.IsNotificationOpen);
            Assert.False(vm.IsNotificationWarning);
            Assert.Contains("2개 문서를 대기열에 추가함", vm.NotificationMessage);
            Assert.Single(notifications);
            Assert.Equal(2, queueSvc.GetSnapshots().Count);

            // 2. Re-add duplicate pdfA + new pdfC -> pdfA skipped with warning, pdfC enqueued
            string pdfC = Path.Combine(tempDir, "c.pdf");
            await vm.AddFilesAsync(new[] { pdfA, pdfC });
            await vm.StartTranslationCommand.ExecuteAsync(null);
            Assert.Empty(vm.Documents);
            Assert.True(vm.IsNotificationWarning);
            Assert.Contains("1개 문서를 대기열에 추가함", vm.NotificationMessage);
            Assert.Contains("a.pdf", vm.NotificationMessage);
            Assert.Equal(3, queueSvc.GetSnapshots().Count);

            // 3. Re-add ONLY duplicate pdfA -> skipped with warning, queue count unchanged
            await vm.AddFilesAsync(new[] { pdfA });
            await vm.StartTranslationCommand.ExecuteAsync(null);
            Assert.True(vm.IsNotificationWarning);
            Assert.Contains("이미 대기 중이거나 실행 중인 문서", vm.NotificationMessage);
            Assert.Equal(3, queueSvc.GetSnapshots().Count);

            // 4. Resume queue and verify TranslateViewModel progress card reconnects and updates to Completed
            var allDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completedCount = 0;
            coord.JobChanged += s =>
            {
                if (s.State == JobState.Completed && Interlocked.Increment(ref completedCount) == 3)
                    allDone.TrySetResult(true);
            };
            coord.ResumeQueue();
            await allDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            vm.RefreshQueueProgressNow();
            Assert.Equal(100.0, vm.ProgressOverall);
            Assert.Contains("완료", vm.ProgressStageDisplay);
            Assert.DoesNotContain("페이지", vm.ProgressStageDisplay);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UT_VM_04_QueueEnqueue_DisablesStartCommandWhileEnqueueing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utvm04-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsStore = new InMemorySettingsStore();
            var settingsService = new SettingsService(settingsStore, Path.Combine(tempDir, "out"));
            var secrets = new InMemorySecretStore();
            var docService = new DocumentService(new FakeFileSystem(), new FakePdfInspector());
            var backend = new FakeBackend();
            var shell = new ShellViewModel(new ShellContext("1.3.0", tempDir, tempDir, backend.Engine));

            var blockingStore = new BlockingJobStore
            {
                UpsertEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
                ReleaseUpsert = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            await using var coord = new JobCoordinator(
                blockingStore, secrets, backend, new FixedClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1, startPaused: true);
            var queueSvc = new TranslationQueueService(coord);

            var vm = new TranslateViewModel(
                docService, settingsService, secrets, backend,
                (r, _, _) => new[] { r.MonoPath! }, shell, Path.Combine(tempDir, "jobs"), queueSvc);

            await vm.AddFilesAsync(new[] { Path.Combine(tempDir, "doc.pdf") });
            Assert.True(vm.StartTranslationCommand.CanExecute(null));

            // Start enqueue and pause mid-flight inside UpsertAsync
            Task enqueueTask = vm.StartTranslationCommand.ExecuteAsync(null);
            await blockingStore.UpsertEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // While enqueueing, IsEnqueueing is true and StartTranslationCommand.CanExecute must be false
            Assert.True(vm.IsEnqueueing);
            Assert.False(vm.StartTranslationCommand.CanExecute(null));

            blockingStore.ReleaseUpsert.SetResult(true);
            await enqueueTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(vm.IsEnqueueing);
            Assert.Empty(vm.Documents);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void FirstRunWizard_CustomUserDataRoot_SuggestsUserDataOutFolder_AndPreservesProductionDefault()
    {
        var (argPath, argIsCustom) = Bootstrapper.ResolveUserDataRoot(
            new[] { "--userdata", @"C:\demo\re04-userdata" }, @"C:\install", envUserDataOverride: null);
        Assert.True(argIsCustom);
        Assert.Equal(Path.GetFullPath(@"C:\demo\re04-userdata"), argPath);

        var (envPath, envIsCustom) = Bootstrapper.ResolveUserDataRoot(
            Array.Empty<string>(), @"C:\install", envUserDataOverride: @"C:\demo\env-userdata");
        Assert.True(envIsCustom);
        Assert.Equal(Path.GetFullPath(@"C:\demo\env-userdata"), envPath);

        var (prodPath, prodIsCustom) = Bootstrapper.ResolveUserDataRoot(
            Array.Empty<string>(), @"C:\install", envUserDataOverride: string.Empty);
        Assert.False(prodIsCustom);
        Assert.Equal(Path.Combine(@"C:\install", "userdata"), prodPath);

        string prodDefault = @"C:\Users\demo\Documents\PDFMathTranslate";
        var customCtx = new ShellContext("1.3.0", @"C:\install", argPath, null, IsCustomUserDataRoot: true);
        Assert.Equal(Path.Combine(argPath, "out"), FirstRunWizard.GetSuggestedOutputFolder(customCtx, prodDefault));

        var prodCtx = new ShellContext("1.3.0", @"C:\install", prodPath, null, IsCustomUserDataRoot: false);
        Assert.Equal(prodDefault, FirstRunWizard.GetSuggestedOutputFolder(prodCtx, prodDefault));
    }
}
