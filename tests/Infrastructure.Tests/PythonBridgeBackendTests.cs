using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Backend;
using PDFMathTranslate.Infrastructure.Files;
using PDFMathTranslate.Infrastructure.Logging;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

/// <summary>
/// IT-BR-01 (C# side): End-to-end protocol v1 tests of PythonBridgeBackend, BridgeSession,
/// BridgeProcessLauncher (JobObjectProcess F-07), and JsonLinesChannel (BOM-free UTF-8 F-01)
/// against the real backend/pmt_bridge/pmt_bridge.py with a fake engine module tree.
/// </summary>
public sealed class PythonBridgeBackendTests
{
    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PDFMathTranslate-Desktop.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private static string FindPythonExecutable(string repoRoot)
    {
        string? explicitPy = Environment.GetEnvironmentVariable("PMT_TEST_PYTHON");
        if (!string.IsNullOrWhiteSpace(explicitPy) && File.Exists(explicitPy))
            return explicitPy;

        string devRoot = Environment.GetEnvironmentVariable("PMT_DEV_ROOT")
            ?? Path.Combine(repoRoot, ".devenv");
        string embeddedPy = Path.Combine(devRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "runtime", "python.exe");
        if (File.Exists(embeddedPy))
            return embeddedPy;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(entry.Trim(), "python.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        throw new InvalidOperationException("No Python executable found for IT-BR-01.");
    }

    private static string CreateFakeEngine(string root, string scenario = "ok", string version = "2.10.2")
    {
        string sp = Path.Combine(root, "site-packages");
        WriteText(Path.Combine(sp, "babeldoc", "__init__.py"), "__version__ = \"0.7.1\"\n");
        WriteText(Path.Combine(sp, "pdf2zh_next", "__init__.py"), $"__version__ = \"{version}\"\n");
        WriteText(Path.Combine(sp, "pdf2zh_next", "config", "__init__.py"), "");
        WriteText(Path.Combine(sp, "pdf2zh_next", "config", "model.py"), """
class _FieldInfo:
    def __init__(self, annotation, default=None, description=None, required=False):
        self.annotation = annotation
        self.default = default
        self.description = description
        self._required = required
    def is_required(self):
        return self._required

class TranslationSettings:
    model_fields = {
        "lang_in": _FieldInfo(str, "en", "Source language"),
        "lang_out": _FieldInfo(str, "ko", "Target language"),
        "qps": _FieldInfo(int, 4, "QPS"),
    }

class PDFSettings:
    model_fields = {
        "pages": _FieldInfo(str, None, "Pages"),
        "watermark_output_mode": _FieldInfo(str, "watermarked", "Deprecated"),
        "table_model": _FieldInfo(str, "none", "Deprecated"),
    }
""");
        WriteText(Path.Combine(sp, "pdf2zh_next", "config", "translate_engine_model.py"), """
from pdf2zh_next.config.model import _FieldInfo

class _OpenAISettings:
    model_fields = {
        "translate_engine_type": _FieldInfo(str, "OpenAI"),
        "openai_api_key": _FieldInfo(str, None, "API Key", required=True),
        "openai_model": _FieldInfo(str, "gpt-4o-mini", "Model"),
    }

class _SiliconFlowFreeSettings:
    model_fields = {
        "translate_engine_type": _FieldInfo(str, "SiliconFlowFree"),
    }

class _Meta:
    def __init__(self, engine_type, name, model):
        self.translate_engine_type = engine_type
        self.name = name
        self.setting_model_type = model

TRANSLATION_ENGINE_METADATA = [
    _Meta("SiliconFlowFree", "SiliconFlow Free", _SiliconFlowFreeSettings),
    _Meta("OpenAI", "OpenAI", _OpenAISettings),
]
""");
        WriteText(Path.Combine(sp, "pdf2zh_next", "config", "cli_env_model.py"), """
class _EngineObj:
    def __init__(self, engine_type):
        self.translate_engine_type = engine_type

class _TranslationObj:
    def __init__(self, output):
        self.output = output

class _SettingsModel:
    def __init__(self, nested):
        self.nested = nested
        self.translate_engine_settings = _EngineObj(nested.get("engine_type", "SiliconFlowFree"))
        self.translation = _TranslationObj(nested.get("output", ""))
    def validate_settings(self):
        return True

class CLIEnvSettingsModel:
    def __init__(self, **nested):
        self._nested = nested
    def to_settings_model(self):
        return _SettingsModel(self._nested)
""");
        WriteText(Path.Combine(sp, "pdf2zh_next", "config", "main.py"), """
import argparse

class _Magic:
    pass

MagicDefault = _Magic()

def build_args_parser():
    p = argparse.ArgumentParser()
    p.add_argument("--siliconflowfree", action="store_true", default=MagicDefault)
    p.add_argument("--openai", action="store_true", default=MagicDefault)
    p.add_argument("--openai-api-key", default=MagicDefault)
    p.add_argument("--lang-in", default=MagicDefault)
    p.add_argument("--lang-out", default=MagicDefault)
    p.add_argument("--output", default=MagicDefault)
    p.add_argument("--qps", default=MagicDefault)
    return p, None

class ConfigManager:
    def parse_dict_vars(self, dict_vars):
        out = dict(dict_vars)
        out["engine_type"] = "OpenAI" if out.get("openai") else "SiliconFlowFree"
        return out
""");
        WriteText(Path.Combine(sp, "pdf2zh_next", "high_level.py"), """
import asyncio
import os

SCENARIO = "__SCENARIO__"

class _Result:
    def __init__(self, out_dir):
        mono = os.path.join(out_dir, "doc-mono.pdf")
        dual = os.path.join(out_dir, "doc-dual.pdf")
        self.mono_pdf_path = mono
        self.dual_pdf_path = dual
        self.no_watermark_mono_pdf_path = mono
        self.no_watermark_dual_pdf_path = dual
        self.auto_extracted_glossary_path = None
        self.total_seconds = 0.5
        self.peak_memory_usage = 4096

async def do_translate_async_stream(settings, input_path):
    print("STDERR NOISE FROM FAKE ENGINE")
    if SCENARIO == "auth_error":
        yield {
            "type": "error",
            "error_type": "AuthenticationError",
            "error": "401 Unauthorized: invalid api key sk-csharp-fake-secret-999",
            "details": "Bearer sk-csharp-fake-secret-999",
        }
        return
    yield {"type": "stage_summary", "stages": [{"name": "Parse", "weight": 0.5}, {"name": "Translate", "weight": 0.5}], "part_index": 1, "total_parts": 1}
    yield {"type": "progress_start", "stage": "Parse", "stage_current": 0, "stage_total": 10, "overall_progress": 0.0, "part_index": 1, "total_parts": 1}
    if SCENARIO == "slow_cancel":
        for i in range(1, 200):
            await asyncio.sleep(0.05)
            yield {"type": "progress_update", "stage": "Translate", "stage_current": i, "stage_total": 200, "overall_progress": float(i) / 2.0, "part_index": 1, "total_parts": 1}
    else:
        yield {"type": "progress_end", "stage": "Translate", "stage_current": 10, "stage_total": 10, "overall_progress": 100.0, "part_index": 1, "total_parts": 1}
        yield {"type": "finish", "translate_result": _Result(settings.translation.output), "token_usage": {"main": {"total": 42, "prompt": 20, "completion": 22, "cacheHitPrompt": 0}}}
""".Replace("__SCENARIO__", scenario));
        return root;
    }

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static PythonBridgeBackend CreateBackend(string fakeEngineDir, string repoRoot, TimeSpan? startToAccepted = null)
    {
        string py = FindPythonExecutable(repoRoot);
        var desc = new EngineDescriptor("v2.10.2-fake", fakeEngineDir, Path.Combine(fakeEngineDir, "pdf2zh.exe"), py);
        var opts = new BridgeBackendOptions
        {
            BridgeScriptPath = Path.Combine(repoRoot, "backend", "pmt_bridge", "pmt_bridge.py"),
            BridgeVersion = "2.0.0-test",
            HelloTimeout = TimeSpan.FromSeconds(20),
            StartToAcceptedTimeout = startToAccepted ?? TimeSpan.FromSeconds(15),
            CancelGraceTimeout = TimeSpan.FromSeconds(5)
        };
        return new PythonBridgeBackend(desc, opts);
    }

    [Fact]
    public async Task IT_BR_01_Selftest_Describe_And_ImportConfig_WorkWithFakeEngine()
    {
        string repoRoot = FindRepoRoot();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-itbr01-{Guid.NewGuid():N}");
        try
        {
            string fakeEng = CreateFakeEngine(Path.Combine(tempRoot, "engine"));
            PythonBridgeBackend backend = CreateBackend(fakeEng, repoRoot);

            EngineHealthStatus health = await backend.CheckHealthAsync(CancellationToken.None);
            Assert.Equal(EngineHealthLevel.Healthy, health.Status);

            BackendCapabilities caps = await backend.GetCapabilitiesAsync(refresh: true, CancellationToken.None);
            Assert.Equal(1, caps.ProtocolVersion);
            Assert.Equal("2.10.2", caps.EngineVersion);
            Assert.Equal("pdf2zh_next_2_10", caps.Adapter);
            Assert.False(caps.SupportsPauseResume);
            Assert.False(caps.SupportsWatermarkBoth);

            ProviderSchema schema = await backend.DescribeProvidersAsync(CancellationToken.None);
            Assert.Contains(schema.Providers, p => p.EngineType == "SiliconFlowFree");
            Assert.Contains(schema.Providers, p => p.EngineType == "OpenAI");

            // Fixture TOML only — never touch real config.v3.toml
            string fixtureToml = Path.Combine(tempRoot, "fixture.toml");
            WriteText(fixtureToml, "openai = true\nopenai_api_key = \"sk-fixture-key-123456\"\n[translation]\nlang_in = \"en\"\nlang_out = \"ko\"\nqps = 5\n");
            LegacyConfigImport imported = await backend.ImportLegacyConfigAsync(fixtureToml, includeSecrets: false, CancellationToken.None);
            Assert.Equal("en", imported.LangIn);
            Assert.Equal("ko", imported.LangOut);
            Assert.Equal(5, imported.Qps);
            Assert.Contains("openai_api_key", imported.SecretFieldNames);
            Assert.Null(imported.ConsentedSecrets);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task IT_BR_01_StartTranslation_StreamsProgressAndResult_AndRedactsErrors()
    {
        string repoRoot = FindRepoRoot();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-itbr01-run-{Guid.NewGuid():N}");
        try
        {
            string fakeEng = CreateFakeEngine(Path.Combine(tempRoot, "engine"), scenario: "ok");
            PythonBridgeBackend backend = CreateBackend(fakeEng, repoRoot);
            string workOut = Path.Combine(tempRoot, "job1", "out");

            var req = new TranslationRequest(
                JobId: "20261206-050000-abcdef",
                InputPath: Path.Combine(tempRoot, "in.pdf"),
                WorkDir: workOut,
                Options: new TranslationOptions { LangIn = "en", LangOut = "ko", Qps = 4 },
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "SiliconFlowFree", new Dictionary<string, JsonElement>()));

            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            var events = new List<BackendEvent>();
            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                events.Add(ev);
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            Assert.Equal(0, exitCode);
            Assert.Contains(events, e => e is ProgressEvent);
            ResultEvent resultEv = Assert.Single(events.OfType<ResultEvent>());
            Assert.NotNull(resultEv.Result.MonoPath);
            Assert.Null(resultEv.Result.NoWatermarkMonoPath); // F-03 deduplicated
            Assert.Equal(42, resultEv.Result.TokenUsage?.Main?.Total);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task IT_BR_01_Cancel_TerminatesWithinGrace()
    {
        string repoRoot = FindRepoRoot();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-itbr01-cancel-{Guid.NewGuid():N}");
        try
        {
            string fakeEng = CreateFakeEngine(Path.Combine(tempRoot, "engine"), scenario: "slow_cancel");
            PythonBridgeBackend backend = CreateBackend(fakeEng, repoRoot);
            string workOut = Path.Combine(tempRoot, "job2", "out");

            var req = new TranslationRequest(
                JobId: "20261206-050001-canc01",
                InputPath: Path.Combine(tempRoot, "in.pdf"),
                WorkDir: workOut,
                Options: new TranslationOptions(),
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "SiliconFlowFree", new Dictionary<string, JsonElement>()));

            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            var events = new List<BackendEvent>();
            bool cancelSent = false;

            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                events.Add(ev);
                if (!cancelSent && ev is ProgressEvent)
                {
                    cancelSent = true;
                    await session.RequestCancelAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                }
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            Assert.Equal(0, exitCode);
            Assert.Contains(events, e => e is CancelledEvent);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task IT_BR_01_AuthError_MapsToAuthFailed_AndNeverLeaksSecret()
    {
        string repoRoot = FindRepoRoot();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-itbr01-auth-{Guid.NewGuid():N}");
        try
        {
            string fakeEng = CreateFakeEngine(Path.Combine(tempRoot, "engine"), scenario: "auth_error");
            PythonBridgeBackend backend = CreateBackend(fakeEng, repoRoot);
            string workOut = Path.Combine(tempRoot, "job3", "out");

            var req = new TranslationRequest(
                JobId: "20261206-050002-auth01",
                InputPath: Path.Combine(tempRoot, "in.pdf"),
                WorkDir: workOut,
                Options: new TranslationOptions(),
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "OpenAI", new Dictionary<string, JsonElement>()),
                Secrets: new Dictionary<string, string> { ["openai_api_key"] = "sk-csharp-fake-secret-999" });

            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            var events = new List<BackendEvent>();
            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                events.Add(ev);
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            Assert.Equal(4, exitCode);
            ErrorEvent errEv = Assert.Single(events.OfType<ErrorEvent>());
            Assert.Equal(ErrorCode.AuthFailed, errEv.Error.Code);
            Assert.False(errEv.Error.Retryable);
            Assert.DoesNotContain("sk-csharp-fake-secret-999", errEv.Error.Detail, StringComparison.Ordinal);

            string stderrLog = Path.Combine(tempRoot, "job3", "bridge-stderr.log");
            if (File.Exists(stderrLog))
            {
                string logText = await File.ReadAllTextAsync(stderrLog);
                Assert.DoesNotContain("sk-csharp-fake-secret-999", logText, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task IT_BR_01_TwoRunsWithRealBridgeChannel_PreservesJobLogAttempt1StageRecoveredAndAttempt2()
    {
        string repoRoot = FindRepoRoot();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-itbr01-logpreserve-{Guid.NewGuid():N}");
        string jobsWorkRoot = Path.Combine(tempRoot, "jobs");
        string outDir = Path.Combine(tempRoot, "outputs");
        Directory.CreateDirectory(jobsWorkRoot);
        Directory.CreateDirectory(outDir);
        try
        {
            string fakeEng = CreateFakeEngine(Path.Combine(tempRoot, "engine"), scenario: "ok");
            PythonBridgeBackend backend = CreateBackend(fakeEng, repoRoot);
            string inputPdf = Path.Combine(tempRoot, "sample.pdf");
            await File.WriteAllTextAsync(inputPdf, "%PDF-1.4\n%%EOF\n", Encoding.ASCII);

            var store = new SqliteJobStore(tempRoot);
            await store.InitializeAsync(CancellationToken.None);
            var eventLog = new RedactedJobEventLog(NullLogger<RedactedJobEventLog>.Instance, new LogRedactor());
            var mover = new OutputMover();
            var secretStore = new DpapiSecretStore(tempRoot);

            // Attempt 1 through real PythonBridgeBackend + JsonLinesChannel + RedactedJobEventLog
            var attempt1Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string jobId;
            await using (var coord1 = new JobCoordinator(
                store, secretStore, backend, new SystemClock(), eventLog,
                (r, _, _) => new[] { r.MonoPath! }, jobsWorkRoot, maxConcurrentJobs: 1))
            {
                coord1.JobChanged += s =>
                {
                    if (s.State == JobState.Completed) attempt1Done.TrySetResult(true);
                };
                TranslationJobSnapshot enqueued = await coord1.EnqueueAsync(new EnqueueJobCommand(
                    InputPath: inputPdf,
                    InputSize: 64,
                    InputModifiedUtc: DateTimeOffset.UtcNow,
                    InputPageCount: 1,
                    OutputFolder: outDir,
                    Options: new TranslationOptions { LangIn = "en", LangOut = "ko" },
                    Provider: new TranslationProviderConfig(SettingsService.DefaultSiliconFlowProfileId, "SiliconFlowFree", new Dictionary<string, JsonElement>()),
                    ProviderDisplayName: "SiliconFlow Free"), CancellationToken.None);
                jobId = enqueued.Id;
                await attempt1Done.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }

            // Simulate crash in Running state & restart recovery -> logs "Recovered: <id> Running → Interrupted" into job.log
            TranslationJobSnapshot? saved = await store.GetByIdAsync(jobId, CancellationToken.None);
            Assert.NotNull(saved);
            await store.UpsertAsync(saved! with { State = JobState.Running, FinishedAt = null }, saved.OptionsJson ?? "{}", CancellationToken.None);

            var recovery = new JobRecovery(store, new PdfInspector(),
                (r, _, _) => new[] { r.MonoPath! }, new SystemClock(), jobsWorkRoot, eventLog);
            JobRecoverySummary summary = await recovery.RunAsync(CancellationToken.None);
            Assert.Equal(1, summary.InterruptedCount);

            // Attempt 2 via RetryAsync through real PythonBridgeBackend + JsonLinesChannel
            var attempt2Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (var coord2 = new JobCoordinator(
                store, secretStore, backend, new SystemClock(), eventLog,
                (r, _, _) => new[] { r.MonoPath! }, jobsWorkRoot, maxConcurrentJobs: 1))
            {
                coord2.JobChanged += s =>
                {
                    if (s.Id == jobId && s.Attempt == 2 && s.State == JobState.Completed)
                        attempt2Done.TrySetResult(true);
                };
                coord2.LoadRecoveredJobs(summary.LoadedJobs, pauseQueueIfQueuedPresent: false);
                Assert.True(await coord2.RetryAsync(jobId, CancellationToken.None));
                await attempt2Done.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }

            // Verify job.log retained Attempt 1 Job started + Stage changed + Recovered + Attempt 2 Job started + completed
            string jobLogPath = Path.Combine(jobsWorkRoot, jobId, "job.log");
            Assert.True(File.Exists(jobLogPath));
            string jobLog = await File.ReadAllTextAsync(jobLogPath);
            Assert.Contains("Job started (attempt=1", jobLog);
            Assert.Contains("Stage changed:", jobLog);
            Assert.Contains($"Recovered: {jobId} Running → Interrupted", jobLog);
            Assert.Contains("Job started (attempt=2", jobLog);

            // Bridge stderr is isolated in bridge-stderr.log (never overwrites job.log)
            string stderrLogPath = Path.Combine(jobsWorkRoot, jobId, "bridge-stderr.log");
            Assert.True(File.Exists(stderrLogPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
