using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MeowChan.Desktop;

/// <summary>Serializes native video ownership across hosts. Admission and retirement run on the UI thread.</summary>
internal sealed class VideoPlaybackCoordinator
{
    internal static VideoPlaybackCoordinator Shared { get; } = new();

    private object? _owner;
    private Func<Task>? _retire;
    private Task _drain = Task.CompletedTask;

    internal Task Claim(object owner, Func<Task> retire)
    {
        if (ReferenceEquals(_owner, owner)) return _drain;
        Func<Task>? previous = _retire;
        _owner = owner;
        _retire = retire;
        if (previous != null) JoinDrain(previous());
        return _drain;
    }

    internal void Release(object owner, Task cleanup)
    {
        if (!ReferenceEquals(_owner, owner)) return;
        _owner = null;
        _retire = null;
        JoinDrain(cleanup);
    }

    private void JoinDrain(Task cleanup)
    {
        // A failed native stop cannot establish that the outgoing player is silent.
        if (_drain.IsCompletedSuccessfully) _drain = cleanup;
        else if (!cleanup.IsCompletedSuccessfully && !ReferenceEquals(_drain, cleanup))
            _drain = Task.WhenAll(_drain, cleanup);
    }
}

/// <summary>Reports effective visibility, including top-level minimize and visual-tree removal.</summary>
internal sealed class VideoPlaybackHost
{
    private readonly Control _control;
    private readonly Action<bool> _changed;
    private Window? _window;

    internal VideoPlaybackHost(Control control, Action<bool> changed)
    {
        _control = control;
        _changed = changed;
        control.IsEffectivelyVisibleChanged += (_, _) => Refresh();
        control.AttachedToVisualTree += (_, _) => WatchWindow();
        control.DetachedFromVisualTree += (_, _) =>
        {
            UnwatchWindow();
            SetVisible(false);
        };
        WatchWindow();
    }

    internal static bool CanPlay(Control control) =>
        control.IsAttachedToVisualTree() && control.IsEffectivelyVisible
        && (TopLevel.GetTopLevel(control) is not Window window || window.IsVisible && window.WindowState != WindowState.Minimized);

    private bool _visible;

    private void WatchWindow()
    {
        UnwatchWindow();
        _window = TopLevel.GetTopLevel(_control) as Window;
        if (_window != null) _window.PropertyChanged += OnWindowChanged;
        Refresh();
    }

    private void UnwatchWindow()
    {
        if (_window != null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Window.WindowStateProperty || change.Property == Visual.IsVisibleProperty) Refresh();
    }

    private void Refresh() => SetVisible(CanPlay(_control));

    private void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _changed(visible);
    }
}
