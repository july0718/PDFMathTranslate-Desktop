using System.Diagnostics;
using System.IO;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Infrastructure.Backend;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Lifecycle;

public sealed record BridgeCompatibilityProbeResult(
    bool IsNativeUiCompatible,
    string Summary,
    string? EngineVersion = null,
    string? BabelDocVersion = null);

public sealed record MaintenanceLaunchResult(
    bool Launched,
    string ExecutablePath,
    string Arguments,
    string? ErrorMessage = null);

/// <summary>
/// Testable facade over shared Lifecycle managers (EngineManager, AppUpdateManager,
/// StorageManager, EnvironmentDiagnostics, ActivityGate, and PDFMathTranslate-Updater.exe).
/// </summary>
public interface IDesktopLifecycleFacade : ILifecycleFacade
{
    string UserDataRoot { get; }
    string DesktopAppVersion { get; }
    string DesktopRepo { get; }

    bool EnsureIdle(out string? busyReason);

    // Engine management
    InstalledEngineInfo GetInstalledEngine();
    EngineReleaseInfo GetStableEngine();
    IReadOnlyList<string> GetInstalledVersionTags();
    Task<UpdateCheckResult> CheckEngineUpdatesAsync(bool forceRefresh, CancellationToken ct);
    Task<EngineReleaseInfo> GetEngineReleaseByTagAsync(string tag, CancellationToken ct);
    Task InstallOrUpdateEngineAsync(EngineReleaseInfo release, Action<string>? onStatus, Action<int>? onProgress, CancellationToken ct);
    Task RollbackEngineAsync(Action<string>? onStatus, CancellationToken ct);
    Task<int> CleanupOldEnginesAsync(CancellationToken ct);
    Task<BridgeCompatibilityProbeResult> ProbeBridgeCompatibilityAsync(string? engineDirOverride, CancellationToken ct);

    // App update & rollback
    Task<AppUpdateRelease> CheckAppUpdateAsync(bool forceRefresh, CancellationToken ct);
    Task<StagedAppUpdate> DownloadAndStageAppUpdateAsync(AppUpdateRelease release, Action<string>? onStatus, Action<int>? onProgress, CancellationToken ct);
    string? GetPreviousAppBackupDir(out string previousVersion);
    void LaunchUpdaterForStagedUpdate(StagedAppUpdate staged, int parentPid);
    void LaunchUpdaterForRollback(string backupDir, string backupVersion, int parentPid);
    string GetAppUpdateLogPath();

    // Maintenance & storage
    Task<StorageBreakdown> AnalyzeStorageAsync(CancellationToken ct);
    Task<IReadOnlyList<DiagItem>> RunDiagnosticsAsync(bool checkNetwork, CancellationToken ct);
    string ExportSanitizedDiagnosticsReport(IReadOnlyList<DiagItem> items);
    MaintenanceLaunchResult LaunchMaintenanceTool(string modeFlag);
}

public sealed class LifecycleFacade : IDesktopLifecycleFacade
{
    private readonly IActivityGate _activityGate;
    private readonly LogRedactor _redactor;
    private readonly string _bridgeScriptPath;
    private readonly Func<ProcessStartInfo, bool>? _processStarterOverride;
    private readonly string _apiBaseUrl;
    private readonly bool _allowLocalHttp;

    public string InstallRoot { get; }
    public string UserDataRoot { get; }
    public string AppVersion => DesktopAppVersion;
    public string? ActiveEngineTag => GetInstalledEngine()?.Tag;
    public string DesktopAppVersion { get; }
    public string DesktopRepo { get; }

    public LifecycleFacade(
        string installRoot,
        string userDataRoot,
        string appVersion,
        IActivityGate activityGate,
        LogRedactor redactor,
        string? bridgeScriptPath = null,
        string? apiBaseUrl = null,
        bool allowLocalHttp = false,
        Func<ProcessStartInfo, bool>? processStarterOverride = null)
    {
        InstallRoot = Path.GetFullPath(installRoot).TrimEnd('\\', '/');
        UserDataRoot = Path.GetFullPath(userDataRoot).TrimEnd('\\', '/');
        DesktopAppVersion = UpdateCoordinator.NormalizeVersion(appVersion);
        _activityGate = activityGate ?? throw new ArgumentNullException(nameof(activityGate));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _bridgeScriptPath = bridgeScriptPath ?? Path.Combine(AppContext.BaseDirectory, "backend", "pmt_bridge", "pmt_bridge.py");
        _apiBaseUrl = string.IsNullOrWhiteSpace(apiBaseUrl) ? "https://api.github.com" : apiBaseUrl;
        _allowLocalHttp = allowLocalHttp;
        _processStarterOverride = processStarterOverride;

        var em = CreateEngineManager();
        DesktopRepo = string.IsNullOrWhiteSpace(em.DesktopRepo) ? EngineManager.DefaultDesktopRepo : em.DesktopRepo;
    }

