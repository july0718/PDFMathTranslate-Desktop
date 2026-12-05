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
    private readonly string _userProfile;

    private static readonly Regex BearerRegex = new(@"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
    private static readonly Regex SkKeyRegex = new(@"\bsk-[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled);
    private static readonly Regex QuerySecretRegex = new(@"(?i)([?&](?:api[_-]?key|key|token|secret)=)([^&\s""']+)", RegexOptions.Compiled);

    public LogRedactor(string? userProfileOverride = null)
    {
        _userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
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
        result = SkKeyRegex.Replace(result, "[REDACTED]");
        result = QuerySecretRegex.Replace(result, "$1[REDACTED]");

        if (!string.IsNullOrEmpty(_userProfile) && _userProfile.Length > 3)
        {
            result = result.Replace(_userProfile, "<USER>", StringComparison.OrdinalIgnoreCase);
            string alt = _userProfile.Replace('\\', '/');
            if (!string.Equals(alt, _userProfile, StringComparison.Ordinal))
            {
                result = result.Replace(alt, "<USER>", StringComparison.OrdinalIgnoreCase);
            }
        }

        return result;
    }
}
