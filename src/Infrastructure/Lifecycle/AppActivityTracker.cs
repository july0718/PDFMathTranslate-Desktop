namespace PDFMathTranslate.Infrastructure.Lifecycle;

/// <summary>
/// Thread-safe coordinator combining active translation jobs and active Legacy WebUI
/// session state into a single ActivityRegistry snapshot so neither signal overwrites the other
/// (12_SECURITY_AND_RECOVERY.md §1.1).
/// </summary>
public sealed class AppActivityTracker
{
    private readonly ActivityRegistry _registry;
    private readonly object _gate = new();
    private List<ActivityRegistry.ActiveJobEntry> _activeJobs = new();
    private bool _legacyWebUiActive;

    public bool IsLegacyWebUiActive
    {
        get { lock (_gate) return _legacyWebUiActive; }
    }

    public int ActiveJobCount
    {
        get { lock (_gate) return _activeJobs.Count; }
    }

    public event Action<bool>? LegacyWebUiActiveChanged;

    public AppActivityTracker(ActivityRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    public void UpdateActiveJobs(List<ActivityRegistry.ActiveJobEntry> activeJobs)
    {
        lock (_gate)
        {
            _activeJobs = activeJobs ?? new List<ActivityRegistry.ActiveJobEntry>();
            _registry.UpdateActivity(_activeJobs, _legacyWebUiActive);
        }
    }

    public void SetLegacyWebUiActive(bool active)
    {
        bool changed;
        lock (_gate)
        {
            changed = _legacyWebUiActive != active;
            _legacyWebUiActive = active;
            _registry.UpdateActivity(_activeJobs, _legacyWebUiActive);
        }
        if (changed)
        {
            LegacyWebUiActiveChanged?.Invoke(active);
        }
    }
}
