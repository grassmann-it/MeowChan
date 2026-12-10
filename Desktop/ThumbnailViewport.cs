using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop;

/// <summary>
/// A realized tile can keep the same layout viewport when its window is minimized or a page host hides.
/// Observing both the owning window and the tile's visual ancestors releases thumbnail leases as soon as
/// the page or window stops being shown, so idle pixel buffers can be reclaimed while other pages are active.
/// </summary>
internal static class ThumbnailViewport
{
    internal static Action Track(Control tile, Action<bool> setVisible, bool resumeAfterInput = false)
    {
        Rect? viewport = null;
        bool hostVisible = false;
        void Update() => setVisible(hostVisible && tile.IsEffectivelyVisible
            && viewport is { } area && new Rect(tile.Bounds.Size).Intersects(area));

        EventHandler<EffectiveViewportChangedEventArgs> viewportChanged = (_, e) => { viewport = e.EffectiveViewport; Update(); };
        tile.EffectiveViewportChanged += viewportChanged;
        tile.DetachedFromVisualTree += (_, _) => viewport = null;
        TrackWindow(tile, visible => { hostVisible = visible; Update(); }, resumeAfterInput);
        return ResetViewport;

        void ResetViewport()
        {
            // A tile recycled in place can keep the same bounds even though it represents
            // a new row. Request the next viewport from layout before leasing its preview.
            viewport = null;
            Update();
            tile.EffectiveViewportChanged -= viewportChanged;
            tile.EffectiveViewportChanged += viewportChanged;
        }
    }

    internal static Action? TrackWindow(Control tile, Action<bool> setVisible, bool resumeAfterInput = false, bool removable = false)
    {
        Window? window = null;
        List<Visual> ancestors = new();
        bool attached = false;
        bool IsShown() => attached && tile.IsEffectivelyVisible
            && window is not { IsVisible: false } && window is not { WindowState: WindowState.Minimized };
        void Update() => setVisible(IsShown());
        bool resumeQueued = false;

        void QueueResume()
        {
            if (resumeQueued) return;
            resumeQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                resumeQueued = false;
                if (attached) Update();
            }, DispatcherPriority.Background);
        }

        void AncestorChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Window.WindowStateProperty)
            {
                if (resumeAfterInput && change.OldValue is WindowState.Minimized && IsShown()) QueueResume();
                else Update();
                return;
            }
            if (change.Property != Visual.IsVisibleProperty) return;
            if (change.NewValue is false) setVisible(false);
            else if (resumeAfterInput && ReferenceEquals(sender, window)) QueueResume();
            else
            {
                Update();
                Dispatcher.UIThread.Post(Update, DispatcherPriority.Loaded);
            }
        }

        void Attach()
        {
            if (attached) return;
            attached = true;
            window = TopLevel.GetTopLevel(tile) as Window;
            foreach (Visual ancestor in tile.GetSelfAndVisualAncestors())
            {
                ancestors.Add(ancestor);
                ancestor.PropertyChanged += AncestorChanged;
            }
            if (window != null && !ancestors.Contains(window))
            {
                ancestors.Add(window);
                window.PropertyChanged += AncestorChanged;
            }
            Update();
        }

        void Detach()
        {
            if (!attached) return;
            attached = false;
            foreach (Visual ancestor in ancestors) ancestor.PropertyChanged -= AncestorChanged;
            ancestors.Clear();
            window = null;
            setVisible(false);
        }

        void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Attach();
        void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Detach();

        tile.AttachedToVisualTree += OnAttached;
        tile.DetachedFromVisualTree += OnDetached;
        if (tile.IsAttachedToVisualTree()) Attach();
        return removable ? Stop : null;

        void Stop()
        {
            tile.AttachedToVisualTree -= OnAttached;
            tile.DetachedFromVisualTree -= OnDetached;
            Detach();
        }
    }
}
