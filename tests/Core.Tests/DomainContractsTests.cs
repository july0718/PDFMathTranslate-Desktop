using System.Text.Json;
using PDFMathTranslate.Core.Domain;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

public sealed class DomainContractsTests
{
    [Fact]
    public void TranslationRequest_Secrets_AreExcludedFromJsonSerialization()
    {
        var req = new TranslationRequest(
            JobId: "20261206-040000-abcdef",
            InputPath: @"C:\docs\sample.pdf",
            WorkDir: @"C:\work\out",
            Options: new TranslationOptions(),
            Provider: new TranslationProviderConfig(
                Guid.NewGuid(),
                "OpenAI",
                new Dictionary<string, JsonElement>()),
            Secrets: new Dictionary<string, string> { ["api_key"] = "sk-super-secret-value-123456" });

        string json = JsonSerializer.Serialize(req);
        Assert.DoesNotContain("sk-super-secret-value-123456", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Secrets", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BackendCapabilities_SupportsPauseResume_DefaultsToFalse()
    {
        var caps = new BackendCapabilities(
            ProtocolVersion: 1,
            BridgeVersion: "2.0.0",
            EngineVersion: "2.10.2",
            BabeldocVersion: "0.7.1",
            Adapter: "pdf2zh_next_2_10",
            SupportsCancel: true,
            SupportsStructuredProgress: true,
            SupportsTokenUsage: true,
            SupportsGlossary: true,
            SupportsAutoGlossary: true,
            SupportsWatermarkBoth: false,
            SupportsPartSplit: true,
            SupportsTableTranslation: true);

        Assert.False(caps.SupportsPauseResume);
    }
}
