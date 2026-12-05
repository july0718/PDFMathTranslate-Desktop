using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure.Persistence;

/// <summary>
/// DPAPI-encrypted secret store under userdata\secrets.dat (09_DATA_AND_SETTINGS.md §3).
/// Entropy: SHA256("PDFMathTranslate-Desktop/secrets/v1"), Scope: DataProtectionScope.CurrentUser.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    public const string EntropySeed = "PDFMathTranslate-Desktop/secrets/v1";
    private static readonly byte[] Entropy = SHA256.HashData(Encoding.UTF8.GetBytes(EntropySeed));
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _secretsPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string SecretsFilePath => _secretsPath;

    public DpapiSecretStore(string userDataRoot)
    {
        _secretsPath = Path.Combine(Path.GetFullPath(userDataRoot), "secrets.dat");
    }

    public async Task<string?> GetAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<string, string> map = await ReadMapUnsafeAsync(ct).ConfigureAwait(false);
            return map.TryGetValue(key, out string? val) ? val : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync(string key, string value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Secret key cannot be empty.", nameof(key));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<string, string> map = await ReadMapUnsafeAsync(ct).ConfigureAwait(false);
            map[key] = value;
            await WriteMapUnsafeAsync(map, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<string, string> map = await ReadMapUnsafeAsync(ct).ConfigureAwait(false);
            if (map.Remove(key))
            {
                await WriteMapUnsafeAsync(map, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> ListKeysAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<string, string> map = await ReadMapUnsafeAsync(ct).ConfigureAwait(false);
            return map.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string MaskDisplay(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return string.Empty;
        if (secret.Length <= 4) return new string('•', 8);
        return "••••••••" + secret[^4..];
    }

    private async Task<Dictionary<string, string>> ReadMapUnsafeAsync(CancellationToken ct)
    {
        if (!File.Exists(_secretsPath))
            return new Dictionary<string, string>(StringComparer.Ordinal);

        byte[] encrypted = await File.ReadAllBytesAsync(_secretsPath, ct).ConfigureAwait(false);
        if (encrypted.Length == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        byte[] plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        string json = Utf8NoBom.GetString(plaintext);
        Array.Clear(plaintext, 0, plaintext.Length);

        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private async Task WriteMapUnsafeAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        string dir = Path.GetDirectoryName(_secretsPath)!;
        Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(map);
        byte[] plaintext = Utf8NoBom.GetBytes(json);
        byte[] encrypted;
        try
        {
            encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            Array.Clear(plaintext, 0, plaintext.Length);
        }

        string tmp = _secretsPath + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(tmp, encrypted, ct).ConfigureAwait(false);
        if (File.Exists(_secretsPath))
        {
            File.Replace(tmp, _secretsPath, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tmp, _secretsPath);
        }
    }
}
