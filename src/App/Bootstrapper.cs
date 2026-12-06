using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.App.Controls;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure;
using PDFMathTranslate.Infrastructure.Backend;
using PDFMathTranslate.Infrastructure.Files;
using PDFMathTranslate.Infrastructure.Lifecycle;
using PDFMathTranslate.Infrastructure.Logging;
using PDFMathTranslate.Infrastructure.Persistence;
using PDFMathTranslate.Infrastructure.Viewer;
using Wpf.Ui.Abstractions;

namespace PDFMathTranslate.App;

/// <summary>
/// Application composition root: DI host, file logging, userdata/engine resolution,
/// and install-path-hashed single-instance mutex.
/// </summary>
public sealed class Bootstrapper : IAsyncDisposable
{
    private readonly IHost _host;
    private Mutex? _singleInstanceMutex;

    public IServiceProvider Services => _host.Services;
    public string InstallRoot { get; }
    public string UserDataRoot { get; }
    public string AppVersion { get; }
    public string SingleInstanceMutexName { get; }
    public string? ProbeShellOutputPath { get; }
    public string? ProbePagesOutputPath { get; }
    public string? StartPageName { get; }
    public string? VerifyUpdateOutputPath { get; }
    public bool VerifyUpdateExit { get; }
    public bool IsFirstRun { get; }

    private Bootstrapper(
        IHost host,
        string installRoot,
        string userDataRoot,
        string appVersion,
        string singleInstanceMutexName,
        string? probeShellOutputPath,
        string? probePagesOutputPath,
        string? startPageName,
        string? verifyUpdateOutputPath,
        bool verifyUpdateExit,
        bool isFirstRun)
    {
        _host = host;
        InstallRoot = installRoot;
        UserDataRoot = userDataRoot;
        AppVersion = appVersion;
        SingleInstanceMutexName = singleInstanceMutexName;
        ProbeShellOutputPath = probeShellOutputPath;
        ProbePagesOutputPath = probePagesOutputPath;
        StartPageName = startPageName;
        VerifyUpdateOutputPath = verifyUpdateOutputPath;
        VerifyUpdateExit = verifyUpdateExit;
        IsFirstRun = isFirstRun;
    }

    public static Bootstrapper Create(string[] args)
    {
        string installRoot = ResolveInstallRoot(args);
        (string userDataRoot, bool isCustomUserDataRoot) = ResolveUserDataRoot(args, installRoot);
        string? probeOut = GetArgValue(args, "--probe-shell");
        string? probePagesOut = GetArgValue(args, "--probe-pages");
        string? startPage = GetArgValue(args, "--start-page");
        string? verifyOut = GetArgValue(args, "--verify-update");
        bool verifyExit = args.Any(a => string.Equals(a, "--verify-update-exit", StringComparison.OrdinalIgnoreCase));
        string appVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "0.0.0";
        int plusIdx = appVersion.IndexOf('+');
        if (plusIdx > 0) appVersion = appVersion[..plusIdx];

        string mutexName = ComputeSingleInstanceMutexName(installRoot);
        string logDir = Path.Combine(userDataRoot, "logs");
        string jobsWorkRoot = Path.Combine(userDataRoot, "jobs");
        bool isFirstRun = !File.Exists(Path.Combine(userDataRoot, "settings.json"));

        EngineDescriptor? engine = ResolveIsolatedEngine(installRoot);
        string bridgeScriptPath = Path.Combine(AppContext.BaseDirectory, "backend", "pmt_bridge", "pmt_bridge.py");

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var redactor = new LogRedactor();
        builder.Logging.AddProvider(new AppFileLoggerProvider(logDir, redactor));

        builder.Services.AddSingleton(redactor);
        builder.Services.AddSingleton<IClock, SystemClock>();
        builder.Services.AddSingleton<IFileSystem, FileSystemService>();
        builder.Services.AddSingleton<IPdfInspector, PdfInspector>();
        builder.Services.AddSingleton<DocumentService>();
        builder.Services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(userDataRoot));
        builder.Services.AddSingleton<ISecretStore>(_ => new DpapiSecretStore(userDataRoot));
        builder.Services.AddSingleton<IJobStore>(_ => new SqliteJobStore(userDataRoot, redactor));
        builder.Services.AddSingleton<IJobEventLog, RedactedJobEventLog>();
        builder.Services.AddSingleton(_ => new ActivityRegistry(installRoot, userDataRoot));
        builder.Services.AddSingleton<AppActivityTracker>();
        builder.Services.AddSingleton<IActivityGate>(_ => new ActivityGate(installRoot, userDataRoot));
        builder.Services.AddSingleton<IDesktopLifecycleFacade>(sp => new LifecycleFacade(
            installRoot,
            userDataRoot,
            appVersion,
            sp.GetRequiredService<IActivityGate>(),
            sp.GetRequiredService<LogRedactor>(),
            bridgeScriptPath));
        builder.Services.AddSingleton<ILifecycleFacade>(sp => sp.GetRequiredService<IDesktopLifecycleFacade>());
        builder.Services.AddSingleton<ILegacyWebUiHost>(sp =>
        {
            var tracker = sp.GetRequiredService<AppActivityTracker>();
            var shellVm = sp.GetRequiredService<ShellViewModel>();
            tracker.LegacyWebUiActiveChanged += active =>
            {
                var disp = System.Windows.Application.Current?.Dispatcher;
                if (disp is not null && !disp.CheckAccess())
                    disp.BeginInvoke(() => shellVm.SetLegacyWebUiActive(active));
                else
                    shellVm.SetLegacyWebUiActive(active);
            };
            return new LegacyWebUiHost(tracker);
        });
        builder.Services.AddSingleton(sp => new SettingsService(sp.GetRequiredService<ISettingsStore>()));
        builder.Services.AddSingleton<OutputMover>();
        builder.Services.AddSingleton(new ShellContext(appVersion, installRoot, userDataRoot, engine, isCustomUserDataRoot));
        builder.Services.AddSingleton<ShellViewModel>();

