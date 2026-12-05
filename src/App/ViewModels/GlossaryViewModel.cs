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
    private GlossaryFileRecord? _selectedGlossary;

    [ObservableProperty]
    private string _glossaryNameInput = "my-glossary";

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
        Glossaries.Clear();
        foreach (GlossaryFileRecord rec in _glossaryService.ListGlossaries())
        {
            Glossaries.Add(rec);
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
    public void SaveCurrentGlossary()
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

        GlossaryFileRecord saved = _glossaryService.SaveManagedGlossary(GlossaryNameInput, validEntries);
        RefreshList();
        SelectedGlossary = Glossaries.FirstOrDefault(g => string.Equals(g.FilePath, saved.FilePath, StringComparison.OrdinalIgnoreCase));
        StatusMessage = $"용어집 저장 완료: {saved.Name}.csv ({saved.EntryCount}개 항목)";
    }

    public bool RegisterExternalFile(string filePath)
    {
        ClearError();
        GlossaryValidationResult res = _glossaryService.RegisterExternalGlossary(filePath);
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

    [RelayCommand]
    private void DeleteSelectedGlossary()
    {
        if (SelectedGlossary is null) return;
        string path = SelectedGlossary.FilePath;
        _glossaryService.RemoveGlossary(path, deleteManagedFile: SelectedGlossary.IsManagedInUserData);
        SelectedGlossary = null;
        Entries.Clear();
        RefreshList();
        StatusMessage = "용어집을 목록에서 제거했습니다.";
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
