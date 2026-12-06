using System.IO;
using System.Windows;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Lifecycle;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// Phase 7b verification suite covering:
/// - UI-09: Engine & App Update menus display state, execute workflows, and block cleanly when busy
/// - UI-10: Maintenance page displays storage/diagnostics and launches PDFMathTranslate-Updater.exe --maintenance/--repair/--diagnostics/--storage
/// - Legacy WebUI consent, port/engine resolution, and server stop flow
/// - Real WPF STA XAML load check across all Phase 7b pages + repository-wide guard against StaticResource {x:Type ...}
/// </summary>
public sealed class Phase7bLifecycleUiTests : IDisposable
{
    private readonly string _tempDir;

    public Phase7bLifecycleUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pmt-p7b-ui-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task UI_09_EngineViewModel_DisplaysState_InstallsRollsBack_AndBlocksWhenBusy()
    {
        string engExe = Path.Combine(_tempDir, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh.exe");
        string prevExe = Path.Combine(_tempDir, "runtime", "versions", "v2.10.1", "pdf2zh", "pdf2zh.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(engExe)!);
        Directory.CreateDirectory(Path.GetDirectoryName(prevExe)!);
        File.WriteAllText(engExe, "fake");
        File.WriteAllText(prevExe, "fake-prev");

        var fake = new FakeLifecycleFacade(_tempDir)
        {
            InstalledEngine = new InstalledEngineInfo
            {
                Tag = "v2.10.2",
                BabelDocVersion = "v0.7.1",
                ExePath = engExe,
                PreviousTag = "v2.10.1",
                PreviousExePath = prevExe,
                Compatibility = CompatibilityStatus.Compatible
            }
        };
        var shellVm = new ShellViewModel(new ShellContext("2.0.0", _tempDir, Path.Combine(_tempDir, "userdata")));
        var vm = new EngineViewModel(fake, shellVm);

        Assert.Equal("v2.10.2", vm.InstalledTag);
        Assert.Equal("v0.7.1", vm.BabelDocVersion);
        Assert.True(vm.HasPreviousVersion);
        Assert.Contains("v2.10.2", shellVm.EngineStatusText, StringComparison.Ordinal);

        // Check updates
        await vm.CheckUpdatesAsync();
        Assert.Single(vm.AvailableReleases);
        Assert.Contains("v2.11.0", vm.LatestSummary, StringComparison.Ordinal);

        // Busy block (UI-09): active translation / legacy session MUST block install, rollback, and cleanup
        fake.IsIdle = false;
        fake.BusyReason = "활성 번역 작업 1건 진행 중";

        await vm.InstallSelectedAsync();
        Assert.True(vm.HasError);
        Assert.Contains("활성 번역 작업 1건 진행 중", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, fake.InstallCalls);

        await vm.RollbackEngineAsync();
        Assert.True(vm.HasError);
        Assert.Contains("활성 번역 작업 1건 진행 중", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, fake.RollbackCalls);

        await vm.CleanupOldVersionsAsync();
        Assert.True(vm.HasError);
        Assert.Equal(0, fake.CleanupCalls);

        // Idle -> install, selftest, rollback, cleanup succeed
        fake.IsIdle = true;
        fake.BusyReason = null;

        await vm.InstallSelectedAsync();
        Assert.False(vm.HasError);
        Assert.Equal(1, fake.InstallCalls);
        Assert.True(vm.IsBridgeCompatible);
        Assert.Contains("자체 UI 호환됨", vm.BridgeCompatibilityText, StringComparison.Ordinal);

        await vm.RollbackEngineAsync();
        Assert.False(vm.HasError);
        Assert.Equal(1, fake.RollbackCalls);

        await vm.CleanupOldVersionsAsync();
        Assert.False(vm.HasError);
        Assert.Equal(1, fake.CleanupCalls);
    }

    [Fact]
    public async Task UI_09_AppUpdateViewModel_ChecksAppliesRollsBack_AndBlocksWhenBusy()
    {
        string backupDir = Path.Combine(_tempDir, "backups", "app", "v1.3.0");
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "PDFMathTranslate-Desktop.exe"), "v130");

        var fake = new FakeLifecycleFacade(_tempDir)
        {
            PreviousBackupDir = backupDir,
            PreviousBackupVersion = "v1.3.0"
        };
        int shutdownCalls = 0;
        var vm = new AppUpdateViewModel(fake, queueService: null, requestAppShutdown: () => shutdownCalls++);

        Assert.Equal("v2.0.0", vm.InstalledVersionText);
        Assert.True(vm.HasPreviousBackup);
        Assert.True(vm.CanRollback);

        await vm.CheckUpdateAsync();
        Assert.False(vm.HasError);
        Assert.True(vm.CanApplyUpdate);
        Assert.Contains("v2.0.1", vm.LatestVersionText, StringComparison.Ordinal);
        Assert.Contains("Release notes", vm.ReleaseNotes, StringComparison.Ordinal);

        // Busy block (UI-09)
        fake.IsIdle = false;
        fake.BusyReason = "레거시 WebUI 세션 활성";

        await vm.DownloadAndApplyUpdateAsync();
        Assert.True(vm.HasError);
        Assert.Contains("레거시 WebUI 세션 활성", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, fake.LaunchStagedUpdaterCalls);
        Assert.Equal(0, shutdownCalls);

        vm.RollbackToPreviousVersion();
        Assert.True(vm.HasError);
        Assert.Contains("레거시 WebUI 세션 활성", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, fake.LaunchRollbackUpdaterCalls);
        Assert.Equal(0, shutdownCalls);

        // Idle -> apply update hands off to Updater and shuts down app
        fake.IsIdle = true;
        fake.BusyReason = null;

        await vm.DownloadAndApplyUpdateAsync();
        Assert.False(vm.HasError);
        Assert.Equal(1, fake.LaunchStagedUpdaterCalls);
        Assert.Equal(1, shutdownCalls);

        // Fresh VM for rollback (MIG-05 UI path)
        int rbShutdown = 0;
        var vmRb = new AppUpdateViewModel(fake, queueService: null, requestAppShutdown: () => rbShutdown++);
        vmRb.RollbackToPreviousVersion();
        Assert.False(vmRb.HasError);
        Assert.Equal(1, fake.LaunchRollbackUpdaterCalls);
        Assert.Equal("v1.3.0", fake.LastRollbackVersion);
        Assert.Equal(1, rbShutdown);
    }

