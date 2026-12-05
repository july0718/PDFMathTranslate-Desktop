namespace PDFMathTranslate.Core.Services;

public enum RateLimitMode
{
    Rpm,
    ConcurrentThreads,
    Custom
}

public sealed record RateLimitCalculation(int Qps, int PoolMaxWorkers);

/// <summary>
/// Computes effective QPS and pool_max_workers matching upstream pdf2zh_next/gui.py formulas
/// (06_FEATURE_MAPPING.md §1, UT-OPT-03).
/// </summary>
public static class RateLimitCalculator
{
    public const int MaxPoolWorkers = 1000;

    public static RateLimitCalculation Calculate(
        RateLimitMode mode,
        int rpm = 240,
        int concurrentThreads = 4,
        int customQps = 4,
        int customPoolMaxWorkers = 40)
    {
        switch (mode)
        {
            case RateLimitMode.Rpm:
            {
                int qps = Math.Max(1, rpm / 60);
                int pool = Math.Min(MaxPoolWorkers, qps * 10);
                return new RateLimitCalculation(qps, pool);
            }
            case RateLimitMode.ConcurrentThreads:
            {
                int threads = Math.Clamp(concurrentThreads, 1, MaxPoolWorkers);
                return new RateLimitCalculation(threads, threads);
            }
            case RateLimitMode.Custom:
            default:
            {
                int qps = Math.Max(1, customQps);
                int pool = Math.Clamp(customPoolMaxWorkers, 1, MaxPoolWorkers);
                return new RateLimitCalculation(qps, pool);
            }
        }
    }
}
