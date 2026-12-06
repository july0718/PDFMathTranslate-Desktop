using System.Windows;
using System.Windows.Threading;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// Hosts a single shared WPF STA Dispatcher thread for the entire App.Tests process so
/// Application.Current and WPF-UI theme brushes always belong to the same UI thread across tests.
/// </summary>
internal static class WpfTestDispatcher
{
    private static readonly object InitGate = new();
    private static Dispatcher? _dispatcher;

    public static void Invoke(Action action)
    {
        EnsureStarted();
        Exception? captured = null;
        _dispatcher!.Invoke(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        if (captured is not null)
        {
            throw new Xunit.Sdk.XunitException("WPF STA failure: " + captured);
        }
    }

    private static void EnsureStarted()
    {
        if (_dispatcher is not null) return;
        lock (InitGate)
        {
            if (_dispatcher is not null) return;
            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    var rd = new ResourceDictionary();
                    rd.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Light });
                    rd.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                    app.Resources = rd;
                }
                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "WpfTestDispatcher-STA"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!ready.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("Timed out starting shared WPF STA test dispatcher.");
        }
    }
}
