using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.App.ViewModels;

public sealed record ScaleChoice(string Value, string DisplayName);

/// <summary>
/// Manages PDF viewer state: single vs side-by-side compare mode, sync scroll with
/// recursion guard + 100 ms debounce (IClock-driven, zero sleeps), page navigation,
/// zoom, text search, and external viewer fallback (10_PDF_VIEWER_DESIGN.md §2).
/// </summary>
public sealed partial class ViewerViewModel : ObservableObject
{
    public static readonly TimeSpan SyncDebounceWindow = TimeSpan.FromMilliseconds(100);

    private readonly IClock _clock;
    private DateTimeOffset _lastSyncFromLeftUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSyncFromRightUtc = DateTimeOffset.MinValue;
    private int _lastSyncedRightPage = -1;
    private int _lastSyncedLeftPage = -1;

    public IReadOnlyList<ScaleChoice> ScaleChoices { get; } = new[]
    {
        new ScaleChoice("page-width", "페이지 너비"),
        new ScaleChoice("page-fit", "페이지 맞춤"),
        new ScaleChoice("0.75", "75%"),
        new ScaleChoice("1.0", "100%"),
        new ScaleChoice("1.25", "125%"),
        new ScaleChoice("1.5", "150%"),
        new ScaleChoice("2.0", "200%")
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompareToggleLabel))]
    [NotifyPropertyChangedFor(nameof(CanSyncScroll))]
    private bool _isCompareMode;

    [ObservableProperty]
    private bool _isSyncScrollEnabled = true;

    [ObservableProperty]
    private string _syncScrollNote = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftFileName))]
    [NotifyPropertyChangedFor(nameof(HasLeftDocument))]
    private string? _leftDocumentPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightFileName))]
    private string? _rightDocumentPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceVariant))]
    private string? _sourceVariantPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMonoVariant))]
    private string? _monoVariantPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDualVariant))]
    private string? _dualVariantPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSyncScroll))]
    private int _leftPageCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSyncScroll))]
    private int _rightPageCount;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private string _pageInputText = "1";

    [ObservableProperty]
    private ScaleChoice _selectedScale;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "PDF 파일을 열거나 번역 완료 문서에서 [뷰어에서 열기]를 선택하세요.";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    public string CompareToggleLabel => IsCompareMode ? "단일 보기" : "좌우 비교";
    public string LeftFileName => string.IsNullOrWhiteSpace(LeftDocumentPath) ? "문서 없음" : Path.GetFileName(LeftDocumentPath);
    public string RightFileName => string.IsNullOrWhiteSpace(RightDocumentPath) ? "비교 문서 없음" : Path.GetFileName(RightDocumentPath);
    public bool HasLeftDocument => !string.IsNullOrWhiteSpace(LeftDocumentPath);
    public bool HasSourceVariant => !string.IsNullOrWhiteSpace(SourceVariantPath);
    public bool HasMonoVariant => !string.IsNullOrWhiteSpace(MonoVariantPath);
    public bool HasDualVariant => !string.IsNullOrWhiteSpace(DualVariantPath);

    public bool CanSyncScroll
    {
        get
        {
            if (!IsCompareMode) return false;
            if (LeftPageCount > 0 && RightPageCount > 0 && LeftPageCount != RightPageCount) return false;
            return true;
        }
    }

    public event Action<string>? LeftOpenRequested;
    public event Action<string>? RightOpenRequested;
    public event Action<int>? LeftGoToPageRequested;
    public event Action<int>? RightGoToPageRequested;
    public event Action<string>? ScaleRequested;
    public event Action<string, bool, bool>? FindRequested;
    public event Action<string>? OpenExternalRequested;

    public ViewerViewModel(IClock clock)
    {
        _clock = clock;
        _selectedScale = ScaleChoices[0];
    }

    partial void OnSelectedScaleChanged(ScaleChoice value)
    {
        if (value is not null)
        {
            ScaleRequested?.Invoke(value.Value);
        }
    }

    partial void OnIsCompareModeChanged(bool value)
    {
        UpdateSyncScrollAvailability();
    }

    public void OpenLeftDocument(string filePath)
    {
        ClearError();
        LeftDocumentPath = Path.GetFullPath(filePath);
        LeftPageCount = 0;
        CurrentPage = 1;
        PageInputText = "1";
        StatusMessage = $"열기: {LeftFileName}";
        LeftOpenRequested?.Invoke(LeftDocumentPath);
    }

    public void OpenRightDocument(string filePath)
    {
        ClearError();
        RightDocumentPath = Path.GetFullPath(filePath);
        RightPageCount = 0;
        if (!IsCompareMode) IsCompareMode = true;
        StatusMessage = $"비교 문서 열기: {RightFileName}";
        RightOpenRequested?.Invoke(RightDocumentPath);
    }

    public void LoadFromTranslation(string? sourcePath, string? monoPath, string? dualPath)
    {
        SourceVariantPath = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath) ? Path.GetFullPath(sourcePath) : null;
        MonoVariantPath = !string.IsNullOrWhiteSpace(monoPath) && File.Exists(monoPath) ? Path.GetFullPath(monoPath) : null;
        DualVariantPath = !string.IsNullOrWhiteSpace(dualPath) && File.Exists(dualPath) ? Path.GetFullPath(dualPath) : null;

        if (SourceVariantPath is not null && MonoVariantPath is not null)
        {
            IsCompareMode = true;
            OpenLeftDocument(SourceVariantPath);
            OpenRightDocument(MonoVariantPath);
        }
        else if (MonoVariantPath is not null)
        {
            IsCompareMode = false;
            OpenLeftDocument(MonoVariantPath);
        }
        else if (DualVariantPath is not null)
        {
            IsCompareMode = false;
            OpenLeftDocument(DualVariantPath);
        }
        else if (SourceVariantPath is not null)
        {
            IsCompareMode = false;
            OpenLeftDocument(SourceVariantPath);
        }
    }

    public void OnLeftDocumentLoaded(int pageCount)
    {
        LeftPageCount = Math.Max(0, pageCount);
        StatusMessage = $"{LeftFileName} ({LeftPageCount:N0}페이지)";
        UpdateSyncScrollAvailability();
    }

    public void OnRightDocumentLoaded(int pageCount)
    {
        RightPageCount = Math.Max(0, pageCount);
        UpdateSyncScrollAvailability();
    }

    /// <summary>
    /// Handles a page change from the left viewer and returns the synced page to send to the right viewer
    /// (or null if sync is disabled, page counts differ, or suppressed by recursion/100ms debounce).
    /// </summary>
    public int? HandleLeftPageChanged(int page, int totalPages)
    {
        if (totalPages > 0 && LeftPageCount != totalPages)
        {
            LeftPageCount = totalPages;
            UpdateSyncScrollAvailability();
        }
        CurrentPage = Math.Max(1, page);
        PageInputText = CurrentPage.ToString();

        if (!IsSyncScrollEnabled || !CanSyncScroll) return null;

        DateTimeOffset now = _clock.UtcNow;
        // Recursion guard: if this event echoes a sync recently pushed from Right -> Left, ignore
        if (page == _lastSyncedLeftPage && (now - _lastSyncFromRightUtc) < SyncDebounceWindow)
        {
            return null;
        }
        // Debounce rapid bursts from Left -> Right within 100 ms
        if ((now - _lastSyncFromLeftUtc) < SyncDebounceWindow && page == _lastSyncedRightPage)
        {
            return null;
        }

        _lastSyncFromLeftUtc = now;
        _lastSyncedRightPage = page;
        RightGoToPageRequested?.Invoke(page);
        return page;
    }

    public int? HandleRightPageChanged(int page, int totalPages)
    {
        if (totalPages > 0 && RightPageCount != totalPages)
        {
            RightPageCount = totalPages;
            UpdateSyncScrollAvailability();
        }

        if (!IsSyncScrollEnabled || !CanSyncScroll) return null;

        DateTimeOffset now = _clock.UtcNow;
        if (page == _lastSyncedRightPage && (now - _lastSyncFromLeftUtc) < SyncDebounceWindow)
        {
            return null;
        }
        if ((now - _lastSyncFromRightUtc) < SyncDebounceWindow && page == _lastSyncedLeftPage)
        {
            return null;
        }

        _lastSyncFromRightUtc = now;
        _lastSyncedLeftPage = page;
        CurrentPage = Math.Max(1, page);
        PageInputText = CurrentPage.ToString();
        LeftGoToPageRequested?.Invoke(page);
        return page;
    }

    public void ReportError(string code, string message)
    {
        ErrorMessage = $"[{code}] {message}";
        HasError = true;
    }

    [RelayCommand]
    private void ToggleCompareMode()
    {
        IsCompareMode = !IsCompareMode;
    }

    [RelayCommand]
    private void GoToPageInput()
    {
        if (!int.TryParse(PageInputText?.Trim(), out int page) || page < 1) return;
        if (LeftPageCount > 0) page = Math.Min(page, LeftPageCount);
        CurrentPage = page;
        PageInputText = page.ToString();
        LeftGoToPageRequested?.Invoke(page);
        if (IsCompareMode && IsSyncScrollEnabled && CanSyncScroll)
        {
            RightGoToPageRequested?.Invoke(page);
        }
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (CurrentPage <= 1) return;
        PageInputText = (CurrentPage - 1).ToString();
        GoToPageInput();
    }

    [RelayCommand]
    private void NextPage()
    {
        if (LeftPageCount > 0 && CurrentPage >= LeftPageCount) return;
        PageInputText = (CurrentPage + 1).ToString();
        GoToPageInput();
    }

    [RelayCommand]
    private void FindNext()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;
        FindRequested?.Invoke(SearchQuery, false, true);
    }

    [RelayCommand]
    private void FindPrevious()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;
        FindRequested?.Invoke(SearchQuery, true, true);
    }

    [RelayCommand]
    private void SwitchToSource()
    {
        if (!string.IsNullOrWhiteSpace(SourceVariantPath)) OpenLeftDocument(SourceVariantPath);
    }

    [RelayCommand]
    private void SwitchToMono()
    {
        if (!string.IsNullOrWhiteSpace(MonoVariantPath)) OpenLeftDocument(MonoVariantPath);
    }

    [RelayCommand]
    private void SwitchToDual()
    {
        if (!string.IsNullOrWhiteSpace(DualVariantPath)) OpenLeftDocument(DualVariantPath);
    }

    [RelayCommand]
    private void OpenExternal()
    {
        string? path = LeftDocumentPath ?? RightDocumentPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            OpenExternalRequested?.Invoke(path);
        }
    }

    private void UpdateSyncScrollAvailability()
    {
        if (IsCompareMode && LeftPageCount > 0 && RightPageCount > 0 && LeftPageCount != RightPageCount)
        {
            IsSyncScrollEnabled = false;
            SyncScrollNote = $"페이지 수 불일치({LeftPageCount}p ≠ {RightPageCount}p)로 동기 스크롤 비활성";
        }
        else
        {
            SyncScrollNote = string.Empty;
        }
        OnPropertyChanged(nameof(CanSyncScroll));
    }

    private void ClearError()
    {
        HasError = false;
        ErrorMessage = string.Empty;
    }
}
