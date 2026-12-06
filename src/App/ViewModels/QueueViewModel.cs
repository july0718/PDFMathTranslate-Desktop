using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;

namespace PDFMathTranslate.App.ViewModels;

public sealed record QueueItemViewModel(
    string JobId,
    string FileName,
    JobState State,
    string StateDisplay,
    double ProgressOverall,
    string StageDisplay,
    string EtaDisplay,
    int Attempt,
    int Priority,
    string ProviderDisplayName,
    string OutputFolder,
    string? ErrorSummary,
    string? ErrorDetail,
    string JobLogPath)
{
    public bool CanCancel => State is JobState.Queued or JobState.Starting or JobState.Running;
    public bool CanRetry => State is JobState.Failed or JobState.Cancelled or JobState.Interrupted;
    public bool CanMoveToTop => State == JobState.Queued;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorSummary);
    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(ErrorDetail);
}

/// <summary>
/// Queue view model that coalesces high-frequency backend events and refreshes UI
/// strictly on IUiRefreshTimer ticks (250 ms = max 4 refreshes/sec, UT-VM-02).
/// </summary>
public sealed partial class QueueViewModel : ObservableObject, IDisposable
{
    private readonly TranslationQueueService _queueService;
    private readonly IUiRefreshTimer _refreshTimer;
    private readonly string _jobsWorkRoot;
    private int _dirty;
    private int _uiRefreshCount;

    public ObservableCollection<QueueItemViewModel> Items { get; } = new();
    public int UiRefreshCount => Volatile.Read(ref _uiRefreshCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseToggleLabel))]
    private bool _isQueuePaused;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public string PauseToggleLabel => IsQueuePaused ? "대기열 재개" : "대기열 일시중지";

    public QueueViewModel(
        TranslationQueueService queueService,
        IUiRefreshTimer refreshTimer,
        string jobsWorkRoot)
    {
        _queueService = queueService;
        _refreshTimer = refreshTimer;
        _jobsWorkRoot = jobsWorkRoot;

        IsQueuePaused = _queueService.IsPaused;
        _queueService.JobChanged += OnJobChanged;
        _refreshTimer.Tick += OnRefreshTick;
        _refreshTimer.Start();

        RefreshNow();
    }

    private void OnJobChanged(TranslationJobSnapshot _)
    {
        Interlocked.Exchange(ref _dirty, 1);
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _dirty, 0) != 0)
        {
            RefreshNow();
        }
    }

    public void RefreshNow()
    {
        IReadOnlyList<TranslationJobSnapshot> snaps = _queueService.GetSnapshots();
        Items.Clear();
        foreach (TranslationJobSnapshot s in snaps)
        {
            Items.Add(new QueueItemViewModel(
                JobId: s.Id,
                FileName: Path.GetFileName(s.InputPath),
                State: s.State,
                StateDisplay: FormatState(s.State),
                ProgressOverall: s.ProgressOverall ?? 0.0,
                StageDisplay: StageNameLocalizer.Localize(s.ProgressStage),
                EtaDisplay: s.State == JobState.Running ? $"남은 시간(예상): {_queueService.GetEtaDisplay(s.Id)}" : string.Empty,
                Attempt: s.Attempt,
                Priority: s.Priority,
                ProviderDisplayName: s.ProviderDisplayName,
                OutputFolder: s.OutputFolder,
                ErrorSummary: ErrorMessageLocalizer.FormatSummary(s.Error),
                ErrorDetail: ErrorMessageLocalizer.FormatDetail(s.Error),
                JobLogPath: Path.Combine(_jobsWorkRoot, s.Id, "job.log")));
        }

        IsQueuePaused = _queueService.IsPaused;
        Interlocked.Increment(ref _uiRefreshCount);
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (_queueService.IsPaused) _queueService.ResumeQueue();
        else _queueService.PauseQueue();
        IsQueuePaused = _queueService.IsPaused;
    }

    [RelayCommand]
    private async Task CancelJobAsync(QueueItemViewModel? item)
    {
        if (item is null) return;
        await _queueService.CancelAsync(item.JobId, CancellationToken.None);
        Interlocked.Exchange(ref _dirty, 1);
    }

    [RelayCommand]
    private async Task RetryJobAsync(QueueItemViewModel? item)
    {
        if (item is null) return;
        HasError = false;
        ErrorMessage = string.Empty;
        bool started = await _queueService.RetryAsync(item.JobId, CancellationToken.None);
        if (!started)
        {
            TranslationJobSnapshot? snap = _queueService.GetSnapshots().FirstOrDefault(s => s.Id == item.JobId);
            if (!string.IsNullOrWhiteSpace(snap?.Error?.Detail))
            {
                ErrorMessage = snap.Error.Detail;
                HasError = true;
            }
        }
        Interlocked.Exchange(ref _dirty, 1);
    }

    [RelayCommand]
    private void MoveToTop(QueueItemViewModel? item)
    {
        if (item is null) return;
        _queueService.MoveToTop(item.JobId);
        RefreshNow();
    }

    [RelayCommand]
    private void ClearCompleted()
    {
        _queueService.ClearCompleted();
        RefreshNow();
    }

    private static string FormatState(JobState state) => state switch
    {
        JobState.Queued => "대기 중",
        JobState.Starting => "엔진 시작 중",
        JobState.Running => "번역 중",
        JobState.Finalizing => "결과 저장 중",
        JobState.Completed => "완료",
        JobState.CancelRequested => "취소 중",
        JobState.Cancelled => "취소됨",
        JobState.Failed => "실패",
        JobState.Interrupted => "중단됨 (Interrupted)",
        _ => state.ToString()
    };

    public void Dispose()
    {
        _queueService.JobChanged -= OnJobChanged;
        _refreshTimer.Tick -= OnRefreshTick;
        _refreshTimer.Dispose();
    }
}
