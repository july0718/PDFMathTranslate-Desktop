using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;

namespace PDFMathTranslate.App.ViewModels;

public sealed record HistoryItemViewModel(
    string JobId,
    string FileName,
    string InputPath,
    JobState State,
    string StateDisplay,
    string ProviderDisplayName,
    string OutputFolder,
    string FinishedAtDisplay,
    string? ErrorSummary,
    string? ErrorDetail,
    string? MonoOutputPath,
    string? DualOutputPath)
{
    public bool CanOpenInViewer => State == JobState.Completed &&
        (!string.IsNullOrEmpty(MonoOutputPath) || !string.IsNullOrEmpty(DualOutputPath));
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorSummary);
    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(ErrorDetail);
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly HistoryService _historyService;

    public ObservableCollection<HistoryItemViewModel> Items { get; } = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    public HistoryViewModel(HistoryService historyService)
    {
        _historyService = historyService;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IReadOnlyList<TranslationJobSnapshot> records = await _historyService.SearchAsync(SearchQuery, 200, CancellationToken.None);
        Items.Clear();
        foreach (TranslationJobSnapshot r in records)
        {
            var pdfs = r.Result?.FinalPaths?.Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();
            string? mono = pdfs?.FirstOrDefault(p => Path.GetFileName(p).Contains("mono", StringComparison.OrdinalIgnoreCase))
                ?? pdfs?.FirstOrDefault();
            string? dual = pdfs?.FirstOrDefault(p => Path.GetFileName(p).Contains("dual", StringComparison.OrdinalIgnoreCase));
            if (string.Equals(mono, dual, StringComparison.OrdinalIgnoreCase)) dual = null;

            Items.Add(new HistoryItemViewModel(
                JobId: r.Id,
                FileName: Path.GetFileName(r.InputPath),
                InputPath: r.InputPath,
                State: r.State,
                StateDisplay: r.State.ToString(),
                ProviderDisplayName: r.ProviderDisplayName,
                OutputFolder: r.OutputFolder,
                FinishedAtDisplay: (r.FinishedAt ?? r.EnqueuedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                ErrorSummary: ErrorMessageLocalizer.FormatSummary(r.Error),
                ErrorDetail: ErrorMessageLocalizer.FormatDetail(r.Error),
                MonoOutputPath: mono,
                DualOutputPath: dual));
        }
    }

    [RelayCommand]
    private async Task DeleteRecordAsync(HistoryItemViewModel? item)
    {
        if (item is null) return;
        await _historyService.DeleteRecordAsync(item.JobId, CancellationToken.None);
        Items.Remove(item);
    }
}