    [Fact]
    public async Task UI_10_MaintenanceViewModel_DisplaysStorageDiagnostics_AndLaunchesUpdaterModes()
    {
        var fake = new FakeLifecycleFacade(_tempDir);
        var vm = new MaintenanceViewModel(fake);

        await vm.RefreshStorageAsync();
        Assert.False(vm.HasError);
        Assert.True(vm.StorageRows.Count >= 8);
        Assert.NotEqual("-", vm.TotalStorageDisplay);

        await vm.RunDiagnosticsAsync();
        Assert.False(vm.HasError);
        Assert.NotEmpty(vm.DiagnosticItems);
        Assert.Contains("정상 1건", vm.DiagnosticsSummary, StringComparison.Ordinal);
        Assert.Contains("<USER>", vm.LastSanitizedReport, StringComparison.Ordinal);

        vm.LaunchMaintenance();
        Assert.True(vm.LastLaunchResult?.Launched);
        vm.LaunchRepair();
        Assert.True(vm.LastLaunchResult?.Launched);
        vm.LaunchDiagnosticsTool();
        Assert.True(vm.LastLaunchResult?.Launched);
        vm.LaunchStorageTool();
        Assert.True(vm.LastLaunchResult?.Launched);
        Assert.Equal(new[] { "--maintenance", "--repair", "--diagnostics", "--storage" }, fake.LaunchedMaintenanceFlags);
    }

