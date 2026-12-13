using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Keeps the picture, transport and action bar mounted while laying out the dock contents.</summary>
internal sealed class MediaStageLayout : Panel
{
    private readonly MediaInfoSections? _sections;
    private readonly Control _picture;
    private readonly MediaStageBar _bar;
    private readonly bool _horizontalInfo;
    private readonly PanelResizeGrip _grip = new()
    {
        Name = "MediaStagePictureGrip", Orientation = Orientation.Vertical, DrawHandleOnly = true,
        ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent, IsTabStop = true
    };
    private bool _horizontal;
    private int _pictureWidth;
    private double _dragStart, _sideAspect, _editorHeight, _sideHeadersHeight;
    private double? _pictureAspect;
    private double _lastSideDockPicture;
    internal Func<double?>? PictureAspect { get; set; }
    internal Func<bool>? TransportVisible { get; set; }
    internal Control? SideEditor { get; set; }

    private MediaTagDock? _tagDock;
    private Func<MediaTagDockPreferences>? _tagDockPreferences;
    private Func<bool?>? _tagDockChoice;
    private Func<bool>? _tagDockAvailable;
    private bool _inlineWhenRoomAllows;
    private Action<double>? _tagDockPlanChanged;
    private (Rect Picture, Rect Bar, Rect Sections, Rect Dock)? _sideTagBounds;
    private bool? _tagDockFit;
    private double _tagDockFitWidth, _tagDockFitHeight;
    internal bool CanOpenTagDock { get; private set; }
    internal double TagDockEditorRoom { get; private set; }

    internal void AttachTagDock(MediaTagDock dock, Func<MediaTagDockPreferences> preferences, Func<bool?> choice,
        Func<bool> available, Action<double> planChanged, bool inlineWhenRoomAllows = false)
    {
        _tagDock = dock;
        _tagDockPreferences = preferences;
        _tagDockChoice = choice;
        _tagDockAvailable = available;
        _tagDockPlanChanged = planChanged;
        _inlineWhenRoomAllows = inlineWhenRoomAllows;
        Children.Add(dock);
    }

    internal void ResetTagDockFit()
    {
        _tagDockFit = null;
        InvalidateMeasure();
    }

