using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class MainWindow : FluentWindow
{
    public MainWindow(ShellContext context)
    {
        InitializeComponent();
        AppVersionText.Text = $"앱 v{context.AppVersion}";
        Loaded += (_, _) => RootNavigation.Navigate(typeof(PlaceholderPage));
    }
}