        ITranslationBackend? backend = null;
        if (engine is not null && File.Exists(bridgeScriptPath))
        {
            string? bridgeHome = Environment.GetEnvironmentVariable("PMT_BRIDGE_HOME");
            var bridgeOpts = new BridgeBackendOptions
            {
                BridgeScriptPath = bridgeScriptPath,
                BridgeVersion = appVersion,
                HomeDirectoryOverride = string.IsNullOrWhiteSpace(bridgeHome) ? null : Path.GetFullPath(bridgeHome)
            };
            backend = BackendFactory.Create(engine, bridgeOpts, redactor);
        }

        builder.Services.AddSingleton(sp =>
        {
            var mover = sp.GetRequiredService<OutputMover>();
            var activityTracker = sp.GetRequiredService<AppActivityTracker>();
            var shellVm = sp.GetRequiredService<ShellViewModel>();
            return new JobCoordinator(
                sp.GetRequiredService<IJobStore>(),
                sp.GetRequiredService<ISecretStore>(),
                backend,
                sp.GetRequiredService<IClock>(),
                sp.GetRequiredService<IJobEventLog>(),
                (res, outDir, policy) => mover.MoveResults(res, outDir, policy).FinalPaths,
                jobsWorkRoot,
                maxConcurrentJobs: 1,
                activityCallback: activeJobs =>
                {
                    var entries = activeJobs.Select(j => new ActivityRegistry.ActiveJobEntry
                    {
                        Id = j.Id,
                        State = j.State.ToString(),
                        Since = (j.StartedAt ?? j.EnqueuedAt).ToString("O")
                    }).ToList();
                    activityTracker.UpdateActiveJobs(entries);
                    if (activeJobs.Count > 0)
                    {
                        var top = activeJobs[0];
                        shellVm.UpdateActiveJobSummary(
                            $"번역 중: {Path.GetFileName(top.InputPath)} {top.ProgressOverall ?? 0:F0}% ({StageNameLocalizer.Localize(top.ProgressStage)})");
                    }
                    else
                    {
                        shellVm.UpdateActiveJobSummary(string.Empty);
                    }
                },
                providerProfileResolver: id => sp.GetRequiredService<SettingsService>().Current.Providers.FirstOrDefault(p => p.Id == id),
                diagnosticLog: msg => sp.GetRequiredService<ILogger<JobCoordinator>>().LogInformation("{Message}", msg),
                errorRedactor: redactor.Redact);
        });

        builder.Services.AddSingleton(sp =>
        {
            var mover = sp.GetRequiredService<OutputMover>();
            return new JobRecovery(
                sp.GetRequiredService<IJobStore>(),
                sp.GetRequiredService<IPdfInspector>(),
                (res, outDir, policy) => mover.MoveResults(res, outDir, policy).FinalPaths,
                sp.GetRequiredService<IClock>(),
                jobsWorkRoot,
                sp.GetRequiredService<IJobEventLog>());
        });

        builder.Services.AddSingleton<TranslationQueueService>();
        builder.Services.AddSingleton<HistoryService>();
        builder.Services.AddSingleton<IUiRefreshTimer>(_ => new WpfDispatcherRefreshTimer(TimeSpan.FromMilliseconds(250)));

