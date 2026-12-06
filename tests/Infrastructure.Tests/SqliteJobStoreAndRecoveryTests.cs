using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure;
using PDFMathTranslate.Infrastructure.Files;
using PDFMathTranslate.Infrastructure.Logging;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

/// <summary>
/// IT-ST-01 (real process kill mid-write + PRAGMA integrity_check = ok + committed state preserved),
/// corrupt DB backup/rebuild, and IT-BR-05 restart Interrupted/Finalizing recovery.
/// </summary>
public sealed class SqliteJobStoreAndRecoveryTests
{
    private static string FindPythonExecutable()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        string? repoRoot = null;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PDFMathTranslate-Desktop.sln")))
            {
                repoRoot = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }
        if (repoRoot is not null)
        {
            string devRoot = Environment.GetEnvironmentVariable("PMT_DEV_ROOT") ?? Path.Combine(repoRoot, ".devenv");
            string embedded = Path.Combine(devRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "runtime", "python.exe");
            if (File.Exists(embedded)) return embedded;
        }
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string cand = Path.Combine(entry.Trim(), "python.exe");
                if (File.Exists(cand)) return cand;
            }
        }
        throw new InvalidOperationException("Python executable not found for IT-ST-01 child writer.");
    }

    [Fact]
    public async Task IT_ST_01_RealProcessKillDuringWrites_PreservesDbIntegrityAndLastCommittedState()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-itst01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteJobStore(tempDir);
            await store.InitializeAsync(CancellationToken.None);

            // Seed initial job via SqliteJobStore
            var initial = new TranslationJobSnapshot(
                Id: "20261206-060000-kill01",
                Attempt: 1,
                ParentId: null,
                State: JobState.Queued,
                Priority: 0,
                InputPath: Path.Combine(tempDir, "sample.pdf"),
                InputSize: 1024,
                InputModifiedUtc: DateTimeOffset.UtcNow,
                InputPageCount: 10,
                OutputFolder: tempDir,
                EngineTag: "v2.10.2",
                ProviderProfileId: SettingsService.DefaultSiliconFlowProfileId,
                ProviderEngineType: "SiliconFlowFree",
                ProviderDisplayName: "SiliconFlow Free",
                EnqueuedAt: DateTimeOffset.UtcNow,
                StartedAt: null,
                FinishedAt: null,
                ProgressOverall: 0.0,
                ProgressStage: null,
                Error: null,
                Result: null);
            await store.UpsertAsync(initial, "{}", CancellationToken.None);

            // Spawn a real child process that continuously commits state transitions into jobs.db in WAL mode
            string writerScript = Path.Combine(tempDir, "db_hammer.py");
            File.WriteAllText(writerScript, """
import sqlite3, sys, time
db = sys.argv[1]
conn = sqlite3.connect(db, timeout=10.0)
conn.execute("PRAGMA journal_mode=WAL;")
conn.execute("PRAGMA synchronous=NORMAL;")
states = ["Starting", "Running", "Running", "Running"]
for i in range(1, 50000):
    st = states[i % len(states)]
    conn.execute(
        "UPDATE jobs SET state=?, progress_overall=?, progress_stage=? WHERE id='20261206-060000-kill01'",
        (st, float(i), f"Stage-{i}")
    )
    conn.commit()
    if i % 5 == 0:
        print(f"COMMITTED:{i}", flush=True)
    time.sleep(0.002)
""", new UTF8Encoding(false));

            string python = FindPythonExecutable();
            var psi = new ProcessStartInfo(python, $"-I \"{writerScript}\" \"{store.DatabasePath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            int lastObservedCommit = 0;
            using (Process proc = Process.Start(psi)!)
            {
                while (true)
                {
                    string? line = await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    if (line is null) break;
                    if (line.StartsWith("COMMITTED:", StringComparison.Ordinal) &&
                        int.TryParse(line["COMMITTED:".Length..], out int n))
                    {
                        lastObservedCommit = n;
                        if (n >= 15)
                        {
                            // Hard-kill the writer process mid-loop!
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(5000);
                            break;
                        }
                    }
                }
            }

            Assert.True(lastObservedCommit >= 15, $"Expected >=15 commits before kill, saw {lastObservedCommit}");

            // Open with a fresh SqliteJobStore instance and verify PRAGMA integrity_check = ok + committed state
            var freshStore = new SqliteJobStore(tempDir);
            string integrity = await freshStore.CheckIntegrityAsync(CancellationToken.None);
            Assert.Equal("ok", integrity);

            TranslationJobSnapshot? survived = await freshStore.GetByIdAsync("20261206-060000-kill01", CancellationToken.None);
            Assert.NotNull(survived);
            Assert.True(survived!.ProgressOverall >= lastObservedCommit,
                $"Expected ProgressOverall >= {lastObservedCommit}, got {survived.ProgressOverall}");
            Assert.True(survived.State is JobState.Starting or JobState.Running);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteJobStore_CorruptDatabase_BacksUpAndRebuildsHealthySchema()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-corruptdb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "jobs.db"), Encoding.ASCII.GetBytes("THIS IS NOT A SQLITE DATABASE HEADER"));

            var store = new SqliteJobStore(tempDir);
            await store.InitializeAsync(CancellationToken.None);

            Assert.True(store.LastInitRecoveredFromCorruption);
            Assert.NotNull(store.LastCorruptBackupPath);
            Assert.True(File.Exists(store.LastCorruptBackupPath));
            Assert.Equal("ok", await store.CheckIntegrityAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IT_BR_05_RestartRecovery_MarksRunningAsInterrupted_AndRecoversFinalizingOutputs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-itbr05-rec-{Guid.NewGuid():N}");
        string jobsWorkRoot = Path.Combine(tempDir, "jobs");
        string outDir = Path.Combine(tempDir, "outputs");
        Directory.CreateDirectory(jobsWorkRoot);
        Directory.CreateDirectory(outDir);
        try
        {
            var store = new SqliteJobStore(tempDir);
            await store.InitializeAsync(CancellationToken.None);

            TranslationJobSnapshot MakeSnap(string id, JobState state) => new(
                Id: id, Attempt: 1, ParentId: null, State: state, Priority: 0,
                InputPath: Path.Combine(tempDir, $"{id}.pdf"), InputSize: 512, InputModifiedUtc: DateTimeOffset.UtcNow,
                InputPageCount: 3, OutputFolder: outDir, EngineTag: "v2.10.2",
                ProviderProfileId: SettingsService.DefaultSiliconFlowProfileId, ProviderEngineType: "SiliconFlowFree",
                ProviderDisplayName: "SiliconFlow Free", EnqueuedAt: DateTimeOffset.UtcNow,
                StartedAt: DateTimeOffset.UtcNow, FinishedAt: null, ProgressOverall: 50, ProgressStage: "Translate",
                Error: null, Result: null);

            await store.UpsertAsync(MakeSnap("job-running", JobState.Running), "{}", CancellationToken.None);
            await store.UpsertAsync(MakeSnap("job-finalizing", JobState.Finalizing), "{}", CancellationToken.None);
            await store.UpsertAsync(MakeSnap("job-queued", JobState.Queued), "{}", CancellationToken.None);

            // Place a valid PDF in job-finalizing\out so recovery can promote it to Completed
            string finOut = Path.Combine(jobsWorkRoot, "job-finalizing", "out");
            Directory.CreateDirectory(finOut);
            await File.WriteAllTextAsync(Path.Combine(finOut, "job-finalizing.ko.mono.pdf"), "%PDF-1.4\n%%EOF\n", Encoding.ASCII);

            // Simulate app restart with fresh SqliteJobStore + JobRecovery + RedactedJobEventLog
            var restartedStore = new SqliteJobStore(tempDir);
            await restartedStore.InitializeAsync(CancellationToken.None);
            var mover = new OutputMover();
            var capturedAppLogs = new List<string>();
            var eventLog = new RedactedJobEventLog(new CapturingLogger<RedactedJobEventLog>(capturedAppLogs), new LogRedactor());
            var recovery = new JobRecovery(
                restartedStore,
                new PdfInspector(),
                (res, dir, pol) => mover.MoveResults(res, dir, pol).FinalPaths,
                new SystemClock(),
                jobsWorkRoot,
                eventLog);

            JobRecoverySummary summary = await recovery.RunAsync(CancellationToken.None);

            Assert.Equal(1, summary.InterruptedCount);
            Assert.Equal(1, summary.RecoveredCompletedCount);
            Assert.Equal(1, summary.QueuedCount);

            TranslationJobSnapshot? runningAfter = await restartedStore.GetByIdAsync("job-running", CancellationToken.None);
            Assert.Equal(JobState.Interrupted, runningAfter?.State);
            Assert.Equal(ErrorCode.Interrupted, runningAfter?.Error?.Code);

            // Verify recovery log in both app logger and per-job job.log
            Assert.Contains(capturedAppLogs, m => m.Contains("Recovered: job-running Running → Interrupted", StringComparison.Ordinal));
            string runningJobLog = Path.Combine(jobsWorkRoot, "job-running", "job.log");
            Assert.True(File.Exists(runningJobLog));
            Assert.Contains("Recovered: job-running Running → Interrupted", await File.ReadAllTextAsync(runningJobLog));

            string finJobLog = Path.Combine(jobsWorkRoot, "job-finalizing", "job.log");
            Assert.True(File.Exists(finJobLog));
            Assert.Contains("Recovered: job-finalizing Finalizing → Completed", await File.ReadAllTextAsync(finJobLog));

            TranslationJobSnapshot? finAfter = await restartedStore.GetByIdAsync("job-finalizing", CancellationToken.None);
            Assert.Equal(JobState.Completed, finAfter?.State);
            Assert.True(File.Exists(Path.Combine(outDir, "job-finalizing.ko.mono.pdf")));

            TranslationJobSnapshot? queuedAfter = await restartedStore.GetByIdAsync("job-queued", CancellationToken.None);
            Assert.Equal(JobState.Queued, queuedAfter?.State);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages;
        public CapturingLogger(List<string> messages) => _messages = messages;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages) { _messages.Add(formatter(state, exception)); }
        }
    }

    private sealed class RecordingBackend : ITranslationBackend
    {
        public TranslationRequest? CapturedRequest { get; private set; }
        public int StartCallCount { get; private set; }
        public EngineDescriptor Engine { get; } = new("v2.10.2-fake", @"C:\fake", @"C:\fake\pdf2zh.exe", @"C:\fake\python.exe");

        public Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct) => throw new NotImplementedException();
        public Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct) => throw new NotImplementedException();

        public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct)
        {
            StartCallCount++;
            CapturedRequest = request;
            return Task.FromResult<ITranslationSession>(new InstantSession(request));
        }

        private sealed class InstantSession : ITranslationSession
        {
            private readonly TranslationRequest _req;
            public string JobId => _req.JobId;
            public InstantSession(TranslationRequest req) => _req = req;

            public async IAsyncEnumerable<BackendEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
            {
                yield return new ProgressEvent(new TranslationProgress("Translate Paragraphs", 1, 1, 1, 1, 50.0, 1, 1, DateTimeOffset.UtcNow));
                string monoPath = Path.Combine(_req.WorkDir, "retried.ko.mono.pdf");
                Directory.CreateDirectory(_req.WorkDir);
                await File.WriteAllTextAsync(monoPath, "%PDF-1.4\n%%EOF\n", Encoding.ASCII, ct);
                yield return new ResultEvent(new TranslationResult(monoPath, null, null, null, null, 0.5, null, null));
                yield return new ExitedEvent(0, false);
            }

            public Task RequestCancelAsync(TimeSpan grace, CancellationToken ct) => Task.CompletedTask;
            public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(0);
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task IT_ST_02_RecoveredJobRetry_RestoresOriginalOptionsProviderAndSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-itst02-ok-{Guid.NewGuid():N}");
        string jobsWorkRoot = Path.Combine(tempDir, "jobs");
        string outDir = Path.Combine(tempDir, "outputs");
        Directory.CreateDirectory(jobsWorkRoot);
        Directory.CreateDirectory(outDir);
        try
        {
            var store1 = new SqliteJobStore(tempDir);
            await store1.InitializeAsync(CancellationToken.None);

            var secretStore = new DpapiSecretStore(tempDir);
            const string secretKey = "provider/openai/openai_api_key";
            const string secretValue = "sk-fake-recovery-test-secret-42";
            await secretStore.SetAsync(secretKey, secretValue, CancellationToken.None);

            Guid profileId = Guid.NewGuid();
            var fields = new Dictionary<string, JsonElement>
            {
                ["openai_model"] = JsonDocument.Parse("\"gpt-4o-mini\"").RootElement.Clone()
            };
            var secretRefs = new Dictionary<string, string> { ["openai_api_key"] = secretKey };
            var profile = new ProviderProfile(profileId, "OpenAI Custom", "OpenAI", fields, secretRefs);

            var originalOptions = new TranslationOptions
            {
                LangIn = "ja",
                LangOut = "en",
                Pages = "1-3",
                OutputMono = true,
                OutputDual = false,
                Qps = 2,
                SplitShortLines = true
            };
            var originalProvider = new TranslationProviderConfig(profileId, "OpenAI", fields, secretRefs);

            // 1. Enqueue while paused, then simulate crash in Running state in SQLite
            string jobId;
            await using (var coord1 = new JobCoordinator(
                store1, secretStore, new RecordingBackend(), new SystemClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, jobsWorkRoot, maxConcurrentJobs: 1, startPaused: true,
                providerProfileResolver: id => id == profileId ? profile : null))
            {
                TranslationJobSnapshot enqueued = await coord1.EnqueueAsync(new EnqueueJobCommand(
                    InputPath: Path.Combine(tempDir, "paper.pdf"),
                    InputSize: 1024,
                    InputModifiedUtc: DateTimeOffset.UtcNow,
                    InputPageCount: 5,
                    OutputFolder: outDir,
                    Options: originalOptions,
                    Provider: originalProvider,
                    ProviderDisplayName: "OpenAI Custom"), CancellationToken.None);
                jobId = enqueued.Id;

                // Ensure plaintext secret is NEVER persisted in options_json
                Assert.DoesNotContain(secretValue, enqueued.OptionsJson ?? string.Empty);

                // Force Running state in DB to simulate process crash mid-translation
                await store1.UpsertAsync(enqueued with { State = JobState.Running, StartedAt = DateTimeOffset.UtcNow },
                    enqueued.OptionsJson ?? "{}", CancellationToken.None);
            }

            // 2. Restart with fresh SqliteJobStore + JobRecovery + new JobCoordinator
            var store2 = new SqliteJobStore(tempDir);
            await store2.InitializeAsync(CancellationToken.None);
            var mover = new OutputMover();
            var recovery = new JobRecovery(store2, new PdfInspector(),
                (r, dir, pol) => mover.MoveResults(r, dir, pol).FinalPaths, new SystemClock(), jobsWorkRoot);
            JobRecoverySummary summary = await recovery.RunAsync(CancellationToken.None);
            Assert.Equal(1, summary.InterruptedCount);

            var recordingBackend = new RecordingBackend();
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var coord2 = new JobCoordinator(
                store2, secretStore, recordingBackend, new SystemClock(), NullJobEventLog.Instance,
                (r, dir, pol) => mover.MoveResults(r, dir, pol).FinalPaths, jobsWorkRoot, maxConcurrentJobs: 1,
                providerProfileResolver: id => id == profileId ? profile : null);

            coord2.JobChanged += s => { if (s.Id == jobId && s.State == JobState.Completed) completed.TrySetResult(true); };
            coord2.LoadRecoveredJobs(summary.LoadedJobs, pauseQueueIfQueuedPresent: true);

            // 3. Retry the recovered Interrupted job -> verify original Options, Provider, and Secrets are preserved
            bool retried = await coord2.RetryAsync(jobId, CancellationToken.None);
            Assert.True(retried);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            TranslationRequest? req = recordingBackend.CapturedRequest;
            Assert.NotNull(req);
            Assert.Equal("ja", req!.Options.LangIn);
            Assert.Equal("en", req.Options.LangOut);
            Assert.Equal("1-3", req.Options.Pages);
            Assert.True(req.Options.OutputMono);
            Assert.False(req.Options.OutputDual);
            Assert.Equal(2, req.Options.Qps);
            Assert.True(req.Options.SplitShortLines);

            Assert.Equal(profileId, req.Provider.ProfileId);
            Assert.Equal("OpenAI", req.Provider.EngineType);
            Assert.Equal("gpt-4o-mini", req.Provider.Fields["openai_model"].GetString());
            Assert.NotNull(req.Provider.SecretRefs);
            Assert.Equal(secretKey, req.Provider.SecretRefs!["openai_api_key"]);
            Assert.NotNull(req.Secrets);
            Assert.Equal(secretValue, req.Secrets!["openai_api_key"]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IT_ST_02_RecoveredJobRetry_BlocksWhenProviderProfileDeleted()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-itst02-del-{Guid.NewGuid():N}");
        string jobsWorkRoot = Path.Combine(tempDir, "jobs");
        string outDir = Path.Combine(tempDir, "outputs");
        Directory.CreateDirectory(jobsWorkRoot);
        Directory.CreateDirectory(outDir);
        try
        {
            var store1 = new SqliteJobStore(tempDir);
            await store1.InitializeAsync(CancellationToken.None);
            var secretStore = new DpapiSecretStore(tempDir);

            Guid deletedProfileId = Guid.NewGuid();
            var originalProvider = new TranslationProviderConfig(
                deletedProfileId, "OpenAI", new Dictionary<string, JsonElement>(),
                new Dictionary<string, string> { ["openai_api_key"] = "provider/openai/openai_api_key" });

            string jobId;
            await using (var coord1 = new JobCoordinator(
                store1, secretStore, new RecordingBackend(), new SystemClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, jobsWorkRoot, maxConcurrentJobs: 1, startPaused: true))
            {
                TranslationJobSnapshot enqueued = await coord1.EnqueueAsync(new EnqueueJobCommand(
                    InputPath: Path.Combine(tempDir, "deleted-profile.pdf"),
                    InputSize: 512,
                    InputModifiedUtc: DateTimeOffset.UtcNow,
                    InputPageCount: 2,
                    OutputFolder: outDir,
                    Options: new TranslationOptions { LangIn = "en", LangOut = "ko" },
                    Provider: originalProvider,
                    ProviderDisplayName: "Deleted OpenAI"), CancellationToken.None);
                jobId = enqueued.Id;

                await store1.UpsertAsync(enqueued with { State = JobState.Running, StartedAt = DateTimeOffset.UtcNow },
                    enqueued.OptionsJson ?? "{}", CancellationToken.None);
            }

            // Restart with profile deleted (providerProfileResolver returns null)
            var store2 = new SqliteJobStore(tempDir);
            await store2.InitializeAsync(CancellationToken.None);
            var recovery = new JobRecovery(store2, new PdfInspector(),
                (r, _, _) => new[] { r.MonoPath! }, new SystemClock(), jobsWorkRoot);
            JobRecoverySummary summary = await recovery.RunAsync(CancellationToken.None);

            var recordingBackend = new RecordingBackend();
            await using var coord2 = new JobCoordinator(
                store2, secretStore, recordingBackend, new SystemClock(), NullJobEventLog.Instance,
                (r, _, _) => new[] { r.MonoPath! }, jobsWorkRoot, maxConcurrentJobs: 1,
                providerProfileResolver: _ => null);
            coord2.LoadRecoveredJobs(summary.LoadedJobs, pauseQueueIfQueuedPresent: true);

            bool retried = await coord2.RetryAsync(jobId, CancellationToken.None);
            Assert.False(retried);
            Assert.Equal(0, recordingBackend.StartCallCount);

            TranslationJobSnapshot? after = await store2.GetByIdAsync(jobId, CancellationToken.None);
            Assert.Equal(JobState.Interrupted, after?.State);
            Assert.Equal(ErrorCode.ProviderInvalid, after?.Error?.Code);
            Assert.Equal("번역 서비스 설정을 찾을 수 없음", after?.Error?.Detail);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteJobStore_RedactsUserHomePathsAndPartialApiKeysInErrorDetail()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-errredact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var redactor = new LogRedactor(@"D:\isolated\home");
            var store = new SqliteJobStore(tempDir, redactor);
            await store.InitializeAsync(CancellationToken.None);

            var snap = new TranslationJobSnapshot(
                Id: "20261206-150000-red01",
                Attempt: 1,
                ParentId: null,
                State: JobState.Failed,
                Priority: 0,
                InputPath: Path.Combine(tempDir, "in.pdf"),
                InputSize: 512,
                InputModifiedUtc: DateTimeOffset.UtcNow,
                InputPageCount: 1,
                OutputFolder: tempDir,
                EngineTag: "v2.10.2",
                ProviderProfileId: SettingsService.DefaultSiliconFlowProfileId,
                ProviderEngineType: "OpenAI",
                ProviderDisplayName: "OpenAI",
                EnqueuedAt: DateTimeOffset.UtcNow,
                StartedAt: DateTimeOffset.UtcNow,
                FinishedAt: DateTimeOffset.UtcNow,
                ProgressOverall: 10.0,
                ProgressStage: "Translate",
                Error: new TranslationError(
                    ErrorCode.AuthFailed,
                    "Error.AuthFailed",
                    "AuthenticationError",
                    @"Incorrect API key provided: sk-xxxx*****1234 in C:\Users\demoUser\Desktop\doc.pdf and D:\isolated\home\cache",
                    Retryable: false),
                Result: null);

            await store.UpsertAsync(snap, "{}", CancellationToken.None);

            TranslationJobSnapshot? loaded = await store.GetByIdAsync(snap.Id, CancellationToken.None);
            Assert.NotNull(loaded?.Error);
            string detail = loaded!.Error!.Detail;
            Assert.DoesNotContain("sk-xxxx*****1234", detail, StringComparison.Ordinal);
            Assert.DoesNotContain(@"C:\Users\demoUser", detail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"D:\isolated\home", detail, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("sk-***", detail, StringComparison.Ordinal);
            Assert.Contains("<USER>", detail, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteJobStore_WritesJobGlossariesOnlyOnceOnInitialInsert()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-glonce-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteJobStore(tempDir);
            await store.InitializeAsync(CancellationToken.None);

            string glossaryPath = Path.Combine(tempDir, "terms.csv");
            var payload = new PersistedJobPayload(new TranslationOptions { GlossaryPaths = new[] { glossaryPath } });
            string optionsJson = JsonSerializer.Serialize(payload);

            var snap = new TranslationJobSnapshot(
                Id: "20261206-155000-gl01",
                Attempt: 1,
                ParentId: null,
                State: JobState.Queued,
                Priority: 0,
                InputPath: Path.Combine(tempDir, "in.pdf"),
                InputSize: 256,
                InputModifiedUtc: DateTimeOffset.UtcNow,
                InputPageCount: 2,
                OutputFolder: tempDir,
                EngineTag: "v2.10.2",
                ProviderProfileId: SettingsService.DefaultSiliconFlowProfileId,
                ProviderEngineType: "SiliconFlowFree",
                ProviderDisplayName: "SiliconFlow Free",
                EnqueuedAt: DateTimeOffset.UtcNow,
                StartedAt: null,
                FinishedAt: null,
                ProgressOverall: 0.0,
                ProgressStage: null,
                Error: null,
                Result: null,
                OptionsJson: optionsJson);

            await store.UpsertAsync(snap, optionsJson, CancellationToken.None);
            // Subsequent progress/state upserts must NOT delete or duplicate job_glossaries
            await store.UpsertAsync(snap with { State = JobState.Running, ProgressOverall = 50.0 }, "{}", CancellationToken.None);
            await store.UpsertAsync(snap with { State = JobState.Completed, ProgressOverall = 100.0 }, optionsJson, CancellationToken.None);

            IReadOnlyList<string> recorded = await store.ListJobGlossariesAsync(snap.Id, CancellationToken.None);
            Assert.Single(recorded);
            Assert.Equal(glossaryPath, recorded[0]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
