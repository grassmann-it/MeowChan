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
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private const double InspectorPreviewRowMinimum = 96;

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
    private bool _inspectorSourceDetailsOpen;
    private bool _inspectorMediaNeedsRead;
    private int _inspectorMediaVisit;
    private string? _inspectorMediaNoticeKey;

    private InspectorThreadReads? _inspectorThreadReads;
    private bool _inspectorPreviewVisible;
    private double _inspectorPreviewDragHeight;
    private double _inspectorPreviewDragPercent;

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
        InspectorPreviewTabs.SelectedIndex = _config.GetLayoutProfile(_config.WorkspaceMode).InspectorShowsMedia ? 1 : 0;
        InspectorPreviewTabs.SelectionChanged += OnInspectorPreviewTabChanged;
        InspectorPreviewTabs.AddHandler(KeyDownEvent, OnInspectorPreviewTabKey, RoutingStrategies.Tunnel);
        InspectorLayout.SizeChanged += (_, _) => FitInspectorPreviewRowMinimums();
        foreach (Control child in InspectorLayout.Children)
            if (Grid.GetRow(child) is 0 or 2 or 4) child.SizeChanged += (_, _) => FitInspectorPreviewRowMinimums();
        ThumbnailViewport.TrackWindow(DownloadsDock, visible =>
        {
            if (_inspectorPreviewVisible == visible) return;
            _inspectorPreviewVisible = visible;
            UpdateInspectorPreviewVisibility();
        });
        InspectorMediaGrid.FitSquareCellsToViewport();
        InspectorMediaGrid.UseDecodeGate(gate);
        InspectorMediaGrid.PreviewAllowed = entry => InspectorPostFiltersReady && !InspectorHidesMedia && AllowsInspectorPixels(entry.Key.Thread);
        InspectorRecentList.PreviewAllowed = InspectorMediaGrid.PreviewAllowed;
        InspectorMediaGrid.OpenRequested += OpenInspectorMediaTile;
        InspectorMediaGrid.InspectPostRequested = TryInspectMediaPost;
        InspectorMediaGrid.EnableLargePreview(
            () => !InspectorHidesMedia && InspectorMediaBody.IsVisible
                && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp) && AllowsInspectorPixels(stamp.Thread),
            () => _config.TileHoverPreview);
        // f-H3: the profile's hover limits reach the inspector grid as soon as the shell is built
        // (later saves re-apply them through ConfigureMediaPanel).
        Config.FeedbackLimitOptions feedback = _config.GetFeedbackLimitOptions().Clamped();
        InspectorMediaGrid.ConfigureLargePreview(feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        // MR-04: details opened by keyboard land in the post list. A key dispatch is what makes an opening a keyboard opening (a click on the
        // same button asks for nothing): the window's tunnel handlers see every key first, its last bubble handlers end the dispatch.
        AddHandler(KeyDownEvent, OnInspectorKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnInspectorKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        InitializeInspectorPosts();
        InitializeInspectorSplit();
        InspectorPreviewCollapse.Click += (_, _) => ToggleInspectorPreview();
        InspectorPreviewTabs.AddHandler(PointerReleasedEvent, OnInspectorPreviewTabPointer, handledEventsToo: true);
        CommandBindings.ObservePresentation(InspectorPreviewCollapse, RefreshInspectorPreviewCollapse);
        InspectorPreviewGrip.ResizeStarted = () =>
        {
            _inspectorPreviewDragHeight = InspectorLayout.RowDefinitions[1].ActualHeight;
            _inspectorPreviewDragPercent = _config.InspectorHeaderPercent;
        };
        InspectorPreviewGrip.ResizeMoved = delta =>
        {
            RowDefinition summary = InspectorLayout.RowDefinitions[1];
            RowDefinition preview = InspectorLayout.RowDefinitions[3];
            double availableHeight = summary.ActualHeight + preview.ActualHeight;
            if (availableHeight <= summary.MinHeight + preview.MinHeight) return;
            SetInspectorHeaderPercent(100 * (_inspectorPreviewDragHeight + delta) / availableHeight);
            _inspectorPreviewDragPercent = _config.InspectorHeaderPercent;
        };
        InspectorPreviewGrip.ResizeCompleted = () =>
        {
            SetInspectorHeaderPercent(_inspectorPreviewDragPercent);
            SaveInspectorHeaderPercent();
        };
        InspectorPreviewGrip.ResizeKey = ResizeInspectorPreviewWithKey;
        InspectorPreviewGrip.ResetRequested = () => ResizeInspectorPreviewWithKey(Key.Enter);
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
            new Border
            {
                Classes = { "inspector-preview-tile" }, Width = size, Height = size,
                Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4), ClipToBounds = true,
                Child = new TileLoadingSkeleton { Delay = TimeSpan.Zero, IsLoading = true }
            });
    }

    private void LocalizeInspectorMedia()
    {
        SetInspectorIcon(InspectorMediaSettings, "sliders", "detail.previewSettings");
        IconButtons.WithText(InspectorMediaShowAll, CommandCatalog.Get("thread.show-in-media").Icon);
        InspectorPostTabLabel.Text = Texts.T("detail.postsTab");
        AutomationProperties.SetName(InspectorPostTab, InspectorPostTabLabel.Text);
        AutomationProperties.SetName(InspectorPreviewTabs, Texts.T("detail.previewTabs"));
        InspectorMediaShowAll.Content = Texts.T("detail.showAll");
        ToolTip.SetTip(InspectorMediaShowAll, Texts.T("detail.showAll"));
        AutomationProperties.SetName(InspectorMediaGrid, Texts.T("detail.media"));
        InspectorMediaNotice.Text = _inspectorMediaNoticeKey == null ? string.Empty : Texts.T(_inspectorMediaNoticeKey);
        InspectorMediaGrid.RefreshTileNames();
        InspectorPreviewGrip.SetText(Texts.T("detail.previewResize"), Texts.T("detail.previewResizeHint"));
        RefreshInspectorPreviewCollapse();
        LocalizeInspectorSplit();
        LocalizeInspectorPosts();
        RefreshInspectorPreviewHeading();
    }

    private void RefreshInspectorPreviewHeading()
    {
        InspectorMediaTabLabel.Text = _inspectorMediaCount is int count
            ? Texts.T("detail.mediaCount", count) : Texts.T("detail.mediaTab");
        AutomationProperties.SetName(InspectorMediaTab, InspectorMediaTabLabel.Text);
    }

    private void SizeInspectorSummary()
    {
        bool showReader = InspectorPreviewHeader.IsVisible && InspectorPreviewExpanded;
        InspectorPreviewGrip.IsVisible = showReader;
        RowDefinition summary = InspectorLayout.RowDefinitions[1];
        RowDefinition preview = InspectorLayout.RowDefinitions[3];
        double percent = _config.InspectorHeaderPercent;
        if (!showReader) summary.MinHeight = preview.MinHeight = 0;
        summary.Height = showReader ? new GridLength(percent, GridUnitType.Star) : GridLength.Star;
        preview.Height = showReader ? new GridLength(100 - percent, GridUnitType.Star) : new GridLength(0);
        if (showReader) FitInspectorPreviewRowMinimums();
    }

    private void FitInspectorPreviewRowMinimums()
    {
        if (!InspectorPreviewGrip.IsVisible) return;
        RowDefinitions rows = InspectorLayout.RowDefinitions;
        double availableHeight = InspectorLayout.Bounds.Height - rows[0].ActualHeight - rows[2].ActualHeight - rows[4].ActualHeight;
        // Workspace banners can leave the inspector too short for both minimums.
        double minimum = Math.Clamp(availableHeight / 2, 0, InspectorPreviewRowMinimum);
        rows[1].MinHeight = rows[3].MinHeight = minimum;
    }

    private readonly Dictionary<string, bool> _inspectorPreviewSession = new(StringComparer.Ordinal);

    private bool InspectorPreviewExpanded =>
        _inspectorPreviewSession.TryGetValue(_config.WorkspaceMode, out bool expanded)
            ? expanded : _config.GetInspectorPreviewStartupExpanded();

    private void ToggleInspectorPreview()
    {
        if (!InspectorPreviewHeader.IsEffectivelyVisible) return;
        string mode = _config.WorkspaceMode;
        bool expanded = !InspectorPreviewExpanded;
        bool restoreFocus = !expanded && (InspectorPreviewContent.IsKeyboardFocusWithin || InspectorPreviewGrip.IsKeyboardFocusWithin);
        _inspectorPreviewSession[mode] = expanded;
        RefreshInspectorPreviewTab();
        if (restoreFocus) InspectorPreviewCollapse.Focus();
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.GetLayoutProfile(mode).InspectorPreviewExpanded = expanded),
            "inspector.preview-collapse");
    }

    private void RefreshInspectorPreviewCollapse()
    {
        bool expanded = InspectorPreviewExpanded;
        string label = Texts.T(expanded ? "detail.previewCollapse" : "detail.previewExpand");
        string icon = expanded ? "chevron-up" : "chevron-down";
        if (!Equals(InspectorPreviewCollapse.Tag, icon))
        {
            InspectorPreviewCollapse.Tag = icon;
            InspectorPreviewCollapse.Content = CommandBindings.NamedIcon(icon);
        }
        SetInspectorControlText(InspectorPreviewCollapse, label, CommandBindings.Tooltip("inspector.preview-toggle", visibleLabel: label));
    }

    private void SetInspectorHeaderPercent(double percent)
    {
        _config.InspectorHeaderPercent = percent;
        SizeInspectorSummary();
    }

    private void SaveInspectorHeaderPercent()
    {
        double percent = _config.InspectorHeaderPercent;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.InspectorHeaderPercent = percent), "inspector.preview-height");
    }

    private bool ResizeInspectorPreviewWithKey(Key key)
    {
        double percent = key switch
        {
            Key.Up => _config.InspectorHeaderPercent - 5,
            Key.Down => _config.InspectorHeaderPercent + 5,
            Key.Home => Config.InspectorHeaderPercentMinimum,
            Key.End => Config.InspectorHeaderPercentMaximum,
            Key.Enter => Config.InspectorHeaderPercentDefault,
            _ => -1
        };
        if (percent < 0) return false;
        SetInspectorHeaderPercent(percent);
        SaveInspectorHeaderPercent();
        return true;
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
        if (!InspectorLayout.IsKeyboardFocusWithin && !DownloadsDock.IsFocusWithinDock) _inspectorFocusPosts = false;
        _keyDispatch = true;
    }

    private void OnInspectorKeyUp(object? sender, KeyEventArgs e) => _keyDispatch = true;

    private void OnInspectorKeyDone(object? sender, KeyEventArgs e) => _keyDispatch = false;

    /// <summary>Details opens: a keyboard opening puts the focus into the panel, into the post list as soon as it has posts.</summary>
    private void RequestInspectorPostFocus()
    {
        if (!_keyDispatch) return;
        // The toggle keeps the focus until the posts are there: Space must not press it again and close the panel.
        if (!InspectorPreviewExpanded || DetailsToggleButton.IsKeyboardFocusWithin) FocusInspectorPreviewTabs();
        if (InspectorPreviewTabs.SelectedIndex != 0 || !InspectorPreviewExpanded) return;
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

    // MR-04: the selected tab holds focus during a keyboard opening while the post list loads.
    private bool FocusInspectorPreviewTabs() =>
        InspectorPreviewHeader.IsEffectivelyVisible && InspectorPreviewTabs.SelectedItem is TabItem selected && selected.Focus();

    private void OnInspectorPreviewTabPointer(object? sender, PointerReleasedEventArgs e)
    {
        if (!InspectorPreviewExpanded && e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source
            && source.GetSelfAndVisualAncestors().OfType<TabItem>().Any(item => InspectorPreviewTabs.Items.Contains(item)))
            ToggleInspectorPreview();
    }

    private void OnInspectorPreviewTabKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not TabItem item || !InspectorPreviewTabs.Items.Contains(item)) return;
        if (e.Key is Key.Enter or Key.Space)
        {
            InspectorPreviewTabs.SelectedItem = item;
            if (!InspectorPreviewExpanded) ToggleInspectorPreview();
            e.Handled = true;
            return;
        }
        int count = InspectorPreviewTabs.ItemCount;
        int index = e.Key switch
        {
            Key.Left => (InspectorPreviewTabs.SelectedIndex + count - 1) % count,
            Key.Right => (InspectorPreviewTabs.SelectedIndex + 1) % count,
            Key.Home => 0,
            Key.End => count - 1,
            _ => -1
        };
        if (index < 0) return;
        e.Handled = true;
        InspectorPreviewTabs.SelectedIndex = index;
        ((TabItem)InspectorPreviewTabs.Items[index]!).Focus(NavigationMethod.Directional);
    }

    private void OnInspectorPreviewTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_workspaceInitialized || _updatingWorkspacePreferences
            || !ReferenceEquals(e.Source, InspectorPreviewTabs)) return;
        RefreshInspectorPreviewTab();
        // Keep the existing per-work-view Posts/Media preference for the next opening.
        string mode = _config.WorkspaceMode;
        bool media = InspectorPreviewTabs.SelectedIndex == 1;
        if (InspectorPreviewTabs.SelectedIndex is 0 or 1)
            OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.GetLayoutProfile(mode).InspectorShowsMedia = media),
                "inspector.preview-tab");
    }

    private void RefreshInspectorPreviewTab()
    {
        ++_inspectorMediaVisit;
        CancelInspectorPostVisit();
        RefreshWorkspaceInspector();
    }

    private void UpdateInspectorPreviewVisibility()
    {
        if (!_workspaceInitialized) return;
        if (CanShowInspectorPreviews()) _workspaceRefresh?.Request();
        else PauseInspectorPreviews();
    }

    private void OnInspectorMediaSettingsOpening(object? sender, EventArgs e)
    {
        OpenInspectorSplitSettings();
        InspectorPreviewPlacementLabel.Text = Texts.T("detail.previewPlacement");
        InspectorPreviewPlacementChoice.ItemsSource = new[]
        {
            Texts.T("detail.previewPlacementAuto"), Texts.T("detail.previewPlacementRight"), Texts.T("detail.previewPlacementBottom")
        };
        InspectorPreviewPlacementChoice.SelectedIndex = (int)_config.ThreadPreviewPlacement;
        InspectorPreviewStartupLabel.Text = Texts.T("detail.previewStartup");
        InspectorPreviewStartupChoice.ItemsSource = new[]
        {
            Texts.T("detail.previewStartupLast"), Texts.T("detail.previewStartupCollapsed"), Texts.T("detail.previewStartupExpanded")
        };
        InspectorPreviewStartupChoice.SelectedIndex = (int)_config.InspectorPreviewStartup;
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
            if (!_isClosing && InspectorMediaSettings.Flyout?.IsOpen == true && InspectorPreviewPlacementChoice.IsEffectivelyVisible)
                InspectorPreviewPlacementChoice.Focus(NavigationMethod.Tab);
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
        if (InspectorPreviewStartupChoice.SelectedIndex is < 0 or > 2 || InspectorPreviewPlacementChoice.SelectedIndex is < 0 or > 2
            || InspectorSplitModeChoice.SelectedIndex is < 0 or > 2 || InspectorSplitShare.Value is not decimal splitShare
            || splitShare != decimal.Truncate(splitShare) || InspectorExcerptLinesInput.Value is not decimal excerptLines
            || excerptLines != decimal.Truncate(excerptLines) || InspectorPostCount.Value is not decimal posts || InspectorTileCount.Value is not decimal count
            || InspectorMediaHeight.Value is not decimal mediaHeight || InspectorMediaStrip.Value is not decimal mediaStrip
            || mediaHeight != decimal.Truncate(mediaHeight) || mediaStrip != decimal.Truncate(mediaStrip)
            || InspectorQuoteLines.Value is not decimal quoteLines || InspectorReplyRefs.Value is not decimal replyRefs
            || quoteLines != decimal.Truncate(quoteLines) || replyRefs != decimal.Truncate(replyRefs)
            || InspectorTileSize.Value is not decimal size || posts != decimal.Truncate(posts) || count != decimal.Truncate(count)
            || size != decimal.Truncate(size) || !InspectorMediaApply.IsEnabled) return;
        InspectorSplitMode splitMode = (InspectorSplitMode)InspectorSplitModeChoice.SelectedIndex;
        ThreadPreviewPlacement oldPlacement = _config.ThreadPreviewPlacement;
        ThreadPreviewPlacement placement = (ThreadPreviewPlacement)InspectorPreviewPlacementChoice.SelectedIndex;
        InspectorPreviewStartup oldStartup = _config.InspectorPreviewStartup;
        InspectorPreviewStartup startup = (InspectorPreviewStartup)InspectorPreviewStartupChoice.SelectedIndex;
        bool wasOpen = DownloadsDetailsVisible;
        string profile = _config.WorkspaceMode;
        InspectorMediaApply.IsEnabled = false;
        try
        {
            await _session.SaveViewPreferencesAsync(config =>
            {
                config.GetLayoutProfile(profile).InspectorSplitModeOverride = splitMode;
                config.ThreadPreviewPlacement = placement;
                config.InspectorPreviewStartup = startup;
                config.InspectorSplitPostsPercent = (int)splitShare;
                config.InspectorExcerptLines = (int)excerptLines;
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
            if (oldStartup != startup) _inspectorPreviewSession.Clear();
            if (oldPlacement != placement)
            {
                if (UseNarrowInspectorVisibility) _workspaceNarrowInspectorVisible = wasOpen;
                else _workspaceInspectorVisible = wasOpen;
                UpdateWorkspaceLayout();
            }
            ConfigureInspectorSplitMedia();
            RefreshWorkspaceInspector();
            if (!InspectorMediaSettings.IsEffectivelyVisible || !InspectorMediaSettings.Focus(NavigationMethod.Tab))
                FocusInspectorPreviewTabs();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-settings")) { }
        finally { InspectorMediaApply.IsEnabled = true; }
    }

    private bool CanShowInspectorPreviews() => _workspaceInitialized && !_isClosing && !_galleryCoversWorkspace && !_largeReaderOpen
        && !IsDownloadsWatcherTab && IsVisible && WindowState != WindowState.Minimized && _selectedPage == WorkspacePage.Downloads
        && _inspectorPreviewVisible && (_downloadsDockActive ? DownloadsDockBodyOpen : WorkspaceInspector.IsEffectivelyVisible);

    private void RefreshInspectorPreviews(object? selection, bool single)
    {
        ThreadRow? row = single ? selection as ThreadRow : null;
        if (_inspectorSelectionWatch != row?.WatchId || _inspectorSelectionThread != row?.Snapshot.Id)
        {
            if (_parkedInspectorPosts is { } parked
                && (parked.Stamp.Watch != row?.WatchId || parked.Stamp.Thread != row?.Snapshot.Id))
                _parkedInspectorPosts = null;
            _inspectorMediaJump = null;
            _inspectorPinnedPostId = null;
            ClearInspectorPreviews();
            _inspectorSelectionWatch = row?.WatchId;
            _inspectorSelectionThread = row?.Snapshot.Id;
        }

        bool showPreview = selection != null && CanShowInspectorPreviews();
        int tab = InspectorPreviewTabs.SelectedIndex;
        bool expanded = showPreview && InspectorPreviewExpanded;
        InspectorPreviewHeader.IsVisible = showPreview;
        InspectorPreviewContent.IsVisible = expanded;
        InspectorMediaBody.IsVisible = expanded && tab == 1;
        InspectorPostBody.IsVisible = expanded && tab == 0;
        _inspectorPostsWanted = InspectorPostBody.IsVisible;
        InspectorMediaSettings.IsVisible = showPreview;
        InspectorPreviewSlot.IsVisible = expanded;
        RefreshInspectorPreviewCollapse();
        ApplyInspectorSplit();
        SizeInspectorSummary();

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
        if (!expanded)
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

        InspectorMediaShowAll.IsEnabled = _restoreCompleted && !RowCommandBusy;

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
    private CompiledPostFilters InspectorPostFilters => _archivePage?.PostFilter.Filters ?? CompiledPostFilters.Empty;

    private bool AllowsInspectorThread(ResourceId thread) => InspectorBooruTreatment(thread) != BooruPreviewTreatment.Hide;
    private bool AllowsInspectorPixels(ResourceId thread) => InspectorBooruTreatment(thread) == BooruPreviewTreatment.Show;

    private void RefreshInspectorMedia(InspectorThreadStamp stamp, CompiledPostFilters filters)
    {
        InspectorMediaGrid.SetTileSize(_config.InspectorTileSize);
        if (_inspectorMediaStamp == stamp && !_inspectorMediaNeedsRead && _inspectorMediaOnly == InspectorMediaOnly)
        {
            if (_inspectorMediaRead == null) ApplyInspectorMediaEntries();
            return;
        }
        if (_inspectorMediaStamp?.Content != stamp.Content || _inspectorMediaOnly != InspectorMediaOnly) ClearInspectorMedia();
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
        bool loading = key == "detail.previewLoading";
        InspectorMediaSkeleton.IsVisible = loading;
        InspectorMediaSkeleton.ItemsSource = loading ? Enumerable.Repeat(_config.InspectorTileSize, ComputeInspectorMediaSkeletonCount()).ToArray() : null;
        InspectorMediaNotice.IsVisible = key != null;
        InspectorMediaNotice.Text = key == null ? string.Empty : Texts.T(key);
    }

    internal int ComputeInspectorMediaSkeletonCount() =>
        ComputeInspectorMediaSkeletonCount(_config.InspectorTileSize, _config.InspectorTileCount,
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
            && !InspectorHidesMedia && AllowsInspectorPixels(stamp.Thread) && InspectorMediaBody.IsVisible && ReferenceEquals(entries, _inspectorMediaEntries) && CanActivateInspectorThread(stamp);
        if (!Current()) return;
        try { await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-gallery")) { }
    }

    private bool CanActivateInspectorThread(InspectorThreadStamp stamp) => CanShowInspectorPreviews() && _restoreCompleted
        && !WorkspaceCommandBusy && !RowCommandBusy && !_selectionCommandRunning
        && DownloadsTabs.SelectedIndex == 0 && SelectedThreads().Length == 1 && LeadThread is { } lead
        && lead.WatchId == stamp.Watch && lead.Snapshot.Id == stamp.Thread;
}
