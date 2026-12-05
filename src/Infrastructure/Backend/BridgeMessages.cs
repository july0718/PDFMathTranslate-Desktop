using System.Text.Json;
using System.Text.Json.Serialization;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Infrastructure.Backend;

internal static class BridgeJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

internal sealed record BridgeStageInfo(string? Name, double? Weight);

internal sealed record BridgeFrame(
    int V,
    string Type,
    int Seq,
    string? BridgeVersion = null,
    string? EngineVersion = null,
    string? BabeldocVersion = null,
    string? Adapter = null,
    int? Pid = null,
    JsonElement? Capabilities = null,
    string? JobId = null,
    List<BridgeStageInfo>? Stages = null,
    string? Stage = null,
    int? StageCurrent = null,
    int? StageTotal = null,
    double? Overall = null,
    int? PartIndex = null,
    int? TotalParts = null,
    string? Level = null,
    string? Message = null,
    string? Code = null,
    string? EngineErrorType = null,
    string? Detail = null,
    bool? Retryable = null,
    string? Mono = null,
    string? Dual = null,
    string? MonoNoWatermark = null,
    string? DualNoWatermark = null,
    string? AutoGlossary = null,
    double? TotalSeconds = null,
    double? PeakMemory = null,
    JsonElement? TokenUsage = null,
    int? ExitCode = null,
    string? Outcome = null,
    bool? Ok = null,
    double? Seconds = null,
    JsonElement? Providers = null,
    JsonElement? OptionFields = null,
    string? SourcePath = null,
    string? LangIn = null,
    string? LangOut = null,
    int? Qps = null,
    string? SelectedService = null,
    Dictionary<string, JsonElement>? NonSecretFields = null,
    List<string>? SecretFieldNames = null,
    Dictionary<string, string>? ConsentedSecrets = null);

internal static class BridgeFrameMapper
{
    public static BackendCapabilities ParseCapabilities(BridgeFrame hello)
    {
        bool supportsCancel = true;
        bool supportsProgress = true;
        bool supportsTokenUsage = true;
        bool supportsGlossary = true;
        bool supportsAutoGlossary = true;
        bool supportsWatermarkBoth = false;
        bool supportsPartSplit = true;
        bool supportsTableTranslation = true;
        bool supportsPauseResume = false;
        var warnings = new List<string>();
        var optionFields = new List<OptionFieldSchema>();

        if (hello.Capabilities is JsonElement caps && caps.ValueKind == JsonValueKind.Object)
        {
            supportsCancel = GetBool(caps, "supportsCancel", true);
            supportsProgress = GetBool(caps, "supportsStructuredProgress", true);
            supportsTokenUsage = GetBool(caps, "supportsTokenUsage", true);
            supportsGlossary = GetBool(caps, "supportsGlossary", true);
            supportsAutoGlossary = GetBool(caps, "supportsAutoGlossary", true);
            supportsWatermarkBoth = GetBool(caps, "supportsWatermarkBoth", false);
            supportsPartSplit = GetBool(caps, "supportsPartSplit", true);
            supportsTableTranslation = GetBool(caps, "supportsTableTranslation", true);
            supportsPauseResume = GetBool(caps, "supportsPauseResume", false);

            if (caps.TryGetProperty("warnings", out JsonElement wEl) && wEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in wEl.EnumerateArray())
                {
                    string? s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) warnings.Add(s);
                }
            }

