using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// Regression for Sandbox report: GlossaryPage.xaml used BasedOn="{StaticResource {x:Type ListViewItem}}",
/// which throws XamlParseException when no implicit ListViewItem style exists in Application resources.
/// Loads pages in a real WPF STA context with the same theme dictionaries as App.xaml.
/// </summary>
public sealed class PageXamlLoadTests
{
    private static void RunSta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "STA test timed out");
        if (error is not null) throw new Xunit.Sdk.XunitException("STA failure: " + error);
    }

    private static void EnsureAppResources()
    {
        if (Application.Current is null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var rd = new ResourceDictionary();
            rd.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Light });
            rd.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            app.Resources = rd;
        }
    }

    [Fact]
    public void GlossaryPage_LoadsWithZeroGlossaries_AndAfterRefresh()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pmt-xaml-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            RunSta(() =>
            {
                EnsureAppResources();
                var settings = new SettingsService(new JsonSettingsStore(tempDir), Path.Combine(tempDir, "out"));
                var vm = new GlossaryViewModel(new GlossaryService(tempDir, settings));
                Assert.Empty(vm.Glossaries);

                var page = new GlossaryPage(vm);
                var host = new Window { Content = page, Width = 900, Height = 600, ShowInTaskbar = false };
                host.Show();
                page.UpdateLayout();
                vm.RefreshList();
                page.UpdateLayout();
                host.Close();
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void GlossaryXaml_DoesNotReferenceImplicitControlStyleByStaticResource()
    {
        string? dir = AppContext.BaseDirectory;
        string? xaml = null;
        for (int i = 0; i < 10 && dir is not null; i++)
        {
            string c = Path.Combine(dir, "src", "App", "Views", "GlossaryPage.xaml");
            if (File.Exists(c)) { xaml = c; break; }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(xaml);
        string text = File.ReadAllText(xaml!);
        Assert.DoesNotContain("StaticResource {x:Type", text, StringComparison.Ordinal);
    }
}
