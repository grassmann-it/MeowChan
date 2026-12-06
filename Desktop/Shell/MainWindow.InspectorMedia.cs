using System;
using System.Collections.Generic;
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
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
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
    private static readonly TimeSpan InspectorPreviewDebounce = TimeSpan.FromMilliseconds(175);
    private InspectorThreadStamp? _inspectorMediaStamp;
    private CancellationTokenSource? _inspectorMediaRead;
    private GalleryEntry[] _inspectorMediaEntries = Array.Empty<GalleryEntry>();
    private bool _applyingInspectorTab;
    private int? _inspectorMediaCount;
    private readonly Dictionary<WorkView, bool> _inspectorTabsByView = new();
    private bool _inspectorHeaderCompact;
    private bool _inspectorSourceDetailsOpen;
    private bool _inspectorMediaNeedsRead;
    private int _inspectorMediaVisit;
    private string? _inspectorMediaNoticeKey;
    private LocalBooruPreviewPolicy? _inspectorBooruPreviewPolicy;
    private InspectorThreadReads? _inspectorThreadReads;

    // P-056: posts and media request their archive reads here, one shared read per selection state.
    internal InspectorThreadReads InspectorReads => _inspectorThreadReads ??= new(
        async (thread, token) =>
        {
            await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
            return await reader.ReadThreadAsync(thread, token).ConfigureAwait(false);
        },
        async (thread, recent, token) =>
        {
            await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
            return await reader.ReadThreadExcerptAsync(thread, recent, token).ConfigureAwait(false);
        });

    private void InitializeInspectorMedia()
    {
        ThumbnailDecodeGate gate = _archivePage?.ListThumbnailGate ?? new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots);
        InspectorMediaGrid.FitSquareCellsToViewport();
        InspectorMediaGrid.UseDecodeGate(gate);
        InspectorMediaGrid.OpenRequested += OpenInspectorMediaTile;
        InspectorMediaGrid.EnableLargePreview(
            () => !InspectorHidesMedia && InspectorMediaBody.IsVisible
                && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp) && AllowsInspectorLargePreview(stamp.Thread),
            () => _config.TileHoverPreview);
        InspectorOpeningMedia.EnableLargePreview(
            () => !InspectorHidesMedia && _inspectorPostStamp is { } stamp
                && CanActivateInspectorPost(stamp) && AllowsInspectorLargePreview(stamp.Capture.Thread),
            () => _config.TileHoverPreview);
        InspectorPreviewTabs.AddHandler(KeyDownEvent, OnInspectorPreviewTabKey, RoutingStrategies.Tunnel);
        InspectorRecentList.StateChanged += UpdateInspectorHeaderCompact;
        // MR-04: details opened by keyboard land in the post list. A key dispatch is what makes an opening a keyboard opening (a click on the
        // same button asks for nothing): the window's tunnel handlers see every key first, its last bubble handlers end the dispatch.
        AddHandler(KeyDownEvent, OnInspectorKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        InitializeInspectorPosts(gate);
        InspectorTileCount.Minimum = Config.InspectorTileCountMinimum;
        InspectorTileCount.Maximum = Config.InspectorTileCountMaximum;
        InspectorTileSize.Minimum = Config.InspectorTileSizeMinimum;
        InspectorTileSize.Maximum = Config.InspectorTileSizeMaximum;
        InspectorTileSize.Increment = 4;
        InspectorMediaHeight.Minimum = Config.InspectorMediaHeightPercentMinimum;
        InspectorMediaHeight.Maximum = Config.InspectorMediaHeightPercentMaximum;
        InspectorMediaHeight.Increment = 5;
        InspectorMediaStrip.Minimum = Config.InspectorMediaStripMinimum;
        InspectorMediaStrip.Maximum = Config.InspectorMediaStripMaximum;
        InspectorQuoteLines.Minimum = Config.InspectorQuoteLinesMinimum;
        InspectorQuoteLines.Maximum = Config.InspectorQuoteLinesMaximum;
        InspectorReplyRefs.Minimum = Config.InspectorReplyRefsMinimum;
        InspectorReplyRefs.Maximum = Config.InspectorReplyRefsMaximum;
        InspectorMediaSkeleton.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        InspectorMediaSkeleton.ItemTemplate = new FuncDataTemplate<int>((size, _) =>
            new Border { Classes = { "inspector-preview-tile" }, Width = size, Height = size, Margin = new Avalonia.Thickness(0, 0, 4, 4) });
    }

    private bool AllowsInspectorLargePreview(ResourceId thread) => !BooruMediaIdentity.IsBooruThread(thread)
        || (BooruMediaIdentity.TryGetPostKey(thread, out BooruPostKey post)
            && _inspectorBooruPreviewPolicy?.For(post) == BooruPreviewTreatment.Show);

    private void LocalizeInspectorMedia()
    {
        SetInspectorIcon(InspectorMediaSettings, "sliders", "detail.previewSettings");
        IconButtons.WithText(InspectorPostMore, "chevron-down");
        IconButtons.WithText(InspectorMediaShowAll, CommandCatalog.Get("thread.show-in-media").Icon);
        InspectorMediaShowAll.Content = Texts.T("detail.showAll");
        ToolTip.SetTip(InspectorMediaShowAll, Texts.T("detail.showAll"));
        AutomationProperties.SetName(InspectorMediaGrid, Texts.T("detail.media"));
        InspectorMediaNotice.Text = _inspectorMediaNoticeKey == null ? string.Empty : Texts.T(_inspectorMediaNoticeKey);
        InspectorMediaGrid.RefreshTileNames();
        string post = Texts.T("detail.post");
        InspectorPostTabLabel.Text = post;
        SetInspectorControlText(InspectorPostTab, post, post);
        AutomationProperties.SetName(InspectorPreviewTabs, Texts.T("detail.previewTabs"));
        LocalizeInspectorPosts();
        RefreshInspectorPreviewHeading();
    }

    private void RefreshInspectorPreviewHeading()
    {
        string label = _inspectorMediaCount is int count ? Texts.T("detail.mediaCount", count) : Texts.T("detail.media");
        InspectorMediaTabLabel.Text = label;
        SetInspectorControlText(InspectorMediaTab, label, label);
    }

    private void ApplyInspectorHeight() => SizeInspectorSummary();

    // MR-01: the header takes at most Config.InspectorHeaderPercent of the panel; the post list keeps the rest.
    internal static double InspectorSummaryMaxHeight(double panelHeight, int percent) =>
        Math.Max(96, panelHeight * Math.Clamp(percent, Config.InspectorHeaderPercentMinimum, Config.InspectorHeaderPercentMaximum) / 100d);

    private void SizeInspectorSummary()
    {
        double height = WorkspaceInspector.Bounds.Height;
        if (height > 0) InspectorSummaryScroll.MaxHeight = InspectorSummaryMaxHeight(height, _config.InspectorHeaderPercent);
    }

    /// <summary>
    /// The header shrinks to title and status while a reply is open or the list has scrolled. A header that shrank because of
    /// scrolling stays small until the list is back at the top with room to scroll again, so the shrink cannot make the list fit
    /// and flip the header back and forth.
    /// </summary>
    internal static bool InspectorHeaderShouldCompact(bool compact, bool anyOpen, double offset, double extent, double viewport, double reserve)
    {
        if (anyOpen) return true;
        if (!compact) return offset > 0.5 && extent > viewport;
        return !(offset <= 0.5 && extent - viewport > reserve);
    }

    private void UpdateInspectorHeaderCompact()
    {
        InspectorRecentPostList list = InspectorRecentList;
        bool compact = InspectorHeaderShouldCompact(_inspectorHeaderCompact, list.HasOpenPost,
            list.ScrollOffset, list.ScrollExtent, list.ScrollViewport, InspectorHeaderGrowReserve);
        SetInspectorHeaderCompact(compact && InspectorPostBody.IsVisible && InspectorRecentPosts.IsVisible);
    }

    private const double InspectorHeaderGrowReserve = 120;

    private void SetInspectorHeaderCompact(bool compact)
    {
        _inspectorHeaderCompact = compact;
        InspectorHeaderDetails.IsVisible = !compact;
    }

    private void OnInspectorSourceDetailsMenuClick(object? sender, RoutedEventArgs e) => SetInspectorSourceDetailsOpen(!_inspectorSourceDetailsOpen);

    internal void OpenInspectorSourceDetails() => SetInspectorSourceDetailsOpen(true);

    private void SetInspectorSourceDetailsOpen(bool open)
    {
        _inspectorSourceDetailsOpen = open;
        SetInspectorSourceDetailsMenuText();
        RefreshWorkspaceInspector();
    }

    private void SetInspectorSourceDetailsMenuText()
    {
        InspectorSourceDetailsMenu.Header = Texts.T(_inspectorSourceDetailsOpen ? "detail.hideSource" : "detail.showSource");
        InspectorSourceDetailsMenu.Icon ??= CommandBindings.NamedIcon("link");
    }

    // MR-04: Details opened by keyboard land in the post list, which loads after the panel opened.
    private bool _keyDispatch;
    private bool _inspectorFocusPosts;
    private IInputElement? _inspectorFocusPostsOrigin;

    private void OnInspectorKeyDown(object? sender, KeyEventArgs e)
    {
        // A key pressed outside the panel means the person moved on (the thread list, a field): a list that is still loading no
        // longer takes the focus. Keys pressed where the panel parked the focus keep the request.
        if (!WorkspaceInspector.IsKeyboardFocusWithin) _inspectorFocusPosts = false;
        _keyDispatch = true;
    }

    private void OnInspectorKeyUp(object? sender, KeyEventArgs e) => _keyDispatch = true;

    private void OnInspectorKeyDone(object? sender, KeyEventArgs e) => _keyDispatch = false;

    /// <summary>Details opens: a keyboard opening puts the focus into the panel, into the post list as soon as it has posts.</summary>
    private void RequestInspectorPostFocus()
    {
        if (!_keyDispatch) return;
        // The toggle keeps the focus until the posts are there: Space must not press it again and close the panel.
        if (DetailsToggleButton.IsKeyboardFocusWithin) FocusInspectorPreviewTabs();
        _inspectorFocusPosts = true;
        _inspectorFocusPostsOrigin = FocusManager?.GetFocusedElement();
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
            if (InspectorRecentPosts.IsEffectivelyVisible && InspectorRecentList.FocusPosts()) _inspectorFocusPosts = false;
        }, DispatcherPriority.Loaded);
    }

    // The focus is still where the request left it, or inside that element (a cell of the focused thread table).
    private static bool FocusStaysAt(IInputElement? focused, IInputElement? origin) =>
        ReferenceEquals(focused, origin) || focused is Visual inner && origin is Visual outer && outer.IsVisualAncestorOf(inner);

    // MR-04: Tab leaves the post list toward the tabs of the panel; the tabs also hold the focus while Details opens by keyboard.
    private bool FocusInspectorPreviewTabs()
    {
        if (!InspectorPreviewHeader.IsEffectivelyVisible) return false;
        return ((InspectorPreviewTabs.SelectedItem as TabItem) ?? InspectorPostTab).Focus(NavigationMethod.Tab);
    }

    private bool InspectorShowsMedia => InspectorPreviewTabs.SelectedIndex == 1;

    private void OnInspectorPreviewTabKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not TabItem item
            || !InspectorPreviewTabs.Items.Contains(item)) return;
        int index = e.Key switch
        {
            Key.Left or Key.Right => ReferenceEquals(item, InspectorPostTab) ? 1 : 0,
            Key.Home => 0,
            Key.End => 1,
            _ => -1
        };
        if (index < 0) return;
        e.Handled = true;
        InspectorPreviewTabs.SelectedIndex = index;
        ((TabItem)InspectorPreviewTabs.Items[index]!).Focus(NavigationMethod.Directional);
    }

    private void OnInspectorPreviewTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_workspaceInitialized || _applyingInspectorTab || !ReferenceEquals(e.Source, InspectorPreviewTabs)) return;
        WorkView view = ConfiguredWorkView;
        bool media = InspectorShowsMedia;
        _inspectorTabsByView[view] = media;
        string mode = _config.WorkspaceMode;
        ++_inspectorMediaVisit;
        RefreshWorkspaceInspector();
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.GetLayoutProfile(mode).InspectorShowsMedia = media),
            "inspector.preview-tab");
    }

    private void UpdateInspectorPreviewVisibility()
    {
        if (!_workspaceInitialized) return;
        if (CanShowInspectorPreviews()) _workspaceRefresh?.Request();
        else PauseInspectorPreviews();
    }

    private void OnInspectorMediaSettingsOpening(object? sender, EventArgs e)
    {
        InspectorPostCountLabel.Text = Texts.T("detail.postLimit");
        InspectorPostCount.Value = _config.InspectorPostLimit;
        InspectorTileCountLabel.Text = Texts.T("detail.tileCount");
        InspectorTileSizeLabel.Text = Texts.T("detail.tileSize");
        InspectorMediaApply.Content = Texts.T("settings.save");
        InspectorTileCount.Value = _config.InspectorTileCount;
        InspectorTileSize.Value = _config.InspectorTileSize;
        InspectorMediaHeightLabel.Text = Texts.T("detail.mediaHeight");
        InspectorMediaHeight.Value = _config.InspectorMediaHeightPercent;
        InspectorMediaStripLabel.Text = Texts.T("detail.mediaStrip");
        InspectorMediaStrip.Value = _config.InspectorMediaStrip;
        InspectorQuoteLinesLabel.Text = Texts.T("detail.quoteLines");
        InspectorQuoteLines.Value = _config.InspectorQuoteLines;
        InspectorReplyRefsLabel.Text = Texts.T("detail.replyRefs");
        InspectorReplyRefs.Value = _config.InspectorReplyRefs;
    }

    private void OnInspectorMediaSettingsOpened(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosing && InspectorMediaSettings.Flyout?.IsOpen == true && InspectorPostCount.IsEffectivelyVisible)
                InspectorPostCount.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);

    private void OnInspectorMediaSettingsClosed(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || !InspectorMediaSettings.IsEffectivelyVisible || !InspectorMediaSettings.IsEffectivelyEnabled) return;
            object? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused == null || ReferenceEquals(focused, TopLevel.GetTopLevel(this)))
                InspectorMediaSettings.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);

    private async void OnInspectorMediaSettingsSave(object? sender, RoutedEventArgs e)
    {
        if (InspectorPostCount.Value is not decimal posts || InspectorTileCount.Value is not decimal count
            || InspectorMediaHeight.Value is not decimal mediaHeight || InspectorMediaStrip.Value is not decimal mediaStrip
            || mediaHeight != decimal.Truncate(mediaHeight) || mediaStrip != decimal.Truncate(mediaStrip)
            || InspectorQuoteLines.Value is not decimal quoteLines || InspectorReplyRefs.Value is not decimal replyRefs
            || quoteLines != decimal.Truncate(quoteLines) || replyRefs != decimal.Truncate(replyRefs)
            || InspectorTileSize.Value is not decimal size || posts != decimal.Truncate(posts) || count != decimal.Truncate(count)
            || size != decimal.Truncate(size) || !InspectorMediaApply.IsEnabled) return;
        InspectorMediaApply.IsEnabled = false;
        try
        {
            await _session.SaveViewPreferencesAsync(config =>
            {
                config.InspectorPostLimit = (int)posts;
                config.InspectorTileCount = (int)count;
                config.InspectorTileSize = (int)size;
                config.InspectorMediaHeightPercent = (int)mediaHeight;
                config.InspectorMediaStrip = (int)mediaStrip;
                config.InspectorQuoteLines = (int)quoteLines;
                config.InspectorReplyRefs = (int)replyRefs;
            });
            if (_isClosing) return;
            InspectorMediaSettings.Flyout?.Hide();
            InspectorMediaSettings.Focus(NavigationMethod.Tab);
            RefreshWorkspaceInspector();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-settings")) { }
        finally { InspectorMediaApply.IsEnabled = true; }
    }

    private bool CanShowInspectorPreviews() => _workspaceInitialized && !_isClosing && !_galleryCoversWorkspace && !_largeReaderOpen
        && !IsDownloadsWatcherTab && WindowState != WindowState.Minimized && WorkspaceInspector.IsEffectivelyVisible
        && _selectedPage == WorkspacePage.Downloads;

    private void RefreshInspectorPreviews(object? selection, bool single)
    {
        WorkView view = ConfiguredWorkView;
        _applyingInspectorTab = true;
        try
        {
            bool media = _inspectorTabsByView.GetValueOrDefault(view,
                _config.GetLayoutProfile(_config.WorkspaceMode).InspectorShowsMedia);
            InspectorPreviewTabs.SelectedIndex = media ? 1 : 0;
        }
        finally { _applyingInspectorTab = false; }

        InspectorPreviewHeader.IsVisible = selection != null;
        bool expanded = selection != null;
        InspectorMediaBody.IsVisible = expanded && InspectorShowsMedia;
        InspectorPostBody.IsVisible = expanded && !InspectorShowsMedia;
        InspectorMediaSettings.IsVisible = single && selection is ThreadRow;
        SizeInspectorSummary();
        // The compact header belongs to the post list only (not the media tab, not an empty selection).
        if (!InspectorPostBody.IsVisible) SetInspectorHeaderCompact(false);
        else UpdateInspectorHeaderCompact();

        if (!CanShowInspectorPreviews())
        {
            PauseInspectorPreviews();
            return;
        }

        ThreadRow? row = single ? selection as ThreadRow : null;
        if (row == null || _inspectorSelectionWatch != row.WatchId || _inspectorSelectionThread != row.Snapshot.Id)
        {
            ClearInspectorPreviews();
            _inspectorSelectionWatch = row?.WatchId;
            _inspectorSelectionThread = row?.Snapshot.Id;
        }
        if (row == null)
        {
            string key = selection is BoardRow ? "detail.boardPreview" : "detail.selectOneThread";
            SetInspectorPostNotice(key);
            SetInspectorMediaNotice(key);
            RefreshInspectorPreviewHeading();
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        CompiledPostFilters filters = InspectorPostFilters;
        InspectorThreadStamp stamp = new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
            snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia);
        if (_inspectorCountStamp != stamp)
        {
            _inspectorCountStamp = stamp;
            _inspectorMediaCount = !BooruMediaIdentity.IsBooruThread(snapshot.Id) && !filters.AppliesTo(snapshot.Id)
                ? row.CompletedMedia : null;
        }
        RefreshInspectorPreviewHeading();
        InspectorMediaShowAll.IsEnabled = _restoreCompleted && !RowCommandBusy;

        if (_postFilterSession is { Current: null, LoadError: null })
        {
            PauseInspectorPreviews();
            SetInspectorPostNotice("detail.postsLoading");
            SetInspectorMediaNotice("detail.previewLoading");
            return;
        }

        if (InspectorPostBody.IsVisible) RefreshInspectorPosts(stamp, filters);
        else PauseInspectorPosts();

        if (InspectorHidesMedia) InspectorMediaGrid.DismissLargePreview();
        bool showMedia = InspectorMediaBody.IsVisible;
        InspectorMediaGrid.SetDecodePaused(!showMedia);
        if (showMedia) RefreshInspectorMedia(stamp, filters);
        else PauseInspectorMedia();
    }

    private long? _inspectorSelectionWatch;
    private ResourceId? _inspectorSelectionThread;
    private InspectorThreadStamp? _inspectorCountStamp;
    private CompiledPostFilters InspectorPostFilters => _archivePage?.PostFilter.Filters ?? CompiledPostFilters.Empty;

    private bool AllowsInspectorThread(ResourceId thread) => !BooruMediaIdentity.IsBooruThread(thread)
        || ReadLocalGalleryBoundary().Allows(thread);

    private void RefreshInspectorMedia(InspectorThreadStamp stamp, CompiledPostFilters filters)
    {
        InspectorMediaGrid.SetTileSize(_config.InspectorTileSize);
        if (_inspectorMediaStamp == stamp && !_inspectorMediaNeedsRead)
        {
            if (_inspectorMediaRead == null) ApplyInspectorMediaEntries();
            return;
        }
        bool sameWatch = _inspectorMediaStamp?.Watch == stamp.Watch;
        if (!sameWatch) ClearInspectorMedia();
        else CancelInspectorMediaRead();
        _inspectorMediaStamp = stamp;
        _inspectorMediaNeedsRead = false;
        if (_inspectorMediaEntries.Length == 0)
        {
            InspectorMediaSkeleton.ItemsSource = Enumerable.Repeat(_config.InspectorTileSize, 3).ToArray();
            SetInspectorMediaNotice("detail.previewLoading");
        }
        _inspectorMediaRead = new CancellationTokenSource();
        CancellationToken token = _inspectorMediaRead.Token;
        long generation = InspectorReads.Select(stamp);
        OpenActions.Start(() => LoadInspectorMediaAsync(stamp, filters, generation, token), "inspector.media");
    }

    private async Task LoadInspectorMediaAsync(InspectorThreadStamp stamp, CompiledPostFilters filters, long generation,
        CancellationToken token)
    {
        try
        {
            await Task.Delay(InspectorPreviewDebounce, token);
            GalleryEntry[] entries = [];
            if (await Task.Run(() => AllowsInspectorThread(stamp.Thread), token))
            {
                // The complete thread and the manifests are shared with the posts of the same selection state.
                ArchivedThreadView? thread = await InspectorReads.ReadThreadAsync(generation, token);
                if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
                if (thread != null)
                {
                    InspectorManifestSet manifests = await InspectorReads.ReadManifestsAsync(generation, stamp,
                        thread.MediaDirectories, thread.ProfileDirectory, token);
                    if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
                    entries = await Task.Run(() => BuildInspectorGallery(thread,
                        manifests, InspectorPostProjection.Classify(thread, filters, token), token), token);
                }
            }
            if (token.IsCancellationRequested || !CanShowInspectorPreviews() || !InspectorMediaBody.IsVisible) return;
            if (!InspectorReads.Accept(generation)) { AbandonInspectorMediaRead(token); return; }
            CancelInspectorMediaRead();
            _inspectorMediaEntries = entries;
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

    private void ApplyInspectorMediaEntries()
    {
        int tileCount = Math.Min(_config.InspectorTileCount, _inspectorMediaEntries.Length);
        if (_inspectorAppliedTileCount != tileCount || _inspectorMediaNoticeKey == "detail.previewLoading")
        {
            _inspectorAppliedTileCount = tileCount;
            InspectorMediaGrid.SetEntries(_inspectorMediaEntries, tileCount);
            SetInspectorMediaNotice(tileCount == 0 ? "detail.previewEmpty" : null);
        }
    }

    private void SetInspectorMediaNotice(string? key)
    {
        _inspectorMediaNoticeKey = key;
        InspectorMediaGrid.IsVisible = InspectorMediaShowAll.IsVisible = _inspectorMediaEntries.Length > 0;
        InspectorMediaSkeleton.IsVisible = key == "detail.previewLoading";
        InspectorMediaNotice.IsVisible = key != null;
        InspectorMediaNotice.Text = key == null ? string.Empty : Texts.T(key);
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
        InspectorMediaGrid.SetDecodePaused(true);
        if (_inspectorMediaRead != null) _inspectorMediaNeedsRead = true;
        CancelInspectorMediaRead();
    }

    private void PauseInspectorPreviews()
    {
        ++_inspectorMediaVisit;
        PauseInspectorMedia();
        PauseInspectorPosts();
        _inspectorThreadReads?.Reset();
    }

    private void ClearInspectorPreviews()
    {
        ClearInspectorMedia();
        ClearInspectorPosts();
        SetInspectorHeaderCompact(false);
        _inspectorFocusPosts = false;
        _inspectorThreadReads?.Reset();
        _inspectorSelectionWatch = null;
        _inspectorSelectionThread = null;
        _inspectorCountStamp = null;
        _inspectorMediaCount = null;
    }

    private void RefreshInspectorContentBoundary()
    {
        if (_inspectorSelectionThread is not { } thread || !BooruMediaIdentity.IsBooruThread(thread)) return;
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
            includeOtherMedia: true, token);
        if (result.Entries.Count == 0 && (manifestFailure != null || result.Warnings.Count > 0))
            throw new IOException(manifestFailure?.Message ?? result.Warnings[0], manifestFailure);
        bool concealed = verdicts?.Any(verdict => verdict.Visibility != ReaderPostVisibility.Shown) == true;
        return result.Entries.Where(entry => entry.Kind is SavedMediaKind.Image or SavedMediaKind.Video
            && (!concealed || entry.Post is { } post && InspectorPostProjection.IsShown(verdicts, thread.FindPostIndex(post.PostId))))
            .ToArray();
    }

    private void OnInspectorShowAllMedia(object? sender, RoutedEventArgs e)
    {
        if (_inspectorMediaEntries.FirstOrDefault() is { } first && sender is Control origin)
            OpenInspectorMediaTile(first, origin);
    }

    private async void OpenInspectorMediaTile(GalleryEntry entry, Control origin)
    {
        if (_inspectorMediaStamp is not { } stamp) return;
        GalleryEntry[] entries = _inspectorMediaEntries;
        int visit = _inspectorMediaVisit;
        bool Current() => visit == _inspectorMediaVisit && stamp == _inspectorMediaStamp
            && InspectorMediaBody.IsVisible && ReferenceEquals(entries, _inspectorMediaEntries) && CanActivateInspectorThread(stamp);
        if (!Current()) return;
        try { await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-gallery")) { }
    }

    private bool CanActivateInspectorThread(InspectorThreadStamp stamp) => CanShowInspectorPreviews() && _restoreCompleted
        && !WorkspaceCommandBusy && !RowCommandBusy && !_selectionCommandRunning
        && DownloadsTabs.SelectedIndex == 0 && SelectedThreads().Length == 1 && LeadThread is { } lead
        && lead.WatchId == stamp.Watch && lead.Snapshot.Id == stamp.Thread;
}