            if (caps.TryGetProperty("optionFields", out JsonElement ofEl) && ofEl.ValueKind == JsonValueKind.Array)
            {
                optionFields.AddRange(ParseOptionFields(ofEl));
            }
        }

        return new BackendCapabilities(
            ProtocolVersion: hello.V,
            BridgeVersion: hello.BridgeVersion ?? string.Empty,
            EngineVersion: hello.EngineVersion ?? string.Empty,
            BabeldocVersion: hello.BabeldocVersion ?? string.Empty,
            Adapter: hello.Adapter ?? string.Empty,
            SupportsCancel: supportsCancel,
            SupportsStructuredProgress: supportsProgress,
            SupportsTokenUsage: supportsTokenUsage,
            SupportsGlossary: supportsGlossary,
            SupportsAutoGlossary: supportsAutoGlossary,
            SupportsWatermarkBoth: supportsWatermarkBoth,
            SupportsPartSplit: supportsPartSplit,
            SupportsTableTranslation: supportsTableTranslation,
            SupportsPauseResume: supportsPauseResume,
            Languages: null,
            OptionFields: optionFields,
            Warnings: warnings);
    }

    public static IReadOnlyList<OptionFieldSchema> ParseOptionFields(JsonElement arrayEl)
    {
        var list = new List<OptionFieldSchema>();
        if (arrayEl.ValueKind != JsonValueKind.Array) return list;
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string section = item.TryGetProperty("section", out JsonElement s) ? s.GetString() ?? "" : "";
            string name = item.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
            string type = item.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? "str" : "str";
            JsonElement? defVal = item.TryGetProperty("defaultValue", out JsonElement dv) ? dv.Clone() : null;
            string? desc = item.TryGetProperty("description", out JsonElement d) ? d.GetString() : null;
            list.Add(new OptionFieldSchema(section, name, type, defVal, desc));
        }
        return list;
    }

    public static ProviderSchema ParseProviderSchema(BridgeFrame describeFrame)
    {
        var providers = new List<ProviderEntrySchema>();
        if (describeFrame.Providers is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in arr.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                string engineType = p.TryGetProperty("engineType", out JsonElement et) ? et.GetString() ?? "" : "";
                string displayName = p.TryGetProperty("displayName", out JsonElement dn) ? dn.GetString() ?? engineType : engineType;
                var fields = new List<ProviderFieldSchema>();
                if (p.TryGetProperty("fields", out JsonElement fArr) && fArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement f in fArr.EnumerateArray())
                    {
                        if (f.ValueKind != JsonValueKind.Object) continue;
                        string fname = f.TryGetProperty("name", out JsonElement fn) ? fn.GetString() ?? "" : "";
                        string ftype = f.TryGetProperty("type", out JsonElement ft) ? ft.GetString() ?? "str" : "str";
                        bool req = GetBool(f, "required", false);
                        bool sec = GetBool(f, "isSecret", false);
                        JsonElement? defVal = f.TryGetProperty("defaultValue", out JsonElement dv) ? dv.Clone() : null;
                        string? desc = f.TryGetProperty("description", out JsonElement d) ? d.GetString() : null;
                        fields.Add(new ProviderFieldSchema(fname, ftype, req, sec, defVal, desc));
                    }
                }
                providers.Add(new ProviderEntrySchema(engineType, displayName, fields));
            }
        }
        return new ProviderSchema(describeFrame.EngineVersion ?? string.Empty, providers);
    }

    public static TokenUsage? ParseTokenUsage(JsonElement? el)
    {
        if (el is not JsonElement root || root.ValueKind != JsonValueKind.Object) return null;
        TokenUsageDetail? main = ParseDetail(root, "main");
        TokenUsageDetail? term = ParseDetail(root, "term");
        return (main is null && term is null) ? null : new TokenUsage(main, term);

        static TokenUsageDetail? ParseDetail(JsonElement obj, string prop)
        {
            if (!obj.TryGetProperty(prop, out JsonElement d) || d.ValueKind != JsonValueKind.Object) return null;
            return new TokenUsageDetail(
                GetLong(d, "total"),
                GetLong(d, "prompt"),
                GetLong(d, "completion"),
                GetLong(d, "cacheHitPrompt"));
        }

        static long GetLong(JsonElement obj, string prop)
            => obj.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;
    }

    private static bool GetBool(JsonElement obj, string name, bool fallback)
        => obj.TryGetProperty(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean()
            : fallback;
}
