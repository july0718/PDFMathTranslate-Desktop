using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

/// <summary>
/// UT-Q-01 (priority ordering), UT-Q-02 (concurrency limit = 1), UT-Q-03 (queue pause),
/// plus job lifecycle logging verification.
/// </summary>
public sealed class TranslationQueueAndCoordinatorTests
{
    private sealed class FixedClock : IClock
    {
        private DateTimeOffset _now = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow => _now = _now.AddSeconds(1);
    }

    private sealed class InMemoryJobStore : IJobStore
    {
        private readonly ConcurrentDictionary<string, TranslationJobSnapshot> _map = new();
        public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
        public Task UpsertAsync(TranslationJobSnapshot job, string optionsJson, CancellationToken ct) { _map[job.Id] = job; return Task.CompletedTask; }
        public Task<TranslationJobSnapshot?> GetByIdAsync(string jobId, CancellationToken ct) => Task.FromResult(_map.TryGetValue(jobId, out var j) ? j : null);
        public Task<IReadOnlyList<TranslationJobSnapshot>> ListAsync(JobState? stateFilter, int limit, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<TranslationJobSnapshot>>(_map.Values.Take(limit).ToList());
        public Task DeleteAsync(string jobId, CancellationToken ct) { _map.TryRemove(jobId, out _); return Task.CompletedTask; }
    }

    private sealed class EmptySecretStore : ISecretStore
    {
        public Task<string?> GetAsync(string key, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListKeysAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class RecordingLog : IJobEventLog
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public void LogJobEvent(string jobId, string jobRootDir, string level, string message)
            => Lines.Enqueue($"[{jobId}][{level}] {message}");
    }

    private sealed class GatedFakeBackend : ITranslationBackend
    {
        public ConcurrentQueue<string> ExecutionOrder { get; } = new();
        private int _currentRunning;
        public int MaxObservedConcurrent;
        public TaskCompletionSource<bool>? GateFirstJob;

        public EngineDescriptor Engine { get; } = new("v2.10.2-fake", @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");
        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();

        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct)
        {
            ExecutionOrder.Enqueue(Path.GetFileName(request.InputPath));
            int now = Interlocked.Increment(ref _currentRunning);
            int prev;
            do { prev = MaxObservedConcurrent; } while (now > prev && Interlocked.CompareExchange(ref MaxObservedConcurrent, now, prev) != prev);

            return Task.FromResult<ITranslationSession>(new GatedSession(request, this));
        }

        private sealed class GatedSession : ITranslationSession
        {
            private readonly TranslationRequest _req;
            private readonly GatedFakeBackend _owner;
            public string JobId => _req.JobId;
            public GatedSession(TranslationRequest req, GatedFakeBackend owner) { _req = req; _owner = owner; }

            public async IAsyncEnumerable<BackendEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
            {
                yield return new ProgressEvent(new TranslationProgress("Translate Paragraphs", 1, 1, 5, 10, 50.0, 1, 1, DateTimeOffset.UtcNow));
                TaskCompletionSource<bool>? gate = Interlocked.Exchange(ref _owner.GateFirstJob, null);
                if (gate is not null)
                {
                    await gate.Task.ConfigureAwait(false);
                }
                yield return new ResultEvent(new TranslationResult(
                    Path.Combine(_req.WorkDir, "out.mono.pdf"), null, null, null, null, 0.5, null, null));
                yield return new ExitedEvent(0, false);
            }

            public Task RequestCancelAsync(TimeSpan grace, CancellationToken ct) => Task.CompletedTask;
            public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(0);
            public ValueTask DisposeAsync()
            {
                Interlocked.Decrement(ref _owner._currentRunning);
                return ValueTask.CompletedTask;
            }
        }
    }

    private static EnqueueJobCommand MakeCmd(string name, int priority, string outDir) => new(
        InputPath: Path.Combine(outDir, name),
        InputSize: 1024,
        InputModifiedUtc: DateTimeOffset.UtcNow,
        InputPageCount: 2,
        OutputFolder: outDir,
        Options: new TranslationOptions(),
        Provider: new TranslationProviderConfig(SettingsService.DefaultSiliconFlowProfileId, "SiliconFlowFree", new Dictionary<string, JsonElement>()),
        ProviderDisplayName: "SiliconFlow Free",
        Priority: priority);

    [Fact]
    public async Task UT_Q_01_PriorityOrdering_ExecutesInPriorityDescThenEnqueuedAtAsc()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utq01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var backend = new GatedFakeBackend();
            var log = new RecordingLog();
            await using var coord = new JobCoordinator(
                new InMemoryJobStore(), new EmptySecretStore(), backend, new FixedClock(), log,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1, startPaused: true);

            var allDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completedCount = 0;
            coord.JobChanged += s => { if (s.State == JobState.Completed && Interlocked.Increment(ref completedCount) == 5) allDone.TrySetResult(true); };

