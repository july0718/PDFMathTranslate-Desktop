using System.IO;
using System.Text;

namespace PDFMathTranslate.Infrastructure.Lifecycle;

/// <summary>
/// Atomically writes update verification handshake responses ("OK|<version>" or "FAIL|<reason>")
/// consumed by PDFMathTranslate-Updater.exe during --verify-update (Phase 7b).
/// </summary>
public static class UpdateHandshakeWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteSuccess(string handshakeFilePath, string appVersion)
    {
        string normalized = UpdateCoordinator.NormalizeVersion(appVersion);
        WriteAtomic(handshakeFilePath, $"OK|{normalized}");
    }

    public static void WriteFailure(string handshakeFilePath, string redactedReason)
    {
        string singleLine = (redactedReason ?? "Unknown error")
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
        WriteAtomic(handshakeFilePath, $"FAIL|{singleLine}");
    }

    public static void WriteAtomic(string filePath, string content)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Handshake file path is required.", nameof(filePath));

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = filePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, content ?? string.Empty, Utf8NoBom);
        if (File.Exists(filePath))
            File.Replace(tmp, filePath, null);
        else
            File.Move(tmp, filePath);
    }
}
