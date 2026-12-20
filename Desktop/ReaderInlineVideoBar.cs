using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace MeowChan.Desktop;

/// <summary>
/// What the minimal video bar of the reader shows at a given width (one shared control for a post's video and the media sidebar).
/// The set is fixed: play or pause, a slim timeline, the time, mute or unmute and, only where the owner offers it, "Open in gallery".
/// Speed, repeat, A–B loop, next frame and volume belong to the gallery (their keys work in the reader, see the reader video keys).
/// Parts leave in this order when the bar gets narrow: the time first, then "Open in gallery", then the timeline, then mute; play stays.
/// All numbers are layout constants on the 8 dip grid (24 and 4 below <see cref="CompactBelow"/> keep a small portrait video usable).
/// </summary>
internal static class InlineVideoBarLayout
{
    internal const double RowHeight = WorkspaceMetrics.CompactRowHeight;
    internal const double WideButton = 32, CompactButton = 24;
    internal const double WideGap = 8, CompactGap = 4;
    /// <summary>Below this width the buttons are 24 dip with 4 dip gaps (a 9:16 video in a post is about 100 dip wide).</summary>
    internal const double CompactBelow = 160;
    /// <summary>The timeline is shown from this width on (it is as wide as what is left once the buttons are placed).</summary>
    internal const double SeekMinimum = 32;
    /// <summary>The time only shows when the timeline keeps at least this much beside it.</summary>
    internal const double SeekPreferred = 48;
    /// <summary>The names of the controls the bar may hold (the control set the tests and the smoke pin).</summary>
    internal static readonly string[] ControlNames = { "GalleryVideoPlayPause", "GalleryVideoSeek", "GalleryVideoTime", "GalleryVideoMute", "ReaderInlineVideoOpen" };

    internal readonly record struct Plan(bool Compact, double Button, double Gap, bool Mute, bool Seek, bool Open, bool Time, double SeekWidth);

    /// <summary>The parts that fit into <paramref name="width"/> dip; <paramref name="timeWidth"/> is the time text's own width.</summary>
    internal static Plan Decide(double width, double timeWidth, bool hasOpen)
    {
        if (!double.IsFinite(width)) width = 0;
        bool compact = width < CompactBelow;
        double button = compact ? CompactButton : WideButton, gap = compact ? CompactGap : WideGap;
        double used = button; // play
        bool mute = width >= used + gap + button;
        if (mute) used += gap + button;
        bool seek = mute && width >= used + gap + SeekMinimum;
        if (seek) used += gap + SeekMinimum;
        bool open = hasOpen && seek && width >= used + gap + button;
        if (open) used += gap + button;
        // What is left for the timeline once every other part has its place.
        double seekWidth = seek ? width - used + SeekMinimum : 0;
        bool time = seek && seekWidth - gap - timeWidth >= SeekPreferred;
        if (time) seekWidth -= gap + timeWidth;
        return new Plan(compact, button, gap, mute, seek, open, time, Math.Max(0, seekWidth));
    }
}

/// <summary>
/// The bar's layout: play on the left, mute (and "Open in gallery") on the right, the timeline in between taking what is left, the time
/// beside it when there is room. It is never wider than the width it is given. The time text is always measured, but arranged at zero
/// width while it does not fit, so its width is known when the bar widens again; the focusable parts are hidden, not just clipped.
/// </summary>
internal sealed class InlineVideoBarPanel : Panel
{
    private readonly Control _play, _seek, _time, _mute;
    private Control? _open;
    private readonly Extras? _extras;
    private readonly Control _seekSurface, _volumeSurface;
    private readonly Action<bool>? _compactTime;
    private double _nativeVolumeWidth;

    internal sealed record Extras(Control Seek, Control Volume, Control Speed, Control Fullscreen, Control More);

    internal double NativeVolumeWidth
    {
        get => _nativeVolumeWidth;
        set { _nativeVolumeWidth = value; InvalidateMeasure(); }
    }

    internal bool FullscreenAvailable { get; set; }
    internal bool UsesCompactTime { get; private set; }
    private double _timeWidth, _volumeWidth;
    private bool _speedShown, _fullscreenShown, _moreShown;
    private InlineVideoBarLayout.Plan _plan;

    internal InlineVideoBarPanel(Control play, Control seek, Control time, Control mute, Control? open = null,
        Extras? extras = null, Action<bool>? compactTime = null)
    {
        _play = play;
        _seek = seek;
        _time = time;
        _mute = mute;
        _extras = extras;
        _compactTime = compactTime;
        _seekSurface = extras?.Seek ?? seek;
        _volumeSurface = extras?.Volume ?? mute;
        time.ClipToBounds = true;
        Children.AddRange([play, time, _seekSurface, _volumeSurface]);
        if (extras != null) Children.AddRange([extras.Speed, extras.Fullscreen, extras.More]);
        AddOpen(open);
        Height = InlineVideoBarLayout.RowHeight;
    }

