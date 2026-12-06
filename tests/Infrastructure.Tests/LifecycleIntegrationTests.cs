using System.Diagnostics;
using System.IO;
using System.Text;
using PDFMathTranslate.Infrastructure.Lifecycle;
using PDFMathTranslate.Infrastructure.Logging;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

public sealed class LifecycleIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public LifecycleIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pmt-p7b-infra-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void UpdateHandshakeWriter_WritesAtomicOkAndSingleLineFail()
    {
        string path = Path.Combine(_tempDir, "sub", "handshake.txt");

        UpdateHandshakeWriter.WriteSuccess(path, "v2.0.0");
        Assert.Equal("OK|2.0.0", File.ReadAllText(path, Encoding.UTF8));

        UpdateHandshakeWriter.WriteFailure(path, "Line1\r\nLine2");
        Assert.Equal("FAIL|Line1  Line2", File.ReadAllText(path, Encoding.UTF8));
    }

    [Fact]
    public void AppActivityTracker_PreservesLegacySessionAcrossJobUpdates()
    {
        string userData = Path.Combine(_tempDir, "userdata");
        Directory.CreateDirectory(userData);
        using var registry = new ActivityRegistry(_tempDir, userData);
        var tracker = new AppActivityTracker(registry);
        var gate = new ActivityGate(_tempDir, userData);

        Assert.True(gate.EnsureIdle(out _));

        // 1. Legacy WebUI starts -> gate MUST be busy
        tracker.SetLegacyWebUiActive(true);
        Assert.False(gate.EnsureIdle(out string? reason1));
        Assert.NotNull(reason1);

        // 2. Translation job starts and finishes -> Legacy WebUI is STILL active so gate MUST stay busy!
        tracker.UpdateActiveJobs(new List<ActivityRegistry.ActiveJobEntry>
        {
            new() { Id = "job-1", State = "Translating", Since = DateTime.UtcNow.ToString("O") }
        });
        Assert.False(gate.EnsureIdle(out _));

        tracker.UpdateActiveJobs(new List<ActivityRegistry.ActiveJobEntry>());
        Assert.False(gate.EnsureIdle(out _));
        Assert.True(tracker.IsLegacyWebUiActive);

        // 3. Legacy WebUI stops -> gate becomes idle
        tracker.SetLegacyWebUiActive(false);
        Assert.True(gate.EnsureIdle(out _));
    }

    [Fact]
    public void LegacyWebUiHost_NavigationPolicy_AllowsOnlyConfiguredLocalhostPort()
    {
        Assert.True(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("http://localhost:7860/"), 7860));
        Assert.True(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("http://127.0.0.1:7860/gradio_api/file=x.pdf"), 7860));
        Assert.True(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("http://[::1]:7860/"), 7860));
        Assert.True(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("about:blank"), 7860));

        // Different port, HTTPS, external domain, file URI must be blocked
        Assert.False(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("http://localhost:8080/"), 7860));
        Assert.False(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("https://localhost:7860/"), 7860));
        Assert.False(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("https://github.com/"), 7860));
        Assert.False(LegacyWebUiHost.IsAllowedLegacyNavigationUri(new Uri("file:///C:/Windows/win.ini"), 7860));
    }

    [Fact]
    public async Task LifecycleFacade_StorageDiagnostics_AndMaintenanceLaunchArgs()
    {
        string userData = Path.Combine(_tempDir, "userdata");
        Directory.CreateDirectory(userData);
        File.WriteAllText(Path.Combine(_tempDir, "PDFMathTranslate-Desktop.exe"), "stub");
        File.WriteAllText(Path.Combine(_tempDir, "PDFMathTranslate-Updater.exe"), "updater");

        var captured = new List<ProcessStartInfo>();
        var facade = new LifecycleFacade(
            _tempDir,
            userData,
            "2.0.0",
            new ActivityGate(_tempDir, userData),
            new LogRedactor(),
            processStarterOverride: psi => { captured.Add(psi); return true; });

        StorageBreakdown sb = await facade.AnalyzeStorageAsync(CancellationToken.None);
        Assert.True(sb.TotalBytes >= 0);

        IReadOnlyList<DiagItem> diags = await facade.RunDiagnosticsAsync(checkNetwork: false, CancellationToken.None);
        Assert.NotEmpty(diags);
        string sanitized = facade.ExportSanitizedDiagnosticsReport(diags);
        Assert.NotEmpty(sanitized);

        MaintenanceLaunchResult launch = facade.LaunchMaintenanceTool("--maintenance");
        Assert.True(launch.Launched);
        Assert.Single(captured);
        Assert.EndsWith("PDFMathTranslate-Updater.exe", captured[0].FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--maintenance", captured[0].Arguments, StringComparison.Ordinal);
        Assert.Contains(_tempDir, captured[0].Arguments, StringComparison.OrdinalIgnoreCase);
    }
}
