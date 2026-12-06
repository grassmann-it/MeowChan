using System;
using Avalonia.Threading;

namespace MeowChan.Desktop;

// All opted-in Windows presentations use one dispatcher timer and one registry sample per tick.
internal sealed class WindowMaterialWindowsMonitor(Func<bool> readReduceTransparency)
{
    private DispatcherTimer? _timer;
    private Action? _refreshPresentations;

    internal bool ReduceTransparency { get; private set; }

    internal void Subscribe(Action refresh)
    {
        if (_refreshPresentations == null)
        {
            ReduceTransparency = readReduceTransparency();
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => Poll();
            _timer.Start();
        }
        _refreshPresentations += refresh;
    }

    internal void Unsubscribe(Action refresh)
    {
        _refreshPresentations -= refresh;
        if (_refreshPresentations != null) return;
        _timer?.Stop();
        _timer = null;
    }

    internal void Poll()
    {
        if (_refreshPresentations == null) return;
        ReduceTransparency = readReduceTransparency();
        _refreshPresentations.Invoke();
    }
}
