namespace PDFMathTranslate.Core.Domain;

/// <summary>
/// Normalized application and backend error codes (12_SECURITY_AND_RECOVERY.md Part 2).
/// </summary>
public enum ErrorCode
{
    EngineNotInstalled,
    EngineIncompatible,
    BridgeStartFailed,
    BridgeStartTimeout,
    BridgeProtocolError,
    BridgeCrashed,
    EngineStalled,
    PortInUse,
    LegacyServerStartFailed,
    AuthFailed,
    RateLimited,
    NetworkError,
    InputNotFound,
    InputNotPdf,
    InputCorrupt,
    InputEncrypted,
    OutputNotProduced,
    OutputMoveFailed,
    DiskFull,
    CancelledByUser,
    Interrupted,
    AppUpdateFailed,
    RuntimeProvisionFailed,
    EngineUpdateFailed,
    ActivityBusy,
    OptionsInvalid,
    ProviderInvalid,
    InvalidProviderField,
    ArgInvalid,
    Unexpected
}

public enum SuggestedAction
{
    None,
    Retry,
    CheckApiKey,
    ChangeProvider,
    FreeDiskSpace,
    OpenLegacyWebUi,
    ReinstallEngine
}
