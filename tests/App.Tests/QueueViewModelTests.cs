using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// UT-VM-02: QueueViewModel throttles 1,000 events/sec to <= 4 UI refreshes/sec
/// using FakeClock + ManualRefreshTimer (zero Thread.Sleep / Task.Delay).
/// </summary>
public sealed class QueueViewModelTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
    }

    private sealed class ManualRefreshTimer : IUiRefreshTimer
    {
        public event EventHandler? Tick;
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void FireTick() => Tick?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Stop();
    }

    private sealed class MemoryJobStore : IJobStore
    {
        private readonly ConcurrentDictionary<string, TranslationJobSnapshot> _map = new();
        public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
        public Task UpsertAsync(TranslationJobSnapshot job, string optionsJson, CancellationToken ct) { _map[job.Id] = job; return Task.CompletedTask; }
        public Task<TranslationJobSnapshot?> GetByIdAsync(string jobId, CancellationToken ct) => Task.FromResult(_map.TryGetValue(jobId, out var j) ? j : null);
        public Task<IReadOnlyList<TranslationJobSnapshot>> ListAsync(JobState? stateFilter, int limit, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<TranslationJobSnapshot>>(_map.Values.Take(limit).ToList());
        public Task DeleteAsync(string jobId, CancellationToken ct) { _map.TryRemove(jobId, out _); return Task.CompletedTask; }
    }

    private sealed class EmptySecrets : ISecretStore
    {
        public Task<string?> GetAsync(string key, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListKeysAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class BurstBackend : ITranslationBackend
    {
        public EngineDescriptor Engine { get; } = new("v2.10.2-fake", @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");
        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();
        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct)
            => Task.FromResult<ITranslationSession>(new BurstSession(request));

        private sealed class BurstSession : ITranslationSession
        {
            private readonly TranslationRequest _req;
            public string JobId => _req.JobId;
            public BurstSession(TranslationRequest req) => _req = req;

            public async IAsyncEnumerable<BackendEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
            {
                // Emit 1,000 progress events in a tight burst
                for (int i = 1; i <= 1000; i++)
                {
                    yield return new ProgressEvent(new TranslationProgress(
                        "Translate Paragraphs", 1, 1, i, 1000, i / 10.0, 1, 1, DateTimeOffset.UtcNow));
                }
                yield return new ResultEvent(new TranslationResult(
                    Path.Combine(_req.WorkDir, "burst.ko.mono.pdf"), null, null, null, null, 1.0, null, null));
                yield return new ExitedEvent(0, false);
                await Task.CompletedTask;
            }

            public Task RequestCancelAsync(TimeSpan grace, CancellationToken ct) => Task.CompletedTask;
            public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(0);
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task UT_VM_02_BurstOf1000Events_RefreshesAtMost4TimesPerSecond_WithAccurateFinalValue()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utvm02-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var clock = new FakeClock();
            var timer = new ManualRefreshTimer();
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var coord = new JobCoordinator(
                new MemoryJobStore(), new EmptySecrets(), new BurstBackend(), clock, NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1);

            coord.JobChanged += s => { if (s.State == JobState.Completed) completed.TrySetResult(true); };

            var queueSvc = new TranslationQueueService(coord);
            using var vm = new QueueViewModel(queueSvc, timer, Path.Combine(tempDir, "jobs"));

            int initialRefreshCount = vm.UiRefreshCount; // 1 initial RefreshNow() in ctor

            await queueSvc.EnqueueAsync(new EnqueueJobCommand(
                InputPath: Path.Combine(tempDir, "burst.pdf"),
                InputSize: 1024,
                InputModifiedUtc: clock.UtcNow,
                InputPageCount: 10,
                OutputFolder: tempDir,
                Options: new TranslationOptions(),
                Provider: new TranslationProviderConfig(SettingsService.DefaultSiliconFlowProfileId, "SiliconFlowFree", new Dictionary<string, JsonElement>()),
                ProviderDisplayName: "SiliconFlow Free"), CancellationToken.None);

            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Even after 1,000+ JobChanged notifications, ZERO extra UI refreshes happened before timer ticks
            Assert.Equal(initialRefreshCount, vm.UiRefreshCount);

            // Simulate 4 ticks (representing 1 second at 250 ms interval)
            timer.FireTick();
            timer.FireTick();
            timer.FireTick();
            timer.FireTick();

            int refreshesDuring1Sec = vm.UiRefreshCount - initialRefreshCount;
            Assert.InRange(refreshesDuring1Sec, 1, 4);

            QueueItemViewModel item = Assert.Single(vm.Items);
            Assert.Equal(JobState.Completed, item.State);
            Assert.Equal(100.0, item.ProgressOverall);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
