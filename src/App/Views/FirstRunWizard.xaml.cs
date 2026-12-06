using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFMathTranslate.Core.Services;
using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class FirstRunWizard : FluentWindow
{
    private readonly SettingsService _settingsService;

    public FirstRunWizard(ShellContext context, SettingsService settingsService)
    {
        InitializeComponent();
        _settingsService = settingsService;
        EngineSummaryText.Text = context.Engine is not null
            ? $"감지된 번역 엔진: {context.Engine.Tag} (준비됨)"
            : "감지된 번역 엔진: 엔진 없음 (엔진을 설치하거나 PMT_ENGINE_ROOT를 지정해 주세요)";
        OutputFolderBox.Text = GetSuggestedOutputFolder(context, settingsService.Current.Translation.OutputFolder);
    }

    /// <summary>
    /// Suggests &lt;userdata&gt;\out when running with an explicit --userdata / PMT_USERDATA_ROOT
    /// override so isolated demos/tests do not write into Documents\PDFMathTranslate.
    /// Production default remains unchanged.
    /// </summary>
    public static string GetSuggestedOutputFolder(ShellContext context, string currentOutputFolder)
    {
        if (context.IsCustomUserDataRoot && !string.IsNullOrWhiteSpace(context.UserDataRoot))
        {
            return Path.Combine(context.UserDataRoot, "out");
        }
        return currentOutputFolder;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "기본 출력 폴더 선택",
            InitialDirectory = Directory.Exists(OutputFolderBox.Text) ? OutputFolderBox.Text : string.Empty
        };
        if (dialog.ShowDialog() == true)
        {
            OutputFolderBox.Text = dialog.FolderName;
        }
    }

    private async void OnFinishClick(object sender, RoutedEventArgs e)
    {
        string folder = OutputFolderBox.Text.Trim();
        await _settingsService.UpdateAsync(s => s with
        {
            Translation = s.Translation with { OutputFolder = folder }
        }, CancellationToken.None);
        DialogResult = true;
        Close();
    }
}
