using System.IO;

namespace PDFMathTranslate.Infrastructure.Lifecycle;

/// <summary>
/// Manages on-demand lifecycle of the legacy Gradio WebUI server (Backend.cs / JobObjectProcess)
/// and reports active ownership into AppActivityTracker so updates/uninstalls are blocked while
/// the legacy WebUI session is running (05_UI_UX_DESIGN.md §3.9, 12_SECURITY_AND_RECOVERY.md §1.1).
/// </summary>
public interface ILegacyWebUiHost : IDisposable
{
    bool IsRunning { get; }
    bool OwnsServer { get; }
    int Port { get; }
    string ServerUrl { get; }
    string? LastServerLog { get; }

    Task StartAsync(string engineExePath, string logDir, int port, Action<string>? onStatus, CancellationToken ct);
    void Stop();
}

public sealed class LegacyWebUiHost : ILegacyWebUiHost
{
    private readonly AppActivityTracker _activityTracker;
    private readonly object _gate = new();
    private global::Backend? _backend;
    private bool _running;

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public bool OwnsServer
    {
        get { lock (_gate) return _backend?.OwnsServer ?? false; }
    }

    public int Port
    {
        get { lock (_gate) return _backend?.ServerPort ?? global::Backend.DefaultPort; }
    }

    public string ServerUrl
    {
        get { lock (_gate) return _backend?.ServerUrl ?? global::Backend.Url; }
    }

    public string? LastServerLog
    {
        get { lock (_gate) return _backend?.LastServerLog; }
    }

    public LegacyWebUiHost(AppActivityTracker activityTracker)
    {
        _activityTracker = activityTracker ?? throw new ArgumentNullException(nameof(activityTracker));
    }

    public Task StartAsync(string engineExePath, string logDir, int port, Action<string>? onStatus, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(engineExePath) || !File.Exists(engineExePath))
            throw new FileNotFoundException("레거시 WebUI를 실행할 번역 엔진(pdf2zh.exe)을 찾을 수 없습니다.", engineExePath);

        int safePort = port is >= 1024 and <= 65535 ? port : global::Backend.DefaultPort;
        Directory.CreateDirectory(logDir);

        return Task.Run(() =>
        {
            global::Backend backend;
            lock (_gate)
            {
                if (_backend is not null)
                {
                    if (_backend.ServerPort == safePort && _running)
                    {
                        onStatus?.Invoke("이미 실행 중인 레거시 WebUI 세션에 연결합니다.");
                        return;
                    }
                    try { _backend.StopOwned(); } catch { }
                    try { _backend.Dispose(); } catch { }
                    _backend = null;
                    _running = false;
                }

                backend = new global::Backend(engineExePath, logDir, safePort);
                _backend = backend;
            }

            try
            {
                _activityTracker.SetLegacyWebUiActive(true);
                backend.EnsureReady(onStatus, ct);
                lock (_gate)
                {
                    _running = true;
                }
            }
            catch
            {
                Stop();
                throw;
            }
        }, ct);
    }

    public void Stop()
    {
        global::Backend? toStop;
        lock (_gate)
        {
            toStop = _backend;
            _backend = null;
            _running = false;
        }

        if (toStop is not null)
        {
            try { toStop.StopOwned(); } catch { }
            try { toStop.Dispose(); } catch { }
        }

        _activityTracker.SetLegacyWebUiActive(false);
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Security restriction (12_SECURITY_AND_RECOVERY.md Part 1):
    /// Only allow navigation inside LegacyWebUiWindow to http://localhost:&lt;port&gt;, http://127.0.0.1:&lt;port&gt;,
    /// http://[::1]:&lt;port&gt;, or about:blank.
    /// </summary>
    public static bool IsAllowedLegacyNavigationUri(Uri? uri, int port)
    {
        if (uri is null) return false;
        if (string.Equals(uri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase))
            return true;

        return uri.Scheme == Uri.UriSchemeHttp
            && uri.Port == port
            && (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
                || string.Equals(uri.Host, "[::1]", StringComparison.Ordinal));
    }
}
