using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Archive;
using MeowChan.Favorites;
using MeowChan.Tags;

namespace MeowChan;

// The media page: an archive-wide grid fed by the derived media index. Opening a tile resolves its
// neighborhood back into ordinary gallery entries; "show in thread" uses the archive reader.
public partial class MainWindow
{
    private MediaPage? _mediaPage;
    private bool _mediaCommandsRegistered;
    private bool _mediaSidebarInfoCommandsRegistered;
    private bool _archiveMediaSidebarInfoCommandsRegistered;
    private volatile bool _mediaWorkspaceSelected;
    private int _mediaRefreshPending;
    private int _boundaryRefreshState;
    private int _boundaryRefreshRuns;
    private volatile MediaPersonSnapshot? _mediaPeopleSeen;
    private volatile object? _mediaQueueSeen;
    private MediaLibraryUserData? _mediaUserDataCache;
    internal bool HasMediaPageForTests => _mediaPage != null;
    internal MediaPage? MediaPageForTests
    {
        get
        {
            if (!_isClosing && _mediaPage == null && Dispatcher.UIThread.CheckAccess())
                EnsureMediaPage();
            return _mediaPage;
        }
    }
    internal int LocalMediaBoundaryRefreshRunsForTests => Volatile.Read(ref _boundaryRefreshRuns);

    private void RegisterMediaSidebarInfoCommands()
    {
        if (_shortcutRouter == null) return;
        RegisterArchiveMediaSidebarInfoCommands();
        RegisterMediaPageSidebarInfoCommands();
    }

    private void RegisterArchiveMediaSidebarInfoCommands()
    {
        if (_shortcutRouter == null || _archivePage is not { } archive || _archiveMediaSidebarInfoCommandsRegistered) return;
        if (archive.FindControl<Control>("ArchiveReaderPane") is not { } readerPane) return;
        _archiveMediaSidebarInfoCommandsRegistered = true;
        const string id = "media.sidebar.info";
        void Report(string? hint)
        {
            if (!string.IsNullOrWhiteSpace(hint))
                ShowNotification(CommandCatalog.Label(id), hint, NotificationType.Information, operation: id);
        }
        _shortcutRouter.RegisterOwned(new CommandRegistration(id, readerPane,
            () => GalleryAllowsReader && !HasBlockingPageDecision() && (_largeReaderOpen || _selectedPage == WorkspacePage.Archive),
            () => archive.CanToggleMediaSidebar,
            () => Report(archive.ToggleSidebarFacts()), Priority: 100));
    }

    private void RegisterMediaPageSidebarInfoCommands()
    {
        if (_shortcutRouter == null || _mediaPage is not { } media || _mediaSidebarInfoCommandsRegistered) return;
        _mediaSidebarInfoCommandsRegistered = true;
        _shortcutRouter.RegisterOwned(new CommandRegistration("media.post.toggle", media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null && media.CanTogglePanelPost,
            () => media.CanTogglePanelPost, media.TogglePanelPost, Priority: 100));
        const string id = "media.sidebar.info";
        void Report(string? hint)
        {
            if (!string.IsNullOrWhiteSpace(hint))
                ShowNotification(CommandCatalog.Label(id), hint, NotificationType.Information, operation: id);
        }
        _shortcutRouter.RegisterOwned(new CommandRegistration(id, media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
            () => media.CanTogglePanel, () => Report(media.ToggleSidebarFacts()), Priority: 100));
    }

