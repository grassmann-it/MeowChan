using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Keeps the picture, transport and action bar mounted while laying out the dock contents.</summary>
internal sealed class MediaStageLayout : Decorator
{
    private readonly ScrollViewer _scroll;
    private readonly StageContent _content;
    private readonly PanelResizeGrip _grip = new()
    {
        Name = "MediaStagePictureGrip", Orientation = Orientation.Vertical, DrawHandleOnly = true,
        ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent, IsTabStop = true
    };
    private bool _horizontal;
    private int _pictureWidth;
    private double _dragStart;
    private double _sideOffset;
    private bool _restoringOffset, _columnsApplied;

    internal MediaStageLayout(Control picture, MediaStageBar bar, MediaInfoSections sections)
    {
        _content = new StageContent(picture, bar, sections, _grip);
        _scroll = new ScrollViewer
        {
            Name = "MediaStageScroll",
            Content = _content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BringIntoViewOnFocusChange = true,
            Focusable = false
        };
        Child = _scroll;
        _scroll.ScrollChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, _scroll) || _columnsApplied || _restoringOffset || e.OffsetDelta.Y == 0) return;
            _sideOffset = _scroll.Offset.Y;
            _content.SetMinimumOffset(_sideOffset);
        };
        _grip.ResizeStarted = () => _dragStart = picture.Bounds.Width;
        _grip.ResizeMoved = delta => SetPictureWidth(_dragStart + delta);
        _grip.ResizeCompleted = () => PictureWidthChanged?.Invoke(_pictureWidth);
        _grip.ResizeKey = key =>
        {
            if (key is not (Key.Left or Key.Right or Key.Enter)) return false;
            if (key == Key.Enter) ResetPictureWidth();
            else
            {
                SetPictureWidth(picture.Bounds.Width + (key == Key.Left ? -1 : 1) * PanelResizeGrip.KeyboardStep);
                PictureWidthChanged?.Invoke(_pictureWidth);
            }
            return true;
        };
        _grip.ResetRequested = ResetPictureWidth;
        Localize();
    }

    internal Action<int>? PictureWidthChanged { get; set; }
    internal bool Horizontal
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            InvalidateMeasure();
        }
    }

    internal int PictureWidth
    {
        get => _pictureWidth;
        set
        {
            value = MediaSectionPreferences.ClampWidth(value);
            if (_pictureWidth == value) return;
            _pictureWidth = value;
            InvalidateMeasure();
        }
    }

    internal void Localize() => _grip.SetText(Texts.T("media.sections.resize"), Texts.T("media.sections.resizeHint"));

    private void SetPictureWidth(double value) => PictureWidth = Math.Clamp((int)Math.Round(value),
        MediaSectionPreferences.PictureWidthMinimum, MediaSectionPreferences.PictureWidthMaximum);

    private void ResetPictureWidth()
    {
        PictureWidth = MediaSectionPreferences.PictureWidthDefault;
        PictureWidthChanged?.Invoke(PictureWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        bool columns = Horizontal && availableSize.Width >= DockStageMetrics.StageHorizontalMinimumWidth;
        if (_columnsApplied != columns)
        {
            _columnsApplied = columns;
            _restoringOffset = true;
            Dispatcher.UIThread.Post(() =>
            {
                _scroll.Offset = _columnsApplied ? default : new Vector(0, _sideOffset);
                _restoringOffset = false;
            }, DispatcherPriority.Loaded);
        }
        _content.Configure(availableSize, columns, PictureWidth);
        _scroll.VerticalScrollBarVisibility = columns ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Visible;
        return base.MeasureOverride(availableSize);
    }

    private sealed class StageContent : Panel
    {
        private readonly Control _picture;
        private readonly MediaStageBar _bar;
        private readonly MediaInfoSections _sections;
        private readonly PanelResizeGrip _grip;
        private Size _viewport;
        private bool _horizontal;
        private int _preferredWidth;
        private double _minimumOffset;

        internal StageContent(Control picture, MediaStageBar bar, MediaInfoSections sections, PanelResizeGrip grip)
        {
            _picture = picture;
            _bar = bar;
            _sections = sections;
            _grip = grip;
            _grip.IsVisible = false;
            Children.AddRange([picture, bar, grip, sections]);
        }

        internal void SetMinimumOffset(double offset)
        {
            if (_minimumOffset == offset) return;
            _minimumOffset = offset;
            InvalidateMeasure();
        }

        internal void Configure(Size viewport, bool horizontal, int preferredWidth)
        {
            viewport = new Size(double.IsFinite(viewport.Width) ? viewport.Width : 0,
                double.IsFinite(viewport.Height) ? viewport.Height : 0);
            if (_viewport == viewport && _horizontal == horizontal && _preferredWidth == preferredWidth) return;
            _viewport = viewport;
            _horizontal = horizontal;
            _preferredWidth = preferredWidth;
            _grip.IsVisible = horizontal;
            _sections.Horizontal = horizontal;
            InvalidateMeasure();
        }

        private (Rect Picture, Rect Bar, Rect Sections, Rect Grip) BoundsFor(double width)
        {
            double band = _bar.IsVisible ? DockStageMetrics.BandHeight : 0;
            if (!_horizontal)
            {
                double height = DockStageMetrics.StageSlotHeight(_viewport.Width, _viewport.Height);
                return (new Rect(0, 0, width, height), new Rect(0, height, width, band),
                    new Rect(0, height + band, width, 0), default);
            }
            double picture = DockStageMetrics.StagePictureWidth(width, _viewport.Height, _preferredWidth);
            double split = Math.Min(PanelResizeGrip.DockGap, Math.Max(0, width - picture));
            double left = picture + split;
            double remaining = Math.Max(0, width - left);
            return (new Rect(0, 0, picture, _viewport.Height), new Rect(left, 0, remaining, band),
                new Rect(left, band, remaining, Math.Max(0, _viewport.Height - band)),
                new Rect(picture, 0, split, _viewport.Height));
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
            var bounds = BoundsFor(width);
            _picture.Measure(bounds.Picture.Size);
            _bar.Measure(bounds.Bar.Size);
            _grip.Measure(bounds.Grip.Size);
            _sections.Measure(new Size(bounds.Sections.Width, _horizontal ? bounds.Sections.Height : double.PositiveInfinity));
            double height = _horizontal ? _viewport.Height : Math.Max(bounds.Sections.Top + _sections.DesiredSize.Height,
                _viewport.Height + _minimumOffset);
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var bounds = BoundsFor(finalSize.Width);
            _picture.Arrange(bounds.Picture);
            _bar.Arrange(bounds.Bar);
            _grip.Arrange(bounds.Grip);
            _sections.Arrange(_horizontal ? bounds.Sections :
                new Rect(bounds.Sections.Position, new Size(bounds.Sections.Width, _sections.DesiredSize.Height)));
            return finalSize;
        }
    }
}
