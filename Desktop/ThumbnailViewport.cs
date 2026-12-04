using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop;

/// <summary>A realized tile can keep the same layout viewport when its window is minimized.</summary>
internal static class ThumbnailViewport
{
    internal static void Track(Control tile, Action<bool> setVisible)
    {
        Window? window = null;
        Rect? viewport = null;
        bool attached = false;
        void Update() => setVisible(attached && tile.IsEffectivelyVisible && window is not { IsVisible: false }
            && window is not { WindowState: WindowState.Minimized }
            && viewport is { } area && new Rect(tile.Bounds.Size).Intersects(area));

        void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Visual.IsVisibleProperty || change.Property == Window.WindowStateProperty) Update();
        }

        tile.EffectiveViewportChanged += (_, e) => { viewport = e.EffectiveViewport; Update(); };
        tile.AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            window = TopLevel.GetTopLevel(tile) as Window;
            if (window != null) window.PropertyChanged += WindowChanged;
            Update();
        };
        tile.DetachedFromVisualTree += (_, _) =>
        {
            if (window != null) window.PropertyChanged -= WindowChanged;
            window = null;
            viewport = null;
            attached = false;
            Update();
        };
    }
}
