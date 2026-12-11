using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using MeowChan.Desktop.Feedback;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const double SidebarGap = MediaPage.HandleWidth;
    private const double SidebarHitsMinimum = 480;
    // The panel stays beside the hits while both fit with the smallest panel width (480 + 8 + 240 = 728 DIP).
    private const double SidebarPageMinimum = SidebarHitsMinimum + SidebarGap + Config.MediaPanelWidthMinimum;

    private readonly BooruMediaSidebar _mediaSidebar = new();
    private readonly Grid _mediaSidebarColumn = new()
    {
        ColumnDefinitions = new ColumnDefinitions("*,0,0"),
        RowDefinitions = new RowDefinitions("*,0,0")
    };
    private readonly BooruGalleryHitsDock _galleryHitsDock = new() { IsVisible = false };
    private PanelResizeGrip? _galleryDockGrip;
    private (int Height, bool Open, BooruGalleryDockView View) _galleryDockPreferences =
        (Config.BooruGalleryDockHeightDefault, true, BooruGalleryDockView.Tiles);
    private (double Start, double Raw)? _galleryDockDrag;
    private int _savingGalleryDock;
    // "Details", as the same area is called in Downloads and the reader (one switch for list, grid and gallery).
    private readonly ToggleButton _mediaToggle = new() { Name = "BooruMediaToggle", Classes = { "toolbar-toggle" } };
    private readonly ToolbarLabel _detailsLabel = new("panel-right");
    private bool _sidebarRefreshQueued;
    private bool _sidebarRefreshing;
    private MediaSidebarPlacement _mediaSidebarPlacement = MediaSidebarPlacement.Auto;
    private int _mediaSidebarDockHeight = Config.BooruMediaSidebarDockHeightDefault;
    private readonly AdaptiveMediaDockState _mediaDockState = new();
    private AdaptivePanelDock? _sidebarDock;
    private bool _mediaSidebarLayoutLocked;
    private bool _sidebarAtBottom;
    private bool _sidebarAtTop;
    private bool _sidebarAtLeft;
    private bool _sidebarCollapsedByWidth;
    private bool _sidebarCollapsedByHeight;
    private readonly List<ContextMenuHost> _sidebarTagMenus = new();
    private readonly List<(Button Button, ChipOutline Outline, BooruTag Tag, string Category)> _sidebarTags = new();
    private readonly PressOpenedContextGate _sidebarContextPress = new();
    private ContextMenuHost? _sidebarViewMenu;
    private ContextMenuHost? _sidebarPictureMenu;
    // The overflow menu belongs to the post currently shown in the details panel.
    private ContextMenuHost? _sidebarPostMenu;
    private (BooruResultTarget Target, string Language, long Shortcuts, bool Horizontal, bool Gallery, bool CanLoad, bool CanView)? _sidebarActionsKey;
    private ResultCommand[] _sidebarActionCommands = [];
    private int _savingSidebarSections;
    private (BooruResultRevision Revision, BooruResultRowView Row, string Language, bool Saved, bool CanFindSimilar, long ShortcutsVersion, int MaximumPixels)? _sidebarContent;
    private (BooruResultTarget Target, string Language)? _sidebarTagContent;
    private (string Source, string Instance, BooruInputMode Mode, string Input)? _sidebarTagDraft;
    private bool _mediaSidebarOpen;
    private bool _sidebarShown;
    private (BooruResultRevision Revision, BooruPostKey Post)? _sidebarPreviewTarget;
    private Grid? _mediaLayout;
    private Grid? _mediaHitsHost;
    // Created when the sidebar is first shown: the GridSplitter type needs the platform cursor factory (R1, no window = no handle).
    private PanelResizeGrip? _mediaHandle;
    // Without a host this is the width in use (the default, then the last dragged one); with one, ReadMediaSidebarWidth wins.
    private int _mediaSidebarWidth = Config.MediaPanelWidthDefault;
    // The column values last assigned (null = hidden or bottom-docked); a search render with the same values leaves a dragged column alone.
    private (double Width, double Maximum, bool Left)? _mediaSidebarColumns;

    internal Action<bool>? SaveMediaSidebar { get; set; }
    internal Action<MediaSidebarPlacement, int>? SaveMediaSidebarDock { get; set; }
    internal Action<bool>? SaveMediaSidebarLayoutLock { get; set; }
    // The sidebar shares the media panel width with Media and Tagging (MediaLayout "pwidth", setting 240-900 DIP).
    internal Func<int>? ReadMediaSidebarWidth { get; set; }
    internal Action<int>? SaveMediaSidebarWidth { get; set; }
    internal QuickSettingsHost? MediaSidebarSettings { get; set; }

    internal Control DetailsPaneFocusTarget => _mediaSidebar.Close;
    internal Control DetailsPaneFocusScope => _mediaSidebarColumn;
    internal Control? ResultsPaneFocusScope => _mediaHitsHost;

    internal bool IsMediaSidebarShown => _mediaSidebar.IsVisible;
    internal bool IsMediaSidebarAtBottom => _sidebarAtBottom && !_sidebarAtTop;
    internal bool IsMediaSidebarCollapsedByWidth => _sidebarCollapsedByWidth;
    internal bool IsMediaSidebarCollapsedByHeight => _sidebarCollapsedByHeight;
    internal MediaSidebarPlacement MediaSidebarPlacement => _mediaSidebarPlacement;
    private bool MediaSidebarOnLeft => !PanelDockAvailability.UseRightSide(_mediaSidebarPlacement != MediaSidebarPlacement.Left);
    internal int MediaSidebarDockHeight => _mediaSidebarDockHeight;
    internal PanelResizeGrip? MediaSidebarResizeGrip => _mediaHandle;
    internal bool TryCancelMediaSidebarDrag() => _sidebarDock?.TryCancel() == true;

    internal void RestoreMediaSidebar(bool open)
    {
        if (_closed) return;
        _mediaSidebarOpen = open;
        RenderMediaSidebar(_model.Search.View);
    }

    internal void RestoreMediaSidebarDock(MediaSidebarPlacement placement, int dockHeight)
    {
        if (_closed) return;
        _mediaSidebarPlacement = Config.NormalizeBooruMediaSidebarPlacement(placement);
        _mediaSidebarDockHeight = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _mediaDockState.ResetAppliedBottom();
        if (_mediaLayout is not null) RenderMediaSidebar(_model.Search.View);
    }

    internal void ApplyMediaSidebarPlacement(MediaSidebarPlacement placement)
    {
        if (_closed) return;
        MediaSidebarPlacement normalized = Config.NormalizeBooruMediaSidebarPlacement(placement);
        if (_mediaSidebarPlacement == normalized) return;
        _mediaSidebarPlacement = normalized;
        _mediaDockState.ResetAppliedBottom();
        RenderMediaSidebar(_model.Search.View);
        SaveMediaSidebarDock?.Invoke(_mediaSidebarPlacement, _mediaSidebarDockHeight);
    }

    internal void ApplyMediaSidebarDockHeight(int height)
    {
        if (_closed) return;
        int clamped = AdaptiveMediaDockRules.ClampBottomHeight(height);
        _mediaSidebarDockHeight = clamped;
        _mediaDockState.ResetAppliedBottom();
        RenderMediaSidebar(_model.Search.View);
        SaveMediaSidebarDock?.Invoke(_mediaSidebarPlacement, _mediaSidebarDockHeight);
    }


    internal void SetMediaSidebarLayoutLock(bool locked, bool save = true)
    {
        if (_closed || _mediaSidebarLayoutLocked == locked) return;
        _mediaSidebarLayoutLocked = locked;
        _mediaDockState.ClearDrag();
        if (locked) _galleryDockDrag = null;
        _sidebarDock?.RefreshHeader();
        _mediaSidebar.SetStageLayoutLocked(locked);
        RenderMediaSidebar(_model.Search.View);
        if (save) SaveMediaSidebarLayoutLock?.Invoke(locked);
    }

    internal void ConfigureMediaStageBackdrop(Config config) =>
        _mediaSidebar.ConfigureStageBackdrop(config, () => _previewContent?.PreviewPrivacyEnabled == true);

    internal void RefreshMediaSidebarPreferences()
    {
        _mediaSidebar.RefreshStageWidth();
        if (!_closed && _mediaSidebar.IsEffectivelyVisible) RenderMediaSidebar(_model.Search.View);
    }

    internal void ConfigureMediaSidebarStageWidth(Func<double?> read, Func<double?, Task> save) =>
        _mediaSidebar.ConfigureStageWidth(read, save);

    private void InstallMediaSidebar(Grid layout, Grid hits)
    {
        _mediaLayout = layout;
        _mediaHitsHost = hits;
        _sidebarDock = new AdaptivePanelDock(_mediaSidebar, _mediaSidebar.HeaderRow, () => _mediaLayout,
            () => !_closed && IsSearchItem(_tabs.SelectedItem) && _mediaSidebar.IsEffectivelyVisible,
            MediaSidebarPlacementRoom, () => MediaSidebarOnLeft
                ? (MediaSidebarPlacement.Right, MediaPanelSide.Left)
                : (_mediaSidebarPlacement, MediaPanelSide.Right),
            (placement, side) => ApplyMediaSidebarPlacement(placement == MediaSidebarPlacement.Right && side == MediaPanelSide.Left
                ? MediaSidebarPlacement.Left : placement),
            () => _mediaSidebarLayoutLocked, locked => SetMediaSidebarLayoutLock(locked),
            () => CurrentSidebarResult()?.PostId is { } id ? Texts.T("booru.ui.post.title", id) : Texts.T("action.details"),
            includeLeft: true, namePrefix: "BooruMediaSidebarDrag");
        _mediaSidebar.InsertLayoutLock(_sidebarDock.LockIndicator);
        Grid.SetColumn(_mediaSidebarColumn, 2);
        Grid.SetRow(_galleryHitsDock, 2);
        _mediaSidebarColumn.Children.AddRange([_mediaSidebar, _galleryHitsDock]);
        _mediaSidebar.RevealScope = _galleryHitsDock.RevealScope = _previewReveals;
        DeferredLayoutUpdate fitDock = new(() =>
        {
            if (!_closed && _mediaSidebarColumn.IsAttachedToVisualTree()) FitGalleryDock();
        });
        _mediaSidebarColumn.SizeChanged += (_, e) => { if (e.HeightChanged || e.WidthChanged) fitDock.Request(); };
        _galleryHitsDock.OpenChanged = open =>
        {
            _galleryDockPreferences.Open = open;
            SaveGalleryDock(config => config.BooruGalleryDockOpen = open);
        };
        _galleryHitsDock.ViewChanged = view =>
        {
            _galleryDockPreferences.View = view;
            SaveGalleryDock(config => config.BooruGalleryDockView = view);
        };
        AutomationProperties.SetAutomationId(_mediaToggle, _mediaToggle.Name);
        _mediaToggle[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        _mediaToggle.MinHeight = _mediaToggle.MinWidth = 0;
        _mediaToggle.Padding = default;
        _mediaToggle.Content = _detailsLabel;
        IconButtons.Record(_mediaToggle, "panel-right");
        // The sidebar reports through this that the page is shown again: a width changed in Media, Tagging or the settings arrives here.
        // The gallery's stage reports its picture and sample through the same call.
        _mediaSidebar.AllowsMedia = _model.Search.IsMediaAllowed;
        _mediaSidebar.ConfigurePlayback(_model.Search, ReadPlaybackOptions, () => PlaybackGate?.VideoDecoding,
            target => CanPlayResults && _resultView != BooruResultView.Gallery && _sidebarContent is { } content
                && content.Revision == target.Revision && ReferenceEquals(content.Row.Post, target.Post));
        _mediaSidebar.PreviewDecodeFailed = (target, bytes) =>
            _model.Search.ReportPreviewDecodeFailure(target.Revision, target.Post.Identity, bytes);
        ThumbnailViewport.TrackWindow(_mediaSidebar, shown =>
        {
            _sidebarShown = shown;
            if (!shown) _sidebarPreviewTarget = null;
            else if (_sidebarContent is { } content) RequestSidebarPreview(content.Revision, content.Row);
        }, resumeAfterInput: true);
        _mediaSidebar.FactsRefreshRequested = () =>
        {
            RefreshSidebarFacts();
            RefreshSidebarStage();
            if (!_closed && _mediaSidebar.IsVisible && !_sidebarAtBottom)
                ApplyMediaSidebarSideColumns(visible: true);
        };
        // The header's check box toggles the same mark as Space on the stage, a tile or a list row.
        _mediaSidebar.SelectionToggled = postId =>
        {
            if (_closed || CurrentSidebarResult()?.PostId != postId) return;
            if (_resultView == BooruResultView.Gallery) _gallery.SelectionToggled?.Invoke(postId);
            else ToggleHitSelection(postId);
        };
        _mediaSidebar.TagsToggled = () =>
        {
            SaveSidebarSection(info: false, _mediaSidebar.TagsOpen);
            if (!_closed) RenderMediaSidebar(_model.Search.View);
        };
        _mediaSidebar.FactsToggled = () => SaveSidebarSection(info: true, _mediaSidebar.Info.IsChecked == true);
        _mediaSidebar.CreateSourceLink = CreateSidebarSourceLink;
        _mediaSidebar.RetrySampleRequested = () =>
        {
            if (_closed) return;
            if (_resultView == BooruResultView.Gallery) _gallery.RetrySample();
            else RenderMediaSidebar(_model.Search.View, requestSample: true);
        };
        _mediaSidebar.OpenOriginalSource = url =>
        {
            if (CurrentSidebarResult() is { } result)
                OpenActions.Start(() => OpenLinkAsync(url, result.Target), "booru.attribution");
        };
        layout.Children.Add(_mediaSidebarColumn);
        DeferredLayoutUpdate resizeSidebar = new(() =>
        {
            if (_closed || !layout.IsAttachedToVisualTree()) return;
            RenderMediaSidebar(_model.Search.View);
        });
        layout.SizeChanged += (_, e) => { if (e.WidthChanged || e.HeightChanged) resizeSidebar.Request(); };
        _mediaSidebar.DetachedFromVisualTree += (_, _) => ReleaseMediaSidebar();
        _mediaSidebar.AttachedToVisualTree += (_, _) => resizeSidebar.Request();
        _mediaToggle.Click += (_, _) => ToggleMediaSidebar();
        _sidebarViewMenu = new ContextMenuHost(_viewBar, ComposeViewOptions, resolveOrigin: () => _viewToggle);
        _mediaSidebar.Close.Click += (_, _) => SetMediaSidebarOpen(open: false, returnFocus: true);
        _mediaSidebar.Navigation.Step = StepMediaSidebarStage;
        KeyDown += OnMediaSidebarKeyDown;
        _mediaSidebar.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || ShortcutServiceCapturing()) return;
            e.Handled = true;
            ReturnFocusFromMediaSidebar();
        };
        Button picture = _mediaSidebar.OpenGallery;
        bool OpenSidebarGallery() => CurrentSidebarResult() is { } result && CanOpenResultMedia(result) && OpenGallery(result.PostId);
        picture.Click += (_, _) => OpenSidebarGallery();
        picture.DoubleTapped += (_, e) => e.Handled = OpenSidebarGallery();
        Control pictureContext = _mediaSidebar.PreviewContextAnchor;
        pictureContext.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (e.TryGetPosition(pictureContext, out Point _) && _sidebarContextPress.TryConsume()) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        pictureContext.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _sidebarContextPress.BeginPress();
            if (e.Handled || !ContextClick.IsPress(e, pictureContext)) return;
            _sidebarContextPress.MenuOpenedByPress(ContextClick.Button(e, pictureContext));
            e.Handled = true;
            _sidebarPictureMenu?.Show(atPointer: true);
        }, RoutingStrategies.Tunnel);
        pictureContext.AddHandler(PointerReleasedEvent, (_, e) => _sidebarContextPress.Released(e.InitialPressMouseButton),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _sidebarPictureMenu = ContextMenuHost.ForMedia(pictureContext, () =>
        {
            if (_sidebarContent is not { } content) return null;
            ResultActions result = new(this, BooruResultTarget.From(_model.Search.View, content.Row));
            bool Current() => _sidebarContent == content && SidebarResultIsCurrent(result);
            if (Current()) FocusSidebarHit(result.PostId);
            return BuildResultMediaMenu(result, picture, Current, () => CanOpenResultMedia(result) && OpenGallery(result.PostId));
        }, resolveOrigin: () => picture, fallbackFocus: () =>
        {
            if (CurrentSidebarResult() is { } result) FocusSidebarHit(result.PostId);
        });
    }

    private ResultActions? CurrentSidebarResult()
    {
        BooruSearchView view = _model.Search.View;
        if (_sidebarContent is not { } content || content.Revision != view.ResultRevision) return null;
        ResultActions result = new(this, BooruResultTarget.From(view, content.Row));
        return SidebarResultIsCurrent(result) ? result : null;
    }

    private ContextMenuBuilder? ComposeViewOptions()
    {
        if (!IsCurrentSearchSurface()) return null;
        ContextMenuBuilder menu = new();
        if (_mediaToggle.IsVisible)
        {
            menu.Check("booru.sidebar.toggle", Texts.T("action.details"), _mediaSidebarOpen,
                ToggleMediaSidebar, icon: "panel-right");
            menu.Section().GroupHeading("booru.sidebar.placement.heading", Texts.T("media.sidebar.placement"));
            AppendMediaSidebarDockMenu(menu);
        }
        if (_resultView == BooruResultView.Grid)
        {
            SearchMenuTarget target = CaptureSearchMenuTarget();
            bool Current() => IsCurrentSearchMenuTarget(target) && _resultView == BooruResultView.Grid;
            menu.Section().GroupHeading("booru.tiles.heading", Texts.T("booru.ui.tile.sizeName"));
            foreach ((MediaTileSize size, string key) in new[]
                     { (MediaTileSize.Small, "small"), (MediaTileSize.Medium, "medium"), (MediaTileSize.Large, "large") })
                menu.Radio("BooruTileSize", "booru.tiles." + key, Texts.T("media.layout.size." + key), size == _tileSize,
                    () => { if (Current()) ChooseTileSize(size); });
            menu.Section().GroupHeading("booru.tiles.fit.heading", Texts.T("booru.tiles.fit"));
            foreach ((BooruTileFit fit, string key) in new[] { (BooruTileFit.Crop, "crop"), (BooruTileFit.Letterbox, "letterbox") })
                menu.Radio("BooruTileFit", "booru.tiles.fit." + key, Texts.T("booru.tiles.fit." + key), fit == _tileFit,
                    () => { if (Current()) ChooseTileFit(fit); });
            menu.Section().GroupHeading("booru.tiles.info.heading", Texts.T("booru.tiles.info"));
            foreach ((BooruTileInfo info, string key) in new[] { (BooruTileInfo.Always, "always"), (BooruTileInfo.Hover, "hover"), (BooruTileInfo.Off, "off") })
                menu.Radio("BooruTileInfo", "booru.tiles.info." + key, Texts.T("booru.tiles.info." + key), info == _tileInfo,
                    () => { if (Current()) ChooseTileInfo(info); });
        }
        return menu;
    }

    private void AppendMediaSidebarDockMenu(ContextMenuBuilder menu)
    {
        if (_sidebarDock is { } dock) LayoutMenuBuilder.AppendTo(menu, dock.Menu(), dock.Apply);
    }

    private void RefreshSidebarFacts()
    {
        if (_closed || MediaSidebarSettings?.CurrentConfig() is not { } config) return;
        _mediaSidebar.InfoMaximumShare = config.MediaSidebarInfoMaximumShare;
        if (_savingSidebarSections > 0) return;
        _mediaSidebar.ShowFacts(config.BooruMediaInfoExpanded);
        _mediaSidebar.SetTagsOpen(config.BooruSourceTagsExpanded);
    }

    private void SaveSidebarSection(bool info, bool expanded)
    {
        if (_closed || MediaSidebarSettings is not { } host) return;
        _savingSidebarSections++;
        OpenActions.Start(async () =>
        {
            try
            {
                await host.SaveAsync(config =>
                {
                    if (info) config.BooruMediaInfoExpanded = expanded;
                    else config.BooruSourceTagsExpanded = expanded;
                });
            }
            finally
            {
                _savingSidebarSections--;
                if (!_closed) RenderMediaSidebar(_model.Search.View);
            }
        }, "booru.saveSidebarSections");
    }

    private void OnMediaSidebarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutServiceCapturing()
            || CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        if (bindings.Matches(e, PhotoSimilarityMenu.CommandId, "booru") && IsSearchItem(_tabs.SelectedItem)
            && CurrentFindSimilarResult() is { } similarTarget)
        {
            e.Handled = true;
            TryRunFindSimilar(similarTarget);
            return;
        }
        if (!_mediaToggle.IsEffectivelyVisible) return;
        if (bindings.Matches(e, "media.panel.toggle", "booru"))
        {
            e.Handled = true;
            ToggleMediaSidebar();
        }
        else if (bindings.Matches(e, "media.sidebar.info", "booru"))
        {
            e.Handled = true;
            bool wasShown = _mediaSidebar.IsEffectivelyVisible;
            SetMediaSidebarOpen(open: true, returnFocus: false);
            if (wasShown || _mediaSidebar.Info.IsChecked != true) _mediaSidebar.ToggleFacts();
        }
    }

    private ResultActions? CurrentFindSimilarResult()
    {
        if (_closed || !IsSearchItem(_tabs.SelectedItem)) return null;
        if (CurrentSidebarResult() is { } sidebar) return sidebar;
        BooruSearchView view = _model.Search.View;
        var rows = view.VisibleRows;
        if (rows.IsEmpty) return null;
        string? wanted = _resultView == BooruResultView.Gallery ? _gallery.CurrentPostId : _cursorPostId;
        BooruResultRowView? row = wanted is null ? rows[0] : rows.FirstOrDefault(candidate => candidate.Post.PostId == wanted) ?? rows[0];
        if (row == null) return null;
        ResultActions result = new(this, BooruResultTarget.From(view, row));
        return result.IsCurrent() ? result : null;
    }

    internal bool CanFindSimilarCursor() => CurrentFindSimilarResult()?.CanRun(ResultAction.FindSimilar) == true;

    internal bool TryFindSimilarCursor() => CurrentFindSimilarResult() is { } result && TryRunFindSimilar(result);

    private bool TryRunFindSimilar(ResultActions result)
    {
        if (result.Run(ResultAction.FindSimilar)) return true;
        if (result.CurrentRow() is { } row && result.HasFindSimilarHost && _model.Search.IsMediaAllowed(row.Post)
            && TryBeginLinkAction(out long revision))
        {
            string key = row.Load != BooruRowLoad.AlreadyLoaded ? "booru.crossLinks.missingLocal" : "phash.menu.reason.notPhoto";
            string argument = row.Load != BooruRowLoad.AlreadyLoaded ? result.PostId : string.Empty;
            SetLinkNote((key, argument, true), revision, CaptureResultLink(result.Target), null);
        }
        return false;
    }

    private void ToggleMediaSidebar()
    {
        if (_mediaToggle.IsEffectivelyVisible) SetMediaSidebarOpen(!_mediaSidebarOpen, _mediaSidebarColumn.IsKeyboardFocusWithin);
    }

    private void SetMediaSidebarOpen(bool open, bool returnFocus)
    {
        if (_closed || open == _mediaSidebarOpen) return;
        string? focusedPost = _sidebarContent?.Row.Post.PostId ?? _cursorPostId;
        _mediaSidebarOpen = open;
        RenderMediaSidebar(_model.Search.View);
        SaveMediaSidebar?.Invoke(open);
        if (!open && returnFocus && focusedPost != null) FocusSidebarHit(focusedPost);
    }

    private void ReturnFocusFromMediaSidebar()
    {
        string? post = _sidebarContent?.Row.Post.PostId
            ?? (_resultView == BooruResultView.Gallery ? _gallery.CurrentPostId : null)
            ?? _cursorPostId;
        if (post != null) FocusSidebarHit(post);
        else if (_resultView == BooruResultView.Gallery && ReferenceEquals(_gallery.Parent, _results)) FocusGalleryStage();
        else FocusSearchInput();
    }

    /// <summary>‹ ›: the previous or next hit; the cursor (and with it the list or grid) follows, the focus stays on the bar.</summary>
    private void StepMediaSidebarStage(int delta)
    {
        if (_closed || _resultView == BooruResultView.Gallery) return;
        BooruSearchView view = _model.Search.View with { Rows = _model.Search.View.VisibleRows };
        if (view.Rows.IsEmpty) return;
        int cursor = Math.Max(0, view.Rows.IndexWhere(row => row.Post.PostId == _cursorPostId));
        int target = Math.Clamp(cursor + Math.Sign(delta), 0, view.Rows.Length - 1);
        if (target == cursor) return;
        string postId = view.Rows[target].Post.PostId;
        SetCursor(postId, requestSidebarSample: true);
        ResultCards.FirstOrDefault(child => child.Name == "BooruResult:" + postId)?.BringIntoView();
    }

    private void FocusSidebarHit(string postId)
    {
        SetCursor(postId);
        FocusHit(postId);
    }

    private double MediaSidebarHostWidth() => _mediaLayout?.Bounds.Width ?? 0;

    private double MediaSidebarAvailableHeight()
    {
        double hostHeight = _mediaLayout?.Bounds.Height ?? 0;
        return AdaptiveMediaDockRules.AvailableVerticalRoom(hostHeight, 0, headerVisible: false);
    }

    private MediaPanelPlacementRoom MediaSidebarPlacementRoom() => MediaPanelPlacementRoom.Measure(
        MediaSidebarHostWidth(), SidebarPageMinimum, SidebarPageMinimum, MediaSidebarAvailableHeight(),
        currentlyOnSide: _mediaDockState.WasOnSide, currentlyAtBottom: _mediaDockState.WasAtBottom);

    private void RenderMediaSidebar(BooruSearchView view, bool requestSample = false)
    {
        view = view with { Rows = view.VisibleRows };
        bool gallery = _resultView == BooruResultView.Gallery;
        bool supported = !_closed && IsSearchItem(_tabs.SelectedItem) && !view.Rows.IsEmpty;
        _mediaToggle.IsVisible = supported;
        _mediaToggle.IsChecked = _mediaSidebarOpen;

        double hostWidth = MediaSidebarHostWidth();
        bool measured = hostWidth > 0;
        AdaptiveMediaDockPlan dockPlan = _mediaDockState.Resolve(
            panelEnabled: supported && _mediaSidebarOpen,
            placement: _mediaSidebarPlacement,
            hostWidth: hostWidth,
            nominalSideWidth: SidebarPageMinimum,
            hardMinimumSideWidth: SidebarPageMinimum,
            availableHeight: MediaSidebarAvailableHeight(),
            savedBottomHeight: _mediaSidebarDockHeight,
            recordHistory: supported && _mediaSidebarOpen && measured);

        bool visible = supported && _mediaSidebarOpen && dockPlan.IsShown;
        bool atBottom = visible && dockPlan.IsHorizontal;
        bool atTop = visible && dockPlan.IsTop;
        _sidebarCollapsedByWidth = supported && _mediaSidebarOpen && measured && !dockPlan.IsShown && dockPlan.CollapsedByWidth;
        _sidebarCollapsedByHeight = supported && _mediaSidebarOpen && measured && !dockPlan.IsShown && dockPlan.CollapsedByHeight;

        string? collapseHint = AdaptiveMediaDockGrip.CollapseHint(
            _sidebarCollapsedByWidth, _sidebarCollapsedByHeight,
            "media.layout.panel.collapsed", "media.layout.panel.collapsedHeight", SidebarPageMinimum);
        string label = Texts.T("action.details");
        SetSearchCaption(_detailsLabel, label);
        if (supported)
        {
            string state = Texts.T(_mediaSidebarOpen ? "booru.toolbar.hideDetails" : "booru.toolbar.showDetails");
            string tip = CommandBindings.Tooltip("media.panel.toggle", null, state, keyContext: "booru");
            if (!string.IsNullOrEmpty(collapseHint)) tip += " · " + collapseHint;
            _panelSlot.Describe(_mediaToggle, label, tip);
        }

        // Gone while the handle or the sidebar has the focus (height collapse or shortcut): the focus goes back to the hit.
        string? reclaimFocus = supported && !visible
            && (_mediaSidebarColumn.IsKeyboardFocusWithin || _mediaHandle?.IsKeyboardFocusWithin == true)
            ? _sidebarContent?.Row.Post.PostId ?? _cursorPostId : null;
        bool wasVisible = _mediaSidebar.IsVisible;
        bool atLeft = visible && !atBottom && MediaSidebarOnLeft;
        bool dockEdgeChanged = visible && wasVisible && (atBottom != _sidebarAtBottom || atTop != _sidebarAtTop || atLeft != _sidebarAtLeft);
        Vector? resultOffset = dockEdgeChanged && !gallery ? _resultScroll.Offset : null;
        Control? scrollAnchor = resultOffset is { Y: > 0 } previous && _tiles is { } tiles
            ? tiles.Children.FirstOrDefault(tile => tile.Bounds.Bottom > previous.Y)
            : null;
        double anchorTop = scrollAnchor?.Bounds.Top ?? 0;
        _sidebarAtBottom = atBottom;
        _sidebarAtTop = atTop;
        _sidebarAtLeft = atLeft;
        _mediaSidebar.IsBottomDock = atBottom;
        _mediaSidebarColumn.IsVisible = _mediaSidebar.IsVisible = visible;
        // The post's download is visible exactly once: in the panel while it is shown, else on the gallery stage.
        _gallery.ShowStageOverlays = gallery && supported && _gallery.CurrentPostId is not null && !visible;
        _mediaSidebar.Classes.Set(ToastHost.RightPaneClass, visible && !atBottom && !MediaSidebarOnLeft);
        _mediaSidebar.Classes.Set(ToastHost.BottomBarClass, visible && atBottom && !atTop);
        _mediaSidebar.Classes.Set(ToastHost.TopBarClass, visible && atTop);
        // In the gallery the stage shows the post: the panel holds no picture of its own and requests no sample. Back in the
        // list or grid the panel presents its post again, so it decodes its preview anew.
        if (_mediaSidebar.ShowPreview == gallery)
        {
            _sidebarContent = null;
            _sidebarPreviewTarget = null;
        }
        _mediaSidebar.ShowPreview = !gallery;
        if (visible && !wasVisible)
            MeowChan.Desktop.Motion.CompositionMotion.RevealDock(_mediaSidebar,
                atTop ? MeowChan.Desktop.Motion.DockEdge.Top
                : atBottom ? MeowChan.Desktop.Motion.DockEdge.Bottom
                : MediaSidebarOnLeft ? MeowChan.Desktop.Motion.DockEdge.Left : MeowChan.Desktop.Motion.DockEdge.Right);
        else if (!visible && wasVisible)
            MeowChan.Desktop.Motion.CompositionMotion.ResetDock(_mediaSidebar);
        ApplyMediaSidebarLayout(visible, dockPlan);
        RenderGalleryDock(view, visible && gallery);
        if (resultOffset is { } offset)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && _resultView != BooruResultView.Gallery && _resultScroll.IsAttachedToVisualTree())
                {
                    if (scrollAnchor is { IsEffectivelyVisible: true } && ReferenceEquals(scrollAnchor.Parent, _tiles))
                        offset += new Vector(0, scrollAnchor.Bounds.Top - anchorTop);
                    _resultScroll.Offset = offset;
                }
            }, DispatcherPriority.Loaded);
        if (!visible)
        {
            ReleaseMediaSidebar();
            if (reclaimFocus != null) FocusSidebarHit(reclaimFocus);
            return;
        }
        if (reclaimFocus != null) FocusSidebarHit(reclaimFocus);
        if (_bitmapsHidden) return;

        RefreshSidebarFacts();
        string? shownId = gallery ? _gallery.CurrentPostId ?? _cursorPostId : _cursorPostId;
        int cursor = view.Rows.IndexWhere(row => row.Post.PostId == shownId);
        int index = Math.Max(cursor, 0);
        _mediaSidebar.Navigation.IsVisible = !gallery;
        if (!gallery) _mediaSidebar.Navigation.SetPosition(index + 1, view.Rows.Length,
            Texts.T("reader.sidebar.position", index + 1, view.Rows.Length));
        BooruResultRowView row = view.Rows[index];
        if (!gallery) RequestSidebarPreview(view.ResultRevision, row);
        // Show the tags on the first render after leaving List. In Gallery, coalesce subsequent post changes.
        if (gallery && !_sidebarRefreshing && (_sidebarContent is not { } shownContent
            || shownContent.Revision != view.ResultRevision || !ReferenceEquals(shownContent.Row.Post, row.Post)))
        {
            QueueSidebarRefresh();
            return;
        }
        BooruResultTarget target = BooruResultTarget.From(view, row);
        ResultActions result = new(this, target);
        _mediaSidebar.PresentSelection(_selectedResults.Contains(result.PostId), result.PostId);
        int maximumPixels = ReadGallerySampleSettings().MaximumPixels;
        bool saved = result.IsAvailable(ResultAction.ShowInMedia, row);
        bool canSimilar = result.IsAvailable(ResultAction.FindSimilar, row);
        var content = (view.ResultRevision, row, Texts.Language, saved, canSimilar, ShortcutService.Current.Version, maximumPixels);
        if (_sidebarContent != content)
        {
            if (_sidebarContent is { } previousContent
                && (previousContent.Revision != view.ResultRevision || !ReferenceEquals(previousContent.Row.Post, row.Post)))
                _sidebarPictureMenu?.Close();
            _sidebarContent = content;
            _mediaSidebar.Present(target, row, saved, maximumPixels, view.ProviderName);
        }
        var actionsKey = (target, Texts.Language, ShortcutService.Current.Version, atBottom, gallery, row.CanLoad, CanOpenResultMedia(result));
        ResultCommand[] commands = result.Commands(row).ToArray();
        if (_sidebarActionsKey != actionsKey || !_sidebarActionCommands.SequenceEqual(commands))
        {
            BuildSidebarActions(row, result, commands);
            _sidebarActionsKey = actionsKey;
            _sidebarActionCommands = commands;
        }
        if (gallery) RefreshSidebarStage();
        // Build chips only for a visible, open source tags section.
        if (!_mediaSidebar.ShowsSourceTagContent)
        {
            if (_sidebarTagContent is not null || _sidebarTagMenus.Count > 0)
            {
                ReleaseSidebarTags();
                _mediaSidebar.Tags.Content = null;
            }
        }
        else if (_sidebarTagContent != (target, Texts.Language))
        {
            ReleaseSidebarTags();
            _sidebarTagContent = (target, Texts.Language);
            _mediaSidebar.Tags.Content = BuildSidebarTags(row, result);
        }
        RenderSidebarTagDraft(view);
        if (requestSample && cursor >= 0 && !gallery)
            _mediaSidebar.RequestSample(_model.Search.Samples, target, ReadGallerySampleSettings,
                () => SidebarResultIsCurrent(result), () =>
                {
                    if (SidebarResultIsCurrent(result) && result.CurrentRow() is { } current)
                        _mediaSidebar.Present(target, current, result.IsAvailable(ResultAction.ShowInMedia, current),
                            ReadGallerySampleSettings().MaximumPixels, _model.Search.View.ProviderName);
                });
    }

    private void RequestSidebarPreview(BooruResultRevision revision, BooruResultRowView row)
    {
        if (_sidebarShown && _mediaSidebar.ShowPreview && !_bitmapsHidden && IsCurrentSearchSurface())
            RequestPanelPreview(ref _sidebarPreviewTarget, revision, row);
    }

    private void RenderGalleryDock(BooruSearchView view, bool eligible)
    {
        bool visible = eligible && !_bitmapsHidden && !view.IsPostResult && view.Rows.Length >= 2;
        if (!visible && _galleryHitsDock.IsVisible)
        {
            _galleryHitsDock.Clear();
            _galleryDockDrag = null;
            if (_galleryHitsDock.IsKeyboardFocusWithin || _galleryDockGrip?.IsKeyboardFocusWithin == true)
                FocusGalleryStage();
        }
        _galleryHitsDock.IsVisible = visible;
        if (_savingGalleryDock == 0 && (MediaSidebarSettings?.CurrentConfig() ?? _listProfile) is { } config)
            _galleryDockPreferences = (config.BooruGalleryDockHeight, config.BooruGalleryDockOpen, config.BooruGalleryDockView);
        FitGalleryDock();
        if (visible) _galleryHitsDock.Present(view, _gallery.CurrentPostId ?? _cursorPostId);
    }

    private void FitGalleryDock()
    {
        bool visible = _galleryHitsDock.IsVisible;
        double columnHeight = _mediaSidebarColumn.Bounds.Height;
        double columnWidth = _mediaSidebarColumn.Bounds.Width > 0 ? _mediaSidebarColumn.Bounds.Width : MediaSidebarHostWidth();
        bool canSideBySide = visible && _sidebarAtBottom && columnWidth >= AdaptiveMediaDockRules.HorizontalContentMinimumWidth;
        bool sideBySide = canSideBySide && _galleryDockPreferences.Open;
        ColumnDefinitions columns = _mediaSidebarColumn.ColumnDefinitions;
        RowDefinitions rows = _mediaSidebarColumn.RowDefinitions;

        if (sideBySide)
        {
            _galleryHitsDock.Configure(expanded: true, canExpand: true, _galleryDockPreferences.View);
            if (_galleryDockGrip is { } existingGrip)
            {
                if (existingGrip.IsFocused) FocusGalleryStage();
                existingGrip.IsVisible = false;
            }
            columns[0].Width = new GridLength(55, GridUnitType.Star);
            columns[0].MinWidth = 220;
            columns[1].Width = new GridLength(WorkspaceMetrics.Space8);
            columns[2].Width = new GridLength(45, GridUnitType.Star);
            columns[2].MinWidth = 180;
            rows[1].Height = new GridLength(0);
            rows[2].Height = new GridLength(0);
            Grid.SetRow(_mediaSidebar, 0);
            Grid.SetColumn(_mediaSidebar, 0);
            Grid.SetRow(_galleryHitsDock, 0);
            Grid.SetColumn(_galleryHitsDock, 2);
            return;
        }

        columns[0].Width = GridLength.Star;
        columns[0].MinWidth = 0;
        columns[1].Width = new GridLength(0);
        columns[2].Width = new GridLength(0);
        columns[2].MinWidth = 0;
        Grid.SetRow(_mediaSidebar, 0);
        Grid.SetColumn(_mediaSidebar, 0);
        Grid.SetRow(_galleryHitsDock, 2);
        Grid.SetColumn(_galleryHitsDock, 0);

        var fit = BooruGalleryHitsDockPlan.ClampHeight(_galleryDockDrag?.Raw ?? _galleryDockPreferences.Height, columnHeight);
        bool expanded = visible && _galleryDockPreferences.Open && !fit.ForcedCollapsed;
        bool canExpand = canSideBySide || !fit.ForcedCollapsed;
        _galleryHitsDock.Configure(expanded, canExpand, _galleryDockPreferences.View);

        PanelResizeGrip? grip = expanded && TopLevel.GetTopLevel(this) != null ? EnsureGalleryDockGrip() : _galleryDockGrip;
        bool canResize = expanded && !_mediaSidebarLayoutLocked;
        if (grip != null)
        {
            if (!canResize && grip.IsFocused) FocusGalleryStage();
            grip.IsEnabled = !_mediaSidebarLayoutLocked;
            grip.IsVisible = canResize;
            string label = Texts.T("booru.gallery.dock.resize");
            AutomationProperties.SetName(grip, label);
            ToolTip.SetTip(grip, label);
        }
        rows[1].Height = new GridLength(expanded ? DetailsDockRules.Grip : 0);
        rows[2].Height = new GridLength(!visible ? 0 : expanded ? fit.Height : DetailsDockRules.Head);
    }

    private PanelResizeGrip EnsureGalleryDockGrip()
    {
        if (_galleryDockGrip != null) return _galleryDockGrip;
        PanelResizeGrip grip = _galleryDockGrip = new()
        {
            Name = "BooruGalleryHitsGrip", Orientation = Orientation.Horizontal, ResizeDirection = GridResizeDirection.Rows,
            Background = Brushes.Transparent, IsTabStop = true, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(grip, grip.Name);
        Grid.SetRow(grip, 1);
        _mediaSidebarColumn.Children.Insert(1, grip);
        grip.ResizeStarted = () =>
        {
            if (_mediaSidebarLayoutLocked) return;
            double height = _mediaSidebarColumn.RowDefinitions[2].Height.Value;
            _galleryDockDrag = (height, height);
        };
        grip.ResizeMoved = delta =>
        {
            if (_galleryDockDrag is not { } drag) return;
            _galleryDockDrag = (drag.Start, drag.Start - delta);
            FitGalleryDock();
        };
        grip.ResizeCompleted = () =>
        {
            if (_galleryDockDrag is not { } drag) return;
            _galleryDockDrag = null;
            if (Math.Abs(drag.Raw - drag.Start) >= 1) CommitGalleryDockHeight(drag.Raw, drag.Start);
            else FitGalleryDock();
        };
        grip.ResetRequested = () =>
        {
            if (_mediaSidebarLayoutLocked) return;
            _galleryDockDrag = null;
            StoreGalleryDockHeight(Config.BooruGalleryDockHeightDefault);
        };
        grip.ResizeKey = key =>
        {
            if (_mediaSidebarLayoutLocked || ShortcutServiceCapturing() || key is not (Key.Up or Key.Down)) return false;
            double height = _mediaSidebarColumn.RowDefinitions[2].Height.Value;
            CommitGalleryDockHeight(height + (key == Key.Up ? DetailsDockRules.KeyStep : -DetailsDockRules.KeyStep), height);
            return true;
        };
        return grip;
    }

    private void CommitGalleryDockHeight(double raw, double before)
    {
        if (_mediaSidebarLayoutLocked) return;
        double column = _mediaSidebarColumn.Bounds.Height;
        var snap = BooruGalleryHitsDockPlan.Snap(raw, column);
        if (snap.Collapsed)
        {
            _galleryDockPreferences.Open = false;
            SaveGalleryDock(config => config.BooruGalleryDockOpen = false);
        }
        else if (snap.Height >= Config.BooruGalleryDockHeightMinimum && Math.Abs(snap.Height - before) >= 1)
            StoreGalleryDockHeight((int)Math.Round(snap.Height));
        else
            FitGalleryDock();
    }

    private void StoreGalleryDockHeight(int height)
    {
        _galleryDockPreferences.Height = height;
        SaveGalleryDock(config => config.BooruGalleryDockHeight = height);
    }

    private void SaveGalleryDock(Action<Config> change)
    {
        FitGalleryDock();
        if (MediaSidebarSettings is not { } host) return;
        _savingGalleryDock++;
        OpenActions.Start(async () =>
        {
            try { await host.SaveAsync(change); }
            finally
            {
                _savingGalleryDock--;
                if (!_closed) RenderMediaSidebar(_model.Search.View);
            }
        }, "booru.saveGalleryDock");
    }

    private void QueueSidebarRefresh()
    {
        if (_sidebarRefreshQueued) return;
        _sidebarRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sidebarRefreshQueued = false;
            if (_closed) return;
            _sidebarRefreshing = true;
            try { RenderMediaSidebar(_model.Search.View); }
            finally { _sidebarRefreshing = false; }
        }, DispatcherPriority.Background);
    }

    /// <summary>The picture and sample of the post on the gallery stage, for the panel's "Shown" fact (only while it shows that post).</summary>
    private void RefreshSidebarStage()
    {
        if (_closed || _resultView != BooruResultView.Gallery || !_mediaSidebar.IsVisible) return;
        bool current = _sidebarContent is { } content && content.Row.Post.Identity == _gallery.CurrentPost;
        _mediaSidebar.PresentArchiveThumbnail(current ? _gallery.ArchiveThumbnail : null);
        if (!current) return;
        _mediaSidebar.PresentStage(_gallery.Picture, _gallery.SampleState, _gallery.SampleLimits, _gallery.PreviewDisplayState);
    }

    private double MediaSidebarRoom => MediaSidebarHostWidth() - SidebarHitsMinimum - SidebarGap;

    private int SavedMediaSidebarWidth => Math.Clamp(ReadMediaSidebarWidth?.Invoke() ?? _mediaSidebarWidth,
        Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum);

    /// <summary>The saved width, given up first when the window gets narrower; the hits keep 480 DIP. Shrinking saves nothing.</summary>
    private double DisplayedMediaSidebarWidth => Math.Clamp(SavedMediaSidebarWidth, Config.MediaPanelWidthMinimum,
        Math.Max(Config.MediaPanelWidthMinimum, Math.Min(Config.MediaPanelWidthMaximum, MediaSidebarRoom)));

    private void ConfigureMediaHandleMode(PanelResizeGrip handle, bool atBottom) =>
        AdaptiveMediaDockGrip.Configure(
            handle,
            () => _mediaDockState,
            atBottom,
            MediaPage.HandleWidth,
            MediaSidebarAvailableHeight,
            () => _mediaSidebarDockHeight,
            () => RenderMediaSidebar(_model.Search.View),
            ApplyMediaSidebarDockHeight,
            () => _mediaSidebar.IsVisible && _sidebarAtBottom,
            "media.panel.resize",
            canResize: () => !_mediaSidebarLayoutLocked,
            atTop: () => _sidebarAtTop);

    private void ApplyMediaSidebarLayout(bool visible, AdaptiveMediaDockPlan dockPlan)
    {
        if (_mediaLayout is not { } layout) return;
        bool atBottom = visible && dockPlan.IsHorizontal;
        bool atTop = visible && dockPlan.IsTop;
        PanelResizeGrip? handle = visible ? EnsureMediaHandle(layout) : _mediaHandle;
        if (handle != null)
        {
            if (visible) ConfigureMediaHandleMode(handle, atBottom);
            AdaptiveMediaDockGrip.Localize(handle, "media.panel.resize");
            handle.IsEnabled = !_mediaSidebarLayoutLocked;
            handle.IsVisible = visible && !_mediaSidebarLayoutLocked;
        }

        RowDefinitions rows = layout.RowDefinitions;
        if (atBottom)
        {
            _mediaDockState.AppliedBottomHeight = dockPlan.BottomHeight;
            _mediaSidebarColumns = null;
            double minimum = Math.Min(AdaptiveMediaDockRules.ContentMinimumHeight,
                Math.Max(0, MediaSidebarAvailableHeight() - AdaptiveMediaDockRules.GripHeight - dockPlan.BottomHeight));
            HorizontalDockRows tracks = HorizontalDockRows.Apply(rows, 0, atTop, dockPlan.BottomHeight, minimum);
            ColumnDefinitions definitions = layout.ColumnDefinitions;
            for (int i = 0; i < 3; i++)
            {
                definitions[i].MinWidth = 0;
                definitions[i].MaxWidth = double.PositiveInfinity;
                definitions[i].Width = i == 0 ? GridLength.Star : new GridLength(0);
            }
            if (_mediaHitsHost != null)
            {
                Grid.SetRow(_mediaHitsHost, tracks.Content);
                Grid.SetColumn(_mediaHitsHost, 0);
            }
            if (handle != null)
            {
                Grid.SetRow(handle, tracks.Grip);
                Grid.SetColumn(handle, 0);
            }
            Grid.SetRow(_mediaSidebarColumn, tracks.Dock);
            Grid.SetColumn(_mediaSidebarColumn, 0);
            return;
        }

        _mediaDockState.ResetAppliedBottom();
        if (rows.Count == 0) rows.Add(new RowDefinition(GridLength.Star));
        HorizontalDockRows.Clear(rows, 0);
        bool onLeft = visible && MediaSidebarOnLeft;
        if (_mediaHitsHost != null)
        {
            Grid.SetRow(_mediaHitsHost, 0);
            Grid.SetColumn(_mediaHitsHost, onLeft ? 2 : 0);
        }
        if (handle != null)
        {
            Grid.SetRow(handle, 0);
            Grid.SetColumn(handle, 1);
        }
        Grid.SetRow(_mediaSidebarColumn, 0);
        Grid.SetColumn(_mediaSidebarColumn, onLeft ? 0 : 2);
        ApplyMediaSidebarSideColumns(visible);
    }

    private void ApplyMediaSidebarSideColumns(bool visible)
    {
        if (_mediaLayout is not { } layout) return;
        bool onLeft = visible && MediaSidebarOnLeft;
        (double Width, double Maximum, bool Left)? columns = visible
            ? (DisplayedMediaSidebarWidth, Math.Max(Config.MediaPanelWidthMinimum, Math.Min(Config.MediaPanelWidthMaximum, MediaSidebarRoom)), onLeft)
            : null;
        ColumnDefinitions definitions = layout.ColumnDefinitions;
        ColumnDefinition hits = definitions[onLeft ? 2 : 0], sidebar = definitions[onLeft ? 0 : 2];
        if (columns == _mediaSidebarColumns && hits.Width.IsStar) return;
        _mediaSidebarColumns = columns;
        hits.MinWidth = visible ? SidebarHitsMinimum : 0;
        hits.MaxWidth = double.PositiveInfinity;
        hits.Width = GridLength.Star;
        definitions[1].Width = new GridLength(visible ? SidebarGap : 0);
        sidebar.MinWidth = visible ? Config.MediaPanelWidthMinimum : 0;
        sidebar.MaxWidth = columns is { } shown ? shown.Maximum : double.PositiveInfinity;
        sidebar.Width = new GridLength(columns is { } target ? target.Width : 0);
    }

    private PanelResizeGrip EnsureMediaHandle(Grid layout)
    {
        if (_mediaHandle is { } existing) return existing;
        PanelResizeGrip handle = _mediaHandle = new()
        {
            Name = "BooruMediaHandle",
            Width = MediaPage.HandleWidth,
            IsVisible = false,
            IsTabStop = true,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        AutomationProperties.SetAutomationId(handle, handle.Name);
        Grid.SetColumn(handle, 1);
        handle.AttachedToVisualTree += (_, _) =>
        {
            if (handle.AdaptiveDockBottomMode != true)
            {
                handle.ResizeDirection = GridResizeDirection.Columns;
                handle.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
            }
        };
        handle.DragCompleted += (_, _) => CommitMediaSidebarWidth();
        handle.KeyUp += (_, _) => CommitMediaSidebarWidth();
        handle.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !ShortcutServiceCapturing())
            {
                e.Handled = true;
                ReturnFocusFromMediaSidebar();
            }
        };
        // Tab order: hits, pager, handle, sidebar.
        layout.Children.Insert(layout.Children.IndexOf(_mediaSidebarColumn), handle);
        return handle;
    }

    /// <summary>One save after dragging or arrow keys; compared with the shown width, so a key on the handle in a narrow window saves nothing.</summary>
    private void CommitMediaSidebarWidth()
    {
        if (_closed || _mediaSidebarLayoutLocked || _sidebarAtBottom || _mediaLayout is not { } layout || !_mediaSidebar.IsVisible) return;
        ColumnDefinition column = layout.ColumnDefinitions[Grid.GetColumn(_mediaSidebarColumn)];
        double actual = column.Width.IsAbsolute ? column.Width.Value : column.ActualWidth;
        if (!double.IsFinite(actual) || actual <= 0 || Math.Abs(DisplayedMediaSidebarWidth - actual) < 1) return;
        StoreMediaSidebarWidth(Math.Clamp((int)Math.Round(actual), Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum));
    }

    private void StoreMediaSidebarWidth(int width)
    {
        _mediaSidebarWidth = width;
        SaveMediaSidebarWidth?.Invoke(width);
        if (!_sidebarAtBottom) ApplyMediaSidebarSideColumns(_mediaSidebar.IsVisible);
    }

    /// <summary>The same path as a save after dragging, for tests that need a given sidebar width.</summary>
    internal void ApplyMediaSidebarWidthForTests(int width) => StoreMediaSidebarWidth(width);

    private bool SidebarResultIsCurrent(ResultActions result) =>
        _mediaSidebar.IsEffectivelyVisible && _sidebarContent is { } content && content.Revision == result.Target.Revision
        && ReferenceEquals(content.Row.Post, result.Target.Post) && result.IsCurrent();

    private Control? CreateSidebarSourceLink(string source)
    {
        if (CurrentSidebarResult() is not { } result) return null;
        ResultCommand[] links = result.LinkCommands().ToArray();
        if (links.Length == 0) return null;
        ResultCommand open = links.First(command => command.Action == ResultAction.Open);
        Button button = new()
        {
            Name = "BooruMediaSource", Classes = { "ghost" }, Padding = default, MinHeight = 0, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new TextBlock { Text = source, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        AutomationProperties.SetAutomationId(button, button.Name);
        AutomationProperties.SetName(button, open.Name);
        ToolTip.SetTip(button, open.Tip);
        button.Click += (_, _) => { if (SidebarResultIsCurrent(result)) result.Run(ResultAction.Open); };
        ContextMenuBuilder menu = new();
        AddResultItem(menu, result, links.First(command => command.Action == ResultAction.Copy), MenuCopyLink,
            () => SidebarResultIsCurrent(result));
        button.ContextMenu = menu.Build();
        button.DetachedFromVisualTree += (_, _) => button.ContextMenu?.Close();
        return button;
    }

    private void BuildSidebarActions(BooruResultRowView row, ResultActions result, ResultCommand[] commands)
    {
        ClearSidebarActions();
        bool Current() => SidebarResultIsCurrent(result);
        ResultCommand save = commands.First(command => command.Action is ResultAction.Load or ResultAction.Cancel or ResultAction.Retry);
        ResultCommand? archive = commands.FirstOrDefault(command => command.Action == ResultAction.ShowInMedia);
        Button? primary = null;
        if (archive is null)
        {
            primary = ResultButton(save, _sidebarAtBottom && save.Action == ResultAction.Load ? Texts.T("settings.save") : null,
                isPrimary: true);
            if (save.Action is ResultAction.Load or ResultAction.Retry)
            {
                primary.Classes.Remove("ghost");
                primary.Classes.Add("primary");
            }
            _mediaSidebar.Actions.Children.Add(primary);
        }
        Button view = ActionButton("BooruPanelView:" + result.PostId, "eye", Texts.T("gallery.mode.view"), wideLabel: true);
        view.Click += (_, _) => OpenView();
        view.IsEnabled = CanOpenResultMedia(result);
        ActionLabelRow.SetOptional(view, true);
        ActionLabelRow.SetOffered(view, _sidebarAtBottom && _resultView != BooruResultView.Gallery);
        _mediaSidebar.Actions.Children.Add(view);

        List<(Button Button, ResultCommand Command, string MenuId)> secondary = new();
        foreach (var (action, menuId) in new[]
        {
            (ResultAction.Copy, MenuCopyLink), (ResultAction.Open, MenuOpenPost), (ResultAction.FindSimilar, MenuFindSimilar)
        })
        {
            if (commands.FirstOrDefault(command => command.Action == action) is not { } command) continue;
            Button button = ResultButton(command, iconOnly: _sidebarAtBottom);
            ActionLabelRow.SetOptional(button, true);
            secondary.Add((button, command, menuId));
            _mediaSidebar.Actions.Children.Add(button);
        }

        Button? archiveEntry = null;
        if (archive is { } local)
        {
            string label = Texts.T("booru.panel.inArchive", 1);
            archiveEntry = ResultButton(local, label);
            archiveEntry.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
                Children =
                {
                    CommandBindings.IconFromKey("archive", deferMask: true),
                    new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }
                }
            };
        }
        _mediaSidebar.PresentArchiveAction(archiveEntry);

        string title = Texts.T("booru.toolbar.postActions");
        Button more = ActionButton("BooruPanelPostActions:" + result.PostId, "more-horizontal");
        IconButtons.Apply(more, "more-horizontal", title);
        PopupToggle.Prepare(more);
        _mediaSidebar.Actions.Children.Add(more);
        if (_sidebarAtBottom)
            _mediaSidebar.Actions.TrailingActions = primary is null ? [more, view] : [more, view, primary];
        var menuHost = _sidebarPostMenu = new ContextMenuHost(more, () => Current() ? ComposeMenu() : null,
            () => { if (Current()) more.Focus(); }, toggle: true, placement: PlacementMode.TopEdgeAlignedRight);
        more.Click += (_, _) => { if (Current()) menuHost.Activate(); };
        _mediaSidebar.Actions.HoldProjection = () => menuHost.OpenMenu is not null;

        void OpenView()
        {
            if (Current() && CanOpenResultMedia(result)) OpenGallery(result.PostId);
        }

        ContextMenuBuilder ComposeMenu()
        {
            ContextMenuBuilder menu = new ContextMenuBuilder().Named(title);
            foreach (var (button, command, menuId) in secondary)
            {
                if (!ActionLabelRow.OnRow(button))
                    AddResultItem(menu, result, command, menuId, Current);
            }
            if (_resultView != BooruResultView.Gallery && !ActionLabelRow.OnRow(view))
                menu.Item("gallery.open", Texts.T("gallery.mode.view"), OpenView,
                    availableWhen: () => Current() && CanOpenResultMedia(result), icon: "eye");
            if (!commands.Any(command => command.Action == ResultAction.FindSimilar) && result.MayOfferFindSimilar(row))
                AddResultItem(menu, result, result.FindSimilarCommand(), MenuFindSimilar, Current);
            if (_resultView == BooruResultView.Gallery)
            {
                GalleryMenuTarget? galleryTarget = CaptureGalleryMenuTarget();
                AddGalleryWindowActions(menu.Section(), result.Target, () => Current() && galleryTarget != null
                    && ReferenceEquals(galleryTarget.Row.Post, result.Target.Post) && CaptureGalleryMenuTarget() == galleryTarget);
            }
            if (row.Load == BooruRowLoad.AlreadyLoaded && TopLevel.GetTopLevel(this) is MainWindow shell)
            {
                bool CanRate() => Current() && CanOpenResultMedia(result) && more.IsEffectivelyVisible;
                menu.Command("media.rating.edit", () => OpenActions.Start(async () =>
                {
                    if (CanRate() && await shell.ResolveBooruMenuOriginalAsync(result.Target.Post.Identity, CancellationToken.None) is { } entry
                        && CanRate() && MediaFileActions.IsPresent(entry))
                        await shell.OpenResolvedMediaRateAndTagAsync(entry, more, CanRate);
                }, "booru.stage.rate"), availableWhen: CanRate, showShortcut: false);
            }
            menu.Section();
            if (result.AttributionText(row) is not null)
                menu.Item(MenuCopyAttribution, Texts.T("booru.ui.attribution.copy"),
                    () => { if (Current()) result.CopyAttribution(); }, availableWhen: Current, icon: "copy");
            MediaSourceMenu.AddTo(menu, result.SourceMenuData(row.Post), Current,
                result.CopyTagTextAsync, result.OpenImageSearchAsync, includeTagCopy: false);
            if (EditContent != null && _model.Services.Content != null)
                menu.Section().Item("booru.content.title", Texts.T("booru.content.title"), () =>
                {
                    if (Current()) OpenContentRules();
                }, availableWhen: Current, icon: "shield");
            AppendMediaSidebarDockMenu(menu.Section());
            return menu;
        }

        Button ResultButton(ResultCommand command, string? label = null, bool isPrimary = false, bool iconOnly = false)
        {
            string? shortLabel = command.Action switch
            {
                ResultAction.Load => Texts.T("booru.ui.result.short.load"),
                ResultAction.Cancel => command.Label,
                ResultAction.Retry => Texts.T("booru.ui.result.short.again"),
                ResultAction.Copy => Texts.T("booru.ui.result.short.copy"),
                ResultAction.Open => Texts.T("booru.ui.result.short.open"),
                _ => null
            };
            Button button = ActionButton("BooruPanel" + command.Prefix + result.PostId, command.Icon,
                iconOnly ? null : label ?? command.Label, shortLabel, isPrimary);
            if (iconOnly) IconButtons.Apply(button, command.Icon, command.Label);
            button.IsEnabled = result.IsAvailable(command.Action, row);
            AutomationProperties.SetName(button, command.Name);
            AutomationProperties.SetHelpText(button, command.Reason);
            ToolTip.SetTip(button, command.Tip);
            ToolTip.SetShowOnDisabled(button, true);
            button.Click += (_, _) =>
            {
                if (Current() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled) result.Run(command.Action);
            };
            return button;
        }

        Button ActionButton(string name, string icon, string? label = null, string? shortLabel = null,
            bool isPrimary = false, bool wideLabel = false)
        {
            Button button = new()
            {
                Name = name, Focusable = true, IsTabStop = true, Classes = { "ghost" },
                MinWidth = 0, MinHeight = 0, BorderThickness = new Thickness(1),
                Padding = new Thickness((WorkspaceMetrics.InputHeight - WorkspaceMetrics.IconNormal) / 2 - 1, 0),
                [!Button.HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
            };
            if (label != null)
            {
                var content = new GalleryToolbarActionContent(CommandBindings.IconFromKey(icon, deferMask: true), label)
                {
                    FullText = label, ShortText = shortLabel, FixedSlotWidth = WorkspaceMetrics.IconNormal,
                    PreferredButtonWidth = _sidebarAtBottom && (isPrimary || wideLabel) ? 88 : 0,
                    ReserveFull = isPrimary ?
                        [Texts.T(_sidebarAtBottom ? "settings.save" : "booru.ui.load"), Texts.T("booru.ui.cancel"),
                            Texts.T("booru.ui.result.short.again")] : [],
                    ReserveShort = isPrimary ?
                        [Texts.T("booru.ui.result.short.load"), Texts.T("booru.ui.cancel"), Texts.T("booru.ui.result.short.again")] : []
                };
                AutomationProperties.SetAutomationId(content.Label, name + ":Label");
                button.Content = content;
                AutomationProperties.SetName(button, label);
                ToolTip.SetTip(button, label);
            }
            AutomationProperties.SetAutomationId(button, name);
            return button;
        }
    }

    private void ClearSidebarActions()
    {
        _mediaSidebar.Actions.HoldProjection = null;
        _mediaSidebar.Actions.TrailingActions = [];
        _sidebarPostMenu?.Dispose();
        _sidebarPostMenu = null;
        _sidebarActionsKey = null;
        _sidebarActionCommands = [];
        _mediaSidebar.Actions.Children.Clear();
    }

    private Control BuildSidebarTags(BooruResultRowView row, ResultActions result)
    {
        if (row.Post.Tags.IsEmpty)
            return new TextBlock
            {
                Text = Texts.T(row.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags)
                    ? "booru.media.tags.none" : "booru.tags.notProvided"),
                Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap
            };
        StackPanel groups = new() { Spacing = WorkspaceMetrics.Space12 };
        foreach (BooruTagCategory category in ListTagOrder)
        {
            BooruTag[] tags = row.Post.Tags.Where(tag => tag.Category == category).ToArray();
            if (tags.Length == 0) continue;
            string label = Texts.T("booru.ui.tagCategory." + category);
            string color = category == BooruTagCategory.Unknown ? nameof(BooruTagCategory.General) : category.ToString();
            const double CategoryDotSize = 8;
            Border dot = new()
            {
                Width = CategoryDotSize, Height = CategoryDotSize, CornerRadius = new CornerRadius(CategoryDotSize / 2),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.TagCategory." + color)
            };
            TextBlock categoryName = new()
            {
                Text = label, Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            Grid heading = new()
            {
                Name = "BooruPanelTagGroup:" + category, ColumnDefinitions = new("Auto,*"),
                ColumnSpacing = WorkspaceMetrics.IconTextGap, Children = { dot, categoryName }
            };
            Grid.SetColumn(categoryName, 1);
            WrapPanel chips = new() { ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4 };
            foreach (BooruTag tag in tags)
            {
                ChipOutline outline = WorkspaceChips.CreateSourceTag(tag.Name, category, compact: true);
                outline.Classes.Add("chip-quiet");
                DraftTagButton chip = new()
                {
                    Name = "BooruPanelTag:" + tag.Name, Content = outline, Focusable = true, IsTabStop = true,
                    Classes = { WorkspaceChips.SourceButton }, MaxWidth = 240, Cursor = new Cursor(StandardCursorType.Hand)
                };
                AutomationProperties.SetAutomationId(chip, chip.Name);
                chip.Click += (_, _) =>
                {
                    if (!SidebarResultIsCurrent(result)) return;
                    EditTagDraft(tag.Name, chip.ExcludeOnClick ? BooruTagDraftAction.Exclude : BooruTagDraftAction.Include,
                        CaptureResultLink(result.Target));
                };
                _sidebarTagMenus.Add(new ContextMenuHost(chip,
                    () => SidebarResultIsCurrent(result) ? ComposeTagMenu(tag.Name, result.Target) : null,
                    () => { if (SidebarResultIsCurrent(result)) _mediaSidebar.TagsHeader.Focus(); }));
                _sidebarTags.Add((chip, outline, tag, label));
                chips.Children.Add(chip);
            }
            groups.Children.Add(new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { heading, chips } });
        }
        return groups;
    }

    private void RenderSidebarTagDraft(BooruSearchView view)
    {
        if (_sidebarTagDraft == (view.ProviderId, view.InstanceId, view.Mode, view.Input)) return;
        _sidebarTagDraft = (view.ProviderId, view.InstanceId, view.Mode, view.Input);
        var draft = view.Mode == BooruInputMode.Tags ? BooruInput.ReadTagDraft(view.Input, out _, view.ProviderId, _model.Search.ProfileFor(view)) : null;
        foreach (var (button, outline, tag, category) in _sidebarTags)
        {
            BooruTagDraftState state = BooruTagDraft.State(draft, tag.Name);
            outline.Classes.Set(WorkspaceChips.Selected, state == BooruTagDraftState.Included);
            outline.Classes.Set(WorkspaceChips.Exclude, state is BooruTagDraftState.Excluded or BooruTagDraftState.Both);
            string tagAndCategory = Texts.T("media.breakdown.summary", category, tag.Name);
            string included = Texts.T("booru.ui.tags.alreadyInSearch", tagAndCategory);
            string excluded = Texts.T("media.filter.combo.excluded", tagAndCategory);
            string name = state switch
            {
                BooruTagDraftState.Included => included,
                BooruTagDraftState.Excluded => excluded,
                BooruTagDraftState.Both => included + " " + excluded,
                _ => Texts.T("booru.ui.tags.addFor", tag.Name, category)
            };
            AutomationProperties.SetName(button, name);
            string hint = Texts.T("booru.ui.tags.clickHint", PlatformKeyNames.Alt());
            AutomationProperties.SetHelpText(button, hint);
            ToolTip.SetTip(button, name + Environment.NewLine + hint);
        }
    }

    private void ReleaseSidebarTags()
    {
        foreach (ContextMenuHost menu in _sidebarTagMenus) menu.Dispose();
        _sidebarTagMenus.Clear();
        _sidebarTags.Clear();
        _sidebarTagContent = null;
        _sidebarTagDraft = null;
    }

    private void ReleaseMediaSidebar()
    {
        if (_sidebarContent is null && _sidebarTagContent is null && _sidebarTagMenus.Count == 0
            && !_mediaSidebar.HasTarget) return;
        _sidebarContent = null;
        _sidebarPictureMenu?.Close();
        ReleaseSidebarTags();
        _mediaSidebar.Tags.Content = null;
        ClearSidebarActions();
        _mediaSidebar.PresentArchiveAction(null, showCount: false);
        _mediaSidebar.Release();
    }

    private void DisposeMediaSidebar()
    {
        _model.Search.ContentChanged -= OnGalleryDockContentChanged;
        _galleryHitsDock.Dispose();
        ReleaseMediaSidebar();
        _sidebarPostMenu?.Dispose();
        _sidebarPictureMenu?.Dispose();
        _sidebarViewMenu?.Dispose();
        _mediaSidebar.Dispose();
    }
}
