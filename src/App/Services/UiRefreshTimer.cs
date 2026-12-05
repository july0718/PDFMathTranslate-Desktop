using System.Windows.Threading;

namespace PDFMathTranslate.App.Services;

public interface IUiRefreshTimer : IDisposable
{
    event EventHandler? Tick;
    void Start();
    void Stop();
}

public sealed class WpfDispatcherRefreshTimer : IUiRefreshTimer
{
    private readonly DispatcherTimer _timer;

    public event EventHandler? Tick;

    public WpfDispatcherRefreshTimer(TimeSpan? interval = null)
    {
        _timer = new DispatcherTimer
        {
            Interval = interval ?? TimeSpan.FromMilliseconds(250)
        };
        _timer.Tick += OnTimerTick;
    }

    private void OnTimerTick(object? sender, EventArgs e) => Tick?.Invoke(this, e);
    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
    }
}