            // Mixed priorities: expect high1, high2, mid1, low1, low2
            await coord.EnqueueAsync(MakeCmd("low1.pdf", 0, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("high1.pdf", 10, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("mid1.pdf", 5, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("high2.pdf", 10, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("low2.pdf", 0, tempDir), CancellationToken.None);

            coord.ResumeQueue();
            await allDone.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(new[] { "high1.pdf", "high2.pdf", "mid1.pdf", "low1.pdf", "low2.pdf" }, backend.ExecutionOrder.ToArray());
            Assert.Contains(log.Lines, l => l.Contains("Job started", StringComparison.Ordinal));
            Assert.Contains(log.Lines, l => l.Contains("Stage changed", StringComparison.Ordinal));
            Assert.Contains(log.Lines, l => l.Contains("Job completed", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UT_Q_02_ConcurrencyLimit1_NeverRunsMoreThanOneSimultaneously()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utq02-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var backend = new GatedFakeBackend();
            await using var coord = new JobCoordinator(
                new InMemoryJobStore(), new EmptySecretStore(), backend, new FixedClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1);

            var allDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completed = 0;
            coord.JobChanged += s => { if (s.State == JobState.Completed && Interlocked.Increment(ref completed) == 3) allDone.TrySetResult(true); };

            await coord.EnqueueAsync(MakeCmd("a.pdf", 0, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("b.pdf", 0, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("c.pdf", 0, tempDir), CancellationToken.None);

            await allDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, backend.MaxObservedConcurrent);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UT_Q_03_PauseQueue_AllowsRunningJobToFinish_BlocksQueuedJobsUntilResume()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utq03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var firstGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstRunning = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var backend = new GatedFakeBackend { GateFirstJob = firstGate };
            await using var coord = new JobCoordinator(
                new InMemoryJobStore(), new EmptySecretStore(), backend, new FixedClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, Path.Combine(tempDir, "jobs"), maxConcurrentJobs: 1);

            coord.JobChanged += s =>
            {
                if (s.InputPath.EndsWith("first.pdf") && s.State == JobState.Running) firstRunning.TrySetResult(true);
                if (s.InputPath.EndsWith("first.pdf") && s.State == JobState.Completed) firstDone.TrySetResult(true);
                if (s.InputPath.EndsWith("second.pdf") && s.State == JobState.Completed) secondDone.TrySetResult(true);
            };

            await coord.EnqueueAsync(MakeCmd("first.pdf", 0, tempDir), CancellationToken.None);
            await firstRunning.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Pause queue while first.pdf is Running, then enqueue second.pdf
            coord.PauseQueue();
            var second = await coord.EnqueueAsync(MakeCmd("second.pdf", 0, tempDir), CancellationToken.None);

            // Release first.pdf -> it completes, but second.pdf must stay Queued
            firstGate.SetResult(true);
            await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

            TranslationJobSnapshot secondSnap = coord.GetSnapshots().Single(s => s.Id == second.Id);
            Assert.Equal(JobState.Queued, secondSnap.State);
            Assert.Single(backend.ExecutionOrder);

            // Resume queue -> second.pdf now runs and completes
            coord.ResumeQueue();
            await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, backend.ExecutionOrder.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task JobCoordinator_ActivityCallback_UpdatesOnEveryStateTransition()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-act-trans-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var observedStates = new List<string>();
            var gate = new object();
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var coord = new JobCoordinator(
                new InMemoryJobStore(),
                new EmptySecretStore(),
                new GatedFakeBackend(),
                new FixedClock(),
                NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! },
                Path.Combine(tempDir, "jobs"),
                maxConcurrentJobs: 1,
                activityCallback: active =>
                {
                    lock (gate)
                    {
                        observedStates.Add(active.Count == 0 ? "Idle" : active[0].State.ToString());
                    }
                    if (active.Count == 0) done.TrySetResult(true);
                });

            await coord.EnqueueAsync(MakeCmd("state-check.pdf", 0, tempDir), CancellationToken.None);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));

            lock (gate)
            {
                Assert.Contains("Starting", observedStates);
                Assert.Contains("Running", observedStates);
                Assert.Contains("Finalizing", observedStates);
                Assert.Equal("Idle", observedStates[^1]);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UT_Q_04_ThreeJobsSequential_AutoAdvancesWithoutPause_AndLogsPauseResume()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utq04-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var diagLogs = new List<string>();
            var diagGate = new object();
            var completedOrder = new List<string>();
            var allThreeDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var backend = new GatedFakeBackend();
            await using var coord = new JobCoordinator(
                new InMemoryJobStore(),
                new EmptySecretStore(),
                backend,
                new FixedClock(),
                NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! },
                Path.Combine(tempDir, "jobs"),
                maxConcurrentJobs: 1,
                diagnosticLog: m => { lock (diagGate) diagLogs.Add(m); });

            coord.JobChanged += s =>
            {
                if (s.State == JobState.Completed)
                {
                    lock (completedOrder)
                    {
                        completedOrder.Add(Path.GetFileName(s.InputPath));
                        if (completedOrder.Count == 3) allThreeDone.TrySetResult(true);
                    }
                }
            };

            // Enqueue 3 jobs -> 1 completes -> 2 starts & completes -> 3 starts immediately without pause
            await coord.EnqueueAsync(MakeCmd("doc1.pdf", 0, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("doc2.pdf", 0, tempDir), CancellationToken.None);
            await coord.EnqueueAsync(MakeCmd("doc3.pdf", 0, tempDir), CancellationToken.None);

            await allThreeDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(coord.IsPaused);
            Assert.Equal(new[] { "doc1.pdf", "doc2.pdf", "doc3.pdf" }, completedOrder);

            // Verify diagnostic log messages for user pause, resume, and recovery pause
            coord.PauseQueue();
            coord.ResumeQueue();
            var recoveredQueued = new TranslationJobSnapshot(
                "rec-q1", 1, null, JobState.Queued, 0, Path.Combine(tempDir, "rec.pdf"),
                100, null, 1, tempDir, "v2.10.2", SettingsService.DefaultSiliconFlowProfileId,
                "SiliconFlowFree", "SiliconFlow Free", DateTimeOffset.UtcNow, null, null, 0, null, null, null);
            coord.LoadRecoveredJobs(new[] { recoveredQueued }, pauseQueueIfQueuedPresent: true);

            lock (diagGate)
            {
                Assert.Contains("Queue paused (reason=user)", diagLogs);
                Assert.Contains("Queue resumed", diagLogs);
                Assert.Contains("Queue paused (reason=recovery)", diagLogs);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class AppendFileJobEventLog : IJobEventLog
    {
        public void LogJobEvent(string jobId, string jobRootDir, string level, string message)
        {
            Directory.CreateDirectory(jobRootDir);
            File.AppendAllText(Path.Combine(jobRootDir, "job.log"), $"[{level}] {message}{Environment.NewLine}");
        }
    }

    [Fact]
    public async Task UT_Q_05_Retry_PreservesJobLogAndCleansOutDirOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utq05-{Guid.NewGuid():N}");
        string jobsRoot = Path.Combine(tempDir, "jobs");
        Directory.CreateDirectory(jobsRoot);
        try
        {
            const string jobId = "job-retry-log-test";
            string jobDir = Path.Combine(jobsRoot, jobId);
            string outDir = Path.Combine(jobDir, "out");
            Directory.CreateDirectory(outDir);

            // Seed attempt 1 log + Recovered entry + stale partial output file in out\
            string jobLogPath = Path.Combine(jobDir, "job.log");
            await File.WriteAllTextAsync(jobLogPath,
                "[Information] Job started (attempt=1)\n[Warning] Recovered: job-retry-log-test Running → Interrupted\n");
            string staleFile = Path.Combine(outDir, "stale-attempt1.pdf");
            await File.WriteAllTextAsync(staleFile, "stale partial output");

            var interrupted = new TranslationJobSnapshot(
                jobId, 1, null, JobState.Interrupted, 0, Path.Combine(tempDir, "retry.pdf"),
                100, null, 1, tempDir, "v2.10.2", SettingsService.DefaultSiliconFlowProfileId,
                "SiliconFlowFree", "SiliconFlow Free", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                30.0, "Translate", new TranslationError(ErrorCode.Interrupted, "Error.Interrupted", null, "Interrupted", true), null);

            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var coord = new JobCoordinator(
                new InMemoryJobStore(),
                new EmptySecretStore(),
                new GatedFakeBackend(),
                new FixedClock(),
                new AppendFileJobEventLog(),
                (r, _, _) => new[] { r.MonoPath! },
                jobsRoot,
                maxConcurrentJobs: 1);

            coord.JobChanged += s => { if (s.Id == jobId && s.State == JobState.Completed) done.TrySetResult(true); };
            coord.LoadRecoveredJobs(new[] { interrupted }, pauseQueueIfQueuedPresent: false);

            bool retried = await coord.RetryAsync(jobId, CancellationToken.None);
            Assert.True(retried);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Stale file in out\ was cleaned before attempt 2
            Assert.False(File.Exists(staleFile));

            // job.log preserved attempt 1 + Recovered record AND appended attempt 2
            Assert.True(File.Exists(jobLogPath));
            string fullLog = await File.ReadAllTextAsync(jobLogPath);
            Assert.Contains("Job started (attempt=1)", fullLog);
            Assert.Contains("Recovered: job-retry-log-test Running → Interrupted", fullLog);
            Assert.Contains("Job started (attempt=2", fullLog);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
