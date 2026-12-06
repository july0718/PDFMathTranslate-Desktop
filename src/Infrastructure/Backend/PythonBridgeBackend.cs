using System.Diagnostics;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Validation;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Backend;

/// <summary>
/// Production ITranslationBackend powered by backend/pmt_bridge/pmt_bridge.py (protocol v1).
/// </summary>
public sealed class PythonBridgeBackend : ITranslationBackend
{
    private readonly BridgeBackendOptions _options;
    private readonly BridgeProcessLauncher _launcher;
    private readonly LogRedactor _redactor;
    private readonly EngineErrorClassifier _classifier;
    private BackendCapabilities? _cachedCapabilities;

    public EngineDescriptor Engine { get; }

    public PythonBridgeBackend(
        EngineDescriptor engine,
        BridgeBackendOptions options,
        LogRedactor? redactor = null,
        EngineErrorClassifier? classifier = null)
    {
        Engine = engine;
        _options = options;
        _launcher = new BridgeProcessLauncher();
        _redactor = redactor ?? new LogRedactor();
        _classifier = classifier ?? EngineErrorClassifier.Default;
    }

    public async Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct)
    {
        if (!refresh && _cachedCapabilities is not null)
        {
            return _cachedCapabilities;
        }

        string tempWork = CreateTempWorkDir("caps");
        try
        {
            (int exitCode, List<BridgeFrame> frames, _) = await RunOneShotAsync(
                "describe",
                tempWork,
                extraArgs: null,
                ct).ConfigureAwait(false);

            BridgeFrame? hello = frames.FirstOrDefault(f => f.Type == "hello");
            if (exitCode != 0 || hello is null)
            {
                BridgeFrame? err = frames.FirstOrDefault(f => f.Type == "error");
                throw new InvalidOperationException(
                    $"Failed to query bridge capabilities (exit={exitCode}): {err?.Message ?? "no hello frame"}");
            }

            _cachedCapabilities = BridgeFrameMapper.ParseCapabilities(hello);
            return _cachedCapabilities;
        }
        finally
        {
            TryDeleteDir(tempWork);
        }
    }

    public async Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (!File.Exists(Engine.PythonPath))
        {
            return new EngineHealthStatus(
                EngineHealthLevel.NotInstalled,
                Engine.Tag,
                Engine.PythonPath,
                DateTimeOffset.UtcNow,
                sw.ElapsedMilliseconds,
                new[] { new HealthProblem("ENGINE_NOT_INSTALLED", "Engine python.exe not found.") });
        }

        string tempWork = CreateTempWorkDir("selftest");
        try
        {
            (int exitCode, List<BridgeFrame> frames, string stderrTail) = await RunOneShotAsync(
                "selftest",
                tempWork,
                new[] { "--out-dir", BridgeProcessLauncher.Quote(tempWork) },
                ct).ConfigureAwait(false);

            sw.Stop();
            BridgeFrame? hello = frames.FirstOrDefault(f => f.Type == "hello");
            BridgeFrame? self = frames.FirstOrDefault(f => f.Type == "selftest");
            if (exitCode == 0 && hello is not null && self?.Ok == true)
            {
                _cachedCapabilities = BridgeFrameMapper.ParseCapabilities(hello);
                bool hasWarnings = _cachedCapabilities.Warnings is { Count: > 0 };
                var problems = hasWarnings
                    ? _cachedCapabilities.Warnings!.Select(w => new HealthProblem("ENGINE_WARNING", w)).ToList()
                    : new List<HealthProblem>();
                return new EngineHealthStatus(
                    hasWarnings ? EngineHealthLevel.Degraded : EngineHealthLevel.Healthy,
                    Engine.Tag,
                    Engine.PythonPath,
                    DateTimeOffset.UtcNow,
                    sw.ElapsedMilliseconds,
                    problems);
            }

            BridgeFrame? err = frames.FirstOrDefault(f => f.Type == "error");
            EngineHealthLevel level = exitCode == 3 ? EngineHealthLevel.Incompatible : EngineHealthLevel.Broken;
            return new EngineHealthStatus(
                level,
                Engine.Tag,
                Engine.PythonPath,
                DateTimeOffset.UtcNow,
                sw.ElapsedMilliseconds,
                new[] { new HealthProblem(err?.Code ?? "BRIDGE_SELFTEST_FAILED", err?.Message ?? stderrTail) });
        }
        finally
        {
            TryDeleteDir(tempWork);
        }
    }

    public async Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct)
    {
        string tempWork = CreateTempWorkDir("describe");
        try
        {
            (int exitCode, List<BridgeFrame> frames, _) = await RunOneShotAsync("describe", tempWork, null, ct).ConfigureAwait(false);
            BridgeFrame? desc = frames.FirstOrDefault(f => f.Type == "describe");
            if (exitCode != 0 || desc is null)
            {
                BridgeFrame? err = frames.FirstOrDefault(f => f.Type == "error");
                throw new InvalidOperationException(
                    $"Failed to describe providers (exit={exitCode}): {err?.Message ?? "no describe frame"}");
            }
            return BridgeFrameMapper.ParseProviderSchema(desc);
        }
        finally
        {
            TryDeleteDir(tempWork);
        }
    }

    public Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct)
        => ImportLegacyConfigAsync(tomlPath, includeSecrets: false, ct);

    public async Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, bool includeSecrets, CancellationToken ct)
    {
        string tempWork = CreateTempWorkDir("import");
        try
        {
            var extra = new List<string> { "--toml-path", BridgeProcessLauncher.Quote(tomlPath) };
            if (includeSecrets) extra.Add("--include-secrets");

            (int exitCode, List<BridgeFrame> frames, _) = await RunOneShotAsync("import-config", tempWork, extra, ct).ConfigureAwait(false);
            BridgeFrame? imp = frames.FirstOrDefault(f => f.Type == "importConfig");
            if (exitCode != 0 || imp is null)
            {
                BridgeFrame? err = frames.FirstOrDefault(f => f.Type == "error");
                throw new InvalidOperationException(
                    $"Failed to import legacy config (exit={exitCode}): {err?.Message ?? "no importConfig frame"}");
            }

            return new LegacyConfigImport(
                SourcePath: imp.SourcePath ?? tomlPath,
                LangIn: imp.LangIn,
                LangOut: imp.LangOut,
                Qps: imp.Qps,
                SelectedService: imp.SelectedService,
                NonSecretFields: imp.NonSecretFields ?? new Dictionary<string, JsonElement>(),
                SecretFieldNames: imp.SecretFieldNames ?? new List<string>(),
                ConsentedSecrets: includeSecrets ? imp.ConsentedSecrets : null);
        }
        finally
        {
            TryDeleteDir(tempWork);
        }
    }

    public Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(request.WorkDir);

        var jobRedactor = new LogRedactor(_options.HomeDirectoryOverride);
        if (request.Secrets is not null)
        {
            jobRedactor.RegisterSecrets(request.Secrets.Values);
            _redactor.RegisterSecrets(request.Secrets.Values);
        }

        string jobRoot = Directory.GetParent(request.WorkDir)?.FullName ?? request.WorkDir;
        string stderrLog = Path.Combine(jobRoot, "bridge-stderr.log");

        JobObjectProcess job = _launcher.Launch(Engine, _options, "serve", jobRoot);
        var channel = new JsonLinesChannel(
            job.StdinWriteHandle,
            job.StdoutReadHandle,
            job.StderrReadHandle,
            jobRedactor,
            stderrLog);

        bool hasOfflineZip = HasOfflineAssetsZip(Engine.EngineDir);
        ITranslationSession session = new BridgeSession(job, channel, _options, request, jobRedactor, _classifier, hasOfflineZip);
        return Task.FromResult(session);
    }

    private async Task<(int ExitCode, List<BridgeFrame> Frames, string StderrTail)> RunOneShotAsync(
        string mode,
        string workDir,
        IEnumerable<string>? extraArgs,
        CancellationToken ct)
    {
        bool hasOfflineZip = HasOfflineAssetsZip(Engine.EngineDir);
        TimeSpan timeout = hasOfflineZip ? _options.FirstRunOfflineAssetHelloTimeout : _options.HelloTimeout;

        using JobObjectProcess job = _launcher.Launch(Engine, _options, mode, workDir, extraArgs);
        using var channel = new JsonLinesChannel(job.StdinWriteHandle, job.StdoutReadHandle, job.StderrReadHandle, _redactor);
        var frames = new List<BridgeFrame>();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                string? line = await channel.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    BridgeFrame? frame = JsonSerializer.Deserialize<BridgeFrame>(line, BridgeJson.Options);
                    if (frame is not null) frames.Add(frame);
                }
                catch (JsonException)
                {
                    // Ignore malformed line in one-shot; exit code will reflect failure.
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            job.Stop(1);
            throw new TimeoutException($"Bridge one-shot mode '{mode}' timed out after {timeout.TotalSeconds:F0}s.");
        }

        job.WaitForProcessExit(5000);
        if (job.IsRunning) job.Stop(1);
        await channel.WaitForStderrDrainAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        int exitCode = job.TryGetExitCode(out int c) ? c : -1;
        return (exitCode, frames, channel.GetStderrTail());
    }

    private static bool HasOfflineAssetsZip(string engineDir)
    {
        if (!Directory.Exists(engineDir)) return false;
        try
        {
            return Directory.EnumerateFiles(engineDir, "offline_assets_*.zip").Any();
        }
        catch
        {
            return false;
        }
    }

    private static string CreateTempWorkDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pmt-bridge-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}

public static class BackendFactory
{
    public static ITranslationBackend Create(EngineDescriptor engine, BridgeBackendOptions options, LogRedactor? redactor = null)
        => new PythonBridgeBackend(engine, options, redactor);
}
