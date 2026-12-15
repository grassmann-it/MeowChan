using System;
using System.Collections.Generic;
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

    internal bool IsIdle => _owner is null && _drain.IsCompletedSuccessfully;

    internal bool TryClaimIdle(object owner, Func<Task> retire)
    {
        if (!IsIdle) return false;
        _owner = owner;
        _retire = retire;
        return true;
    }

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
    private readonly List<Visual> _observedVisuals = [];
    private Window? _window;

    internal VideoPlaybackHost(Control control, Action<bool> changed)
    {
        _control = control;
        _changed = changed;
        control.AttachedToVisualTree += (_, _) => WatchVisuals();
        control.DetachedFromVisualTree += (_, _) =>
        {
            UnwatchVisuals();
            SetVisible(false);
        };
        WatchVisuals();
    }

    internal static bool CanPlay(Control control) =>
        control.IsAttachedToVisualTree() && control.IsEffectivelyVisible
        && (ContainingWindow(control) is not { } window || window.IsVisible && window.WindowState != WindowState.Minimized);

    // The Window can sit below a visual root that holds its decorations.
    private static Window? ContainingWindow(Control control) =>
        TopLevel.GetTopLevel(control) as Window ?? control.FindAncestorOfType<Window>();

    private bool _visible;

    private void WatchVisuals()
    {
        UnwatchVisuals();
        if (_control.IsAttachedToVisualTree())
        {
            foreach (Visual visual in _control.GetSelfAndVisualAncestors())
                _observedVisuals.Add(visual);
            _window = ContainingWindow(_control);
            if (_window != null && !_observedVisuals.Contains(_window)) _observedVisuals.Add(_window);
            foreach (Visual visual in _observedVisuals)
                visual.PropertyChanged += OnVisualChanged;
        }
        Refresh();
    }

    private void UnwatchVisuals()
    {
        foreach (Visual visual in _observedVisuals) visual.PropertyChanged -= OnVisualChanged;
        _observedVisuals.Clear();
        _window = null;
    }

    private void OnVisualChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Window.WindowStateProperty || change.Property == Visual.IsVisibleProperty) Refresh();
    }

    // IsVisible already holds its new value when the notification arrives. The
    // framework may still be propagating effective visibility through descendants.
    private void Refresh() => SetVisible(_observedVisuals.Count != 0
        && _observedVisuals.TrueForAll(static visual => visual.IsVisible)
        && _window?.WindowState != WindowState.Minimized);

    private void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _changed(visible);
    }
}