    internal void AddOpen(Control? open)
    {
        if (open == null) return;
        _open = open;
        Children.Insert(Children.Count - (_extras == null ? 0 : 1), open);
    }

    /// <summary>The parts shown at the last layout.</summary>
    internal InlineVideoBarLayout.Plan Current => _plan;
    internal Control Play => _play;
    internal Control Seek => _seek;
    internal Control Time => _time;
    internal Control Mute => _mute;
    internal Control? Open => _open;

    private static void SetVisible(Control control, bool visible) { if (control.IsVisible != visible) control.IsVisible = visible; }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 500;
        _compactTime?.Invoke(false);
        _time.Measure(new Size(double.PositiveInfinity, InlineVideoBarLayout.RowHeight));
        _timeWidth = _time.DesiredSize.Width;
        // Keep the duration whenever the full text fits beside the minimum seek track.
        UsesCompactTime = _extras != null && width < MinimumExtrasWidth + InlineVideoBarLayout.WideGap + _timeWidth;
        if (UsesCompactTime && _compactTime != null)
        {
            _compactTime(true);
            _time.Measure(new Size(double.PositiveInfinity, InlineVideoBarLayout.RowHeight));
            _timeWidth = _time.DesiredSize.Width;
        }
        _plan = PlanFor(width);
        Apply(_plan);
        _play.Measure(new Size(_plan.Button, _plan.Button));
        if (_plan.Mute) _volumeSurface.Measure(new Size(_volumeWidth, _plan.Button));
        if (_plan.Seek) _seekSurface.Measure(new Size(_plan.SeekWidth, InlineVideoBarLayout.RowHeight));
        if (_plan.Open) _open!.Measure(new Size(_plan.Button, _plan.Button));
        if (_extras is { } extras)
        {
            extras.Speed.Measure(new Size(48, _plan.Button));
            extras.Fullscreen.Measure(new Size(_plan.Button, _plan.Button));
            extras.More.Measure(new Size(_plan.Button, _plan.Button));
        }
        return new Size(width, InlineVideoBarLayout.RowHeight);
    }

    private const double SeekMinimumWithExtras = 80;
    private const double MinimumExtrasWidth = 3 * (InlineVideoBarLayout.WideButton + InlineVideoBarLayout.WideGap) + SeekMinimumWithExtras;

    private InlineVideoBarLayout.Plan PlanFor(double width)
    {
        const double button = InlineVideoBarLayout.WideButton, gap = InlineVideoBarLayout.WideGap;
        const double seekMinimum = SeekMinimumWithExtras, speed = 48;
        _volumeWidth = button;
        if (_extras == null)
        {
            var fallback = InlineVideoBarLayout.Decide(width, _timeWidth, _open != null);
            _volumeWidth = fallback.Button;
            return fallback;
        }
        _moreShown = width >= MinimumExtrasWidth;
        if (!_moreShown)
        {
            _speedShown = _fullscreenShown = false;
            var fallback = InlineVideoBarLayout.Decide(width, _timeWidth, _open != null);
            _volumeWidth = fallback.Button;
            return fallback;
        }
        double room = width - 3 * button - 3 * gap;
        bool time = room >= seekMinimum + gap + 24;
        if (time) room -= gap + Math.Min(_timeWidth, room - gap - seekMinimum);
        _speedShown = width > 400 && room >= seekMinimum + gap + speed;
        if (_speedShown) room -= gap + speed;
        _fullscreenShown = FullscreenAvailable && width > 400 && room >= seekMinimum + gap + button;
        if (_fullscreenShown) room -= gap + button;
        bool open = _open != null && width > 360 && room >= seekMinimum + gap + button;
        if (open) room -= gap + button;
        if (room >= seekMinimum + _nativeVolumeWidth)
        {
            _volumeWidth += _nativeVolumeWidth;
            room -= _nativeVolumeWidth;
        }
        return new(false, button, gap, true, true, open, time, room);
    }

    private void Apply(InlineVideoBarLayout.Plan plan)
    {
        SetVisible(_volumeSurface, plan.Mute);
        SetVisible(_seekSurface, plan.Seek);
        if (_extras is { } extras)
        {
            SetVisible(extras.Speed, _speedShown);
            SetVisible(extras.Fullscreen, _fullscreenShown);
            SetVisible(extras.More, _moreShown);
        }
        if (_open != null) SetVisible(_open, plan.Open);
        foreach (Control button in new[] { _play, _mute, _open! })
        {
            if (button == null) continue;
            button.Width = plan.Button; button.Height = plan.Button;
            if (button is TemplatedControl templated) templated.Padding = new Thickness(plan.Compact ? 2 : 4);
        }
        if (_play is TemplatedControl round) round.CornerRadius = new CornerRadius(plan.Button / 2);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var plan = PlanFor(finalSize.Width);
        if (plan != _plan) { _plan = plan; Apply(plan); }
        double height = finalSize.Height;
        double y(double size) => (height - size) / 2;
        double x = 0, right = finalSize.Width;
        _play.Arrange(new Rect(x, y(plan.Button), Math.Min(plan.Button, right), plan.Button));
        x += plan.Button + plan.Gap;

        void PlaceRight(Control control, double width)
        {
            right -= width;
            control.Arrange(new Rect(right, y(plan.Button), width, plan.Button));
            right -= plan.Gap;
        }

        if (_moreShown && _extras != null) PlaceRight(_extras.More, plan.Button);
        if (plan.Open) PlaceRight(_open!, plan.Button);
        if (_fullscreenShown && _extras != null) PlaceRight(_extras.Fullscreen, plan.Button);
        if (_speedShown && _extras != null) PlaceRight(_extras.Speed, 48);
        if (plan.Mute) PlaceRight(_volumeSurface, _volumeWidth);
        if (plan.Time)
        {
            double timeWidth = Math.Min(_timeWidth, Math.Max(0, right - x - plan.SeekWidth - plan.Gap));
            _time.Arrange(new Rect(x, y(_time.DesiredSize.Height), timeWidth, _time.DesiredSize.Height));
            x += timeWidth + plan.Gap;
        }
        else _time.Arrange(new Rect(x, y(_time.DesiredSize.Height), 0, _time.DesiredSize.Height));
        if (plan.Seek) _seekSurface.Arrange(new Rect(x, 0, Math.Max(0, right - x), height));
        return finalSize;
    }
}

