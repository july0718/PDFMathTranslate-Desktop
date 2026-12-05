using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.App.Views;

namespace PDFMathTranslate.App;

public partial class App : Application
{
    private Bootstrapper? _bootstrapper;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _bootstrapper = Bootstrapper.Create(e.Args);
        if (!_bootstrapper.TryAcquireSingleInstance())
        {
            Shutdown(0);
            return;
        }

        await _bootstrapper.StartAsync();

        var logger = _bootstrapper.Services.GetRequiredService<ILogger<App>>();
        logger.LogInformation(
            "PDFMathTranslate.App started (version={Version}, runtime={Runtime}, installRoot={InstallRoot})",
            _bootstrapper.AppVersion,
            RuntimeInformation.FrameworkDescription,
            _bootstrapper.InstallRoot);

        var mainWindow = _bootstrapper.Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;

        string? probeOut = _bootstrapper.ProbeShellOutputPath;
        if (!string.IsNullOrWhiteSpace(probeOut))
        {
            mainWindow.ContentRendered += (_, _) =>
            {
                try
                {
                    string? dir = Path.GetDirectoryName(probeOut);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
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
                    File.WriteAllText(probeOut, payload, new UTF8Encoding(false));
                }
                finally
                {
                    Shutdown(0);
                }
            };
        }

        mainWindow.Show();

        if (_bootstrapper.IsFirstRun && string.IsNullOrWhiteSpace(probeOut))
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

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_bootstrapper is not null)
        {
            await _bootstrapper.DisposeAsync();
            _bootstrapper = null;
        }
        base.OnExit(e);
    }
}
