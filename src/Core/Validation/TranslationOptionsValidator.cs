using System.Text.RegularExpressions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Validation;

public sealed record ValidationIssue(string Field, string MessageKey, bool IsWarning = false);

/// <summary>
/// Pure validation of TranslationOptions (08_INTERFACE_SPECIFICATION.md A.2).
/// </summary>
public static class TranslationOptionsValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(TranslationOptions options, int? documentPageCount = null)
    {
        var issues = new List<ValidationIssue>();

        if (string.IsNullOrWhiteSpace(options.LangIn))
            issues.Add(new ValidationIssue(nameof(options.LangIn), "Validation.LangInRequired"));

        if (string.IsNullOrWhiteSpace(options.LangOut))
            issues.Add(new ValidationIssue(nameof(options.LangOut), "Validation.LangOutRequired"));

        if (!string.IsNullOrWhiteSpace(options.LangIn) &&
            string.Equals(options.LangIn.Trim(), options.LangOut?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ValidationIssue(nameof(options.LangOut), "Validation.LangSameWarning", IsWarning: true));
        }

        if (!options.OutputMono && !options.OutputDual)
        {
            issues.Add(new ValidationIssue(nameof(options.OutputMono), "Validation.OutputAtLeastOneRequired"));
        }

        if (options.Qps < 1 || options.Qps > 100)
        {
            issues.Add(new ValidationIssue(nameof(options.Qps), "Validation.QpsOutOfRange"));
        }

        if (options.PoolMaxWorkers is < 1 or > 1000)
        {
            issues.Add(new ValidationIssue(nameof(options.PoolMaxWorkers), "Validation.PoolMaxWorkersOutOfRange"));
        }

        if (options.CustomSystemPrompt is { Length: > 8000 })
        {
            issues.Add(new ValidationIssue(nameof(options.CustomSystemPrompt), "Validation.CustomPromptTooLong"));
        }

        if (options.MinTextLength is < 0 or > 1000)
        {
            issues.Add(new ValidationIssue(nameof(options.MinTextLength), "Validation.MinTextLengthOutOfRange"));
        }

        if (options.MaxPagesPerPart is < 1 or > 10000)
        {
            issues.Add(new ValidationIssue(nameof(options.MaxPagesPerPart), "Validation.MaxPagesPerPartOutOfRange"));
        }

        if (options.ShortLineSplitFactor is < 0.1 or > 1.0)
        {
            issues.Add(new ValidationIssue(nameof(options.ShortLineSplitFactor), "Validation.ShortLineSplitFactorOutOfRange"));
        }

        if (options.NonFormulaLineIouThreshold is < 0.0 or > 1.0)
        {
            issues.Add(new ValidationIssue(nameof(options.NonFormulaLineIouThreshold), "Validation.ThresholdOutOfRange"));
        }

        if (options.FigureTableProtectionThreshold is < 0.0 or > 1.0)
        {
            issues.Add(new ValidationIssue(nameof(options.FigureTableProtectionThreshold), "Validation.ThresholdOutOfRange"));
        }

        PageRangeParseResult pageResult = PageRangeParser.Parse(options.Pages, documentPageCount);
        if (!pageResult.IsValid && pageResult.ErrorMessageKey is not null)
        {
            issues.Add(new ValidationIssue(nameof(options.Pages), pageResult.ErrorMessageKey));
        }

        ValidateRegex(options.FormularFontPattern, nameof(options.FormularFontPattern), issues);
        ValidateRegex(options.FormularCharPattern, nameof(options.FormularCharPattern), issues);

        if (!string.IsNullOrWhiteSpace(options.RpcDoclayout))
        {
            if (!Uri.TryCreate(options.RpcDoclayout, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                issues.Add(new ValidationIssue(nameof(options.RpcDoclayout), "Validation.InvalidUrl"));
            }
        }

        return issues;
    }

    private static void ValidateRegex(string? pattern, string fieldName, List<ValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return;
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            issues.Add(new ValidationIssue(fieldName, "Validation.InvalidRegex"));
        }
    }
}
