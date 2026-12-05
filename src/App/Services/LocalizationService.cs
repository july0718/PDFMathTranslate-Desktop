using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace PDFMathTranslate.App.Services;

/// <summary>
/// Runtime ko/en localization service backed by Resources\Strings.{ko,en}.resx (UI-12).
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private readonly ResourceManager _rm = new("PDFMathTranslate.App.Resources.Strings", typeof(LocalizationService).Assembly);
    private CultureInfo _culture = new("ko");

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string>? LanguageChanged;

    public string CurrentLanguage => _culture.TwoLetterISOLanguageName;

    public string this[string key] => GetString(key);

    public string GetString(string key, string? langOverride = null)
    {
        CultureInfo culture = string.IsNullOrWhiteSpace(langOverride) ? _culture : new CultureInfo(langOverride);
        return _rm.GetString(key, culture) ?? key;
    }

    public void SetLanguage(string languageCode)
    {
        string normalized = string.Equals(languageCode, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ko";
        if (string.Equals(_culture.TwoLetterISOLanguageName, normalized, StringComparison.OrdinalIgnoreCase))
            return;

        _culture = new CultureInfo(normalized);
        CultureInfo.CurrentUICulture = _culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        LanguageChanged?.Invoke(normalized);
    }
}
