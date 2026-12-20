using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;

namespace MeowChan;

// Track the page, including a separately hosted reader, independently of the dock's own available width.
internal sealed class WideSidebarLayout
{
    internal static readonly AttachedProperty<bool> CoveredProperty =
        AvaloniaProperty.RegisterAttached<WideSidebarLayout, Control, bool>("Covered", inherits: true);

    private readonly Control _page;
    private readonly Func<(bool Enabled, int Threshold)> _settings;
    private readonly Action _refresh;
    private readonly DeferredLayoutUpdate _update;
    private Window? _window;
    private IDisposable? _resize;
    private bool _dragging;
    private bool _wide;
    private bool _usingWideChoice;
    private bool _pendingFit;

    internal WideSidebarLayout(Control page, Func<(bool Enabled, int Threshold)> settings, Action refresh)
    {
        _page = page;
        _settings = settings;
        _refresh = refresh;
        _update = new(Evaluate);
        page.SizeChanged += (_, e) => { if (e.WidthChanged) Request(); };
        page.PropertyChanged += (_, e) =>
        {
            if (e.Property == CoveredProperty || e.Property == Visual.IsVisibleProperty) Request();
        };
        page.AddHandler(Thumb.DragStartedEvent, (_, e) =>
        {
            if (e.Source is GridSplitter) _dragging = true;
        }, handledEventsToo: true);
        page.AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            Request();
        }, handledEventsToo: true);
        page.AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(page) as Window;
            if (_window != null)
            {
                _window.PropertyChanged += WindowChanged;
                _window.Resized += WindowResized;
            }
            Request();
        };
        page.DetachedFromVisualTree += (_, _) =>
        {
            if (_window != null)
            {
                _window.PropertyChanged -= WindowChanged;
                _window.Resized -= WindowResized;
                _window = null;
            }
            _dragging = false;
            _resize?.Dispose();
            _resize = null;
        };
    }

    internal void Request() => _update.Request();

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) Request();
    }

    private void WindowResized(object? sender, WindowResizedEventArgs e)
    {
        if (e.Reason != WindowResizeReason.User) return;
        _resize?.Dispose();
        _resize = DispatcherTimer.RunOnce(() =>
        {
            _resize = null;
            Request();
        }, TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds));
    }

    // A click after a native resize can arrive before the quiet timer expires. Apply the
    // current width before saving the choice, still respecting split drags and overlays.
    internal void FinishWindowResize()
    {
        if (_resize == null) return;
        _resize.Dispose();
        _resize = null;
        Evaluate();
    }

    private bool Paused => _dragging || _resize != null || _page.GetValue(CoveredProperty)
        || _window?.WindowState == WindowState.FullScreen;

    private void Evaluate()
    {
        var (enabled, threshold) = _settings();
        if (enabled && (Paused || _page.Bounds.Width <= 0)) return;
        bool wide = WideSidebarRule.IsWide(_page.Bounds.Width, _wide, enabled, threshold);
        if (wide == _wide && !_pendingFit) return;
        _pendingFit = false;
        _wide = wide;
        _refresh();
    }

    internal bool UsesWideChoice(MediaSidebarPlacement placement, bool fitsOnSide)
    {
        bool use = WideSidebarRule.UseWideChoice(_wide, placement, fitsOnSide);
        // A splitter can make room without changing the outer page width.
        if (use && !_usingWideChoice && Paused)
        {
            _pendingFit = true;
            return false;
        }
        return _usingWideChoice = use;
    }
}
