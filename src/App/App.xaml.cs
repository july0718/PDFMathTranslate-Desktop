using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.App;

public partial class App : Application
{
    private Bootstrapper? _bootstrapper;
    private ILogger<App>? _logger;
    private LogRedactor _redactor = new();
    private bool _isHeadlessProbe;
    private int _handlingUiException;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            _bootstrapper = Bootstrapper.Create(e.Args);
            _isHeadlessProbe = !string.IsNullOrWhiteSpace(_bootstrapper.ProbeShellOutputPath)
                || !string.IsNullOrWhiteSpace(_bootstrapper.ProbePagesOutputPath)
                || !string.IsNullOrWhiteSpace(_bootstrapper.VerifyUpdateOutputPath);
            _redactor = _bootstrapper.Services.GetRequiredService<LogRedactor>();
            _logger = _bootstrapper.Services.GetRequiredService<ILogger<App>>();

            if (!_bootstrapper.TryAcquireSingleInstance())
            {
                Shutdown(0);
                return;
            }

            await _bootstrapper.StartAsync();

            _logger.LogInformation(
                "PDFMathTranslate.App started (version={Version}, runtime={Runtime}, installRoot={InstallRoot})",
                _bootstrapper.AppVersion,
                RuntimeInformation.FrameworkDescription,
                _bootstrapper.InstallRoot);

            var mainWindow = _bootstrapper.Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;

            string? probeOut = _bootstrapper.ProbeShellOutputPath;
            string? probePagesOut = _bootstrapper.ProbePagesOutputPath;
            string? verifyOut = _bootstrapper.VerifyUpdateOutputPath;
            bool verifyExit = _bootstrapper.VerifyUpdateExit;

            if (!string.IsNullOrWhiteSpace(verifyOut))
            {
                mainWindow.ContentRendered += (_, _) =>
                {
                    try
                    {
                        WriteFileAtomic(verifyOut, $"OK|{_bootstrapper.AppVersion}");
                    }
                    finally
                    {
                        if (verifyExit)
                        {
                            Shutdown(0);
                        }
                        else if (string.IsNullOrWhiteSpace(probeOut) && string.IsNullOrWhiteSpace(probePagesOut))
                        {
                            // Interactive session launched by Updater (--verify-update without --verify-update-exit):
                            // handshake is complete, so switch to normal interactive exception handling.
                            _isHeadlessProbe = false;
                        }
                    }
                };
            }