    private bool MeasureTagDock(Size size)
    {
        if (_tagDock is not { } dock || _sections is not { } sections || Horizontal || Obscured || Protected || Loading || !_bar.IsVisible)
        {
            if (_tagDock != null)
            {
                _tagDock.SetExpanded(false);
                _tagDock.IsVisible = false;
            }
            _sideTagBounds = null;
            CanOpenTagDock = false;
            return false;
        }
        MediaTagDockPreferences prefs = _tagDockPreferences!();
        bool info = sections.SideInfoVisible;
        bool? choice = _tagDockChoice!();
        bool writable = _tagDockAvailable!();
        bool wasExpanded = dock.Expanded;
        double band = _bar.IsVisible ? DockStageMetrics.BandHeight : 0;
        double free = Math.Max(0, size.Height - band);
        double heads = info ? sections.MeasureHeaders(size.Width, out _) : 0;
        double header = dock.MeasureHeader(size.Width);
        CanOpenTagDock = free >= prefs.MinimumStage + heads + header + prefs.InlineHeight;
        bool manual = (choice == true || _inlineWhenRoomAllows) && writable;
        if (manual && !CanOpenTagDock && (!wasExpanded || _inlineWhenRoomAllows)) manual = false;
        bool shown = info || manual;
        dock.IsVisible = shown;
        if (!shown)
        {
            dock.SetExpanded(false);
            _sideTagBounds = null;
            return false;
        }

        double pictureRoom = Math.Max(0, free - heads - header);
        double picture = (sections.UsingAutomatic && prefs.FillFreeSpace || !info)
            ? _pictureAspect is > 0 ? Math.Min(pictureRoom, Math.Ceiling(size.Width / _pictureAspect.Value)) : pictureRoom
            : _sideAspect > 0 ? DockStageMetrics.SidePictureHeight(size.Width, pictureRoom, _sideAspect)
            : DockStageMetrics.InfoSlotHeight(pictureRoom);
        double forced = sections.UsingAutomatic ? sections.MeasureForcedBodies(size.Width) : 0;
        if (info && _pictureAspect is > 0)
        {
            double reserve = Math.Max(0, 60 + 76 - heads) + (manual ? prefs.InlineHeight : 0);
            picture = _lastSideDockPicture = DockStageMetrics.MediaDockPictureHeight(size.Width, _pictureAspect.Value,
                Math.Max(Math.Min(prefs.MinimumStage, pictureRoom), pictureRoom - reserve), _lastSideDockPicture);
        }
        double budget = Math.Max(0, pictureRoom - picture - forced);
        bool auto = choice == null && info && sections.UsingAutomatic && prefs.FillFreeSpace
            && writable && _pictureAspect is > 0;
        bool resizing = _tagDockFitWidth != size.Width || _tagDockFitHeight != size.Height;
        double threshold = prefs.InlineHeight + (resizing && _tagDockFit == false ? prefs.ReopenMargin : 0);
        bool fits = budget >= threshold;
        bool expanded = manual || auto && fits || wasExpanded && writable && choice != false && dock.EditorHost.IsKeyboardFocusWithin;
        _tagDockFit = auto ? fits : null;
        _tagDockFitWidth = size.Width;
        _tagDockFitHeight = size.Height;
        if (expanded && (manual || dock.EditorHost.IsKeyboardFocusWithin) && budget < prefs.InlineHeight)
        {
            picture = Math.Min(picture, Math.Max(Math.Min(prefs.MinimumStage, pictureRoom), pictureRoom - prefs.InlineHeight));
        }

        dock.SetExpanded(expanded);
        header = dock.MeasureHeader(size.Width);
        double details = Math.Max(0, free - picture);
        double reserved = expanded ? Math.Min(Math.Max(0, details - header - heads), prefs.InlineHeight) : 0;
        Size sectionSlot = new(size.Width, Math.Max(0, details - header - reserved));
        sections.FitAutomaticSections(sectionSlot, info, prefs.FillFreeSpace ? prefs : null);
        sections.Measure(sectionSlot);
        double sectionHeight = Math.Min(sectionSlot.Height, sections.DesiredSize.Height);
        double dockRoom = Math.Max(0, details - sectionHeight);
        double editorRoom = expanded ? Math.Max(0, dockRoom - header) : 0;
        dock.Measure(new Size(size.Width, dockRoom));
        _sideTagBounds = (new Rect(0, 0, size.Width, picture), new Rect(0, picture, size.Width, band),
            new Rect(0, picture + band, size.Width, sectionHeight),
            new Rect(0, size.Height - Math.Min(dockRoom, dock.DesiredSize.Height), size.Width, Math.Min(dockRoom, dock.DesiredSize.Height)));
        if (wasExpanded != expanded || TagDockEditorRoom != editorRoom)
        {
            TagDockEditorRoom = editorRoom;
            _tagDockPlanChanged?.Invoke(editorRoom);
        }
        return true;
    }

