using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    /// <summary>The workspace pages. Status holds the Statistics and Diagnostics segments (<see cref="StatusSegment"/>).</summary>
    internal enum WorkspacePage { Downloads, Archive, Media, Tagging, Booru, Rules, Sources, Status, Settings }
    /// <summary>The workspace page behind a main-page command of <see cref="MainPageOrder"/>.</summary>
    internal static WorkspacePage PageFor(string commandId) => commandId switch
    {
        "navigation.downloads" => WorkspacePage.Downloads, "navigation.archive" => WorkspacePage.Archive,
        "navigation.media" => WorkspacePage.Media, "navigation.tagging" => WorkspacePage.Tagging,
        "navigation.booru" => WorkspacePage.Booru,
        "navigation.rules" => WorkspacePage.Rules,
        "navigation.sources" => WorkspacePage.Sources, "navigation.status" => WorkspacePage.Status,
        "navigation.plugins" => WorkspacePage.Sources,
        _ => throw new ArgumentOutOfRangeException(nameof(commandId), commandId, "Not a main page.")
    };
    private SettingsEditor? _settingsEditor;
    private Action? _cancelSettingsPageLoad;
    private DiagnosticsPage? _diagnosticsPage;
    private RulesPage? _rulesPage;
    private ArchivePage? _archivePage;
    private SourcesPage? _sourcesPage;
    private PluginsPage? _pluginsPage;
    private StatisticsPage? _statisticsPage;
    private WorkspacePage _selectedPage;
    private int _mediaPageNavigationRevision;
    private readonly Dictionary<WorkspacePage, StartupPagePlaceholder> _startupPlaceholders = new();
    private bool _restoringInitialWorkspacePage;
    private bool _deferredInitialPageActivation;
    private SourcesPluginsFilter? _pendingSourcesFilter;
    internal bool HasArchivePageForTests => _archivePage != null;
    // Page accessors are also used by deep links and UI fixtures.
    internal SettingsEditor SettingsEditor
    {
        get
        {
            bool completingClick = _cancelSettingsPageLoad != null && SettingsPageHost.IsEffectivelyVisible;
            EnsureSettingsPage();
            if (completingClick) ActivateSettingsEditor();
            return _settingsEditor ?? throw new InvalidOperationException("The settings page has not been initialized.");
        }
    }
    internal bool SettingsPageVisible => _selectedPage == WorkspacePage.Settings;
    internal WorkspacePage SelectedPage => _selectedPage;
    internal DesktopSessionHost SessionHost => _session;

    internal static string WorkspaceWindowTitle(WorkspacePage page, string archiveName, string? threadTitle) =>
        !string.IsNullOrWhiteSpace(threadTitle) ? $"{threadTitle} – {archiveName} – MeowChan"
        : (page switch
        {
            WorkspacePage.Archive => archiveName,
            WorkspacePage.Media => Texts.T("nav.media"),
            WorkspacePage.Tagging => Texts.T("nav.tagging"),
            WorkspacePage.Booru => Texts.T("nav.booru"),
            WorkspacePage.Rules => Texts.T("nav.rules"),
            WorkspacePage.Sources => Texts.T("nav.sources"),
            WorkspacePage.Status => Texts.T("nav.status"),
            WorkspacePage.Settings => Texts.T("nav.settings"),
            _ => Texts.T("nav.downloads")
        }) + " – MeowChan";

    private void UpdateWorkspaceWindowTitle()
    {
        string? thread = _selectedPage == WorkspacePage.Archive || ReaderHost.IsVisible
            ? _archivePage?.ReaderWindowThreadTitle : null;
        // A hosted reader can be visible while its thread is still opening.
        WorkspacePage page = ReaderHost.IsVisible ? WorkspacePage.Archive : _selectedPage;
        Title = WorkspaceWindowTitle(page, _archivePage?.ArchivePageName ?? Texts.T("nav.archive"), thread);
    }

    // Page accessors are also used by deep links and UI fixtures.
    internal RulesPage RulesPage
    {
        get
        {
            EnsureRulesPage();
            return _rulesPage ?? throw new InvalidOperationException("The rules page is not initialized.");
        }
    }

    internal ArchivePage ArchivePage
    {
        get
        {
            EnsureArchivePage();
            return _archivePage ?? throw new InvalidOperationException("The archive page is not initialized.");
        }
    }
    private bool WorkspaceEditorBusy => _isClosing || _applyingPreferences || (_settingsEditor?.IsBusy ?? false) || (_rulesPage?.IsBusy ?? false) || (_sourcesPage?.IsBusy ?? false);

    private bool WorkspaceCommandBusy => WorkspaceEditorBusy;
    private bool RowCommandBusy => WorkspaceEditorBusy || _sessionRowsApplying;

    private void InitializeWorkspacePages()
    {
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.pages", "begin");
        InitializeUpdates();
        InitializeMediaFocusChrome();
        InitializeArchiveIndex();
        ReaderHost.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            UpdateWorkspaceWindowTitle();
            RefreshHeaderForReader();
        };
        GalleryHost.PropertyChanged += OnReaderFullscreenHostVisibilityChanged;
        UpdateWorkspaceWindowTitle();
        // The shell hides the host, not the page, when another page is shown (as for the media page host):
        // release decoded sidebar/preview bitmaps and pause inline videos unless the detached large reader is open.
        ArchivePageHost.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Visual.IsVisibleProperty) return;
            RefreshHeaderForReader();
            if (e.NewValue is false)
            {
                if (_largeReaderOpen)
                {
                    _archivePage?.MediaSidebar?.InvalidateTagEditor();
                    _ = _archivePage?.PauseInlineVideos();
                }
                else _archivePage?.ReleaseHiddenMedia();
            }
            else if (e.NewValue is true && !_largeReaderOpen && IsVisible && WindowState != WindowState.Minimized)
            {
                _archivePage?.ResumeAfterHidden();
            }
        };
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.pages", "archive-deferred");
        InitializeMediaHostAutomation();
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.pages", "media-done");
        InitializeReadingResume();
        InitializePostBookmarks();
        InitializeTagQueue();
        InitializeTaggingPage();
        InitializePostFilters();
        InitializeGalleryFilmstripFlags();
        InitializeToolbarLayouts();
        InitializeLocalBooruPreviewPresentation();
        InitializeFolderSources();
        InitializeBooru();
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.pages", "resume-bookmarks-booru-done");
    }

    private void EnsureArchivePage()
    {
        if (_isClosing || _archivePage != null) return;
        using var phase = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("archive.host.ensure");
        _archivePage = new ArchivePage(_session.OpenArchiveReaderAsync, _session.SetCaptureEnabledAsync, directory => OpenDirectory(directory, _archivePage?.CaptureActionErrorReporter()), _session.OpenMediaManifestAsync);
        _archivePage.ArchiveIndex = _archiveIndex;
        _archivePage.ReaderWindowThreadTitleChanged += UpdateWorkspaceWindowTitle;
        _archivePage.ReaderPane.PropertyChanged += OnReaderFullscreenHostVisibilityChanged;
        _archivePage.ReadParkedMedia = _session.ReadThreadParkedMediaAsync;
        _archivePage.ReadArchiveMediaInventoryAsync = (directories, token) =>
            ArchiveThreadMediaInventory.ReadAsync(directories, token, _session.OpenMediaManifestAsync);
        _archivePage.PlaybackGate = _playbackGate;
        _archivePage.ReaderHoverPrivacy = _session.AllowsMediaSidecar;
        _archivePage.AttachTransferImport(_session);
        _archivePage.AttachTransferExport(_session);
        _archivePage.AttachSavedSearches(_session);
        _archivePage.MeasurePreviewReads = _session.MeasureBackgroundMediaReads;
        _archivePage.AttachThreadFavorites(_session);
        _archivePage.AttachPrivateTags(_session);
        _archivePage.AttachArchiveCleanup(_session, () => _gallery == null && _galleryCleanupTask.IsCompletedSuccessfully
            ? Array.Empty<ResourceId>() : _galleryThreads.Concat(_galleryEntries.Select(entry => entry.Key.Thread)).Distinct().ToArray(),
            () => _gallery == null && _galleryCleanupTask.IsCompletedSuccessfully && !_largeReaderOpen);
        _archivePage.ExportHistory = _session.ExportHistory;
        _archivePage.CollectionExportHistory = _session.CollectionExportHistory;
        _archivePage.BackgroundNotification = request => NotifyBackgroundOperation(request);
        _archivePage.OpenExportFolder = ExternalLauncher.OpenAsync;
        _archivePage.ResolveBooruLink = ResolveBooruLinkForReader;
        _archivePage.OpenBooruLinkAsync = OpenBooruLinkFromReaderAsync;
        _archivePage.GetWorkSnapshots = _session.GetThreadWorkSnapshots;
        _archivePage.CanFollowLive = id => !_sessionRowsApplying && _threadRows.Values.Any(row => row.Snapshot.Id == id);
        _archivePage.ReaderRefreshAllowed = () => !_isClosing && _gallery == null && _archivePage?.IsArchiveCleanupOpen != true;
        _archivePage.LastExportDirectoryPreference = _config.LastExportDirectory;
        _archivePage.ExportFilenameTemplate = () => _config.ExportFilenameTemplate;
        _archivePage.ReaderNavigationIdleDelayMs = _config.ControlsIdleHideMs;
        _archivePage.ReaderNavigationMode = _config.ReaderNavigationMode;
        _archivePage.ReaderNavigationShowPosition = _config.ReaderNavigationShowPosition;
        _archivePage.SaveExportDirectory = path => _session.SaveViewPreferencesAsync(current => current.LastExportDirectory = path);
        _archivePage.ArchiveColumnModePreference = _config.WorkspaceMode;
        _archivePage.ArchiveColumnWidthsPreference = _config.ColumnWidths;
        _archivePage.ArchiveColumnVisibilityPreference = _config.ColumnVisibility;
        _archivePage.ArchiveColumnOrderPreference = _config.ColumnOrder;
        _archivePage.SaveArchiveColumnWidthsAsync = widths =>
        {
            string mode = _config.WorkspaceMode;
            var frozen = new System.Collections.Generic.Dictionary<string, double>(widths);
            return _session.SaveViewPreferencesAsync(current =>
            {
                var saved = current.GetLayoutProfile(mode).ColumnWidths;
                foreach (string key in saved.Keys.Where(IsArchiveColumnKey).ToArray()) saved.Remove(key);
                foreach (var pair in frozen.Where(pair => IsArchiveColumnKey(pair.Key))) saved[pair.Key] = pair.Value;
            });
        };
        _archivePage.SaveArchiveColumnVisibilityAsync = visibility =>
        {
            string mode = _config.WorkspaceMode;
            var frozen = new System.Collections.Generic.Dictionary<string, bool>(visibility);
            return _session.SaveViewPreferencesAsync(current =>
            {
                var saved = current.GetLayoutProfile(mode).ColumnVisibility;
                foreach (string key in saved.Keys.Where(IsArchiveColumnKey).ToArray()) saved.Remove(key);
                foreach (var pair in frozen.Where(pair => IsArchiveColumnKey(pair.Key))) saved[pair.Key] = pair.Value;
            });
        };
        _archivePage.SaveArchiveColumnOrderAsync = order =>
        {
            string mode = _config.WorkspaceMode;
            var frozen = new System.Collections.Generic.Dictionary<string, int>(order);
            return _session.SaveViewPreferencesAsync(current =>
            {
                var saved = current.GetLayoutProfile(mode).ColumnOrder;
                foreach (string key in saved.Keys.Where(IsArchiveColumnKey).ToArray()) saved.Remove(key);
                foreach (var pair in frozen.Where(pair => IsArchiveColumnKey(pair.Key))) saved[pair.Key] = pair.Value;
            });
        };
        _archivePage.MediaTilesPreference = _config.ArchiveMediaTiles;
        _archivePage.SaveMediaTiles = tiles =>
        {
            string mode = _config.WorkspaceMode;
            return _session.SaveViewPreferencesAsync(current => current.GetLayoutProfile(mode).ArchiveMediaTiles = tiles);
        };
        // The tile size of the saved-media tiles is a view preference of the profile (not of the work view): one size for every mode.
        _archivePage.MediaTileSizePreference = MediaTileSizes.Parse(_config.ArchiveMediaTileSize);
        _archivePage.SaveMediaTileSize = size => _session.SaveViewPreferencesAsync(current => current.ArchiveMediaTileSize = size.ToString());
        // The reader's quick media switches (View menu) write only the switch that was flipped; Settings shows the confirmed value again.
        _archivePage.SaveReaderMediaSwitches = async (change, fields) =>
        {
            await _session.SaveViewPreferencesAsync(change);
            _mediaPage?.ConfigurePanelInfo(ReaderMediaPreferences.From(_config));
            _taggingPage?.ConfigurePanelInfo(ReaderMediaPreferences.From(_config));
            _settingsEditor?.RefreshConfirmedSettings(fields);
        };
        _archivePage.FullscreenRequested = ToggleFullscreen;
        _archivePage.ReaderPostWidthPreference = _config.ReaderPostWidth;
        ReaderSettingsPreferences.Apply(_archivePage, _config);
        _archivePage.ReaderMediaSidebarFit = ReaderSettingsPreferences.Gallery(_config);
        _archivePage.QuickSettingsHost = CreateQuickSettingsHost(reader: true);
        _archivePage.GetFavorites = ReadVisibleLocalFavorites;
        _archivePage.ArchiveDialogPixelsReady = () => InspectorPostFiltersReady;
        _archivePage.SnapshotArchiveDialogContent = () =>
        {
            var policy = _session.CreateLocalBooruPreviewPolicy();
            return thread => !BooruMediaIdentity.IsProviderNamespace(thread)
                || BooruMediaIdentity.TryGetPostKey(thread, out var post) && policy.For(post) == BooruPreviewTreatment.Show;
        };
        _archivePage.ArchiveDialogFit = () => ReaderSettingsPreferences.Gallery(_config);
        _archivePage.ArchiveDialogVideo = _inspectorVideoController;
        _archivePage.SidebarMetadataDelaySource = () => _config.MediaUnavailableDelayMs;
        _archivePage.GetMediaRating = _session.GetMediaRating;
        _archivePage.ReadSidecarExportRatings = _session.ReadSidecarExportRatings;
        _archivePage.AllowsSidecarExport = asset => _session.AllowsMediaSidecar(asset.Key.Thread);
        _archivePage.PublishFavoriteOriginal = _session.PublishFavoriteOriginal;
        _archivePage.FavoriteExportContentStagingDirectory = _session.ProfileDirectory;
        _archivePage.SetMediaRatingAsync = SetMediaRatingAsync;
        _archivePage.CanChangeMediaRating = key => !_isClosing && !_ratingChanges.Contains(key);
        _archivePage.EditArchiveMediaTagsAsync = entry => EditGalleryMediaTagsAsync(entry);
        _archivePage.TagPopoverAsync = OpenArchiveMediaTagPopoverAsync;
        _archivePage.TagPopoverOptions = TagPopoverDefaults;
        _archivePage.BuildPanelTagMenu = BuildSidebarTagMenu;
        _archivePage.DecisionFor = DecisionFor;
        _archivePage.CopyFilePathAsync = CopyFilePathAsync;
        _archivePage.CopyOriginalFileAsync = CopyMediaFileAsync;
        _archivePage.OpenMediaPostSourceAsync = OpenGalleryProviderPostAsync;
        _archivePage.CopyMediaPostSourceAsync = CopyGalleryProviderPostAsync;
        _archivePage.OpenMediaExternallyAsync = OpenMediaFileExternallyAsync;
        _archivePage.FindSimilarMediaRequested = OpenSimilarPhotos;
        _archivePage.ManageSavedRatingsFromTagsAsync = ManageMediaRatingsAsync;
        _archivePage.IsArchiveFavorite = _session.IsFavorite;
        _archivePage.ArchiveFavoritesUnreadable = () => _session.FavoritesUnreadable;
        _archivePage.EffectiveArchiveFavorite = EffectiveArchiveFavorite;
        // The toggle is relative to the effective value (a pending write's target), the favourite keys write an explicit target.
        _archivePage.ToggleArchiveFavoriteAsync = entry => SetArchiveFavoriteAsync(entry, !EffectiveArchiveFavorite(entry));
        _archivePage.SetArchiveFavoriteAsync = SetArchiveFavoriteAsync;
        _archivePage.ResolveFavoriteAssets = _session.ResolveFavoriteAssetsAsync;
        _archivePage.RemoveFavoriteAsync = async entry =>
        {
            _archivePage.ClearFavoriteError(entry.Key);
            await _session.SetFavoriteAsync(entry, false);
            RefreshGalleryFavorite();
        };
        _archivePage.OpenFavoritesGallery = OpenFavoritesGalleryAsync;
        _archivePage.ArchiveLayoutPreference = _config.ArchiveThreadLayout;
        _archivePage.ReaderProjectionBudget = () => _config.ReaderProjectionMiB * 1048576L;
        _archivePage.ArchiveSplitPreference = _config.GetLayoutProfile(_config.WorkspaceMode).ArchiveSplitWidthOverride;
        _archivePage.ArchiveThreadListHiddenPreference = _config.ArchiveThreadListHidden;
        _archivePage.SaveThreadListHiddenAsync = hidden => _session.SaveViewPreferencesAsync(current => current.ArchiveThreadListHidden = hidden);
        _archivePage.SaveViewPreferencesAsync = (layout, split) =>
        {
            string mode = _config.WorkspaceMode;
            return _session.SaveViewPreferencesAsync(current =>
            {
                PresentationProfile profile = current.GetLayoutProfile(mode);
                profile.ArchiveThreadLayout = layout;
                profile.ArchiveSplitWidthOverride = split;
            });
        };
        _archivePage.OpenReaderRequested = OpenLargeReader;
        _archivePage.OpenPostLinkReader = (origin, thread) =>
        {
            if (_selectedPage != WorkspacePage.Archive || _largeReaderOpen) return false;
            OpenLargeReader(origin, new[] { thread });
            return _largeReaderOpen;
        };
        _archivePage.CloseReaderRequested = () => CloseLargeReader();
        _archivePage.MediaReturn = () => ReturnToMedia(restorePlace: true);
        _archivePage.GoToDownloadsRequested = GoToDownloads;
        // AP2 search carry-over: Archive (or the reader) -> Media file name search.
        _archivePage.SearchInMediaRequested = query =>
        {
            if (NavigateWorkspace(WorkspacePage.Media)) _mediaPage?.ReceiveCarriedSearch(query, Texts.T("nav.archive"));
        };
        _archivePage.OpenGallery = (id, key, origin) => OpenGalleryAsync(id, key, origin);
        _archivePage.OpenMediaGallery = (entries, start, origin) => OpenMediaGalleryAsync(entries, start, origin,
            threadMedia: _archivePage.ThreadMediaForGallery(entries));
        _archivePage.OpenResultsGallery = (query, workFilter, origin) => OpenSearchGalleryAsync(query, workFilter, origin);
        _archivePage.ArchiveTagFilterTagsPerListPreference = _config.ArchiveTagFilterTagsPerList;
        _archivePage.UrlTextExportLimitMiBPreference = _config.UrlTextExportLimitMiB;
        _archivePage.SlashTagSuggestionCountPreference = _config.SlashTagSuggestionCount;
        ApplyArchiveModePreferences();
        if (_galleryScrubHost != null) _archivePage.ScrubPreviewCache = _galleryScrubHost.Cache;
        else ConfigureGalleryScrubPreview();
        _archivePage.IsAvailable = WorkspaceEditorsAvailable;
        _archivePage.IsReadable = !_isClosing && _session.CatalogReadable;
        _archivePage.BindInspectorThreadFavorite(_inspectorThreadFavorite);
        ForwardStartupCapabilitiesTo(_archivePage);
        AttachArchiveReadingResume();
        AttachArchivePostBookmarks();
        AttachArchivePostFilters();
        AttachArchiveReaderGroups();
        AttachArchiveSelectionCommands();
        RegisterArchiveTagAndFilterCommands();
        RegisterArchiveMediaSidebarInfoCommands();
        _archivePage.ApplyToolbarLayouts();
        ArchivePageHost.Content = _archivePage;
        UpdateWorkspaceWindowTitle();
        RefreshHeaderForReader();
    }

    private void EnsureSettingsPage()
    {
        if (_isClosing || _settingsEditor != null) return;
        using var phase = PerformanceDiagnostics.Measure("shell.settings.ensure");
        using (PerformanceDiagnostics.Measure("shell.settings.construct"))
            _settingsEditor = new SettingsEditor(_config, ApplySettingsAsync, ForgetReadingPositionAsync,
                closeOnDiscard: false, applySettingsPublishesConfig: true);
        _settingsEditor.WindowMaterialDraftChanged += UpdateWindowMaterial;
        _settingsEditor.ConnectDownloadStorage(CreateDownloadStorageActions);
        _settingsEditor.SetBooruTabSources(_session.ActiveBooruServices.Select(source => source.Search));
        RefreshSettingsPostFilters();
        _settingsEditor.HeaderMonitorToggled += OnSettingsHeaderMonitorToggled;
        _settingsEditor.GetMarketplace = () => DesktopFeatureFlags.MarketplaceEnabled ? _session.Plugins?.Marketplace : null;
        _settingsEditor.Updates = _session.Updates;
        _settingsEditor.FolderSources = CreateFolderSourceServices();
        _settingsEditor.DanbooruUserAgent = _session.Plugins?.DanbooruUserAgent;
        if (_session.Plugins is not null || BooruAccountsForTests is not null)
            _settingsEditor.SetBooruAccountsSource(GetBooruAccounts, _session.Plugins?.LocalBooruAccounts);
        _settingsEditor.BusyChanged += OnSettingsBusyChanged;
        SyncEarlySettingsReadiness();
        ForwardStartupCapabilitiesTo(_settingsEditor);
        _settingsEditor.ApplyWorkView(_workViews.Current, viewChanged: true);
        _workViews.Changed += OnSettingsWorkViewChanged;
        using (PerformanceDiagnostics.Measure("shell.settings.attach"))
            SettingsPageHost.Content = _settingsEditor;
        DisposeStartupPlaceholder(WorkspacePage.Settings);
        RegisterSettingsCommands();
    }

    private void ActivateSettingsEditor()
    {
        if (_isClosing || _selectedPage != WorkspacePage.Settings || _settingsEditor is not { } editor) return;
        // The gallery may have changed its live View layout before Settings was built.
        editor.RefreshConfirmedGalleryFilmstrip(GalleryLayoutNow().View.Filmstrip != false);
        editor.RefreshVisibleBooruAccounts();
        using (PerformanceDiagnostics.Measure("shell.settings.focus"))
        {
            editor.RevealCurrentError();
            // A returning visit can retain a category in which the workspace chooser is hidden.
            if (editor.FindControl<ComboBox>("WorkspaceModeInput")?.Focus() != true)
                editor.FocusSearch();
        }
    }

    private void OnSettingsMenuItemClick(object? sender, RoutedEventArgs e)
    {
        // Deep links use NavigateWorkspace or SettingsEditor directly. Only the plain click
        // can delay mounting the editor until the feedback has reached the compositor.
        Compositor? compositor = _settingsEditor == null && IsVisible && WindowState != WindowState.Minimized
            && !ReaderHost.IsVisible ? ElementComposition.GetElementVisual(this)?.Compositor : null;
        if (!NavigateWorkspaceCore(WorkspacePage.Settings, activateArchive: true, openDisabledBooru: false,
                deferSettingsEditor: compositor != null)) return;
        RecordStartupInputAccepted(WorkspacePage.Settings);
        if (compositor == null || _cancelSettingsPageLoad != null
            || SettingsPageHost.Content is not StartupPagePlaceholder placeholder) return;

        OpenActions.Start(() => CompleteSettingsPageLoadAsync(placeholder, compositor), "settings.navigate");
    }

    private async Task CompleteSettingsPageLoadAsync(StartupPagePlaceholder placeholder, Compositor compositor)
    {
        using CancellationTokenSource load = new();
        Action cancel = load.Cancel;
        _cancelSettingsPageLoad = cancel;
        try
        {
            await placeholder.WaitForLoadingFrameAsync(compositor, load.Token);
            // Handle input that arrived while the loading line was rendering before
            // the editor's synchronous construction occupies the UI thread.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_cancelSettingsPageLoad, cancel) || _isClosing || _selectedPage != WorkspacePage.Settings) return;
                _cancelSettingsPageLoad = null;
                EnsureSettingsPage();
                if (SettingsPageHost.IsEffectivelyVisible && WindowState != WindowState.Minimized)
                    ActivateSettingsEditor();
            }, DispatcherPriority.Background, load.Token);
        }
        finally
        {
            if (ReferenceEquals(_cancelSettingsPageLoad, cancel)) _cancelSettingsPageLoad = null;
        }
    }

    private void CancelSettingsPageLoad()
    {
        Action? cancel = _cancelSettingsPageLoad;
        _cancelSettingsPageLoad = null;
        cancel?.Invoke();
    }

    private double? ReadSplitPreference(string key) =>
        _config.ColumnWidths.TryGetValue(key, out double value) ? value : null;

    private Task SaveSplitPreferenceAsync(string key, double? value)
    {
        if (_isClosing) return Task.CompletedTask;
        string mode = _config.WorkspaceMode;
        Dictionary<string, double> live = _config.GetLayoutProfile(mode).ColumnWidths;
        if (value is double stored) live[key] = stored;
        else live.Remove(key);
        return _session.SaveViewPreferencesAsync(config =>
        {
            Dictionary<string, double> saved = config.GetLayoutProfile(mode).ColumnWidths;
            if (value is double next) saved[key] = next;
            else saved.Remove(key);
        });
    }

    private void EnsureStatusPage()
    {
        if (_isClosing || _statusPage != null) return;
        _diagnosticsPage = new DiagnosticsPage(OpenDiagnosticWatch, async text =>
        {
            if (_isClosing) return;
            if (Clipboard == null) throw new InvalidOperationException("Clipboard is unavailable.");
            await Clipboard.SetTextAsync(text);
        }, _session.RequestCheckAsync, _session.CanRequestCheck);
        _diagnosticsPage.LoadDiagnosticLayout = view => _config.GetLayoutProfile(view.ToSetting());
        _diagnosticsPage.SaveDiagnosticLayoutAsync = (view, problems, collapsed) => _session.SaveViewPreferencesAsync(config =>
        {
            PresentationProfile profile = config.GetLayoutProfile(view.ToSetting());
            if (problems) profile.DiagnosticsProblemsCollapsed = collapsed;
            else profile.DiagnosticsActivityCollapsed = collapsed;
        });
        _diagnosticsPage.AttachSplitStore(ReadSplitPreference, SaveSplitPreferenceAsync);
        _diagnosticsPage.RetryMediaAsync = target => !_isClosing && target.Kind == DiagnosticTargetKind.Thread
            ? RetryMissingMediaWithTargetConfirmationAsync(target.WatchId) : System.Threading.Tasks.Task.FromResult(0);
        _diagnosticsPage.CanRetryMedia = target => !_isClosing && target.Kind == DiagnosticTargetKind.Thread
            && _session.CanRetryMissingMedia(target.WatchId);
        _diagnosticsPage.BulkRetryConfirmThreshold = () => _config.BulkRetryConfirmTargets;
        _diagnosticsPage.IsSessionPaused = () => _session.Projection.IsPaused;
        _diagnosticsPage.ConfirmBulkRetryAsync = ConfirmMassRetryAsync;
        _diagnosticsPage.CancelStorageCheckAsync = CancelStorageCheckAsync;
        _diagnosticsPage.ConfirmStorageAsync = ids => ConfirmStorageAsync(_session.Projection.View.Threads
            .Where(entry => ids.Contains(entry.WatchId)).Select(entry => entry.Snapshot.Url));
        _diagnosticsPage.AttachFeedback(_feedback);
        _diagnosticsPage.GetTargetWaitStates = _session.GetTargetWaitStates;
        _diagnosticsPage.CheckTargetsAsync = () => _session.CheckTargetsAsync();
        InitializeStatusPage();
        _statusPage!.AttachDiagnostics(_diagnosticsPage);
        _statusPage.SetStatisticsAvailable(StatisticsSegmentAvailable);
        _statusPage.SetPerformanceAvailable(PerformanceSegmentAvailable);
        ForwardStartupCapabilitiesTo(_statusPage);
        ForwardStartupCapabilitiesTo(_diagnosticsPage);
    }

    private void EnsureRulesPage()
    {
        if (_isClosing || _rulesPage != null) return;
        _rulesPage = new RulesPage(() => _session.TryGetConfirmedMediaRules()
            ?? throw new InvalidOperationException("Rules have not been loaded."), _session.SaveRulesAsync, deferInitialLoad: true);
        _rulesPage.GetSuggestionContexts = GetRuleSuggestionContexts;
        _rulesPage.AttachTemplateServices(() => _restoreCompleted ? _session.LoadRuleTemplatesAsync()
            : _session.LoadRuleTemplatesReadOnlyAsync(), _session.SaveRuleTemplatesAsync);
        _rulesPage.BusyChanged += OnSettingsBusyChanged;
        _rulesPage.ApplyWorkView(ConfiguredWorkView, viewChanged: true);
        if (CreatePluginManagementServices() is { } services) _rulesPage.AttachPluginServices(services);
        SyncEarlyRulesReadiness(CurrentStartupCapabilities);
        RulesPageHost.Content = _rulesPage;
        RegisterRuleTemplateCommands();
    }

    private void EnsureSourcesPage()
    {
        if (_isClosing || _sourcesPage != null) return;
        _sourcesPage = new SourcesPage(OpenDiagnosticWatch, source =>
        {
            if (NavigateWorkspace(WorkspacePage.Rules)) _rulesPage?.EditScope(Rules.MediaRuleScope.ForSource(source));
        }, sourceId => ShowStatus(StatusSegment.Diagnostics, sourceId), GoToDownloads, () => NavigateWorkspace(WorkspacePage.Downloads))
        {
            OpenBooruWatchers = source => OpenActions.Start(() => ShowBooruSourceWatchersAsync(source), "booru.source.watchers"),
            CanOpenBooruWatchers = () => HasLiveBooruWorkbench,
            GetWatchPreviewRows = () => _session.Config.SourcesWatchPreviewRows,
            // The media folders live in Settings › Storage and limits since 14.11.2026; a hint under the source list leads there.
            OpenMediaFolders = () => ShowSettingsAt(SettingsFieldId.MediaFolders)
        };
        _sourcesPage.AttachSplitStore(ReadSplitPreference, SaveSplitPreferenceAsync);
        _sourcesPage.BusyChanged += OnSettingsBusyChanged;
        _sourcesPage.ApplyWorkView(ConfiguredWorkView, viewChanged: true);
        SourcesPageHost.Content = _sourcesPage;
        InitializePluginPage();
        SyncEarlySourcesReadiness(CurrentStartupCapabilities);
        RegisterPluginCommands();
    }

    private (bool Readable, bool Plugins, bool Editable, string? Error)? _rulesReadiness;
    private (bool Readable, bool Plugins, bool Editable, bool Unreadable)? _sourcesReadiness;

    private void SyncEarlyRulesReadiness(StartupCapabilities capabilities)
    {
        if (_rulesPage == null) return;
        var state = (capabilities.RulesReadable, capabilities.PluginsReady, WorkspaceEditorsAvailable, _session.EarlyRulesLoadError);
        if (_rulesReadiness == state) return;
        _rulesReadiness = state;
        _rulesPage.SetEarlyState(state.RulesReadable, state.PluginsReady, state.WorkspaceEditorsAvailable, state.EarlyRulesLoadError);
    }

    private void SyncEarlySourcesReadiness(StartupCapabilities capabilities)
    {
        if (_sourcesPage == null) return;
        var state = (capabilities.RulesReadable, capabilities.PluginsReady, WorkspaceEditorsAvailable, _session.EarlyChanSourcesUnreadable);
        if (_sourcesReadiness == state) return;
        _sourcesReadiness = state;
        _sourcesPage.SetEarlySourcesState(state.RulesReadable, state.PluginsReady, state.WorkspaceEditorsAvailable, state.EarlyChanSourcesUnreadable);
    }

    private void ApplyArchiveModePreferences()
    {
        if (_archivePage == null) return;
        _archivePage.ArchiveColumnModePreference = _config.WorkspaceMode;
        _archivePage.ArchiveColumnWidthsPreference = _config.ColumnWidths;
        _archivePage.ArchiveColumnVisibilityPreference = _config.ColumnVisibility;
        _archivePage.ArchiveColumnOrderPreference = _config.ColumnOrder;
        _archivePage.MediaTilesPreference = _config.ArchiveMediaTiles;
        _archivePage.ArchiveLayoutPreference = _config.ArchiveThreadLayout;
        _archivePage.ArchiveSplitPreference = _config.GetLayoutProfile(_config.WorkspaceMode).ArchiveSplitWidthOverride;
        _archivePage.ApplyReaderTypography(_config.EffectiveReaderFontDip, _config.EffectiveReaderLineHeightPercent);
        _archivePage.ReaderLineHeightFactorPreference = _config.EffectiveReaderLineHeightFactor;
    }

    private static bool IsArchiveColumnKey(string key) =>
        key.StartsWith("ArchiveThreadTable.", StringComparison.Ordinal) ||
        key.StartsWith("ArchiveMediaGrid.", StringComparison.Ordinal);

    private void OnSettingsBusyChanged(object? sender, EventArgs e)
    {
        if (!_isClosing)
        {
            UpdateInteractionState();
            TryCompleteBooruUnavailableFallback();
        }
    }

    private void MountStartupPlaceholder(WorkspacePage page, ContentControl host)
    {
        if (_isClosing) return;
        StartupCapabilities capabilities = CurrentStartupCapabilities;
        if (!_startupPlaceholders.TryGetValue(page, out StartupPagePlaceholder? placeholder))
        {
            placeholder = new StartupPagePlaceholder(page, capabilities, () =>
            {
                if (ShowStatus(StatusSegment.Diagnostics)) RecordStartupInputAccepted(WorkspacePage.Status);
            });
            _startupPlaceholders[page] = placeholder;
        }
        else
        {
            placeholder.UpdateStartupCapabilities(capabilities);
        }
        if (!ReferenceEquals(host.Content, placeholder)) host.Content = placeholder;
    }

    private void DisposeStartupPlaceholder(WorkspacePage page)
    {
        if (page == WorkspacePage.Settings) CancelSettingsPageLoad();
        if (_startupPlaceholders.Remove(page, out StartupPagePlaceholder? placeholder))
            placeholder.Dispose();
    }

    private string TakeStartupBooruDraft() =>
        _startupPlaceholders.TryGetValue(WorkspacePage.Booru, out StartupPagePlaceholder? placeholder)
            ? placeholder.SearchDraftText
            : string.Empty;

    private void DisposeStartupPlaceholders()
    {
        CancelSettingsPageLoad();
        foreach (StartupPagePlaceholder placeholder in _startupPlaceholders.Values)
            placeholder.Dispose();
        _startupPlaceholders.Clear();
    }

    private void ApplyInitialWorkspacePage()
    {
        WorkspacePage initial = StartupPageAdmission.ResolveInitialPage(
            _config.LastWorkspacePage,
            _config.ShowBooruTools,
            _config.RestoreBooruSearchTabs,
            CanOpenBooru,
            openMediaFolderOverride: StartupMediaFolderTask != null);

        if (IsStartingInTrayNow())
        {
            _selectedPage = initial;
            _deferredInitialPageActivation = true;
            _mediaWorkspaceSelected = initial == WorkspacePage.Media;
            ApplyWorkspacePageHostVisibility(initial);
            UpdateWorkspaceWindowTitle();
            UpdatePageNavigation();
            return;
        }

        if (initial == WorkspacePage.Downloads) return;
        _restoringInitialWorkspacePage = true;
        try { NavigateWorkspaceCore(initial, activateArchive: true, openDisabledBooru: false); }
        finally { _restoringInitialWorkspacePage = false; }
    }

    private void ActivateDeferredInitialWorkspacePage()
    {
        if (!_deferredInitialPageActivation || _isClosing) return;
        _deferredInitialPageActivation = false;
        WorkspacePage page = _selectedPage;
        if (page == WorkspacePage.Downloads) return;
        _restoringInitialWorkspacePage = true;
        try { NavigateWorkspaceCore(page, activateArchive: true, openDisabledBooru: false); }
        finally { _restoringInitialWorkspacePage = false; }
    }

    private void ApplyWorkspacePageHostVisibility(WorkspacePage page)
    {
        WorkspaceBody.IsVisible = page == WorkspacePage.Downloads;
        SettingsPageHost.IsVisible = page == WorkspacePage.Settings;
        StatusPageHost.IsVisible = page == WorkspacePage.Status;
        RulesPageHost.IsVisible = page == WorkspacePage.Rules;
        ArchivePageHost.IsVisible = page == WorkspacePage.Archive;
        MediaPageHost.IsVisible = page == WorkspacePage.Media;
        BooruPageHost.IsVisible = page == WorkspacePage.Booru;
        SourcesPageHost.IsVisible = page == WorkspacePage.Sources;
        TaggingPageHost.IsVisible = page == WorkspacePage.Tagging;
        DownloadsNavigationButton.IsSelected = page == WorkspacePage.Downloads;
        SettingsNavigationButton.IsSelected = page == WorkspacePage.Settings;
        StatusNavigationButton.IsSelected = page == WorkspacePage.Status;
        RulesNavigationButton.IsSelected = page == WorkspacePage.Rules;
        ArchiveNavigationButton.IsSelected = page == WorkspacePage.Archive;
        MediaNavigationButton.IsSelected = page == WorkspacePage.Media;
        BooruNavigationButton.IsSelected = page == WorkspacePage.Booru;
        TaggingNavigationButton.IsSelected = page == WorkspacePage.Tagging;
        SourcesNavigationButton.IsSelected = page == WorkspacePage.Sources;
    }

    private void PromoteStartupPlaceholderIfNeeded()
    {
        if (_isClosing || _startedInTrayPending || ShellHiddenNow || _deferredInitialPageActivation) return;
        WorkspacePage page = _selectedPage;
        if (StartupPageAdmission.UsesStartupPlaceholder(page, CurrentStartupCapabilities, HasLiveBooruWorkbench)) return;

        switch (page)
        {
            case WorkspacePage.Rules when _rulesPage == null && RulesPageHost.Content is StartupPagePlaceholder:
                DisposeStartupPlaceholder(WorkspacePage.Rules);
                EnsureRulesPage();
                RecordLivePromoted("rules");
                break;
            case WorkspacePage.Media when _mediaPage == null && MediaPageHost.Content is StartupPagePlaceholder:
                DisposeStartupPlaceholder(WorkspacePage.Media);
                EnsureMediaPage();
                RememberMediaProjection();
                if (_mediaPage is { } media)
                {
                    bool rebuild = TakePendingLegacyMediaRebuild();
                    OpenActions.Start(() => media.ActivateAsync(rebuild: rebuild), "media.promote");
                }
                RecordLivePromoted("media");
                break;
            case WorkspacePage.Tagging when _taggingPage == null && TaggingPageHost.Content is StartupPagePlaceholder:
                DisposeStartupPlaceholder(WorkspacePage.Tagging);
                EnsureTaggingPage();
                ActivateTaggingPage();
                RecordLivePromoted("tagging");
                break;
            case WorkspacePage.Sources when _sourcesPage == null && SourcesPageHost.Content is StartupPagePlaceholder:
                DisposeStartupPlaceholder(WorkspacePage.Sources);
                EnsureSourcesPage();
                RefreshSourcesPage();
                SourcesPluginsFilter? pendingFilter = _pendingSourcesFilter;
                _pendingSourcesFilter = null;
                if (_sourcesPage is { } sources)
                    OpenActions.Start(() => pendingFilter is { } filter ? sources.ActivateAsync(filter) : sources.ActivateAsync(), "sources.promote");
                RecordLivePromoted("sources");
                break;
            case WorkspacePage.Booru when _booruPage == null && HasLiveBooruWorkbench && BooruPageHost.Content is StartupPagePlaceholder:
                if (EnsureBooruPage() && _booruPage is { } booru)
                {
                    BooruPageHost.IsVisible = true;
                    OpenActions.Start(booru.ActivateAsync, "booru.promote");
                    RequestBooruRepairRefresh();
                    RecordLivePromoted("booru");
                }
                break;
        }
    }

    private bool NavigateWorkspace(WorkspacePage page, bool activateArchive = true, SourcesPluginsFilter? sourcesFilter = null) =>
        NavigateWorkspaceCore(page, activateArchive, openDisabledBooru: false, sourcesFilter: sourcesFilter);

    private bool NavigateWorkspaceCore(WorkspacePage page, bool activateArchive, bool openDisabledBooru, bool preserveReader = false,
        SourcesPluginsFilter? sourcesFilter = null, bool deferSettingsEditor = false)
    {
        bool recoveryStatusRoute = page == WorkspacePage.Status && _session.Projection.View.State == DesktopSessionState.RecoveryFailed;
        if ((!CanSelectPage(page) && !(recoveryStatusRoute && !_isClosing && !_applyingPreferences && !HasBlockingProfileDecision))
            || WorkspaceCommandBusy) return false;
        if (page == WorkspacePage.Booru && !CanOpenBooru) return false;
        if (page == WorkspacePage.Settings && deferSettingsEditor && _cancelSettingsPageLoad != null) return true;
        _deferredInitialPageActivation = false;
        bool usePlaceholder = StartupPageAdmission.UsesStartupPlaceholder(page, CurrentStartupCapabilities, HasLiveBooruWorkbench);
        switch (page)
        {
            case WorkspacePage.Archive: EnsureArchivePage(); break;
            case WorkspacePage.Settings:
                if (deferSettingsEditor && _settingsEditor == null) MountStartupPlaceholder(page, SettingsPageHost);
                else EnsureSettingsPage();
                break;
            case WorkspacePage.Status: EnsureStatusPage(); break;
            case WorkspacePage.Rules:
                if (usePlaceholder) MountStartupPlaceholder(WorkspacePage.Rules, RulesPageHost);
                else { DisposeStartupPlaceholder(WorkspacePage.Rules); EnsureRulesPage(); }
                break;
            case WorkspacePage.Media:
                if (usePlaceholder) MountStartupPlaceholder(WorkspacePage.Media, MediaPageHost);
                else { DisposeStartupPlaceholder(WorkspacePage.Media); EnsureMediaPage(); }
                break;
            case WorkspacePage.Tagging:
                if (usePlaceholder) MountStartupPlaceholder(WorkspacePage.Tagging, TaggingPageHost);
                else { DisposeStartupPlaceholder(WorkspacePage.Tagging); EnsureTaggingPage(); }
                break;
            case WorkspacePage.Sources:
                if (usePlaceholder) MountStartupPlaceholder(WorkspacePage.Sources, SourcesPageHost);
                else { DisposeStartupPlaceholder(WorkspacePage.Sources); EnsureSourcesPage(); }
                break;
        }
        if (page == WorkspacePage.Booru && !EnsureBooruPage(openDisabledBooru)) return false;
        if (!preserveReader && page != WorkspacePage.Archive && LargeReaderHasMediaOrigin && _gallery == null)
        {
            if (_archivePage?.IsReaderDialogOpen == true) return false;
            CloseLargeReader(restoreOrigin: false);
        }
        if (!preserveReader && page != WorkspacePage.Settings && _readerSettingsVisit != null)
        {
            if (_gallerySuspended) CloseGallery(restoreOrigin: false);
            CloseLargeReader(restoreOrigin: false);
        }
        if (page != WorkspacePage.Archive) _archivePage?.CancelPendingGalleryOpen();
        if (page != WorkspacePage.Archive && !preserveReader && _readerSettingsVisit == null) ForgetMediaReturn();
        if (page != _selectedPage)
        {
            if (_selectedPage == WorkspacePage.Downloads && _workspaceInitialized) SaveInspectorPostPlacement();
            if (_selectedPage == WorkspacePage.Media)
            {
                _mediaPage?.RememberWorkspaceTileFocus();
                _mediaPage?.DismissTileHoverPreview();
            }
            if (_selectedPage == WorkspacePage.Booru) _booruPage?.View.DismissTileHoverPreview();
            ++_mediaPageNavigationRevision;
            _mediaPage?.InvalidateSharedMediaMenu();
            if (_selectedPage == WorkspacePage.Tagging)
            {
                ++_taggingPageVisit;
                _taggingPage?.LeaveWorkspace();
            }
        }
        ++_readingResumeNavigationRevision;
        if (page != WorkspacePage.Sources)
        {
            _pendingSourcesFilter = null;
            _pluginsPage?.Deactivate();
        }
        // Without a restored session only the diagnostics segment exists (the recovery-failure route).
        if (page != WorkspacePage.Status)
        {
            _statisticsPage?.Deactivate();
            _performancePage?.Deactivate();
        }
        if (page != WorkspacePage.Settings)
        {
            EndDownloadRecheckSettingsVisit();
            _settingsEditor?.EndSearchVisit();
        }
        if (_selectedPage == WorkspacePage.Rules && page != WorkspacePage.Rules) _rulesPage?.DeactivateRuleDecisions();
        _selectedPage = page;
        RememberLastWorkspacePage(page);
        UpdateMediaPerformancePhase();
        _mediaWorkspaceSelected = page == WorkspacePage.Media;
        UpdateNextCheckTimer();
        RefreshWatcherVisits();
        UpdateMediaFocusChrome(); // the media focus mode hides the shell's chrome on the Media page only
        WorkspaceBody.IsVisible = page == WorkspacePage.Downloads;
        if (page == WorkspacePage.Downloads) RefreshWorkspaceInspector();
        else if (_workspaceInitialized)
        {
            RefreshInspectorThreadInfo(null);
            ClearInspectorPreviews();
        }
        if (SettingsPageHost.IsVisible != (page == WorkspacePage.Settings))
        {
            SettingsPageHost.IsVisible = page == WorkspacePage.Settings;
            if (!SettingsPageHost.IsVisible)
            {
                if (SettingsPageHost.Content is StartupPagePlaceholder)
                {
                    SettingsPageHost.Content = null;
                    DisposeStartupPlaceholder(WorkspacePage.Settings);
                }
                _settingsEditor?.CloseWindowMaterialDemo();
            }
            UpdateWindowMaterial();
        }
        StatusPageHost.IsVisible = page == WorkspacePage.Status;
        RulesPageHost.IsVisible = page == WorkspacePage.Rules;
        ArchivePageHost.IsVisible = page == WorkspacePage.Archive;
        MediaPageHost.IsVisible = page == WorkspacePage.Media;
        BooruPageHost.IsVisible = page == WorkspacePage.Booru;
        SourcesPageHost.IsVisible = page == WorkspacePage.Sources;
        TaggingPageHost.IsVisible = page == WorkspacePage.Tagging;
        DownloadsNavigationButton.IsSelected = page == WorkspacePage.Downloads;
        SettingsNavigationButton.IsSelected = page == WorkspacePage.Settings;
        StatusNavigationButton.IsSelected = page == WorkspacePage.Status;
        RulesNavigationButton.IsSelected = page == WorkspacePage.Rules;
        ArchiveNavigationButton.IsSelected = page == WorkspacePage.Archive;
        MediaNavigationButton.IsSelected = page == WorkspacePage.Media;
        BooruNavigationButton.IsSelected = page == WorkspacePage.Booru;
        TaggingNavigationButton.IsSelected = page == WorkspacePage.Tagging;
        SourcesNavigationButton.IsSelected = page == WorkspacePage.Sources;
        UpdateWorkspaceWindowTitle();
        RefreshStartupPreview(); // The historical preview belongs to the Downloads page only.
        if (page == WorkspacePage.Archive) MarkArchiveBridgeHintSeen(); // reading has been found by another route
        UpdatePageNavigation();
        RefreshReadingResumePresentation();
        if (page == WorkspacePage.Sources) RefreshSourcesPage();
        if (page == WorkspacePage.Sources)
        {
            _pendingSourcesFilter = usePlaceholder ? sourcesFilter : null;
            if (_sourcesPage is { } sources && !usePlaceholder)
                OpenActions.Start(() => sourcesFilter is { } filter ? sources.ActivateAsync(filter) : sources.ActivateAsync(), "sources.navigate");
        }
        if (page != WorkspacePage.Status) { UpdateSpeedSamplingState(); UpdatePerformanceSamplingState(); RefreshStatusRates(); } // a page gives up its claim when left
        // The segment shown, its claim (statistics only), view, data and focus.
        if (page == WorkspacePage.Status) ActivateStatusSegment();
        if (page == WorkspacePage.Settings) ActivateSettingsEditor();
        if (page == WorkspacePage.Rules && _rulesPage != null)
        {
            _rulesPage.RefreshConfirmedRules();
            if (_session.PluginsReady || _restoreCompleted) _ = _rulesPage?.RefreshPluginFiltersAsync();
        }
        if (page == WorkspacePage.Archive && activateArchive)
        {
            _ = _archivePage?.ActivateAsync();
            _ = WarmArchiveIndexForListAsync();
        }
        if (page == WorkspacePage.Media && _mediaPage != null)
        {
            RememberMediaProjection();
            _ = _mediaPage?.ActivateAsync(rebuild: TakePendingLegacyMediaRebuild());
        }
        if (page == WorkspacePage.Booru && _booruPage != null) { _ = _booruPage?.ActivateAsync(); RequestBooruRepairRefresh(); }
        if (page == WorkspacePage.Tagging && _taggingPage != null) ActivateTaggingPage();
        if (_hasOpened && IsVisible && WindowState != WindowState.Minimized && !_startedInTrayPending)
            RecordStartupPageShown(page);
        return true;
    }

    private bool _measuringPageNavigation;
    private bool? _booruNavigationAvailable;
    /// <summary>How often the footer navigation was planned since the window opened (tests: one plan per footer change).</summary>
    internal int PageNavigationPlans { get; private set; }

    // The footer's separators: one trailing slot behind every page button (so the order of the children follows the footer layout only), shown
    // where the next shown button belongs to another group and behind the last one. The three XAML separators are the slots behind Booru,
    // Plugins and Status, the places they have in the default layout.
    private Dictionary<string, Border>? _footerSeparatorAfter;
    private string? _footerArrangement;

    /// <summary>The footer layout of this profile (Settings › Appearance › Footer).</summary>
    internal FooterLayout FooterLayout => _config.FooterLayout;

    /// <summary>
    /// Shows or hides one page's footer button and saves the choice (the small API for the hint "You use Booru - show it in the footer?").
    /// Booru additionally needs <c>Config.ShowBooruTools</c> ("Show Booru actions" in Settings, the master of the Booru page and the Danbooru
    /// tools): showing Booru here switches that on too, so the button the hint offers really appears. Downloads cannot be hidden.
    /// </summary>
    internal async Task SetFooterPageVisibleAsync(string pageId, bool visible)
    {
        if (_isClosing) return;
        string[] stored = FooterLayout.SetPageVisible(_config.FooterPages, pageId, visible);
        bool enableBooruActions = visible && FooterLayout.CommandId(pageId.Trim()) == "navigation.booru" && !_config.ShowBooruTools;
        if (stored.SequenceEqual(_config.FooterPages, StringComparer.Ordinal) && !enableBooruActions) return;
        try
        {
            await _session.SaveViewPreferencesAsync(current =>
            {
                current.FooterPages = stored;
                if (enableBooruActions) current.ShowBooruTools = true;
            });
            _config.FooterPages = stored;
            if (enableBooruActions) _config.ShowBooruTools = true;
            _settingsEditor?.RefreshConfirmedFooter();
            ApplyFooterLayout();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Could not save the footer layout.");
            ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(exception)), NotificationType.Error, operation: "preferences.footer");
        }
    }

    /// <summary>Follows the profile's footer layout: the digits (Ctrl/Cmd+1, 2, 3 ... follow the buttons shown in the work view from left to right), the button order and visibility.</summary>
    private void ApplyFooterLayout()
    {
        ApplyFooterNumbering(_config.FooterLayout, ConfiguredWorkView, CanOpenBooru);
        UpdatePageNavigation();
    }

    // The digits follow the layout. Publishing the unchanged bindings again rebuilds their snapshot with the new numbering, so tooltips, menus,
    // the shortcuts window and the router all see it at once.
    // The digits follow the layout AND the work view (the buttons effectively shown, FooterLayout.NumberingFor), never the window width.
    private static void ApplyFooterNumbering(FooterLayout layout, WorkView view, bool booruAvailable)
    {
        if (MainPageOrder.SetNumbering(layout.NumberingFor(view, id => id != "navigation.booru" || booruAvailable))) ShortcutService.Publish(ShortcutService.CurrentSection);
    }

    private Dictionary<string, Border> FooterSeparators()
    {
        if (_footerSeparatorAfter != null) return _footerSeparatorAfter;
        var map = new Dictionary<string, Border>(StringComparer.Ordinal)
        {
            ["navigation.booru"] = FooterSeparatorWork, ["navigation.sources"] = FooterSeparatorSetUp, ["navigation.status"] = FooterSeparatorObserve
        };
        foreach (string id in MainPageOrder.CommandIds)
        {
            if (map.ContainsKey(id)) continue;
            map[id] = new Border
            {
                Name = "FooterSeparatorAfter" + MainPageOrder.ControlStem(id), Width = 1, Height = 18, Margin = new Thickness(4, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsHitTestVisible = false, Focusable = false, IsVisible = false
            };
            map[id].Classes.Add("nav-separator");
            AutomationProperties.SetAccessibilityView(map[id], AccessibilityView.Raw);
        }
        return _footerSeparatorAfter = map;
    }

    // The order of the children is the footer order; it changes only when the layout does (never on a resize or a page change), so the
    // keyboard focus stays where it is. Every page button is a child, a hidden one is simply not visible.
    private void ArrangeFooterButtons(FooterLayout layout)
    {
        string key = string.Join('|', layout.Order);
        if (key == _footerArrangement) return;
        StackPanel panel = WorkspaceNavigationButtons;
        Dictionary<string, Border> separators = FooterSeparators();
        List<Control> desired = new();
        foreach (string id in layout.Order)
        {
            desired.Add(WorkspaceControl<Button>(MainPageOrder.ControlStem(id) + "NavigationButton"));
            desired.Add(separators[id]);
        }
        desired.Add(ToolsNavigationButton);
        desired.Add(SettingsNavigationButton);
        Control? focused = FocusManager?.GetFocusedElement() as Control;
        panel.Children.Clear();
        panel.Children.AddRange(desired);
        if (focused != null && desired.Contains(focused)) Dispatcher.UIThread.Post(() => { if (focused.IsEffectivelyVisible) focused.Focus(NavigationMethod.Tab); }, DispatcherPriority.Loaded);
        _footerArrangement = key;
    }

    /// <summary>
    /// The place the tool entries of the ⋯ menu (Continue reading, Post bookmarks, Tagging queue) insert themselves behind: the slot in front of
    /// Import files. The menu holds no page entries since F1 (the pages are reached through the footer and its More menu), so this replaces
    /// the former separator behind the page group.
    /// </summary>
    private void SetMoreMenuItemEnabled(string tag, bool enabled)
    {
        if (ToolsNavigationButton.Flyout is MenuFlyout menu)
            foreach (MenuItem item in menu.Items.OfType<MenuItem>().Where(item => item.Tag as string == tag)) item.IsEnabled = enabled;
    }

    private int MenuToolsAnchor => WorkspaceMenuItem.Items.IndexOf(ManualImportMenuItem) - 1;

    private void UpdatePageNavigation()
    {
        if (_measuringPageNavigation) return;
        PageNavigationPlans++;
        FooterLayout layout = _config.FooterLayout;
        ApplyFooterNumbering(layout, ConfiguredWorkView, CanOpenBooru);
        _booruNavigationAvailable = CanOpenBooru; // what this refresh builds the Booru button and More entry from (SyncBooruNavigation compares)
        _measuringPageNavigation = true;
        try
        {
            // Availability and the presentation switch remove the destination completely. If a
            // transition races the refresh while the page is active, leave for Downloads without
            // disposing the still-composed page (the toggle must preserve its draft).
            if (_selectedPage != WorkspacePage.Booru) _booruUnavailableNavigation.Clear();
            if (!_isClosing && _selectedPage == WorkspacePage.Booru && !CanOpenBooru)
            {
                _booruUnavailableNavigation.Request();
                TryCompleteBooruUnavailableFallback();
            }
            WorkView view = ConfiguredWorkView;
            Button downloads = DownloadsNavigationButton;
            Button settings = SettingsNavigationButton;
            WorkspaceNavigationTab tools = ToolsNavigationButton;
            StackPanel panel = WorkspaceNavigationButtons;
            Border footer = WorkspaceNavigation;
            ComboBox modes = WorkspaceModeComboBox;
            ArrangeFooterButtons(layout);
            Dictionary<string, Border> separatorAfter = FooterSeparators();
            // Footer order, the profile's layout (Downloads is always shown). A page the layout hides, a work view reduces or an unavailable
            // Booru has no button of its own; the first two are in More, the last is nowhere.
            var destinations = layout.Order
                .Select(id => (Id: id, Page: PageFor(id), Button: WorkspaceControl<WorkspaceNavigationTab>(MainPageOrder.ControlStem(id) + "NavigationButton"),
                    Tag: MainPageOrder.Tag(id), Available: id != "navigation.booru" || CanOpenBooru,
                    IsDownloads: id == "navigation.downloads")).ToArray();
            // Capture the actual focused menu destination before changing visibility:
            // hiding its presenter can clear FocusManager synchronously.
            Control? focusedBefore = FocusManager?.GetFocusedElement() as Control;
            Button? returnDestination = tools.Flyout is MenuFlyout openMenu && openMenu.IsOpen
                ? destinations.Where(destination => openMenu.Items.OfType<MenuItem>().Any(item =>
                    item.Tag as string == destination.Tag && (ReferenceEquals(item, focusedBefore)
                        || item.IsKeyboardFocusWithin))).Select(destination => destination.Button).FirstOrDefault()
                : null;
            // The setting can hide a button but never shows one a work view reduces (the policy is the upper bound). Media sits with Archive:
            // both are ordinary reading pages outside Barebones (WorkViewPolicy.Shell).
            bool[] direct = destinations.Select(destination => destination.Available && layout.ShowsDirectly(destination.Id, view)).ToArray();

            // Measure the localized labels instead of guessing a breakpoint. Hidden
            // destinations move into Tools exactly once, including in compact Advanced.
            CommandBindings.Apply(downloads, "navigation.downloads", iconWithLabel: true);
            CommandBindings.Apply(settings, "navigation.settings", iconWithLabel: true);
            CommandBindings.Apply(tools, "navigation.tools-menu", iconWithLabel: true);
            // Every page button starts each pass with icon and text (an earlier narrow pass may have left icons only).
            foreach (var destination in destinations.Where(destination => !destination.IsDownloads))
                CommandBindings.Apply(destination.Button, destination.Id, iconWithLabel: true);
            Size unconstrained = new(double.PositiveInfinity, double.PositiveInfinity);
            double Measure(Button button)
            {
                // ContentPresenter may still hold the previous command presentation
                // until layout runs. Measure the new content itself so compacting one
                // label immediately releases space for the remaining labeled actions.
                Control content = button.Content as Control ?? new TextBlock { Text = button.Content?.ToString() };
                TextElement.SetFontFamily(content, button.FontFamily);
                TextElement.SetFontSize(content, button.FontSize);
                TextElement.SetFontStyle(content, button.FontStyle);
                TextElement.SetFontWeight(content, button.FontWeight);
                TextElement.SetFontStretch(content, button.FontStretch);
                // A reused root can retain its cached size while a localized child
                // is already invalid. Visit the current children before deciding fit.
                content.InvalidateMeasure();
                content.Measure(unconstrained);
                return Math.Max(button.MinWidth, content.DesiredSize.Width
                    + button.Padding.Left + button.Padding.Right
                    + button.BorderThickness.Left + button.BorderThickness.Right);
            }
            double downloadsWidth = Measure(downloads);
            double settingsWidth = Measure(settings);
            double toolsWidth = Measure(tools);
            double[] destinationWidths = destinations.Select(destination => destination.IsDownloads ? 0 : Measure(destination.Button)).ToArray();
            // Footer groups (Downloads, Archive, Media, Tagging, Booru | Rules, Plugins | Status): a separator stands behind a shown button whose
            // next shown button belongs to another group, and behind the last shown one (before More and Settings). With the default layout
            // this is today's footer; with a layout of the person's own it follows the order they chose, so no two separators meet.
            int[] groups = destinations.Select(destination => MainPageOrder.Group(destination.Id)).ToArray();
            string[] destinationIds = destinations.Select(destination => destination.Id).ToArray();
            bool[] SeparatorFlags(bool[] visible) => MainPageOrder.FooterSeparatorFlags(destinationIds, visible);
            double separatorWidth = separatorAfter["navigation.status"].Width + separatorAfter["navigation.status"].Margin.Left + separatorAfter["navigation.status"].Margin.Right;
            double width = ClientSize.Width > 0 ? ClientSize.Width : Width;
            Grid layoutGrid = (Grid)panel.Parent!;
            double bandInner = width - footer.Padding.Left - footer.Padding.Right;
            modes.Measure(unconstrained);
            double available = Math.Max(0, bandInner - modes.DesiredSize.Width - layoutGrid.ColumnSpacing);
            // A page the layout or work view moved to More needs the More button; one that is unavailable does not.
            bool NeedsMore() => destinations.Where((destination, index) => destination.Available && !direct[index]).Any();
            // FooterFitPlanner measures both presentations before moving pages into More. The visible order is the user's order.
            static double IconOnlyWidth(Button button) => Math.Max(button.MinWidth, 16 + button.Padding.Left + button.Padding.Right
                + button.BorderThickness.Left + button.BorderThickness.Right);
            FooterFitButton[] fitPages = destinations.Select((destination, index) => new FooterFitButton(destination.Id,
                destination.IsDownloads ? downloadsWidth : destinationWidths[index], IconOnlyWidth(destination.Button), direct[index], destination.Available)).ToArray();
            FooterFitButton settingsFit = new("navigation.settings", settingsWidth, IconOnlyWidth(settings));
            FooterFitButton toolsFit = new("navigation.tools-menu", toolsWidth, IconOnlyWidth(tools));
            Func<bool[], int> separatorCount = flags => SeparatorFlags(flags).Count(flag => flag);
            FooterFitResult fit = FooterFitPlanner.Plan(available, panel.Spacing, separatorWidth, fitPages, "navigation.downloads",
                settingsFit, toolsFit, separatorCount, _config.FooterIconsOnly);
            for (int index = 0; index < destinations.Length; index++)
                if (fit.MovedToMore.Contains(destinations[index].Id)) direct[index] = false;
            foreach (var destination in destinations.Where(destination => !destination.IsDownloads))
                CommandBindings.Apply(destination.Button, destination.Id, iconOnly: fit.PagesIconOnly, iconWithLabel: !fit.PagesIconOnly);
            if (fit.SettingsIconOnly) CommandBindings.Apply(settings, "navigation.settings", iconOnly: true);
            if (fit.DownloadsIconOnly) CommandBindings.Apply(downloads, "navigation.downloads", iconOnly: true);
            if (fit.ToolsIconOnly) CommandBindings.Apply(tools, "navigation.tools-menu", iconOnly: true);

            bool hasOverflow = NeedsMore();
            tools.IsVisible = hasOverflow;
            string? currentOverflowId = null;
            for (int index = 0; index < destinations.Length; index++)
            {
                var destination = destinations[index];
                bool current = destination.Page == FooterSelectedPage;
                destination.Button.IsVisible = direct[index];
                if (current && destination.Available && !direct[index]) currentOverflowId = destination.Id;
            }
            tools.IsPageTab = currentOverflowId != null;
            tools.IsSelected = tools.IsPageTab;
            if (currentOverflowId is string overflowId)
            {
                void DescribeCurrentPage()
                {
                    string name = Texts.T("nav.more.currentPage", CommandCatalog.Label(overflowId));
                    ToolTip.SetTip(tools, name);
                    AutomationProperties.SetName(tools, name);
                    AutomationProperties.SetHelpText(tools, name);
                }
                DescribeCurrentPage();
                CommandBindings.ObservePresentation(tools, DescribeCurrentPage);
            }
            bool[] separatorFlags = SeparatorFlags(direct);
            for (int index = 0; index < destinations.Length; index++) separatorAfter[destinations[index].Id].IsVisible = separatorFlags[index];
            if (tools.Flyout is MenuFlyout flyout)
            {
                foreach (MenuItem item in flyout.Items.OfType<MenuItem>())
                {
                    int index = Array.FindIndex(destinations, destination => destination.Tag == item.Tag as string);
                    item.IsVisible = index >= 0 && destinations[index].Available && !direct[index];
                    bool current = item.IsVisible && destinations[index].Id == currentOverflowId;
                    // The checked indicator describes the committed page. Clicking an inactive row must not check it before navigation succeeds.
                    item.ToggleType = current ? MenuItemToggleType.Radio : MenuItemToggleType.None;
                    item.IsChecked = current;
                }
                // The flyout lists only the pages that left the footer, in the groups of the base order; its separators follow the same rule.
                bool GroupInFlyout(int group) => destinations.Where((destination, index) => groups[index] == group && destination.Available && !direct[index]).Any();
                int groupCount = MainPageOrder.Groups.Count;
                foreach (Separator separator in flyout.Items.OfType<Separator>())
                    if (separator.Tag is string tag && tag.StartsWith("nav.group-separator.", StringComparison.Ordinal)
                        && int.TryParse(tag["nav.group-separator.".Length..], out int boundary))
                        separator.IsVisible = GroupInFlyout(boundary) && Enumerable.Range(boundary + 1, groupCount - boundary - 1).Any(GroupInFlyout);
            }
            if (!hasOverflow) tools.Flyout?.Hide();
            tools.IsEnabled = HasSelectableMoreMenuItem();
            if (returnDestination is { IsVisible: true } target)
                Dispatcher.UIThread.Post(() =>
                {
                    object? current = FocusManager?.GetFocusedElement();
                    if (current != null && !ReferenceEquals(current, focusedBefore) && !ReferenceEquals(current, tools)) return;
                    if (target.IsEffectivelyVisible && target.IsEffectivelyEnabled
                        && target.Bounds.Width > 0 && target.Bounds.Height > 0
                        && ReferenceEquals(TopLevel.GetTopLevel(target), this))
                        target.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Loaded);
        }
        finally { _measuringPageNavigation = false; }
    }

    private void RefreshDiagnosticPage(DesktopSessionView? view = null)
    {
        // Navigation refreshes the page after selecting it, so hidden pages need
        // neither a snapshot nor a rebuilt presentation for background progress.
        // The Status page's line counts in both segments; the diagnostics table only while its segment is shown.
        if (_selectedPage != WorkspacePage.Status) return;
        DesktopSessionView current = view ?? _session.Projection.View;
        if (_galleryCoversWorkspace || (_sessionRowsApplying && current.State == DesktopSessionState.Ready))
        {
            _sessionDirtyWhileCovered = true;
            return;
        }
        DiagnosticsSnapshot? snapshot = RefreshStatusCounts(current);
        if (DiagnosticsSegmentShown)
        {
            _diagnosticsPage?.Refresh(current, !WorkspaceCommandBusy, snapshot);
            RefreshStorageConfirmation();
        }
    }

    private System.Collections.Generic.IEnumerable<MeowChan.Archive.ArchiveBoardIdentity> GetRuleSuggestionContexts()
    {
        // Enumerate passive session snapshots without keeping another watch-object cache.
        var view = _session.Projection.View;
        foreach (var item in view.Threads) yield return new(item.Snapshot.Id.Source, item.Snapshot.Id.Board);
        foreach (var item in view.Boards) yield return new(item.Snapshot.Id.Source, item.Snapshot.Id.Board);
        foreach (var item in _session.GetProviderDescriptors()) yield return new(item.SourceId, "");
    }

    private void RefreshSourcesPage(DesktopSessionView? view = null)
    {
        if (_selectedPage != WorkspacePage.Sources) return;
        if (_galleryCoversWorkspace || _sessionRowsApplying) { _sessionDirtyWhileCovered = true; return; }
        _sourcesPage?.Refresh(_session.GetProviderDescriptors(), view ?? _session.Projection.View,
            _restoreCompleted && !WorkspaceCommandBusy && !_importing);
    }

    private void OnSourcesNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (NavigateWorkspace(WorkspacePage.Sources)) RecordStartupInputAccepted(WorkspacePage.Sources);
    }

    private bool OpenDiagnosticWatch(DiagnosticTarget target)
    {
        if (_sessionRowsApplying || !DiagnosticsSnapshot.ContainsTarget(_session.Projection.View, target)) return false;
        if (target.Kind == DiagnosticTargetKind.Thread)
        {
            if (!_threadRows.TryGetValue(target.WatchId, out ThreadRow? row)) return false;
            if (!NavigateWorkspace(WorkspacePage.Downloads)) return false;
            DownloadsTabs.SelectedIndex = 0;
            ThreadsDataGrid.SelectedItem = row;
        }
        else
        {
            if (!_boardRows.TryGetValue(target.WatchId, out BoardRow? row)) return false;
            if (!NavigateWorkspace(WorkspacePage.Downloads)) return false;
            DownloadsTabs.SelectedIndex = 1;
            BoardsDataGrid.SelectedItem = row;
        }
        OpenWorkspaceDetails();
        return true;
    }

    private void OnMediaNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (NavigateWorkspace(WorkspacePage.Media)) RecordStartupInputAccepted(WorkspacePage.Media);
    }

    // The page is built on first use (EnsureTaggingPage), so the footer, More and ⋯ entries go through ShowTaggingPage.
    private void OnTaggingNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        ShowTaggingPage();
        if (_selectedPage == WorkspacePage.Tagging) RecordStartupInputAccepted(WorkspacePage.Tagging);
    }

    private void OnArchiveNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (LargeReaderHasMediaOrigin && _gallery == null)
        {
            if (!CanSelectPage(WorkspacePage.Archive) || _archivePage?.IsReaderDialogOpen == true) return;
            CloseLargeReader();
            ForgetMediaReturn();
            RecordStartupInputAccepted(WorkspacePage.Archive);
            return;
        }
        if (NavigateWorkspace(WorkspacePage.Archive)) RecordStartupInputAccepted(WorkspacePage.Archive);
    }

    private void OnRulesNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (NavigateWorkspace(WorkspacePage.Rules)) RecordStartupInputAccepted(WorkspacePage.Rules);
    }

    private void OnEditSelectionRules(object? sender, RoutedEventArgs e)
    {
        ResourceId? id = GetWorkspaceSelection() switch { ThreadRow thread => thread.Snapshot.Id, BoardRow board => board.Snapshot.Id, _ => null };
        if (id == null || !NavigateWorkspace(WorkspacePage.Rules)) return;
        _rulesPage?.EditScope(id.Thread == null ? Rules.MediaRuleScope.ForBoard(id.Source, id.Board)
            : Rules.MediaRuleScope.ForThread(id.Source, id.Board, id.Thread));
    }

    private async void OnCheckSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (!IsDownloadsWatcherTab) await CheckDownloadSelectionAsync(DownloadsTabs.SelectedIndex == 1, false);
    }

    private void DisposeWorkspacePages()
    {
        StopArchiveIndex();
        DisposeUpdates();
        DisposeMacMenu();
        _pluginsPage?.EndLifetime();
        _statisticsPage?.Dispose();
        _performancePage?.Dispose();
        _diagnosticsPage?.Dispose();
        DisposeStatusPage();
        if (_sourcesPage != null) { _sourcesPage.BusyChanged -= OnSettingsBusyChanged; _sourcesPage.EndLifetime(); }
        _archivePage?.EndLifetime();
        _mediaPage?.EndLifetime();
        _taggingPage?.Dispose();
        if (_rulesPage != null) { _rulesPage.BusyChanged -= OnSettingsBusyChanged; _rulesPage.EndLifetime(); }
        DisposeBooruPage();
        DisposeStartupPlaceholders();
        DisposeSettingsEditor();
    }

    private void OnSettingsHeaderMonitorToggled(bool show) =>
        ChooseHeaderGraph(show ? IoStatsDisplay.HeaderGraphShownAgain(_lastShownHeaderGraph) : IoStatsDisplay.HeaderGraphOff);

    private void OnSettingsWorkViewChanged(WorkView previous, WorkView current) =>
        _settingsEditor?.ApplyWorkView(current, viewChanged: true);

    private void DisposeSettingsEditor()
    {
        if (_settingsEditor == null) return;
        _settingsEditor.WindowMaterialDraftChanged -= UpdateWindowMaterial;
        _settingsEditor.BusyChanged -= OnSettingsBusyChanged;
        _settingsEditor.HeaderMonitorToggled -= OnSettingsHeaderMonitorToggled;
        _workViews.Changed -= OnSettingsWorkViewChanged;
        _settingsEditor.Dispose();
    }
}