/// <summary>
/// The row under a video's picture: the transport at exactly the picture frame's width (never wider), then the error line and the live
/// region at the block's width. <see cref="FrameWidth"/> is the frame's width as its owner measured it; without one (the media sidebar,
/// whose frame spans its column) the row's own width is the frame's.
/// </summary>
internal sealed class ReaderInlineVideoRow : Panel
{
    private const double Spacing = 4;
    private readonly Control _transport;
    private readonly Control[] _lines;

    internal ReaderInlineVideoRow(Control transport, params Control[] lines)
    {
        Name = "ReaderInlineVideoRow";
        _transport = transport;
        _lines = lines;
        Children.Add(transport);
        foreach (Control line in lines) Children.Add(line);
    }

    private double _frameWidth = double.NaN;

    /// <summary>The picture frame's width, or NaN to use the row's own. A new width lays the row out again (its owner measures it with an unchanged offer).</summary>
    internal double FrameWidth
    {
        get => _frameWidth;
        set
        {
            if (_frameWidth.Equals(value)) return;
            _frameWidth = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The transport's width: the frame's, but not more than the row is given.</summary>
    internal static double TransportWidth(double frameWidth, double available) =>
        double.IsFinite(frameWidth) && frameWidth > 0 ? Math.Min(frameWidth, double.IsFinite(available) ? available : frameWidth)
            : double.IsFinite(available) ? available : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        double transportWidth = TransportWidth(FrameWidth, availableSize.Width);
        double lineWidth = double.IsFinite(availableSize.Width) ? availableSize.Width : transportWidth;
        double height = 0;
        if (_transport.IsVisible)
        {
            _transport.Measure(new Size(transportWidth, double.PositiveInfinity));
            height += _transport.DesiredSize.Height;
        }
        foreach (Control line in _lines)
        {
            if (!line.IsVisible) continue;
            line.Measure(new Size(lineWidth, double.PositiveInfinity));
            if (line.DesiredSize.Height > 0 && height > 0) height += Spacing;
            height += line.DesiredSize.Height;
        }
        return new Size(Math.Max(transportWidth, lineWidth), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        double transportWidth = TransportWidth(FrameWidth, finalSize.Width);
        if (_transport.IsVisible)
        {
            _transport.Arrange(new Rect(0, y, transportWidth, _transport.DesiredSize.Height));
            y += _transport.DesiredSize.Height;
        }
        foreach (Control line in _lines)
        {
            if (!line.IsVisible) continue;
            if (line.DesiredSize.Height > 0 && y > 0) y += Spacing;
            line.Arrange(new Rect(0, y, finalSize.Width, line.DesiredSize.Height));
            y += line.DesiredSize.Height;
        }
        return finalSize;
    }
}