    internal MediaStageLayout(Control picture, MediaStageBar bar, MediaInfoSections? sections = null, bool horizontalInfo = false)
    {
        _picture = picture;
        _bar = bar;
        _sections = sections;
        _horizontalInfo = horizontalInfo;
        _grip.IsVisible = false;
        Children.AddRange([picture, _overlayBackground, bar, _grip]);
        if (sections != null)
        {
            Children.Add(sections);
            sections.PresentationChanged += InvalidateMeasure;
            sections.PointerEntered += (_, _) => UpdateOverlay();
            sections.PointerExited += (_, _) => UpdateOverlay();
            foreach (MediaInfoSection section in sections.Sections)
                section.PropertyChanged += (_, e) =>
                {
                    if (e.Property == IsVisibleProperty) InvalidateMeasure();
                };
        }
        PointerEntered += (_, _) => UpdateOverlay();
        PointerExited += (_, _) => UpdateOverlay();
        bar.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty) UpdateOverlay();
        };
        _grip.ResizeStarted = () => _dragStart = picture.Bounds.Width;
        _grip.ResizeMoved = delta => SetPictureWidth(_dragStart + delta);
        _grip.ResizeCompleted = () => PictureWidthChanged?.Invoke(_pictureWidth);
        _grip.ResizeKey = key =>
        {
            if (key == Key.Enter)
            {
                ResetPictureWidth();
                return true;
            }
            double? width = key switch
            {
                Key.Left => picture.Bounds.Width - PanelResizeGrip.KeyboardStep,
                Key.Right => picture.Bounds.Width + PanelResizeGrip.KeyboardStep,
                Key.Home => MediaSectionPreferences.PictureWidthMinimum,
                Key.End => Bounds.Width - DockStageMetrics.InfoColumnMinimum - PanelResizeGrip.DockGap,
                _ => null
            };
            if (width is not { } target) return false;
            SetPictureWidth(target);
            PictureWidthChanged?.Invoke(_pictureWidth);
            return true;
        };
        _grip.ResetRequested = ResetPictureWidth;
        Localize();
    }

    internal MediaInfoSections Sections => _sections!;
    private readonly Border _overlayBackground = new()
    {
        Opacity = 0.8, IsHitTestVisible = false, IsVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0")
    };
    private bool _overlay, _obscured = true, _protected, _loading;
    internal bool IsOverlay => _overlay;
    internal bool SideOnlySections { get; init; }
    internal bool HorizontalInfoAvailable { get; private set; }
    internal bool InfoChecked => _sections != null && (_horizontalInfo && Horizontal
        ? _sections.InfoVisible && HorizontalInfoAvailable
        : _sections.InfoVisible);
    internal bool Obscured
    {
        get => _obscured;
        set
        {
            if (_obscured == value) return;
            _obscured = value;
            if (value)
            {
                _pictureAspect = null;
                _sideAspect = 0;
                HorizontalInfoAvailable = false;
            }
            SyncSectionsSlotMode();
            UpdateOverlay();
            InvalidateMeasure();
        }
    }

    internal bool Protected
    {
        get => _protected;
        set
        {
            if (_protected == value) return;
            _protected = value;
            if (value)
            {
                _pictureAspect = null;
                _sideAspect = 0;
                HorizontalInfoAvailable = false;
            }
            SyncSectionsSlotMode();
            InvalidateMeasure();
        }
    }

    internal bool Loading
    {
        get => _loading;
        set
        {
            if (_loading == value) return;
            _loading = value;
            SyncSectionsSlotMode();
        }
    }

    private void SyncSectionsSlotMode() =>
        _sections?.SetSlotMode(keepSlots: _sections.Horizontal && _horizontalInfo && !_obscured,
            isProtected: _protected, isLoading: _loading && !_obscured && !_protected);

    internal void UpdateOverlay()
    {
        // Opacity preserves the tab sequence even when the pointer leaves the dock.
        bool visible = !_overlay || !Obscured && (IsPointerOver && _sections?.IsPointerOver != true
            || _bar.IsKeyboardFocusWithin || _bar.TagEditorOpen);
        _bar.Opacity = visible ? 1 : 0;
        _bar.IsHitTestVisible = visible;
        _bar.IsEnabled = !_overlay || !Obscured;
        _overlayBackground.IsVisible = _overlay && visible && _bar.IsVisible;
    }

    internal Action<int>? PictureWidthChanged { get; set; }
    internal bool Horizontal
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            _sections?.UseHorizontalPreference(value && _horizontalInfo);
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

    private (Rect Picture, Rect Bar, Rect Sections, Rect Grip, Rect Editor) BoundsFor(Size size)
    {
        double band = _bar.IsVisible ? DockStageMetrics.BandHeight : 0;
        if (_sections?.Horizontal != true)
        {
            double free = _overlay ? size.Height : Math.Max(0, size.Height - band);
            bool editorShown = SideEditor?.IsVisible == true;
            bool sectionsShown = _sections?.IsVisible == true;
            double editor = editorShown ? Math.Min(_editorHeight, free / 2) : 0;
            double available = free - editor;
            bool automatic = sectionsShown && _sections!.UsingAutomatic;
            double height;
            if (automatic)
            {
                double pictureRoom = Math.Max(0, available - _sideHeadersHeight);
                height = _pictureAspect is > 0
                    ? Math.Min(pictureRoom, Math.Ceiling(size.Width / _pictureAspect.Value))
                    : pictureRoom;
            }
            else if (!Horizontal && _sideAspect > 0)
                height = DockStageMetrics.SidePictureHeight(size.Width, available, _sideAspect);
            else if (sectionsShown && !_overlay)
                height = DockStageMetrics.InfoSlotHeight(available);
            else
                height = available;
            if (editorShown && !sectionsShown) editor = free - height;
            double width = Horizontal ? Math.Min(size.Width, 640) : size.Width;
            double y = _overlay ? Math.Max(0, height - band) : height;
            double detailsStart = _overlay ? height : height + band;
            return (new Rect(0, 0, size.Width, height), new Rect((size.Width - width) / 2, y, width, band),
                new Rect(0, detailsStart + editor, size.Width, Math.Max(0, free - height - editor)), default,
                new Rect(0, detailsStart, size.Width, editor));
        }
        double picture = DockStageMetrics.StagePictureWidth(size.Width, size.Height, PictureWidth,
            _horizontalInfo ? MediaSectionPreferences.PictureWidthMinimum : 0);
        // The overlay lives on the picture, not in the wide facts column. Keep its
        // navigation, five stars and menu usable even with a narrow saved split.
        if (_overlay) picture = Math.Max(picture, DockStageMetrics.OverlayActionWidth);
        double split = Math.Min(PanelResizeGrip.DockGap, Math.Max(0, size.Width - picture));
        double left = picture + split;
        double right = Math.Max(0, size.Width - left);
        return (new Rect(0, 0, picture, size.Height),
            _overlay ? new Rect(0, Math.Max(0, size.Height - band), picture, band) : new Rect(left, 0, right, band),
            new Rect(left, _overlay ? 0 : band, right, _overlay ? size.Height : Math.Max(0, size.Height - band)),
            new Rect(picture, 0, split, size.Height), default);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
        if (Obscured || Protected)
        {
            _sideAspect = 0;
            _pictureAspect = null;
        }
        else
        {
            double? aspect = PictureAspect?.Invoke();
            _sideAspect = DockStageMetrics.UpdateSideAspect(_sideAspect, aspect);
            if (aspect is double ratio && double.IsFinite(ratio) && ratio > 0)
                _pictureAspect = ratio;
        }
        _overlay = _sections != null && (_tagDock == null || Horizontal) && !SideOnlySections && size.Height < DockStageMetrics.StageOverlayBelow
            && TransportVisible?.Invoke() != true;
        _bar.Classes.Set("stage-overlay", _overlay);
        UpdateOverlay();
        if (_sections != null)
        {
            double sectionsHeight = size.Height - (_overlay || !_bar.IsVisible ? 0 : DockStageMetrics.BandHeight);
            bool horizontalRoom = Horizontal && size.Width >= DockStageMetrics.StageHorizontalMinimumWidth
                && sectionsHeight >= DockStageMetrics.StageHorizontalInfoMinimumHeight;
            HorizontalInfoAvailable = _horizontalInfo && horizontalRoom && !Obscured && !Protected;
            bool horizontalLayout = _horizontalInfo && horizontalRoom && !Obscured;
            _sections.IsVisible = _bar.IsVisible && (Horizontal && _horizontalInfo
                ? horizontalLayout && _sections.InfoVisible
                : Horizontal
                    ? !SideOnlySections && _sections.InfoVisible
                    : _sections.InfoVisible && (!_sections.UsingAutomatic || !Obscured && !Protected));
            _grip.IsVisible = _sections.Horizontal = _sections.IsVisible && Horizontal
                && size.Width >= DockStageMetrics.StageHorizontalMinimumWidth;
            SyncSectionsSlotMode();
            if (_sections.IsVisible && _sections.UsingAutomatic && !Loading)
                _sideHeadersHeight = _sections.MeasureHeaders(size.Width, out _);
        }
        if (MeasureTagDock(size) && _sideTagBounds is { } tagBounds)
        {
            _picture.Measure(tagBounds.Picture.Size);
            _bar.Measure(tagBounds.Bar.Size);
            return size;
        }
        if (SideEditor is { IsVisible: true } editor)
        {
            editor.Measure(new Size(size.Width, double.PositiveInfinity));
            _editorHeight = editor.DesiredSize.Height;
        }
        var bounds = BoundsFor(size);
        _picture.Measure(bounds.Picture.Size);
        _overlayBackground.Measure(bounds.Bar.Size);
        _bar.Measure(bounds.Bar.Size);
        _grip.Measure(bounds.Grip.Size);
        _sections?.FitAutomaticSections(bounds.Sections.Size, _sections.IsVisible && !Obscured && !Protected);
        _sections?.Measure(bounds.Sections.Size);
        SideEditor?.Measure(bounds.Editor.Size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_sideTagBounds is { } tagBounds)
        {
            _picture.Arrange(tagBounds.Picture);
            _bar.Arrange(tagBounds.Bar);
            _sections!.Arrange(tagBounds.Sections);
            _tagDock!.Arrange(tagBounds.Dock);
            return finalSize;
        }
        var bounds = BoundsFor(finalSize);
        _picture.Arrange(bounds.Picture);
        _overlayBackground.Arrange(bounds.Bar);
        _bar.Arrange(bounds.Bar);
        _grip.Arrange(bounds.Grip);
        _sections?.Arrange(bounds.Sections);
        SideEditor?.Arrange(bounds.Editor);
        return finalSize;
    }
}
