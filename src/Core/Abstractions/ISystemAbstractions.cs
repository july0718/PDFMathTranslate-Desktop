namespace PDFMathTranslate.Core.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    long GetFileLength(string path);
    DateTimeOffset GetLastWriteTimeUtc(string path);
    bool IsReparsePoint(string path);
    long GetAvailableFreeSpaceBytes(string path);
}

public interface IActivityGate
{
    bool IsBusy();
    bool EnsureIdle(out string? reason);
}

public sealed record PdfDocumentInfo(
    string Path,
    bool IsValidPdfHeader,
    bool IsLikelyEncrypted,
    int? PageCount,
    long FileSizeBytes);

public interface IPdfInspector
{
    Task<PdfDocumentInfo> InspectAsync(string filePath, CancellationToken ct);
}

public interface ILifecycleFacade
{
    string InstallRoot { get; }
    string AppVersion { get; }
    string? ActiveEngineTag { get; }
}
