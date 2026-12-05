using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;

namespace PDFMathTranslate.Infrastructure.Viewer;

public sealed record ByteRangeResult(
    bool IsRangeRequest,
    bool IsSatisfiable,
    long Start,
    long End,
    long Length,
    long TotalLength)
{
    public string ContentRangeHeader => IsSatisfiable
        ? $"bytes {Start}-{End}/{TotalLength}"
        : $"bytes */{TotalLength}";
}

/// <summary>
/// Maps 128-bit random tokens to single PDF file paths for the lifetime of a viewer session
/// (10_PDF_VIEWER_DESIGN.md §2). Never exposes parent directories; supports multiple Range
/// requests while active and returns 404 immediately after revocation.
/// </summary>
public sealed class DocumentTokenRegistry : IDisposable
{
    public const string DocumentUrlPrefix = "https://pmt-viewer.local/doc/";

    private readonly ConcurrentDictionary<string, string> _tokens = new(StringComparer.Ordinal);

    public (string Token, string DocumentUrl) Register(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path is required.", nameof(filePath));

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("PDF file does not exist.", fullPath);

        byte[] randomBytes = RandomNumberGenerator.GetBytes(16); // 128-bit cryptographically random token
        string token = Convert.ToHexString(randomBytes).ToLowerInvariant();
        _tokens[token] = fullPath;
        return (token, DocumentUrlPrefix + token);
    }

    public bool TryResolve(string? token, out string filePath)
    {
        filePath = string.Empty;
        if (!IsValidTokenFormat(token)) return false;
        return _tokens.TryGetValue(token!, out filePath!);
    }

    public bool TryResolveFromUri(string? requestUri, out string filePath)
    {
        filePath = string.Empty;
        if (string.IsNullOrWhiteSpace(requestUri)) return false;
        if (!requestUri.StartsWith(DocumentUrlPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        string remainder = requestUri[DocumentUrlPrefix.Length..];
        int qIdx = remainder.IndexOfAny(new[] { '?', '#' });
        if (qIdx >= 0) remainder = remainder[..qIdx];

        return TryResolve(remainder, out filePath);
    }

    public bool Revoke(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        return _tokens.TryRemove(token, out _);
    }

    public void RevokeAll() => _tokens.Clear();

    public void Dispose() => RevokeAll();

    public static bool IsValidTokenFormat(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 32) return false;
        foreach (char c in token)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex) return false;
        }
        return true;
    }

    public static ByteRangeResult ParseByteRange(string? rangeHeader, long totalLength)
    {
        if (totalLength <= 0)
        {
            return new ByteRangeResult(false, false, 0, 0, 0, totalLength);
        }

        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            return new ByteRangeResult(false, true, 0, totalLength - 1, totalLength, totalLength);
        }

        string trimmed = rangeHeader.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
        }

        string spec = trimmed["bytes=".Length..].Trim();
        // Only single-range requests are needed by PDF.js
        if (spec.Contains(',', StringComparison.Ordinal))
        {
            spec = spec.Split(',')[0].Trim();
        }

        int dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
        }

        string startPart = spec[..dash].Trim();
        string endPart = spec[(dash + 1)..].Trim();

        long start;
        long end;
        if (startPart.Length == 0)
        {
            // Suffix range: bytes=-500
            if (!long.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0)
            {
                return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
            }
            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
        }
        else
        {
            if (!long.TryParse(startPart, NumberStyles.None, CultureInfo.InvariantCulture, out start))
            {
                return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
            }
            if (endPart.Length == 0)
            {
                end = totalLength - 1;
            }
            else if (!long.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out end))
            {
                return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
            }
        }

        if (start >= totalLength || end < start)
        {
            return new ByteRangeResult(true, false, 0, 0, 0, totalLength);
        }

        end = Math.Min(end, totalLength - 1);
        return new ByteRangeResult(true, true, start, end, end - start + 1, totalLength);
    }

    public static Stream OpenSliceStream(string filePath, long start, long length)
    {
        var fs = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65536,
            useAsync: false);
        fs.Seek(start, SeekOrigin.Begin);
        return new BoundedReadStream(fs, length);
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _length;
        private long _position;

        public BoundedReadStream(FileStream inner, long length)
        {
            _inner = inner;
            _length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            int read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