            if (!string.IsNullOrWhiteSpace(probePagesOut))
            {
                mainWindow.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        var glossaryVm = _bootstrapper.Services.GetRequiredService<PDFMathTranslate.App.ViewModels.GlossaryViewModel>();
                        int initialGlossaryCount = glossaryVm.Glossaries.Count;

                        var sequence = new[]
                        {
                            typeof(ViewerPage),
                            typeof(GlossaryPage),
                            typeof(QueuePage),
                            typeof(HistoryPage),
                            typeof(SettingsPage),
                            typeof(PlaceholderPage),
                            typeof(TranslatePage),
                            typeof(ViewerPage),
                            typeof(GlossaryPage)
                        };

                        var visited = new List<string>();
                        foreach (Type pageType in sequence)
                        {
                            bool ok = mainWindow.NavigateToPage(pageType);
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            mainWindow.UpdateLayout();
                            if (!ok)
                            {
                                throw new InvalidOperationException($"Navigation returned false for {pageType.Name}");
                            }
                            visited.Add(pageType.Name);
                        }

                        var glossaryPage = _bootstrapper.Services.GetRequiredService<GlossaryPage>();
                        string payload = string.Join(Environment.NewLine, new[]
                        {
                            "STATUS=OK",
                            $"APP_VERSION={_bootstrapper.AppVersion}",
                            $"GLOSSARY_COUNT={initialGlossaryCount}",
                            $"FINAL_PAGE={glossaryPage.GetType().Name}",
                            $"VISITED={string.Join(",", visited)}"
                        });
                        WriteFileAtomic(probePagesOut, payload);
                        Shutdown(0);
                    }
                    catch (Exception navEx)
                    {
                        LogUnhandledException("ProbePages", navEx, isTerminating: true);
                        string safe = _redactor.Redact(navEx.Message).Replace("\r", " ").Replace("\n", " ");
                        WriteFileAtomic(probePagesOut, $"STATUS=FAIL|{safe}");
                        Shutdown(1);
                    }
                };
            }

            if (!string.IsNullOrWhiteSpace(probeOut))
            {
                mainWindow.ContentRendered += (_, _) =>
                {
                    try
                    {
                        string payload = string.Join(Environment.NewLine, new[]
                        {
                            "STATUS=OK",
                            $"APP_VERSION={_bootstrapper.AppVersion}",
                            $"FRAMEWORK={RuntimeInformation.FrameworkDescription}",
                            $"CORELIB={typeof(object).Assembly.Location}",
                            $"WPF={typeof(Window).Assembly.Location}",
                            $"INSTALL_ROOT={_bootstrapper.InstallRoot}",
                            $"MUTEX={_bootstrapper.SingleInstanceMutexName}"
                        });
                        WriteFileAtomic(probeOut, payload);
                    }
                    finally
                    {
                        Shutdown(0);
                    }
                };
            }

            mainWindow.Show();

            if (_bootstrapper.IsFirstRun && string.IsNullOrWhiteSpace(probeOut) && string.IsNullOrWhiteSpace(probePagesOut) && !verifyExit)
            {
                var wizard = new FirstRunWizard(
                    _bootstrapper.Services.GetRequiredService<ShellContext>(),
                    _bootstrapper.Services.GetRequiredService<PDFMathTranslate.Core.Services.SettingsService>())
                {
                    Owner = mainWindow
                };
                if (wizard.ShowDialog() == true)
                {
                    _bootstrapper.Services.GetRequiredService<PDFMathTranslate.App.ViewModels.TranslateViewModel>()
                        .SyncOutputFolderFromSettings();
                }
            }
        }
        catch (Exception ex)
        {
            LogUnhandledException("Startup", ex, isTerminating: true);
            string? verifyOut = _bootstrapper?.VerifyUpdateOutputPath;
            if (!string.IsNullOrWhiteSpace(verifyOut))
            {
                try
                {
                    string safeMsg = _redactor.Redact(ex.Message).Replace("\r", " ").Replace("\n", " ");
                    WriteFileAtomic(verifyOut, $"FAIL|{safeMsg}");
                }
                catch { }
            }
            if (!_isHeadlessProbe)
            {
                string safeMsg = _redactor.Redact(ex.Message);
                MessageBox.Show(
                    $"앱을 시작하는 중 오류가 발생했습니다.\n\n{safeMsg}\n\n자세한 내용은 userdata\\logs\\app.log를 확인해 주세요.",
                    "PDFMathTranslate 시작 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogUnhandledException("UI Dispatcher", e.Exception, isTerminating: false);

        if (_isHeadlessProbe)
        {
            return;
        }

        e.Handled = true;

        // Prevent re-entrant MessageBox storms; keep app alive when recoverable.
        if (Interlocked.CompareExchange(ref _handlingUiException, 1, 0) == 0)
        {
            try
            {
                string safeMsg = _redactor.Redact(e.Exception.Message);
                MessageBox.Show(
                    $"예기치 않은 오류가 발생했습니다.\n\n{safeMsg}\n\n앱은 계속 실행되며, 자세한 기록은 userdata\\logs\\app.log에 저장되었습니다.",
                    "PDFMathTranslate 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                Interlocked.Exchange(ref _handlingUiException, 0);
            }
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogUnhandledException("AppDomain", ex, e.IsTerminating);
        }
        else
        {
            string safe = _redactor.Redact(e.ExceptionObject?.ToString() ?? "Unknown exception object");
            _logger?.LogCritical("Unhandled AppDomain exception (terminating={Terminating}): {Message}", e.IsTerminating, safe);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogUnhandledException("UnobservedTask", e.Exception, isTerminating: false);
        e.SetObserved();
    }

    private void LogUnhandledException(string source, Exception ex, bool isTerminating)
    {
        string formatted = FormatRedactedException(ex, _redactor);
        if (_logger is not null)
        {
            if (isTerminating)
            {
                _logger.LogCritical("Unhandled {Source} exception (terminating=true): {Details}", source, formatted);
            }
            else
            {
                _logger.LogError("Unhandled {Source} exception: {Details}", source, formatted);
            }
        }
    }

    public static string FormatRedactedException(Exception ex, LogRedactor redactor)
        => redactor.Redact(ex.ToString());

    private static void WriteFileAtomic(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        if (File.Exists(path))
            File.Replace(tmp, path, null);
        else
            File.Move(tmp, path);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        if (_bootstrapper is not null)
        {
            await _bootstrapper.DisposeAsync();
            _bootstrapper = null;
        }
        base.OnExit(e);
    }
}
