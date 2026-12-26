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
    private readonly bool _deferHiddenChrome;
    private readonly PanelResizeGrip _grip = new()
    {
        Name = "MediaStagePictureGrip", Orientation = Orientation.Vertical, DrawHandleOnly = true,
        ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent, IsTabStop = true
    };
    private bool _horizontal;
    private int _pictureWidth;
    private double _dragStart, _sideAspect, _editorHeight, _sideHeadersHeight;
    private double? _pictureAspect;
    internal Func<double?>? PictureAspect { get; set; }
    internal Func<bool>? TransportVisible { get; set; }
    internal Func<int>? ReadMinimumStage { get; set; }
    internal Func<int>? ReadMaximumStage { get; set; }
    internal bool TagDockPriority { get; set; }
    internal bool FitMediaSideStage { get; set; }
    internal Func<double>? PictureChromeHeight { get; set; }
    internal Control? SideEditor { get; set; }

    private MediaTagDock? _tagDock;
    private Func<MediaTagDockPreferences>? _tagDockPreferences;
    private Func<bool?>? _tagDockChoice;
    private Func<bool>? _tagDockAvailable;
    private Action<double>? _tagDockPlanChanged;
    private (Rect Picture, Rect Bar, Rect Sections, Rect Dock)? _verticalBounds;
    private (Rect Picture, Rect Bar, Rect Sections, Rect Dock)? _heldVerticalBounds;
    private Size _verticalSize;
    private bool _mediaGeometrySettled;
    private bool? _tagDockFit;
    internal bool CanOpenTagDock { get; private set; }
    internal double TagDockEditorRoom { get; private set; }

    internal void HoldSideGeometry()
    {
        if (FitMediaSideStage && !Horizontal) _heldVerticalBounds ??= _verticalBounds;
    }

    internal void ReleaseSideGeometry()
    {
        if (!FitMediaSideStage) return;
        _heldVerticalBounds = null;
        ReplanSideGeometry();
    }

    internal void ResumeSideGeometry()
    {
        if (_heldVerticalBounds == null) return;
        _heldVerticalBounds = null;
        InvalidateMeasure();
    }

    private void ReplanSideGeometry()
    {
        _mediaGeometrySettled = false;
        InvalidateMeasure();
    }

    internal void AttachTagDock(MediaTagDock dock, Func<MediaTagDockPreferences> preferences, Func<bool?> choice,
        Func<bool> available, Action<double> planChanged)
    {
        _tagDock = dock;
        _tagDockPreferences = preferences;
        _tagDockChoice = choice;
        _tagDockAvailable = available;
        _tagDockPlanChanged = planChanged;
        if (_deferHiddenChrome) dock.IsVisible = false;
        AttachChrome(dock);
    }

    internal void ResetTagDockFit()
    {
        _tagDockFit = null;
        ReplanSideGeometry();
    }

    private void NotifyTagDockPlan(bool wasExpanded, bool expanded, double editorRoom)
    {
        if (wasExpanded == expanded && TagDockEditorRoom == editorRoom) return;
        TagDockEditorRoom = editorRoom;
        _tagDockPlanChanged?.Invoke(editorRoom);
    }

    private bool MeasureVerticalDetails(Size size)
    {
        _verticalBounds = null;
        if (_sections is not { } sections || Horizontal || _overlay || SideEditor?.IsVisible == true
            || Obscured || Protected || !_bar.IsVisible)
        {
            if (_tagDock is { } hidden)
            {
                hidden.SetExpanded(false);
                hidden.IsVisible = false;
            }
            CanOpenTagDock = false;
            return false;
        }

        if (FitMediaSideStage && !Horizontal)
        {
            MeasureMediaSideDetails(size, sections);
            return true;
        }

        double band = DockStageMetrics.BandHeight;
        double free = Math.Max(0, size.Height - band);
        MediaTagDockPreferences? dockPrefs = _tagDockPreferences?.Invoke();
        double stageMinimum = Math.Min(free, ReadMinimumStage?.Invoke() ?? dockPrefs?.MinimumStage ?? MediaTagDockPreferences.MinimumStageDefault);
        double configuredMaximum = ReadMaximumStage?.Invoke() ?? dockPrefs?.MaximumStage ?? MediaTagDockPreferences.MaximumStageDefault;
        double stageMaximum = Math.Clamp(configuredMaximum, stageMinimum, free);
        double detailLimit = free - stageMinimum;
        double naturalPicture = _pictureAspect is > 0
            ? Math.Clamp(Math.Ceiling(size.Width / _pictureAspect.Value), stageMinimum, stageMaximum) : stageMaximum;
        double autoDetailLimit = Math.Max(0, free - naturalPicture);
        double sectionHeaders = sections.IsVisible ? sections.MeasureHeaders(size.Width, out _) : 0;
        double forcedSectionBodies = sections.IsVisible ? sections.MeasureForcedBodies(size.Width) : 0;
        double dockHeight = 0;

        if (_tagDock is { } dock)
        {
            var prefs = dockPrefs!;
            bool wasExpanded = dock.Expanded;
            bool? choice = _tagDockChoice!();
            bool writable = !Loading && !Horizontal && _tagDockAvailable!();
            bool shown = !Loading && !Horizontal && (sections.IsVisible || choice == true && writable);
            dock.IsVisible = shown;
            double header = shown ? dock.MeasureHeader(size.Width) : 0;
            double required = Math.Max(0, detailLimit - sectionHeaders - header);
            CanOpenTagDock = !Horizontal && writable && required >= WorkspaceMetrics.InputHeight;
            bool manualOpen = writable && choice == true && (CanOpenTagDock || wasExpanded);
            bool auto = choice == null && shown && prefs.FillFreeSpace && writable;
            double threshold = prefs.InlineHeight + (_tagDockFit == false && !wasExpanded ? prefs.ReopenMargin : 0);
            bool widthFits = size.Width - 2 * WorkspaceMetrics.SectionInset >= prefs.InlineWidth && required >= threshold;

            if (manualOpen || TagDockPriority)
            {
                double autoDockRoom = Math.Max(0, autoDetailLimit - sectionHeaders - forcedSectionBodies - header);
                bool fits = widthFits && autoDockRoom >= threshold;
                if (auto) _tagDockFit = fits;
                bool expanded = manualOpen || auto && (fits || dock.EditorHost.IsKeyboardFocusWithin);
                dock.SetExpanded(expanded);
                double taggingHeight = Math.Max(prefs.InlineHeight, 2 * WorkspaceMetrics.InputHeight + WorkspaceMetrics.Space16
                    + prefs.SuggestionRows * QuickTagSurface.SuggestionRowHeight);
                if (shown)
                {
                    header = dock.MeasureHeader(size.Width);
                    double maxDock = !fits || manualOpen && !TagDockPriority
                        ? Math.Max(header, detailLimit - sectionHeaders)
                        : Math.Max(header, header + autoDockRoom);
                    // Tagging has a scrollable editor. Budget for its field, heading and configured rows
                    // independently of the current medium's suggestion count or pending metadata.
                    double editorHeight = TagDockPriority
                        ? taggingHeight
                        : Math.Max(prefs.InlineHeight, dock.MeasureExpanded(size.Width) - header);
                    dockHeight = expanded ? Math.Min(maxDock, header + editorHeight) : header;
                    dock.Measure(new Size(size.Width, dockHeight));
                }
                NotifyTagDockPlan(wasExpanded, expanded, expanded && shown ? Math.Max(0, dockHeight - header) : 0);
                double autoSectionBodies = Math.Max(0, autoDetailLimit - dockHeight - sectionHeaders);
                Size sectionSlot = new(size.Width, Math.Max(0, detailLimit - dockHeight));
                sections.FitAutomaticSections(size.Width, autoSectionBodies, sections.IsVisible);
                sections.Measure(sectionSlot);
                double sectionHeight = Math.Min(sectionSlot.Height, sections.MeasureSideContent(size.Width));
                double picture = Math.Max(0, free - dockHeight - sectionHeight);
                if (TagDockPriority && shown && writable && (auto && fits || choice.HasValue && CanOpenTagDock))
                {
                    // Keep the picture and its actions still when the disclosure changes. The sections
                    // get the released space first, including automatically expanded Post and Facts.
                    double pictureFloor = fits ? naturalPicture : stageMinimum;
                    picture = Math.Min(picture, Math.Max(pictureFloor, free - header - sectionHeaders - forcedSectionBodies - taggingHeight));
                }
                _verticalBounds = (new Rect(0, 0, size.Width, picture), new Rect(0, picture, size.Width, band),
                    new Rect(0, picture + band, size.Width, sectionHeight),
                    new Rect(0, Math.Max(0, size.Height - dockHeight), size.Width, dockHeight));
                return true;
            }

            // Media priority (Tags -> Post -> Facts -> Tag-Dock): fit sections first, then offer leftover automatic room to Tag-Dock.
            double autoBodiesBeforeDock = Math.Max(0, autoDetailLimit - header - sectionHeaders);
            sections.FitAutomaticSections(size.Width, autoBodiesBeforeDock, sections.IsVisible);
            Size provisionalSlot = new(size.Width, Math.Max(0, detailLimit - header));
            sections.Measure(provisionalSlot);
            double contentHeight = sections.MeasureSideContent(size.Width);
            double provisionalSections = Math.Min(provisionalSlot.Height, contentHeight);
            double remainingAutoForDock = Math.Max(0, autoDetailLimit - provisionalSections - header);
            bool fitsAfterSections = widthFits && remainingAutoForDock >= threshold;
            if (auto) _tagDockFit = fitsAfterSections;
            bool expandedAfterSections = auto && (fitsAfterSections || dock.EditorHost.IsKeyboardFocusWithin);
            dock.SetExpanded(expandedAfterSections);
            if (shown)
            {
                header = dock.MeasureHeader(size.Width);
                double maxDock = !fitsAfterSections
                    ? Math.Max(header, detailLimit - provisionalSections)
                    : Math.Max(header, header + remainingAutoForDock);
                dockHeight = expandedAfterSections
                    ? Math.Min(maxDock, Math.Max(header + prefs.InlineHeight, dock.MeasureExpanded(size.Width)))
                    : header;
                dock.Measure(new Size(size.Width, dockHeight));
            }
            NotifyTagDockPlan(wasExpanded, expandedAfterSections, expandedAfterSections && shown ? Math.Max(0, dockHeight - header) : 0);
            Size finalSlot = new(size.Width, Math.Max(0, detailLimit - dockHeight));
            if (finalSlot != provisionalSlot) sections.Measure(finalSlot);
            double finalSections = Math.Min(finalSlot.Height, contentHeight);
            double finalPicture = Math.Max(0, free - dockHeight - finalSections);
            _verticalBounds = (new Rect(0, 0, size.Width, finalPicture), new Rect(0, finalPicture, size.Width, band),
                new Rect(0, finalPicture + band, size.Width, finalSections),
                new Rect(0, Math.Max(0, size.Height - dockHeight), size.Width, dockHeight));
            return true;
        }

        double autoBodies = Math.Max(0, autoDetailLimit - sectionHeaders);
        Size slot = new(size.Width, detailLimit);
        sections.FitAutomaticSections(size.Width, autoBodies, sections.IsVisible);
        sections.Measure(slot);
        double usedSections = Math.Min(slot.Height, sections.MeasureSideContent(size.Width));
        double stageHeight = Math.Max(0, free - usedSections);
        _verticalBounds = (new Rect(0, 0, size.Width, stageHeight), new Rect(0, stageHeight, size.Width, band),
            new Rect(0, stageHeight + band, size.Width, usedSections), default);
        return true;
    }

    private void MeasureMediaSideDetails(Size size, MediaInfoSections sections)
    {
        double band = Math.Min(size.Height, DockStageMetrics.BandHeight);
        double width = size.Width;
        var prefs = _tagDockPreferences?.Invoke() ?? new MediaTagDockPreferences();
        MediaTagDock? dock = _tagDock;
        bool? choice = _tagDockChoice?.Invoke();
        bool wasExpanded = dock?.Expanded == true;
        bool writable = !Loading && _tagDockAvailable?.Invoke() == true;
        bool shown = dock != null && !Loading && (sections.IsVisible || choice == true && writable);
        if (dock != null) dock.IsVisible = shown;
        double dockHeader = shown ? dock!.MeasureHeader(width) : 0;
        double headers = sections.IsVisible ? sections.MeasureHeaders(width, out _) : 0;
        double free = Math.Max(0, size.Height - band - headers - dockHeader);
        double chrome = PictureChromeHeight?.Invoke() ?? 0;
        double minimum = Math.Min(free, (ReadMinimumStage?.Invoke() ?? prefs.MinimumStage) + chrome);
        double preferred = _pictureAspect switch
        {
            >= 1 => Math.Ceiling(width / _pictureAspect.Value) + chrome,
            > 0 => free,
            _ => (ReadMaximumStage?.Invoke() ?? prefs.MaximumStage) + chrome
        };
        double natural = Math.Clamp(preferred, minimum, free);
        double autoBudget = free - natural;
        double bodyBudget = free - minimum;
        CanOpenTagDock = shown && writable && bodyBudget >= WorkspaceMetrics.InputHeight;
        bool manual = choice == true && writable && (CanOpenTagDock || wasExpanded);
        double forced = sections.MeasureForcedBodies(width);
        double editorMinimum = manual ? Math.Min(bodyBudget, WorkspaceMetrics.InputHeight) : 0;
        if (sections.IsVisible)
            sections.FitAutomaticSections(width, Math.Min(autoBudget, bodyBudget - editorMinimum), true);

        double sectionBody = Math.Max(0, sections.MeasureSideContent(width) - headers);
        double editor = 0;
        if (dock != null)
        {
            double remaining = Math.Max(0, autoBudget - sectionBody);
            double required = Math.Max(prefs.InlineHeight, dock.MeasureExpanded(width) - dockHeader);
            double threshold = required + (_tagDockFit == false && !wasExpanded ? prefs.ReopenMargin : 0);
            bool automatic = shown && writable && choice == null && prefs.FillFreeSpace;
            bool fits = automatic && width - 2 * WorkspaceMetrics.SectionInset >= prefs.InlineWidth && remaining >= threshold;
            if (automatic) _tagDockFit = fits;
            bool expanded = manual || fits || automatic && dock.EditorHost.IsKeyboardFocusWithin;
            if (expanded)
            {
                double room = manual || !fits
                    ? Math.Max(editorMinimum, bodyBudget - Math.Min(sectionBody, Math.Max(forced, autoBudget)))
                    : remaining;
                editor = Math.Min(required, Math.Max(0, room));
            }
            dock.SetExpanded(editor > 0);
            if (shown) dockHeader = dock.MeasureHeader(width);
            NotifyTagDockPlan(wasExpanded, dock.Expanded, editor);
        }

        double sectionHeight = sections.IsVisible
            ? sections.MeasureBottomAligned(width, Math.Max(0, bodyBudget - editor), editor) : 0;
        double collapsedHeaders = sections.IsVisible ? sections.CollapsedHeaders(width) : 0;
        double bottom = size.Height - dockHeader;
        double picture = Math.Max(0, Math.Min(natural, bottom - sectionHeight - editor - band));
        double sectionTop = Math.Max(picture + band, bottom - sectionHeight - editor);
        Rect sectionSlot = new(0, sectionTop, width, sectionHeight + editor);
        sections.Measure(sectionSlot.Size);
        Rect dockSlot = default;
        if (shown)
        {
            dock!.HeaderGap = editor > 0 ? collapsedHeaders : 0;
            dockSlot = new Rect(0, bottom - editor - dock.HeaderGap, width, dockHeader + editor + dock.HeaderGap);
            dock.Measure(dockSlot.Size);
        }
        _verticalBounds = (new Rect(0, 0, width, picture), new Rect(0, picture, width, band), sectionSlot, dockSlot);
    }

    internal MediaStageLayout(Control picture, MediaStageBar bar, MediaInfoSections? sections = null,
        bool horizontalInfo = false, bool deferHiddenChrome = false)
    {
        _picture = picture;
        _bar = bar;
        _sections = sections;
        _horizontalInfo = horizontalInfo;
        _deferHiddenChrome = deferHiddenChrome;
        _grip.IsVisible = false;
        if (sections?.CompactTabs != true)
            _overlayBackground[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
        Children.Add(picture);
        AttachChrome(_overlayBackground);
        AttachChrome(bar);
        AttachChrome(_grip);
        if (sections != null)
        {
            if (deferHiddenChrome) sections.IsVisible = false;
            AttachChrome(sections);
            sections.PresentationChanged += ReplanSideGeometry;
            sections.BodyMeasureChanged += ReplanSideGeometry;
            if (sections.CompactTabs)
            {
                _bar.CompactDock = true;
                _bar.Height = _bar.BandHeight;
                _overlayBackground.Opacity = 1;
                _overlayBackground.Classes.Add("dock-controls-fade");
                _bar.Classes.Add("dock-controls-fade");
                sections.Classes.Add("dock-controls-fade");
                _overlayBackground.Classes.Add("dock-controls-scrim");
            }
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

    // On first selection, split attaching the bar and creating the action templates
    // across input turns before describing the medium makes the bar visible.
    private bool _prepareActionTemplates;

    // True while PrepareActions still has a step to do.
    internal bool ActionsPending => _deferHiddenChrome && (_bar.Parent == null || _prepareActionTemplates);

    internal bool PrepareActions()
    {
        if (!_deferHiddenChrome) return false;
        if (_bar.Parent == null)
        {
            Children.Add(_bar);
            _prepareActionTemplates = true;
            return true;
        }
        if (!_prepareActionTemplates) return false;
        // One input turn measures at most the slice budget; the caller asks again while children remain.
        _prepareActionTemplates = _bar.MeasureActions(TimeSpan.FromMilliseconds(8));
        return true;
    }

    private void AttachChrome(Control chrome)
    {
        if (!_deferHiddenChrome || chrome.IsVisible) Mount();
        else chrome.PropertyChanged += OnVisible;

        void Mount()
        {
            if (ReferenceEquals(chrome, _overlayBackground)) Children.Insert(1, chrome);
            else Children.Add(chrome);
        }

        void OnVisible(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property != IsVisibleProperty || !chrome.IsVisible) return;
            chrome.PropertyChanged -= OnVisible;
            if (chrome.Parent == null) Mount();
        }
    }

    internal MediaInfoSections Sections => _sections!;
    private readonly Border _overlayBackground = new()
    {
        Opacity = 0.8, IsHitTestVisible = false, IsVisible = false
    };
    private bool _overlay, _obscured = true, _protected, _loading;
    internal bool IsOverlay => _overlay;
    internal bool IsCompactDock => _sections?.CompactTabs == true;
    internal bool HoldsCompactControls => _bar.IsKeyboardFocusWithin || _bar.IsPointerOver
        || _sections is { IsVisible: true } sections
            && (sections.HasOpenDrawer || sections.IsKeyboardFocusWithin || sections.IsPointerOver);
    private double _compactDrawerHeight;
    private double _compactTabsHeight;

    internal void ConfigureCompactOverlay(bool overlay)
    {
        if (!IsCompactDock || _overlay == overlay) return;
        _overlay = overlay;
        _bar.Classes.Set("stage-overlay", overlay);
        _bar.Classes.Set("dock-controls-overlay", overlay);
        _sections!.SetCompactOverlay(overlay);
        _overlayBackground.IsVisible = overlay;
        ReplanSideGeometry();
    }

    internal void SetPictureSplitLocked(bool locked)
    {
        if (_grip.IsEnabled == !locked) return;
        _grip.IsEnabled = !locked;
        InvalidateMeasure();
    }

    internal Func<int>? ReadColumnsFrom { get; init; }
    internal Func<int>? ReadKeepActionsBelow { get; init; }
    private bool _keepFooter, _controlsShown = true, _controlsHitTest = true;

    internal void ShowCompactControls(bool shown, bool hitTest)
    {
        if (!IsCompactDock) return;
        _controlsShown = shown;
        _controlsHitTest = hitTest;
        shown |= _keepFooter;
        hitTest |= _keepFooter;
        _bar.Opacity = _sections!.Opacity = shown ? 1 : 0;
        _overlayBackground.Opacity = shown ? 1 : 0;
        _bar.IsHitTestVisible = _sections.IsHitTestVisible = hitTest;
    }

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
        _sections?.SetSlotMode(keepSlots: !IsCompactDock && _sections.Horizontal && _horizontalInfo && !_obscured,
            isProtected: _protected, isLoading: _loading && !_obscured && !_protected);

    internal void UpdateOverlay()
    {
        if (IsCompactDock) return;
        // Opacity preserves the tab sequence even when the pointer leaves the dock.
        bool visible = !_overlay || !Obscured && (Horizontal || IsPointerOver && _sections?.IsPointerOver != true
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
            _sections?.UseHorizontalPreference(!IsCompactDock && value && _horizontalInfo);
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
                double maxStage = Math.Max(ReadMinimumStage?.Invoke() ?? MediaTagDockPreferences.MinimumStageDefault,
                    ReadMaximumStage?.Invoke() ?? MediaTagDockPreferences.MaximumStageDefault);
                height = _pictureAspect is > 0
                    ? Math.Min(pictureRoom, Math.Min(maxStage, Math.Ceiling(size.Width / _pictureAspect.Value)))
                    : Math.Min(pictureRoom, maxStage);
            }
            else if (!Horizontal && _sideAspect > 0)
                height = DockStageMetrics.SidePictureHeight(size.Width, available, _sideAspect);
            else if (sectionsShown && !_overlay)
                height = DockStageMetrics.InfoSlotHeight(available);
            else
                height = available;
            if (editorShown && !sectionsShown) editor = free - height;
            double y = _overlay ? Math.Max(0, height - band) : height;
            double detailsStart = _overlay ? height : height + band;
            return (new Rect(0, 0, size.Width, height), new Rect(0, y, size.Width, band),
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
        if (IsCompactDock) return MeasureCompactDock(size);
        var retained = _heldVerticalBounds ?? (_mediaGeometrySettled && !Obscured && !Protected ? _verticalBounds : null);
        if (retained is { } held && !Horizontal && _verticalSize == size)
        {
            _verticalBounds = held;
            _picture.Measure(held.Picture.Size);
            _bar.Measure(held.Bar.Size);
            _sections!.Measure(held.Sections.Size);
            _tagDock?.Measure(held.Dock.Size);
            return size;
        }
        _heldVerticalBounds = null;
        _mediaGeometrySettled = false;
        _verticalSize = size;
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
            _sections.SetBottomAligned(FitMediaSideStage && !Horizontal);
            _sections.ZIndex = FitMediaSideStage && !Horizontal ? 1 : 0;
            if (_tagDock != null && Horizontal) _tagDock.HeaderGap = 0;
            SyncSectionsSlotMode();
            if (_sections.IsVisible && _sections.UsingAutomatic && !Loading)
                _sideHeadersHeight = _sections.MeasureHeaders(size.Width, out _);
        }
        if (MeasureVerticalDetails(size) && _verticalBounds is { } tagBounds)
        {
            _mediaGeometrySettled = FitMediaSideStage && !Horizontal && !Loading;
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
        _sections?.FitAutomaticSections(bounds.Sections.Width, Math.Max(0, bounds.Sections.Height - _sideHeadersHeight),
            _sections.IsVisible && !Obscured && !Protected);
        _sections?.Measure(bounds.Sections.Size);
        SideEditor?.Measure(bounds.Editor.Size);
        return size;
    }

    private Size MeasureCompactDock(Size size)
    {
        MediaInfoSections sections = _sections!;
        sections.IsVisible = _bar.IsVisible && sections.InfoVisible && !Obscured && !Protected;
        HorizontalInfoAvailable = Horizontal && sections.IsVisible;
        double heading = _overlay ? DockStageMetrics.HeaderHeight : 0;
        sections.Horizontal = _horizontalInfo && Horizontal && sections.IsVisible
            && size.Width >= (ReadColumnsFrom?.Invoke() ?? Config.MediaDockColumnsFromDefault)
            && size.Height - heading - _bar.BandHeight >= DockStageMetrics.StageHorizontalInfoMinimumHeight;
        _grip.IsVisible = sections.Horizontal && _grip.IsEnabled;
        // The idle timer can already have stopped when a resize makes the dock shallow.
        bool keepFooter = sections.Horizontal || Horizontal && size.Height < (ReadKeepActionsBelow?.Invoke() ?? Config.MediaDockKeepActionsBelowDefault);
        if (_keepFooter != keepFooter)
        {
            _keepFooter = keepFooter;
            ShowCompactControls(_controlsShown, _controlsHitTest);
        }
        SyncSectionsSlotMode();
        if (sections.Horizontal)
        {
            var wide = CompactBounds(size);
            _picture.Measure(wide.Picture.Size);
            _overlayBackground.Measure(wide.Footer.Size);
            _bar.Measure(wide.Bar.Size);
            _grip.Measure(new Size(PanelResizeGrip.DockGap, wide.Sections.Height));
            sections.Measure(wide.Sections.Size);
            return size;
        }
        _compactTabsHeight = sections.IsVisible ? sections.TabStripHeight : 0;
        _compactDrawerHeight = 0;
        double budget = 0;
        double automatic = 0;
        sections.BeginCompactLayoutMeasure();
        try
        {
            if (sections.IsVisible && !Loading)
            {
                double free = Math.Max(0, size.Height - _bar.BandHeight - _compactTabsHeight);
                double minimum = ReadMinimumStage?.Invoke() ?? MediaTagDockPreferences.MinimumStageDefault;
                budget = _overlay ? Math.Min(free, Math.Floor(size.Height * 0.45)) : Math.Max(0, free - minimum);
                if (!_overlay && PictureAspect?.Invoke() is double aspect && aspect >= 1)
                    automatic = Math.Min(budget, Math.Max(0, free - Math.Ceiling(size.Width / aspect)));
                _compactDrawerHeight = sections.MeasureDrawer(size.Width, budget, automatic);
                if (sections.HasOpenDrawer)
                {
                    // Settle the freshly opened drawer before laying out the picture so a Facts -> File
                    // switch measures the picture exactly once at the target height (A -> B, never a
                    // transient "everything collapsed" pass that would push the stage to full height).
                    sections.Measure(new Size(size.Width, _compactDrawerHeight + _compactTabsHeight));
                    double settled = sections.MeasureDrawer(size.Width, budget, automatic);
                    if (Math.Abs(settled - _compactDrawerHeight) > 0.5)
                        _compactDrawerHeight = settled;
                }
            }
            var bounds = CompactBounds(size);
            _picture.Measure(bounds.Picture.Size);
            _overlayBackground.Measure(bounds.Footer.Size);
            _bar.Measure(bounds.Bar.Size);
            sections.Measure(bounds.Sections.Size);
        }
        finally { sections.EndCompactLayoutMeasure(); }
        return size;
    }

    private (Rect Picture, Rect Bar, Rect Sections, Rect Footer) CompactBounds(Size size)
    {
        double band = _bar.IsVisible ? Math.Min(size.Height, _bar.BandHeight) : 0;
        if (_sections!.Horizontal)
        {
            double top = _overlay ? DockStageMetrics.HeaderHeight : 0;
            // Reserve room for every possible column even while the next post is loading.
            int columns = _sections.Sections.Count(s => s.Kind != MediaInfoSectionKind.Facts);
            double minimum = columns * DockStageMetrics.InfoColumnMinimum + (columns - 1) * WorkspaceMetrics.Space16;
            double width = Math.Min(DockStageMetrics.StagePictureWidth(size.Width, size.Height, PictureWidth),
                Math.Max(0, size.Width - PanelResizeGrip.DockGap - minimum));
            double left = width + PanelResizeGrip.DockGap;
            Rect actions = new(0, size.Height - band, size.Width, band);
            return (new Rect(0, 0, width, _overlay ? size.Height : actions.Top), actions,
                new Rect(left, top, Math.Max(0, size.Width - left), Math.Max(0, actions.Top - top)), actions);
        }
        double footerTop = Math.Max(0, size.Height - band - _compactTabsHeight);
        double sectionsTop = Math.Max(0, footerTop - _compactDrawerHeight);
        double barTop = size.Height - band;
        return (new Rect(0, 0, size.Width, _overlay ? size.Height : sectionsTop),
            new Rect(0, barTop, size.Width, band),
            new Rect(0, sectionsTop, size.Width, barTop - sectionsTop),
            new Rect(0, footerTop, size.Width, size.Height - footerTop));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (IsCompactDock)
        {
            var compact = CompactBounds(finalSize);
            _picture.Arrange(compact.Picture);
            _overlayBackground.Arrange(compact.Footer);
            _bar.Arrange(compact.Bar);
            if (_grip.IsVisible)
                _grip.Arrange(new Rect(compact.Picture.Right, compact.Sections.Top, PanelResizeGrip.DockGap, compact.Sections.Height));
            _sections!.Arrange(compact.Sections);
            return finalSize;
        }
        if (_verticalBounds is { } tagBounds)
        {
            _picture.Arrange(tagBounds.Picture);
            _bar.Arrange(tagBounds.Bar);
            _sections!.Arrange(tagBounds.Sections);
            _tagDock?.Arrange(tagBounds.Dock);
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
