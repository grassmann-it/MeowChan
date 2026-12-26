using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The tagging page (PT2) in the shell: a main page of MainPageOrder behind Media with a footer button (TaggingNavigationButton, a More
// entry in the footer's More menu, all declared in MainWindow.axaml) and the command navigation.tagging, whose default digit follows the footer
// numbering. The page is built when it is first opened. "Start tagging" goes through OpenTagQueueGalleryAsync, which starts the queue
// walk in PT3's tagging mode.
public partial class MainWindow
{
    private TaggingPage? _taggingPage;
    private int _taggingPageVisit;

    internal Func<string, CancellationToken, Task<Storage.MediaAssetSnapshot>> TaggingGalleryOpenManifest { get; set; } = null!;

    /// <summary>The tagging page once it has been opened; null before.</summary>
    internal TaggingPage? TaggingPage => _taggingPage;

    private bool CanShowTaggingPage => StartupPageAdmission.CanSelectTaggingSurface(
        CurrentShellNavigationContext with { LargeReaderOpen = _largeReaderOpen && !LargeReaderHasMediaOrigin });

    private void InitializeTaggingPage()
    {
        TaggingGalleryOpenManifest = _session.OpenMediaManifestAsync;
        // The More entry follows the old gating of the ⋯ entry: no tagging page while a reader or the gallery covers the workspace.
        if (ToolsNavigationButton.Flyout is { } moreFlyout)
            moreFlyout.Opened += (_, _) => SetMoreMenuItemEnabled("nav.tagging", TaggingNavigationButton.IsEnabled && CanShowTaggingPage);
        _workViews.Changed += (_, view) => _taggingPage?.ApplyWorkView(view);
        // The page's key (navigation.tagging) is a page chord of the shell key handler (OnShellKeyDown, ShellPageCommand), as every other main page:
        // it closes the gallery or the large reader and builds the page on its first opening (ShowTaggingPage).
        Closed += (_, _) => _taggingPage?.End();
    }

    /// <summary>Opens the tagging page when the window can navigate, including from the exposed footer of a reader visit.</summary>
    internal bool ShowTaggingPage()
    {
        if (!CanShowTaggingPage) return false;
        return NavigateWorkspace(WorkspacePage.Tagging);
    }

    private void EnsureTaggingPage()
    {
        if (_isClosing) return;
        if (_taggingPage != null)
        {
            if (!ReferenceEquals(TaggingPageHost.Content, _taggingPage)) TaggingPageHost.Content = _taggingPage;
            return;
        }
        _taggingPage = new TaggingPage(_session)
        {
            OpenPanelManifestAsync = _session.OpenMediaManifestAsync,
            StartTagging = OpenFocusTaggingWalkAsync, AddRequested = AddToTaggingQueueFromPage, Stamp = QuickTagStampSet,
            // TG1: the same tag services, ranking and stamp as the media page's selection, and the passive profile data for the tag counts.
            TagServices = _session.SelectionTagServices(_session.AllowsLocalMediaSubjects),
            TagPopoverOptions = TagPopoverDefaults,
            // R ("Rate and tag…"): the stars of the selected entries ride on top of the tag field, as on the media page.
            DecisionForEntries = DecisionForMediaEntries,
            ReadBooruCatalog = _session.ReadBooruCatalog,
            ReadUserData = ReadMediaLibraryUserData,
            ReadIndexEntries = () => _archiveIndex?.CachedOrCurrentEntries,
            ReadThreadTitleOptions = CurrentMediaPostReadingOptions,
            AllowsThreadTitle = AllowsInspectorThread,
            OpenGallery = OpenTaggingEntriesGalleryAsync,
            FindSimilar = FindSimilarForTaggingEntryAsync,
            ShowInThread = ShowTaggingEntryInThreadAsync,
            ShowInMedia = ShowTaggingEntryInMediaAsync,
            ShowInFolder = ShowTaggingEntryInFolderAsync,
            UsePanelSourceLinkAsync = UseTaggingPanelSourceAsync,
            OpenExternal = OpenTaggingEntryExternallyAsync,
            CopyPath = CopyTaggingEntryPathAsync,
            OpenViewSettings = () => ShowSettingsAt(nameof(Config.TaggingCardCount)),
            SaveViewMode = mode => SaveTaggingViewPreference(config => config.TaggingPageView = mode.ToString(), "preferences.tagging-view"),
            SavePreviewColumn = visible => SaveTaggingViewPreference(config => config.TaggingPreviewColumn = visible, "preferences.tagging-preview"),
            ReadMediaTileSize = () => CurrentMediaLayout().TileSize,
            ChooseMediaTileSize = ChooseSharedTileSize,
            ReadPanelLayout = CurrentMediaLayout,
            SavePanelWidth = ChooseSharedPanelWidth,
            SavePanelEnabled = (narrow, closedWide) => OpenActions.Start(
                () => _session.SaveViewPreferencesAsync(config =>
                {
                    if (narrow.HasValue) config.TaggingPagePanel = narrow.Value;
                    config.TaggingPagePanelClosedWide = closedWide;
                }), "tagging.panel"),
            SavePanelDock = (placement, dockHeight, manual) => OpenActions.Start(
                () => _session.SaveViewPreferencesAsync(config =>
                {
                    config.TaggingPanelPlacement = placement;
                    config.TaggingPanelDockHeight = dockHeight;
                    config.TaggingPanelDockHeightManual = manual;
                }), "tagging.panel.dock"),
            SavePanelLayoutLock = locked => OpenActions.Start(
                () => _session.SaveViewPreferencesAsync(config => config.TaggingPanelLayoutLocked = locked), "tagging.panel.lock"),
            SavePanelStageWidthAsync = width => _session.SaveViewPreferencesAsync(config => config.TaggingPanelStageWidth = width),
            SidebarVideoSettings = CreateQuickSettingsHost(),
            SavePanelSetting = update => OpenActions.Start(async () =>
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
            }, "media.sidebar.info"),
            ExecutePanelDecisionAsync = ExecuteTaggingPanelDecisionAsync
        };
        _taggingPage.RestoreViewMode(TaggingViewModes.Parse(_session.Config.TaggingPageView));
        _taggingPage.RestorePreviewColumn(_session.Config.TaggingPreviewColumn);
        _taggingPage.SetPanelLayoutLock(_session.Config.TaggingPanelLayoutLocked, save: false);
        _taggingPage.RestorePanelEnabled(_session.Config.TaggingPagePanel);
        _taggingPage.RestorePanelDock(_session.Config.TaggingPanelPlacement, _session.Config.TaggingPanelDockHeight,
            _session.Config.TaggingPanelDockHeightManual);
        _taggingPage.ConfigurePanelInfo(ReaderMediaPreferences.From(_session.Config));
        _taggingPage.PlaybackGate = _playbackGate;
        ConfigureTaggingPanelVideo();
        _taggingPage.ApplyWorkView(_workViews.Current);
        TaggingPageHost.PropertyChanged += (_, change) =>
        {
            if (change.Property == Avalonia.Visual.IsVisibleProperty && change.NewValue is false) _taggingPage.StopPanel();
        };
        TaggingPageHost.Content = _taggingPage;
        ForwardStartupCapabilitiesTo(_taggingPage);
        RegisterTaggingPanelCommands(_taggingPage);
    }

    // The tagging sidebar's player follows the same shared options as the Media page's panel and the reader's sidebar (and the profile's scrub cache).
    private void ConfigureTaggingPanelVideo()
    {
        if (_taggingPage is not { } page) return;
        page.ConfigurePanelVideo(ReaderInlineVideoOptions.From(_session.Config));
        ConfigureGalleryScrubPreview();
        page.ConfigureScrubPreviewCache(_galleryScrubHost?.Cache);
    }

    private void RegisterTaggingPanelCommands(TaggingPage page)
    {
        bool Active() => _selectedPage == WorkspacePage.Tagging && TaggingEntryCurrent() && !_largeReaderOpen && !HasBlockingPageDecision();
        _shortcutRouter?.RegisterOwned(new CommandRegistration(MediaPanelKeys.ToggleCommandId, page,
            Active, () => true, page.TogglePanel, Priority: 100));
        _shortcutRouter?.RegisterOwned(new CommandRegistration("tagging.preview-column", page,
            Active, () => page.CanTogglePreviewColumn, page.TogglePreviewColumn, Priority: 100));
        foreach ((string id, Button button) in new[] { ("tagging.clear-done", page.ClearDoneButton), ("tagging.clear", page.ClearButton) })
            _shortcutRouter?.RegisterOwned(new CommandRegistration(id, page, Active,
                () => button.Command?.CanExecute(null) == true, () => button.Command?.Execute(null), Priority: 100));
        const string sidebarFacts = "media.sidebar.info";
        _shortcutRouter?.RegisterOwned(new CommandRegistration(sidebarFacts, page,
            Active, () => true, page.ToggleSidebarFacts, Priority: 100));
        _shortcutRouter?.RegisterOwned(new CommandRegistration(PhotoSimilarityMenu.CommandId, page,
            Active, () => page.CanRowCommand(TaggingCommands.FindSimilar),
            () => OpenActions.Start(() => page.ExecuteRowCommandAsync(TaggingCommands.FindSimilar, explain: true), PhotoSimilarityMenu.CommandId),
            Priority: 100));
    }

    private Task ExecuteTaggingPanelDecisionAsync(string id, MediaLibraryEntry entry, Func<bool> presentationCurrent)
    {
        int visit = _taggingPageVisit;
        return ExecuteMediaLibraryMenuActionAsync(id, entry, presentationCurrent,
            () => _selectedPage == WorkspacePage.Tagging && visit == _taggingPageVisit && TaggingEntryCurrent());
    }

    // The tagging grid and the media page show one tile size, the media page's setting (inside MediaLayout). The media page, once it exists, holds the
    // live layout (a change is shown there before the saved settings confirm it); before that the size chosen on the tagging grid stands in for the
    // settings that are still being written.
    private MediaTileSize? _tileSizeChosenInTagging;
    private int? _panelWidthChosenInTagging;

    private MediaPageLayout CurrentMediaLayout()
    {
        MediaPageLayout saved = _mediaPage?.PageLayout ?? MediaPageLayout.Parse(_session.Config.MediaLayout, _session.Config.MediaBooruMode);
        return _mediaPage == null ? saved with
        {
            TileSize = _tileSizeChosenInTagging ?? saved.TileSize,
            PanelWidth = _panelWidthChosenInTagging ?? saved.PanelWidth,
            ManualPanelWidth = _panelWidthChosenInTagging is { } width ? width == Config.MediaPanelWidthDefault : saved.ManualPanelWidth
        } : saved;
    }

    private void ChooseSharedPanelWidth(int width) => ChooseSharedPanelWidth(width, automatic: false);

    private void ChooseSharedPanelWidth(int width, bool automatic)
    {
        if (_isClosing) return;
        _panelWidthChosenInTagging = automatic ? null : width;
        bool manual = !automatic && width == Config.MediaPanelWidthDefault;
        _mediaPage?.ApplySavedPanelWidth(width, manual);
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
            config.MediaLayout = (MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode) with { PanelWidth = width, ManualPanelWidth = manual }).Format()),
            "media.panel.resize");
    }

    // Ctrl+wheel and Ctrl+Plus / Minus / 0 over the tagging grid: the media page's tile size changes (it shows it at once when it exists) and is
    // saved into the media layout; the rest of that layout stays as it is.
    private bool ChooseSharedTileSize(MediaTileSize size)
    {
        if (_isClosing) return false;
        _tileSizeChosenInTagging = size;
        _mediaPage?.ApplySavedTileSize(size);
        SaveTaggingViewPreference(config =>
            config.MediaLayout = (MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode) with { TileSize = size }).Format(), "preferences.tagging-tile-size");
        return true;
    }

    // A view choice made on the tagging page is shown at once and saved in the background. A failed save is said once in words (the session keeps the
    // unsaved choice as a draft and writes it again with the next change or at the end); the task is always observed, never dropped.
    private void SaveTaggingViewPreference(Action<Config> apply, string operation) =>
        OpenActions.Start(async () =>
        {
            try { await _session.SaveViewPreferencesAsync(apply); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                    Avalonia.Controls.Notifications.NotificationType.Error, context: "tagging", operation: operation);
            }
        }, operation);

    // Called by NavigateWorkspace after the page became the shown one.
    private void ActivateTaggingPage()
    {
        int visit = _taggingPageVisit;
        if (_taggingPage is not { } page) return;
        page.ApplyPanelLayout();
        OpenActions.Start(async () =>
        {
            // A delayed queue load must leave keyboard focus in an already opened gallery.
            await page.ActivateAsync(() => visit == _taggingPageVisit && _selectedPage == WorkspacePage.Tagging
                && !_largeReaderOpen && TaggingEntryCurrent());
            if (visit == _taggingPageVisit && _selectedPage == WorkspacePage.Tagging)
                await WarmArchiveIndexForTaggingAsync();
        }, "tagging.activate");
    }

    private async Task WarmArchiveIndexForTaggingAsync()
    {
        if (_isClosing || _taggingPage?.HasLegacyArchiveOccurrences != true || _archiveIndex is not { Current: null } index) return;
        try
        {
            if (await index.ReadAsync(_archiveIndexLifetime.Token) != null)
            {
                if (!_isClosing && _selectedPage == WorkspacePage.Tagging && !ShellHiddenNow)
                    _taggingPage?.ArchiveIndexChanged();
                return;
            }
        }
        catch (OperationCanceledException) when (_archiveIndexLifetime.IsCancellationRequested) { return; }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
        await WarmArchiveIndexAsync();
    }

    private void AddToTaggingQueueFromPage()
    {
        if (_isClosing || !NavigateWorkspace(WorkspacePage.Media)) return;
        ShowNotification(Texts.T("queue.title"), Texts.T("tagging.page.add.how"), NotificationType.Information, operation: "tagging.add");
    }

    // ---- the commands of the page that leave it (TG1): each resolves the queue entry to its saved file like the media page's menu ----

    private bool TaggingEntryCurrent() => !_isClosing && _taggingPage is { IsEffectivelyVisible: true } && _gallery == null;

    private async Task UseTaggingPanelSourceAsync(TagQueueItem item, bool copy, Func<bool> current)
    {
        if (!current() || !TaggingEntryCurrent()) return;
        GalleryEntry? entry = await ResolveTaggingEntryAsync(item);
        if (!current() || entry == null) return;
        string? address = copy && entry.Post is { } post
            ? PostMenuText.Link(item.Thread, entry.ThreadUrl, post.PostId) ?? entry.ThreadUrl : entry.ThreadUrl;
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) return;
        if (copy) await MenuClipboard.CopyAsync(this, uri.AbsoluteUri);
        else await ExternalLauncher.OpenAsync(uri.AbsoluteUri);
    }

    internal async Task<GalleryEntry?> ResolveTaggingMenuEntryAsync(MediaLibraryEntry entry, Func<bool> current, CancellationToken token)
    {
        bool Current() => current() && TaggingEntryCurrent() && _session.ReadLocalMediaBoundary().Allows(entry);
        try
        {
            return await MediaMenuIdentity.ResolveAsync(entry, _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync, Current, token, _session.ReadBooruCatalog, _session.ReadManualImportCatalog,
                fromTagQueue: true, decisionOnly: true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task<GalleryEntry?> ResolveTaggingEntryAsync(TagQueueItem item)
    {
        MediaLibraryEntry indexed = item.ToLibraryEntry();
        bool Current() => TaggingEntryCurrent() && _session.ReadLocalMediaBoundary().Allows(indexed);
        if (!Current()) return null;
        GalleryEntry? entry = await MediaMenuIdentity.ResolveAsync(indexed, _session.OpenArchiveReaderAsync,
            _session.OpenMediaManifestAsync, Current, CancellationToken.None, _session.ReadBooruCatalog, _session.ReadManualImportCatalog,
            fromTagQueue: true);
        if (entry == null && TaggingEntryCurrent())
            ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "tagging.menu");
        return Current() ? entry : null;
    }

    /// <summary>"Open in gallery": the gallery over the given entries (the page picks the selection or the shown list), beginning at <paramref name="start"/>.</summary>
    private async Task OpenTaggingEntriesGalleryAsync(System.Collections.Generic.IReadOnlyList<TagQueueItem> items, int start)
    {
        TaggingPage? page = _taggingPage;
        int visit = _taggingPageVisit;
        bool Current() => _selectedPage == WorkspacePage.Tagging && visit == _taggingPageVisit && TaggingEntryCurrent();
        if (page == null || !Current() || start < 0 || start >= items.Count) return;
        MediaLibraryEntry chosen = items[start].ToLibraryEntry();
        // From the chosen entry on (then the ones before it), at most the walk window: a long list opens as quickly as the queue walk does.
        MediaLibraryEntry[] indexed = items.Skip(start).Concat(items.Take(start)).Take(TagQueueWalkWindow)
            .Select(item => item.ToLibraryEntry()).ToArray();
        try
        {
            System.Collections.Generic.IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveAsync(indexed, _session.OpenArchiveReaderAsync,
                TaggingGalleryOpenManifest, readBooruCatalog: _session.ReadBooruCatalog, readImportCatalog: _session.ReadManualImportCatalog);
            if (!Current()) return;
            GalleryEntry? first = entries.FirstOrDefault(entry => MatchesSavedTaggingEntry(chosen, entry));
            if (first == null || !File.Exists(first.Asset.Path))
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("tagging.page.openGallery.missing"), NotificationType.Warning, operation: "tagging.menu");
                return;
            }
            await OpenMediaGalleryAsync(entries, first.EntryKey, page, stillRequested: Current);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error, operation: "tagging.menu");
        }
    }

    // The post in its thread, with a way back to the Tagging queue.
    private async Task ShowTaggingEntryInThreadAsync(TagQueueItem item)
    {
        if (_isClosing || item.PostId == null) return;
        ForgetMediaReturn();
        int request = ++_mediaJumpRequest;
        // F1: a thread the archive does not hold leaves the Tagging page and the archive's loaded thread as they are.
        if (!await ArchiveHoldsJumpTargetAsync(item.Thread, JumpStillRequested(request))) return;
        int returnVisit = _taggingPageVisit + 1; // Leaving Tagging advances the visit once.
        Action? restoreQueuePlace = _taggingPage?.CaptureFocusWalkReturn(() => returnVisit == _taggingPageVisit
            && _selectedPage == WorkspacePage.Tagging && !_largeReaderOpen && TaggingEntryCurrent());
        Action? resumePlayback = _taggingPage?.PanelVideo?.CapturePlayingReturn();
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        _mediaReturn = new TaggingPageReturn(item.Key, restoreQueuePlace) { ResumePlayback = resumePlayback };
        UpdateMediaReturn();
        await ShowThreadPostInLargeReaderAsync(item.Thread, item.PostId, request);
    }

    // Select the tile in the current Media view, or show a note if that view does not contain it.
    private async Task ShowTaggingEntryInMediaAsync(TagQueueItem item)
    {
        if (_isClosing || !NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;
        await page.SelectExactEntryAsync(entry => TagQueueItem.From(entry, DateTimeOffset.UtcNow)?.Key == item.Key,
            Texts.T("tagging.page.showInMedia.missing"), CaptureMediaPageMenuGuard());
    }

    private async Task ShowTaggingEntryInFolderAsync(TagQueueItem item)
    {
        if (await ResolveTaggingEntryAsync(item) is { } entry) ShowMediaFolder(entry);
    }

    private async Task OpenTaggingEntryExternallyAsync(TagQueueItem item)
    {
        if (await ResolveTaggingEntryAsync(item) is { } entry) await OpenMediaFileExternallyAsync(entry);
    }

    private async Task CopyTaggingEntryPathAsync(TagQueueItem item)
    {
        if (await ResolveTaggingEntryAsync(item) is { } entry) await CopyMediaPathAsync(entry);
    }

    private Task FindSimilarForTaggingEntryAsync(TagQueueItem item)
    {
        if (_isClosing || !TaggingEntryCurrent()) return Task.CompletedTask;
        MediaLibraryEntry entry = item.ToLibraryEntry();
        if (!IsSimilarEntryAllowed(entry)) return Task.CompletedTask;
        OpenSimilarPhotos(entry);
        return Task.CompletedTask;
    }
}