    private EngineManager CreateEngineManager() => new(InstallRoot, _apiBaseUrl);

    private AppUpdateManager CreateAppUpdateManager()
    {
        var em = CreateEngineManager();
        string repo = string.IsNullOrWhiteSpace(em.DesktopRepo) ? EngineManager.DefaultDesktopRepo : em.DesktopRepo;
        return new AppUpdateManager(InstallRoot, DesktopAppVersion, repo, _apiBaseUrl, _allowLocalHttp);
    }

    public bool EnsureIdle(out string? busyReason) => _activityGate.EnsureIdle(out busyReason);

    public InstalledEngineInfo GetInstalledEngine() => CreateEngineManager().GetInstalledEngine();

    public EngineReleaseInfo GetStableEngine() => CreateEngineManager().StableEngine;

    public IReadOnlyList<string> GetInstalledVersionTags() => CreateEngineManager().GetInstalledVersionTags();

    public Task<UpdateCheckResult> CheckEngineUpdatesAsync(bool forceRefresh, CancellationToken ct)
        => Task.Run(() => CreateEngineManager().CheckEngineUpdates(forceRefresh), ct);

    public Task<EngineReleaseInfo> GetEngineReleaseByTagAsync(string tag, CancellationToken ct)
        => Task.Run(() => CreateEngineManager().GetReleaseByTag(tag), ct);

    public Task InstallOrUpdateEngineAsync(EngineReleaseInfo release, Action<string>? onStatus, Action<int>? onProgress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!_activityGate.EnsureIdle(out string? busyReason))
                throw new InvalidOperationException("활성 작업이 진행 중이어서 번역 엔진을 변경할 수 없습니다: " + busyReason);

