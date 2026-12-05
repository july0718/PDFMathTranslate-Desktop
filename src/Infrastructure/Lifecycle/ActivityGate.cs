using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure.Lifecycle;

public sealed class ActivityGate : IActivityGate
{
    private readonly string _installRoot;
    private readonly string _userDataRoot;

    public ActivityGate(string installRoot, string userDataRoot)
    {
        _installRoot = installRoot;
        _userDataRoot = userDataRoot;
    }

    public bool IsBusy() => !EnsureIdle(out _);

    public bool EnsureIdle(out string? reason)
    {
        bool idle = ActivityRegistry.EnsureIdle(_installRoot, _userDataRoot, out string? rawReason);
        reason = rawReason;
        return idle;
    }
}