    [Fact]
    public async Task LegacyWebUiViewModel_RequiresConsent_PersistsConsent_AndStopsServer()
    {
        string engExe = Path.Combine(_tempDir, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(engExe)!);
        File.WriteAllText(engExe, "fake");

        var settingsService = new SettingsService(new JsonSettingsStore(_tempDir), Path.Combine(_tempDir, "out"));
        await settingsService.LoadAsync(CancellationToken.None);

        var fakeHost = new FakeLegacyWebUiHost();
        var fakeLifecycle = new FakeLifecycleFacade(_tempDir)
        {
            InstalledEngine = new InstalledEngineInfo { Tag = "v2.10.2", ExePath = engExe }
        };
        var ctx = new ShellContext("2.0.0", _tempDir, _tempDir);
        var vm = new LegacyWebUiViewModel(fakeHost, fakeLifecycle, settingsService, ctx);

        // Must block launch before explicit consent
        Assert.False(vm.CanOpenLegacyWebUi);
        Assert.False(vm.TryResolveLaunchParameters(out _, out _, out _, out _, out string? err));
        Assert.NotNull(err);
        Assert.True(vm.HasError);

        // Accept consent -> persisted & launch parameters resolve cleanly
        await vm.SaveConsentAsync(true);
        Assert.True(vm.CanOpenLegacyWebUi);
        Assert.True(settingsService.Current.Advanced.LegacyWebUiConsentAccepted);
        Assert.True(vm.TryResolveLaunchParameters(out string resolvedExe, out _, out int port, out _, out string? err2));
        Assert.Null(err2);
        Assert.Equal(engExe, resolvedExe);
        Assert.Equal(7860, port);

        vm.MarkSessionRunning("http://localhost:7860/");
        Assert.True(vm.IsRunning);
        vm.StopServer();
        Assert.False(vm.IsRunning);
        Assert.Equal(1, fakeHost.StopCalls);
    }

    [Fact]
    public void Phase7bPages_LoadCleanlyInWpfSta_AndAllViewsAvoidStaticResourceTypeKey()
    {
        // 1. Repository-wide XAML guard: NO View XAML may use {StaticResource {x:Type ...}}
        string? repoDir = AppContext.BaseDirectory;
        string? viewsDir = null;
        for (int i = 0; i < 10 && repoDir is not null; i++)
        {
            string candidate = Path.Combine(repoDir, "src", "App", "Views");
            if (Directory.Exists(candidate)) { viewsDir = candidate; break; }
            repoDir = Path.GetDirectoryName(repoDir);
        }
        Assert.NotNull(viewsDir);
        foreach (string xamlFile in Directory.GetFiles(viewsDir!, "*.xaml"))
        {
            string text = File.ReadAllText(xamlFile);
            Assert.DoesNotContain("StaticResource {x:Type", text, StringComparison.Ordinal);
        }

        // 2. Real WPF STA instantiation & layout pass of all Phase 7b pages on shared UI dispatcher
        WpfTestDispatcher.Invoke(() =>
        {
            var fake = new FakeLifecycleFacade(_tempDir);
            var ctx = new ShellContext("2.0.0", _tempDir, _tempDir);
            var shellVm = new ShellViewModel(ctx);
            var settingsService = new SettingsService(new JsonSettingsStore(_tempDir), Path.Combine(_tempDir, "out"));

            var engPage = new EnginePage(new EngineViewModel(fake, shellVm));
            var updPage = new AppUpdatePage(new AppUpdateViewModel(fake, requestAppShutdown: () => { }));
            var maintPage = new MaintenancePage(new MaintenanceViewModel(fake), updPage);
            var legacyPage = new LegacyWebUiPage(
                new LegacyWebUiViewModel(new FakeLegacyWebUiHost(), fake, settingsService, ctx),
                new FakeLegacyWebUiHost(),
                ctx);

            foreach (object page in new object[] { engPage, maintPage, legacyPage })
            {
                var win = new Window { Content = page, Width = 1000, Height = 700, ShowInTaskbar = false };
                win.Show();
                win.UpdateLayout();
                win.Close();
            }
        });
    }