            var em = CreateEngineManager();
            em.InstallOrUpdateEngine(
                release,
                stopActiveBackend: null,
                startActiveBackend: null,
                status: onStatus,
                progress: onProgress,
                cancel: ct);
        }, ct);
    }

    public Task RollbackEngineAsync(Action<string>? onStatus, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!_activityGate.EnsureIdle(out string? busyReason))
                throw new InvalidOperationException("활성 작업이 진행 중이어서 번역 엔진을 롤백할 수 없습니다: " + busyReason);

            var em = CreateEngineManager();
            em.RollbackToPrevious(
                stopActiveBackend: null,
                startActiveBackend: null,
                status: onStatus);
        }, ct);
    }

    public Task<int> CleanupOldEnginesAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!_activityGate.EnsureIdle(out string? busyReason))
                throw new InvalidOperationException("활성 작업이 진행 중이어서 구 엔진 버전을 정리할 수 없습니다: " + busyReason);

            return CreateEngineManager().CleanupOldVersions();
        }, ct);
    }

    public async Task<BridgeCompatibilityProbeResult> ProbeBridgeCompatibilityAsync(string? engineDirOverride, CancellationToken ct)
    {
        string? engineDir = engineDirOverride;
        string? tag = null;
        if (string.IsNullOrWhiteSpace(engineDir))
        {
            InstalledEngineInfo info = GetInstalledEngine();
            tag = info.Tag;
            if (!string.IsNullOrWhiteSpace(info.ExePath) && File.Exists(info.ExePath))
                engineDir = Path.GetDirectoryName(info.ExePath);
        }

        if (string.IsNullOrWhiteSpace(engineDir) || !Directory.Exists(engineDir))
            return new BridgeCompatibilityProbeResult(false, "엔진 미설치");

        string pyPath = Path.Combine(engineDir, "runtime", "python.exe");
        string exePath = Path.Combine(engineDir, "pdf2zh.exe");
        if (!File.Exists(pyPath))
            return new BridgeCompatibilityProbeResult(false, "자체 UI 비호환 (runtime\\python.exe 없음 — 레거시 WebUI 확인 필요)");
        if (!File.Exists(_bridgeScriptPath))
            return new BridgeCompatibilityProbeResult(false, "브리지 스크립트(pmt_bridge.py)를 찾을 수 없습니다.");

        try
        {
            var descriptor = new EngineDescriptor(tag ?? "installed", engineDir, exePath, pyPath);
            string? bridgeHome = Environment.GetEnvironmentVariable("PMT_BRIDGE_HOME");
            var opts = new BridgeBackendOptions
            {
                BridgeScriptPath = _bridgeScriptPath,
                BridgeVersion = DesktopAppVersion,
                HomeDirectoryOverride = string.IsNullOrWhiteSpace(bridgeHome) ? null : Path.GetFullPath(bridgeHome)
            };
            ITranslationBackend backend = BackendFactory.Create(descriptor, opts, _redactor);
            BackendCapabilities caps = await backend.GetCapabilitiesAsync(refresh: true, ct).ConfigureAwait(false);
            return new BridgeCompatibilityProbeResult(
                true,
                $"자체 UI 호환됨 (엔진 {caps.EngineVersion}, BabelDOC {caps.BabeldocVersion}, 어댑터 {caps.Adapter})",
                caps.EngineVersion,
                caps.BabeldocVersion);
        }
        catch (Exception ex)
        {
            return new BridgeCompatibilityProbeResult(
                false,
                $"자체 UI 비호환 — 레거시 WebUI 사용 권장 ({_redactor.Redact(ex.Message)})");
        }
    }

    public Task<AppUpdateRelease> CheckAppUpdateAsync(bool forceRefresh, CancellationToken ct)
        => Task.Run(() => CreateAppUpdateManager().CheckForUpdates(forceRefresh), ct);

    public Task<StagedAppUpdate> DownloadAndStageAppUpdateAsync(
        AppUpdateRelease release,
        Action<string>? onStatus,
        Action<int>? onProgress,
        CancellationToken ct)
        => Task.Run(() => CreateAppUpdateManager().DownloadAndStageUpdate(release, onStatus, onProgress, ct), ct);

    public string? GetPreviousAppBackupDir(out string previousVersion)
        => CreateAppUpdateManager().GetPreviousBackupDir(out previousVersion);

    public void LaunchUpdaterForStagedUpdate(StagedAppUpdate staged, int parentPid)
        => CreateAppUpdateManager().LaunchUpdaterForStagedUpdate(staged, parentPid, null);

    public void LaunchUpdaterForRollback(string backupDir, string backupVersion, int parentPid)
        => CreateAppUpdateManager().LaunchUpdaterForRollback(backupDir, backupVersion, parentPid);

    public string GetAppUpdateLogPath() => UpdateCoordinator.GetAppUpdateLogPath(InstallRoot);

    public Task<StorageBreakdown> AnalyzeStorageAsync(CancellationToken ct)
        => Task.Run(() => StorageManager.Analyze(InstallRoot), ct);

    public Task<IReadOnlyList<DiagItem>> RunDiagnosticsAsync(bool checkNetwork, CancellationToken ct)
        => Task.Run<IReadOnlyList<DiagItem>>(() => EnvironmentDiagnostics.RunAll(InstallRoot, checkNetwork, null), ct);

    public string ExportSanitizedDiagnosticsReport(IReadOnlyList<DiagItem> items)
        => EnvironmentDiagnostics.ExportSanitizedReport(items is List<DiagItem> list ? list : new List<DiagItem>(items));

    public MaintenanceLaunchResult LaunchMaintenanceTool(string modeFlag)
    {
        string normalizedFlag = modeFlag switch
        {
            "--repair" or "--diagnostics" or "--storage" or "--uninstall" => modeFlag,
            _ => "--maintenance"
        };

        string updaterExe = Path.Combine(InstallRoot, "PDFMathTranslate-Updater.exe");
        string args = $"{normalizedFlag} --install-root \"{InstallRoot}\"";
        if (_processStarterOverride is null && !File.Exists(updaterExe))
        {
            return new MaintenanceLaunchResult(false, updaterExe, args, $"유지보수 실행기를 찾을 수 없습니다: {updaterExe}");
        }

        var psi = new ProcessStartInfo(updaterExe, args)
        {
            UseShellExecute = false,
            WorkingDirectory = Directory.Exists(InstallRoot) ? InstallRoot : AppContext.BaseDirectory
        };

        try
        {
            bool started = _processStarterOverride is not null
                ? _processStarterOverride(psi)
                : Process.Start(psi) is not null;
            return started
                ? new MaintenanceLaunchResult(true, updaterExe, args)
                : new MaintenanceLaunchResult(false, updaterExe, args, "유지보수 관리자 프로세스를 시작하지 못했습니다.");
        }
        catch (Exception ex)
        {
            return new MaintenanceLaunchResult(false, updaterExe, args, ex.Message);
        }
    }
}
