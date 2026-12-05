using PDFMathTranslate.App.ViewModels;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class MainWindow : FluentWindow
{
    public MainWindow(ShellViewModel shellViewModel, INavigationViewPageProvider pageProvider)
    {
        InitializeComponent();
        DataContext = shellViewModel;
        RootNavigation.SetPageProviderService(pageProvider);
        Loaded += (_, _) => RootNavigation.Navigate(typeof(TranslatePage));
    }
}
