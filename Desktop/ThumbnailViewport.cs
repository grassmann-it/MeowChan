using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop;

/// <summary>A realized tile can keep the same layout viewport when its window is minimized.</summary>
internal static class ThumbnailViewport
{
    internal static void Track(Control tile, Action<bool> setVisible)
    {
        Rect? viewport = null;
        bool windowVisible = false;
        void Update() => setVisible(windowVisible && tile.IsEffectivelyVisible
            && viewport is { } area && new Rect(tile.Bounds.Size).Intersects(area));

        tile.EffectiveViewportChanged += (_, e) => { viewport = e.EffectiveViewport; Update(); };
        tile.DetachedFromVisualTree += (_, _) => viewport = null;
        TrackWindow(tile, visible => { windowVisible = visible; Update(); });
    }

    internal static void TrackWindow(Control tile, Action<bool> setVisible)
    {
        Window? window = null;
        void Update() => setVisible(window is not { IsVisible: false } && window is not { WindowState: WindowState.Minimized });

        void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Visual.IsVisibleProperty || change.Property == Window.WindowStateProperty) Update();
        }

        tile.AttachedToVisualTree += (_, _) =>
        {
            window = TopLevel.GetTopLevel(tile) as Window;
            if (window != null) window.PropertyChanged += WindowChanged;
            Update();
        };
        tile.DetachedFromVisualTree += (_, _) =>
        {
            if (window != null) window.PropertyChanged -= WindowChanged;
            window = null;
            setVisible(false);
        };
    }
}
