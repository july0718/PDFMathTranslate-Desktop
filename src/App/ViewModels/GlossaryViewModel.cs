using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Core.Services;

namespace PDFMathTranslate.App.ViewModels;

public sealed partial class EditableGlossaryEntry : ObservableObject
{
    [ObservableProperty] private string _source = string.Empty;
    [ObservableProperty] private string _target = string.Empty;
    [ObservableProperty] private string _targetLanguage = "ko";
}

public sealed partial class GlossaryViewModel : ObservableObject
{
    private readonly GlossaryService _glossaryService;

    public ObservableCollection<GlossaryFileRecord> Glossaries { get; } = new();
    public ObservableCollection<EditableGlossaryEntry> Entries { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGlossary))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedGlossaryCommand))]
    private GlossaryFileRecord? _selectedGlossary;

    public bool HasSelectedGlossary => SelectedGlossary is not null;

    [ObservableProperty]
    private string _glossaryNameInput = "my-glossary";

    [ObservableProperty]
    private bool _enabledByDefaultInput;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _validationSummary = string.Empty;

    public GlossaryViewModel(GlossaryService glossaryService)
    {
        _glossaryService = glossaryService;
        RefreshList();
    }

    partial void OnSelectedGlossaryChanged(GlossaryFileRecord? value)
    {
        Entries.Clear();
        ClearError();
        ValidationSummary = string.Empty;
        if (value is null) return;

        GlossaryNameInput = value.Name;
        EnabledByDefaultInput = value.EnabledByDefault;
        if (!File.Exists(value.FilePath))
        {
            SetError($"용어집 파일을 찾을 수 없습니다: {value.FilePath}");
            return;
        }

        GlossaryValidationResult res = GlossaryCsvValidator.ValidateFile(value.FilePath);
        foreach (GlossaryEntry e in res.Entries)
        {
            Entries.Add(new EditableGlossaryEntry
            {
                Source = e.Source,
                Target = e.Target,
                TargetLanguage = e.TargetLanguage
            });
        }
        ValidationSummary = res.Issues.Count == 0
            ? $"유효한 용어집 ({res.Entries.Count}개 항목)"
            : $"{res.Entries.Count}개 항목, 경고/오류 {res.Issues.Count}건: {res.Issues[0].Message}";
    }

    [RelayCommand]
    public void RefreshList()
    {
        string? prevPath = SelectedGlossary?.FilePath;
        Glossaries.Clear();
        foreach (GlossaryFileRecord rec in _glossaryService.ListGlossaries())
        {
            Glossaries.Add(rec);
        }
        if (!string.IsNullOrEmpty(prevPath))
        {
            SelectedGlossary = Glossaries.FirstOrDefault(g => string.Equals(g.FilePath, prevPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    [RelayCommand]
    private void AddRow()
    {
        Entries.Add(new EditableGlossaryEntry { Source = string.Empty, Target = string.Empty, TargetLanguage = "ko" });
    }

    [RelayCommand]
    private void RemoveRow(EditableGlossaryEntry? row)
    {
        if (row is not null) Entries.Remove(row);
    }

    [RelayCommand]
    public async Task SaveCurrentGlossaryAsync()
    {
        ClearError();
        var validEntries = Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Source) && !string.IsNullOrWhiteSpace(e.Target))
            .Select(e => new GlossaryEntry(e.Source.Trim(), e.Target.Trim(), (e.TargetLanguage ?? string.Empty).Trim()))
            .ToList();

        if (validEntries.Count == 0)
        {
            SetError("저장할 용어 항목(원문·번역문)을 1개 이상 입력해 주세요.");
            return;
        }

        GlossaryFileRecord saved = await _glossaryService.SaveManagedGlossaryAsync(
            GlossaryNameInput,
            validEntries,
            enabledByDefault: EnabledByDefaultInput);
        RefreshList();
        SelectedGlossary = Glossaries.FirstOrDefault(g => string.Equals(g.FilePath, saved.FilePath, StringComparison.OrdinalIgnoreCase));
        StatusMessage = $"용어집 저장 완료: {saved.Name}.csv ({saved.EntryCount}개 항목, 기본 활성화={(saved.EnabledByDefault ? "예" : "아니오")})";
    }

    [RelayCommand]
    public async Task ToggleDefaultEnabledAsync(GlossaryFileRecord? record)
    {
        if (record is null) return;
        ClearError();
        bool next = !record.EnabledByDefault;
        await _glossaryService.SetEnabledByDefaultAsync(record.FilePath, next);
        RefreshList();
        if (SelectedGlossary is not null && string.Equals(SelectedGlossary.FilePath, record.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            EnabledByDefaultInput = next;
        }
        StatusMessage = $"'{record.Name}' 기본 활성화: {(next ? "켜짐" : "꺼짐")}";
    }

    public async Task<bool> RegisterExternalFileAsync(string filePath)
    {
        ClearError();
        GlossaryValidationResult res = await _glossaryService.RegisterExternalGlossaryAsync(filePath, enabledByDefault: EnabledByDefaultInput);
        if (!res.IsValid)
        {
            string msg = string.Join("; ", res.Issues.Where(i => i.IsError).Select(i => $"줄 {i.LineNumber}: {i.Message}"));
            SetError($"CSV 검증 실패: {msg}");
            return false;
        }
        RefreshList();
        SelectedGlossary = Glossaries.FirstOrDefault(g => string.Equals(g.FilePath, Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
        StatusMessage = $"외부 용어집 등록 완료: {Path.GetFileName(filePath)} ({res.Entries.Count}개 항목)";
        return true;
    }

    private bool CanDeleteSelectedGlossary() => SelectedGlossary is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedGlossary))]
    public async Task DeleteSelectedGlossaryAsync()
    {
        if (SelectedGlossary is null) return;
        bool wasManaged = SelectedGlossary.IsManagedInUserData;
        string path = SelectedGlossary.FilePath;
        await _glossaryService.RemoveGlossaryAsync(path, deleteManagedFile: wasManaged);
        SelectedGlossary = null;
        Entries.Clear();
        RefreshList();
        StatusMessage = wasManaged
            ? "선택한 용어집을 목록에서 제거하고 파일을 휴지통으로 이동했습니다."
            : "외부 용어집을 목록에서 제거했습니다 (원본 파일 유지).";
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
