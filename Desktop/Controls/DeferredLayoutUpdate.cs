using System;
using Avalonia.Threading;

namespace MeowChan.Desktop.Controls;

/// <summary>Coalesces UI-thread layout notifications until the current measure and arrange have returned.</summary>
internal sealed class DeferredLayoutUpdate(Action update)
{
    private bool _queued;

    internal void Request()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            update();
        }, DispatcherPriority.Background);
    }
}
