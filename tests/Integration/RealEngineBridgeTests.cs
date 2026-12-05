using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Infrastructure.Backend;
using Xunit;
using Xunit.Abstractions;

namespace PDFMathTranslate.Integration.Tests;

/// <summary>
/// Real-engine integration tests (IT-BR-02 through IT-BR-09) using the isolated .devenv engine and home.
/// Excluded from CI via [Trait("Category", "RealEngine")].
/// Never modifies or reads %USERPROFILE%\.config\pdf2zh\config.v3.toml (SHA-256 hash check only).
/// </summary>
[Trait("Category", "RealEngine")]
public sealed class RealEngineBridgeTests
{
    private readonly ITestOutputHelper _output;

    public RealEngineBridgeTests(ITestOutputHelper output)
    {
        _output = output;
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

    private static (string RepoRoot, string DevRoot, string EngineDir, string PythonExe, string HomeDir) ResolveEnv()
    {
        string repo = FindRepoRoot();
        string dev = Environment.GetEnvironmentVariable("PMT_DEV_ROOT") ?? Path.Combine(repo, ".devenv");
        string engineDir = Path.Combine(dev, "runtime", "versions", "v2.10.2", "pdf2zh");
        string py = Path.Combine(engineDir, "runtime", "python.exe");
        string home = Path.Combine(dev, "home");
        if (!File.Exists(py))
            throw new FileNotFoundException($"Isolated real engine python not found at {py}. Set PMT_DEV_ROOT or prepare .devenv.");
        return (repo, dev, engineDir, py, home);
    }

    private static PythonBridgeBackend CreateRealBackend()
    {
        var (repo, _, engineDir, py, home) = ResolveEnv();
        var desc = new EngineDescriptor("v2.10.2", engineDir, Path.Combine(engineDir, "pdf2zh.exe"), py);
        var opts = new BridgeBackendOptions
        {
            BridgeScriptPath = Path.Combine(repo, "backend", "pmt_bridge", "pmt_bridge.py"),
            BridgeVersion = "2.0.0-phase2",
            HelloTimeout = TimeSpan.FromSeconds(60),
            FirstRunOfflineAssetHelloTimeout = TimeSpan.FromSeconds(600),
            StartToAcceptedTimeout = TimeSpan.FromSeconds(30),
            CancelGraceTimeout = TimeSpan.FromSeconds(10),
            HomeDirectoryOverride = home
        };
        return new PythonBridgeBackend(desc, opts);
    }

    private static string? ComputeRealConfigSha256()
    {
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "pdf2zh", "config.v3.toml");
        if (!File.Exists(path)) return null;
        using FileStream fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static string GenerateSamplePdf(string path, int pageCount)
    {
        var (repo, _, _, py, _) = ResolveEnv();
        string script = Path.Combine(repo, "spikes", "bridge", "make_sample_pdf.py");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var psi = new ProcessStartInfo(py, $"-I \"{script}\" \"{path}\" {pageCount}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        using Process p = Process.Start(psi)!;
        p.WaitForExit(30000);
        if (p.ExitCode != 0 || !File.Exists(path))
            throw new InvalidOperationException($"Failed to generate sample PDF: {p.StandardError.ReadToEnd()}");
        return path;
    }

    private static HashSet<IntPtr> SnapshotVisibleConsoleWindows()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            var sb = new StringBuilder(128);
            if (GetClassName(hWnd, sb, sb.Capacity) > 0)
            {
                string cls = sb.ToString();
                if (cls is "ConsoleWindowClass" or "PseudoConsoleWindow" or "CASCADIA_HOSTING_WINDOW_CLASS")
                {
                    set.Add(hWnd);
                }
            }
            return true;
        }, IntPtr.Zero);
        return set;
    }

    private static int CountLingeringEnginePythons(string engineDir)
    {
        string prefix = Path.GetFullPath(engineDir).TrimEnd('\\') + "\\";
        int count = 0;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (!p.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase)) continue;
                string? exe = p.MainModule?.FileName;
                if (exe is not null && exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            catch
            {
                // Access denied or exited.
            }
            finally
            {
                p.Dispose();
            }
        }
        return count;
    }

    [Fact]
    public async Task IT_BR_02_Selftest_SucceedsWithin60Seconds()
    {
        string? hashBefore = ComputeRealConfigSha256();
        PythonBridgeBackend backend = CreateRealBackend();

        var sw = Stopwatch.StartNew();
        EngineHealthStatus health = await backend.CheckHealthAsync(CancellationToken.None);
        sw.Stop();

        _output.WriteLine($"IT-BR-02 selftest: status={health.Status}, durationMs={sw.ElapsedMilliseconds}");
        Assert.Equal(EngineHealthLevel.Healthy, health.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"Selftest took {sw.Elapsed.TotalSeconds:F1}s");

        BackendCapabilities caps = await backend.GetCapabilitiesAsync(refresh: false, CancellationToken.None);
        Assert.Equal(1, caps.ProtocolVersion);
        Assert.Equal("2.10.2", caps.EngineVersion);
        Assert.Equal("0.7.1", caps.BabeldocVersion);
        Assert.Equal("pdf2zh_next_2_10", caps.Adapter);
        Assert.False(caps.SupportsPauseResume);
        Assert.Equal(hashBefore, ComputeRealConfigSha256());
    }

    [Fact]
    public async Task IT_BR_09_DescribeProviders_Extracts24Services()
    {
        string? hashBefore = ComputeRealConfigSha256();
        PythonBridgeBackend backend = CreateRealBackend();

        ProviderSchema schema = await backend.DescribeProvidersAsync(CancellationToken.None);
        _output.WriteLine($"IT-BR-09 describe: engineVersion={schema.EngineVersion}, providers={schema.Providers.Count}");
        Assert.Equal("2.10.2", schema.EngineVersion);
        Assert.True(schema.Providers.Count >= 24, $"Expected >=24 providers, got {schema.Providers.Count}");
        Assert.Contains(schema.Providers, p => p.EngineType == "SiliconFlowFree");
        Assert.Contains(schema.Providers, p => p.EngineType == "OpenAI");

        BackendCapabilities caps = await backend.GetCapabilitiesAsync(refresh: true, CancellationToken.None);
        Assert.DoesNotContain(caps.OptionFields!, f => f.Name == "watermark_output_mode");
        Assert.DoesNotContain(caps.OptionFields!, f => f.Name == "table_model");
        Assert.Equal(hashBefore, ComputeRealConfigSha256());
    }

    [Fact]
    public async Task IT_BR_03_07_08_RealTranslation1Page_ZeroConsole_ConfigUnchanged()
    {
        string? hashBefore = ComputeRealConfigSha256();
        var (_, devRoot, engineDir, _, _) = ResolveEnv();
        string workRoot = Path.Combine(devRoot, "work", $"it-br-03-{Guid.NewGuid():N}");
        string outDir = Path.Combine(workRoot, "out");
        Directory.CreateDirectory(outDir);

        HashSet<IntPtr> consolesBefore = SnapshotVisibleConsoleWindows();
        var newConsoles = new List<IntPtr>();
        using var watchCts = new CancellationTokenSource();
        Task watcher = Task.Run(async () =>
        {
            while (!watchCts.IsCancellationRequested)
            {
                foreach (IntPtr h in SnapshotVisibleConsoleWindows())
                {
                    if (!consolesBefore.Contains(h) && !newConsoles.Contains(h))
                        newConsoles.Add(h);
                }
                await Task.Delay(50);
            }
        });

        try
        {
            string inputPdf = GenerateSamplePdf(Path.Combine(workRoot, "sample-1p.pdf"), 1);
            PythonBridgeBackend backend = CreateRealBackend();
            var req = new TranslationRequest(
                JobId: "20261206-051000-itbr03",
                InputPath: inputPdf,
                WorkDir: outDir,
                Options: new TranslationOptions { LangIn = "en", LangOut = "ko", Qps = 4 },
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "SiliconFlowFree", new Dictionary<string, JsonElement>()));

            var sw = Stopwatch.StartNew();
            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            int progressCount = 0;
            ResultEvent? resultEv = null;
            ErrorEvent? errorEv = null;

            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                if (ev is ProgressEvent) progressCount++;
                else if (ev is ResultEvent r) resultEv = r;
                else if (ev is ErrorEvent e) errorEv = e;
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            sw.Stop();

            _output.WriteLine($"IT-BR-03: exit={exitCode}, elapsed={sw.Elapsed.TotalSeconds:F1}s, progress={progressCount}, mono={resultEv?.Result.MonoPath}, dual={resultEv?.Result.DualPath}");
            Assert.Null(errorEv);
            Assert.Equal(0, exitCode);
            Assert.NotNull(resultEv);
            Assert.True(progressCount > 0);
            Assert.True(File.Exists(resultEv!.Result.MonoPath), "Mono PDF missing");
            Assert.True(File.Exists(resultEv.Result.DualPath), "Dual PDF missing");
            Assert.True(new FileInfo(resultEv.Result.MonoPath!).Length > 0);
            Assert.True(new FileInfo(resultEv.Result.DualPath!).Length > 0);

            // Phase 3 condition #4: verify PdfInspector on real engine-generated dual PDF (never throws or blocks)
            var inspector = new PDFMathTranslate.Infrastructure.Files.PdfInspector();
            PdfDocumentInfo dualInfo = await inspector.InspectAsync(resultEv.Result.DualPath!, CancellationToken.None);
            _output.WriteLine($"PdfInspector on real dual PDF: valid={dualInfo.IsValidPdfHeader}, pages={dualInfo.PageCount?.ToString() ?? "unknown"}, encrypted={dualInfo.IsLikelyEncrypted}");
            Assert.True(dualInfo.IsValidPdfHeader);

            Assert.Equal(0, CountLingeringEnginePythons(engineDir));
        }
        finally
        {
            watchCts.Cancel();
            try { await watcher; } catch { }
            if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true);
        }

        Assert.Empty(newConsoles); // IT-BR-07: zero visible console windows
        Assert.Equal(hashBefore, ComputeRealConfigSha256()); // IT-BR-08: config.v3.toml unchanged
    }

    [Fact]
    public async Task IT_BR_04_Cancel20PageTranslation_ExitsWithin10Seconds_ZeroOrphans()
    {
        string? hashBefore = ComputeRealConfigSha256();
        var (_, devRoot, engineDir, _, _) = ResolveEnv();
        string workRoot = Path.Combine(devRoot, "work", $"it-br-04-{Guid.NewGuid():N}");
        string outDir = Path.Combine(workRoot, "out");
        Directory.CreateDirectory(outDir);

        try
        {
            string inputPdf = GenerateSamplePdf(Path.Combine(workRoot, "sample-20p.pdf"), 20);
            PythonBridgeBackend backend = CreateRealBackend();
            var req = new TranslationRequest(
                JobId: "20261206-051001-itbr04",
                InputPath: inputPdf,
                WorkDir: outDir,
                Options: new TranslationOptions { LangIn = "en", LangOut = "ko", Qps = 4 },
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "SiliconFlowFree", new Dictionary<string, JsonElement>()));

            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            bool cancelSent = false;
            bool gotCancelled = false;
            var cancelSw = new Stopwatch();

            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                if (!cancelSent && ev is ProgressEvent)
                {
                    cancelSent = true;
                    cancelSw.Start();
                    await session.RequestCancelAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                }
                else if (ev is CancelledEvent)
                {
                    gotCancelled = true;
                }
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            cancelSw.Stop();
            await Task.Delay(500);

            _output.WriteLine($"IT-BR-04 cancel: exit={exitCode}, cancelled={gotCancelled}, cancelDurationMs={cancelSw.ElapsedMilliseconds}");
            Assert.True(cancelSent, "Never received progress to trigger cancel");
            Assert.True(gotCancelled || exitCode == 0, $"Expected cancelled event or clean exit, got exit={exitCode}");
            Assert.True(cancelSw.Elapsed < TimeSpan.FromSeconds(12), $"Cancel took too long: {cancelSw.Elapsed.TotalSeconds:F2}s");
            Assert.Equal(0, CountLingeringEnginePythons(engineDir));
        }
        finally
        {
            if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true);
        }

        Assert.Equal(hashBefore, ComputeRealConfigSha256());
    }

    [Fact]
    public async Task IT_BR_05_JobTerminationOnHostAbort_LeavesZeroPythonProcesses()
    {
        string? hashBefore = ComputeRealConfigSha256();
        var (_, devRoot, engineDir, _, _) = ResolveEnv();
        string workRoot = Path.Combine(devRoot, "work", $"it-br-05-{Guid.NewGuid():N}");
        string outDir = Path.Combine(workRoot, "out");
        Directory.CreateDirectory(outDir);

        try
        {
            string inputPdf = GenerateSamplePdf(Path.Combine(workRoot, "sample-20p.pdf"), 20);
            PythonBridgeBackend backend = CreateRealBackend();
            var req = new TranslationRequest(
                JobId: "20261206-051002-itbr05",
                InputPath: inputPdf,
                WorkDir: outDir,
                Options: new TranslationOptions { LangIn = "en", LangOut = "ko", Qps = 4 },
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "SiliconFlowFree", new Dictionary<string, JsonElement>()));

            ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await foreach (BackendEvent ev in session.ReadEventsAsync(readCts.Token))
                {
                    if (ev is ProgressEvent)
                    {
                        // Simulate abrupt host abort by disposing the session (closes/terminates KILL_ON_JOB_CLOSE Job)
                        await session.DisposeAsync();
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await session.DisposeAsync();
            }

            await Task.Delay(1500);
            int lingering = CountLingeringEnginePythons(engineDir);
            _output.WriteLine($"IT-BR-05 lingering engine python processes after Job close: {lingering}");
            Assert.Equal(0, lingering);
        }
        finally
        {
            if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true);
        }

        Assert.Equal(hashBefore, ComputeRealConfigSha256());
    }

    [Fact]
    public async Task IT_BR_06_InvalidOpenAiKey_MapsToAuthFailed_AndRedactsKey()
    {
        const string fakeKey = "sk-invalid-phase2-test";
        string? hashBefore = ComputeRealConfigSha256();
        var (_, devRoot, engineDir, _, _) = ResolveEnv();
        string workRoot = Path.Combine(devRoot, "work", $"it-br-06-{Guid.NewGuid():N}");
        string outDir = Path.Combine(workRoot, "out");
        Directory.CreateDirectory(outDir);

        try
        {
            string inputPdf = GenerateSamplePdf(Path.Combine(workRoot, "sample-1p.pdf"), 1);
            PythonBridgeBackend backend = CreateRealBackend();
            var req = new TranslationRequest(
                JobId: "20261206-051003-itbr06",
                InputPath: inputPdf,
                WorkDir: outDir,
                Options: new TranslationOptions { LangIn = "en", LangOut = "ko", Qps = 4 },
                Provider: new TranslationProviderConfig(Guid.NewGuid(), "OpenAI", new Dictionary<string, JsonElement>()),
                Secrets: new Dictionary<string, string> { ["openai_api_key"] = fakeKey });

            await using ITranslationSession session = await backend.StartTranslationAsync(req, CancellationToken.None);
            var errors = new List<ErrorEvent>();
            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                if (ev is ErrorEvent err) errors.Add(err);
            }

            int exitCode = await session.WaitForExitAsync(CancellationToken.None);
            _output.WriteLine($"IT-BR-06: exit={exitCode}, errors={errors.Count}, firstCode={errors.FirstOrDefault()?.Error.Code}, detail={errors.FirstOrDefault()?.Error.Detail}");

            Assert.NotEmpty(errors);
            Assert.Equal(ErrorCode.AuthFailed, errors[0].Error.Code);
            Assert.DoesNotContain(fakeKey, errors[0].Error.Detail, StringComparison.Ordinal);

            string jobLog = Path.Combine(workRoot, "job.log");
            if (File.Exists(jobLog))
            {
                string logText = await File.ReadAllTextAsync(jobLog);
                Assert.DoesNotContain(fakeKey, logText, StringComparison.Ordinal);
            }
            Assert.Equal(0, CountLingeringEnginePythons(engineDir));
        }
        finally
        {
            if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true);
        }

        Assert.Equal(hashBefore, ComputeRealConfigSha256());
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
