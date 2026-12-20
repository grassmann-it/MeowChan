using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    internal readonly record struct InspectorCaptureStamp(long Watch, ResourceId Thread, long? Revision);
    internal readonly record struct InspectorThreadStamp(InspectorCaptureStamp Content, string Directory, int Saved, int Transferred)
    {
        internal long Watch => Content.Watch;
        internal ResourceId Thread => Content.Thread;
    }
    private InspectorThreadStamp? _inspectorMediaStamp;
    private CancellationTokenSource? _inspectorMediaRead;
    private GalleryEntry[] _inspectorMediaEntries = Array.Empty<GalleryEntry>();
    private int? _inspectorMediaCount;
    private bool _inspectorMediaNeedsRead;
    private int _inspectorMediaVisit;
    private string? _inspectorMediaNoticeKey;

    private InspectorThreadReads? _inspectorThreadReads;
    private bool _inspectorPreviewVisible;

    // P-056: posts and media request their archive reads here, one shared read per selection state.
    internal InspectorThreadReads InspectorReads => _inspectorThreadReads ??= new(
        ReadInspectorArchiveThreadAsync,
        async (thread, recent, token) =>
        {
            await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
            return await reader.ReadThreadExcerptAsync(thread, recent, token).ConfigureAwait(false);
        });

    private async Task<ArchivedThreadView?> ReadInspectorArchiveThreadAsync(ResourceId thread, CancellationToken token)
    {
        await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadThreadAsync(thread, token).ConfigureAwait(false);
    }

    private void InitializeInspectorMedia()
    {
        LocalPreviewPolicy privacy = LocalMediaPreviewPrivacy.For(LocalPreviewArea.Downloads);
        _inspectorPrivacyRoot = privacy.AttachTo(InspectorPreviewSlot);
        InspectorQuotePreview.PrivacyPolicy = privacy;
        InitializeInspectorOpeningPreview();
        ArchivePageHost.PropertyChanged += (_, change) =>
        {
            if (change.Property == ContentControl.ContentProperty && ArchivePageHost.Content is ArchivePage currentArchive)
                currentArchive.InstallLocalPreviewPrivacy(LocalMediaPreviewPrivacy);
        };
        if (ArchivePageHost.Content is ArchivePage archive) archive.InstallLocalPreviewPrivacy(LocalMediaPreviewPrivacy);
        ThumbnailDecodeGate gate = _archivePage?.ListThumbnailGate ?? new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots);
        InitializeInspectorProblems();
        InspectorPreviewTabs.SelectionChanged += OnInspectorPreviewTabChanged;
        InspectorPreviewTabs.AddHandler(KeyDownEvent, OnInspectorPreviewTabKey, RoutingStrategies.Tunnel);
        InspectorMediaTab.SizeChanged += (_, e) => { if (e.WidthChanged) RefreshInspectorPreviewHeading(); };
        ThumbnailViewport.TrackWindow(WorkspaceBody, visible =>
        {
            if (_inspectorPreviewVisible == visible) return;
            _inspectorPreviewVisible = visible;
            UpdateInspectorPreviewVisibility();
        });
        InspectorMediaGrid.FitCellsToViewport(_config.InspectorTileMinimumEdge, _config.InspectorTileMaximumEdge);
        InspectorMediaGrid.UseDecodeGate(gate);
        InspectorMediaGrid.PreviewAllowed = entry => InspectorPostFiltersReady && !InspectorHidesMedia && AllowsInspectorPixels(entry.Key.Thread);
        InspectorMediaGrid.ReadTileBadges = InspectorTileBadges;
        InspectorRecentList.PreviewAllowed = InspectorMediaGrid.PreviewAllowed;
        InspectorMediaGrid.OpenRequested = (entry, origin) => RunInspectorTileActionAsync(InspectorPreviewAction.Gallery, entry, origin);
        InspectorMediaGrid.ActionRequested += (action, entry, origin) =>
            OpenActions.Start(() => RunInspectorTileActionAsync(action, entry, origin), "inspector.media-action");
        InspectorMediaGrid.MediaMenuFactory = (entry, origin, current, openGallery, showInThread) =>
            BuildInspectorMediaMenu(entry, origin, current, openGallery, showInThread,
                rateAndTag: () => OpenInspectorMediaRateAndTagAsync(entry, origin, current));
        InspectorMediaGrid.RouteMediaShortcut = (e, entry, origin, current) => TryRouteInspectorMediaCommand(e, entry, origin, current);
        InspectorMediaGrid.InspectPostRequested = TryInspectMediaPost;
        InspectorMediaGrid.EnableLargePreview(
            () => !InspectorHidesMedia && InspectorMediaBody.IsVisible
                && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp) && AllowsInspectorPixels(stamp.Thread),
            () => _config.TileHoverPreview);
        // f-H3: the profile's hover limits reach the inspector grid as soon as the shell is built
        // (later saves re-apply them through ConfigureMediaPanel).
        Config.FeedbackLimitOptions feedback = _config.GetFeedbackLimitOptions().Clamped();
        InspectorMediaGrid.ConfigureLargePreview(feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        InspectorMediaGrid.ConfigureArrowDebounce(_config.ClampedGridArrowDebounceMilliseconds);
        DownloadsWatcherFindingGrid.ConfigureLargePreview(feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        // A keyboard opening moves focus into the active tab and into the post list if Posts is selected.
        AddHandler(KeyDownEvent, OnInspectorKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        InitializeInspectorPosts();
        InitializeInspectorSplit();
        InitializeInspectorMediaStage();
        InspectorTileCount.Minimum = Config.InspectorTileCountMinimum;
        InspectorTileCount.Maximum = Config.InspectorTileCountMaximum;
        InspectorTileSize.Minimum = Config.InspectorTileSizeMinimum;
        InspectorTileSize.Maximum = Config.InspectorTileSizeMaximum;
        InspectorTileSize.Increment = 4;
        foreach (SettingsNumberInput edge in new[] { InspectorTileMinimumEdge, InspectorTileMaximumEdge })
        {
            edge.Minimum = Config.InspectorTileEdgeMinimum;
            edge.Maximum = Config.InspectorTileEdgeMaximum;
        }
        InspectorMediaHeight.Minimum = Config.InspectorMediaHeightPercentMinimum;
        InspectorMediaHeight.Maximum = Config.InspectorMediaHeightPercentMaximum;
        InspectorMediaHeight.Increment = 5;
        InspectorMediaStrip.Minimum = Config.InspectorMediaStripMinimum;
        InspectorMediaStrip.Maximum = Config.InspectorMediaStripMaximum;
        InspectorQuoteLines.Minimum = Config.InspectorQuoteLinesMinimum;
        InspectorQuoteLines.Maximum = Config.InspectorQuoteLinesMaximum;
        InspectorReplyRefs.Minimum = Config.InspectorReplyRefsMinimum;
        InspectorReplyRefs.Maximum = Config.InspectorReplyRefsMaximum;
        InitializeInspectorSkeleton(InspectorMediaSkeleton);
        InitializeInspectorSkeleton(DownloadsWatcherFindingSkeleton);
    }

    private static void InitializeInspectorSkeleton(ItemsControl skeleton)
    {
        skeleton.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        skeleton.ItemTemplate = new FuncDataTemplate<int?>((item, _) =>
        {
            if (item is not int size) return new Control();
            return new Border
            {
                Classes = { "inspector-preview-tile" }, Width = size, Height = size,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder"),
                Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4), ClipToBounds = true,
                Child = new TileLoadingSkeleton { Delay = TimeSpan.Zero, IsLoading = true }
            };
        });
    }

    private MediaBadgeState InspectorTileBadges(GalleryEntry entry)
    {
        if (_isClosing) return default;
        var key = MeowChan.Favorites.FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        var (_, color) = PublishedSectionLabel(key);
        int? tags = MeowChan.Tags.MediaTagSubjects.Of(entry) is { } subject
            ? _session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject).Count : null;
        return new MediaBadgeState(Favorite: _session.IsFavorite(entry), TagCount: tags, Label: color);
    }

    private void LocalizeInspectorMedia()
    {
        SetInspectorIcon(InspectorMediaSettings, "sliders", "detail.previewSettings", opensMenu: true);
        InspectorInfoTabLabel.Text = Texts.T("detail.infoTab");
        AutomationProperties.SetName(InspectorInfoTab, InspectorInfoTabLabel.Text);
        CommandBindings.ApplyLabeled(InspectorInfoRules, "rules.edit-scope", Texts.T("detail.infoMediaRulesAction"),
            describe: null);
        CommandBindings.EnsureIconBeforeText(InspectorInfoWatchSettings, "sliders");
        string watchSettings = Texts.T("detail.infoGlobalCheckSettings");
        InspectorInfoWatchSettings.Content = watchSettings;
        ToolTip.SetTip(InspectorInfoWatchSettings, watchSettings);
        AutomationProperties.SetName(InspectorInfoWatchSettings, watchSettings);
        // The opening post uses the same Reader action as a post in the mini reader.
        CommandBindings.EnsureIconBeforeText(InspectorInfoOpenPost, CommandCatalog.Get("thread.read").Icon, wrapLabel: true);
        string openPost = Texts.T("detail.infoReadOpeningPost");
        InspectorInfoOpenPost.Content = openPost;
        ToolTip.SetTip(InspectorInfoOpenPost, openPost);
        ToolTip.SetShowOnDisabled(InspectorInfoOpenPost, true);
        AutomationProperties.SetName(InspectorInfoOpenPost, openPost);
        AutomationProperties.SetName(InspectorPreviewTabs, Texts.T("detail.previewTabs"));
        AutomationProperties.SetName(InspectorMediaGrid, Texts.T("detail.media"));
        LocalizeInspectorMediaStage();
        RefreshInspectorMediaNotice();
        InspectorMediaGrid.RefreshTileNames();
        LocalizeInspectorSplit();
        LocalizeInspectorPosts();
        RefreshInspectorPreviewHeading();
    }

    private void RefreshInspectorPreviewHeading()
    {
        InspectorPostTabLabel.Text = Texts.T("detail.postsTab");
        AutomationProperties.SetName(InspectorPostTab, InspectorPostTabLabel.Text);
        bool watcher = IsDownloadsWatcherTab;
        int? mediaCount = watcher ? _downloadsWatcherFindingCount : _inspectorMediaCount;
        if (!watcher && InspectorMediaBody.IsVisible)
            mediaCount = _inspectorAppliedTileCount >= 0 || _inspectorMediaNoticeKey == "detail.previewEmpty" ? InspectorMediaGrid.ItemCount : null;
        string mediaLabel = Texts.T(watcher ? "downloads.watcher.findings" : "detail.mediaTab");
        string? count = mediaCount is int total ? FormatInspectorCount(total) : null;
        string tabName = count == null ? mediaLabel
            : Texts.T(watcher ? "downloads.watcher.findingsCount" : "detail.mediaCount", count);
        double width = InspectorMediaTab.Bounds.Width - InspectorMediaTab.Padding.Left - InspectorMediaTab.Padding.Right;
        InspectorMediaTabLabel.Text = !watcher && count != null && width > 0
            && MeasureInspectorHeaderText(tabName, InspectorMediaTabLabel) > width ? mediaLabel : tabName;
        AutomationProperties.SetName(InspectorMediaTab, tabName);
        ToolTip.SetTip(InspectorMediaTab, tabName);
    }

    private InspectorDetailTab? _inspectorSessionTab;
    private InspectorDetailTab? _watcherInspectorSessionTab;
    private bool _restoringInspectorTab;

    private InspectorDetailTab ActiveInspectorTab => InspectorPreviewTabs.SelectedItem switch
    {
        TabItem tab when tab == InspectorProblemsTab => InspectorDetailTab.Problems,
        TabItem tab when tab == InspectorPostTab => InspectorDetailTab.Posts,
        TabItem tab when tab == InspectorMediaTab => InspectorDetailTab.Media,
        _ => InspectorDetailTab.Info
    };

    private void RestoreInspectorTab()
    {
        bool watcher = IsDownloadsWatcherTab;
        InspectorDetailTab tab = (watcher ? _watcherInspectorSessionTab : _inspectorSessionTab)
            ?? _config.GetInspectorStartupTab(watcher);
        TabItem target = tab switch
        {
            InspectorDetailTab.Problems when InspectorProblemsTab.IsVisible => InspectorProblemsTab,
            InspectorDetailTab.Posts => watcher ? InspectorInfoTab : InspectorPostTab,
            InspectorDetailTab.Media => InspectorMediaTab,
            _ => InspectorInfoTab
        };
        // Problems and progress refresh the tabs even while the user is reading a post.
        if (ReferenceEquals(InspectorPreviewTabs.SelectedItem, target)) return;
        _restoringInspectorTab = true;
        try { InspectorPreviewTabs.SelectedItem = target; }
        finally { _restoringInspectorTab = false; }
        if (!_inspectingMediaPost)
        {
            ClearInspectorMediaPostOrigin();
            _inspectorMediaJump = null;
        }
    }

    private TabItem[] VisibleInspectorTabs() => InspectorPreviewTabs.Items.OfType<TabItem>()
        .Where(tab => tab.IsVisible).ToArray();

    private void CycleInspectorTab(bool backward)
    {
        TabItem[] tabs = VisibleInspectorTabs();
        int index = Array.IndexOf(tabs, InspectorPreviewTabs.SelectedItem as TabItem);
        InspectorPreviewTabs.SelectedItem = tabs[(index + tabs.Length + (backward ? -1 : 1)) % tabs.Length];
        FocusInspectorPreviewTabs();
    }

    // Posts can load after a keyboard opening.
    private bool _keyDispatch;
    private bool _inspectorFocusPosts;
    private IInputElement? _inspectorFocusPostsOrigin;
    private NavigationMethod _inspectorFocusPostsMethod;

    private void OnInspectorKeyDown(object? sender, KeyEventArgs e)
    {
        // A key pressed outside the panel means the person moved on (the thread list, a field): a list that is still loading no
        // longer takes the focus. Keys pressed where the panel parked the focus keep the request.
        if (!InspectorLayout.IsKeyboardFocusWithin) _inspectorFocusPosts = false;
        _keyDispatch = true;
    }

    private void OnInspectorKeyUp(object? sender, KeyEventArgs e) => _keyDispatch = true;

    private void OnInspectorKeyDone(object? sender, KeyEventArgs e) => _keyDispatch = false;

    /// <summary>Moves focus into the active detail tab after a keyboard opening or an explicit post jump.</summary>
    private void RequestInspectorPostFocus(bool force = false)
    {
        if (!force && !_keyDispatch) return;
        // The toggle keeps the focus until the posts are there: Space must not press it again and close the panel.
        if (ActiveInspectorTab != InspectorDetailTab.Posts || DetailsToggleButton.IsKeyboardFocusWithin)
            FocusInspectorPreviewTabs();
        if (ActiveInspectorTab != InspectorDetailTab.Posts) return;
        _inspectorFocusPosts = true;
        _inspectorFocusPostsOrigin = FocusManager?.GetFocusedElement();
        _inspectorFocusPostsMethod = _keyDispatch ? NavigationMethod.Tab : WorkspaceFocusInput.Current;
        TryFocusInspectorPosts();
    }

    private void TryFocusInspectorPosts()
    {
        if (!_inspectorFocusPosts) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_inspectorFocusPosts || _isClosing) return;
            // The focus moved on in the meantime (a click, another control): it is not taken away a second time.
            if (!FocusStaysAt(FocusManager?.GetFocusedElement(), _inspectorFocusPostsOrigin))
            {
                _inspectorFocusPosts = false;
                return;
            }
            if (_inspectorPostRead != null)
            {
                if (DetailsToggleButton.IsKeyboardFocusWithin && FocusInspectorPreviewTabs())
                    _inspectorFocusPostsOrigin = FocusManager?.GetFocusedElement();
                return;
            }
            if (InspectorRecentPosts.IsEffectivelyVisible && InspectorRecentList.FocusPosts(_inspectorFocusPostsMethod))
                _inspectorFocusPosts = false;
            else if (DetailsToggleButton.IsKeyboardFocusWithin && FocusInspectorPreviewTabs())
                _inspectorFocusPostsOrigin = FocusManager?.GetFocusedElement();
        }, DispatcherPriority.Loaded);
    }

    // The focus is still where the request left it, inside that element, or fell back to the window root while a popup closed.
    private static bool FocusStaysAt(IInputElement? focused, IInputElement? origin) =>
        focused is null or TopLevel || ReferenceEquals(focused, origin)
        || focused is Visual inner && origin is Visual outer && outer.IsVisualAncestorOf(inner);

    // MR-04: the selected tab holds focus during a keyboard opening while the post list loads.
    private bool FocusInspectorPreviewTabs() =>
        InspectorPreviewHeader.IsEffectivelyVisible && InspectorPreviewTabs.SelectedItem is TabItem selected && selected.Focus();

    private void OnInspectorPreviewTabKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not TabItem item || !InspectorPreviewTabs.Items.Contains(item)) return;
        if (e.Key is Key.Enter or Key.Space)
        {
            InspectorPreviewTabs.SelectedItem = item;
            e.Handled = true;
            return;
        }
        TabItem[] tabs = VisibleInspectorTabs();
        int selected = Array.IndexOf(tabs, item);
        int index = e.Key switch
        {
            Key.Left => (selected + tabs.Length - 1) % tabs.Length,
            Key.Right => (selected + 1) % tabs.Length,
            Key.Home => 0,
            Key.End => tabs.Length - 1,
            _ => -1
        };
        if (index < 0) return;
        e.Handled = true;
        InspectorPreviewTabs.SelectedItem = tabs[index];
        tabs[index].Focus(NavigationMethod.Directional);
    }

    private void OnInspectorPreviewTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_workspaceInitialized || _restoringInspectorTab || InspectorPreviewTabs.SelectedIndex < 0
            || !ReferenceEquals(e.Source, InspectorPreviewTabs)) return;
        if (!_inspectingMediaPost)
        {
            ClearInspectorMediaPostOrigin();
            _inspectorMediaJump = null;
        }
        bool watcher = IsDownloadsWatcherTab;
        InspectorDetailTab tab = ActiveInspectorTab;
        if (watcher)
        {
            _downloadsWatcherDetailsMenu?.Close();
            _watcherInspectorSessionTab = tab;
            DownloadsWatcherInspector.Offset = default;
        }
        else
        {
            InspectorMoreActions.Flyout?.Hide();
            _inspectorSessionTab = tab;
        }
        // r87: Posts and Media show one stage; the picture travels with the tab change (same image, same place, same width).
        GalleryEntryKey? carried = tab == InspectorDetailTab.Media && !watcher ? InspectorSplitCurrent?.EntryKey
            : tab == InspectorDetailTab.Posts && !watcher ? _inspectorStagedEntry?.EntryKey : null;
        if (tab == InspectorDetailTab.Media && !watcher) _inspectorCarriedMediaKey = carried;
        if (tab == InspectorDetailTab.Posts && carried is { PostId: not null } && !_inspectingMediaPost) _inspectorMediaJump = carried;
        // r93: a running video goes on at the same place on the other tab's stage (two players, one hand-over; see the r93 report).
        _pendingInspectorStageResume = null;
        if (carried != null && tab == InspectorDetailTab.Media && InspectorSplitVideo.CapturePlaybackHandoff() is { } postsVideo)
        {
            // The Media stage may not exist yet; it picks the hand-over up when it is created.
            if (InspectorMediaStageVideo is { } stageVideo) stageVideo.ResumeWhenOffered(postsVideo);
            else _pendingInspectorStageResume = postsVideo;
        }
        else if (!_inspectingMediaPost && carried != null && tab == InspectorDetailTab.Posts
            && InspectorMediaStageVideo?.CapturePlaybackHandoff() is { } mediaVideo)
            InspectorSplitVideo.ResumeWhenOffered(mediaVideo);
        RefreshInspectorPreviewTab();
        if (tab == InspectorDetailTab.Media && !watcher) ApplyInspectorCarriedMedia();
        else if (tab == InspectorDetailTab.Posts && carried is { PostId: { } post } && _inspectorMediaJump == carried)
            InspectorRecentList.TryRevealPost(post, carried);
        if (tab == InspectorDetailTab.Problems) return;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
        {
            if (watcher) config.LastWatcherInspectorTab = tab;
            else config.LastInspectorTab = tab;
        }), "inspector.preview-tab");
    }

    private void RefreshInspectorPreviewTab()
    {
        ++_inspectorMediaVisit;
        CancelInspectorPostVisit();
        RefreshWorkspaceInspector();
    }

    private bool InspectorCompactContent => DetailsDockRules.Density(InspectorPreviewSlot.Bounds.Height) == DetailsDockDensity.Line;
    private int InspectorExcerptLineCount => InspectorCompactContent ? 1 : _config.InspectorExcerptLines;

    private void ApplyInspectorContentDensity()
    {
        bool compact = InspectorCompactContent;
        UpdateInspectorMediaLayout();
        InspectorPostFilterBar.Settings = _config.DownloadsPostsLayout;
        InspectorRecentList.SetPostsLayout(_config.DownloadsPostsLayout);
        InspectorRecentList.SetExcerptLines(InspectorExcerptLineCount);
        InspectorProblemsBody.Classes.Set("compact-contents", compact);
        Panel retryHost = compact ? InspectorTabProblemActions : InspectorProblemBodyActions;
        MoveInspectorControl(InspectorMediaRetryButton, retryHost);
        bool showTabRetry = compact && InspectorProblemsBody.IsVisible;
        if (InspectorTabProblemActions.IsVisible != showTabRetry)
        {
            InspectorTabProblemActions.IsVisible = showTabRetry;
            ArrangeInspectorTabs();
        }
        InspectorNextStep.IsVisible = !compact && !string.IsNullOrEmpty(InspectorNextStep.Text);
        if (InspectorInfoBody.IsVisible) UpdateInspectorInfoSectionsLayout();
    }

    private void UpdateInspectorPreviewVisibility()
    {
        if (!_workspaceInitialized) return;
        if (IsDownloadsWatcherTab)
        {
            if (!_inspectorPreviewVisible)
            {
                DownloadsWatcherFindingGrid.SetDecodePaused(true);
                CancelWatcherPreviewRead();
            }
            else _workspaceRefresh?.Request();
        }
        else if (CanShowInspectorPreviews()) _workspaceRefresh?.Request();
        else PauseInspectorPreviews();
    }

    private void OnInspectorMediaSettingsOpening(object? sender, EventArgs e)
    {
        RefreshInspectorLocalPreviewMenu();
        OpenInspectorSplitSettings();
        InspectorDockSizeSettings.IsVisible = _config.ThreadPreviewPlacement is not (ThreadPreviewPlacement.Right or ThreadPreviewPlacement.Left);
        InspectorDockSizeLabel.Text = Texts.T("detail.dock.sizeSetting");
        InspectorDockSizeChoice.ItemsSource = Enum.GetValues<DetailsDockSize>().Select(DownloadsDetailsSizeLabel).ToArray();
        InspectorDockSizeChoice.SelectedIndex = (int)_config.DownloadsDetailsDockSize;
        InspectorDockRowsLabel.Text = Texts.T("detail.dock.listRows");
        InspectorDockRows.Minimum = Config.DownloadsDetailsListRowsMinimum;
        InspectorDockRows.Maximum = Config.DownloadsDetailsListRowsMaximum;
        InspectorDockRows.Value = _config.DownloadsDetailsListRows;
        InspectorStartupTabLabel.Text = Texts.T("detail.startupTab");
        InspectorStartupTabChoice.ItemsSource = new[]
        {
            Texts.T("detail.infoTab"), Texts.T("detail.postsTab"), Texts.T("detail.mediaTab"), Texts.T("detail.startupTabLast")
        };
        InspectorStartupTabChoice.SelectedIndex = (int)_config.InspectorStartupTab;
        InspectorPostCountLabel.Text = Texts.T("detail.postLimit");
        InspectorPostCount.Value = _config.InspectorPostLimit;
        InspectorTileCountLabel.Text = Texts.T("detail.tileCount");
        InspectorTileSizeLabel.Text = Texts.T("detail.tileSize");
        InspectorTileMinimumEdgeLabel.Text = Texts.T("detail.tileMinimumEdge");
        InspectorTileMaximumEdgeLabel.Text = Texts.T("detail.tileMaximumEdge");
        InspectorTileEdgeError.Text = Texts.T("detail.tileEdgeOrder");
        InspectorTileEdgeError.IsVisible = false;
        InspectorMediaApply.Content = Texts.T("settings.save");
        InspectorTileCount.Value = _config.InspectorTileCount;
        InspectorTileSize.Value = _config.InspectorTileSize;
        InspectorTileMinimumEdge.Value = _config.InspectorTileMinimumEdge;
        InspectorTileMaximumEdge.Value = _config.InspectorTileMaximumEdge;
        InspectorMediaHeightLabel.Text = Texts.T("detail.mediaHeight");
        InspectorMediaHeight.Value = _config.InspectorMediaHeightPercent;
        InspectorMediaStripLabel.Text = Texts.T("detail.mediaStrip");
        InspectorMediaStrip.Value = _config.InspectorMediaStrip;
        InspectorQuoteLinesLabel.Text = Texts.T("detail.quoteLines");
        InspectorQuoteLines.Value = _config.InspectorQuoteLines;
        InspectorReplyRefsLabel.Text = Texts.T("detail.replyRefs");
        InspectorReplyRefs.Value = _config.InspectorReplyRefs;
    }

    private CheckBox? _inspectorLocalPreviewMenu;

    private void RefreshInspectorLocalPreviewMenu()
    {
        RemoveInspectorLocalPreviewMenu();
        if (IsDownloadsWatcherTab || !LocalMediaPreviewPrivacy.IsConfigured(LocalPreviewArea.Downloads)) return;
        CheckBox option = new()
        {
            Content = Texts.T("mediaPrivacy.session"),
            IsChecked = LocalMediaPreviewPrivacy.IsActive(LocalPreviewArea.Downloads)
        };
        AutomationProperties.SetAutomationId(option, "mediaPrivacy.session");
        option.Click += (_, _) =>
        {
            LocalMediaPreviewPrivacy.ToggleSession(LocalPreviewArea.Downloads);
            InspectorMediaSettings.Flyout?.Hide();
        };
        _inspectorLocalPreviewMenu = option;
        InspectorMediaSettingsContent.Children.Insert(1, option);
    }

    private void RemoveInspectorLocalPreviewMenu()
    {
        if (_inspectorLocalPreviewMenu is not { } previous) return;
        InspectorMediaSettingsContent.Children.Remove(previous);
        _inspectorLocalPreviewMenu = null;
    }

    private void OnInspectorMediaSettingsOpened(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosing && InspectorMediaSettings.Flyout?.IsOpen == true && InspectorStartupTabChoice.IsEffectivelyVisible)
                InspectorStartupTabChoice.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);

    private void OnInspectorMediaSettingsClosed(object? sender, EventArgs e)
    {
        RemoveInspectorLocalPreviewMenu();
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || !InspectorMediaSettings.IsEffectivelyVisible || !InspectorMediaSettings.IsEffectivelyEnabled) return;
            object? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused == null || ReferenceEquals(focused, TopLevel.GetTopLevel(this)))
                InspectorMediaSettings.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private async void OnInspectorMediaSettingsSave(object? sender, RoutedEventArgs e)
    {
        if (InspectorStartupTabChoice.SelectedIndex is < 0 or > 3
            || InspectorSplitModeChoice.SelectedIndex is < 0 or > 2 || InspectorSplitShare.Value is not decimal splitShare
            || splitShare != decimal.Truncate(splitShare) || InspectorExcerptLinesInput.Value is not decimal excerptLines
            || excerptLines != decimal.Truncate(excerptLines) || InspectorPostCount.Value is not decimal posts || InspectorTileCount.Value is not decimal count
            || InspectorMediaHeight.Value is not decimal mediaHeight || InspectorMediaStrip.Value is not decimal mediaStrip
            || mediaHeight != decimal.Truncate(mediaHeight) || mediaStrip != decimal.Truncate(mediaStrip)
            || InspectorQuoteLines.Value is not decimal quoteLines || InspectorReplyRefs.Value is not decimal replyRefs
            || quoteLines != decimal.Truncate(quoteLines) || replyRefs != decimal.Truncate(replyRefs)
            || InspectorTileSize.Value is not decimal size || posts != decimal.Truncate(posts) || count != decimal.Truncate(count)
            || size != decimal.Truncate(size) || !InspectorMediaApply.IsEnabled
            || InspectorTileMinimumEdge.Value is not decimal minimumEdge || minimumEdge != decimal.Truncate(minimumEdge)
            || InspectorTileMaximumEdge.Value is not decimal maximumEdge || maximumEdge != decimal.Truncate(maximumEdge)) return;
        InspectorTileEdgeError.IsVisible = minimumEdge > maximumEdge;
        if (InspectorTileEdgeError.IsVisible)
        {
            InspectorTileMaximumEdge.Focus(NavigationMethod.Tab);
            return;
        }
        if (InspectorDockSizeChoice.SelectedIndex is < 0 or > (int)DetailsDockSize.Custom
            || InspectorDockRows.Value is not decimal listRows || listRows != decimal.Truncate(listRows)) return;
        DetailsDockSize dockSize = (DetailsDockSize)InspectorDockSizeChoice.SelectedIndex;
        bool dockSizeChanged = dockSize != _config.DownloadsDetailsDockSize;
        InspectorSplitMode splitMode = (InspectorSplitMode)InspectorSplitModeChoice.SelectedIndex;
        bool editGeometry = !_config.DownloadsLayoutLocked;
        bool bottom = _downloadsDetailsAtBottom;
        bool stacked = InspectorSplitStacked;
        bool editBottom = editGeometry && _config.ThreadPreviewPlacement is not (ThreadPreviewPlacement.Right or ThreadPreviewPlacement.Left);
        InspectorDetailTab oldStartup = _config.InspectorStartupTab;
        InspectorDetailTab startup = (InspectorDetailTab)InspectorStartupTabChoice.SelectedIndex;
        bool watcher = IsDownloadsWatcherTab;
        InspectorDetailTab currentTab = ActiveInspectorTab;
        string profile = _config.WorkspaceMode;
        InspectorMediaApply.IsEnabled = false;
        try
        {
            if (_pendingDownloadsDetailsDock != null) await FlushWindowPreferencesAsync();
            await _session.SaveViewPreferencesAsync(config =>
            {
                if (editBottom && !config.DownloadsLayoutLocked)
                {
                    config.DownloadsDetailsDockSize = dockSize;
                    config.DownloadsDetailsListRows = (int)listRows;
                }
                if (editGeometry && !config.DownloadsLayoutLocked)
                {
                    config.GetLayoutProfile(profile).InspectorSplitModeOverride = splitMode;
                    config.InspectorSplitPostsPercent = (int)splitShare;
                    if (config.InspectorStagePercent(bottom, stacked, posts: true) != 100 - (int)splitShare)
                        config.SetInspectorStagePercent(bottom, 100 - (int)splitShare, stacked, posts: true);
                }
                if (oldStartup != startup && startup == InspectorDetailTab.Last && currentTab != InspectorDetailTab.Problems)
                {
                    if (watcher) config.LastWatcherInspectorTab = currentTab;
                    else config.LastInspectorTab = currentTab;
                }
                config.InspectorStartupTab = startup;
                config.InspectorExcerptLines = (int)excerptLines;
                config.InspectorPostLimit = (int)posts;
                config.InspectorTileCount = (int)count;
                config.InspectorTileSize = (int)size;
                config.InspectorTileMinimumEdge = (int)minimumEdge;
                config.InspectorTileMaximumEdge = (int)maximumEdge;
                config.InspectorMediaHeightPercent = (int)mediaHeight;
                config.InspectorMediaStrip = (int)mediaStrip;
                config.InspectorQuoteLines = (int)quoteLines;
                config.InspectorReplyRefs = (int)replyRefs;
            });
            if (_isClosing) return;
            InspectorMediaSettings.Flyout?.Hide();
            if (oldStartup != startup)
            {
                _inspectorSessionTab = _watcherInspectorSessionTab = null;
                RestoreInspectorTab();
            }
            if (editBottom && dockSizeChanged)
            {
                _downloadsDetailsFullHeight = false;
                _keepDownloadsDockContent = false;
                if (dockSize != DetailsDockSize.Bar) _downloadsDetailsLastExpanded = dockSize;
            }
            UpdateWorkspaceLayout();
            ConfigureInspectorSplitMedia();
            RefreshWorkspaceInspector();
            if (!InspectorMediaSettings.IsEffectivelyVisible || !InspectorMediaSettings.Focus(NavigationMethod.Tab))
                FocusInspectorPreviewTabs();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-settings")) { }
        finally { InspectorMediaApply.IsEnabled = true; }
    }

    private bool CanShowInspectorPreviews() => _workspaceInitialized && !_isClosing && !_galleryCoversWorkspace && !_largeReaderOpen
        && !_downloadsDetailsBar && !IsDownloadsWatcherTab && IsVisible && WindowState != WindowState.Minimized && _selectedPage == WorkspacePage.Downloads
        && _inspectorPreviewVisible && WorkspaceInspector.IsEffectivelyVisible;

    private void RefreshInspectorPreviews(object? selection, bool single)
    {
        ThreadRow? row = single ? selection as ThreadRow : null;
        if (_inspectorSelectionWatch != row?.WatchId || _inspectorSelectionThread != row?.Snapshot.Id)
        {
            _inspectorMediaJump = null;
            _inspectorPinnedPostId = null;
            ClearInspectorMediaPostOrigin();
            ClearInspectorPreviews();
            _inspectorSelectionWatch = row?.WatchId;
            _inspectorSelectionThread = row?.Snapshot.Id;
        }

        bool showPreview = selection != null && CanShowInspectorPreviews();
        InspectorDetailTab tab = ActiveInspectorTab;
        InspectorPreviewHeader.IsVisible = showPreview;
        InspectorPreviewSlot.IsVisible = showPreview;
        InspectorInfoBody.IsVisible = showPreview && tab == InspectorDetailTab.Info;
        InspectorMediaBody.IsVisible = showPreview && tab == InspectorDetailTab.Media;
        InspectorPostBody.IsVisible = showPreview && tab == InspectorDetailTab.Posts;
        _inspectorPostsWanted = InspectorPostBody.IsVisible;
        UpdateInspectorMediaLayout();
        ApplyInspectorSplit();

        CompiledPostFilters filters = InspectorPostFilters;
        InspectorThreadStamp stamp = default;
        if (row != null)
        {
            ThreadSnapshot snapshot = row.Snapshot;
            stamp = new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
                snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia);
            if (_inspectorCountStamp != stamp)
            {
                _inspectorCountStamp = stamp;
                _inspectorMediaCount = !BooruMediaIdentity.IsProviderNamespace(snapshot.Id) && !filters.AppliesTo(snapshot.Id)
                    ? row.CompletedMedia : null;
            }
        }
        RefreshInspectorPreviewHeading();
        if (!showPreview || tab is InspectorDetailTab.Info or InspectorDetailTab.Problems)
        {
            PauseInspectorPreviews();
            return;
        }

        if (row == null)
        {
            string key = selection is BoardRow ? "detail.boardPreview" : "detail.selectOneThread";
            SetInspectorPostNotice(key);
            SetInspectorMediaNotice(key);
            return;
        }

        if (!InspectorPostFiltersReady)
        {
            ClearInspectorPreviews();
            bool loading = _postFilterSession is { Current: null, LoadError: null };
            SetInspectorPostNotice(loading ? "detail.postsLoading" : "detail.postsError");
            SetInspectorMediaNotice(loading ? "detail.previewLoading" : "detail.previewError");
            return;
        }

        if (!PrepareInspectorBooruDecision(row.Snapshot.Id)) return;

        if (_inspectorPostsWanted) RefreshInspectorPosts(stamp, filters);
        else PauseInspectorPosts();

        if (InspectorHidesMedia) InspectorMediaGrid.DismissLargePreview();
        bool showMedia = InspectorMediaBody.IsVisible && !InspectorHidesMedia;
        InspectorMediaGrid.SetDecodePaused(!showMedia);
        if (showMedia) RefreshInspectorMedia(stamp, filters);
        else if (InspectorHidesMedia)
        {
            ClearInspectorMedia();
            SetInspectorMediaNotice("detail.previewEmpty");
        }
        else PauseInspectorMedia();
    }

    private long? _inspectorSelectionWatch;
    private ResourceId? _inspectorSelectionThread;
    private InspectorThreadStamp? _inspectorCountStamp;
    private CompiledPostFilters InspectorPostFilters => _archivePage?.PostFilter.Filters ?? _inspectorPostFilters;

    private bool AllowsInspectorThread(ResourceId thread) => InspectorBooruTreatment(thread) != BooruPreviewTreatment.Hide;
    private bool AllowsInspectorPixels(ResourceId thread) => InspectorBooruTreatment(thread) == BooruPreviewTreatment.Show;

    private void RefreshInspectorMedia(InspectorThreadStamp stamp, CompiledPostFilters filters)
    {
        InspectorMediaGrid.FitCellsToViewport(_config.InspectorTileMinimumEdge, _config.InspectorTileMaximumEdge);
        ApplyInspectorContentDensity();
        if (_inspectorMediaStamp == stamp && !_inspectorMediaNeedsRead && _inspectorMediaOnly == InspectorMediaOnly)
        {
            if (_inspectorMediaRead == null) ApplyInspectorMediaEntries();
            return;
        }
        if (_inspectorMediaStamp is { } previous &&
            (previous.Directory != stamp.Directory || previous.Content != stamp.Content && filters.AppliesTo(stamp.Thread)
                || _inspectorMediaOnly != InspectorMediaOnly))
            ClearInspectorMedia();
        else CancelInspectorMediaRead();
        _inspectorMediaStamp = stamp;
        _inspectorMediaOnly = InspectorMediaOnly;
        _inspectorMediaNeedsRead = false;
        if (_inspectorMediaEntries.Length == 0)
            SetInspectorMediaNotice("detail.previewLoading");
        _inspectorMediaRead = new CancellationTokenSource();
        CancellationToken token = _inspectorMediaRead.Token;
        long generation = InspectorReads.Select(stamp);
        OpenActions.Start(() => LoadInspectorMediaAsync(stamp, filters, _inspectorMediaOnly, generation, token), "inspector.media");
    }

    private bool _inspectorMediaOnly;

    private async Task LoadInspectorMediaAsync(InspectorThreadStamp stamp, CompiledPostFilters filters, bool mediaOnly, long generation,
        CancellationToken token)
    {
        try
        {
            GalleryEntry[] entries = [];
            if (AllowsInspectorPixels(stamp.Thread))
            {
                // The complete thread and the manifests are shared with the posts of the same selection state.
                ArchivedThreadView? thread = await InspectorReads.ReadThreadAsync(generation, token);
                if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
                if (thread != null)
                {
                    InspectorManifestSet manifests = await InspectorReads.ReadManifestsAsync(generation, stamp,
                        thread.MediaDirectories, thread.ProfileDirectory, token);
                    if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
                    ReaderQuoteGraph? graph = filters.AppliesTo(stamp.Thread) && filters.SpreadsToReplies
                        ? await InspectorReads.ReadQuoteGraphAsync(generation, thread, token) : null;
                    entries = await Task.Run(() => BuildInspectorGallery(thread,
                        manifests, InspectorPostProjection.Classify(thread, filters, token, mediaOnly, graph), token), token);
                }
            }
            if (token.IsCancellationRequested || !CanShowInspectorPreviews() || !InspectorMediaBody.IsVisible
                || !InspectorPostFiltersReady || InspectorHidesMedia || filters != InspectorPostFilters || mediaOnly != InspectorMediaOnly) return;
            if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
            CancelInspectorMediaRead();
            _inspectorMediaEntries = AllowsInspectorPixels(stamp.Thread) ? entries : [];
            SetInspectorMediaCount(stamp, _inspectorMediaEntries.Length);
            _inspectorAppliedTileCount = -1;
            ApplyInspectorMediaEntries();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || generation != InspectorReads.Generation)
        {
            AbandonInspectorMediaRead(token);
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || !CanShowInspectorPreviews() || !InspectorMediaBody.IsVisible) return;
            CancelInspectorMediaRead();
            Serilog.Log.Warning("Could not read Downloads media previews for watch {Watch} ({FailureType}).", stamp.Watch, error.GetType().Name);
            SetInspectorMediaNotice("detail.previewError");
        }
    }

    private int _inspectorAppliedTileCount = -1;
    private GalleryEntryKey? _inspectorCollapsedMediaSelection;
    // r87: the picture the Posts stage showed when the user switched to Media before its tiles were read.
    private GalleryEntryKey? _inspectorCarriedMediaKey;

    private void ApplyInspectorMediaEntries()
    {
        int tileCount = _downloadsDetailsBar ? Math.Min(_config.InspectorTileCount, _inspectorMediaEntries.Length)
            : _inspectorMediaEntries.Length;
        if (_inspectorAppliedTileCount != tileCount || _inspectorMediaNoticeKey == "detail.previewLoading")
        {
            _inspectorAppliedTileCount = tileCount;
            if (_downloadsDetailsBar && InspectorMediaGrid.SelectedItem is GalleryEntry selected)
                _inspectorCollapsedMediaSelection = selected.EntryKey;
            InspectorMediaGrid.SetEntries(_inspectorMediaEntries, tileCount);
            if (!_downloadsDetailsBar && _inspectorCollapsedMediaSelection is { } key)
            {
                _inspectorCollapsedMediaSelection = null;
                InspectorMediaGrid.SelectAndReveal(Array.FindIndex(_inspectorMediaEntries, entry => entry.EntryKey == key));
            }
            if (!_downloadsDetailsBar && _pendingInspectorMediaReturn is { } pendingReturn)
            {
                _pendingInspectorMediaReturn = null;
                RestoreInspectorMediaPostOrigin(pendingReturn);
            }
            SetInspectorMediaNotice(tileCount == 0 ? "detail.previewEmpty" : null);
        }
        ApplyInspectorCarriedMedia();
    }

    private void ApplyInspectorCarriedMedia()
    {
        if (_inspectorCarriedMediaKey is not { } key || IsDownloadsWatcherTab || ActiveInspectorTab != InspectorDetailTab.Media) return;
        int index = Array.FindIndex(_inspectorMediaEntries, entry => entry.EntryKey == key);
        if (index < 0 || index >= InspectorMediaGrid.ItemCount) return;
        _inspectorCarriedMediaKey = null;
        InspectorMediaGrid.SelectAndReveal(index);
    }

    private void SetInspectorMediaNotice(string? key)
    {
        _inspectorMediaNoticeKey = key;
        InspectorMediaGrid.IsVisible = _inspectorMediaEntries.Length > 0;
        bool loading = key == "detail.previewLoading";
        InspectorMediaSkeleton.IsVisible = loading;
        InspectorMediaSkeleton.ItemsSource = loading ? Enumerable.Repeat(_config.InspectorTileSize, ComputeInspectorMediaSkeletonCount()).ToArray() : null;
        RefreshInspectorMediaNotice();
        RefreshInspectorPreviewHeading();
    }

    private void RefreshInspectorMediaNotice()
    {
        InspectorMediaNotice.IsVisible = _inspectorMediaNoticeKey != null;
        InspectorMediaNotice.Text = _inspectorMediaNoticeKey is { } key ? Texts.T(key) : string.Empty;
        UpdateInspectorMediaLayout();
    }

    internal int ComputeInspectorMediaSkeletonCount() =>
        ComputeInspectorMediaSkeletonCount(_config.InspectorTileSize, int.MaxValue,
            InspectorMediaBody.Bounds.Width > 0 ? InspectorMediaBody.Bounds.Width
                : InspectorLayout.Bounds.Width);

    internal static int ComputeInspectorMediaSkeletonCount(int tileSize, int tileCountLimit, double availableWidth)
    {
        int tileStep = tileSize + (int)WorkspaceMetrics.Space4;
        return availableWidth > 0 ? Math.Clamp((int)Math.Floor(availableWidth / tileStep), 3, Math.Min(tileCountLimit, 12)) : 3;
    }

    // A discarded answer of an ended selection state must not leave this read pending: the next refresh reads again.
    private void AbandonInspectorMediaRead(CancellationToken token)
    {
        if (token.IsCancellationRequested || _inspectorMediaRead?.Token != token) return;
        CancelInspectorMediaRead();
        _inspectorMediaNeedsRead = true;
    }

    private void CancelInspectorMediaRead()
    {
        if (_inspectorMediaRead == null) return;
        _inspectorMediaRead.Cancel();
        _inspectorMediaRead.Dispose();
        _inspectorMediaRead = null;
    }

    private void ClearInspectorMedia()
    {
        if (_inspectorMediaStamp == null && _inspectorMediaRead == null && _inspectorMediaEntries.Length == 0
            && _inspectorMediaNoticeKey == null) return;
        CancelInspectorMediaRead();
        _inspectorMediaStamp = null;
        ++_inspectorMediaVisit;
        _inspectorMediaNeedsRead = false;
        _inspectorMediaEntries = Array.Empty<GalleryEntry>();
        _inspectorAppliedTileCount = -1;
        _inspectorCollapsedMediaSelection = null;
        CancelInspectorStageTransitionSync();
        StopInspectorMediaStage();
        InspectorMediaGrid.ClearEntries();
        SetInspectorMediaNotice(null);
    }

    private void SetInspectorMediaCount(InspectorThreadStamp stamp, int count)
    {
        if (_inspectorCountStamp != stamp) return;
        _inspectorMediaCount = count;
        RefreshInspectorPreviewHeading();
    }

    private void PauseInspectorMedia()
    {
        StopInspectorMediaStage();
        InspectorMediaGrid.SetDecodePaused(true);
        InspectorMediaSkeleton.IsVisible = false;
        InspectorMediaSkeleton.ItemsSource = null;
        if (_inspectorMediaRead != null) _inspectorMediaNeedsRead = true;
        CancelInspectorMediaRead();
    }

    private void PauseInspectorPreviews()
    {
        ++_inspectorMediaVisit;
        CancelInspectorBooruDecision();
        PauseInspectorMedia();
        PauseInspectorPosts();
        _inspectorThreadReads?.Reset();
    }

    private void ClearInspectorPreviews()
    {
        ClearInspectorMediaPostOrigin();
        _inspectorCarriedMediaKey = null;
        CancelInspectorBooruDecision();
        ClearInspectorMedia();
        ClearInspectorPosts();
        _inspectorFocusPosts = false;
        _inspectorThreadReads?.Reset();
        _inspectorSelectionWatch = null;
        _inspectorSelectionThread = null;
        _inspectorCountStamp = null;
        if (_inspectorMediaCount != null)
        {
            _inspectorMediaCount = null;
            RefreshInspectorPreviewHeading();
        }
    }

    private void RefreshInspectorContentBoundary()
    {
        if (_inspectorSelectionThread is not { } thread || !BooruMediaIdentity.IsProviderNamespace(thread)) return;
        if (_inspectorBooruDecision is { } decision && decision.Stamp == CaptureInspectorBooruStamp()) return;
        InvalidateInspectorPreviews();
    }

    private void InvalidateInspectorPreviews()
    {
        ClearInspectorPreviews();
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
    }

    internal static async Task<GalleryEntry[]> ReadInspectorGalleryAsync(ArchivedThreadView thread,
        ReaderPostVerdict[]? verdicts, CancellationToken token)
    {
        InspectorManifestSet manifests = await InspectorThreadReads.ReadManifestSetAsync(thread.MediaDirectories, thread.ProfileDirectory,
            (directory, profile, cancellation) => MediaAssetReader.OpenAsync(directory, profile, cancellation), token).ConfigureAwait(false);
        return BuildInspectorGallery(thread, manifests, verdicts, token);
    }

    internal static GalleryEntry[] BuildInspectorGallery(ArchivedThreadView thread, InspectorManifestSet manifests,
        ReaderPostVerdict[]? verdicts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Exception? manifestFailure = manifests.Failure;
        GalleryThreadResult result = GallerySelection.BuildCancellable(thread, manifests.Manifests, allSavedVersions: false,
            includeOtherMedia: true, token, displaySavedVersions: verdicts?.All(verdict => verdict.Visibility == ReaderPostVisibility.Shown) != false);
        if (result.Entries.Count == 0 && (manifestFailure != null || result.Warnings.Count > 0))
            throw new IOException(manifestFailure?.Message ?? result.Warnings[0], manifestFailure);
        bool concealed = verdicts?.Any(verdict => verdict.Visibility != ReaderPostVisibility.Shown) == true;
        return result.Entries.Where(entry => entry.Kind is SavedMediaKind.Image or SavedMediaKind.Video
            && (!concealed || entry.Post is { } post && InspectorPostProjection.IsShown(verdicts, thread.FindPostIndex(post.PostId))))
            .ToArray();
    }

    private bool CanActivateInspectorThread(InspectorThreadStamp stamp) => CanShowInspectorPreviews() && _restoreCompleted
        && !WorkspaceCommandBusy && !RowCommandBusy && !_selectionCommandRunning
        && DownloadsTabs.SelectedIndex == 0 && SelectedThreads().Length == 1 && LeadThread is { } lead
        && lead.WatchId == stamp.Watch && lead.Snapshot.Id == stamp.Thread;
}
