using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Backend;

/// <summary>
/// Manages BOM-free UTF-8 JSON Lines stdin (F-01), async stdout reading, and redacted stderr logging.
/// </summary>
internal sealed class JsonLinesChannel : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly StreamWriter _stdinWriter;
    private readonly StreamReader _stdoutReader;
    private readonly StreamReader _stderrReader;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly LogRedactor _redactor;
    private readonly List<string> _stderrTail = new();
    private readonly object _stderrGate = new();
    private readonly Task _stderrPumpTask;
    private bool _disposed;

    public JsonLinesChannel(
        SafeFileHandle stdinWrite,
        SafeFileHandle stdoutRead,
        SafeFileHandle stderrRead,
        LogRedactor redactor,
        string? stderrLogFile = null)
    {
        _redactor = redactor;
        // F-01: Write stdin strictly as UTF-8 without BOM.
        _stdinWriter = new StreamWriter(new FileStream(stdinWrite, FileAccess.Write, 4096, isAsync: false), Utf8NoBom)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        _stdoutReader = new StreamReader(new FileStream(stdoutRead, FileAccess.Read, 4096, isAsync: false), Utf8NoBom);
        _stderrReader = new StreamReader(new FileStream(stderrRead, FileAccess.Read, 4096, isAsync: false), Utf8NoBom);
        _stderrPumpTask = Task.Run(() => PumpStderrAsync(stderrLogFile));
    }

    public async Task WriteJsonAsync(object payload, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(payload, BridgeJson.Options);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task WriteRawLineAsync(string rawLine, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter.WriteLineAsync(rawLine.AsMemory(), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<string?> ReadLineAsync(CancellationToken ct)
        => _stdoutReader.ReadLineAsync(ct).AsTask();

    public string GetStderrTail(int maxLines = 20)
    {
        lock (_stderrGate)
        {
            int skip = Math.Max(0, _stderrTail.Count - maxLines);
            return string.Join(Environment.NewLine, _stderrTail.Skip(skip));
        }
    }

    public async Task WaitForStderrDrainAsync(TimeSpan timeout)
    {
        try
        {
            await _stderrPumpTask.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch
        {
            // Best effort drain.
        }
    }

    private async Task PumpStderrAsync(string? stderrLogFile)
    {
        StreamWriter? logWriter = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(stderrLogFile))
            {
                string? dir = Path.GetDirectoryName(stderrLogFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                logWriter = new StreamWriter(
                    new FileStream(stderrLogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                    Utf8NoBom)
                {
                    AutoFlush = true
                };
            }

            while (true)
            {
                string? line = await _stderrReader.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                string safe = _redactor.Redact(line);
                lock (_stderrGate)
                {
                    if (_stderrTail.Count >= 100) _stderrTail.RemoveAt(0);
                    _stderrTail.Add(safe);
                }
                if (logWriter is not null)
                {
                    await logWriter.WriteLineAsync(safe).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Pipe closed or shutdown.
        }
        finally
        {
            logWriter?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stdinWriter.Dispose(); } catch { }
        try { _stdoutReader.Dispose(); } catch { }
        try { _stderrReader.Dispose(); } catch { }
        _writeLock.Dispose();
    }
}