    private int ConfiguredMediaTagListWidth() => MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode).TagListWidth;
    private int ConfiguredMediaTagListHeight() => MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode).TagListHeight;

    private int ConfiguredMediaPanelWidth() => MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode).PanelWidth;
    private int ConfiguredMediaTileGap() => MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode).TileGap;

    // M1/UIX-13: the settings page saved another tag list width, panel width or tile gap; the page shows it now (nothing is saved again). A save that left
    // a value alone changes nothing: the page keeps what the person chose directly. The panel's video options and fit follow the settings too.
    private void ApplyMediaLayoutAfterSettings(int widthBefore, int heightBefore, int gapBefore)
    {
        int width = ConfiguredMediaTagListWidth();
        int height = ConfiguredMediaTagListHeight();
        if (width != widthBefore || height != heightBefore)
            _mediaPage?.ApplySavedTagListSize(width != widthBefore ? width : null, height != heightBefore ? height : null);
        // A save that left the panel width alone still lays the page out again: the page width below which the panel hides may have changed.
        MediaPageLayout layout = CurrentMediaLayout();
        if (_mediaPage is { } page)
        {
            var choices = MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode).PanelClosedWide;
            if (layout.PanelClosedWide != choices) page.ApplyLayout(layout with { PanelClosedWide = choices }, save: false);
        }
        _mediaPage?.ApplySavedPanelWidth(layout.PanelWidth, layout.ManualPanelWidth);
        int gap = ConfiguredMediaTileGap();
        if (gap != gapBefore) _mediaPage?.ApplySavedTileGap(gap);
        ConfigureMediaPanel();
        _mediaPage?.RefreshSelectionBarForSettings();
    }

    // The media panel plays inline always (it is the panel's own control): the gallery's volume, start-muted choice and seek step, the reader's player
    // and file limits, and the gallery's fit limit for its picture.
    private void ConfigureMediaPanel()
    {
        // f-H3: the hover limits of the media and Booru tile previews and of both inspector grids follow
        // the profile's feedback limits; this runs on startup and after every settings save.
        Config.FeedbackLimitOptions feedback = _session.Config.GetFeedbackLimitOptions().Clamped();
        int arrowDebounceMs = _session.Config.ClampedGridArrowDebounceMilliseconds;
        _mediaPage?.ConfigureTileHoverPreview(_session.Config.TileHoverPreview, feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        _mediaPage?.ConfigureArrowDebounce(arrowDebounceMs);
        if (_mediaPage is { } media) media.ReadAutomaticPanelWidthPercent = () => _session.Config.MediaPanelAutoWidthPercent;
        _mediaPage?.ConfigurePanelDrag(_session.Config.MediaPanelDrag);
        _booruPage?.View.ConfigureTileHoverPreview(_session.Config.TileHoverPreview, feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        _booruPage?.View.ConfigureGridArrowDebounce(arrowDebounceMs);
        _booruPage?.View.RefreshVideoPlaybackSettings();
        InspectorMediaGrid.ConfigureLargePreview(feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        InspectorMediaGrid.ConfigureArrowDebounce(arrowDebounceMs);
        _mediaPage?.ConfigurePanelInfo(ReaderMediaPreferences.From(_session.Config));
        _booruPage?.View.ConfigureMediaSidebarDetails(Config.GetBooruDetailOptions(_session.Config));
        _booruPage?.View.RefreshMediaSidebarPreferences();
        _taggingPage?.ConfigurePanelInfo(ReaderMediaPreferences.From(_session.Config));
        _taggingPage?.RefreshPanelStageWidth();
        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_session.Config);
        _mediaPage?.ConfigurePanel(ReaderInlineVideoOptions.From(_session.Config) with { Enabled = true }, fit);
        _taggingPage?.ConfigurePanelFit(fit);
        ConfigureGalleryScrubPreview(); // the panel's timeline hover preview uses the profile's scrub cache (the gallery's)
        ConfigureTaggingPanelVideo();
        ConfigureInspectorSplitMedia();
    }

    // First-visit setup for the newly created media page alone (leaves already-configured sibling pages untouched).
    private void RefreshTagDockLayouts()
    {
        _mediaPage?.RefreshTagDockLayout();
        _taggingPage?.PanelForTests?.RefreshTagDockLayout();
    }

    private void ConfigureMediaPagePanel(MediaPage page)
    {
        Config.FeedbackLimitOptions feedback = _session.Config.GetFeedbackLimitOptions().Clamped();
        page.ConfigureTileHoverPreview(_session.Config.TileHoverPreview, feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        page.ConfigureArrowDebounce(_session.Config.ClampedGridArrowDebounceMilliseconds);
        page.ConfigurePanelDrag(_session.Config.MediaPanelDrag);
        page.ConfigurePanelInfo(ReaderMediaPreferences.From(_session.Config));
        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_session.Config);
        page.ConfigurePanel(ReaderInlineVideoOptions.From(_session.Config) with { Enabled = true }, fit);
        if (_galleryScrubHost != null) page.ConfigureScrubPreviewCache(_galleryScrubHost.Cache);
        else ConfigureGalleryScrubPreview();
    }

    private void InitializeMediaHostAutomation()
    {
        AutomationProperties.SetAutomationId(GalleryHost, "GalleryHost");
        AutomationProperties.SetAutomationId(MediaNavigationButton, "MediaNavigationButton");
    }

    private void EnsureMediaPage()
    {
        if (_isClosing) return;
        if (_mediaPage != null)
        {
            if (!ReferenceEquals(MediaPageHost.Content, _mediaPage)) MediaPageHost.Content = _mediaPage;
            return;
        }
        using var phase = PerformanceDiagnostics.Measure("media.host.ensure");
        var prepare = PerformanceDiagnostics.Measure("media.host.ensure.prepare");
        InitializeMediaHostAutomation();
        prepare.Dispose();
        _mediaPage = new MediaPage(_session.OpenArchiveReaderAsync, profileDirectory: _session.ProfileDirectory, deferSetup: true)
        {
            ArchiveIndex = _archiveIndex,
            SidebarVideoSettings = CreateQuickSettingsHost(),
            PanelMetadataDelaySource = () => _config.MediaUnavailableDelayMs,
            OpenGallery = (window, start) => OpenMediaLibraryGalleryAsync(window, start),
            OpenGalleryForMenuAsync = OpenMediaLibraryGalleryFromMenuAsync,
            OpenSelectionGallery = (entries, start) => OpenMediaLibraryGalleryAsync(entries, start, useThreadCount: false),
            ResolveComparisonAsync = ResolveMediaComparisonAsync,
            ReadComparisonContentGeneration = GalleryContentGeneration,
            ShowInThread = ShowMediaLibraryEntryInThreadAsync,
            ReadPostOptions = CurrentMediaPostReadingOptions,
            ReadPanelPost = (capture, origin) => OpenActions.Start(() => OpenMediaPanelPostAsync(capture, origin), "media.post.read"),
            BoardMediaMenu = BuildBoardMediaMenu,
            PanelSourceLocation = _session.SourceLocation,
            FindSimilarPhotosRequested = OpenSimilarPhotos,
            EditThreadRules = entry => EditFrozenRules(entry.Thread),
            EditTags = EditMediaLibraryTagsAsync,
            EditTagsForMenuAsync = (entry, current) => EditMediaLibraryTagsForMenuAsync(entry, current),
            TagPopoverAsync = OpenMediaLibraryTagPopoverAsync,
            PopoverLabelEditor = CreateMediaPopoverLabelEditor,
            TagPopoverOptions = TagPopoverDefaults,
            BuildPanelTagMenu = BuildSidebarTagMenu,
            DecisionForEntries = DecisionForMediaEntries,
            ExecuteMediaMenuActionAsync = ExecuteMediaLibraryMenuActionAsync,
            ExecuteMediaMenuActionWithResultAsync = ExecuteMediaLibraryMenuActionWithResultAsync,
            DragOriginalAsync = StartMediaOriginalDragAsync,
            PendingFavorite = PendingMediaFavorite,
            ReadUserData = ReadMediaLibraryUserData,
            ReadUserDataSources = ReadMediaLibraryUserDataSources,
            TryGetCachedUserData = () => Volatile.Read(ref _mediaUserDataCache),
            CacheUserData = CacheMediaLibraryUserData,
            PersonFilterEnabled = true,
            ReadBooruCatalog = _session.ReadBooruCatalog,
            ReadManagedSource = token => _session.ListManagedImagesAsync(trashed: false, token),
            OpenManagedMatches = ids => OpenManagedImagesAsync(matching: ids),
            ReadContentProfile = _session.ReadLocalMediaContentProfile,
            ReadPublishedContentProfile = () => _session.LocalMediaContent.Snapshot,
            OccurrenceProfileDirectory = _session.ProfileDirectory,
            CacheLimitBytes = () => (long)_session.Config.MediaIndexCacheLimitMiB * 1024 * 1024,
            CacheCountLimits = () => (_session.Config.MediaIndexMaxEntries, _session.Config.MediaIndexMaxThreads),
            AudioCacheLimits = () => new((long)_session.Config.AudioProbeCacheLimitMiB * 1024 * 1024, _session.Config.AudioProbeCacheEntries),
            ShouldDeferAudioProbe = () => _config.BackgroundProfileEnabled && ShellHiddenNow,
            ExportAllConfirmSource = () => (_session.Config.ExportConfirmFiles, (long)_session.Config.ExportConfirmGiB * 1024 * 1024 * 1024),
            ContactSheetMaxTilesSource = () => _session.Config.ContactSheetMaxTiles,
            ReadImportCatalog = _session.ReadManualImportCatalog,
            ReadFolderSources = _session.ReadFolderSources,
            HashFolderFilesAsync = HashFolderFilesForActionAsync,
            FolderVersions = new(entry => FolderSources.FolderSourceIdentity.TryParseId(entry.FolderItemId, out Guid item) ? _session.FindFolderFileSuccession(item) : null,
                (item, token) => _session.CopyFolderFileTagsAsync(item, token), (copy, token) => _session.UndoFolderFileTagCopyAsync(copy, token)),
            TagServices = _session.SelectionTagServices(_session.AllowsLocalMediaSubjects),
            ExportOriginals = ExportMediaLibraryOriginalsAsync,
            AddToTagQueue = AddMediaToTagQueueAsync,
            AddToTagQueueInGroup = AddMediaToTagQueueInGroupAsync,
            RemoveFromTagQueue = keys => TagQueueActions.RemoveAsync(_session, keys),
            TagQueueConfirmAboveSource = () => _session.Config.TagQueueConfirmAbove,
            OrientationProbeParallelismSource = () => _session.Config.FolderSourceHashParallelism,
            MeasureBackgroundReads = _session.MeasureBackgroundMediaReads,
            HasFooterNavigation = true,
            // The queue feeds the tiles, the status line and the queue term.
            ReadTagQueue = _session.GetTagQueue,
            ProjectTagQueue = _session.VisibleTagQueue,
            LoadTagQueue = () => _session.LoadTagQueueAsync(),
            OpenTagQueueWalk = () => OpenTagQueueGalleryAsync(),
            OpenTaggingPage = ShowTaggingPage,
            // MP4: the top-N of the Booru mode's tag groups (Settings, Storage and limits).
            TagListTopSource = () => _session.Config.MediaTagListTop,
            GoToDownloadsRequested = GoToDownloads,
            // QW-A #1: the empty page's ways to bring a collection in, and the header More's way to the folder group of the settings.
            ImportFilesRequested = () => OpenManualImportDialog(Array.Empty<string>()),
            LinkFolderRequested = ShowLinkFolderFlow,
            OpenMediaFoldersRequested = () => ShowSettingsAt(SettingsFieldId.MediaFolders),
            OpenMediaViewSettingsRequested = () => ShowSettingsAt("MediaTileGap"),
            // AP2 search carry-over: Media file name search -> the archive field's File name scope.
            SearchInArchiveRequested = query =>
            {
                if (NavigateWorkspace(WorkspacePage.Archive))
                    _archivePage?.ReceiveCarriedSearch(MeowChan.Desktop.Controls.SearchScope.FileName, query, Texts.T("nav.media"));
            },
            PanelMinimumPageWidthSource = () => _session.Config.MediaPanelMinimumPageWidth,
            PanelThumbnailWaitMsSource = () => _session.Config.MediaPanelThumbnailWaitMs
        };
        var configure = PerformanceDiagnostics.Measure("media.host.ensure.configure");
        _mediaPage.AttachCollections(_session.MediaCollections);
        _mediaPage.AttachAlbums(_session.MediaAlbums, (entries, start, current, token) =>
            OpenMediaLibraryGalleryAsync(entries, start, current, useThreadCount: false, fromAlbum: true, cancellationToken: token),
            () => ShowNotification(Texts.T("media.albums.title"), Texts.T("media.albums.galleryUnavailable"), NotificationType.Warning, operation: "media.albums.gallery"));
        _mediaPage.AttachManagedImages(() => OpenManagedImagesAsync(), CopyExistingManagedImageAsync);
        _mediaPage.AttachMediaTrash(() => OpenLegacyTrashAsync(), TrashExistingMediaAsync,
            _session.CanPurgeLegacyTrash ? DeleteExistingMediaAsync : null);
        _mediaPage.SetBooruPreviewPolicy(_session.CreateLocalBooruPreviewPolicy());
        _mediaPage.PlaybackGate = _playbackGate;
        // The order the user chose last visit; the random order is not kept, the last other choice stays (MediaSortPreference.Remember).
        // Every later choice is saved as a direct preference.
        (MediaLibrarySort savedSort, MediaLibrarySortDirection savedDirection) = MediaSortPreference.Restore(_session.Config.MediaSort, _session.Config.MediaSortDirection);
        _mediaPage.RestoreSort(savedSort, savedDirection);
        _mediaPage.SaveSortAsync = (sort, direction) => sort == MediaLibrarySort.Random
            ? Task.CompletedTask // nothing to save: the settings keep the last non-random choice
            : _session.SaveViewPreferencesAsync(config => MediaSortPreference.Remember(config, sort, direction));
        // MP4: the Booru mode and the order of its tag list are view preferences of the profile.
        _mediaPage.RestoreBooruMode(_session.Config.MediaBooruMode,
            Enum.TryParse(_session.Config.MediaTagListSort, out MediaTagListSort tagListSort) ? tagListSort : MediaTagListSort.Count);
        _mediaPage.SaveBooruModeAsync = (on, sort) => _session.SaveViewPreferencesAsync(config => { config.MediaBooruMode = on; config.MediaTagListSort = sort.ToString(); });
        // MP5: the rest of the page's layout (side, width, chips, status line, subtitle, tile caption and size) is the profile's view preference too;
        // the tag list switch stays in its own key (MediaBooruMode), so both ways of switching it write the same state.
        _mediaPage.RestoreLayout(MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode));
        _mediaPage.RestorePanelDock(_session.Config.MediaPanelPlacement, _session.Config.MediaPanelDockHeight,
            _session.Config.MediaPanelDockHeightManual);
        _mediaPage.RestoreLayoutLock(_session.Config.MediaLayoutLocked);
        _mediaPage.ReadTagDockPreferences = () => _session.Config.TagDock;
        _mediaPage.RestorePanelSections(_session.Config.MediaSections);
        ConfigureMediaPagePanel(_mediaPage);
        _mediaPage.SavePanelSetting = update => OpenActions.Start(async () =>
        {
            bool previous = _config.SidebarFactsVisible;
            string previousControls = _config.MediaControls;
            bool previousAutoHide = _config.MediaSidebarAutoHide;
            MediaTagDockPreferences previousDock = _config.TagDock;
            await SaveQuickSettingsAsync(update);
            if (previousDock != _config.TagDock) RefreshTagDockLayouts();
            if (previous != _config.SidebarFactsVisible)
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.MediaSidebarInfo]);
            if (previousControls != _config.MediaControls)
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.MediaControls]);
            if (previousAutoHide != _config.MediaSidebarAutoHide)
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.MediaSidebarAutoHide]);
        }, "media.sidebar.info");
        _mediaPage.AttachSavedFilters(_session);
        _mediaPage.SaveLayoutAsync = layout => _session.SaveViewPreferencesAsync(config => { config.MediaBooruMode = layout.TagList; config.MediaLayout = layout.Format(); });
        _mediaPage.SavePanelDockAsync = (placement, dockHeight, manual) => _session.SaveViewPreferencesAsync(config =>
        {
            config.MediaPanelPlacement = placement;
            config.MediaPanelDockHeight = dockHeight;
            config.MediaPanelDockHeightManual = manual;
        });
        _mediaPage.SaveLayoutLockAsync = locked => _session.SaveViewPreferencesAsync(config => config.MediaLayoutLocked = locked);
        _session.StateChanged += OnMediaSessionChanged;
        Closed += (_, _) =>
        {
            _session.StateChanged -= OnMediaSessionChanged;
            Volatile.Write(ref _mediaUserDataCache, null);
        };
        _mediaPage.InitializeSharedMediaMenus();
        _mediaPage.FocusModeChanged += on => { _mediaFocusActive = on; UpdateMediaFocusChrome(); };
        // Work views (WV5): the page applies the window's view now and again whenever the window applies another one.
        _mediaPage.ApplyWorkView(ConfiguredWorkView, viewChanged: true);
        _mediaPage.ArchiveTagFilterTagsPerListPreference = _config.ArchiveTagFilterTagsPerList;
        _mediaPage.IsAvailable = WorkspaceEditorsAvailable;
        _workViews.Changed += (_, view) => _mediaPage?.ApplyWorkView(view, viewChanged: true);
        // Leaving Media hides its host without ending the page lifetime. Retire windows
        // describing this projection before another workspace can change its sources.
        MediaPageHost.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Visual.IsVisibleProperty) return;
            using var visibility = PerformanceDiagnostics.Measure("media.host.visibility");
            if (e.NewValue is false)
            {
                _mediaPage?.CloseSizeOverview();
                _mediaPage?.ReleaseHiddenState(deferAudioProbe: false, discardFilterOptions: false);
            }
            else if (e.NewValue is true && !ShellHiddenNow)
            {
                _mediaPage?.ResumeVisiblePanel();
            }
        };
        ForwardStartupCapabilitiesTo(_mediaPage);
        AttachBooruOverflow(_mediaPage);
        configure.Dispose();
        _mediaPage.CompleteInitialSetup(MediaPageHost);
        using var commands = PerformanceDiagnostics.Measure("media.host.ensure.commands");
        RegisterMediaPageCommands();
        RegisterMediaPageSidebarInfoCommands();
    }

    private void RememberMediaProjection()
    {
        _mediaPeopleSeen = _session.GetPublishedMediaPersonSnapshot();
        _mediaQueueSeen = _session.PublishedTagQueueState;
    }

    private void OnMediaSessionChanged()
    {
        if (!_mediaWorkspaceSelected
            || (ReferenceEquals(_mediaPeopleSeen, _session.GetPublishedMediaPersonSnapshot())
                && ReferenceEquals(_mediaQueueSeen, _session.PublishedTagQueueState))
            || Interlocked.Exchange(ref _mediaRefreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _mediaRefreshPending, 0);
            if (_isClosing || ShellHiddenNow || !_mediaWorkspaceSelected || _mediaPage is not { } page) return;
            RememberMediaProjection();
            page.RefreshPeopleIfChanged(_mediaPeopleSeen);
            page.RefreshTagQueue();
        });
    }

    private void OnLocalMediaContentChanged() => PostLocalMediaBoundaryRefresh(localRatingsChanged: false);

    private void OnLocalMediaRatingChanged()
    {
        PostLocalMediaBoundaryRefresh(localRatingsChanged: true);
        OnLocalBooruPreviewPresentationChanged();
    }

    private void PostLocalMediaBoundaryRefresh(bool localRatingsChanged)
    {
        Interlocked.Increment(ref _galleryContentGeneration);
        int flag = localRatingsChanged ? 3 : 1;
        if ((Interlocked.Or(ref _boundaryRefreshState, flag) & 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            int pending = Interlocked.Exchange(ref _boundaryRefreshState, 0);
            if (_isClosing) return;
            Interlocked.Increment(ref _boundaryRefreshRuns);
            bool ratingsChanged = (pending & 2) != 0;
            // An open tag popover or dialog belongs to the old boundary; it must not stay over a now-blocked medium.
            CloseMediaTagSurfaces();
            BooruDetailsWindow?.RefreshContentBoundary();
            RefreshSimilarPhotosContentBoundary();
            RefreshInspectorContentBoundary();
            _mediaPage?.RefreshContentBoundary(ratingsChanged);
            RefreshMediaPostRules();
            _mediaPage?.RefreshTagQueue(contentChanged: true);
            _archivePage?.RevokeReaderHoverContent();
            _archivePage?.RefreshFavoriteContentBoundary();
            CancelMediaTrashOperation();
            _legacyTrashDialog?.RefreshContentBoundary();
            _refreshRatingsManagerBoundary?.Invoke();
            OpenActions.Start(RefreshLocalGalleryContentBoundaryAsync, "gallery.refresh-content");
        }, DispatcherPriority.Send);
    }

    private IReadOnlyList<FavoriteEntry> ReadVisibleLocalFavorites()
    {
        IReadOnlyList<FavoriteEntry> favorites = _session.GetFavorites();
        if (!favorites.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread)))
            return favorites;
        MediaContentBoundary boundary = _session.ReadLocalMediaBoundary();
        return favorites.Where(entry => boundary.Allows(entry.Key.Thread)).ToArray();
    }

    /// <summary>
    /// MP2: "Add to tagging queue" of the media page. The sentence goes to the page's status line as before; when something was really
    /// added a toast offers to go through the queue right away (the walk in the gallery's tagging mode).
    /// </summary>
    private Task<string> AddMediaToTagQueueAsync(IReadOnlyList<MediaLibraryEntry> entries) => AddMediaToTagQueueAsync(entries, groupId: null);

    private async Task<string> AddMediaToTagQueueInGroupAsync(IReadOnlyList<MediaLibraryEntry> entries, string groupId) =>
        await AddMediaToTagQueueAsync(entries, groupId);

    private async Task<string> AddMediaToTagQueueAsync(IReadOnlyList<MediaLibraryEntry> entries, string? groupId)
    {
        Func<bool> current = CaptureMediaPageMenuGuard();
        (string message, int added) = await TagQueueActions.AddCountedAsync(_session, entries, groupId);
        if (added > 0 && current())
            ShowActionNotification(Texts.T("queue.title"), message, NotificationType.Success,
                new[] { new FeedbackToastAction(Texts.T("media.queue.walkNow"),
                    () => OpenTagQueueGalleryAsync(new TaggingWalkScope(groupId, Ungrouped: false), current)) },
                operation: "media.queue.add");
        return message;
    }

    // Passive in-memory views only; an unavailable store stays null so a filter needing it is refused.
    private MediaLibraryUserDataSources ReadMediaLibraryUserDataSources()
    {
        PrivateTagLoadSnapshot tags = _session.GetPublishedPrivateTagSnapshot();
        IReadOnlyList<Favorites.FavoriteEntry>? favorites;
        try { favorites = _session.GetFavorites(); }
        catch (InvalidDataException) { favorites = null; }
        IReadOnlyList<Ratings.MediaRatingEntry>? ratings;
        try { ratings = _session.GetMediaRatings(); }
        catch (InvalidDataException) { ratings = null; }
        IReadOnlyList<Ratings.MediaLabelEntry>? labels;
        try { labels = _session.GetMediaLabels(); }
        catch (InvalidDataException) { labels = null; }
        return new MediaLibraryUserDataSources(tags.State == PrivateTagLoadState.Ready ? tags.Snapshot : null, favorites, ratings, labels,
            _session.GetPublishedMediaPersonSnapshot());
    }

    private void CacheMediaLibraryUserData(MediaLibraryUserData data) => Volatile.Write(ref _mediaUserDataCache, data);

    // Kept for sibling callers (TaggingPage) and benchmark seams: compares immutable sources before rebuilding lookups.
    private MediaLibraryUserData ReadMediaLibraryUserData()
    {
        MediaLibraryUserDataSources sources = ReadMediaLibraryUserDataSources();
        MediaLibraryUserData? cached = Volatile.Read(ref _mediaUserDataCache);
        if (sources.SameAs(cached)) return cached!;
        MediaLibraryUserData built = MediaLibraryUserData.Create(sources, cached);
        Volatile.Write(ref _mediaUserDataCache, built);
        return built;
    }

    private long _mediaGalleryResolutionRequest;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Borrowed reference: OpenMediaLibraryGalleryAsync owns and disposes the source with a using declaration; this field only lets a newer request cancel it.")]
    private CancellationTokenSource? _mediaGalleryResolution;
    private Action? _detachMediaGalleryPresentation;
    internal Func<CancellationToken, Task<ArchiveReader>>? OpenMediaGalleryArchiveForTests { get; set; }

    private bool CancelPendingMediaGalleryResolution()
    {
        ++_mediaGalleryResolutionRequest;
        CancellationTokenSource? previous = _mediaGalleryResolution;
        _mediaGalleryResolution = null;
        _detachMediaGalleryPresentation?.Invoke();
        _detachMediaGalleryPresentation = null;
        previous?.Cancel();
        return previous != null;
    }

    private async Task OpenMediaLibraryGalleryAsync(IReadOnlyList<MediaLibraryEntry> window, int start, Func<bool>? current = null,
        bool useThreadCount = true, bool fromAlbum = false, CancellationToken cancellationToken = default,
        bool continuesBooruHandoff = false, bool fromMenu = false)
    {
        // Direct tile/selection opens have no menu guard of their own. Keep the host's
        // navigation revision and any caller's stricter frozen-menu guard throughout admission.
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        if (_mediaPage is not { } page || ShellHiddenNow || !hostCurrent() || current?.Invoke() == false
            || cancellationToken.IsCancellationRequested || start < 0 || start >= window.Count) return;
        Func<bool> scopeCurrent = page.CaptureGalleryScope(fromAlbum);
        if (!scopeCurrent()) return;
        MediaLibraryEntry chosen = window[start];
        long contentGeneration = GalleryContentGeneration();
        bool checkContentGeneration = BooruMediaIdentity.IsBooruThread(chosen.Thread);
        Control? menuOrigin = fromMenu ? FocusManager?.GetFocusedElement() as Control : null;
        IReadOnlyList<MediaLibraryEntry> shown = page.ShownEntries;
        IReadOnlyList<MediaLibraryTile> tiles = page.Tiles;
        MediaLibrarySort sort = page.Sort;
        MediaLibraryFilter? filter = fromAlbum ? null : page.CurrentFilter();
        CancelPendingMediaGalleryResolution();
        long request = _mediaGalleryResolutionRequest;
        using var resolution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _mediaGalleryResolution = resolution;
        bool presentationCurrent = true;
        void OnPresentationChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            // Present() replaces the rows even for an unchanged local rebuild/user-data refresh.
            // Freeze the logical entries, not the containers; a real change stays stale on return.
            if (e.Property != ItemsControl.ItemsSourceProperty || !presentationCurrent) return;
            presentationCurrent = page.Sort == sort && page.FilterError == null
                && filter == page.CurrentFilter() && shown.SequenceEqual(page.ShownEntries);
            if (!presentationCurrent) resolution.Cancel();
        }
        bool Current() => request == _mediaGalleryResolutionRequest && !resolution.IsCancellationRequested && !ShellHiddenNow
            && hostCurrent() && scopeCurrent() && presentationCurrent && current?.Invoke() != false
            && (!checkContentGeneration || contentGeneration == GalleryContentGeneration());
        void DetachPresentation() { if (!fromAlbum) page.Grid.PropertyChanged -= OnPresentationChanged; }
        if (!fromAlbum)
        {
            page.Grid.PropertyChanged += OnPresentationChanged;
            _detachMediaGalleryPresentation = DetachPresentation;
        }
        try
        {
            if (fromMenu)
            {
                // A menu admits the exact occurrence with a full original check. Reserve the request before
                // hashing a loose folder file or reading its archive so a later direct open can cancel it.
                await HashFolderItemForActionAsync(chosen, resolution.Token);
                if (!Current()) return;
                GalleryEntry? admitted = await Task.Run(() => _session.AllowsLocalMediaThread(chosen.Thread)
                    ? MediaMenuIdentity.ResolveAsync(chosen, _session.OpenArchiveReaderAsync, _session.OpenMediaManifestAsync,
                        () => !resolution.IsCancellationRequested, resolution.Token, _session.ReadBooruCatalog, _session.ReadManualImportCatalog)
                    : Task.FromResult<GalleryEntry?>(null), resolution.Token);
                if (!Current()) return;
                if (admitted == null)
                {
                    ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "media.menu");
                    return;
                }
            }
            IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveInBackgroundAsync(window, OpenMediaGalleryArchiveForTests ?? _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync, resolution.Token, readBooruCatalog: _session.ReadBooruCatalog, readImportCatalog: _session.ReadManualImportCatalog,
                folderStart: start, folderHashWindow: fromAlbum ? window.Count : _session.Config.FolderSourceGalleryHashWindow);
            GalleryEntry? first = entries.FirstOrDefault(entry => MediaMenuIdentity.Matches(chosen, entry));
            if (!Current()) return;
            if (first == null)
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "media.gallery");
                return;
            }
            ThreadGalleryPositions? threadPositions = useThreadCount ? await page.ThreadPositionsForGalleryAsync(shown, tiles, window, entries, resolution.Token) : null;
            if (!Current()) return;
            // The grid is the origin: closing the gallery returns focus to the selected tile, not to the page shell.
            // A still pending second restore of an earlier "Back to media" must not move selection and focus under the gallery.
            // A gallery opened by the watcher continues its own guarded media handoff.
            page.EndPendingReturn(supersedeBooruHandoff: !continuesBooruHandoff);
            if (!Current()) return;
            // A bounded gallery window owns its own scope. If it contains the full filtered view,
            // keep that view's unavailable count alongside the saved entries it can open.
            int stampTotal = useThreadCount && window.Count == page.PresentPositions.Length ? page.StampScopeTotal : window.Count;
            await OpenMediaGalleryAsync(entries, first.EntryKey, page.Grid, Current, threadPositions: threadPositions,
                stampScopeTotal: stampTotal, protectWatcherPreviews: continuesBooruHandoff);
        }
        catch (OperationCanceledException) when (resolution.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error, operation: "media.gallery");
        }
        finally
        {
            if (request == _mediaGalleryResolutionRequest)
            {
                _mediaGalleryResolution = null;
                _detachMediaGalleryPresentation = null;
                DetachPresentation();
                if (fromMenu) RefreshMediaPageAfterMenuAction(menuOrigin, hostCurrent, Current);
            }
        }
    }

    private async Task<IReadOnlyList<GalleryEntry>> ResolveMediaComparisonAsync(
        IReadOnlyList<MediaLibraryEntry> selected, CancellationToken token)
    {
        Func<bool> current = CaptureMediaPageMenuGuard();
        if (!current()) return [];
        IReadOnlyList<GalleryEntry> resolved = await MediaLibraryGallery.ResolveInBackgroundAsync(selected, _session.OpenArchiveReaderAsync,
            _session.OpenMediaManifestAsync, token, _session.ReadBooruCatalog, _session.ReadManualImportCatalog,
            folderStart: 0, folderHashWindow: 1);
        // Keep the exact occurrence from each selected tile, including when both files have the same digest.
        if (!current() || token.IsCancellationRequested || resolved.Count != 2
            || !MediaMenuIdentity.Matches(selected[0], resolved[0]) || !MediaMenuIdentity.Matches(selected[1], resolved[1])) return [];
        if (resolved.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread)))
        {
            GalleryContentSnapshot? content = await LoadGalleryContentAsync(() => current() && !token.IsCancellationRequested);
            if (content == null || content.Generation != GalleryContentGeneration()
                || resolved.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread) && !content.Allows(entry))) return [];
        }
        return resolved;
    }

    // The gallery is an overlay in this window, so closing it does not reactivate the window: favorite, rating and
    // tag changes made there are picked up here. Unchanged stores are a cheap no-op.
    private void RefreshMediaPageUserData()
    {
        if (!_isClosing)
        {
            _mediaPage?.RefreshUserData();
        }
    }

    private bool _mediaTagDialogOpen;
    internal MediaTagDialog? MediaPageTagWindow { get; private set; }

    private Func<bool> CaptureMediaPageMenuGuard()
    {
        MediaPage? page = _mediaPage;
        int navigation = _mediaPageNavigationRevision;
        return () => !_isClosing && _selectedPage == WorkspacePage.Media
            && navigation == _mediaPageNavigationRevision && ReferenceEquals(page, _mediaPage)
            && page?.IsEffectivelyVisible == true && _gallery == null;
    }

    // The target of a favourite write that is still pending for the tile's medium (null when none is): the Media page's keys decide from it, not from the
    // row's saved state, which stays stale until the page refreshes.
    private bool? PendingMediaFavorite(MediaLibraryEntry entry)
    {
        if (MediaLibraryFilterEngine.AssetKey(entry) is not { } key) return null;
        key = key with { Sha256 = key.Sha256.ToLowerInvariant() }; // FavoriteAssetKey.From lowercases the digest
        return _favoriteChanges.IsPending(key) ? _favoriteChanges.Target(key, false) : null;
    }

    private Task ExecuteMediaLibraryMenuActionAsync(string id, MediaLibraryEntry indexed, Func<bool> presentationCurrent) =>
        ExecuteMediaLibraryMenuActionAsync(id, indexed, presentationCurrent, taggingCurrent: null);

    private Task<bool> ExecuteMediaLibraryMenuActionWithResultAsync(string id, MediaLibraryEntry indexed, Func<bool> presentationCurrent) =>
        ExecuteMediaLibraryMenuActionAsync(id, indexed, presentationCurrent, taggingCurrent: null);

    private Task OpenMediaLibraryGalleryFromMenuAsync(IReadOnlyList<MediaLibraryEntry> window, int start, Func<bool> presentationCurrent) =>
        OpenMediaLibraryGalleryAsync(window, start, presentationCurrent, fromMenu: true);

    // True when the action ran for the target; false when it was refused, stale or failed (a batch counts only the true ones).
    private async Task<bool> ExecuteMediaLibraryMenuActionAsync(string id, MediaLibraryEntry indexed, Func<bool> presentationCurrent,
        Func<bool>? taggingCurrent)
    {
        Func<bool> hostCurrent = taggingCurrent ?? CaptureMediaPageMenuGuard();
        bool Current() => hostCurrent() && presentationCurrent() && _session.AllowsLocalMediaThread(indexed.Thread);
        if (!Current()) return false;
        bool labelCommand = id.StartsWith("media.label.", StringComparison.Ordinal);
        Control? origin = FocusManager?.GetFocusedElement() as Control;
        bool applied = true;
        try
        {
            // An unhashed folder file is hashed now as a user action (also above the size limit for automatic hashing).
            await HashFolderItemForActionAsync(indexed);
            if (!Current()) return false;
            GalleryEntry? entry = await MediaMenuIdentity.ResolveAsync(indexed, _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync, Current, CancellationToken.None, _session.ReadBooruCatalog, _session.ReadManualImportCatalog,
                fromTagQueue: taggingCurrent != null,
                decisionOnly: labelCommand || id.StartsWith("favorites.", StringComparison.Ordinal)
                    || id.StartsWith("media.rating.", StringComparison.Ordinal));
            if (!Current()) return false;
            if (entry == null)
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning,
                    operation: "media.menu");
                return false;
            }
            switch (id)
            {
                case "favorites.toggle": await ToggleGalleryFavoriteAsync(entry); break;
                // The favourite keys write an explicit target (M adds, U removes), so a repeat can never flip it back.
                case "favorites.add": await SetGalleryFavoriteAsync(entry, true); break;
                case "favorites.remove": await SetGalleryFavoriteAsync(entry, false); break;
                // Shift+1 to 5 and Shift+0 rate the tile directly (no menu entry any more): written like the gallery's rating keys.
                case "media.rating.clear": await RateMediaPageEntryAsync(entry, null); break;
                case "media.rating.set-1": await RateMediaPageEntryAsync(entry, 1); break;
                case "media.rating.set-2": await RateMediaPageEntryAsync(entry, 2); break;
                case "media.rating.set-3": await RateMediaPageEntryAsync(entry, 3); break;
                case "media.rating.set-4": await RateMediaPageEntryAsync(entry, 4); break;
                case "media.rating.set-5": await RateMediaPageEntryAsync(entry, 5); break;
                case "media.label.red": case "media.label.yellow": case "media.label.green": case "media.label.blue":
                    applied = await SetMediaLabelCoreAsync(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), id["media.label.".Length..]); break;
                case "media.label.clear": applied = await SetMediaLabelCoreAsync(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), null); break;
                case "media.export-original":
                    await ExportResolvedMediaAsync(entry, _mediaPage);
                    break;
                case "media.show-in-folder":
                    ShowMediaFolder(entry);
                    break;
                case "media.copy-file": await CopyMediaFileAsync(entry); break;
                case "media.copy-path": await CopyMediaPathAsync(entry); break;
                case "media.open-external": await OpenMediaFileExternallyAsync(entry); break;
                case "media.details": await ShowGalleryDetailsAsync(entry); break;
                case "media.tags.edit": await EditMediaLibraryTagsForMenuAsync(indexed, Current, entry); break;
                default: throw new InvalidOperationException("Unsupported media menu action: " + id);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error,
                operation: "media.menu");
            applied = false;
        }
        finally
        {
            if (taggingCurrent == null && !labelCommand) RefreshMediaPageAfterMenuAction(origin, hostCurrent, presentationCurrent);
        }
        return applied;
    }

    // Own media tags from the media page use the gallery's exact target rules (bound or loose local). A
    // menu callback carries both the frozen index entry and its presentation guard;
    // it cannot fall back to the selected tile after an await.
    private Task EditMediaLibraryTagsAsync(MediaLibraryEntry entry) =>
        EditMediaLibraryTagsForMenuAsync(entry, () => true);

    private async Task EditMediaLibraryTagsForMenuAsync(MediaLibraryEntry indexed, Func<bool> presentationCurrent,
        GalleryEntry? alreadyResolved = null, Control? returnTo = null, CancellationToken sidebarToken = default,
        bool performersOnly = false, Func<bool>? personCurrent = null)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        bool Current() => !sidebarToken.IsCancellationRequested && hostCurrent() && presentationCurrent();
        if (!Current() || _mediaTagDialogOpen) return;
        Func<bool> personScope = personCurrent ?? _mediaPage!.CaptureMediaPersonScope(trackSelection: !sidebarToken.CanBeCanceled);
        bool PersonCurrent() => !sidebarToken.IsCancellationRequested && hostCurrent() && personScope();
        _mediaTagDialogOpen = true;
        Control? origin = returnTo ?? FocusManager?.GetFocusedElement() as Control;
        try
        {
            if (alreadyResolved == null) await HashFolderItemForActionAsync(indexed);
            if (!Current()) return;
            GalleryEntry? match = alreadyResolved ?? await MediaMenuIdentity.ResolveAsync(indexed,
                _session.OpenArchiveReaderAsync, _session.OpenMediaManifestAsync, Current, CancellationToken.None, _session.ReadBooruCatalog,
                _session.ReadManualImportCatalog);
            if (!Current()) return;
            MediaTagSubject? target = MediaTagSubjects.Of(match, out GalleryMediaTagUnavailable reason);
            if (match == null || target == null)
            {
                ShowNotification(Texts.T("notification.error"), match == null ? Texts.T("media.galleryFailed")
                    : MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(match.Key.Thread)),
                    NotificationType.Warning, operation: "media.tags");
                return;
            }
            string label = match.Asset.OriginalFileName ?? Path.GetFileName(match.Asset.Path);
            MediaPersonEditorRow personRow = MediaPersonEditor.RowOf(match, target, label);
            Task ShowPerformers(Window owner) => MediaPersonEditor.ShowAsync(owner, _session, [personRow], PersonCurrent, sidebarToken, showOccurrences: false);
            if (performersOnly) { await ShowPerformers(this); return; }

            MediaTagSession session = NewPopoverTagSession(target, Current, sidebarToken);
            using MediaTagDialog dialog = new(session, label, _session.ReadBooruCatalog, ShowPerformers);
            MediaPageTagWindow = dialog;
            Task shown = dialog.ShowDialog(this);
            using CancellationTokenRegistration closeOnTargetChange = sidebarToken.Register(() =>
            {
                if (Dispatcher.UIThread.CheckAccess()) dialog.CloseForLifetime();
                else Dispatcher.UIThread.Post(dialog.CloseForLifetime);
            });
            await shown;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error,
                operation: "media.tags");
        }
        finally
        {
            MediaPageTagWindow = null;
            _mediaTagDialogOpen = false;
            RefreshMediaPageAfterMenuAction(origin, hostCurrent, performersOnly ? PersonCurrent : presentationCurrent);
        }
    }

    // A folder source file is written to (favorite, rating, tags) only once its bytes are hashed; a user action may hash any size.
    private async Task HashFolderItemForActionAsync(MediaLibraryEntry indexed, CancellationToken token = default)
    {
        if (indexed.FolderItemId is not { } id || indexed.Sha256 != null || indexed.Presence != MediaLibraryPresence.Present
            || !FolderSources.FolderSourceIdentity.TryParseId(id, out Guid item)) return;
        try { await _session.HashFolderItemAsync(item, FolderSources.FolderSourceHashPriority.UserAction, token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException
            or Microsoft.Data.Sqlite.SqliteException) { /* Resolution below then reports the file as unavailable. */ }
    }

    private void RefreshMediaPageAfterMenuAction(Control? origin, Func<bool> hostCurrent, Func<bool> presentationCurrent)
    {
        if (!hostCurrent() || _mediaPage is not { } page) return;
        // A changed store calls Present(), invalidating the menu that admitted this action.
        // Validate before our refresh, then guard the deferred focus against the NEW presentation.
        bool restoreFocus = presentationCurrent();
        bool gridOrigin = origin != null && (ReferenceEquals(origin, page.Grid) || page.Grid.IsVisualAncestorOf(origin));
        object? rows = page.Grid.ItemsSource;
        page.RefreshUserData();
        if (restoreFocus)
        {
            // A refreshed/recycled grid container is no longer the old keyboard origin, whereas an origin outside the grid (such as the stage) stays mounted.
            page.RestoreMediaMenuActionFocus(!gridOrigin || ReferenceEquals(rows, page.Grid.ItemsSource) ? origin : null,
                () => hostCurrent() && !OwnedWindows.Any(window => window.IsVisible && !MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.IsPassive(window)));
        }
    }

    // The same export dialog as the gallery and the favorites: verified originals, no overwriting, per-file results.
    private Task ExportMediaLibraryOriginalsAsync(IReadOnlyList<Favorites.FavoriteExportAsset> assets, int unavailable, string scope)
        => _isClosing ? Task.CompletedTask : ArchivePage.OpenOriginalExportAsync(assets, _mediaPage, unavailable, scope);
}


