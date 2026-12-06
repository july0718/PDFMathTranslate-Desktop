using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Core.Services;

public sealed record ProgressEstimate(
    double RawOverall,
    double DisplayOverall,
    TimeSpan? EstimatedRemaining,
    string EtaDisplay);

/// <summary>
/// Monotonic progress normalizer and 60-second sliding-window ETA estimator (07 §5).
/// Uses IClock strictly so unit tests (UT-PR-01) are 100% deterministic without wall-clock sleeps.
/// </summary>
public sealed class ProgressEstimator
{
    private static readonly TimeSpan WindowDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StallThreshold = TimeSpan.FromMinutes(3);

    private readonly IClock _clock;
    private readonly Queue<(DateTimeOffset Time, double Overall)> _window = new();
    private double _maxDisplayOverall;
    private DateTimeOffset? _lastIncreaseTime;

    public ProgressEstimator(IClock clock)
    {
        _clock = clock;
    }

    public ProgressEstimate Update(double rawOverall)
    {
        DateTimeOffset now = _clock.UtcNow;
        double clampedRaw = Math.Clamp(rawOverall, 0.0, 100.0);
        double display = Math.Max(_maxDisplayOverall, clampedRaw);

        if (!_lastIncreaseTime.HasValue || display > _maxDisplayOverall + 1e-6)
        {
            _lastIncreaseTime = now;
        }
        _maxDisplayOverall = display;

        _window.Enqueue((now, display));
        while (_window.Count > 2 && now - _window.Peek().Time > WindowDuration)
        {
            _window.Dequeue();
        }

        if (display >= 100.0)
        {
            return new ProgressEstimate(clampedRaw, 100.0, TimeSpan.Zero, "0분");
        }

        if (_lastIncreaseTime.HasValue && now - _lastIncreaseTime.Value >= StallThreshold)
        {
            return new ProgressEstimate(clampedRaw, display, null, "계산 중");
        }

        if (_window.Count < 2)
        {
            return new ProgressEstimate(clampedRaw, display, null, "계산 중");
        }

        (DateTimeOffset oldestTime, double oldestOverall) = _window.Peek();
        double dtSec = (now - oldestTime).TotalSeconds;
        double delta = display - oldestOverall;
        if (dtSec < 1.0 || delta <= 0.01)
        {
            return new ProgressEstimate(clampedRaw, display, null, "계산 중");
        }

        double ratePerSec = delta / dtSec;
        double remainingSec = (100.0 - display) / ratePerSec;
        TimeSpan eta = TimeSpan.FromSeconds(Math.Min(remainingSec, TimeSpan.FromHours(99).TotalSeconds));
        return new ProgressEstimate(clampedRaw, display, eta, FormatEta(eta));
    }

    public static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalSeconds < 60) return $"약 {Math.Max(1, (int)Math.Ceiling(eta.TotalSeconds))}초";
        if (eta.TotalMinutes < 60) return $"약 {(int)Math.Ceiling(eta.TotalMinutes)}분";
        return $"약 {(int)eta.TotalHours}시간 {eta.Minutes}분";
    }
}
