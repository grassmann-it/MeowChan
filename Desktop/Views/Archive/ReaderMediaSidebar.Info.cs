using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop;

internal readonly record struct SidebarOverlayIdle(long LastActivity, bool Held = false, bool Leaving = false)
{
    internal SidebarOverlayIdle Observe(long now, int idleMs, bool overBar, bool pressed, bool popup, out bool hide,
        bool compact = false)
    {
        if (compact && idleMs == 0)
        {
            hide = false;
            return new(now);
        }
        long last = LastActivity;
        bool held = Held;
        var activity = new GalleryOverlayActivity(true, true, true, true, false, pressed, popup, false, Hovered: overBar);
        hide = activity.CanHideAfterHold(now, idleMs, ref last, ref held, compact ? Config.MediaControlsHideMsMinimum : Config.ControlsIdleHideMsMinimum);
        bool leaving = Leaving && !held;
        if (leaving) hide = Stopwatch.GetElapsedTime(last, now) >= TimeSpan.FromMilliseconds(compact ? Math.Min(idleMs, 400) : 400);
        return new(last, held, leaving);
    }
}

internal sealed partial class ReaderMediaSidebar
{
    // Overlay children use the final frame for arrangement, without contributing to its decode size.
    private sealed class OverlayLayer : Grid
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            return default;
        }
    }

    private readonly ArchiveFavoriteButton _headerFavorite = new() { Name = "ReaderMediaSidebarFavorite" };
    internal ToggleButton InfoToggle { get; } = new() { Name = "ReaderMediaSidebarInfoToggle" };
    private readonly Border _headBar = OverlayBar("ReaderMediaSidebarHeadOverlay", VerticalAlignment.Top, "Workspace.Shape.Radius.ControlTop", bindBackground: false);
    private IDisposable? _headBarBackgroundBinding;
    private readonly Border _details = OverlayBar("ReaderMediaSidebarOverlay", VerticalAlignment.Bottom, "Workspace.Shape.Radius.ControlBottom");
    private readonly Border _closeFace = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Classes = { "media-sidebar-close" },
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
    };
    internal Control Details => _details;
    private readonly DispatcherTimer _hideOverlay = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly HashSet<IPointer> _pressedPointers = new();
    private ReaderMediaPreferences _infoPreferences = ReaderMediaPreferences.Default;
    private SidebarOverlayIdle _idle;
    private long? _fadeStarted;
    private TimeSpan _fadeDuration;
    private readonly DispatcherTimer _expansionTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly MediaFactGrid _extraGrid = new("ReaderMediaSidebarExtraFacts");
    private readonly StackPanel _extraFacts = new() { Spacing = WorkspaceMetrics.Space4 };
    private readonly WrapPanel _allTags = new() { Name = "ReaderMediaSidebarAllTags", Classes = { "workspace-tool-group" } };
    private readonly ScrollViewer _expandedRows = new() { Name = "ReaderMediaSidebarExpanded", IsVisible = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    internal MediaFactsFlyout FactsFlyout { get; } = new("ReaderMediaSidebarFacts");
    internal Control? FactsPopupArea { get; set; }
    internal Control PopupHeader => _headBar;
    private readonly Border _dockedExpansion = new();
    // The Tagging page opens its hover expansion above the picture and above native video.
    // The class carries the fill and the edge; the shadow sits on this popup child, never on the in-window overlay class.
    private readonly Border _hoverSurface = new()
    {
        Name = "ReaderMediaSidebarHoverSurface", Classes = { "workspace-overlay" },
        BorderThickness = new Thickness(1),
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Overlay"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Contour"),
        [!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Shadow"),
        Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4)
    };
    private readonly Popup _hoverPopup = new() { Placement = PlacementMode.TopEdgeAlignedLeft, IsLightDismissEnabled = false };
    private readonly MenuFlyout _settingsMenu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private bool _hovered;
    private int? _expandedTagsRevision;
    private bool Pinned => _infoPreferences.MediaSidebarPinned;
    private bool TagsRequested => _expandedTagsRevision == _mediumRevision;
    private readonly Button _rateAndTagButton = new()
    {
        Name = "ReaderMediaSidebarRateAndTag", Classes = { "media-header-action", "icon-square" },
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0, Padding = default, IsVisible = false
    };
    private bool UsesTagFlyout => !_keepInlineEditor;
    private readonly Grid _layout = new()
    {
        RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        ColumnDefinitions = new ColumnDefinitions("*,0,0")
    };
    private readonly OverlayLayer _overlayLayer = new() { ZIndex = 2 };
    private readonly Grid _dockedHead = new();
    internal ToggleButton SettingsButton { get; } = new() { Name = "ReaderMediaSidebarSettings" };
    internal Action<Action<Config>>? SaveSidebarSetting { get; set; }
    internal QuickSettingsHost? SidebarVideoSettings { get; set; }
    private Func<MediaSidebarPlacement>? _readPlacement;
    private Action<MediaSidebarPlacement>? _writePlacement;
    private Func<bool>? _placementSideIsLeft;
    private Separator? _placementSeparator;
    private MenuItem? _placementAutoItem, _placementSideItem, _placementBottomItem, _placementTopItem;
    private bool _overlayHidden;
    private bool _showFactsWhenReady;
    private bool _postWithoutMedia;
    private bool _isBottomDock;
    private double _bottomDockWidth;
    private bool _horizontalContentApplied;
    private bool? _horizontalContentFit;
    private AdaptivePanelDock? _adaptiveDock;
    private Func<bool>? _cancelDockDrag;

    internal Control? DockDragHeader => _cancelDockDrag == null ? null : _header;
    internal bool TryCancelDockDrag() => _cancelDockDrag?.Invoke() == true;

    internal bool IsBottomDock => _isBottomDock;

    internal void SetDockPlacement(bool atBottom, double width = 0)
    {
        double bottomWidth = atBottom ? width : 0;
        if (_isBottomDock == atBottom)
        {
            if (_bottomDockWidth == bottomWidth) return;
            _bottomDockWidth = bottomWidth;
            UpdateInfoLayout();
            return;
        }
        FactsFlyout.Hide();
        _isBottomDock = atBottom;
        _emptyState.DockHorizontal = atBottom;
        if (_sectionLayout != null) _sectionLayout.Horizontal = atBottom;
        _mediaPostDock?.SetBottom(atBottom);
        _bottomDockWidth = bottomWidth;
        _horizontalContentFit = null;
        _metadataSlot.ClearValue(HeightProperty);
        PositionBars();
        RevealBars();
    }

    internal double MeasureEmptyDockHeight(double width) => _emptyState.MeasureDockHeight(
        Math.Max(0, width - Padding.Left - Padding.Right - BorderThickness.Left - BorderThickness.Right))
        + (_dockStageHeader ? DockStageMetrics.HeaderHeight : _dockedHead.Bounds.Height)
        + Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom;

    internal bool UsesHorizontalContentLayout => _horizontalContentApplied;

    internal void ConfigurePlacementChoice(Func<MediaSidebarPlacement> read, Action<MediaSidebarPlacement> write, Func<bool>? sideIsLeft = null)
    {
        _readPlacement = read ?? throw new ArgumentNullException(nameof(read));
        _writePlacement = write ?? throw new ArgumentNullException(nameof(write));
        _placementSideIsLeft = sideIsLeft;
        EnsurePlacementMenuItems();
    }

    internal void SetPostWithoutMedia(bool withoutMedia)
    {
        if (_postWithoutMedia == withoutMedia) return;
        _postWithoutMedia = withoutMedia;
        if (withoutMedia)
        {
            _showFactsWhenReady = false;
            FactsFlyout.Hide();
        }
        Open.IsVisible = !withoutMedia;
        RefreshStageSections();
        PositionBars();
        RevealBars();
    }

    private static Border OverlayBar(string name, VerticalAlignment alignment, string cornersKey, bool bindBackground = true)
    {
        Border bar = new()
        {
            Name = name, VerticalAlignment = alignment, Classes = { "media-sidebar-overlay" },
            [!CornerRadiusProperty] = new DynamicResourceExtension(cornersKey)
        };
        if (bindBackground) bar[!BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaBarScrim");
        return bar;
    }

    private void SetHeadBarBackground(string? resourceKey)
    {
        _headBarBackgroundBinding?.Dispose();
        _headBarBackgroundBinding = null;
        _headBar.ClearValue(BackgroundProperty);
        if (resourceKey != null)
            _headBarBackgroundBinding = _headBar.Bind(BackgroundProperty, _headBar.GetResourceObservable(resourceKey));
    }

    internal void ConfigureInfo(ReaderMediaPreferences preferences)
    {
        if (_infoPreferences == preferences) return;
        _metadataSlot.ClearValue(HeightProperty);
        _infoPreferences = preferences;
        _sectionLayout?.InvalidateMeasure();
        PositionBars();
        RevealBars();
    }

    internal ReaderMediaPreferences CopyBarSettingsTo(ReaderMediaPreferences preferences) => preferences with
    {
        MediaSidebarInfo = _infoPreferences.MediaSidebarInfo,
        MediaSidebarFacts = _infoPreferences.MediaSidebarFacts,
        MediaSidebarPinned = Pinned,
        MediaSidebarAutoHide = _infoPreferences.MediaSidebarAutoHide,
        UseMediaControlsOverlay = _infoPreferences.UseMediaControlsOverlay,
        MediaDockColumnsFrom = _infoPreferences.MediaDockColumnsFrom,
        MediaDockKeepActionsBelow = _infoPreferences.MediaDockKeepActionsBelow,
        MediaControlsHideMs = _infoPreferences.MediaControlsHideMs
    };

    internal event Action? InfoVisibilityChanged;
    internal Func<bool>? ReadStageInfoColumnVisible { get; set; }
    internal Func<bool>? ToggleStageInfoColumn { get; set; }

    internal void ToggleFactsFromShortcut(bool wasShown)
    {
        if (TryToggleSideFileSection(wasShown)) return;
        if (wasShown || !FactsFlyout.IsOpen)
        {
            // On a stage ⓘ (the facts' anchor) appears with the picture: a request before that opens the facts once it is there.
            if (!wasShown && IsVisible && (_fileName.Length == 0 || _dockStage && _bitmap == null)) _showFactsWhenReady = true;
            else ToggleDetails();
        }
    }

    internal void ToggleDetails()
    {
        RevealBars();
        if (ToggleStageInfoColumn?.Invoke() == true)
        {
            InfoVisibilityChanged?.Invoke();
            return;
        }
        if (_isBottomDock && _horizontalStageInfo && !UsesCompactStage)
        {
            TopLevel.GetTopLevel(this)?.UpdateLayout();
            if (_sectionLayout?.HorizontalInfoAvailable == true)
            {
                _sections?.ToggleInfo();
                FactsFlyout.Hide();
                InfoToggle.IsChecked = InfoVisible;
                InfoVisibilityChanged?.Invoke();
                return;
            }
        }
        if (!_postWithoutMedia && _fileName.Length > 0 && !_sectionsObscured && !IsStageSectionProtected)
        {
            if (_stageSurfaceOnly && !FactsFlyout.IsOpen) RefreshAdditionalFacts(openingFlyout: true);
            if (UsesCompactStage)
            {
                if (_factsSection?.Expanded == true) _sections!.CloseDrawer();
                if (FactsFlyout.Body.Content != _info) FactsFlyout.Body.Content = _info;
            }
            TopLevel.GetTopLevel(this)?.UpdateLayout();
            FactsFlyout.Toggle(InfoToggle, FactsPopupArea ?? this, FactsPopupArea == null ? PopupHeader : null,
                maximumShare: 100);
            InfoToggle.IsChecked = FactsFlyout.IsOpen;
            InfoVisibilityChanged?.Invoke();
        }
        else
        {
            FactsFlyout.Hide();
            InfoToggle.IsChecked = false;
            InfoVisibilityChanged?.Invoke();
        }
    }

    private void ToggleAutoHide()
    {
        bool hide = !_infoPreferences.MediaSidebarAutoHide;
        if (UsesCompactStage) _settingsMenu.Hide();
        ConfigureInfo(_infoPreferences with { MediaSidebarAutoHide = hide });
        SaveSidebarSetting?.Invoke(config => config.MediaSidebarAutoHide = hide);
    }

    private void ToggleMediaControlsMode()
    {
        bool overlay = !_infoPreferences.UseMediaControlsOverlay;
        _settingsMenu.Hide();
        ConfigureInfo(_infoPreferences with { UseMediaControlsOverlay = overlay });
        SaveSidebarSetting?.Invoke(config => config.MediaControls = overlay ? Config.MediaControlsOverlay : Config.MediaControlsFixed);
    }

    private void InitializeSettingsMenu()
    {
        SettingsButton.Content = WorkspaceIcons.WithMenuChevron(CommandBindings.IconFromKey("settings", 16));
        SettingsButton.Width = WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact;
        // MenuFlyout's presenter takes the backing collection before Opening.
        MenuItem autoHide = AddCheck("autoHide", "ReaderMediaSidebarSettingsAutoHide", ToggleAutoHide);
        MenuItem mediaControls = AddCheck("mediaControls", "ReaderMediaSidebarMediaControls", ToggleMediaControlsMode);
        mediaControls.IsVisible = false;
        AddVideoCheck("videoAutoplay", SettingsFieldId.ReaderSidebarVideoAutoplay, "settings.reader.sidebarVideoAutoplay", "play",
            config => config.ReaderSidebarVideoAutoplay, (config, value) => config.ReaderSidebarVideoAutoplay = value);
        AddVideoCheck("videoLoop", SettingsFieldId.ReaderSidebarVideoLoop, "settings.reader.sidebarVideoLoop", "repeat",
            config => config.ReaderSidebarVideoLoop, (config, value) => config.ReaderSidebarVideoLoop = value);
        AddVideoCheck("videoMuted", SettingsFieldId.ReaderSidebarVideoStartMuted, "settings.reader.sidebarVideoMuted", "volume-x",
            config => config.ReaderSidebarVideoStartMuted, (config, value) => config.ReaderSidebarVideoStartMuted = value);
        SettingsButton.Flyout = _settingsMenu;
        _settingsMenu.OverlayInputPassThroughElement = SettingsButton;
        _settingsMenu.Opening += (_, _) =>
        {
            mediaControls.IsVisible = UsesCompactStage && SaveSidebarSetting != null;
            mediaControls.Header = Texts.T("settings.mediaControls.overlay");
            mediaControls.IsChecked = _infoPreferences.UseMediaControlsOverlay;
            mediaControls.Icon ??= CommandBindings.NamedIcon("eye");
            autoHide.IsVisible = !_dockStageHeader || (UsesCompactStage && SaveSidebarSetting != null);
            autoHide.IsEnabled = !UsesCompactStage || _infoPreferences.UseMediaControlsOverlay;
            string label = Texts.T("command.media.sidebar.autohide");
            autoHide.Header = label;
            autoHide.Icon ??= CommandBindings.NamedIcon("eye-off");
            autoHide.IsChecked = _infoPreferences.MediaSidebarAutoHide;
            ToolTip.SetTip(autoHide, label);
            AutomationProperties.SetName(autoHide, label);
            AutomationProperties.SetHelpText(autoHide, label);
            RefreshPlacementMenuItems();
        };
        _settingsMenu.Opened += (_, _) => SettingsButton.IsChecked = true;
        _settingsMenu.Closed += (_, _) => SettingsButton.IsChecked = false;
        if (_readPlacement != null) EnsurePlacementMenuItems();

        MenuItem AddCheck(string tag, string automationId, Action toggle)
        {
            MenuItem item = new() { Tag = tag, ToggleType = MenuItemToggleType.CheckBox, Command = new DelegateCommand(toggle) };
            AutomationProperties.SetAutomationId(item, automationId);
            _settingsMenu.Items.Add(item);
            return item;
        }

        void AddVideoCheck(string tag, string field, string labelKey, string icon,
            Func<Config, bool> read, Action<Config, bool> write)
        {
            MenuItem item = AddCheck(tag, "ReaderMediaSidebarSettings" + field, () =>
            {
                if (SidebarVideoSettings is not { } host) return;
                OpenActions.Start(async () =>
                {
                    await host.SaveAsync(config => write(config, !read(config)));
                    host.Applied?.Invoke([field]);
                }, "media.sidebar.video");
            });
            _settingsMenu.Opening += (_, _) =>
            {
                if (_dockStageHeader) return;
                Config? config = SidebarVideoSettings?.CurrentConfig();
                item.IsVisible = config != null;
                if (config == null) return;
                string label = Texts.T(labelKey);
                item.Header = label;
                item.Icon ??= CommandBindings.IconFromKey(icon, 16);
                item.IsChecked = read(config);
                ToolTip.SetTip(item, Texts.T(labelKey + ".hint"));
                AutomationProperties.SetName(item, label);
                AutomationProperties.SetHelpText(item, Texts.T(labelKey + ".hint"));
            };
        }

    }

    internal void ConfigureMediaDockMenu(Func<LayoutMenuModel> model, Action<LayoutMenuRow> apply, Func<bool> cancelDockDrag,
        bool readerPlacementNames = false)
    {
        _cancelDockDrag = cancelDockDrag;
        SettingsButton.Content = CommandBindings.NamedIcon("more-horizontal");
        List<Control> layoutItems = [];
        _settingsMenu.Opening += (_, _) => Refresh();
        _settingsMenu.Opened += (_, _) => _settingsMenu.Popup.Child?.Classes.Set("dock-layout-menu", true);
        if (readerPlacementNames) Refresh();

        void Refresh()
        {
            foreach (Control old in layoutItems) _settingsMenu.Items.Remove(old);
            layoutItems.Clear();
            layoutItems.AddRange(ContextMenuBuilder.BuildItems(LayoutMenuBuilder.ToContextMenu(model(), apply).ToModel()));
            if (readerPlacementNames)
                foreach (MenuItem item in layoutItems.OfType<MenuItem>()) SetPlacementName(item);
            if (!_dockStageHeader || (UsesCompactStage && SaveSidebarSetting != null)) layoutItems.Add(new Separator());
            for (int index = 0; index < layoutItems.Count; index++)
                _settingsMenu.Items.Insert(index, layoutItems[index]);
        }

        static void SetPlacementName(MenuItem item)
        {
            string? suffix = item.Tag switch
            {
                MediaLayoutMenu.PanelSideLeftId => "Left",
                MediaLayoutMenu.PanelSideRightId => "Right",
                MediaLayoutMenu.PanelPlacementBottomId => "Bottom",
                MediaLayoutMenu.PanelPlacementTopId => "Top",
                MediaLayoutMenu.PanelPlacementAutoId => "Auto",
                _ => null
            };
            if (suffix == null) return;
            item.Name = "ReaderMediaSidebarPlacement" + suffix;
            AutomationProperties.SetAutomationId(item, item.Name);
        }
    }

    internal void ConfigureAdaptiveDock(AdaptivePanelDock dock, Action? openView = null)
    {
        _adaptiveDock = dock;
        InsertLayoutLock(dock.LockIndicator);
        ConfigureMediaDockMenu(() =>
        {
            LayoutMenuModel menu = dock.Menu();
            return openView == null ? menu : menu with { Rows = [.. menu.Rows, ViewFlyout.MoreRow()] };
        }, row =>
        {
            if (row.Id == ViewFlyout.MoreId)
                Dispatcher.UIThread.Post(() => openView?.Invoke(), DispatcherPriority.Background);
            else dock.Apply(row);
        }, dock.TryCancel, readerPlacementNames: true);
    }

    private void UseLayoutOnlySettingsMenu()
    {
        foreach (MenuItem item in _settingsMenu.Items.OfType<MenuItem>().Where(item =>
            item.Tag is "videoAutoplay" or "videoLoop" or "videoMuted").ToArray())
            _settingsMenu.Items.Remove(item);
        string label = Texts.T("media.layout.name");
        ToolTip.SetTip(SettingsButton, label);
        AutomationProperties.SetName(SettingsButton, label);
    }

    private bool AllowsGearPlacementMenu => _decision.KeyContext != "media";

    private void SyncPlacementMenuContext()
    {
        if (AllowsGearPlacementMenu)
        {
            if (_readPlacement != null && _writePlacement != null) EnsurePlacementMenuItems();
            return;
        }
        if (_placementSeparator != null) _settingsMenu.Items.Remove(_placementSeparator);
        if (_placementAutoItem != null) _settingsMenu.Items.Remove(_placementAutoItem);
        if (_placementSideItem != null) _settingsMenu.Items.Remove(_placementSideItem);
        if (_placementBottomItem != null) _settingsMenu.Items.Remove(_placementBottomItem);
        if (_placementTopItem != null) _settingsMenu.Items.Remove(_placementTopItem);
        _placementSeparator = null;
        _placementAutoItem = _placementSideItem = _placementBottomItem = _placementTopItem = null;
    }

    private void EnsurePlacementMenuItems()
    {
        if (!AllowsGearPlacementMenu || _placementSeparator != null || _settingsMenu.Items.Count == 0) return;
        _placementSeparator = new Separator();
        _settingsMenu.Items.Add(_placementSeparator);
        _placementAutoItem = CreatePlacementRadio("ReaderMediaSidebarPlacementAuto", MediaSidebarPlacement.Auto);
        _placementSideItem = CreatePlacementRadio("ReaderMediaSidebarPlacementRight", MediaSidebarPlacement.Right);
        _placementBottomItem = CreatePlacementRadio("ReaderMediaSidebarPlacementBottom", MediaSidebarPlacement.Bottom);
        _placementTopItem = CreatePlacementRadio("ReaderMediaSidebarPlacementTop", MediaSidebarPlacement.Top);

        MenuItem CreatePlacementRadio(string automationId, MediaSidebarPlacement value)
        {
            MenuItem item = new()
            {
                Name = automationId,
                Tag = value,
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "ReaderMediaSidebarPlacement",
                Command = new DelegateCommand(() => _writePlacement?.Invoke(value))
            };
            AutomationProperties.SetAutomationId(item, automationId);
            _settingsMenu.Items.Add(item);
            return item;
        }
    }

    private void RefreshPlacementMenuItems()
    {
        bool enabled = AllowsGearPlacementMenu && _readPlacement != null && _writePlacement != null;
        if (_placementSeparator != null) _placementSeparator.IsVisible = enabled;
        if (!enabled || _placementAutoItem == null || _placementSideItem == null || _placementBottomItem == null || _placementTopItem == null)
        {
            if (_placementAutoItem != null) _placementAutoItem.IsVisible = false;
            if (_placementSideItem != null) _placementSideItem.IsVisible = false;
            if (_placementBottomItem != null) _placementBottomItem.IsVisible = false;
            if (_placementTopItem != null) _placementTopItem.IsVisible = false;
            return;
        }
        MediaSidebarPlacement current = _readPlacement!();
        string groupLabel = Texts.T("media.sidebar.placement");
        string sideKey = _placementSideIsLeft?.Invoke() == true ? "settings.reader.mediaSidebarSide.left" : "detail.previewPlacementRight";
        Apply(_placementAutoItem, Texts.T("detail.previewPlacementAuto"), current == MediaSidebarPlacement.Auto);
        Apply(_placementSideItem, Texts.T(sideKey), current == MediaSidebarPlacement.Right);
        Apply(_placementBottomItem, Texts.T("detail.previewPlacementBottom"), current == MediaSidebarPlacement.Bottom);
        Apply(_placementTopItem, Texts.T("media.layout.dockTop"), current == MediaSidebarPlacement.Top);

        void Apply(MenuItem item, string label, bool selected)
        {
            item.IsVisible = item.Tag is MediaSidebarPlacement placement && PanelDockAvailability.AllowsPlacement(placement);
            item.Header = label;
            item.IsChecked = selected;
            string help = groupLabel + " · " + label;
            AutomationProperties.SetName(item, label);
            AutomationProperties.SetHelpText(item, help);
            ToolTip.SetTip(item, help);
        }
    }

    internal bool RouteInfoKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key) ||
            !CommandRouter.IsRoutingContextActive(this, e.Source)) return false;
        var bindings = ShortcutService.Current;
        if (bindings.Matches(e, "media.sidebar.info", _decision.KeyContext)) ToggleFactsFromShortcut(IsEffectivelyVisible);
        else return false;
        e.Handled = true;
        return true;
    }

    internal bool IsInfoMenuSource(object? source) =>
        source is Visual visual && (InBar(InfoToggle, visual) || InBar(SettingsButton, visual));

    internal bool IsOverlaySource(object? source) => source is Visual visual &&
        (InBar(_headBar, visual) || InBar(_details, visual) || InBar(_closeFace, visual));

    private static bool InBar(Visual bar, Visual source) => bar == source || bar.IsVisualAncestorOf(source);

    private static ThemeVariantScope BarScope(Control content) => new() { RequestedThemeVariant = ThemeVariant.Default, Child = content };

    private void InitializeFactsFlyout()
    {
        _frame.Focusable = true;
        InfoToggle.Click += (_, _) => ToggleDetails();
        AutomationProperties.SetAutomationId(_extraGrid, _extraGrid.Name);
        _extraFacts.Children.Insert(0, _extraGrid);
        _info.Children.Add(_extraFacts);
        FactsFlyout.Body.Content = _info;
        FactsFlyout.Opened += (_, _) =>
        {
            UpdateBottomVideoFacts();
            InfoVisibilityChanged?.Invoke();
        };
        FactsFlyout.Closed += (_, _) =>
        {
            InfoToggle.IsChecked = false;
            CancelBottomVideoRead();
            InfoVisibilityChanged?.Invoke();
        };
        DetachedFromVisualTree += (_, _) => FactsFlyout.Hide();
    }

    private bool _overlayChromeInitialized;

    private void InitializeOverlayChrome()
    {
        if (_overlayChromeInitialized) return;
        _overlayChromeInitialized = true;
        SetHeadBarBackground("Workspace.MediaBarScrim");
        _headBar.Child = BarScope(_header);
        _layout.Children.Add(_dockedHead);
        InitializeSettingsMenu();
        AddHandler(PointerMovedEvent, (_, _) => OnPointerActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerEntered += (_, _) => OnPointerActivity();
        PointerExited += (_, _) =>
        {
            _pressedPointers.RemoveWhere(pointer => pointer.Captured == null);
            _idle = _idle with { LastActivity = Stopwatch.GetTimestamp(), Leaving = true };
        };
        AddHandler(PointerWheelChangedEvent, (_, _) => OnPointerActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _pressedPointers.Add(e.Pointer);
            OnPointerActivity();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            _pressedPointers.Remove(e.Pointer);
            _idle = new(Stopwatch.GetTimestamp());
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, e) => _pressedPointers.Remove(e.Pointer),
            RoutingStrategies.Direct, handledEventsToo: true);
        GotFocus += (_, _) => RevealBars();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (UsesCompactStage) ObserveStageKey(e);
            else if (_overlayHidden && e.Key == Key.Tab) RevealBars();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AttachedToVisualTree += (_, _) => RevealBars();
        DetachedFromVisualTree += (_, _) => _pressedPointers.Clear();
        PropertyChanged += (_, change) =>
        {
            if (change.Property != IsVisibleProperty) return;
            RefreshStageHeaderExposure();
            if (IsVisible) { RevealBars(); RefreshDecisions(); }
            else
            {
                StageBar?.PresentRating(null, null);
                _hideOverlay.Stop();
                _showFactsWhenReady = false;
                FactsFlyout.Hide();
                CloseHover();
                ClearBottomTagEditor();
                CancelBottomVideoRead();
                _pressedPointers.Clear();
            }
        };
        _hideOverlay.Tick += (_, _) => ObserveIdle(Stopwatch.GetTimestamp());
    }

    private void InitializeInfo()
    {
        InitializeFactsFlyout();
        foreach (Control control in new Control[] { _expandedRows, _infoBar.Expand, _allTags })
            AutomationProperties.SetAutomationId(control, control.Name);
        _expandedRows.Content = new StackPanel
        {
            Margin = new Thickness(WorkspaceMetrics.Space8), Children = { _allTags }
        };
        _dockedExpansion.Child = _expandedRows;
        _metadataBody.Children.AddRange([_dockedExpansion, _infoBar, _tagsReadNotice]);
        if (UsesTagFlyout)
        {
            _decisionError.VerticalAlignment = VerticalAlignment.Bottom;
            _overlayLayer.Children.Add(_decisionError);
        }
        else _metadataBody.Children.Add(_decisionError);
        _metadataSlot.Content = _metadataBody;
        _details.Child = BarScope(_metadataSlot);
        _hoverPopup.PlacementTarget = _details;
        _hoverPopup.Child = _hoverSurface;
        _layout.Children.Add(_hoverPopup);
        _infoBar.Expand.Click += (_, _) =>
        {
            if (TagsRequested && !Pinned)
            {
                _expandedTagsRevision = null;
                UpdateExpansion();
                return;
            }
            bool pinned = !Pinned;
            bool restoreFocus = _infoBar.Expand.IsFocused;
            _expandedTagsRevision = null;
            _hovered = false;
            _expansionTimer.Stop();
            ConfigureInfo(_infoPreferences with { MediaSidebarPinned = pinned });
            SaveSidebarSetting?.Invoke(config => config.MediaSidebarPinned = pinned);
            if (restoreFocus)
            {
                TopLevel.GetTopLevel(this)?.UpdateLayout();
                Control target = (pinned ? _allTags.Children.FirstOrDefault() : null) ?? _infoBar.Expand;
                if (target.Focus(NavigationMethod.Tab)) target.BringIntoView();
            }
        };
        foreach (Control surface in new[] { _details, _hoverSurface })
        {
            surface.PointerEntered += (_, _) => ScheduleExpansion();
            surface.PointerExited += (_, _) => ScheduleExpansion();
        }
        _expansionTimer.Tick += (_, _) =>
        {
            if (HasBarPopup() || _pressedPointers.Count != 0) return;
            _expansionTimer.Stop();
            _hovered = _details.IsPointerOver || _hoverSurface.IsPointerOver;
            UpdateExpansion();
        };
        DetachedFromVisualTree += (_, _) => CloseHover();
        bool resetMetadataHeight = false;
        DeferredLayoutUpdate update = new(() =>
        {
            bool resetHeight = resetMetadataHeight;
            resetMetadataHeight = false;
            if (!this.IsAttachedToVisualTree()) return;
            if (resetHeight) _metadataSlot.ClearValue(HeightProperty);
            PositionBars();
            UpdateExpansion();
        });
        _details.SizeChanged += (_, _) => update.Request();
        SizeChanged += (_, _) =>
        {
            resetMetadataHeight = true;
            update.Request();
        };
        AttachedToVisualTree += (_, _) => { resetMetadataHeight = true; update.Request(); };
        InitializeBottomDetails();
        _closeFace.Child = BarScope(Close);
        _frame.Children.Add(_overlayLayer);
        InitializeOverlayChrome();
        _frame.SizeChanged += (_, _) => update.Request();
        PositionBars();
    }

    private void ScheduleExpansion()
    {
        _expansionTimer.Stop();
        if (UsesTagFlyout || _horizontalContentApplied || Pinned || TagsRequested || !_details.IsVisible || !_infoBar.Expand.IsVisible) return;
        _expansionTimer.Start();
    }

    private void ShowAllTags()
    {
        if (_tags is not { Count: > 0 }) return;
        if (UsesCompactStage && _tagsSection is { Expanded: true } section)
        {
            _sections!.Select(section, true);
            section.ShowAllTags();
            RevealBars();
            return;
        }
        _metadataSlot.ClearValue(HeightProperty);
        _expandedTagsRevision = _mediumRevision;
        _expansionTimer.Stop();
        _hovered = false;
        RevealBars();
        _expandedRows.Offset = default;
        _frame.Focus();
    }

    internal MenuItem? ExpandedTagsMenuItem(MediaMenuSession session, Func<Func<Task>, Task> run)
    {
        if (UsesTagFlyout || _keepInlineEditor && !IsPictureVisiblyExposed || _tags is not { Count: > 0 }) return null;
        const string id = "media.sidebar.showAllTags";
        bool collapse = TagsRequested && !Pinned;
        int revision = _mediumRevision;
        return MediaMenuBuilder.ContextItem(session, id, Texts.T(collapse ? "action.hideDetails" : id), () =>
        {
            if (revision != _mediumRevision) return Task.CompletedTask;
            if (collapse)
            {
                CloseHover();
                _frame.Focus();
            }
            else ShowAllTags();
            return Task.CompletedTask;
        }, () => revision == _mediumRevision, run, icon: "tag");
    }

    private void PopulateExpandedTags()
    {
        _allTags.Children.Clear();
        foreach (string tag in (_keepInlineEditor && !IsPictureVisiblyExposed ? null : _tags) ?? Array.Empty<string>())
        {
            Button chip = MediaInfoBar.CreateTagChip("ReaderMediaSidebarExpandedTag", tag);
            InstallTagMenu(chip, tag);
            _allTags.Children.Add(chip);
        }
        _allTags.IsVisible = _bottomTagSlot.Content == null && _allTags.Children.Count > 0;
    }

    private void CloseHover()
    {
        _expansionTimer.Stop();
        _hovered = false;
        _expandedTagsRevision = null;
        UpdateExpansion();
    }

    private void UpdateExpansion()
    {
        if (UsesTagFlyout || _readingMetadata || _presentingMetadata || _horizontalContentApplied) return;
        bool content = _fileName.Length > 0 && _tags is { Count: > 0 };
        bool docked = Pinned || TagsRequested;
        bool open = content && _details.IsVisible && (docked || _hovered);
        bool hover = open && !docked;
        if (open && !_expandedRows.IsVisible) PopulateExpandedTags();
        _expandedRows.MaxHeight = Math.Max(0, Bounds.Height * _infoPreferences.MediaSidebarInfoMaximumShare / 100);
        _expandedRows.IsVisible = open;
        // The hover popup layers above native video. Explicit expansion shares the pinned layout.
        if (!hover) _hoverPopup.IsOpen = false;
        Border parent = hover ? _hoverSurface : _dockedExpansion;
        if (!ReferenceEquals(parent.Child, _expandedRows))
        {
            if (_expandedRows.Parent is Border previous) previous.Child = null;
            parent.Child = _expandedRows;
        }
        if (hover)
        {
            _hoverSurface.Width = _details.Bounds.Width;
            _hoverPopup.IsOpen = true;
        }
        _infoBar.Expand.IsVisible = content;
        _infoBar.ShowExpansion(open, docked);
    }

    internal bool TryDismissFlyout()
    {
        if (FactsFlyout.IsOpen) { FactsFlyout.Hide(); return true; }
        if (_settingsMenu.IsOpen) { _settingsMenu.Hide(); return true; }
        if (ColorLabelEditor?.Flyout is MenuFlyout { IsOpen: true } colorMenu) { colorMenu.Hide(); return true; }
        if (StageBar?.DirectColorEditor?.Flyout is MenuFlyout { IsOpen: true } stageColorMenu) { stageColorMenu.Hide(); return true; }
        if (_hoverPopup.IsOpen) { _hoverPopup.IsOpen = false; return true; }
        if (TopLevel.GetTopLevel(this)?.OpenedPopups.FirstOrDefault(p =>
            p.IsOpen && p.Child is not ToolTip && p.PlacementTarget is Control anchor
            && OwnsPopupAnchor(anchor)) is { } popup)
        {
            popup.IsOpen = false;
            return true;
        }
        return TryCloseStageDrawer();
    }

    private bool OwnsPopupAnchor(Control anchor) => InBar(this, anchor) || InBar(_hoverSurface, anchor)
        || _sectionLayout is { IsCompactDock: true } stage && InBar(stage, anchor);

    private bool HasBarPopup(bool includeToolTips = false) => _cancelTagEditor != null || _settingsMenu.IsOpen || FactsFlyout.IsOpen
        || QuickTagPopover.Current is { IsOpen: true } tags && OwnsPopupAnchor(tags.Anchor)
        || ColorLabelEditor?.Flyout is MenuFlyout { IsOpen: true } || StageBar?.DirectColorEditor?.Flyout is MenuFlyout { IsOpen: true }
        || _sectionBar?.DirectColorEditor?.Flyout is MenuFlyout { IsOpen: true }
        || _sectionBar?.More?.ContextMenu is { IsOpen: true } || TopLevel.GetTopLevel(this)?.OpenedPopups.Any(p =>
            p != _hoverPopup && (includeToolTips || p.Child is not ToolTip) && p.PlacementTarget is Control anchor
            && OwnsPopupAnchor(anchor)) == true;

    // A native Windows video draws over sibling controls. Keep them reachable while that player owns the frame.
    internal bool FitDockFrame { get; init; }

    private bool UseOverlayBars => UsesCompactStage ? UseCompactStageOverlay : !_dockStageHeader && (!_isBottomDock || FitDockFrame) && !_postWithoutMedia && (FitDockFrame || _infoPreferences.MediaSidebarAutoHide)
        && !(OperatingSystem.IsWindows() && _factPlayer != null);

    private bool DockFoot => UsesCompactStage || (_isBottomDock && _rateAndTag == null && !_stageFacts) || !UseOverlayBars || Pinned && !FitDockFrame;

    private void ApplyContentColumns()
    {
        bool horizontal = false;
        if (_keepInlineEditor && _isBottomDock && !_postWithoutMedia && _fileName.Length > 0)
        {
            // The host allocates this width before the panel is arranged.
            double width = _bottomDockWidth;
            horizontal = AdaptiveMediaDockRules.FitsHorizontalContent(width, _horizontalContentFit);
            if (width > 0) _horizontalContentFit = horizontal;
        }
        if (horizontal == _horizontalContentApplied)
        {
            MoveTagDockContents();
            return;
        }
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control active
            && (InBar(_headBar, active) || InBar(_details, active) || InBar(_bottomTagSlot, active)
                || ReferenceEquals(active, Open)) ? active : null;
        NavigationMethod focusMethod = WorkspaceFocusInput.ForTransfer(focused);
        _horizontalContentApplied = horizontal;
        _bottomColumns.HasDetails = horizontal;
        _bottomColumns.InvalidateMeasure();
        _metadataSlot.ClearValue(HeightProperty);
        if (_adaptiveDock == null) _metadataSlot.Offset = default;
        _expansionTimer.Stop();
        _hovered = false;
        _hoverPopup.IsOpen = false;
        _expandedRows.IsVisible = false;

        var expansion = (StackPanel)_expandedRows.Content!;
        if (horizontal)
        {
            MoveTagDockContents();
            if (ReferenceEquals(_bottomTagSlot.Parent, _metadataBody))
            {
                _metadataBody.Children.Remove(_bottomTagSlot);
                _bottomDetails.Children.Add(_bottomTagSlot);
            }
            _metadataBody.Children.Remove(_tagsReadNotice);
            _metadataBody.Children.Remove(_decisionError);
            expansion.Children.Clear();
            _bottomDetails.Children.Insert(1, _decisionError);
            _bottomDetails.Children.Insert(2, _allTags);
            _bottomDetails.Children.Insert(4, _tagsReadNotice);
            _metadataBody.Children.Add(_bottomDetails);
            // r93 / 0749240d7: with the shared stage bar ♡, rating, label and ⤢ stay in the bar; only the inline tag editor stands beside the picture.
            if (_stageBar == null)
            {
                _header.TakeDecisionActions(_headerFavorite, Open);
                _headerFavorite.SetCaption(null);
                _headerFavorite.Width = WorkspaceMetrics.InputHeight;
                _headerFavorite.Padding = default;
                _headerFavorite.Classes.Add(WorkspaceIcons.SquareClass);
                _headerFavorite.Focusable = _headerFavorite.IsTabStop = true;
                _bottomRating.Children.Add(_headerFavorite);
            }
            if (!_keepInlineEditor) _infoBar.MoveDecisionsTo(_bottomRating, _bottomDecisions);
            if (_keepInlineEditor && StageBar == null && ColorLabelEditor is { } label)
            {
                label.MinWidth = DecisionLabelMinimumWidth;
                label.MaxWidth = DecisionLabelMaximumWidth;
                label.HorizontalAlignment = HorizontalAlignment.Right;
                label.VerticalAlignment = VerticalAlignment.Center;
            }
            PopulateExpandedTags();
        }
        else
        {
            if (_tagDock == null)
            {
                if (_adaptiveDock != null && _bottomTagSlot.Content is QuickTagSurface)
                {
                    _bottomDetails.Children.Remove(_bottomTagSlot);
                    _metadataBody.Children.Add(_bottomTagSlot);
                }
                else ClearBottomTagEditor();
            }
            if (!FactsFlyout.IsOpen) CancelBottomVideoRead();
            _metadataBody.Children.Remove(_bottomDetails);
            _bottomDetails.Children.Remove(_decisionError);
            _bottomDetails.Children.Remove(_allTags);
            _bottomDetails.Children.Remove(_tagsReadNotice);
            expansion.Children.Add(_allTags);
            _metadataBody.Children.Insert(2, _tagsReadNotice);
            _metadataBody.Children.Add(_decisionError);
            if (_stageBar == null)
            {
                _bottomRating.Children.Remove(_headerFavorite);
                _header.RestoreDecisionActions(_headerFavorite, InfoToggle, _frameOnly ? null : Open);
            }
            if (!_keepInlineEditor) _infoBar.RestoreDecisions();
            if (_keepInlineEditor && StageBar == null && ColorLabelEditor is { } label)
            {
                label.ClearValue(MinWidthProperty);
                label.ClearValue(MaxWidthProperty);
                label.ClearValue(HorizontalAlignmentProperty);
                label.ClearValue(VerticalAlignmentProperty);
            }
        }
        MoveTagDockContents();
        PlaceDecisionStrip();
        ApplyEditorRows();
        UpdateBottomTagNotice();
        _dockedExpansion.IsVisible = !horizontal;
        _header.InvalidateMeasure();
        ToolTip.SetTip(_heading, horizontal ? null : _heading.Text);
        _infoBar.IsVisible = !horizontal;
        _details.Classes.Set("media-sidebar-overlay", !DockFoot);
        _details[!BackgroundProperty] = new DynamicResourceExtension(horizontal ? "Workspace.Background"
            : DockFoot ? "Workspace.Card" : "Workspace.MediaBarScrim");
        if (horizontal) _details.CornerRadius = default;
        else _details[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.ControlBottom");
        PositionBars();
        _configureBottomColorLabel?.Invoke();
        UpdateBottomTags();
        if (focused != null && (!focused.IsFocused || !focused.IsAttachedToVisualTree() || !focused.IsEffectivelyVisible))
        {
            RestoreDockFocus(focused, focusMethod, fallback: _frame);
        }
    }

    private void PositionBars()
    {
        if (_stageSurfaceOnly && !UsesCompactStage) return;
        if (_mediaPostDock != null) Grid.SetRow(_bottomColumns, 0);
        bool overlay = UseOverlayBars;
        // A live tag flyout follows its anchor. Leave its bar attached until the editor closes.
        Control? tagAnchor = _adaptiveDock != null ? _tagEditorAnchor : null;
        if (tagAnchor != null && InBar(_headBar, tagAnchor))
            overlay = ReferenceEquals(_headBar.Parent, _stageHeaderLayer ?? _overlayLayer);
        Panel head = overlay ? _stageHeaderLayer ?? _overlayLayer : _dockedHead;
        bool dockFoot = DockFoot;
        MediaStageLayout? sideEditor = _tagDock == null && _keepInlineEditor && !_isBottomDock && dockFoot ? _sectionLayout : null;
        Panel foot = _horizontalContentApplied ? _bottomColumns : (Panel?)sideEditor ?? (dockFoot ? _layout : _overlayLayer);
        if (_keepInlineEditor && _sectionLayout != null) _sectionLayout.SideEditor = sideEditor == null ? null : _details;
        bool moveHead = _headBar.Parent != head;
        bool moveDetails = !_stageSurfaceOnly && !_usesSectionPostDock && _details.Parent != foot;
        Control? focused = null;
        NavigationMethod focusMethod = NavigationMethod.Unspecified;
        Vector? metadataOffset = null;
        if (moveHead || moveDetails)
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control active
                && ((moveHead && (InBar(_headBar, active) || InBar(_closeFace, active)))
                    || (moveDetails && InBar(_details, active))))
            {
                focused = active;
                focusMethod = WorkspaceFocusInput.ForTransfer(active);
            }
            if (moveDetails) metadataOffset = _metadataSlot.Offset;
        }
        if (moveHead)
        {
            (_headBar.Parent as Panel)?.Children.Remove(_headBar);
            (_closeFace.Parent as Panel)?.Children.Remove(_closeFace);
            head.Children.Add(_headBar);
            if (!_usesSectionPostDock && !_stageSurfaceOnly) head.Children.Add(_closeFace);
            _headBar.Classes.Set("media-sidebar-overlay", overlay && !UsesCompactStage);
            if (!UsesCompactStage)
                SetHeadBarBackground(_dockStageHeader ? "Workspace.Panel" : overlay ? "Workspace.MediaBarScrim" : "Workspace.Card");
            // r87: a dock stage starts directly under its header (design 2.3, no inset).
            _card.Margin = overlay || _frameOnly || _dockStage ? default : new Thickness(0, WorkspaceMetrics.Space8, 0, 0);
        }
        if (moveDetails)
        {
            (_details.Parent as Panel)?.Children.Remove(_details);
            Grid.SetRow(_details, dockFoot ? 2 : 0);
            // In the overlay layer the floating close action stays above both bars.
            if (foot == head) foot.Children.Insert(foot.Children.IndexOf(_closeFace), _details);
            else foot.Children.Add(_details);
            _details.Classes.Set("media-sidebar-overlay", !dockFoot);
            _details[!BackgroundProperty] = new DynamicResourceExtension(_horizontalContentApplied ? "Workspace.Background"
                : dockFoot ? "Workspace.Card" : "Workspace.MediaBarScrim");
            _details.Margin = dockFoot ? new Thickness(0, WorkspaceMetrics.Space8, 0, 0) : default;
            _details.VerticalAlignment = dockFoot ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
            if (_horizontalContentApplied) _details.CornerRadius = default;
            else _details[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.ControlBottom");
        }
        if (metadataOffset is { } savedOffset) _metadataSlot.Offset = savedOffset;
        if (focused != null) RestoreDockFocus(focused, focusMethod);
        PositionCompactStageChrome();
        double inset = _frame.Bounds.Width < WorkspaceMetrics.MediaFactStackWidth ? WorkspaceMetrics.Space4 : WorkspaceMetrics.Space8;
        if (_dockStageHeader)
        {
            _headBar.Padding = new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space4, 0);
            _headBar.CornerRadius = default;
            _card.Margin = default;
            return;
        }
        _headBar.Padding = new Thickness(inset, WorkspaceMetrics.Space4);
        _closeFace.Margin = new Thickness(0, WorkspaceMetrics.Space4, inset, 0);
    }

    private static void RestoreDockFocus(Control target, NavigationMethod method, Control? fallback = null)
    {
        bool TryFocus(Control control) => control.IsAttachedToVisualTree() && control.IsEffectivelyVisible
            && control.IsEffectivelyEnabled && control.Focus(method);
        if (TryFocus(target)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!TryFocus(target) && fallback != null) TryFocus(fallback);
        }, DispatcherPriority.Loaded);
    }

    private void OnPointerActivity()
    {
        if (!UseOverlayBars) return;
        if (_overlayHidden || _fadeStarted.HasValue) RevealBars();
        else _idle = _idle with { LastActivity = Stopwatch.GetTimestamp(), Leaving = false };
    }

    internal void RevealBars()
    {
        _idle = new(Stopwatch.GetTimestamp());
        _fadeStarted = null;
        _overlayHidden = false;
        _headBar.Opacity = _details.Opacity = 1;
        SetCompactStageControls(shown: true, hitTest: true);
        UpdateInfoLayout();
        bool autoHide = _infoPreferences.MediaSidebarAutoHide && (!UsesCompactStage || _infoPreferences.MediaControlsHideMs > 0);
        if (UseOverlayBars && autoHide && IsEffectivelyVisible && this.IsAttachedToVisualTree()) _hideOverlay.Start();
        else _hideOverlay.Stop();
    }

    internal void ObserveIdle(long now)
    {
        bool autoHide = _infoPreferences.MediaSidebarAutoHide && (!UsesCompactStage || _infoPreferences.MediaControlsHideMs > 0);
        if (!UseOverlayBars || !autoHide || !IsEffectivelyVisible || !this.IsAttachedToVisualTree())
        {
            if (_overlayHidden || _fadeStarted.HasValue) RevealBars();
            else _hideOverlay.Stop();
            return;
        }
        bool compact = UsesCompactStage;
        bool popup = (!DockFoot && TagsRequested && _expandedRows.IsVisible) || _hoverPopup.IsOpen || HasBarPopup(includeToolTips: true);
        bool focused = _details.IsKeyboardFocusWithin || _headBar.IsKeyboardFocusWithin || _closeFace.IsKeyboardFocusWithin;
        _idle = _idle.Observe(now, compact ? _infoPreferences.MediaControlsHideMs : _infoPreferences.ControlsIdleHideMs,
            _headBar.IsPointerOver || _details.IsPointerOver || _closeFace.IsPointerOver, _pressedPointers.Count != 0,
            popup || focused || compact && (_sectionLayout!.HoldsCompactControls || _videoRow.IsKeyboardFocusWithin), out bool hide, compact);
        if (!hide || (!DockFoot && _decisionError.IsVisible) || HasStatus)
        {
            if (_fadeStarted.HasValue) RevealBars();
            return;
        }
        TimeSpan duration = MotionRuntime.NormalDuration(_headBar, MotionCategory.Surfaces);
        if (duration > TimeSpan.Zero)
        {
            if (!_fadeStarted.HasValue)
            {
                _fadeStarted = now;
                _fadeDuration = duration;
                _headBar.Opacity = 0;
                if (!DockFoot) _details.Opacity = 0;
                SetCompactStageControls(shown: false, hitTest: true);
            }
            if (Stopwatch.GetElapsedTime(_fadeStarted.Value, now) < _fadeDuration) return;
        }
        _overlayHidden = true;
        SetCompactStageControls(shown: false, hitTest: false);
        _hideOverlay.Stop();
        UpdateInfoLayout();
    }

    private void LocalizeInfo()
    {
        _header.Localize();
        _sectionLayout?.Localize();
        _tagDock?.Localize();
        if (_sections != null)
            foreach (MediaInfoSection section in _sections.Sections) section.Localize();
        if (_sectionBar?.RateAndTag == _rateAndTagButton)
            CommandBindings.ObservePresentation(_rateAndTagButton,
                () => MediaStageBar.LabelTags(_rateAndTagButton, _decision.KeyContext ?? "media"));
        else
            CommandBindings.Apply(_rateAndTagButton, "media.rating.edit", iconOnly: true, keyContext: _decision.KeyContext);
        string menu = Texts.T(_mediaPostDock == null && _sectionLayout == null ? "media.sidebar.settings" : "media.layout.name");
        if (StageBar?.RateAndTag == _rateAndTagButton) MediaStageBar.LabelTags(_rateAndTagButton, _decision.KeyContext ?? "media");
        ToolTip.SetTip(SettingsButton, menu);
        AutomationProperties.SetName(SettingsButton, menu);
        CommandBindings.Apply(InfoToggle, "media.sidebar.info", iconOnly: true);
        if (_sectionBar?.Gallery == Open)
        {
            void LabelEnlarge()
            {
                string tip = CommandBindings.Tooltip("gallery.open");
                ToolTip.SetTip(Open, tip);
                AutomationProperties.SetName(Open, CommandCatalog.Label("gallery.open"));
                AutomationProperties.SetHelpText(Open, tip);
            }
            LabelEnlarge();
            CommandBindings.ObservePresentation(Open, LabelEnlarge);
        }
        else CommandBindings.Apply(Open, "gallery.open", iconOnly: true);
        ToolTip.SetTip(InfoToggle, CommandBindings.Tooltip("media.sidebar.info"));
        UpdateInfoLayout();
    }

    private void UpdateInfoLayout()
    {
        if (_frameOnly && !_stageFacts) return;
        ApplyContentColumns();
        _headBar.IsVisible = _dockStageHeader || !_frameOnly && !_overlayHidden;
        _closeFace.IsVisible = !_frameOnly && !_dockStageHeader;
        _details.IsVisible = !SideTagDockActive && !UsesTagFlyout && (DockFoot || !_overlayHidden) && _fileName.Length > 0;
        _infoBar.IsVisible = !UsesTagFlyout && !_horizontalContentApplied;
        _tagsReadNotice.IsVisible = !UsesTagFlyout && _tagsReadNotice.Text?.Length > 0;
        _headerFavorite.IsVisible = _rateAndTag == null && !_frameOnly && !_postWithoutMedia;
        bool hasMedia = !_postWithoutMedia && _fileName.Length > 0;
        // As in Downloads and on the Media page the bar stands only under something shown (a medium, or a post to step on from).
        if (_stageBar != null) _stageBar.IsVisible = hasMedia || _postLine.Length > 0;
        InfoToggle.IsVisible = hasMedia && (!_dockStage || _bitmap != null || _factPlayer != null);
        if (hasMedia && _showFactsWhenReady && (!_dockStage || _bitmap != null))
        {
            _showFactsWhenReady = false;
            int revision = _mediumRevision;
            Dispatcher.UIThread.Post(() =>
            {
                if (revision == _mediumRevision && IsEffectivelyVisible && !FactsFlyout.IsOpen) ToggleDetails();
            }, DispatcherPriority.Loaded);
        }
        _rateAndTagButton.IsVisible = _rateAndTag == null && !_stageFacts && UsesTagFlyout && hasMedia;
        _rateAndTagButton.IsEnabled = CanUseMediaActions && OpenTagsAsync != null;
        _closeFace.Classes.Set("floating", _overlayHidden);
        if (!_details.IsVisible)
        {
            _expansionTimer.Stop();
            _hovered = false;
        }
        UpdateExpansion();
        UpdateBottomTags();
        UpdateBottomVideoFacts();
        UpdateBadges();
    }
}
