using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Validation;

/// <summary>
/// Classifies raw engine/bridge errors using the shared error_patterns.json rule table
/// (12_SECURITY_AND_RECOVERY.md Part 2).
/// </summary>
public sealed class EngineErrorClassifier
{
    private sealed record CompiledRule(
        ErrorCode Code,
        bool Retryable,
        SuggestedAction SuggestedAction,
        HashSet<string> EngineErrorTypes,
        Regex? Pattern);

    private readonly IReadOnlyList<CompiledRule> _rules;

    public static EngineErrorClassifier Default { get; } = LoadEmbedded();

    private EngineErrorClassifier(IReadOnlyList<CompiledRule> rules)
    {
        _rules = rules;
    }

    public static EngineErrorClassifier LoadEmbedded()
    {
        Assembly asm = typeof(EngineErrorClassifier).Assembly;
        using Stream stream = asm.GetManifestResourceStream("PDFMathTranslate.Core.error_patterns.json")
            ?? throw new InvalidOperationException("Embedded error_patterns.json resource not found.");
        return LoadFromStream(stream);
    }

    public static EngineErrorClassifier LoadFromStream(Stream jsonStream)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonStream);
        var rules = new List<CompiledRule>();
        if (doc.RootElement.TryGetProperty("rules", out JsonElement rulesEl) && rulesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in rulesEl.EnumerateArray())
            {
                string codeStr = item.GetProperty("code").GetString() ?? "UNEXPECTED";
                ErrorCode code = ParseErrorCode(codeStr);
                bool retryable = !item.TryGetProperty("retryable", out JsonElement retEl) || retEl.GetBoolean();
                SuggestedAction action = SuggestedAction.None;
                if (item.TryGetProperty("suggestedAction", out JsonElement actEl) &&
                    Enum.TryParse<SuggestedAction>(actEl.GetString(), ignoreCase: true, out SuggestedAction parsedAction))
                {
                    action = parsedAction;
                }

                var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (item.TryGetProperty("engineErrorTypes", out JsonElement typesEl) && typesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement t in typesEl.EnumerateArray())
                    {
                        string? s = t.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) types.Add(s);
                    }
                }

                Regex? regex = null;
                if (item.TryGetProperty("pattern", out JsonElement patEl))
                {
                    string? pat = patEl.GetString();
                    if (!string.IsNullOrWhiteSpace(pat))
                    {
                        regex = new Regex(pat, RegexOptions.Compiled, TimeSpan.FromSeconds(1));
                    }
                }

                rules.Add(new CompiledRule(code, retryable, action, types, regex));
            }
        }
        return new EngineErrorClassifier(rules);
    }

    public TranslationError Classify(string? engineErrorType, string? message, string? detail = null, string? bridgeCode = null)
    {
        // Respect explicit bridge protocol/lifecycle codes when already specific
        if (!string.IsNullOrWhiteSpace(bridgeCode))
        {
            ErrorCode explicitCode = ParseErrorCode(bridgeCode);
            if (explicitCode != ErrorCode.Unexpected)
            {
                return BuildError(explicitCode, engineErrorType, message, detail);
            }
        }

        string combined = $"{engineErrorType ?? string.Empty}\n{message ?? string.Empty}\n{detail ?? string.Empty}";
        foreach (CompiledRule rule in _rules)
        {
            if (!string.IsNullOrWhiteSpace(engineErrorType) && rule.EngineErrorTypes.Contains(engineErrorType))
            {
                return new TranslationError(
                    rule.Code,
                    GetMessageKey(rule.Code),
                    engineErrorType,
                    BuildDetail(message, detail),
                    rule.Retryable,
                    rule.SuggestedAction);
            }
            if (rule.Pattern is not null && rule.Pattern.IsMatch(combined))
            {
                return new TranslationError(
                    rule.Code,
                    GetMessageKey(rule.Code),
                    engineErrorType,
                    BuildDetail(message, detail),
                    rule.Retryable,
                    rule.SuggestedAction);
            }
        }

        return new TranslationError(
            ErrorCode.Unexpected,
            GetMessageKey(ErrorCode.Unexpected),
            engineErrorType,
            BuildDetail(message, detail),
            Retryable: true,
            SuggestedAction.None);
    }

    public static ErrorCode ParseErrorCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ErrorCode.Unexpected;
        string normalized = raw.Trim().Replace("_", string.Empty).Replace("-", string.Empty);
        return Enum.TryParse<ErrorCode>(normalized, ignoreCase: true, out ErrorCode code)
            ? code
            : ErrorCode.Unexpected;
    }

    public static string GetMessageKey(ErrorCode code) => $"Error.{code}";

    private static TranslationError BuildError(ErrorCode code, string? engineErrorType, string? message, string? detail)
    {
        bool retryable = code switch
        {
            ErrorCode.AuthFailed => false,
            ErrorCode.EngineIncompatible => false,
            ErrorCode.InputNotFound => false,
            ErrorCode.InputNotPdf => false,
            ErrorCode.InputCorrupt => false,
            ErrorCode.InputEncrypted => false,
            ErrorCode.OptionsInvalid => false,
            ErrorCode.ProviderInvalid => false,
            ErrorCode.InvalidProviderField => false,
            ErrorCode.ArgInvalid => false,
            _ => true
        };
        SuggestedAction action = code switch
        {
            ErrorCode.AuthFailed => SuggestedAction.CheckApiKey,
            ErrorCode.RateLimited => SuggestedAction.Retry,
            ErrorCode.NetworkError => SuggestedAction.Retry,
            ErrorCode.DiskFull => SuggestedAction.FreeDiskSpace,
            ErrorCode.EngineIncompatible => SuggestedAction.OpenLegacyWebUi,
            ErrorCode.EngineNotInstalled => SuggestedAction.ReinstallEngine,
            ErrorCode.BridgeStartFailed => SuggestedAction.ReinstallEngine,
            ErrorCode.BridgeStartTimeout => SuggestedAction.Retry,
            ErrorCode.BridgeProtocolError => SuggestedAction.Retry,
            ErrorCode.BridgeCrashed => SuggestedAction.Retry,
            ErrorCode.EngineStalled => SuggestedAction.ChangeProvider,
            _ => SuggestedAction.None
        };
        return new TranslationError(code, GetMessageKey(code), engineErrorType, BuildDetail(message, detail), retryable, action);
    }

    private static string BuildDetail(string? message, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return message ?? string.Empty;
        if (string.IsNullOrWhiteSpace(message)) return detail;
        return $"{message}\n{detail}";
    }
}
