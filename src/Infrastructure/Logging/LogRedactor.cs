using System.Text.RegularExpressions;

namespace PDFMathTranslate.Infrastructure.Logging;

/// <summary>
/// Redacts registered secrets, Bearer/sk- tokens, query-string credentials, and user profile paths
/// (04_ARCHITECTURE.md §13, 12_SECURITY_AND_RECOVERY.md Part 1).
/// </summary>
public sealed class LogRedactor
{
    private readonly object _gate = new();
    private readonly List<string> _secrets = new();
    private readonly List<string> _userProfiles = new();

    private static readonly Regex BearerRegex = new(@"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
    private static readonly Regex SkKeyRegex = new(@"(?i)\bsk-[A-Za-z0-9\-_*•]{4,}", RegexOptions.Compiled);
    private static readonly Regex GoogleApiKeyRegex = new(@"\bAIza[0-9A-Za-z\-_]{20,}", RegexOptions.Compiled);
    private static readonly Regex KeyValueSecretRegex = new(@"(?i)((?:api[_-]?key|auth[_-]?key|secret[_-]?key|access[_-]?token)[""']?\s*[:=]\s*[""']?)([^\s""',}\]]{4,})", RegexOptions.Compiled);
    private static readonly Regex QuerySecretRegex = new(@"(?i)([?&](?:api[_-]?key|key|token|secret)=)([^&\s""']+)", RegexOptions.Compiled);
    private static readonly Regex WinUserBackslashRegex = new(@"(?i)[A-Za-z]:\\{1,2}Users\\{1,2}[^\\/\s""'<>|,;:\)\]]+", RegexOptions.Compiled);
    private static readonly Regex WinUserSlashRegex = new(@"(?i)[A-Za-z]:/Users/[^/\s""'<>|,;:\)\]]+", RegexOptions.Compiled);

    public LogRedactor(string? userProfileOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(userProfileOverride) && userProfileOverride.Length > 3)
        {
            _userProfiles.Add(userProfileOverride);
        }
        string osProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(osProfile) && osProfile.Length > 3 &&
            !_userProfiles.Contains(osProfile, StringComparer.OrdinalIgnoreCase))
        {
            _userProfiles.Add(osProfile);
        }
        // Sort longest first so nested overrides like C:\Users\x\...\.devenv\home redact cleanly
        _userProfiles.Sort((a, b) => b.Length.CompareTo(a.Length));
    }

    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length < 3) return;
        lock (_gate)
        {
            if (!_secrets.Contains(secret, StringComparer.Ordinal))
            {
                _secrets.Add(secret);
                _secrets.Sort((a, b) => b.Length.CompareTo(a.Length));
            }
        }
    }

    public void RegisterSecrets(IEnumerable<string?> secrets)
    {
        foreach (string? s in secrets)
        {
            RegisterSecret(s);
        }
    }

    public string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? string.Empty;
        string result = input;

        string[] snapshot;
        lock (_gate)
        {
            snapshot = _secrets.ToArray();
        }
        foreach (string secret in snapshot)
        {
            result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }

        result = BearerRegex.Replace(result, "$1[REDACTED]");
        result = SkKeyRegex.Replace(result, "sk-***");
        result = GoogleApiKeyRegex.Replace(result, "AIza***");
        result = KeyValueSecretRegex.Replace(result, "$1[REDACTED]");
        result = QuerySecretRegex.Replace(result, "$1[REDACTED]");

        foreach (string profile in _userProfiles)
        {
            result = result.Replace(profile, "<USER>", StringComparison.OrdinalIgnoreCase);
            string alt = profile.Replace('\\', '/');
            if (!string.Equals(alt, profile, StringComparison.Ordinal))
            {
                result = result.Replace(alt, "<USER>", StringComparison.OrdinalIgnoreCase);
            }
            string escaped = profile.Replace("\\", "\\\\");
            if (!string.Equals(escaped, profile, StringComparison.Ordinal))
            {
                result = result.Replace(escaped, "<USER>", StringComparison.OrdinalIgnoreCase);
            }
        }

        result = WinUserBackslashRegex.Replace(result, "<USER>");
        result = WinUserSlashRegex.Replace(result, "<USER>");

        return result;
    }
}