    private sealed class FakeLegacyWebUiHost : ILegacyWebUiHost
    {
        public bool IsRunning { get; set; }
        public bool OwnsServer { get; set; }
        public int Port { get; set; } = 7860;
        public string ServerUrl => $"http://localhost:{Port}/";
        public string? LastServerLog => null;
        public int StopCalls { get; private set; }

        public Task StartAsync(string engineExePath, string logDir, int port, Action<string>? onStatus, CancellationToken ct)
        {
            Port = port;
            IsRunning = true;
            OwnsServer = true;
            return Task.CompletedTask;
        }

        public void Stop()
        {
            StopCalls++;
            IsRunning = false;
            OwnsServer = false;
        }

        public void Dispose() => Stop();
    }

    private sealed class FakeLifecycleFacade : IDesktopLifecycleFacade
    {
        public string InstallRoot { get; }
        public string UserDataRoot { get; }
        public string AppVersion => DesktopAppVersion;
        public string? ActiveEngineTag => InstalledEngine?.Tag;
        public string DesktopAppVersion => "2.0.0";
        public string DesktopRepo => "july0718/PDFMathTranslate-Desktop-MigrationTest";

        public bool IsIdle { get; set; } = true;
        public string? BusyReason { get; set; }
        public InstalledEngineInfo InstalledEngine { get; set; } = new() { Tag = "v2.10.2", BabelDocVersion = "v0.7.1" };
        public string? PreviousBackupDir { get; set; }
        public string PreviousBackupVersion { get; set; } = string.Empty;

        public int InstallCalls { get; private set; }
        public int RollbackCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public int LaunchStagedUpdaterCalls { get; private set; }
        public int LaunchRollbackUpdaterCalls { get; private set; }
        public string? LastRollbackVersion { get; private set; }
        public List<string> LaunchedMaintenanceFlags { get; } = new();

        public FakeLifecycleFacade(string root)
        {
            InstallRoot = root;
            UserDataRoot = Path.Combine(root, "userdata");
        }

        public bool EnsureIdle(out string? busyReason)
        {
            busyReason = IsIdle ? null : (BusyReason ?? "busy");
            return IsIdle;
        }

        public InstalledEngineInfo GetInstalledEngine() => InstalledEngine;

        public EngineReleaseInfo GetStableEngine() => new()
        {
            Tag = "v2.10.2",
            BabelDocVersion = "v0.7.1",
            Compatibility = CompatibilityStatus.Compatible
        };

        public IReadOnlyList<string> GetInstalledVersionTags() => new[] { "v2.10.2" };

        public Task<UpdateCheckResult> CheckEngineUpdatesAsync(bool forceRefresh, CancellationToken ct)
        {
            var latest = new EngineReleaseInfo
            {
                Tag = "v2.11.0",
                BabelDocVersion = "v0.8.0",
                SizeBytes = 600_000_000,
                Compatibility = CompatibilityStatus.Unverified
            };
            return Task.FromResult(new UpdateCheckResult
            {
                Stable = GetStableEngine(),
                Latest = latest,
                AvailableReleases = new List<EngineReleaseInfo> { latest },
                HasNewerVersion = true
            });
        }

        public Task<EngineReleaseInfo> GetEngineReleaseByTagAsync(string tag, CancellationToken ct)
            => Task.FromResult(new EngineReleaseInfo { Tag = tag, BabelDocVersion = "v0.7.1" });

