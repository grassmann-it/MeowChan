using System;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan;

// "Next check in …" (P53-PERF-3): the library sets each watch's next automatic check once per check end. Only this
// timer counts it down, and it runs only while the downloads list is on screen: minimized, hidden in the tray or on
// another page it does not tick at all.
public partial class MainWindow
{
    internal static TimeSpan NextCheckTickInterval { get; set; } = TimeSpan.FromSeconds(1);
    private DispatcherTimer? _nextCheckTimer;

    /// <summary>Whether the countdown timer is ticking (tests and diagnostics).</summary>
    internal bool NextCheckTimerRunning => _nextCheckTimer?.IsEnabled == true;

    private void UpdateNextCheckTimer()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized && _selectedPage == WorkspacePage.Downloads;
        if (!shown)
        {
            _nextCheckTimer?.Stop();
            return;
        }
        _nextCheckTimer ??= new DispatcherTimer(NextCheckTickInterval, DispatcherPriority.Background, (_, _) => RefreshNextChecks());
        if (_nextCheckTimer.IsEnabled) return;
        RefreshNextChecks(); // catch up at once after the list comes back
        _nextCheckTimer.Start();
    }

    private void RefreshNextChecks()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (ThreadRow row in _threadRows.Values) row.RefreshNextCheck(now);
    }
}
