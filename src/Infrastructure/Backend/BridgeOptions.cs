namespace PDFMathTranslate.Infrastructure.Backend;

public sealed record BridgeBackendOptions
{
    public string BridgeScriptPath { get; init; } = string.Empty;
    public string BridgeVersion { get; init; } = "2.0.0";
    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan FirstRunOfflineAssetHelloTimeout { get; init; } = TimeSpan.FromSeconds(600);
    public TimeSpan StartToAcceptedTimeout { get; init; } = TimeSpan.FromSeconds(30); // F-02
    public TimeSpan EventStallTimeout { get; init; } = TimeSpan.FromMinutes(35);
    public TimeSpan CancelGraceTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public string? HomeDirectoryOverride { get; init; }
}
