using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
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
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using MeowChan.Desktop.Feedback;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const double SidebarGap = MediaPage.HandleWidth;
    private const double SidebarHitsMinimum = 480;
    // A fixed side only needs the smallest panel and hits. Auto also reserves reading room.
    private const double SidebarPageMinimum = SidebarHitsMinimum + SidebarGap + Config.MediaPanelWidthMinimum;

    private readonly BooruMediaSidebar _mediaSidebar = new();
    private readonly SidebarColumnPanel _mediaSidebarColumn = new();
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
    private bool _mediaSidebarDockHeightManual;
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
    private readonly HashSet<BooruTagCategory> _expandedSidebarTagGroups = new();
    private readonly PressOpenedContextGate _sidebarContextPress = new();
    private ContextMenuHost? _sidebarViewMenu;
    private ContextMenuHost? _sidebarPictureMenu;
    // The overflow menu belongs to the post currently shown in the details panel.
    private ContextMenuHost? _sidebarPostMenu;
    private (BooruResultTarget Target, string Language, long Shortcuts, bool Gallery, BooruRowLoad Load, bool CanLoad, bool CanView)? _sidebarActionsKey;
    private ResultCommand[] _sidebarActionCommands = [];
    private int _savingSidebarSections;
    private (BooruResultRevision Revision, BooruResultRowView Row, string Language, bool Saved, bool CanFindSimilar, long ShortcutsVersion, (int Bytes, int MaximumPixels, int MaximumWidth) DisplayLimits)? _sidebarContent;
    private static readonly BooruTagCategory[] SidebarTagOrder =
    [
        BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character,
        BooruTagCategory.Unknown, BooruTagCategory.General, BooruTagCategory.Meta
    ];

    private (BooruResultTarget Target, string Language, string Filter, Config.BooruDetailOptions Options,
        (BooruTag Tag, BooruTagDraftState State)[] States)? _sidebarTagContent;
    private (BooruInputMode Mode, string Input)? _sidebarTagDraft;
    private bool _mediaSidebarOpen;
    private WideSidebarLayout? _wideBooruSidebar;
    private Config? _sidebarProfile;
    private bool _useWideBooruSidebar;
    private Action<bool, bool>? _saveSidebarChoices;

    internal void ConfigureWideSidebar(Config profile, Action<bool, bool> save)
    {
        _sidebarProfile = profile;
        _saveSidebarChoices = save;
        _wideBooruSidebar ??= new(this, () =>
        {
            Config current = _sidebarProfile!;
            return (current.WideSidebarAutoOpen, current.WideSidebarThreshold);
        }, () =>
        {
            if (!_closed && _resultView != BooruResultView.Gallery) RenderMediaSidebar(_model.Search.View);
        });
        _wideBooruSidebar.Request();
    }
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
    internal Action<MediaSidebarPlacement, int, bool>? SaveMediaSidebarDock { get; set; }
    internal Action<bool>? SaveMediaSidebarLayoutLock { get; set; }
    // The sidebar shares the media panel width with Media and Tagging (MediaLayout "pwidth", setting 240-900 DIP).
    internal Func<int>? ReadMediaDockHeightPercent { get; set; }
    internal Func<int>? ReadMediaSidebarWidth { get; set; }
    internal Func<double, int>? ReadResponsiveMediaSidebarWidth { get; set; }
    internal Func<bool>? ReadAutomaticMediaSidebarWidth { get; set; }
    internal Action? RestoreAutomaticMediaSidebarWidth { get; set; }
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
        if (!open) _expandedSidebarTagGroups.Clear();
        RenderMediaSidebar(_model.Search.View);
    }

    internal void RestoreMediaSidebarDock(MediaSidebarPlacement placement, int dockHeight, bool manual = false)
    {
        if (_closed) return;
        _mediaSidebarPlacement = Config.NormalizeBooruMediaSidebarPlacement(placement);
        _mediaSidebarDockHeight = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _mediaSidebarDockHeightManual = manual;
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
        SaveMediaSidebarDock?.Invoke(_mediaSidebarPlacement, _mediaSidebarDockHeight, _mediaSidebarDockHeightManual);
    }

    internal void ApplyMediaSidebarDockHeight(int height, bool manual = true)
    {
        if (_closed) return;
        int clamped = AdaptiveMediaDockRules.ClampBottomHeight(height);
        _mediaSidebarDockHeight = clamped;
        _mediaSidebarDockHeightManual = manual;
        _mediaDockState.ResetAppliedBottom();
        RenderMediaSidebar(_model.Search.View);
        SaveMediaSidebarDock?.Invoke(_mediaSidebarPlacement, _mediaSidebarDockHeight, _mediaSidebarDockHeightManual);
    }


    internal void SetMediaSidebarLayoutLock(bool locked, bool save = true)
    {
        if (_closed || _mediaSidebarLayoutLocked == locked) return;
        _mediaSidebarLayoutLocked = locked;
        _galleryDockDrag = null;
        _mediaDockState.ClearDrag();
        if (locked) _galleryDockDrag = null;
        _sidebarDock?.RefreshHeader();
        _mediaSidebar.SetStageLayoutLocked(locked);
        RenderMediaSidebar(_model.Search.View);
        if (save) SaveMediaSidebarLayoutLock?.Invoke(locked);
    }

    internal void RefreshMediaSidebarPreferences()
    {
        _mediaSidebar.RefreshStageWidth();
        _wideBooruSidebar?.Request();
        if (!_closed && (_mediaSidebar.IsEffectivelyVisible || _wideBooruSidebar != null)) RenderMediaSidebar(_model.Search.View);
    }

    internal void ConfigureMediaSidebarDetails(Config.BooruDetailOptions options) =>
        _mediaSidebar.ConfigureDetails(options);

    internal void ConfigureGridArrowDebounce(int delayMilliseconds) =>
        _galleryHitsDock.ConfigureArrowDebounce(delayMilliseconds);

    internal void ConfigureMediaSidebarStageWidth(Func<double?> read, Func<double?, Task> save) =>
        _mediaSidebar.ConfigureStageWidth(read, save);

    private void InstallMediaSidebar(Grid layout, Grid hits)
    {
        _mediaLayout = layout;
        _mediaHitsHost = hits;
        _sidebarDock = new AdaptivePanelDock(_mediaSidebar, _mediaSidebar.HeaderRow, () =>
            (_headerHome ?? Header.Parent as Decorator)?.Parent as Grid ?? _mediaLayout,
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
        _mediaSidebarColumn.Owner = this;
        Grid.SetColumn(_mediaSidebarColumn, 2);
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
        _mediaSidebar.TagFilter.QueryChanged += (_, _) =>
        {
            if (_closed || !_mediaSidebar.TagFilter.IsVisible || _sidebarContent is not { } content
                || CurrentSidebarResult() is not { } result) return;
            _mediaSidebar.ApplyTagFilter();
            RenderSidebarTags(content.Row, result, _model.Search.View);
        };
        _mediaSidebar.TagsToggled = () =>
        {
            SaveSidebarSection(info: false, _mediaSidebar.TagsOpen);
            if (!_closed) RenderMediaSidebar(_model.Search.View);
        };
        _mediaSidebar.PictureExposureChanged = QueueSidebarRefresh;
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
        InitializeBooruView();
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

    private void RefreshSidebarFacts()
    {
        if (_closed || MediaSidebarSettings?.CurrentConfig() is not { } config) return;
        if (_savingSidebarSections > 0) return;
        ApplySidebarSectionPreferences(config);
    }

    private BooruDetailSectionChoices SectionChoices(BooruDetailSectionPreferences preferences) => _resultView switch
    {
        BooruResultView.Gallery => preferences.Gallery,
        BooruResultView.Grid => preferences.Grid,
        _ => preferences.List
    };

    private void ApplySidebarSectionPreferences(Config config) =>
        _mediaSidebar.ConfigureSectionChoices(SectionChoices(config.EffectiveBooruDetailSections),
            config.TagDock.MinimumStage, config.TagDock.MaximumStage);

    private void SaveSidebarSection(bool? info, bool expanded)
    {
        if (_closed) return;
        Config? current = MediaSidebarSettings?.CurrentConfig() ?? _listProfile;
        if (current == null) return;
        BooruResultView view = _resultView;
        BooruDetailSectionChoices choices = SectionChoices(current.EffectiveBooruDetailSections);
        choices = info switch { true => choices with { Info = expanded }, false => choices with { Tags = expanded }, null => new() };
        _mediaSidebar.ConfigureSectionChoices(choices, current.TagDock.MinimumStage, current.TagDock.MaximumStage);
        if (MediaSidebarSettings is not { } host) return;
        _savingSidebarSections++;
        OpenActions.Start(async () =>
        {
            try
            {
                await host.SaveAsync(config =>
                {
                    BooruDetailSectionPreferences existing = config.EffectiveBooruDetailSections;
                    BooruDetailSectionChoices saved = view switch
                    {
                        BooruResultView.Gallery => existing.Gallery,
                        BooruResultView.Grid => existing.Grid,
                        _ => existing.List
                    };
                    saved = info switch { true => saved with { Info = expanded }, false => saved with { Tags = expanded }, null => new() };
                    config.BooruDetailSections = view switch
                    {
                        BooruResultView.Gallery => existing with { Gallery = saved },
                        BooruResultView.Grid => existing with { Grid = saved },
                        _ => existing with { List = saved }
                    };
                    if (info == true) config.BooruMediaInfoExpanded = expanded;
                    if (info == false) config.BooruSourceTagsExpanded = expanded;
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
        string context = _resultView == BooruResultView.Gallery ? CommandCatalog.BooruInlineGallery : "booru";
        if (bindings.Matches(e, "booru.source-tags.focus", context) && CurrentFindSimilarResult() is { } sourceTags
            && _model.Search.IsMediaAllowed(sourceTags.Target.Post))
        {
            SetMediaSidebarOpen(open: true, returnFocus: false);
            if (!_mediaSidebar.IsEffectivelyVisible) return;
            e.Handled = true;
            _mediaSidebar.SetTagsOpen(true);
            SaveSidebarSection(info: false, expanded: true);
            RenderMediaSidebar(_model.Search.View);
            _mediaSidebar.TagsHeader.BringIntoView();
            _mediaSidebar.TagsHeader.Focus(NavigationMethod.Tab);
            return;
        }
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
        if (!_mediaToggle.IsEffectivelyVisible) return;
        // A click right after a window resize decides with the width the page has now, not the one before the quiet timer fires.
        _wideBooruSidebar?.FinishWindowResize();
        SetMediaSidebarOpen(!_mediaSidebarOpen, _mediaSidebarColumn.IsKeyboardFocusWithin);
    }

    private void SetMediaSidebarOpen(bool open, bool returnFocus)
    {
        if (_closed || open == _mediaSidebarOpen && !(open && _sidebarProfile?.BooruMediaSidebarClosedWide == true)) return;
        string? focusedPost = _sidebarContent?.Row.Post.PostId ?? _cursorPostId;
        if (_sidebarProfile is { } config)
        {
            config.BooruMediaSidebarClosedWide = WideSidebarRule.ClosedAfterToggle(
                _useWideBooruSidebar, config.BooruMediaSidebarClosedWide, open);
            if (!_useWideBooruSidebar) config.BooruMediaSidebar = open;
            _saveSidebarChoices?.Invoke(config.BooruMediaSidebar, config.BooruMediaSidebarClosedWide);
        }
        _mediaSidebarOpen = open;
        if (!open) _expandedSidebarTagGroups.Clear();
        RenderMediaSidebar(_model.Search.View);
        if (_sidebarProfile == null) SaveMediaSidebar?.Invoke(open);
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
        if (_closed || _resultView == BooruResultView.Gallery || !IsCurrentSearchSurface()) return;
        BooruSearchView view = _model.Search.View;
        var rows = view.VisibleRows;
        if (rows.IsEmpty || delta == 0) return;
        int next = CurrentItemIndex(rows) + Math.Sign(delta);
        if (next < 0 || next >= rows.Length)
        {
            if (CanGoToPage(view, delta))
                SidebarPageTask = OpenActions.StartObserved(
                    () => GoToPageAsync(view.Page + Math.Sign(delta), fromSidebar: true), "booru.sidebar.page");
            return;
        }
        string postId = rows[next].Post.PostId;
        SetCursor(postId, requestSidebarSample: true);
        ResultCards.FirstOrDefault(child => child.Name == "BooruResult:" + postId)?.BringIntoView();
    }

    internal Task SidebarPageTask { get; private set; } = Task.CompletedTask;

    private void PresentSidebarNavigation(BooruSearchView view, int index)
    {
        MediaStageBar bar = _mediaSidebar.Navigation;
        bar.SetPosition(index + 1, view.Rows.Length, Texts.T("reader.sidebar.position", index + 1, view.Rows.Length));
        if (index == 0 && CanGoToPage(view, -1))
            SetPageArrow(bar.Previous, CommandCatalog.Label("pagination.previous"));
        if (index == view.Rows.Length - 1 && CanGoToPage(view, 1))
            SetPageArrow(bar.Next, KnownLastPage(view) is { } last
                ? Texts.T("booru.panel.nextPageOf", view.Page + 1, last)
                : CommandCatalog.Label("pagination.next"));

        static void SetPageArrow(Button arrow, string label)
        {
            arrow.IsEnabled = true;
            ToolTip.SetTip(arrow, label);
            AutomationProperties.SetName(arrow, label);
        }
    }

    private void FocusSidebarHit(string postId)
    {
        SetCursor(postId);
        FocusHit(postId, WorkspaceFocusInput.Current);
    }

    private double MediaSidebarHostWidth() => _mediaLayout?.Bounds.Width ?? 0;

    private double MediaSidebarAvailableHeight()
    {
        double hostHeight = _mediaLayout?.Bounds.Height ?? 0;
        // Below a top dock the page header shares the host; the room stays the same on either side of the move.
        double header = _headerHome != null ? Header.Bounds.Height + Header.Margin.Top + Header.Margin.Bottom : 0;
        return AdaptiveMediaDockRules.AvailableVerticalRoom(hostHeight - header, 0, headerVisible: false);
    }

    private Decorator? _headerHome;
    private Thickness _headerHomeMargin;

    // A dock at the top stands above the whole page: the page header (tabs and search tools) moves below it into the
    // results host and returns to its own slot afterwards. Only a header in a plain slot (the Booru page) moves.
    private void PlaceHeaderBelowTopDock(bool below)
    {
        if (_mediaLayout is not { } layout) return;
        Control header = Header;
        if (below == (_headerHome != null)) return;
        var focusManager = TopLevel.GetTopLevel(header)?.FocusManager;
        Control? focused = header.IsKeyboardFocusWithin ? focusManager?.GetFocusedElement() as Control : null;
        TabItem? focusedTab = focused?.GetSelfAndVisualAncestors().OfType<TabItem>().FirstOrDefault();
        if (below)
        {
            if (header.Parent is not Decorator home) return;
            _headerHome = home;
            _headerHomeMargin = home.Margin;
            home.Child = null;
            home.IsVisible = false;
            Grid.SetRow(header, HorizontalDockRows.FirstHeaderRowBelowDock);
            Grid.SetColumn(header, 0);
            Grid.SetColumnSpan(header, 3);
            header.Margin = new Thickness(0, 0, 0, _headerHomeMargin.Bottom);
            layout.Children.Add(header);
        }
        else
        {
            layout.Children.Remove(header);
            Grid.SetRow(header, 0);
            Grid.SetColumnSpan(header, 1);
            header.Margin = default;
            if (_headerHome is { } home)
            {
                home.Child = header;
                home.IsVisible = true;
            }
            _headerHome = null;
        }
        if (focused != null)
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed) return;
                if (focusManager?.GetFocusedElement() is Control current && current is not TopLevel
                    && current.IsEffectivelyVisible && !ReferenceEquals(current, focused)) return;
                TabItem? selected = _tabs.SelectedItem as TabItem;
                // Opening Watchers moves the header back above the results. Keep the newly
                // selected tab focused even when the opener is still visible after the move.
                bool openedWatchers = ReferenceEquals(focused, _openWatchers) && ReferenceEquals(selected, _watchersTab);
                if (!openedWatchers && (focusedTab == null || ReferenceEquals(focusedTab, selected))
                    && focused.IsEffectivelyVisible && focused.Focus(NavigationMethod.Tab)) return;
                if (selected is { IsEffectivelyVisible: true } && selected.Focus(NavigationMethod.Tab)) return;
                if (_input.IsEffectivelyVisible) _input.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
    }

    private double PreferredSidebarWidth => _mediaSidebarPlacement == MediaSidebarPlacement.Auto
        && _resultView != BooruResultView.Gallery && PanelDockAvailability.Allows(PanelDragEdge.Bottom)
        && AdaptiveMediaDockRules.FitsAtBottom(MediaSidebarAvailableHeight(), currentlyAtBottom: _mediaDockState.WasAtBottom)
            ? ListLayout.SideDockFrom - (_mediaDockState.WasOnSide == false ? AdaptiveMediaDockRules.WidthHysteresis : 0)
            : SidebarPageMinimum;

    private MediaPanelPlacementRoom MediaSidebarPlacementRoom() => MediaPanelPlacementRoom.Measure(
        MediaSidebarHostWidth(), SidebarPageMinimum, SidebarPageMinimum, MediaSidebarAvailableHeight(),
        currentlyOnSide: _mediaDockState.WasOnSide, currentlyAtBottom: _mediaDockState.WasAtBottom);

    private void RenderMediaSidebar(BooruSearchView view, bool requestSample = false)
    {
        view = view with { Rows = view.VisibleRows };
        bool gallery = _resultView == BooruResultView.Gallery;
        bool loading = view.Status == BooruSearchStatus.Searching && _mediaSidebar.IsVisible;
        bool supported = !_closed && IsSearchItem(_tabs.SelectedItem) && (!view.Rows.IsEmpty || loading);
        _mediaToggle.IsVisible = supported;
        double hostWidth = MediaSidebarHostWidth();
        bool measured = hostWidth > 0;
        bool previousWide = _useWideBooruSidebar;
        if (_sidebarProfile is { } profile)
        {
            if (!gallery || _mediaSidebarPlacement is MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom)
                _useWideBooruSidebar = _wideBooruSidebar?.UsesWideChoice(_mediaSidebarPlacement,
                    measured && PanelDockAvailability.SideAllowed && AdaptiveMediaDockRules.FitsOnSide(
                        hostWidth, PreferredSidebarWidth, SidebarPageMinimum, _mediaDockState.WasOnSide)) == true;
            _mediaSidebarOpen = WideSidebarRule.IsOpen(_useWideBooruSidebar,
                profile.BooruMediaSidebarClosedWide, profile.BooruMediaSidebar);
        }
        _mediaToggle.IsChecked = _mediaSidebarOpen;
        AdaptiveMediaDockPlan dockPlan = _mediaDockState.Resolve(
            panelEnabled: supported && _mediaSidebarOpen,
            placement: _mediaSidebarPlacement,
            hostWidth: hostWidth,
            nominalSideWidth: PreferredSidebarWidth,
            hardMinimumSideWidth: SidebarPageMinimum,
            availableHeight: MediaSidebarAvailableHeight(),
            savedBottomHeight: _mediaSidebarDockHeight,
            heightPercent: ReadMediaDockHeightPercent?.Invoke() ?? Config.MediaDockAutoHeightPercentDefault, manualHeight: _mediaSidebarDockHeightManual,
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
        bool wideVisibilityChanged = previousWide != _useWideBooruSidebar && visible != wasVisible;
        Vector? resultOffset = (dockEdgeChanged || wideVisibilityChanged) && !gallery ? _resultScroll.Offset : null;
        Control? scrollAnchor = resultOffset is { Y: > 0 } previous
            ? ResultCards.FirstOrDefault(card => card.Bounds.Bottom > previous.Y)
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
                    if (scrollAnchor is { IsEffectivelyVisible: true }
                        && (ReferenceEquals(scrollAnchor.Parent, _tiles) || ReferenceEquals(scrollAnchor.Parent, _results)))
                        offset += new Vector(0, scrollAnchor.Bounds.Top - anchorTop);
                    _resultScroll.Offset = offset;
                }
            }, DispatcherPriority.Loaded);
        if (visible && loading && !gallery && _sidebarContent is not null
            && _sidebarPageEntry is { } entry && entry.Revision == view.ResultRevision && entry.Page == view.Page)
        {
            _mediaSidebar.Navigation.SetPositionPending(BooruText.SearchStatus(view, paused: false));
            return;
        }
        if (!visible || view.Rows.IsEmpty)
        {
            ReleaseMediaSidebar();
            if (visible) _mediaSidebar.Navigation.IsVisible = false;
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
        if (!gallery) PresentSidebarNavigation(view, index);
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
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        bool saved = row.Load == BooruRowLoad.AlreadyLoaded;
        bool canSimilar = result.IsAvailable(ResultAction.FindSimilar, row);
        var content = (view.ResultRevision, row, Texts.Language, saved, canSimilar, ShortcutService.Current.Version, limits.DisplayLimits);
        if (_sidebarContent != content)
        {
            if (_sidebarContent is { } previousContent
                && (previousContent.Revision != view.ResultRevision || !ReferenceEquals(previousContent.Row.Post, row.Post)))
                _sidebarPictureMenu?.Close();
            _sidebarContent = content;
            _mediaSidebar.Present(target, row, saved, limits, view.ProviderName);
        }
        var actionsKey = (target, Texts.Language, ShortcutService.Current.Version, gallery, row.Load, row.CanLoad, CanOpenResultMedia(result));
        ResultCommand[] commands = result.Commands(row).ToArray();
        if (_sidebarActionsKey != actionsKey || !_sidebarActionCommands.SequenceEqual(commands))
        {
            BuildSidebarActions(row, result, commands);
            _sidebarActionsKey = actionsKey;
            _sidebarActionCommands = commands;
        }
        if (gallery) RefreshSidebarStage();
        // Build chips only for a visible, open source tags section.
        if (!_mediaSidebar.NeedsSourceTagContent)
        {
            if (_sidebarTagContent is not null || _sidebarTagMenus.Count > 0)
            {
                ReleaseSidebarTags();
                _mediaSidebar.Tags.Content = null;
            }
        }
        else RenderSidebarTags(row, result, view);
        if (requestSample && cursor >= 0 && !gallery)
            _mediaSidebar.RequestSample(_model.Search.Samples, target, ReadGallerySampleSettings,
                () => SidebarResultIsCurrent(result), () =>
                {
                    if (SidebarResultIsCurrent(result) && result.CurrentRow() is { } current)
                        _mediaSidebar.Present(target, current, current.Load == BooruRowLoad.AlreadyLoaded,
                            ReadGallerySampleSettings(), _model.Search.View.ProviderName);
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
        {
            _galleryDockPreferences = (config.BooruGalleryDockHeight, config.BooruGalleryDockOpen, config.BooruGalleryDockView);
            _galleryHitsDock.ConfigureTiles(MediaTileSizes.Parse(config.BooruGalleryTileSize),
                BooruTilePreferences.ParseFit(config.BooruGalleryTileFit), BooruTilePreferences.ParseInfo(config.BooruGalleryTileInfo));
        }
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

        if (sideBySide)
        {
            _galleryHitsDock.Configure(expanded: true, canExpand: true, _galleryDockPreferences.View);
            if (_galleryDockGrip is { } existingGrip)
            {
                if (existingGrip.IsFocused) FocusGalleryStage();
                existingGrip.IsVisible = false;
            }
            _mediaSidebarColumn.InvalidateMeasure();
            return;
        }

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
        _mediaSidebarColumn.InvalidateMeasure();
    }

    private sealed class SidebarColumnPanel : Panel
    {
        private bool _sideBySide;
        private double _leftWidth, _rightWidth, _sidebarHeight, _gripHeight, _postsHeight;

        internal BooruWorkbenchView? Owner { get; set; }
        internal double ArrangedPostsHeight => _postsHeight;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Bounds.Width;
            double height = double.IsFinite(availableSize.Height) ? availableSize.Height : Bounds.Height;
            if (Owner is not { } owner) return new Size(width, height);
            if (!owner._galleryHitsDock.IsVisible)
            {
                _sideBySide = false;
                _sidebarHeight = height;
                _gripHeight = _postsHeight = 0;
                owner._mediaSidebar.Measure(new Size(width, height));
                return new Size(
                    double.IsFinite(availableSize.Width) ? width : owner._mediaSidebar.DesiredSize.Width,
                    double.IsFinite(availableSize.Height) ? height : owner._mediaSidebar.DesiredSize.Height);
            }

            bool canSideBySide = owner._sidebarAtBottom && width >= AdaptiveMediaDockRules.HorizontalContentMinimumWidth;
            _sideBySide = canSideBySide && owner._galleryDockPreferences.Open;
            if (_sideBySide)
            {
                double gap = WorkspaceMetrics.Space8;
                double content = Math.Max(0, width - gap);
                double minLeft = Math.Min(220, content);
                double minRight = Math.Min(180, Math.Max(0, content - minLeft));
                _rightWidth = Math.Clamp(Math.Round(content * 0.45), minRight, Math.Max(minRight, content - minLeft));
                _leftWidth = Math.Max(0, content - _rightWidth);
                _sidebarHeight = _postsHeight = height;
                _gripHeight = 0;
                owner._mediaSidebar.Measure(new Size(_leftWidth, height));
                owner._galleryHitsDock.Measure(new Size(_rightWidth, height));
                return new Size(width, height);
            }

            var fit = BooruGalleryHitsDockPlan.ClampHeight(owner._galleryDockDrag?.Raw ?? owner._galleryDockPreferences.Height, height);
            bool expanded = owner._galleryDockPreferences.Open && !fit.ForcedCollapsed;
            if (!expanded)
            {
                _postsHeight = Math.Min(height, BooruGalleryHitsDockPlan.HeaderHeight);
                _gripHeight = 0;
                _sidebarHeight = Math.Max(0, height - _postsHeight);
                owner._mediaSidebar.Measure(new Size(width, _sidebarHeight));
                owner._galleryHitsDock.Measure(new Size(width, _postsHeight));
                return new Size(width, height);
            }

            bool hasGrip = owner._galleryDockGrip is { IsVisible: true };
            _gripHeight = hasGrip ? Math.Min(BooruGalleryHitsDockPlan.GripHeight, height) : 0;
            double maxSidebar = Math.Max(0, height - _gripHeight - fit.Height);
            owner._mediaSidebar.Measure(new Size(width, maxSidebar));
            _sidebarHeight = Math.Min(maxSidebar, owner._mediaSidebar.GalleryContentHeight);
            if (_sidebarHeight < maxSidebar)
                owner._mediaSidebar.Measure(new Size(width, _sidebarHeight));
            _postsHeight = Math.Max(0, height - _gripHeight - _sidebarHeight);
            if (hasGrip) owner._galleryDockGrip!.Measure(new Size(width, _gripHeight));
            owner._galleryHitsDock.Measure(new Size(width, _postsHeight));
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Owner is not { } owner) return finalSize;
            if (!owner._galleryHitsDock.IsVisible)
            {
                owner._mediaSidebar.Arrange(new Rect(finalSize));
                return finalSize;
            }
            if (_sideBySide)
            {
                owner._mediaSidebar.Arrange(new Rect(0, 0, _leftWidth, finalSize.Height));
                owner._galleryHitsDock.Arrange(new Rect(_leftWidth + WorkspaceMetrics.Space8, 0, _rightWidth, finalSize.Height));
                return finalSize;
            }
            owner._mediaSidebar.Arrange(new Rect(0, 0, finalSize.Width, _sidebarHeight));
            if (owner._galleryDockGrip is { IsVisible: true } grip)
                grip.Arrange(new Rect(0, _sidebarHeight, finalSize.Width, _gripHeight));
            double postsTop = _sidebarHeight + _gripHeight;
            owner._galleryHitsDock.Arrange(new Rect(0, postsTop, finalSize.Width, Math.Max(0, finalSize.Height - postsTop)));
            return finalSize;
        }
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
        _mediaSidebarColumn.Children.Insert(1, grip);
        grip.ResizeStarted = () =>
        {
            if (_mediaSidebarLayoutLocked) return;
            double height = _mediaSidebarColumn.ArrangedPostsHeight > 0 ? _mediaSidebarColumn.ArrangedPostsHeight : _galleryHitsDock.Bounds.Height;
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
            double height = _mediaSidebarColumn.ArrangedPostsHeight > 0 ? _mediaSidebarColumn.ArrangedPostsHeight : _galleryHitsDock.Bounds.Height;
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

    private int SavedMediaSidebarWidth => Math.Clamp(ReadMediaSidebarWidth?.Invoke() ?? ReadResponsiveMediaSidebarWidth?.Invoke(MediaSidebarHostWidth()) ?? _mediaSidebarWidth,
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
            HorizontalDockRows tracks;
            if (atTop)
            {
                PlaceHeaderBelowTopDock(true);
                tracks = HorizontalDockRows.ApplyAbove(rows, 1, dockPlan.BottomHeight, minimum);
            }
            else
            {
                PlaceHeaderBelowTopDock(false);
                HorizontalDockRows.Clear(rows, 0);
                tracks = HorizontalDockRows.Apply(rows, 0, atTop: false, dockPlan.BottomHeight, minimum);
            }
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
        PlaceHeaderBelowTopDock(false);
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
            Content = new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap }
        };
        AutomationProperties.SetAutomationId(button, button.Name);
        AutomationProperties.SetName(button, $"{source} · {open.Name}");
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
        Button? focused = _mediaSidebar.Actions.Children.OfType<Button>().FirstOrDefault(button => button.IsKeyboardFocusWithin);
        bool retainActionFocus = focused is not null && _sidebarActionsKey?.Target == result.Target;
        NavigationMethod focusMethod = WorkspaceFocusInput.ForTransfer(focused);
        ClearSidebarActions();
        bool Current() => SidebarResultIsCurrent(result);
        bool inGallery = _resultView == BooruResultView.Gallery;
        bool saved = row.Load == BooruRowLoad.AlreadyLoaded;
        ResultCommand? showInMedia = commands.FirstOrDefault(command => command.Action == ResultAction.ShowInMedia);
        ResultCommand save = commands.First(command => command.Action is ResultAction.Load or ResultAction.Cancel or ResultAction.Retry);
        string? savedReason = showInMedia is null ? MediaMenuReasons.Unavailable : null;
        Button primary = saved
            ? ActionButton("BooruPanel" + ShowInMediaPrefix + result.PostId, "check", Texts.T("booru.panel.saved"),
                showInMedia?.Label ?? savedReason!, () => result.Run(ResultAction.ShowInMedia))
            : ActionButton("BooruPanel" + save.Prefix + result.PostId, save.Icon,
                save.Action == ResultAction.Load ? Texts.T("settings.save") : save.Label, save.Tip, () => result.Run(save.Action));
        primary.IsEnabled = saved ? showInMedia is not null : result.IsAvailable(save.Action, row);
        primary.Classes.Add(saved ? "booru-stage-saved" : save.Action == ResultAction.Cancel ? "subtle" : "primary");
        if (saved && primary.Content is IconLabel savedContent)
            savedContent.Icon[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Success");
        if (!saved && save.Action == ResultAction.Cancel && primary.Content is Control cancelLabel)
        {
            primary.Content = null;
            primary.Content = new Panel
            {
                Children =
                {
                    cancelLabel,
                    new ProgressBar
                    {
                        IsIndeterminate = true, Height = 2, MinHeight = 0, VerticalAlignment = VerticalAlignment.Bottom,
                        IsHitTestVisible = false
                    }
                }
            };
        }
        AutomationProperties.SetName(primary, saved
            ? Texts.T("booru.ui.result.showInMediaFor", result.PostId) : save.Name);
        AutomationProperties.SetHelpText(primary, saved ? savedReason : save.Reason);

        ResultCommand? copyCommand = commands.FirstOrDefault(command => command.Action == ResultAction.Copy);
        ResultCommand? openCommand = commands.FirstOrDefault(command => command.Action == ResultAction.Open);
        Button? copy = LinkButton(copyCommand);
        Button? open = LinkButton(openCommand);
        Button? LinkButton(ResultCommand? command) => command is null ? null
            : ActionButton("BooruPanel" + command.Prefix + result.PostId, command.Icon, null, command.Label,
                () => result.Run(command.Action));

        string title = Texts.T("booru.toolbar.postActions");
        Button more = ActionButton("BooruPanelPostActions:" + result.PostId, "more-horizontal", null, title, () => { });
        PopupToggle.Prepare(more);
        more.Focusable = true;
        Button? enlarge = inGallery ? null : ActionButton("BooruStageEnlarge", "maximize", null,
            CommandCatalog.Label("gallery.open"), () => OpenGallery(result.PostId));
        if (enlarge != null) enlarge.IsEnabled = CanOpenResultMedia(result);
        _mediaSidebar.PresentActions(copy, open, more, enlarge, primary);
        if (retainActionFocus && focused is { } previous)
        {
            int column = Grid.GetColumn(previous);
            if (_mediaSidebar.Actions.Children.OfType<Button>().FirstOrDefault(button =>
                    Grid.GetColumn(button) == column && button.IsEnabled) is { } replacement)
                replacement.Focus(focusMethod);
        }
        Button? archiveEntry = null;
        if (saved)
        {
            string label = Texts.T("booru.ui.result.showInMedia");
            archiveEntry = new Button
            {
                Name = "BooruMediaArchiveLink", IsEnabled = showInMedia is not null,
                Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
                    Children =
                    {
                        new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center,
                            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent") }
                    }
                }
            };
            AutomationProperties.SetAutomationId(archiveEntry, archiveEntry.Name);
            AutomationProperties.SetName(archiveEntry, label);
            ToolTip.SetTip(archiveEntry, savedReason ?? label);
            ToolTip.SetShowOnDisabled(archiveEntry, true);
            archiveEntry.Click += (_, _) => { if (Current() && archiveEntry.IsEnabled) result.Run(ResultAction.ShowInMedia); };
        }
        _mediaSidebar.PresentArchiveAction(archiveEntry);

        var menuHost = _sidebarPostMenu = ContextMenuHost.ForMedia(more, () => Current()
            ? BuildResultMediaMenu(result, more, Current, () => CanOpenResultMedia(result) && OpenGallery(result.PostId),
                extendMenu: inGallery ? menu => AddGalleryWindowActions(menu.Section(), result.Target, Current) : null)
            : null, () => { if (Current()) more.Focus(WorkspaceFocusInput.Current); },
            toggle: true, placement: PlacementMode.TopEdgeAlignedRight);
        more.Click += (_, _) => { if (Current()) menuHost.Activate(); };

        Button ActionButton(string name, string icon, string? label, string tip, Action run)
        {
            Button button = new()
            {
                Name = name, Focusable = true, IsTabStop = true,
                MinWidth = 0, MinHeight = 0, Padding = default, Height = WorkspaceMetrics.InputHeight,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (label is null)
            {
                button.Classes.AddRange(["ghost", "dock-stage-button"]);
                IconButtons.Apply(button, icon, tip);
                button.Padding = default;
            }
            else
            {
                TextBlock caption = new() { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
                button.Padding = new Thickness(WorkspaceMetrics.Space4, 0);
                button[!TemplatedControl.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
                button.Content = new IconLabel(CommandBindings.IconFromKey(icon, deferMask: true), caption)
                    { ShowLabel = true, IsHitTestVisible = false };
            }
            AutomationProperties.SetAutomationId(button, name);
            AutomationProperties.SetName(button, label ?? tip);
            ToolTip.SetTip(button, tip);
            ToolTip.SetShowOnDisabled(button, true);
            button.Click += (_, _) =>
            {
                if (Current() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled) run();
            };
            return button;
        }
    }

    private void ClearSidebarActions()
    {
        _sidebarPostMenu?.Dispose();
        _sidebarPostMenu = null;
        _sidebarActionsKey = null;
        _sidebarActionCommands = [];
        _mediaSidebar.Actions.Children.Clear();
    }

    private void RenderSidebarTags(BooruResultRowView row, ResultActions result, BooruSearchView view)
    {
        if (!_mediaSidebar.CanShowBooruDetails) return;
        string filter = _mediaSidebar.AppliedTagFilter;
        Config.BooruDetailOptions options = _mediaSidebar.DetailOptions;
        var shown = _sidebarTagContent.GetValueOrDefault();
        var previous = _mediaSidebar.Tags.Content != null && shown.Target == result.Target
            && shown.Language == Texts.Language && shown.Options == options ? shown.States : null;
        if (previous != null && shown.Filter == filter && _sidebarTagDraft == (view.Mode, view.Input)) return;

        var draft = view.Mode == BooruInputMode.Tags
            ? BooruInput.ReadTagDraft(view.Input, out _, view.ProviderId, _model.Search.ProfileFor(view)) : null;
        var states = row.Post.Tags.Where(tag => tag.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(tag => (Tag: tag, State: BooruTagDraft.State(draft, tag.Name))).ToArray();
        bool filtered = filter.Length > 0;
        if (previous == null || filtered != (shown.Filter.Length > 0) || !states.AsSpan().SequenceEqual(previous))
        {
            ReleaseSidebarTags();
            _mediaSidebar.Tags.Content = BuildSidebarTags(row, result, states, filtered, options);
        }
        _sidebarTagContent = (result.Target, Texts.Language, filter, options, states);
        _mediaSidebar.SetTagMatchCount(filtered ? states.Length : null);
        _sidebarTagDraft = (view.Mode, view.Input);
    }

    private Control BuildSidebarTags(BooruResultRowView row, ResultActions result,
        (BooruTag Tag, BooruTagDraftState State)[] states, bool filtered, Config.BooruDetailOptions options)
    {
        string hint = Texts.T("booru.panel.tagGestures");
        bool untyped = row.Post.Tags.All(tag => tag.Category == BooruTagCategory.Unknown);
        BooruSidebarTagGroups groups = new();
        foreach (BooruTagCategory category in SidebarTagOrder)
        {
            var tags = states.Where(item => item.Tag.Category == category)
                .OrderBy(item => item.State == BooruTagDraftState.Absent).ToArray();
            if (tags.Length == 0) continue;
            int total = row.Post.Tags.Count(tag => tag.Category == category);
            string accessibleCategory = Texts.T("booru.ui.tagCategory." + category);
            string label = accessibleCategory;
            string color = category == BooruTagCategory.Unknown ? nameof(BooruTagCategory.General) : category.ToString();
            Border dot = new()
            {
                Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center,
                [!Border.CornerRadiusProperty] = PillRadiusExtension.ForControl(),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.TagCategory." + color)
            };
            string count = BooruMediaSidebar.FormatTagCount(filtered ? tags.Length : null, total);
            bool showCount = filtered || total >= options.GroupCountThreshold;
            TextBlock categoryName = new()
            {
                Text = showCount ? Texts.T("booru.panel.tagCategoryCount", label, count) : label,
                Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
                [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Caption.Size"),
                [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Caption.LineHeight")
            };
            DockPanel.SetDock(dot, Dock.Left);
            var heading = new DockPanel
            {
                Name = "BooruPanelTagGroup:" + category, VerticalAlignment = VerticalAlignment.Center,
                HorizontalSpacing = WorkspaceMetrics.Space4, Children = { dot, categoryName }
            };
            AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
            AutomationProperties.SetName(heading, showCount
                ? Texts.T("booru.panel.tagCategoryCount", accessibleCategory, count) : accessibleCategory);
            int limit = category switch
            {
                BooruTagCategory.General => options.MainTagLimit,
                BooruTagCategory.Unknown when untyped => options.MainTagLimit,
                BooruTagCategory.Meta or BooruTagCategory.Unknown => options.SecondaryTagLimit,
                _ => options.CreditTagLimit
            };
            bool pageable = tags.Length - limit > options.TagLimitTolerance;
            bool expanded = _expandedSidebarTagGroups.Contains(category);
            List<Control> chips = [];
            foreach (var (tag, state) in tags.Take(pageable && !expanded ? limit : tags.Length))
            {
                ChipOutline outline = WorkspaceChips.CreateSourceTag(tag.Name, category, compact: true, wrap: true);
                outline.Classes.AddRange(["chip-quiet", "booru-sidebar-source-tag"]);
                outline.Classes.Set(WorkspaceChips.Selected, state == BooruTagDraftState.Included);
                outline.Classes.Set(WorkspaceChips.Exclude, state is BooruTagDraftState.Excluded or BooruTagDraftState.Both);
                DraftTagButton chip = new()
                {
                    Name = "BooruPanelTag:" + tag.Name, Content = outline, Focusable = true, IsTabStop = true,
                    Classes = { WorkspaceChips.SourceButton }, Cursor = new Cursor(StandardCursorType.Hand)
                };
                string tagAndCategory = Texts.T("media.breakdown.summary", accessibleCategory, tag.Name);
                string name = state switch
                {
                    BooruTagDraftState.Included => Texts.T("booru.ui.tags.alreadyInSearch", tagAndCategory),
                    BooruTagDraftState.Excluded or BooruTagDraftState.Both => Texts.T("media.filter.combo.excluded", tagAndCategory),
                    _ => Texts.T("booru.ui.tags.addFor", tag.Name, accessibleCategory)
                };
                AutomationProperties.SetAutomationId(chip, chip.Name);
                AutomationProperties.SetName(chip, name);
                AutomationProperties.SetHelpText(chip, hint);
                ToolTip.SetTip(chip, hint);
                bool clickRemoves = state == BooruTagDraftState.Included;
                chip.Click += (_, _) =>
                {
                    if (!SidebarTagsAreCurrent(result)) return;
                    if (chip.NewTabOnClick)
                    {
                        SearchTagInNewTab(tag.Name, CaptureResultLink(result.Target));
                        return;
                    }
                    var action = chip.ExcludeOnClick ? BooruTagDraftAction.Exclude
                        : clickRemoves ? BooruTagDraftAction.Remove : BooruTagDraftAction.Include;
                    EditTagDraft(tag.Name, action, CaptureResultLink(result.Target));
                    FocusSidebarHit(result.PostId);
                };
                _sidebarTagMenus.Add(new ContextMenuHost(chip,
                    () => SidebarTagsAreCurrent(result) ? ComposeTagMenu(tag.Name, result.Target, clickRemoves: clickRemoves,
                        afterDraftEdit: () => { if (SidebarTagsAreCurrent(result)) FocusSidebarHit(result.PostId); }) : null,
                    () => { if (SidebarTagsAreCurrent(result)) FocusSidebarHit(result.PostId); }));
                chips.Add(chip);
            }
            if (pageable)
            {
                Button toggle = new()
                {
                    Name = "BooruPanelTagLimit:" + category, Classes = { "ghost", "booru-tag-limit" },
                    Content = Texts.T(expanded ? "booru.panel.tagLess" : "booru.panel.tagMore", tags.Length - limit),
                    ContentTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock
                    {
                        Text = text, TextWrapping = TextWrapping.Wrap
                    }),
                    MinHeight = 24, Padding = new Thickness(WorkspaceMetrics.Space8 + WorkspaceMetrics.Space2, 0)
                };
                AutomationProperties.SetAutomationId(toggle, toggle.Name);
                AutomationProperties.SetName(toggle, toggle.Content as string);
                toggle.Click += (_, _) =>
                {
                    if (!SidebarTagsAreCurrent(result)) return;
                    if (!_expandedSidebarTagGroups.Add(category)) _expandedSidebarTagGroups.Remove(category);
                    NavigationMethod method = WorkspaceFocusInput.ForTransfer(toggle);
                    RenderSidebarTagGroupExpansion(toggle.Name!, method);
                };
                chips.Add(toggle);
            }
            bool metadata = category is BooruTagCategory.Artist or BooruTagCategory.Copyright or BooruTagCategory.Character
                || (category == BooruTagCategory.Unknown && !untyped);
            groups.AddGroup(metadata, heading, chips);
        }
        bool hasGeneral = states.Any(item => item.Tag.Category == BooruTagCategory.General);
        if ((!hasGeneral || row.Post.Rating != BooruRating.General) && BooruMediaSidebar.CreateDetailRating(row.Post) is { } rating)
            groups.AddGroup(metadata: true, rating, []);
        if (states.Length == 0)
            groups.AddHint(new TextBlock
            {
                Text = Texts.T(!row.Post.Tags.IsEmpty ? "emptyState.filtered.title"
                    : row.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags)
                    ? "booru.media.tags.none" : "booru.tags.notProvided"),
                Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap
            });
        return groups;
    }

    private bool SidebarTagsAreCurrent(ResultActions result) =>
        _mediaSidebar.Tags.IsEffectivelyVisible && _mediaSidebar.CanShowBooruDetails && SidebarResultIsCurrent(result);

    private void RenderSidebarTagGroupExpansion(string name, NavigationMethod method)
    {
        _sidebarTagContent = null;
        RenderMediaSidebar(_model.Search.View);
        if (WorkspaceFocusInput.IsKeyboard(method))
            _mediaSidebar.Tags.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == name)?.Focus(method);
    }

    private void ReleaseSidebarTags()
    {
        foreach (ContextMenuHost menu in _sidebarTagMenus) menu.Dispose();
        _sidebarTagMenus.Clear();
        _sidebarTagDraft = null;
        _sidebarTagContent = null;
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
        _mediaSidebar.PresentArchiveAction(null);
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
        _booruView.Dispose();
        _mediaSidebar.Dispose();
    }
}
