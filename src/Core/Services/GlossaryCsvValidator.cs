using System.Text;

namespace PDFMathTranslate.Core.Services;

public sealed record GlossaryEntry(string Source, string Target, string TargetLanguage = "");

public sealed record GlossaryValidationIssue(int LineNumber, bool IsError, string Code, string Message);

public sealed record GlossaryValidationResult(
    bool IsValid,
    IReadOnlyList<GlossaryEntry> Entries,
    IReadOnlyList<GlossaryValidationIssue> Issues);

/// <summary>
/// Validates and parses CSV glossaries (source,target[,tgt_lng]) with UTF-8 BOM handling,
/// header verification, delimiter error detection, and duplicate warnings (UT-GL-01).
/// </summary>
public static class GlossaryCsvValidator
{
    public static GlossaryValidationResult ValidateFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new GlossaryValidationResult(
                false,
                Array.Empty<GlossaryEntry>(),
                new[] { new GlossaryValidationIssue(0, true, "FILE_NOT_FOUND", $"용어집 파일을 찾을 수 없습니다: {filePath}") });
        }

        string text = File.ReadAllText(filePath, Encoding.UTF8);
        return ValidateContent(text);
    }

    public static GlossaryValidationResult ValidateContent(string? content)
    {
        var issues = new List<GlossaryValidationIssue>();
        var entries = new List<GlossaryEntry>();

        if (string.IsNullOrWhiteSpace(content))
        {
            issues.Add(new GlossaryValidationIssue(1, true, "EMPTY_FILE", "용어집 CSV 내용이 비어 있습니다. 헤더(source,target)가 필요합니다."));
            return new GlossaryValidationResult(false, entries, issues);
        }

        // Strip leading UTF-8 BOM if present
        string normalized = content.Length > 0 && content[0] == '\uFEFF' ? content[1..] : content;
        string[] lines = normalized.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

        int headerLineIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i]))
            {
                headerLineIdx = i;
                break;
            }
        }

        if (headerLineIdx < 0)
        {
            issues.Add(new GlossaryValidationIssue(1, true, "EMPTY_FILE", "용어집 CSV 내용이 비어 있습니다."));
            return new GlossaryValidationResult(false, entries, issues);
        }

        string headerLine = lines[headerLineIdx];
        if (!TryParseCsvLine(headerLine, out List<string> headerCols, out string? headerParseErr))
        {
            issues.Add(new GlossaryValidationIssue(headerLineIdx + 1, true, "CSV_SYNTAX_ERROR", headerParseErr ?? "CSV 구문 오류"));
            return new GlossaryValidationResult(false, entries, issues);
        }

        // Detect common delimiter mistake (semicolon or tab instead of comma)
        if (headerCols.Count == 1 && (headerLine.Contains(';') || headerLine.Contains('\t')))
        {
            issues.Add(new GlossaryValidationIssue(
                headerLineIdx + 1,
                true,
                "INVALID_DELIMITER",
                "쉼표(,) 구분자를 사용해야 합니다. 세미콜론(;) 또는 탭(Tab)이 감지되었습니다."));
            return new GlossaryValidationResult(false, entries, issues);
        }

        int srcIdx = -1;
        int tgtIdx = -1;
        int lngIdx = -1;
        for (int c = 0; c < headerCols.Count; c++)
        {
            string col = headerCols[c].Trim().ToLowerInvariant();
            if (col == "source") srcIdx = c;
            else if (col == "target") tgtIdx = c;
            else if (col == "tgt_lng" || col == "target_lang" || col == "lang") lngIdx = c;
        }

        if (srcIdx < 0 || tgtIdx < 0)
        {
            issues.Add(new GlossaryValidationIssue(
                headerLineIdx + 1,
                true,
                "MISSING_HEADER",
                "필수 헤더 컬럼(source,target)이 누락되었습니다."));
            return new GlossaryValidationResult(false, entries, issues);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = headerLineIdx + 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (!TryParseCsvLine(line, out List<string> cols, out string? rowErr))
            {
                issues.Add(new GlossaryValidationIssue(i + 1, true, "CSV_SYNTAX_ERROR", rowErr ?? "CSV 구문 오류"));
                continue;
            }

            if (cols.Count <= Math.Max(srcIdx, tgtIdx))
            {
                issues.Add(new GlossaryValidationIssue(i + 1, true, "COLUMN_COUNT_MISMATCH", "열 개수가 부족합니다(최소 source, target 필요)."));
                continue;
            }

            string src = cols[srcIdx].Trim();
            string tgt = cols[tgtIdx].Trim();
            string lng = lngIdx >= 0 && lngIdx < cols.Count ? cols[lngIdx].Trim() : string.Empty;

            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(tgt))
            {
                issues.Add(new GlossaryValidationIssue(i + 1, true, "EMPTY_TERM", "source와 target은 비어 있을 수 없습니다."));
                continue;
            }

            string dedupKey = $"{src}\u001F{lng}";
            if (!seen.Add(dedupKey))
            {
                issues.Add(new GlossaryValidationIssue(i + 1, false, "DUPLICATE_ENTRY", $"중복 용어 항목: '{src}' (언어: '{lng}')"));
            }

            entries.Add(new GlossaryEntry(src, tgt, lng));
        }

        bool valid = !issues.Any(iss => iss.IsError);
        return new GlossaryValidationResult(valid, entries, issues);
    }

    public static string SerializeToCsv(IEnumerable<GlossaryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("source,target,tgt_lng");
        foreach (GlossaryEntry e in entries)
        {
            sb.Append(EscapeCsvField(e.Source));
            sb.Append(',');
            sb.Append(EscapeCsvField(e.Target));
            sb.Append(',');
            sb.AppendLine(EscapeCsvField(e.TargetLanguage));
        }
        return sb.ToString();
    }

    private static string EscapeCsvField(string? value)
    {
        string v = value ?? string.Empty;
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
        return v;
    }

    private static bool TryParseCsvLine(string line, out List<string> fields, out string? error)
    {
        fields = new List<string>();
        error = null;
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else
            {
                if (ch == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else if (ch == '"')
                {
                    if (current.Length == 0)
                    {
                        inQuotes = true;
                    }
                    else
                    {
                        error = "따옴표 위치가 올바르지 않습니다.";
                        return false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
        }

        if (inQuotes)
        {
            error = "닫히지 않은 따옴표가 있습니다.";
            return false;
        }

        fields.Add(current.ToString());
        return true;
    }
}
