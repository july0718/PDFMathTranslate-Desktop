namespace PDFMathTranslate.App.Services;

/// <summary>
/// Maps raw BabelDOC stage names to localized UI labels; returns the raw name when unregistered.
/// Never formats progress as "page n".
/// </summary>
public static class StageNameLocalizer
{
    private static readonly Dictionary<string, string> KoreanMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Parse PDF and Create Intermediate Representation"] = "PDF 분석 중",
        ["DetectScannedFile"] = "스캔 문서 확인 중",
        ["Parse Page Layout"] = "레이아웃 분석 중",
        ["Parse Paragraphs"] = "문단 구성 중",
        ["Parse Formulas and Styles"] = "수식·스타일 분석 중",
        ["Automatic Term Extraction"] = "용어 자동 추출 중",
        ["Translate Paragraphs"] = "문단 번역 중",
        ["Typesetting"] = "조판 중",
        ["Add Fonts"] = "폰트 추가 중",
        ["Generate Drawing Instructions"] = "그리기 명령 생성 중",
        ["Subset font"] = "폰트 서브셋 생성 중",
        ["Save PDF"] = "PDF 저장 중",
        ["Parse"] = "분석 중",
        ["Translate"] = "번역 중"
    };

    public static string Localize(string? rawStage, string language = "ko")
    {
        if (string.IsNullOrWhiteSpace(rawStage))
        {
            return string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "Preparing..." : "준비 중...";
        }

        string trimmed = rawStage.Trim();
        if (!string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) &&
            KoreanMap.TryGetValue(trimmed, out string? ko))
        {
            return ko;
        }
        return trimmed;
    }
}
