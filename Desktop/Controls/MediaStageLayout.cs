using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Keeps the picture, transport and action bar mounted while laying out the dock contents.</summary>
internal sealed class MediaStageLayout : Panel
{
    private readonly MediaInfoSections _sections;
    private readonly Control _picture;
    private readonly MediaStageBar _bar;
    private readonly PanelResizeGrip _grip = new()
    {
        Name = "MediaStagePictureGrip", Orientation = Orientation.Vertical, DrawHandleOnly = true,
        ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent, IsTabStop = true
    };
    private bool _horizontal;
    private int _pictureWidth;
    private double _dragStart;

    internal MediaStageLayout(Control picture, MediaStageBar bar, MediaInfoSections sections)
    {
        _picture = picture;
        _bar = bar;
        _sections = sections;
        _grip.IsVisible = false;
        Children.AddRange([picture, bar, _grip, sections]);
        foreach (MediaInfoSection section in sections.Sections)
            section.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) InvalidateMeasure();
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

    private (Rect Picture, Rect Bar, Rect Sections, Rect Grip) BoundsFor(Size size)
    {
        double band = _bar.IsVisible ? DockStageMetrics.BandHeight : 0;
        double height = DockStageMetrics.StageSlotHeight(size.Height, band);
        if (!_sections.Horizontal)
        {
            double info = _sections.IsVisible ? Math.Round(height * 0.4) : 0;
            height -= info;
            return (new Rect(0, 0, size.Width, height), new Rect(0, height, size.Width, band),
                new Rect(0, height + band, size.Width, info), default);
        }
        double picture = DockStageMetrics.StagePictureWidth(size.Width, height, PictureWidth);
        double split = Math.Min(PanelResizeGrip.DockGap, Math.Max(0, size.Width - picture));
        double left = picture + split;
        return (new Rect(0, 0, picture, height), new Rect(0, height, picture, band),
            new Rect(left, 0, Math.Max(0, size.Width - left), size.Height),
            new Rect(picture, 0, split, size.Height));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
        _sections.IsVisible = _sections.Sections.Any(section => section.IsVisible);
        _grip.IsVisible = _sections.Horizontal = _sections.IsVisible && Horizontal
            && size.Width >= DockStageMetrics.StageHorizontalMinimumWidth;
        var bounds = BoundsFor(size);
        _picture.Measure(bounds.Picture.Size);
        _bar.Measure(bounds.Bar.Size);
        _grip.Measure(bounds.Grip.Size);
        _sections.Measure(bounds.Sections.Size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var bounds = BoundsFor(finalSize);
        _picture.Arrange(bounds.Picture);
        _bar.Arrange(bounds.Bar);
        _grip.Arrange(bounds.Grip);
        _sections.Arrange(bounds.Sections);
        return finalSize;
    }
}
