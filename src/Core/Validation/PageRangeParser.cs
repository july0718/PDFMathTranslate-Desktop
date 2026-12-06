using System.Text.RegularExpressions;

namespace PDFMathTranslate.Core.Validation;

public sealed record PageRangeParseResult(
    bool IsValid,
    string? Normalized,
    string? ErrorMessageKey);

/// <summary>
/// Parses and normalizes 1-based page range strings (e.g. "1-3, 5, 7-").
/// Matches 08_INTERFACE_SPECIFICATION.md A.2 TranslationOptions.pages.
/// </summary>
public static partial class PageRangeParser
{
    [GeneratedRegex(@"^\s*\d+(\s*-\s*\d*)?(\s*,\s*\d+(\s*-\s*\d*)?)*\s*$")]
    private static partial Regex SyntaxRegex();

    public static PageRangeParseResult Parse(string? input, int? documentPageCount = null)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new PageRangeParseResult(true, null, null);
        }

        string trimmed = input.Trim();
        if (!SyntaxRegex().IsMatch(trimmed))
        {
            return new PageRangeParseResult(false, null, "Validation.PagesInvalidSyntax");
        }

        string[] segments = trimmed.Split(',');
        var normalizedParts = new List<string>(segments.Length);

        foreach (string rawSeg in segments)
        {
            string seg = rawSeg.Trim();
            int dashIdx = seg.IndexOf('-');
            if (dashIdx < 0)
            {
                if (!int.TryParse(seg, out int page) || page < 1)
                {
                    return new PageRangeParseResult(false, null, "Validation.PagesMustBePositive");
                }
                if (documentPageCount.HasValue && page > documentPageCount.Value)
                {
                    return new PageRangeParseResult(false, null, "Validation.PagesExceedDocument");
                }
                normalizedParts.Add(page.ToString());
            }
            else
            {
                string startStr = seg[..dashIdx].Trim();
                string endStr = seg[(dashIdx + 1)..].Trim();
                if (!int.TryParse(startStr, out int start) || start < 1)
                {
                    return new PageRangeParseResult(false, null, "Validation.PagesMustBePositive");
                }
                if (documentPageCount.HasValue && start > documentPageCount.Value)
                {
                    return new PageRangeParseResult(false, null, "Validation.PagesExceedDocument");
                }

                if (string.IsNullOrEmpty(endStr))
                {
                    normalizedParts.Add($"{start}-");
                }
                else
                {
                    if (!int.TryParse(endStr, out int end) || end < 1)
                    {
                        return new PageRangeParseResult(false, null, "Validation.PagesMustBePositive");
                    }
                    if (end < start)
                    {
                        return new PageRangeParseResult(false, null, "Validation.PagesReversedRange");
                    }
                    if (documentPageCount.HasValue && end > documentPageCount.Value)
                    {
                        return new PageRangeParseResult(false, null, "Validation.PagesExceedDocument");
                    }
                    normalizedParts.Add(start == end ? start.ToString() : $"{start}-{end}");
                }
            }
        }

        return new PageRangeParseResult(true, string.Join(",", normalizedParts), null);
    }
}
