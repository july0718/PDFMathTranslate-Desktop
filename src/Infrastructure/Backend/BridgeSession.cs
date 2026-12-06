using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Validation;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Backend;

/// <summary>
/// Per-job Python bridge session implementing protocol v1 lifecycle, timeouts (08 B.5),
/// F-02 immediate Job termination on pre-start protocol errors, and cooperative cancellation.
/// </summary>
public sealed class BridgeSession : ITranslationSession
{
    private readonly JobObjectProcess _job;
    private readonly JsonLinesChannel _channel;
    private readonly BridgeBackendOptions _options;
    private readonly TranslationRequest _request;
    private readonly LogRedactor _redactor;
    private readonly EngineErrorClassifier _classifier;
    private readonly Channel<BackendEvent> _events;
    private readonly TaskCompletionSource<int> _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _sessionCts = new();
    private readonly Task _pumpTask;
    private int _killedByHost;
    private int _disposed;

    public string JobId => _request.JobId;
    public int ProcessId => _job.ProcessId;

    internal BridgeSession(
        JobObjectProcess job,
        JsonLinesChannel channel,
        BridgeBackendOptions options,
        TranslationRequest request,
        LogRedactor redactor,
        EngineErrorClassifier classifier,
        bool hasOfflineAssetsZip)
    {
        _job = job;
        _channel = channel;
        _options = options;
        _request = request;
        _redactor = redactor;
        _classifier = classifier;

        _events = Channel.CreateBounded<BackendEvent>(new BoundedChannelOptions(1024)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        _pumpTask = Task.Run(() => RunProtocolLoopAsync(hasOfflineAssetsZip));
    }

    public async IAsyncEnumerable<BackendEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (BackendEvent ev in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return ev;
        }
    }

    public async Task RequestCancelAsync(TimeSpan grace, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            await _channel.WriteJsonAsync(new { v = 1, type = "cancel" }, ct).ConfigureAwait(false);
        }
        catch
        {
            // Pipe may already be closed.
        }

