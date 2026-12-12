using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.Desktop;

/// <summary>One hover overlay per tile surface. The owner clears it before replacing or releasing its thumbnail.</summary>
internal sealed class TileHoverPreview
{
    internal const int DelayMilliseconds = 400;
    private const double MaximumEdge = 480;
    private const double Gap = 8;
    private const double FramePadding = 4;
    private const double FrameBorderThickness = 1;
    private const double FrameInset = FramePadding + FrameBorderThickness;

    private DispatcherTimer? _delay;
    private Canvas? _canvas;
    private Border? _frame;
    private Image? _image;
    private Panel? _picture;
    private Action<Panel>? _showMotion;
    private Action? _stopMotion;
    private MediaHoverInput? _input;
    private OverlayLayer? _layer;
    private Control? _anchor;
    private Func<Bitmap?>? _readThumbnail;
    private bool _keyboard;
    private int _delayMilliseconds = DelayMilliseconds;
    private double _maximumEdge = MaximumEdge;

    internal bool Enabled { get; private set; }
    internal Control? Viewport { get; set; }
    internal bool IsShowing => _layer != null;
    internal bool IsKeyboardPreview => _keyboard && IsShowing;
    // The values Configure(bool, int, int) accepted after clamping (tests and shell introspection).
    internal int ConfiguredDelayMilliseconds => _delayMilliseconds;
    internal double ConfiguredMaximumEdge => _maximumEdge;

