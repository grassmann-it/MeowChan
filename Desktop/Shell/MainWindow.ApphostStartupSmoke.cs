#if DEBUG
using static MeowChan.Desktop.ApphostAcceptanceAssertions;
using System;
using System.Threading.Tasks;
using MeowChan.Desktop;

namespace MeowChan;

public partial class MainWindow
{
    internal async Task CompleteApphostStartupSmokeAsync(TimeSpan dwell, ApphostStartupWatchdog watchdog,
        Action<string> mark)
    {
        mark("waiting-for-shell-ready");
        await _restoreTask;
        await Task.Yield(); // Let the native Opened call return before starting visible dwell.
        if (!_restoreCompleted || _session.State != DesktopSessionState.Ready)
            throw new InvalidOperationException("The startup session did not become ready.");
        if (!IsVisible || _isClosing)
            throw new InvalidOperationException("The startup window was not visible when verification began.");
        // Yield to the real UI dispatcher while the native window is visible.
        watchdog.StartDwell();
        mark("ready-visible-dwell");
        await Task.Delay(dwell);
        if (!IsVisible || _isClosing)
            throw new InvalidOperationException("The startup window closed before verification finished.");
        bool closed = false;
        void ObserveClosed(object? sender, EventArgs args)
        {
            closed = true;
            mark("native-window-closed");
        }

        Closed += ObserveClosed;
        try
        {
            watchdog.StartClosing();
            mark("normal-close-requested");
            await CloseApplicationAsync();
        }
        finally { Closed -= ObserveClosed; }
        if (!closed || !_allowClose || IsVisible)
            throw new InvalidOperationException("The startup window did not complete normal shutdown.");
    }
}

#endif