        public Task InstallOrUpdateEngineAsync(EngineReleaseInfo release, Action<string>? onStatus, Action<int>? onProgress, CancellationToken ct)
        {
            InstallCalls++;
            onStatus?.Invoke("설치 중");
            onProgress?.Invoke(100);
            return Task.CompletedTask;
        }

        public Task RollbackEngineAsync(Action<string>? onStatus, CancellationToken ct)
        {
            RollbackCalls++;
            onStatus?.Invoke("롤백 완료");
            return Task.CompletedTask;
        }

        public Task<int> CleanupOldEnginesAsync(CancellationToken ct)
        {
            CleanupCalls++;
            return Task.FromResult(1);
        }

        public Task<BridgeCompatibilityProbeResult> ProbeBridgeCompatibilityAsync(string? engineDirOverride, CancellationToken ct)
            => Task.FromResult(new BridgeCompatibilityProbeResult(true, "자체 UI 호환됨 (엔진 2.10.2, BabelDOC 0.7.1)", "2.10.2", "0.7.1"));

        public Task<AppUpdateRelease> CheckAppUpdateAsync(bool forceRefresh, CancellationToken ct)
            => Task.FromResult(new AppUpdateRelease
            {
                InstalledVersion = "v2.0.0",
                LatestVersion = "v2.0.1",
                PublishedAt = "2026-12-06T10:00:00Z",
                SizeBytes = 9_400_000,
                Sha256 = new string('a', 64),
                ReleaseNotes = "Release notes v2.0.1",
                HasUpdate = true
            });

        public Task<StagedAppUpdate> DownloadAndStageAppUpdateAsync(AppUpdateRelease release, Action<string>? onStatus, Action<int>? onProgress, CancellationToken ct)
        {
            onStatus?.Invoke("스테이징 완료");
            onProgress?.Invoke(100);
            return Task.FromResult(new StagedAppUpdate
            {
                TargetVersion = release.LatestVersion,
                StagingDir = Path.Combine(InstallRoot, "updates", "app", "staging", "v2.0.1"),
                VerifiedSha256 = release.Sha256
            });
        }

        public string? GetPreviousAppBackupDir(out string previousVersion)
        {
            previousVersion = PreviousBackupVersion;
            return PreviousBackupDir;
        }

        public void LaunchUpdaterForStagedUpdate(StagedAppUpdate staged, int parentPid)
            => LaunchStagedUpdaterCalls++;

        public void LaunchUpdaterForRollback(string backupDir, string backupVersion, int parentPid)
        {
            LaunchRollbackUpdaterCalls++;
            LastRollbackVersion = backupVersion;
        }

        public string GetAppUpdateLogPath() => Path.Combine(InstallRoot, "logs", "app-updates.log");

        public Task<StorageBreakdown> AnalyzeStorageAsync(CancellationToken ct)
            => Task.FromResult(new StorageBreakdown
            {
                CurrentAppBytes = 24_000_000,
                AppRuntimeBytes = 120_000_000,
                ActiveEngineBytes = 900_000_000,
                UserDataBytes = 4_000_000
            });

        public Task<IReadOnlyList<DiagItem>> RunDiagnosticsAsync(bool checkNetwork, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<DiagItem>>(new[]
            {
                new DiagItem { Name = "앱 설치", Severity = DiagSeverity.Ok, Detail = "정상" }
            });

        public string ExportSanitizedDiagnosticsReport(IReadOnlyList<DiagItem> items)
            => "PDFMathTranslate Diagnostics (<USER>\\AppData\\Local\\PDFMathTranslate-Desktop)";

        public MaintenanceLaunchResult LaunchMaintenanceTool(string modeFlag)
        {
            LaunchedMaintenanceFlags.Add(modeFlag);
            return new MaintenanceLaunchResult(true, Path.Combine(InstallRoot, "PDFMathTranslate-Updater.exe"), $"{modeFlag} --install-root \"{InstallRoot}\"");
        }
    }
}
