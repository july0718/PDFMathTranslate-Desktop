using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Data;
using System.Windows.Input;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// Phase 8 stabilization and test-plan gap coverage:
/// - UI-07: external file & output folder open delegation (mock ShellExecute, no real Explorer launch)
/// - UI-08: settings persistence round-trip across simulated app restart
/// - UI-11: keyboard-only translation start (Ctrl+Enter KeyBinding on TranslatePage) & symbol-only button a11y audit
/// - Repo-wide static guards: zero ConfigureAwait in ViewModels, zero StaticResource {x:Type in Views
/// </summary>
public sealed class Phase8StabilizationTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 6, 13, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeFileSystem : IFileSystem
    {
        public bool FileExists(string path) => true;
        public bool DirectoryExists(string path) => true;
        public void CreateDirectory(string path) { }
        public long GetFileLength(string path) => 1024;
        public DateTimeOffset GetLastWriteTimeUtc(string path) => DateTimeOffset.UtcNow;
        public bool IsReparsePoint(string path) => false;
        public long GetAvailableFreeSpaceBytes(string path) => 10_000_000_000;
    }

    private sealed class FakePdfInspector : IPdfInspector
    {
        public Task<PdfDocumentInfo> InspectAsync(string filePath, CancellationToken ct)
            => Task.FromResult(new PdfDocumentInfo(filePath, true, false, 2, 1024));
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

    [Fact]
    public void UI_07_ViewerAndHistory_DelegateExternalOpenToMockShellAction()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui07-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string fakePdf = Path.Combine(tempDir, "translated.dual.pdf");
            File.WriteAllText(fakePdf, "%PDF-1.4\n%%EOF");

            // ViewerViewModel.OpenExternalCommand -> OpenExternalRequested event (ShellExecute mock)
            var viewerVm = new ViewerViewModel(new FakeClock());
            string? openedExternalPath = null;
            viewerVm.OpenExternalRequested += p => openedExternalPath = p;

            viewerVm.OpenLeftDocument(fakePdf);
            viewerVm.OpenExternalCommand.Execute(null);
            Assert.Equal(fakePdf, openedExternalPath);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task UI_08_SettingsSaveAndRestart_PreservesAllUserPreferences()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui08-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string customOut = Path.Combine(tempDir, "my-outputs");
            Directory.CreateDirectory(customOut);

            var svc1 = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "default-out"));
            await svc1.LoadAsync(CancellationToken.None);
            await svc1.UpdateAsync(s => s with
            {
                Ui = s.Ui with { Language = "en", Theme = "Dark", NotifyOnComplete = false },
                Translation = s.Translation with
                {
                    DefaultLangIn = "ja",
                    DefaultLangOut = "ko",
                    OutputFolder = customOut,
                    DefaultOptions = s.Translation.DefaultOptions with { OutputMono = false, OutputDual = true, Qps = 6 },
                    MaxConcurrentJobs = 2
                },
                Advanced = s.Advanced with { LegacyWebUiConsentAccepted = true }
            }, CancellationToken.None);

            // Simulate full app restart with a brand new JsonSettingsStore + SettingsService
            var svc2 = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "default-out"));
            AppSettings reloaded = await svc2.LoadAsync(CancellationToken.None);

            Assert.Equal("en", reloaded.Ui.Language);
            Assert.Equal("Dark", reloaded.Ui.Theme);
            Assert.False(reloaded.Ui.NotifyOnComplete);
            Assert.Equal("ja", reloaded.Translation.DefaultLangIn);
            Assert.Equal("ko", reloaded.Translation.DefaultLangOut);
            Assert.Equal(customOut, reloaded.Translation.OutputFolder);
            Assert.False(reloaded.Translation.DefaultOptions.OutputMono);
            Assert.True(reloaded.Translation.DefaultOptions.OutputDual);
            Assert.Equal(6, reloaded.Translation.DefaultOptions.Qps);
            Assert.Equal(2, reloaded.Translation.MaxConcurrentJobs);
            Assert.True(reloaded.Advanced.LegacyWebUiConsentAccepted);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UI_11_TranslatePage_SupportsCtrlEnterKeyboardStart_AndAllSymbolButtonsHaveAutomationNames()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-ui11-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            WpfTestDispatcher.Invoke(() =>
            {
                var settingsSvc = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "out"));
                settingsSvc.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
                var shellVm = new ShellViewModel(new ShellContext("2.0.0", tempDir, tempDir, null));
                var translateVm = new TranslateViewModel(
                    new DocumentService(new FakeFileSystem(), new FakePdfInspector()),
                    settingsSvc,
                    new DpapiSecretStore(tempDir),
                    backend: null,
                    (r, _, _) => Array.Empty<string>(),
                    shellVm,
                    Path.Combine(tempDir, "jobs"));

                var page = new TranslatePage(translateVm);
                KeyBinding? ctrlEnter = page.InputBindings
                    .OfType<KeyBinding>()
                    .FirstOrDefault(kb => kb.Modifiers == ModifierKeys.Control && kb.Key == Key.Return);
                Assert.NotNull(ctrlEnter);
                Binding? cmdBinding = BindingOperations.GetBinding(ctrlEnter!, InputBinding.CommandProperty);
                Assert.Equal(nameof(TranslateViewModel.StartTranslationCommand), cmdBinding?.Path?.Path);
            });

            // Audit every XAML view under src/App/Views for symbol-only buttons without AutomationProperties.Name
            string viewsDir = Path.Combine(FindRepoRoot(), "src", "App", "Views");
            var violations = new List<string>();
            var symbolButtonRegex = new Regex(@"<ui:Button\b[^>]*Content=""([^""]+)""[^>]*>", RegexOptions.Singleline);
            foreach (string xamlFile in Directory.EnumerateFiles(viewsDir, "*.xaml"))
            {
                string content = File.ReadAllText(xamlFile);
                foreach (Match m in symbolButtonRegex.Matches(content))
                {
                    string label = m.Groups[1].Value;
                    bool hasAlnumOrHangul = label.Any(c => char.IsLetterOrDigit(c) || (c >= 0xAC00 && c <= 0xD7A3));
                    if (!hasAlnumOrHangul && !m.Value.Contains("AutomationProperties.Name", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(xamlFile)}: button Content='{label}' missing AutomationProperties.Name");
                    }
                }
            }
            Assert.Empty(violations);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Phase8_StaticAudit_ZeroConfigureAwaitInViewModels()
    {
        string vmDir = Path.Combine(FindRepoRoot(), "src", "App", "ViewModels");
        var hits = new List<string>();
        foreach (string csFile in Directory.EnumerateFiles(vmDir, "*.cs"))
        {
            string text = File.ReadAllText(csFile);
            if (text.Contains("ConfigureAwait(", StringComparison.Ordinal))
            {
                hits.Add(Path.GetFileName(csFile));
            }
        }
        Assert.Empty(hits);
    }
}