        TimeSpan effectiveGrace = grace > TimeSpan.Zero ? grace : _options.CancelGraceTimeout;
        Task exitTask = _exitTcs.Task;
        Task completed = await Task.WhenAny(exitTask, Task.Delay(effectiveGrace, ct)).ConfigureAwait(false);
        if (completed != exitTask)
        {
            ForceTerminateJob();
        }
    }

    public Task<int> WaitForExitAsync(CancellationToken ct)
        => _exitTcs.Task.WaitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _sessionCts.Cancel();
        if (_job.IsRunning)
        {
            ForceTerminateJob();
        }
        try { await _pumpTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        await _channel.WaitForStderrDrainAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        _channel.Dispose();
        _job.Dispose();
        _sessionCts.Dispose();
    }

    private void ForceTerminateJob()
    {
        Interlocked.Exchange(ref _killedByHost, 1);
        try { _job.Stop(1); } catch { }
    }

    private void EmitEvent(BackendEvent ev)
    {
        if (ev is ProgressEvent && _events.Reader.Count >= 900)
        {
            // Drop oldest progress event if consumer is lagging (04_ARCHITECTURE.md §9)
            _events.Reader.TryRead(out _);
        }
        _events.Writer.TryWrite(ev);
    }

    private async Task RunProtocolLoopAsync(bool hasOfflineAssetsZip)
    {
        bool helloReceived = false;
        bool startSent = false;
        bool accepted = false;
        bool terminalEventSent = false;
        int stageCount = 0;
        var stageIndexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        TimeSpan helloTimeout = hasOfflineAssetsZip
            ? _options.FirstRunOfflineAssetHelloTimeout
            : _options.HelloTimeout;

        try
        {
            while (!_sessionCts.IsCancellationRequested)
            {
                TimeSpan timeout = !helloReceived
                    ? helloTimeout
                    : (startSent && !accepted ? _options.StartToAcceptedTimeout : _options.EventStallTimeout);

                string? line;
                try
                {
                    line = await _channel.ReadLineAsync(_sessionCts.Token).WaitAsync(timeout, _sessionCts.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    ErrorCode timeoutCode = !helloReceived
                        ? ErrorCode.BridgeStartTimeout
                        : (startSent && !accepted ? ErrorCode.BridgeProtocolError : ErrorCode.EngineStalled);
                    EmitEvent(new ErrorEvent(_classifier.Classify(
                        null,
                        $"Bridge timed out waiting for {(helloReceived ? (accepted ? "engine event" : "accepted") : "hello")}.",
                        _channel.GetStderrTail(),
                        timeoutCode.ToString())));
                    terminalEventSent = true;
                    ForceTerminateJob();
                    break;
                }

                if (line is null)
                {
                    break;
                }
                if (string.IsNullOrWhiteSpace(line)) continue;

                BridgeFrame? frame;
                try
                {
                    frame = JsonSerializer.Deserialize<BridgeFrame>(line, BridgeJson.Options);
                }
                catch (JsonException)
                {
                    string safeSnippet = _redactor.Redact(line.Length > 512 ? line[..512] : line);
                    EmitEvent(new ErrorEvent(_classifier.Classify(
                        "ProtocolError",
                        "Malformed JSON frame from bridge.",
                        safeSnippet,
                        ErrorCode.BridgeProtocolError.ToString())));
                    terminalEventSent = true;
                    ForceTerminateJob();
                    break;
                }

                if (frame is null) continue;

                switch (frame.Type)
                {
                    case "hello":
                        helloReceived = true;
                        break;

                    case "ready":
                        await SendStartMessageAsync(_sessionCts.Token).ConfigureAwait(false);
                        startSent = true;
                        break;

                    case "accepted":
                        accepted = true;
                        break;

                    case "stages":
                        stageIndexMap.Clear();
                        if (frame.Stages is not null)
                        {
                            stageCount = frame.Stages.Count;
                            for (int i = 0; i < frame.Stages.Count; i++)
                            {
                                string? name = frame.Stages[i].Name;
                                if (!string.IsNullOrWhiteSpace(name))
                                    stageIndexMap[name] = i + 1;
                            }
                        }
                        break;

                    case "progress":
                    {
                        string stageName = frame.Stage ?? string.Empty;
                        int? sIdx = stageIndexMap.TryGetValue(stageName, out int idx) ? idx : null;
                        EmitEvent(new ProgressEvent(new TranslationProgress(
                            Stage: stageName,
                            StageIndex: sIdx,
                            StageCount: stageCount > 0 ? stageCount : null,
                            StageCurrent: frame.StageCurrent ?? 0,
                            StageTotal: frame.StageTotal ?? 0,
                            Overall: frame.Overall ?? 0.0,
                            PartIndex: frame.PartIndex ?? 1,
                            TotalParts: frame.TotalParts ?? 1,
                            Timestamp: DateTimeOffset.UtcNow)));
                        break;
                    }

                    case "log":
                    {
                        BackendLogLevel lvl = frame.Level?.ToLowerInvariant() switch
                        {
                            "debug" => BackendLogLevel.Debug,
                            "warning" or "warn" => BackendLogLevel.Warning,
                            "error" => BackendLogLevel.Error,
                            _ => BackendLogLevel.Information
                        };
                        EmitEvent(new LogEvent(lvl, _redactor.Redact(frame.Message ?? string.Empty)));
                        break;
                    }

                    case "result":
                        EmitEvent(new ResultEvent(new TranslationResult(
                            MonoPath: frame.Mono,
                            DualPath: frame.Dual,
                            NoWatermarkMonoPath: frame.MonoNoWatermark,
                            NoWatermarkDualPath: frame.DualNoWatermark,
                            AutoGlossaryPath: frame.AutoGlossary,
                            TotalSeconds: frame.TotalSeconds ?? 0.0,
                            PeakMemoryBytes: frame.PeakMemory.HasValue ? (long)Math.Round(frame.PeakMemory.Value) : null,
                            TokenUsage: BridgeFrameMapper.ParseTokenUsage(frame.TokenUsage))));
                        terminalEventSent = true;
                        break;

                    case "cancelled":
                        EmitEvent(new CancelledEvent());
                        terminalEventSent = true;
                        break;

                    case "error":
                    {
                        var err = _classifier.Classify(
                            frame.EngineErrorType,
                            _redactor.Redact(frame.Message ?? "Bridge error"),
                            _redactor.Redact(frame.Detail ?? string.Empty),
                            frame.Code);
                        EmitEvent(new ErrorEvent(err));
                        terminalEventSent = true;
                        // F-02: If a protocol error occurs before start is accepted, terminate Job immediately.
                        if (!accepted && err.Code == ErrorCode.BridgeProtocolError)
                        {
                            ForceTerminateJob();
                            goto ExitLoop;
                        }
                        break;
                    }

                    case "bye":
                        goto ExitLoop;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Session disposed.
        }
        catch (Exception ex)
        {
            EmitEvent(new ErrorEvent(_classifier.Classify(
                ex.GetType().Name,
                _redactor.Redact(ex.Message),
                _channel.GetStderrTail(),
                ErrorCode.BridgeCrashed.ToString())));
            terminalEventSent = true;
            ForceTerminateJob();
        }

    ExitLoop:
        _job.WaitForProcessExit(5000);
        if (_job.IsRunning)
        {
            ForceTerminateJob();
            _job.WaitForProcessExit(2000);
        }

        int exitCode = _job.TryGetExitCode(out int code) ? code : -1;
        bool killed = Volatile.Read(ref _killedByHost) != 0;

        if (!terminalEventSent && exitCode != 0 && !killed)
        {
            ErrorCode mapped = exitCode switch
            {
                2 => ErrorCode.BridgeProtocolError,
                3 => ErrorCode.EngineIncompatible,
                _ => ErrorCode.BridgeCrashed
            };
            EmitEvent(new ErrorEvent(_classifier.Classify(
                null,
                $"Bridge process exited unexpectedly (exitCode={exitCode}).",
                _channel.GetStderrTail(),
                mapped.ToString())));
        }

        EmitEvent(new ExitedEvent(exitCode, killed));
        _events.Writer.TryComplete();
        _exitTcs.TrySetResult(exitCode);
    }

    private Task SendStartMessageAsync(CancellationToken ct)
    {
        var redactList = _request.Secrets is not null
            ? _request.Secrets.Values.Where(v => !string.IsNullOrEmpty(v)).ToList()
            : new List<string>();

        var payload = new
        {
            v = 1,
            type = "start",
            jobId = _request.JobId,
            input = _request.InputPath,
            outputDir = _request.WorkDir,
            options = _request.Options,
            provider = new
            {
                engineType = _request.Provider.EngineType,
                fields = _request.Provider.Fields
            },
            termProvider = _request.TermProvider is null
                ? null
                : new
                {
                    engineType = _request.TermProvider.EngineType,
                    fields = _request.TermProvider.Fields,
                    qpsOverride = _request.TermProvider.QpsOverride,
                    poolMaxWorkersOverride = _request.TermProvider.PoolMaxWorkersOverride
                },
            secrets = _request.Secrets ?? new Dictionary<string, string>(),
            redact = redactList
        };
        return _channel.WriteJsonAsync(payload, ct);
    }
}