        builder.Services.AddSingleton(sp =>
        {
            var mover = sp.GetRequiredService<OutputMover>();
            return new TranslateViewModel(
                sp.GetRequiredService<DocumentService>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<ISecretStore>(),
                backend,
                (res, outDir, policy) => mover.MoveResults(res, outDir, policy).FinalPaths,
                sp.GetRequiredService<ShellViewModel>(),
                jobsWorkRoot,
                sp.GetRequiredService<TranslationQueueService>(),
                sp.GetRequiredService<IUiRefreshTimer>());
        });

        builder.Services.AddSingleton(sp => new QueueViewModel(
            sp.GetRequiredService<TranslationQueueService>(),
            sp.GetRequiredService<IUiRefreshTimer>(),
            jobsWorkRoot));
        builder.Services.AddSingleton<HistoryViewModel>();
        builder.Services.AddSingleton(sp => new GlossaryService(
            userDataRoot,
            sp.GetRequiredService<SettingsService>(),
            deleteManagedFileAction: path => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin)));
        builder.Services.AddSingleton<GlossaryViewModel>();
        builder.Services.AddSingleton(sp => new ProviderCatalogService(
            userDataRoot,
            backend,
            sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<ISecretStore>(),
            sp.GetRequiredService<LogRedactor>()));
        builder.Services.AddSingleton<LocalizationService>();
        builder.Services.AddSingleton<DocumentTokenRegistry>();
        builder.Services.AddSingleton(_ => new SharedViewerEnvironmentProvider(userDataRoot));
        builder.Services.AddSingleton<ViewerViewModel>();
        builder.Services.AddSingleton(sp => new SettingsViewModel(
            sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<ProviderCatalogService>(),
            backend,
            sp.GetRequiredService<LocalizationService>(),
            sp.GetRequiredService<TranslateViewModel>(),
            sp.GetRequiredService<ShellContext>()));

        builder.Services.AddSingleton<EngineViewModel>();
        builder.Services.AddSingleton(sp => new AppUpdateViewModel(
            sp.GetRequiredService<IDesktopLifecycleFacade>(),
            sp.GetRequiredService<TranslationQueueService>()));
        builder.Services.AddSingleton<MaintenanceViewModel>();
        builder.Services.AddSingleton<LegacyWebUiViewModel>();

        builder.Services.AddSingleton<INavigationViewPageProvider, DiNavigationViewPageProvider>();
        builder.Services.AddSingleton<TranslatePage>();
        builder.Services.AddSingleton<QueuePage>();
        builder.Services.AddSingleton<HistoryPage>();
        builder.Services.AddSingleton<ViewerPage>();
        builder.Services.AddSingleton<GlossaryPage>();
        builder.Services.AddSingleton<SettingsPage>();
        builder.Services.AddSingleton<EnginePage>();
        builder.Services.AddSingleton<AppUpdatePage>();
        builder.Services.AddSingleton<MaintenancePage>();
        builder.Services.AddSingleton<LegacyWebUiPage>();
        builder.Services.AddTransient<PlaceholderPage>();
        builder.Services.AddSingleton<MainWindow>();

        IHost host = builder.Build();
        return new Bootstrapper(host, installRoot, userDataRoot, appVersion, mutexName, probeOut, probePagesOut, startPage, verifyOut, verifyExit, isFirstRun);
    }

    public bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }
        return true;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _host.StartAsync(ct);
        var settingsService = _host.Services.GetRequiredService<SettingsService>();
        await settingsService.LoadAsync(ct);
        _host.Services.GetRequiredService<LocalizationService>().SetLanguage(settingsService.Current.Ui.Language);

        var jobStore = _host.Services.GetRequiredService<IJobStore>();
        await jobStore.InitializeAsync(ct);

        var recovery = _host.Services.GetRequiredService<JobRecovery>();
        JobRecoverySummary summary = await recovery.RunAsync(ct);

        var coordinator = _host.Services.GetRequiredService<JobCoordinator>();
        coordinator.LoadRecoveredJobs(summary.LoadedJobs, pauseQueueIfQueuedPresent: true);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            var tokenReg = _host.Services.GetService<DocumentTokenRegistry>();
            tokenReg?.Dispose();
        }
        catch { }

        try
        {
            var coordinator = _host.Services.GetService<JobCoordinator>();
            if (coordinator is not null) await coordinator.DisposeAsync();
        }
        catch { }

        try
        {
            var legacyHost = _host.Services.GetService<ILegacyWebUiHost>();
            legacyHost?.Dispose();
        }
        catch { }

        try
        {
            var activity = _host.Services.GetService<ActivityRegistry>();
            activity?.Dispose();
        }
        catch { }

        try
        {
            await _host.StopAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown timeout during exit.
        }
        _host.Dispose();
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    public static string ComputeSingleInstanceMutexName(string installRoot)
    {
        string normalized = Path.GetFullPath(installRoot).TrimEnd('\\', '/').ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string shortHash = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return $"Local\\PDFMathTranslateDesktop.App.{shortHash}";
    }

    /// <summary>
    /// Resolves the engine ONLY from:
    /// 1) explicit PMT_ENGINE_ROOT (or override parameter),
    /// 2) Lifecycle EngineManager's active engine record under installRoot,
    /// 3) SemVer-sorted highest installed version under installRoot\runtime\versions\ (via UpdateCoordinator.CompareSemver).
    /// Never falls back to %LOCALAPPDATA%\PDFMathTranslate-Desktop\.
    /// </summary>
    public static EngineDescriptor? ResolveIsolatedEngine(string installRoot, string? envEngineOverride = null)
    {
        string? envEngine = envEngineOverride ?? Environment.GetEnvironmentVariable("PMT_ENGINE_ROOT");
        if (!string.IsNullOrWhiteSpace(envEngine))
        {
            string full = Path.GetFullPath(envEngine);
            string py = Path.Combine(full, "runtime", "python.exe");
            if (File.Exists(py))
            {
                string tag = Directory.GetParent(full)?.Name ?? "custom";
                return new EngineDescriptor(tag, full, Path.Combine(full, "pdf2zh.exe"), py);
            }
            return null;
        }

        // Prefer Lifecycle EngineManager's active engine record (never parses active-engine.json directly)
        try
        {
            var manager = new EngineManager(installRoot);
            InstalledEngineInfo active = manager.GetInstalledEngine();
            if (active is not null && !string.IsNullOrWhiteSpace(active.ExePath) && File.Exists(active.ExePath))
            {
                string? engineDir = Path.GetDirectoryName(active.ExePath);
                if (!string.IsNullOrEmpty(engineDir))
                {
                    string py = Path.Combine(engineDir, "runtime", "python.exe");
                    if (File.Exists(py))
                    {
                        string tag = !string.IsNullOrWhiteSpace(active.Tag) && active.Tag != "미설치"
                            ? active.Tag
                            : (Directory.GetParent(engineDir)?.Name ?? "active");
                        return new EngineDescriptor(tag, engineDir, active.ExePath, py);
                    }
                }
            }
        }
        catch
        {
            // Fall through to SemVer directory scan below.
        }

        string versionsDir = Path.Combine(installRoot, "runtime", "versions");
        if (Directory.Exists(versionsDir))
        {
            var candidates = new List<(string Tag, string EngineDir, string ExePath, string PythonPath)>();
            foreach (string verDir in Directory.EnumerateDirectories(versionsDir))
            {
                string engineDir = Path.Combine(verDir, "pdf2zh");
                string py = Path.Combine(engineDir, "runtime", "python.exe");
                if (File.Exists(py))
                {
                    candidates.Add((Path.GetFileName(verDir), engineDir, Path.Combine(engineDir, "pdf2zh.exe"), py));
                }
            }

            if (candidates.Count > 0)
            {
                candidates.Sort((a, b) => UpdateCoordinator.CompareSemver(b.Tag, a.Tag));
                var best = candidates[0];
                return new EngineDescriptor(best.Tag, best.EngineDir, best.ExePath, best.PythonPath);
            }
        }

        return null;
    }

    private static string ResolveInstallRoot(string[] args)
    {
        string? fromArg = GetArgValue(args, "--install-root");
        if (!string.IsNullOrWhiteSpace(fromArg))
        {
            return Path.GetFullPath(fromArg);
        }

        string baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        DirectoryInfo? dir = new(baseDir);
        if (dir.Parent is { Name: "app" } appParent && appParent.Parent is not null)
        {
            return appParent.Parent.FullName;
        }
        return baseDir;
    }

    public static (string UserDataRoot, bool IsCustomUserDataRoot) ResolveUserDataRoot(
        string[] args,
        string installRoot,
        string? envUserDataOverride = null)
    {
        string? fromArg = GetArgValue(args, "--userdata");
        if (!string.IsNullOrWhiteSpace(fromArg))
        {
            return (Path.GetFullPath(fromArg), true);
        }

        string? fromEnv = envUserDataOverride ?? Environment.GetEnvironmentVariable("PMT_USERDATA_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return (Path.GetFullPath(fromEnv), true);
        }

        return (Path.Combine(installRoot, "userdata"), false);
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}

internal sealed class DiNavigationViewPageProvider : INavigationViewPageProvider
{
    private readonly IServiceProvider _services;
    public DiNavigationViewPageProvider(IServiceProvider services) => _services = services;
    public object? GetPage(Type pageType) => _services.GetService(pageType);
}

public sealed record ShellContext(
    string AppVersion,
    string InstallRoot,
    string UserDataRoot,
    EngineDescriptor? Engine = null,
    bool IsCustomUserDataRoot = false);