internal static class MediaMenuIdentity
{
    internal static bool Matches(MediaLibraryEntry indexed, GalleryEntry resolved) =>
        indexed.Thread == resolved.Key.Thread && indexed.Directory == resolved.Manifest.Directory
        && indexed.AssetId == resolved.Asset.AssetId && indexed.PostId == resolved.Post?.PostId
        && indexed.Position == resolved.Attachment?.Position
        && indexed.AttachmentRevisionKey == resolved.AttachmentResolution?.Binding?.Reference.RevisionKey
        // A folder source file indexed before its bytes were hashed learns its digest when it is opened.
        && (indexed.FolderItemId != null && indexed.Sha256 == null || string.Equals(indexed.Sha256, resolved.Asset.Sha256, StringComparison.OrdinalIgnoreCase))
        && indexed.Length == resolved.Asset.Length && indexed.MediaId == resolved.Asset.MediaIdentifier
        && indexed.Variant == resolved.Asset.Variant && indexed.Historical == resolved.Historical
        && indexed.Unassigned == resolved.Unassigned
        // The loose (local tag) presentation must still hold; a changed namespace is a different presentation.
        && indexed.LocalSlot == (resolved.LocalTagEligible ? resolved.Asset.RequestedFileName : null);

    internal static async Task<GalleryEntry?> ResolveAsync(MediaLibraryEntry indexed,
        Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        Func<bool> isCurrent, CancellationToken token, Func<BooruCatalogSnapshot?>? readBooruCatalog = null,
        Func<Import.ManualImportCatalogSnapshot?>? readImportCatalog = null, bool fromTagQueue = false, bool decisionOnly = false,
        Func<GalleryEntry, CancellationToken, Task<bool>>? verifyOriginal = null)
    {
        if (!isCurrent() || token.IsCancellationRequested || indexed.Presence != MediaLibraryPresence.Present
            || indexed.Directory == null) return null;
        Task<Stream> OpenOriginalAsync(GalleryEntry entry) => decisionOnly
            ? Task.Run(() => GallerySidebarOriginal.OpenAsync(entry, token), token)
            : entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
        async Task<GalleryEntry?> VerifyAsync(GalleryEntry entry)
        {
            if (verifyOriginal != null)
            {
                if (!await verifyOriginal(entry, token)) return null;
            }
            else
            {
                await using Stream verified = await OpenOriginalAsync(entry);
            }
            return isCurrent() && !token.IsCancellationRequested ? entry : null;
        }
        GalleryEntry? resolved;
        if (indexed.FolderItemId != null)
        {
            // A folder source file is no archived thread: its entry comes from the shadow catalog's virtual manifest.
            resolved = await FolderSourceMediaGallery.ResolveAsync(indexed, openManifest, token);
            if (resolved == null || !Matches(indexed, resolved) || !isCurrent() || token.IsCancellationRequested) return null;
            try
            {
                return await VerifyAsync(resolved);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        }
        if (indexed.ImportItemId != null)
        {
            // An imported file is no archived thread: its entry comes from the import catalog and the batch manifest.
            Import.ManualImportCatalogSnapshot? imports = null;
            try { imports = readImportCatalog?.Invoke(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException
                or Import.ManualImportException) { }
            resolved = await ManualImportMediaGallery.ResolveAsync(indexed, imports, openManifest, token);
            if (resolved == null || !Matches(indexed, resolved) || !isCurrent() || token.IsCancellationRequested) return null;
            try
            {
                return await VerifyAsync(resolved);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        }
        if (indexed.BooruPostId != null)
        {
            // A downloaded provider post is no archived thread: its entry comes from the catalog's own link and the manifest.
            BooruCatalogSnapshot? catalog = null;
            try { catalog = readBooruCatalog?.Invoke(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException) { }
            resolved = await BooruMediaGallery.ResolveAsync(indexed, catalog, openManifest, token);
            if (resolved == null || !Matches(indexed, resolved) || !isCurrent() || token.IsCancellationRequested) return null;
            try
            {
                return await VerifyAsync(resolved);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        }
        await using (ArchiveReader reader = await openReader(token))
        {
            if (!isCurrent()) return null;
            ArchivedThreadView? thread = await reader.ReadThreadAsync(indexed.Thread, token);
            // A queue entry persists the occurrence, independently of later captures of its thread.
            if (!isCurrent() || thread == null || (!fromTagQueue && thread.Summary.Revision != indexed.ThreadRevision)) return null;
            IReadOnlyList<string> directories = thread.MediaDirectories;
            if (!isCurrent() || !directories.Contains(indexed.Directory, StringComparer.Ordinal)) return null;
            List<MediaAssetSnapshot> manifests = new();
            foreach (string directory in directories.Distinct(StringComparer.Ordinal))
            {
                manifests.Add(await openManifest(directory, token));
                if (!isCurrent()) return null;
            }
            GalleryEntry[] matches = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true,
                token, displaySavedVersions: indexed.IsDifferentSavedVersion)
                // Older queue files omit the binding revision. All the other occurrence fields must still match uniquely.
                .Entries.Where(entry => Matches(fromTagQueue && indexed.AttachmentRevisionKey == null
                    ? indexed with { AttachmentRevisionKey = entry.AttachmentResolution?.Binding?.Reference.RevisionKey }
                    : indexed, entry)).Take(2).ToArray();
            resolved = matches.Length == 1 ? matches[0] : null;
        }
        if (resolved == null || !isCurrent() || token.IsCancellationRequested) return null;
        try
        {
            return await VerifyAsync(resolved);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
