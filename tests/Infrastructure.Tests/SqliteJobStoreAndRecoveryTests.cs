using System.Diagnostics;
using System.Text;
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
}
