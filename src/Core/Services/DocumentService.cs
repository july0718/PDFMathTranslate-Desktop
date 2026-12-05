using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Core.Services;

public sealed record DocumentValidationResult(
    bool IsAccepted,
    string NormalizedPath,
    PdfDocumentInfo? Info,
    string? ErrorMessageKey,
    string? WarningMessageKey);

/// <summary>
/// Validates candidate PDF input files before adding them to the translate workspace.
/// Never blocks translation if page count cannot be determined (unknown page count = warning only).
/// </summary>
public sealed class DocumentService
{
    private readonly IFileSystem _fileSystem;
    private readonly IPdfInspector _pdfInspector;

    public DocumentService(IFileSystem fileSystem, IPdfInspector pdfInspector)
    {
        _fileSystem = fileSystem;
        _pdfInspector = pdfInspector;
    }

    public async Task<DocumentValidationResult> InspectAndValidateAsync(string rawPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return new DocumentValidationResult(false, string.Empty, null, "Validation.InputNotFound", null);
        }

        if (rawPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            rawPath.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            rawPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return new DocumentValidationResult(false, rawPath, null, "Validation.UnsupportedPath", null);
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath);
        }
        catch
        {
            return new DocumentValidationResult(false, rawPath, null, "Validation.UnsupportedPath", null);
        }

        if (!_fileSystem.FileExists(fullPath))
        {
            return new DocumentValidationResult(false, fullPath, null, "Validation.InputNotFound", null);
        }

        if (_fileSystem.IsReparsePoint(fullPath))
        {
            return new DocumentValidationResult(false, fullPath, null, "Validation.ReparsePointBlocked", null);
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new DocumentValidationResult(false, fullPath, null, "Validation.InputNotPdf", null);
        }

        long length = _fileSystem.GetFileLength(fullPath);
        if (length <= 0)
        {
            return new DocumentValidationResult(false, fullPath, null, "Validation.InputNotPdf", null);
        }

        PdfDocumentInfo info = await _pdfInspector.InspectAsync(fullPath, ct).ConfigureAwait(false);
        if (!info.IsValidPdfHeader)
        {
            return new DocumentValidationResult(false, fullPath, info, "Validation.InputNotPdf", null);
        }

        string? warning = null;
        if (info.IsLikelyEncrypted)
        {
            warning = "Warning.PdfLikelyEncrypted";
        }
        else if (!info.PageCount.HasValue)
        {
            warning = "Warning.PdfPageCountUnknown";
        }
        else if (info.PageCount.Value > 300)
        {
            warning = "Warning.LargePdfSplitRecommended";
        }

        return new DocumentValidationResult(true, fullPath, info, null, warning);
    }
}
