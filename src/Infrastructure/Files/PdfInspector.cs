using System.Text;
using System.Text.RegularExpressions;
using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure.Files;

/// <summary>
/// Lightweight streaming PDF inspector (12_SECURITY_AND_RECOVERY.md Part 1, 05 §3.1).
/// Reads only the header and up to 1 MB from the tail (never loads whole giant PDFs).
/// If /Count cannot be determined (e.g. compressed object streams), returns PageCount = null
/// so translation is never blocked.
/// </summary>
public sealed partial class PdfInspector : IPdfInspector
{
    private const int HeaderScanBytes = 1024;
    private const int HeadScanBytes = 64 * 1024;
    private const int TailScanBytes = 1024 * 1024;

    [GeneratedRegex(@"/Type\s*/Pages\b[^<>]{0,400}?/Count\s+(\d+)", RegexOptions.Singleline)]
    private static partial Regex PagesCountForwardRegex();

    [GeneratedRegex(@"/Count\s+(\d+)[^<>]{0,400}?/Type\s*/Pages\b", RegexOptions.Singleline)]
    private static partial Regex PagesCountReverseRegex();

    [GeneratedRegex(@"/Encrypt\b")]
    private static partial Regex EncryptRegex();

    public async Task<PdfDocumentInfo> InspectAsync(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = fs.Length;
        if (length <= 0)
        {
            return new PdfDocumentInfo(filePath, false, false, null, 0);
        }

        byte[] headerBuf = new byte[(int)Math.Min(HeaderScanBytes, length)];
        int headerRead = await fs.ReadAsync(headerBuf.AsMemory(0, headerBuf.Length), ct).ConfigureAwait(false);
        string headerAscii = Encoding.ASCII.GetString(headerBuf, 0, headerRead);
        bool isValidHeader = headerAscii.Contains("%PDF-", StringComparison.Ordinal);
        if (!isValidHeader)
        {
            return new PdfDocumentInfo(filePath, false, false, null, length);
        }

        // Scan tail (up to 1 MB) first — standard PDFs place trailer and page tree near the end.
        long tailOffset = Math.Max(0, length - TailScanBytes);
        int tailLen = (int)(length - tailOffset);
        byte[] tailBuf = new byte[tailLen];
        fs.Seek(tailOffset, SeekOrigin.Begin);
        int tailRead = await ReadExactlyUpToAsync(fs, tailBuf, ct).ConfigureAwait(false);
        string tailLatin1 = Encoding.Latin1.GetString(tailBuf, 0, tailRead);

        bool encrypted = EncryptRegex().IsMatch(tailLatin1);
        int? pageCount = ExtractMaxPageCount(tailLatin1);

        // If tail didn't cover the beginning of the file and /Count wasn't found, also check the first 64 KB.
        if (tailOffset > 0 && (!pageCount.HasValue || !encrypted))
        {
            int headLen = (int)Math.Min(HeadScanBytes, tailOffset);
            byte[] headBuf = new byte[headLen];
            fs.Seek(0, SeekOrigin.Begin);
            int headRead = await ReadExactlyUpToAsync(fs, headBuf, ct).ConfigureAwait(false);
            string headLatin1 = Encoding.Latin1.GetString(headBuf, 0, headRead);

            if (!encrypted && EncryptRegex().IsMatch(headLatin1)) encrypted = true;
            if (!pageCount.HasValue) pageCount = ExtractMaxPageCount(headLatin1);
        }

        return new PdfDocumentInfo(filePath, true, encrypted, pageCount, length);
    }

    private static async Task<int> ReadExactlyUpToAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static int? ExtractMaxPageCount(string latin1Text)
    {
        int best = 0;
        foreach (Match m in PagesCountForwardRegex().Matches(latin1Text))
        {
            if (int.TryParse(m.Groups[1].Value, out int n) && n > best) best = n;
        }
        foreach (Match m in PagesCountReverseRegex().Matches(latin1Text))
        {
            if (int.TryParse(m.Groups[1].Value, out int n) && n > best) best = n;
        }
        return best > 0 ? best : null;
    }
}