    internal void Configure(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) Clear();
    }

    /// <summary>Same switch with the profile's hover limits (f-H3); both values are clamped to their setting bounds.</summary>
    internal void Configure(bool enabled, int delayMilliseconds, int maximumEdgePixels)
    {
        _delayMilliseconds = Math.Clamp(delayMilliseconds, Config.TileHoverDelayMillisecondsMinimum, Config.TileHoverDelayMillisecondsMaximum);
        _maximumEdge = Math.Clamp(maximumEdgePixels, Config.TileHoverMaximumEdgePixelsMinimum, Config.TileHoverMaximumEdgePixelsMaximum);
        if (_delay != null) _delay.Interval = TimeSpan.FromMilliseconds(_delayMilliseconds);
        Configure(enabled);
    }

    internal void Track(Control anchor, PointerEventArgs pointer, Func<Bitmap?> readThumbnail, Func<bool>? allowsPreview = null,
        Action<Panel>? showMotion = null, Action? stopMotion = null)
    {
        if (!Enabled || _keyboard || ReferenceEquals(_anchor, anchor) || pointer.Pointer.Type != PointerType.Mouse
            || pointer.Pointer.Captured != null || !anchor.IsPointerOver || !TransientHover.WindowUsable(anchor)) return;
        Clear();
        if (readThumbnail() is null && showMotion is null) return;
        _showMotion = showMotion;
        _stopMotion = stopMotion;
        Begin(anchor, readThumbnail, allowsPreview);
        if (_delay == null)
        {
            _delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_delayMilliseconds) };
            _delay.Tick += (_, _) => Show();
        }
        _delay.Start();
    }

    internal bool ShowKeyboard(Control anchor, Func<Bitmap?> readThumbnail, Func<bool> isCurrent)
    {
        if (!isCurrent() || !TransientHover.WindowUsable(anchor) || readThumbnail() == null) return false;
        if (_keyboard && ReferenceEquals(_anchor, anchor)) return IsShowing;
        Clear();
        if (OverlayLayer.GetOverlayLayer(anchor) is not { } layer) return false;
        // Focus and pending content changes can publish ScrollChanged during layout.
        // Finish that work before installing dismissal handlers for this key press.
        layer.UpdateLayout();
        if (_anchor != null || !isCurrent() || !TransientHover.WindowUsable(anchor)) return false;
        _keyboard = true;
        Begin(anchor, readThumbnail, isCurrent);
        Show();
        return IsShowing;
    }

    private void Begin(Control anchor, Func<Bitmap?> readThumbnail, Func<bool>? allowsPreview)
    {
        EnsureOverlay();
        _anchor = anchor;
        _readThumbnail = readThumbnail;
        anchor.AddHandler(InputElement.PointerPressedEvent, OnAnchorPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        anchor.SizeChanged += OnSizeChanged;
        anchor.PointerExited += OnAnchorExited;
        TransientHover.Replace(this, anchor, over => { if (!over) Clear(); },
            extraPointer: () => IsShowing && _input!.PointerOverOrTransferring,
            allowsPreview: () => allowsPreview?.Invoke() != false && (_showMotion != null || _readThumbnail?.Invoke() != null),
            keyboard: _keyboard, interactivePreview: _frame);
    }

    internal void Clear(Control anchor)
    {
        if (ReferenceEquals(_anchor, anchor)) Clear();
    }

    internal void Clear()
    {
        _delay?.Stop();
        TransientHover.Release(this);
        if (_anchor is { } anchor)
        {
            anchor.RemoveHandler(InputElement.PointerPressedEvent, OnAnchorPressed);
            anchor.SizeChanged -= OnSizeChanged;
            anchor.PointerExited -= OnAnchorExited;
        }
        Action? stopMotion = _stopMotion;
        _showMotion = null;
        _stopMotion = null;
        stopMotion?.Invoke();
        _anchor = null;
        _readThumbnail = null;
        _keyboard = false;
        if (_layer is { } layer)
        {
            layer.SizeChanged -= OnSizeChanged;
            layer.Children.Remove(_canvas!);
            _layer = null;
        }
        if (_image != null) _image.Source = null;
    }

    private void OnAnchorPressed(object? sender, PointerPressedEventArgs args) => Clear();

    private void OnAnchorExited(object? sender, PointerEventArgs args) => _input?.AllowPointerTransfer();

    private void OnSizeChanged(object? sender, SizeChangedEventArgs args) => Clear();

    private void Show()
    {
        _delay?.Stop();
        if (_anchor is not { } anchor || TransientHover.Current(this) is not { IsCurrent: true } lease
            || OverlayLayer.GetOverlayLayer(anchor) is not { } layer)
        {
            Clear();
            return;
        }
        // Avalonia creates this layer on first access, after the window's initial layout.
        if (!layer.IsArrangeValid)
        {
            layer.UpdateLayout();
            if (!ReferenceEquals(lease, TransientHover.Current(this))) return;
            if (!lease.IsCurrent)
            {
                Clear();
                return;
            }
        }
        Bitmap? bitmap = _readThumbnail?.Invoke();
        Rect viewport = new(layer.Bounds.Size);
        if (Viewport is { } surface && surface.TranslatePoint(default, layer) is { } offset)
            viewport = viewport.Intersect(new Rect(offset, surface.Bounds.Size));
        if (anchor.TranslatePoint(default, layer) is not { } origin
            || (bitmap is null && _showMotion is null)
            || Placement(new Rect(origin, anchor.Bounds.Size), viewport, bitmap?.Size ?? anchor.Bounds.Size, _maximumEdge) is not { } area)
        {
            Clear();
            return;
        }

        _image!.Source = bitmap;
        _frame!.Width = area.Width;
        _frame.Height = area.Height;
        Canvas.SetLeft(_frame, area.X);
        Canvas.SetTop(_frame, area.Y);
        _canvas!.Width = layer.Bounds.Width;
        _canvas.Height = layer.Bounds.Height;
        layer.Children.Add(_canvas);
        _layer = layer;
        layer.SizeChanged += OnSizeChanged;
        _showMotion?.Invoke(_picture!);
    }

    private void EnsureOverlay()
    {
        if (_canvas != null) return;
        _image = new Image { Stretch = Stretch.Uniform };
        _picture = new Panel { Children = { _image } };
        _frame = new Border
        {
            Padding = new Thickness(FramePadding), BorderThickness = new Thickness(FrameBorderThickness), Child = _picture,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Card"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
        };
        _canvas = new Canvas { Name = "TileHoverPreviewOverlay", Children = { _frame } };
        AutomationProperties.SetAccessibilityView(_canvas, AccessibilityView.Raw);
        _input = new MediaHoverInput(_frame, () => _readThumbnail?.Invoke() != null ? _anchor : null, Clear);
    }

    internal void SetMotionVisible(bool visible)
    {
        if (_image is { } image) image.IsVisible = !visible;
    }

    internal static Rect? Placement(Rect anchor, Size window, Size picture) => Placement(anchor, window, picture, MaximumEdge);

    internal static Rect? Placement(Rect anchor, Rect viewport, Size picture, double maximumEdge) =>
        Placement(anchor.Translate(new Vector(-viewport.X, -viewport.Y)), viewport.Size, picture, maximumEdge)?.Translate(new Vector(viewport.X, viewport.Y));

    internal static Rect? Placement(Rect anchor, Size window, Size picture, double maximumEdge)
    {
        if (picture.Width <= 0 || picture.Height <= 0 || anchor.Width <= 0 || anchor.Height <= 0) return null;
        const double border = 2 * FrameInset;
        double edge = Math.Min(maximumEdge, 2 * Math.Max(anchor.Width, anchor.Height));
        double scale = Math.Min(edge / Math.Max(picture.Width, picture.Height),
            Math.Min((window.Width - 2 * Gap - border) / picture.Width, (window.Height - 2 * Gap - border) / picture.Height));
        if (scale <= 0) return null;

        double width = picture.Width * scale + border, height = picture.Height * scale + border;
        double x = anchor.Right + Gap, y = anchor.Center.Y - height / 2;
        if (x + width + Gap > window.Width)
        {
            x = anchor.X - Gap - width;
            if (x < Gap)
            {
                x = anchor.Center.X - width / 2;
                y = anchor.Bottom + Gap;
                if (y + height + Gap > window.Height) y = anchor.Y - Gap - height;
            }
        }
        return new Rect(Math.Clamp(x, Gap, Math.Max(Gap, window.Width - width - Gap)),
            Math.Clamp(y, Gap, Math.Max(Gap, window.Height - height - Gap)), width, height);
    }
}
