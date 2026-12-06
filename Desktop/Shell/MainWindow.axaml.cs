using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Theming;
using Avalonia.Styling;
using Avalonia.Media;
using Serilog;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace MeowChan;

public partial class MainWindow : Window
{
    private readonly Config _config;
    private readonly DesktopSessionHost _session;
    private readonly CoalescedUiUpdate _sessionRefresh;
    private readonly WindowNotificationManager _notificationManager;
    private readonly WindowNotificationManager _essentialNotificationManager;

    private readonly Dictionary<long, ThreadRow> _threadRows = new Dictionary<long, ThreadRow>();
    private readonly Dictionary<long, BoardRow> _boardRows = new Dictionary<long, BoardRow>();
    private readonly HashSet<string> _knownWarnings = new HashSet<string>(StringComparer.Ordinal);
    private readonly Task _restoreTask;
    private TrayIcon? _trayIcon;
    private IDisposable? _trayLogo;
    private TrayIcons? _applicationTrayIcons;
    private NativeMenuItem? _clipboardMenuItem;
    // The last clean clipboard import from the tray, kept as raw counts so it re-renders in the current language.
    private TrayMenuModel.TrayClipboardResult? _trayClipboardOutcome;
    // P-083: one held session-bus connection with owner-change signals and a rare control probe while hidden.
    private LinuxTrayHostMonitor? _trayHost;
    private CancellationTokenSource? _trayHostLifetime = new();
    private int _trayMinimizeRequest;
    private bool _hasOpened;
    private ThemeOverridesApplyResult? _startupThemeColors;
    private bool _restoreCompleted;
    private bool _isClosing;
    private bool _shutdownRunning;
    private bool _allowClose;
    private bool _importing;
    private bool _applyingPreferences;
    private NativeMenuItem? _trayOpenItem;
    private NativeMenuItem? _trayFolderItem;
    private NativeMenuItem? _trayExitItem;
    private NativeMenuItem? _trayPauseItem;
    private NativeMenuItem? _trayUpdateItem;
    private string _trayUpdateKey = string.Empty;
    private bool? _trayPauseIconPaused;
    private IPlatformSettings? _trayPlatformSettings;
    private readonly Dictionary<string, Bitmap> _trayMenuIcons = new Dictionary<string, Bitmap>();
    private readonly List<AdmissionFeedback> _admissionResults = new List<AdmissionFeedback>();

    private sealed record AdmissionFeedback(string Url, AdmissionStatus? Status, string? Error, bool Skipped = false, long? WatchId = null);

    public ObservableCollection<ThreadRow> UrlList { get; } = new ObservableCollection<ThreadRow>();
    public ObservableCollection<BoardRow> BoardsList { get; } = new ObservableCollection<BoardRow>();

    public MainWindow() : this(null) { }

    internal MainWindow(DesktopSessionHost? session) : this(session, static () => new DesktopSessionHost()) { }

    internal static MainWindow CreateWithSessionFactory(Func<DesktopSessionHost> createSession) => new(null, createSession);

    private MainWindow(DesktopSessionHost? session, Func<DesktopSessionHost> createSession)
    {
        RecordStartupTiming(StartupTimingPoint.ConstructorBegin);
        // The quick tag popover swallows the repeats of the key that opened it (R held a little long), so it must know which keys are down.
        MeowChan.Desktop.Controls.QuickTagPopover.TrackHeldKeys();
        try
        {
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.xaml")) InitializeComponent();
            InitializeGlyphIcons();
        }
        catch
        {
            // A supplied session is already owned by this window, including a failed view construction.
            session?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
        _session = session ?? createSession();
        _config = _session.Config;
        _playbackGate = new PlaybackArbitrationGate { VideoDecoding = _session.VideoDecoding };
        try
        {
            InitializeStartupWindowSize();
            AttachStartupTiming();
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.texts-init")) Texts.Initialize(Path.Combine(_session.ProfileDirectory, "LanguagePacks"));
            Texts.SetLanguage(_config.Language);
            if (Application.Current != null)
            {
                if (ThemeRuntime.TryApplyConfiguration(_config, out _startupThemeColors))
                    Application.Current.RequestedThemeVariant = ThemePreference.Variant(_config);
            }
            MeowChan.Desktop.Motion.MotionPolicy.SetSetting(_config.Animations);
            SyncMediaAccentSettings();
            MeowChan.Desktop.Motion.MotionPolicy.SetDisableEffectsOnBatteryOrRdp(_config.DisableEffectsOnBatteryOrRdp);
            MeowChan.Desktop.Theming.DesignEffectsPolicy.SetSettings(_config.ElevationAndFocusGlow, _config.DisableEffectsOnBatteryOrRdp);
            // Before the first logo is decoded, so the header, the window and the tray start with the stored mascot.
            MascotStore.Bind(_session.ProfileDirectory, _config.MascotMode);
            // After the saved theme, so the first logo decoded is the one shown. The header has one
            // theme-appropriate cat; the About window owns the documentation/credits pair.
            AttachThemeStudioLive();
            ThemeLogo.Follow(this);
            ThemeLogo.Follow(WorkspaceLogo, variant => WorkspaceLogo.Source = ThemeLogo.BitmapFor(variant), owner: this);
            ThemeLogo.FollowVisibility(WorkspaceLogo, owner: this);
            // Progress-only changes are spaced (first comparison variant of PF-03: 100 ms, background priority);
            // lifecycle, pause, warnings, watch-set and failure changes use RequestImmediate.
            _sessionRefresh = new CoalescedUiUpdate(RefreshSession, SessionProgressIntervalForTests);
            _session.ProjectionPublished += OnSessionChanged;
            _session.ThreadDownloadsCompleted += OnThreadDownloadsCompleted;
            _session.StartupPreviewChanged += OnStartupPreviewChanged;
            _session.CatalogReadableChanged += OnCatalogReadableChanged;
            DataContext = this;
            Activated += OnGalleryActivationChanged;
            Deactivated += OnGalleryActivationChanged;

            // The Add button is wired once in XAML. Enter uses that same action.
            UrlInput.AddHandler(KeyDownEvent,
                OnUrlInputKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            SettingsMenuItem.Click += OnSettingsMenuItemClick;
            AboutMenuItem.Click += OnAboutMenuItemClick;
            ExitMenuItem.Click += async (sender, e) => await CloseApplicationAsync();
            ThreadsDataGrid.AddHandler(PointerPressedEvent,
                OnThreadPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            BoardsDataGrid.AddHandler(PointerPressedEvent,
                OnBoardPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyDownEvent, OnKeyDown, handledEventsToo: true);

            _notificationManager = new WindowNotificationManager(this)
            {
                Position = NotificationPosition.TopRight,
                Margin = new Thickness(0, WorkspaceMetrics.TitleBarHeight, 0, 0),
                MaxItems = 3
            };
            // Watch-removal Undo is the only way back. Keep every live batch until its own
            // expiry or explicit close, in a separate corner so ordinary toasts cannot cover it.
            _essentialNotificationManager = new WindowNotificationManager(this)
            {
                Position = NotificationPosition.BottomRight,
                MaxItems = int.MaxValue
            };
            InitializeSystemNotifications();
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.pages")) InitializeWorkspacePages();
            InitializeReaderGroups(); // URSA-12 shared initialization hunk.
            InitializeDownloadsIntake();
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.workspace")) InitializeWorkspace();
            RegisterReadingResumeCommand();
            RegisterManualImportCommand();
            RegisterWhatsNewCommand();
            InitializeProfileMenu();
            ArrangeHeaderMenu(); // every part has inserted its entry by now: group them (Reading, Collection, App)
            RegisterReaderGroupCommands();
            RegisterPostBookmarkCommands();
            RegisterTagQueueCommands();
            RegisterTagAndFilterCommands();
            RegisterMediaSidebarInfoCommands();
            WireWorkspaceCommands();
            InitializeSelectionCommands();
            InitializeStatusColumnRedundancy();
            InitializeHeaderStatistics();
            Texts.Changed += OnLanguageChanged;
            RecordStartupTiming(StartupTimingPoint.TrayBegin);
            try { using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.tray")) SetupTrayIcon(); }
            finally { RecordStartupTiming(StartupTimingPoint.TrayEnd); }
            InitializeClipboardMonitor();
            InitializeUrlDrop();
            InitializeHiddenShell();
            Opened += OnMainWindowOpened;
            UpdateInteractionState();
            UpdateWindowMaterial();
            _restoreTask = RestoreSessionAsync();
            WindowsShellBorderColor.Apply(this, _config);
            RecordStartupTiming(StartupTimingPoint.ConstructorEnd);
        }
        catch
        {
            try
            {
                DetachStartupTiming();
                ReleaseWindowMaterial();
                Texts.Changed -= OnLanguageChanged;
                _session.ProjectionPublished -= OnSessionChanged;
                _session.ThreadDownloadsCompleted -= OnThreadDownloadsCompleted;
                _session.SetDownloadCompletionTracking(false);
                DisposeHiddenShell();
                ThemeRuntime.StopFollowingSystemAccent();
                DisposeSystemNotifications();
                _session.StartupPreviewChanged -= OnStartupPreviewChanged;
                _session.CatalogReadableChanged -= OnCatalogReadableChanged;
                DisposeWorkspace();
                DisposeWorkspacePages();
                _sessionRefresh?.Dispose();
                StopClipboardMonitor();
                DisposeTrayIcon();
            }
            finally { _session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            throw;
        }
    }

    private readonly TaskCompletionSource _mainWindowOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The startup recovery decision is modal over the shell, so it waits until the shell is shown.
    private async Task<bool> DecideInterruptedTransfersAsync(IReadOnlyList<MeowChan.Archive.InterruptedNativeMediaOperation> operations)
    {
        await _mainWindowOpened.Task;
        if (_isClosing) return false;
        EnsureVisibleForStartupDialog();
        InterruptedTransfersDialog dialog = new(operations);
        InterruptedTransfersDialogForTests = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(InterruptedTransfersDialogForTests, dialog))
                InterruptedTransfersDialogForTests = null;
        };
        _ = dialog.ShowDialog(this);
        return await dialog.Decision;
    }

    internal InterruptedTransfersDialog? InterruptedTransfersDialogForTests { get; private set; }

    private void OnMainWindowOpened(object? sender, EventArgs e)
    {
        RecordStartupTiming(StartupTimingPoint.Opened);
        Opened -= OnMainWindowOpened;
        _hasOpened = true;
        UpdateShellHidden();
        UpdateSpeedSamplingState();
        _mainWindowOpened.TrySetResult();
        PlatformSummary.LogOnce(this);
        RefreshClipboardMonitor();
        TryOfferFirstRunSetup();
        RestoreWindowPreferences();
        BeginStartupWindowFit();
        CompleteStartInTrayAfterOpen();
        // The localized sentence names file names only; the technical detail stays in the log (Config.LoadWarning).
        if (_config.LocalizedLoadWarning() is { } loadWarning)
        {
            ShowNotification(Texts.T("notification.settings"), loadWarning, NotificationType.Warning, operation: "config.load");
        }
        if (_session.VideoDecoding.TakeRecoveryNotice())
            ShowNotification(Texts.T("settings.videoDecoding.label"), Texts.T("video.decoding.recovered"),
                NotificationType.Warning, operation: "video.decoding.recovery");
        // The marker is consumed here, so the previous crash is reported exactly once.
        if (StartupCrashMarker.TryConsume(DesktopLog.Directory))
        {
            string? logDir = DesktopLog.Directory;
            FeedbackToastAction[] crashActions = string.IsNullOrWhiteSpace(logDir)
                ? Array.Empty<FeedbackToastAction>()
                : [new FeedbackToastAction(Texts.T("crashLog.action.openFolder"),
                    () => OpenActions.RunAsync(() => OpenLogDirectoryForCrashNoticeAsync(logDir), "shell.crashNotice.openLogFolder"))];
            ShowActionNotification(Texts.T("crashLog.notice.title"), Texts.T("crashLog.notice.message"),
                NotificationType.Warning, crashActions, operation: "app.crashRecovery");
        }
        NotifyThemeContrastFallback(_startupThemeColors);
        _startupThemeColors = null;

        if (SessionHost.ProfileBackupDeferred)
            ShowNotification(Texts.T("profile.backup.title"), Texts.T("profile.backup.startupFailed"),
                NotificationType.Warning, operation: "profile.backup.startup");

        if (SessionHost.OfferProfileReturnAtStartup && !SessionHost.LegacyProfileSourceChanged)
            ShowNotification(ProfileUpgradeCatalog.MigratedTitle, ProfileUpgradeCatalog.MigratedMessage,
                NotificationType.Information, operation: "profile.upgrade.completed");

        if (SessionHost.UpgradeMediaLinksSkipped > 0)
            ShowNotification(ProfileUpgradeCatalog.UpgradeTitle, ProfileUpgradeCatalog.MediaLinksSkipped(SessionHost.UpgradeMediaLinksSkipped),
                NotificationType.Warning, operation: "profile.upgrade.mediaLinks");

        if (EffectiveShortcutBindings.Build(_config.ShortcutBindings).Issues.Any(EffectiveShortcutBindings.NeedsStartupWarning))
            ShowNotification(Texts.T("shortcuts.title"), Texts.T("shortcuts.warning"), NotificationType.Warning);

        foreach (string warning in Texts.Warnings)
        {
            ShowNotification(Texts.T("notification.settings"), warning, NotificationType.Warning, operation: "localization.load");
        }

        while (_startupNotifications.TryDequeue(out PendingFeedback? notification))
        {
            RenderNotification(notification);
        }
    }

    private async Task OpenLogDirectoryForCrashNoticeAsync(string logDirectory)
    {
        try { await ExternalLauncher.OpenAsync(logDirectory); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Warning(error, "Could not open the log folder from the crash notice.");
            ShowNotification(Texts.T("notification.error"), Texts.T("location.openFailed"), NotificationType.Error,
                operation: "app.crashRecovery.openFolder");
        }
    }

    internal static TimeSpan SessionProgressIntervalForTests { get; set; } = TimeSpan.FromMilliseconds(100);
    private DesktopSessionProjection? _lastNotifiedProjection;

    private void OnSessionChanged()
    {
        DesktopSessionProjection current = _session.Projection;
        DesktopSessionProjection? previous = System.Threading.Interlocked.Exchange(ref _lastNotifiedProjection, current);
        if (previous == null || DesktopSessionProjection.RequiresPrompt(previous, current)) _sessionRefresh.RequestImmediate();
        else _sessionRefresh.Request();
    }

    // Starting only: a failed or closing session keeps its existing, narrower navigation.
    private bool EarlyPageChoice => !_restoreCompleted && !_isClosing && !_applyingPreferences && !WorkspaceCommandBusy
        && _session.State == DesktopSessionState.Starting;
    private static bool IsEarlyPage(WorkspacePage page) =>
        page is WorkspacePage.Downloads or WorkspacePage.Archive or WorkspacePage.Settings;

    private bool WorkspaceEditorsAvailable => _restoreCompleted && !_isClosing && !_applyingPreferences;

    private void UpdateInteractionState()
    {
        RefreshStartupPreview();
        RefreshClipboardMonitor();
        bool ready = WorkspaceEditorsAvailable;
        bool navigationReady = ready && !WorkspaceCommandBusy;
        // Choosing a page is not engine readiness. While the session is still being prepared the pages that
        // need neither plugins nor the registry can already be chosen; their own actions stay gated.
        bool earlyPages = navigationReady || EarlyPageChoice;
        UpdatePauseControls(ready && !WorkspaceEditorBusy);
        RefreshTray();
        if (_postBookmarksMenu != null) _postBookmarksMenu.IsEnabled = navigationReady;

        if (_settingsEditor != null) _settingsEditor.IsAvailable = ready;
        if (_rulesPage != null) _rulesPage.IsAvailable = ready;
        if (_archivePage != null)
        {
            _archivePage.IsAvailable = ready;
            _archivePage.IsReadable = !_isClosing && _session.CatalogReadable;
        }
        AddUrlButton.IsEnabled = ready && !_importing;
        UpdateIntakeSettingsAvailability();
        ThreadsEmptyImportButton.IsEnabled = ready && !_importing;
        BoardsEmptyImportButton.IsEnabled = ready && !_importing;
        UrlInput.IsEnabled = ready;
        SettingsMenuItem.IsEnabled = earlyPages;
        DownloadsNavigationButton.IsEnabled = earlyPages;
        SettingsNavigationButton.IsEnabled = earlyPages;
        ArchiveNavigationButton.IsEnabled = earlyPages;
        // Media reads the catalog and media folders like Archive, but its index build waits for a ready session.
        MediaNavigationButton.IsEnabled = navigationReady;
        BooruNavigationButton.IsEnabled = navigationReady && CanOpenBooru;
        // The tagging page needs a ready session like the queue it shows; ShowTaggingPage also refuses while a reader or gallery is open.
        TaggingNavigationButton.IsEnabled = navigationReady && _session.State == DesktopSessionState.Ready;
        if (_mediaPage != null) _mediaPage.IsAvailable = ready;
        RulesNavigationButton.IsEnabled = navigationReady;
        SourcesNavigationButton.IsEnabled = navigationReady;
        RefreshReadingResumeState();
        // The pages' entries of the footer's More menu (the ⋯ menu holds none): they follow their footer buttons.
        SetMoreMenuItemEnabled("nav.sources", navigationReady);
        SetMoreMenuItemEnabled("nav.archive", earlyPages);
        SetMoreMenuItemEnabled("nav.media", navigationReady);
        SetMoreMenuItemEnabled("nav.tagging", TaggingNavigationButton.IsEnabled && CanShowTaggingPage);
        SetMoreMenuItemEnabled("nav.booru", BooruNavigationButton.IsEnabled);
        RefreshReaderGroupsEntry(); // URSA-12 shared session-readiness refresh.
        SetMoreMenuItemEnabled("nav.rules", navigationReady);
        bool diagnosticsReady = !WorkspaceCommandBusy
            && (_restoreCompleted || _session.Projection.View.State == DesktopSessionState.RecoveryFailed);
        // Status opens after a failed recovery too (its Diagnostics segment); its Statistics segment waits for the restore.
        StatusNavigationButton.IsEnabled = diagnosticsReady;
        ToolsNavigationButton.IsEnabled = diagnosticsReady;
        SetMoreMenuItemEnabled("nav.status", diagnosticsReady);
        _statusPage?.SetStatisticsAvailable(StatisticsSegmentAvailable);
        _statusPage?.SetPerformanceAvailable(PerformanceSegmentAvailable);
        if (_clipboardMenuItem != null)
        {
            _clipboardMenuItem.IsEnabled = navigationReady && !_importing;
        }
        WorkspaceModeComboBox.IsEnabled = navigationReady;
        ThemeToggleButton.IsEnabled = navigationReady;
        RefreshWorkViewMenu();
        RefreshDiagnosticPage();
        RefreshSourcesPage();
        RefreshWorkspace();
    }

    private bool _sessionRowsApplying;
    private bool _rowSlicePosted;
    private DesktopSessionProjection? _applyingSessionProjection;
    private DesktopSessionProjection? _pendingSessionProjection;
    private DesktopSessionProjection? _appliedSessionProjection;
    private IncrementalRowReconciliation<long, DesktopThreadEntry, ThreadRow>? _threadReconciliation;
    private IncrementalRowReconciliation<long, DesktopBoardEntry, BoardRow>? _boardReconciliation;
    private TaskCompletionSource? _sessionRowsApplied;
    private IReadOnlyList<LanguageInfo>? _appliedRowLanguages;
    private IReadOnlyList<LanguageInfo>? _applyingRowLanguages;
    internal bool SessionRowsApplying => _sessionRowsApplying;

    private Task AwaitSessionRowsAsync() => _sessionRowsApplied?.Task ?? Task.CompletedTask;

    private void RefreshSession()
    {
        if (_isClosing) return;
        RefreshStartupPreview();
        DesktopSessionProjection projection = _session.Projection;
        if (MeowChan.Diagnostics.PerformanceDiagnostics.Enabled)
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("ui.session.age-us", "observed",
                epoch: projection.Epoch, revision: projection.Version,
                value: (long)System.Diagnostics.Stopwatch.GetElapsedTime(projection.CapturedAtTimestamp).TotalMicroseconds);
        UpdatePauseControls(_restoreCompleted && !WorkspaceEditorBusy);
        _booruPage?.View.SetWatcherSessionPaused(projection.IsPaused);
        RefreshTray();
        NotifyNewWarnings(projection.View);
        RefreshDownloadTargetWaitBanner(projection.TargetWaitStates);
        SyncCompletedThreadsEpoch(projection);
        // P-008: hidden in the tray or minimized only the tray and urgent notices stay current; restore applies once.
        if (DeferSessionWhileHidden()) return;
        NotifyCompletedThreads(projection);
        RefreshWorkspaceStatusText();
        if (_galleryCoversWorkspace)
        {
            _sessionDirtyWhileCovered = true;
            _pendingSessionProjection = projection;
            return;
        }
        if (_sessionRowsApplying)
        {
            if (_applyingSessionProjection!.Version != projection.Version || _applyingSessionProjection.Epoch != projection.Epoch
                || _applyingDownloadSearchRevision != _downloadSearchQueryRevision || !ReferenceEquals(_applyingRowLanguages, Texts.Languages))
                _pendingSessionProjection = projection;
            PostSessionRowSlice();
            return;
        }
        // Pure presentation invalidations (language, navigation and uncovering) still refresh a complete frame.
        if (_appliedSessionProjection?.Epoch == projection.Epoch && _appliedSessionProjection.Version == projection.Version
            && !DownloadSearchNeedsReconciliation && ReferenceEquals(_appliedRowLanguages, Texts.Languages))
        {
            RefreshWorkspace(); RefreshDiagnosticPage(projection.View); RefreshSourcesPage(projection.View);
            return;
        }
        _pendingSessionProjection = null;
        SessionRowFramesBegun++;
        try { BeginSessionRows(projection); }
        catch (Exception error)
        {
            AbandonSessionRows();
            if (!UnhandledErrors.TryRecover(error, "session.rows")) throw;
            return;
        }
        ContinueSessionRows();
    }

    private const int MaxAbandonedRowFrameRetries = 3;
    private int _abandonedRowFramesInARow;

    // A failing frame (a row that cannot be built or updated) must not keep _sessionRowsApplying set: every row command
    // (RowCommandBusy) and every list click guarded by it would stay a silent no-op for the rest of the session. The frame is
    // dropped and the next projection rebuilds the rows from scratch.
    private void AbandonSessionRows()
    {
        _applyingSessionProjection = null;
        _appliedSessionProjection = null;
        _threadReconciliation = null; _boardReconciliation = null;
        _sessionRowsApplying = false;
        _sessionRowsApplied?.TrySetResult();
        _sessionRowsApplied = null;
        if (_isClosing) return;
        // Nothing else asks for the next frame: an idle session would keep the half-applied lists until the next engine event.
        // The newest projection is read again by that frame, so the pending one is consumed. A frame that keeps failing is retried a few
        // times only (a deterministic failure must not spin the UI thread); the next engine event starts a fresh frame anyway.
        _pendingSessionProjection = null;
        if (++_abandonedRowFramesInARow <= MaxAbandonedRowFrameRetries) _sessionRefresh.RequestImmediate();
        try { RefreshClipboardMonitor(); RefreshWorkspace(); }
        catch (Exception error) { Log.Warning(error, "The download lists could not be refreshed after a failed row update."); }
    }

    private void BeginSessionRows(DesktopSessionProjection projection)
    {
        _sessionRowsApplying = true;
        _sessionRowsApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _applyingSessionProjection = projection;
        _applyingRowLanguages = Texts.Languages;
        CaptureDownloadSearchInput();
        _threadReconciliation = new(projection.View.Threads, _threadRows, UrlList,
            entry => entry.WatchId, row => row.WatchId,
            entry => { ThreadRow row = new(entry); row.SetPaused(projection.IsPaused); row.StatusColumnVisible = _statusColumnVisible; return row; },
            (row, entry) => { row.UpdateSnapshot(entry); row.SetPaused(projection.IsPaused); },
            row => { _threadFilterExclusions.Remove(row.WatchId); row.Dispose(); },
            projection.Epoch, projection.Version);
        _boardReconciliation = new(projection.View.Boards, _boardRows, BoardsList,
            entry => entry.WatchId, row => row.WatchId, entry => new BoardRow(entry),
            (row, entry) => row.UpdateSnapshot(entry),
            row => { _boardFilterExclusions.Remove(row.WatchId); row.Dispose(); }, projection.Epoch, projection.Version);
        // Existing selection and focus stay owned by the grids; commands/filter/inspector cannot consume a partial frame.
        RefreshClipboardMonitor();
    }

    private void PostSessionRowSlice()
    {
        if (_rowSlicePosted || _isClosing || _galleryCoversWorkspace) return;
        _rowSlicePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rowSlicePosted = false;
            ContinueSessionRows();
        }, DispatcherPriority.Background);
    }

    private void ContinueSessionRows()
    {
        if (_isClosing || !_sessionRowsApplying) return;
        try { ContinueSessionRowsCore(); }
        catch (Exception error)
        {
            AbandonSessionRows();
            if (!UnhandledErrors.TryRecover(error, "session.rows")) throw;
        }
    }

    private void ContinueSessionRowsCore()
    {
        if (_galleryCoversWorkspace) { _sessionDirtyWhileCovered = true; return; }
        // Exactly one bounded plan step per callback, including filtering/reorder after both source plans.
        if (!_threadReconciliation!.IsCompleted)
        {
            _threadReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); PostSessionRowSlice(); return;
        }
        if (!_boardReconciliation!.IsCompleted)
        {
            _boardReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); PostSessionRowSlice(); return;
        }
        if (!StepDownloadSearch(_applyingSessionProjection!)) { PostSessionRowSlice(); return; }

        DesktopSessionProjection complete = _applyingSessionProjection!;
        _appliedSessionProjection = complete;
        _appliedRowLanguages = _applyingRowLanguages;
        _applyingSessionProjection = null;
        _threadReconciliation = null; _boardReconciliation = null;
        _sessionRowsApplying = false;
        _abandonedRowFramesInARow = 0;
        // Re-enable an already offered batch when its row-command guard clears;
        // waiting for another clipboard poll would leave a stale disabled action.
        RefreshClipboardMonitor();
        RefreshStartupPreview();
        if (!SelectedThreads().Any(row => row.WatchId == _threadLeadId)) _threadLeadId = SelectedThreads().FirstOrDefault()?.WatchId;
        if (!SelectedBoards().Any(row => row.WatchId == _boardLeadId)) _boardLeadId = SelectedBoards().FirstOrDefault()?.WatchId;
        _sessionRowsApplied?.TrySetResult();
        _sessionRowsApplied = null;
        RefreshWorkspace();
        TryRevealAdmittedWatch(); // DL-02: a watch that was added a moment ago may only now have its row
        _archivePage?.NotifyArchiveMediaCountsChanged();
        RefreshDiagnosticPage(complete.View); RefreshSourcesPage(complete.View);
        // Keep only the newest pending frame. Yield at a completed frame before beginning it, so inputs can
        // consume complete rows even when progress continues faster than a large reconciliation can finish.
        if (_pendingSessionProjection != null || DownloadSearchNeedsReconciliation || !ReferenceEquals(_appliedRowLanguages, Texts.Languages))
        {
            _pendingSessionProjection = null;
            _sessionRefresh.RequestImmediate();
        }
    }

    private void NotifyNewWarnings(DesktopSessionView view)
    {
        HashSet<string> currentWarnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (string warning in view.Warnings)
        {
            if (currentWarnings.Add(warning) && !_knownWarnings.Contains(warning))
            {
                ShowNotification(Texts.T("notification.session"), warning, NotificationType.Warning, operation: "session.warning");
            }
        }
        if (_session.Plugins?.StartupRepairWarning is { } repairWarning &&
            currentWarnings.Add(PluginStartupRepairOperation) && !_knownWarnings.Contains(PluginStartupRepairOperation))
        {
            ShowNotificationCore(Texts.T("notification.session"), repairWarning.Message, NotificationType.Warning,
                context: null, operation: PluginStartupRepairOperation, details: repairWarning.Details,
                actions: [new(Texts.T("plugins.repair.action"), ReviewStartupPluginRepairsAsync)]);
        }

        _knownWarnings.Clear();
        _knownWarnings.UnionWith(currentWarnings);
    }

    private async Task RestoreSessionAsync()
    {
        _session.InterruptedTransferDecision = (operations, token) => Dispatcher.UIThread.InvokeAsync(
            () => DecideInterruptedTransfersAsync(operations)).WaitAsync(token);
        await _session.StartAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isClosing) return;
            RefreshSession();
            _restoreCompleted = _session.Projection.View.State == DesktopSessionState.Ready;
            _session.SetDownloadCompletionTracking(_restoreCompleted && _config.SystemNotifyDownloads);
            if (_restoreCompleted) StartPluginRecoveryNotices();
            if (_selectedPage == WorkspacePage.Settings) _settingsEditor?.RefreshVisibleBooruAccounts();
            if (!_restoreCompleted)
            {
                EnsureVisibleForStartupDialog();
                ShowNotification(Texts.T("restore.title"),
                    Texts.T("restore.failure", _session.StartupError ?? string.Empty), NotificationType.Error, operation: "session.restore");
            }
            else if (WorkStatusFormatter.StorageConfirmationSummary(_session.GetThreadWorkSnapshots()) is { } locations)
            {
                ShowActionNotification(Texts.T("work.confirmLocation"), locations, NotificationType.Warning,
                    [new(Texts.T("work.adoptStorage"), () => ConfirmStorageAsync(Array.Empty<string>()))], operation: "downloads.confirmLocation");
            }
            if (_session.BoardAdmissionRecovered)
                ShowNotification(Texts.T("notification.session"), Texts.T("boardAdmission.recoveredBackup"),
                    NotificationType.Warning, operation: "session.warning");
            UpdateInteractionState();
            RefreshWorkViewNotice();
            OfferWhatsNewAfterUpgradeIfNeeded();
            NotifyFavoritesUnreadable();
            TryOfferFirstRunSetup();
        });
        // The restore body has returned from its existing UI continuation, independently of any
        // render observer. On an exception this remains unobserved, rather than inventing success.
        RecordStartupTiming(StartupTimingPoint.ShellRestoreCompleted);
    }

    private bool _firstRunSetupScheduled;
    internal Task StartupProfileDecision { get; set; } = Task.CompletedTask;

    private void TryOfferFirstRunSetup()
    {
        if (_firstRunSetupScheduled || !_hasOpened || !_restoreCompleted || _isClosing
            || !FirstRunSetupCoordinator.CanOffer(_config, _session.State)) return;
        _firstRunSetupScheduled = true;
        // Setup is not part of the restore task that shutdown must drain.
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await StartupProfileDecision;
                if (!_isClosing && (_startedInTrayPending || !IsVisible || WindowState == WindowState.Minimized))
                    EnsureVisibleForStartupDialog();
                if (_isClosing || !IsVisible || HasVisibleShellDialog())
                {
                    _firstRunSetupScheduled = false;
                    return;
                }
                FirstRunSetupRunResult result = await FirstRunSetupCoordinator.RunAsync(this, _session);
                if (result.Outcome == FirstRunSetupOutcome.Completed && !_isClosing)
                {
                    _settingsEditor?.RefreshConfirmedFirstRunSetup();
                    RefreshSourcesPage();
                    // The window just closes: confirm where new downloads go.
                    ShowNotification(Texts.T("notification.settings"), Texts.T("setup.done", _config.DownloadPath),
                        NotificationType.Success, operation: "setup.done");
                }
                if (result.Outcome == FirstRunSetupOutcome.PreparationFailed && !_isClosing)
                    ShowNotification(Texts.T("notification.error"), result.Message ?? Texts.T("setup.prepareFailed"), NotificationType.Error, operation: "setup.prepare");
            }
            catch (Exception error)
            {
                Log.Warning(error, "First-run setup could not be displayed.");
                if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("setup.prepareFailed"), NotificationType.Error, operation: "setup.prepare");
            }
        }, DispatcherPriority.Background);
    }

    private async Task<DesktopAdmissionResult?> AddUrlAsync(string url)
    {
        if (!_restoreCompleted || _isClosing) return null;
        try
        {
            DesktopAdmissionResult result = await _session.AddAsync(url);
            _admissionResults.Add(new AdmissionFeedback(url, result.Status, null, WatchId: result.WatchId));
            return result;
        }
        catch (Exception exception)
        {
            // A Danbooru address may carry a private search; it is not logged.
            Log.Error(exception, "Failed to add URL {Url}", MeowChan.Booru.DanbooruAddress.RedactForLog(url));
            _admissionResults.Add(new AdmissionFeedback(url, null, exception.Message));
            return null;
        }
    }

    private void OnAddUrl(object? sender, RoutedEventArgs e) =>
        OpenActions.Start(() => SubmitUrlFieldAsync(), "downloads.add-url");

    private async Task SubmitUrlFieldAsync(string? pendingInput = null, InlineExperimentalAdmissions? inline = null)
    {
        if (!_restoreCompleted || _isClosing || _importing || _applyingPreferences) return;
        TextBox urlInput = UrlInput;
        // Capture the Add button too, before the busy state disables it.
        using var focusReturn = new ExperimentalAdmissionFocusReturn(this, urlInput,
            AddUrlButton);
        _experimentalAdmissionFocusReturn = focusReturn;
        string enteredText = pendingInput ?? urlInput.Text ?? string.Empty;
        bool accepted = false;
        // DL-02: the user is adding in a row; after a successful Add the field stays the place to type the next address.
        bool typingInField = urlInput.IsKeyboardFocusWithin || AddUrlButton.IsKeyboardFocusWithin;
        _importing = true;
        try
        {
            UpdateInteractionState();
            accepted = await SubmitInputAsync(enteredText, inline);
            if (!_isClosing && !string.IsNullOrWhiteSpace(enteredText) && accepted && urlInput.Text == enteredText)
            {
                _clearingAcceptedInput = true;
                try { urlInput.Text = string.Empty; }
                finally { _clearingAcceptedInput = false; }
            }
        }
        finally
        {
            _importing = false;
            try
            {
                if (!_isClosing)
                {
                    UpdateInteractionState();
                    RefreshDownloadsDisabledSourceBar();
                    if (!accepted) focusReturn.Restore();
                    else if (typingInField) KeepFocusInUrlField(urlInput);
                }
            }
            finally
            {
                if (ReferenceEquals(_experimentalAdmissionFocusReturn, focusReturn))
                    _experimentalAdmissionFocusReturn = null;
            }
        }
    }

    // The busy state disables the Add button, which drops the focus when it was clicked: give it back to the field, unless the user
    // has moved on to another control meanwhile.
    private void KeepFocusInUrlField(TextBox urlInput)
    {
        if (_isClosing || !urlInput.IsEffectivelyVisible || !urlInput.IsEffectivelyEnabled || !IsActive) return;
        object? focused = FocusManager?.GetFocusedElement();
        if (focused == null || ReferenceEquals(focused, AddUrlButton)) urlInput.Focus();
    }

    private async Task<bool> SubmitInputAsync(string? input, InlineExperimentalAdmissions? inline = null)
    {
        if (!_restoreCompleted || _isClosing) return false;
        NoteAdmissionStart();
        _admissionResults.Clear();
        _admissionProblemsOnly = false;
        _admissionFailure = false;
        _admissionPending = true;
        StopAdmissionStatusTimeout();
        _admissionFlyout.Hide();
        _showAdmissionStatus = true;
        RefreshAdmissionStatus(announce: true);
        _admissionReveal.Cancel();
        _admissionSubmittedInput = input;
        bool allAccepted = true;
        try
        {
            allAccepted = await SubmitAdmissionBatchAsync(input, inline);
            bool fromClipboard = string.IsNullOrWhiteSpace(input);
            bool noUrls = _admissionResults.Count == 0
                || fromClipboard && _admissionResults.All(result => result.Status == AdmissionStatus.Invalid);
            if (noUrls && !_isClosing && !_admissionBatchCanceled && !_admissionBooruOpened && !_admissionArchiveOpened && !_admissionDisabledSourceOffered)
            {
                _admissionFailure = fromClipboard;
                ShowNotification(Texts.T(fromClipboard ? "clipboard.title" : "admission.results"),
                    Texts.T(fromClipboard ? "clipboard.empty" : "admission.empty"),
                    fromClipboard ? NotificationType.Error : NotificationType.Information, operation: "admission.empty");
            }
            return allAccepted && (_admissionResults.Count != 0 || _admissionBooruOpened || _admissionArchiveOpened);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
            return false;
        }
        catch (DesktopSessionBusyException exception)
        {
            _admissionFailure = true;
            Log.Warning(exception, "The session was busy while adding URLs.");
            ShowNotification(Texts.T("notification.error"), Texts.T("admission.sessionBusy"), NotificationType.Error,
                context: DesktopLog.RedactText(MeowChan.Booru.DanbooruAddress.RedactForLog(input)), operation: "admission.busy");
            return false;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to read URLs from the clipboard.");
            if (_isClosing) return false;
            _admissionFailure = true;
            ShowNotification(Texts.T("notification.error"), Texts.T("clipboard.readFailed"), NotificationType.Error, operation: "clipboard.read");
            return false;
        }
        finally
        {
            if (!_isClosing)
            {
                RefreshAdmissionResults();
                RequestAdmissionReveal();
            }
        }
    }

    private Button CreateShowInListLink(AdmissionFeedback duplicate)
    {
        string label = Texts.T("admission.showInList");
        Button link = new()
        {
            Name = "AdmissionShowInListButton", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            Padding = new Thickness(8, 2), MaxWidth = 460,
            Content = new TextBlock { Text = DesktopLog.RedactText(label + " · " + duplicate.Url), TextTrimming = TextTrimming.CharacterEllipsis }.MetaText()
        };
        link.Classes.Add("subtle");
        Avalonia.Automation.AutomationProperties.SetName(link, DesktopLog.RedactText(label + ": " + duplicate.Url));
        ToolTip.SetTip(link, DesktopLog.RedactText(duplicate.Url));
        long watchId = duplicate.WatchId!.Value;
        link.Click += (_, _) => { _admissionFlyout.Hide(); ShowAdmissionDuplicate(watchId); };
        return link;
    }

    // Selects the existing row and opens its details. A row hidden by the search filter cannot be selected: say so.
    private void ShowAdmissionDuplicate(long watchId)
    {
        if (_isClosing || _sessionRowsApplying) return;
        bool isThread = _threadRows.TryGetValue(watchId, out ThreadRow? threadRow);
        BoardRow? boardRow = null;
        bool exists = isThread || _boardRows.TryGetValue(watchId, out boardRow);
        bool visible = isThread ? VisibleThreads.Contains(threadRow!) : boardRow != null && VisibleBoards.Contains(boardRow);
        if (visible && OpenDiagnosticWatch(new DiagnosticTarget(isThread ? DiagnosticTargetKind.Thread : DiagnosticTargetKind.Board, watchId))) return;
        ShowNotification(Texts.T("notification.session"), Texts.T(exists && !visible ? "admission.showInListHidden" : "diagnostics.removed"),
            NotificationType.Information, operation: "admission.show-duplicate");
    }

    private async Task<string?> ReadClipboardAsync()
    {
        if (_isClosing)
        {
            return null;
        }

        if (Clipboard == null)
        {
            throw new InvalidOperationException("The clipboard is not available on this desktop.");
        }

        return await Clipboard.TryGetTextAsync();
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (RouteWorkspaceShortcut(e)) return;
        if (e.Handled || HasBlockingPageDecision() || IsNativeShortcutSource(e.Source) || !IsEnabled || _largeReaderOpen || (_gallery != null && !_gallerySuspended)) return;
        TextBox urlInput = UrlInput;
        KeyModifiers pasteModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (CommandBindings.Matches(e, "input.focus-url"))
        {
            e.Handled = true;
            if (NavigateWorkspace(WorkspacePage.Downloads)) urlInput.Focus();
            return;
        }
        if (CommandBindings.Matches(e, "watch.import-clipboard") && _selectedPage == WorkspacePage.Downloads
            && CanExecuteShellPowerCommand(e.Source, e.Key))
        {
            e.Handled = true;
            await ImportClipboardAsync();
        }
    }

    // The Downloads empty state offers the same clipboard import as the tray item and the paste shortcut.
    private async void OnEmptyStateImportClick(object? sender, RoutedEventArgs e) => await ImportClipboardAsync();

    private Task ImportClipboardAsync() => ImportClipboardCoreAsync(fromTray: false);

    private Task ImportClipboardFromTrayAsync() => ImportClipboardCoreAsync(fromTray: true);

    private async Task ImportClipboardCoreAsync(bool fromTray)
    {
        if (!_restoreCompleted || _importing || WorkspaceCommandBusy)
        {
            return;
        }

        // A tray import into a hidden or minimized window must not silently resize the page: keep the window quiet on a clean
        // match and only reveal it when the result (empty, rejected, failed, disabled source, opened page) needs to be seen.
        bool hiddenBefore = fromTray && !TrayWindowShown;
        if (_trayClipboardOutcome != null) _trayClipboardOutcome = null;
        if (!hiddenBefore) NavigateWorkspace(WorkspacePage.Downloads);
        _importing = true;
        try
        {
            UpdateInteractionState();
            await SubmitInputAsync(null);
        }
        finally
        {
            _importing = false;
            UpdateInteractionState();
            RefreshDownloadsDisabledSourceBar();
        }
        if (hiddenBefore && !_isClosing) ApplyTrayClipboardOutcome();
    }

    // Maps the finished import to the tray so a hidden window shows its result in the tooltip and the clipboard entry, or
    // restores so the user can read a rejection, empty clipboard or error (and does not leave a freshly opened page).
    private void ApplyTrayClipboardOutcome()
    {
        TrayMenuModel.TrayClipboardResult result = new(_admissionAdded, _admissionDuplicate, _admissionRejected,
            _admissionFailure, _admissionDisabledSourceOffered, _admissionBooruOpened || _admissionArchiveOpened,
            _admissionBatchCanceled);
        switch (TrayMenuModel.DecideHiddenAction(result))
        {
            case TrayMenuModel.TrayClipboardAction.RestoreToDownloads:
                _trayClipboardOutcome = null;
                NavigateWorkspace(WorkspacePage.Downloads);
                RestoreWindow();
                break;
            case TrayMenuModel.TrayClipboardAction.RestoreCurrentPage:
                _trayClipboardOutcome = null;
                RestoreWindow();
                break;
            default:
                // A window restored during the import already shows the result itself: keep the tray quiet then.
                _trayClipboardOutcome = !TrayWindowShown && result.HasCleanMatches ? result : null;
                RefreshTray();
                break;
        }
    }

    // The localized "2 added" for the tray, or null when the last tray import did not cleanly match anything.
    private string? TrayClipboardTooltipStatus()
    {
        string? outcome = TrayMenuModel.FormatClipboardOutcome(_trayClipboardOutcome);
        return outcome == null ? null : Texts.T("tray.clipboardResult", outcome);
    }

    // P-065: a hidden or minimized window lets PixelBufferRelease drop unleased decoded previews after the configured delay.
    private void OnPixelBufferVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty && e.Property != WindowStateProperty) return;
        bool hidden = !IsVisible || WindowState == WindowState.Minimized;
        PixelBufferRelease.Shared.SetWindowHidden(hidden, hidden ? _session.GetDownloadMemoryTrimProgress : null);
        // P53-RAM: the media index is derived data. In the tray it is the largest page-owned graph; show it again
        // from the cache file instead of keeping it resident while nobody looks at it.
        if (hidden)
        {
            _mediaPage?.ReleaseHiddenState(deferAudioProbe: _config.BackgroundProfileEnabled);
            _archivePage?.ReleaseHiddenState();
            _taggingPage?.ReleaseHiddenState();
            _booruPage?.ReleaseHiddenBitmaps();
            _booruPage?.ReleaseHiddenState();
            if (!_downloadsWatcherDetailsOpen) _downloadsWatcherDetails = null;
        }
        else
        {
            if (_mediaWorkspaceSelected && _mediaPage is { } page)
            {
                page.ResumeVisiblePanel();
                OpenActions.Start(() => page.ActivateAsync(), "media.restore");
            }
            if (_selectedPage == WorkspacePage.Archive || _largeReaderOpen) _archivePage?.ResumeAfterHidden();
            if (_selectedPage == WorkspacePage.Tagging) _taggingPage?.ResumeVisiblePanel();
            if (_selectedPage == WorkspacePage.Booru) _booruPage?.RestoreVisibleBitmaps();
        }
    }

    private void SetupTrayIcon()
    {
        PropertyChanged += OnTrayWindowPropertyChanged;
        try
        {
            _trayIcon = new TrayIcon();
            ConfigureTrayIcon(_trayIcon);
            Application application = Application.Current ?? throw new InvalidOperationException("The desktop application is unavailable.");
            _applicationTrayIcons = TrayIcon.GetIcons(application);
            if (_applicationTrayIcons == null)
            {
                _applicationTrayIcons = new TrayIcons();
                TrayIcon.SetIcons(application, _applicationTrayIcons);
            }
            // Avalonia 12 creates the native implementation when the icon joins this collection.
            _applicationTrayIcons.Add(_trayIcon);
            if (_trayIcon.NativeMenuExporter == null)
            {
                DisposeTrayIcon();
                Log.Information("Tray menus are unavailable; minimize will keep the window in the taskbar.");
                return;
            }
        }
        catch (Exception exception)
        {
            DisposeTrayIcon();
            Log.Warning(exception, "Could not create the tray icon; minimize will keep the window in the taskbar.");
        }
    }

    private void ConfigureTrayIcon(TrayIcon trayIcon)
    {
        _trayPlatformSettings = Application.Current?.PlatformSettings;
        _trayLogo = ThemeLogo.Follow(trayIcon);
        trayIcon.ToolTipText = TrayMenuModel.BaseTooltip;
        NativeMenu menu = new NativeMenu();
        NativeMenuItem openItem = CreateTrayCommandItem("app.show");
        _trayOpenItem = openItem;
        openItem.Click += (sender, e) =>
        {
            RestoreWindow();
        };
        menu.Items.Add(openItem);
        AddTrayStatsItems(menu);
        NativeMenuItem folderItem = CreateTrayCommandItem("location.open-folder");
        _trayFolderItem = folderItem;
        folderItem.Click += (sender, e) => OpenDirectory(_config.DownloadPath);
        menu.Items.Add(folderItem);
        _clipboardMenuItem = CreateTrayCommandItem("watch.import-clipboard");
        _clipboardMenuItem.Click += async (sender, e) => await ImportClipboardFromTrayAsync();
        menu.Items.Add(_clipboardMenuItem);
        // Pause stays reachable while the window lives in the tray; the entry names the action it will perform.
        _trayPauseItem = new NativeMenuItem();
        _trayPauseIconPaused = null;
        _trayPauseItem.Click += (sender, e) => OnPauseClick(sender, new RoutedEventArgs());
        menu.Items.Add(_trayPauseItem);
        // Quiet reminder while an update is available; it only opens the update section of About.
        _trayUpdateItem = new NativeMenuItem { IsVisible = false };
        ApplyTrayCommandItem(_trayUpdateItem, "updates.check", TrayMenuModel.UpdateIcon);
        _trayUpdateItem.Click += OnTrayUpdateClick;
        menu.Items.Add(_trayUpdateItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        AddTrayNavigationItems(menu); // statistics and settings, then a separator
        NativeMenuItem exitItem = CreateTrayCommandItem("app.quit");
        _trayExitItem = exitItem;
        exitItem.Click += async (sender, e) => await CloseApplicationAsync();
        menu.Items.Add(exitItem);
        trayIcon.Menu = menu;
        RefreshTray();
        trayIcon.Clicked += (sender, e) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized)
                MinimizeWindow(toTray: true);
            else
                RestoreWindow();
        };
        trayIcon.IsVisible = true;
        if (_trayPlatformSettings != null)
            _trayPlatformSettings.ColorValuesChanged += OnTrayColorValuesChanged;
    }

    private void RestoreWindow()
    {
        // The window hides when the shutdown starts; the tray must not bring back a window whose controls have stopped answering.
        if (_shutdownRunning) return;
        // A restored window no longer needs the last tray import result in tooltip and menu.
        if (_trayClipboardOutcome != null)
        {
            _trayClipboardOutcome = null;
            RefreshTray();
        }
        _startedInTrayPending = false;
        _trayMinimizeRequest++;
        _trayHost?.StopWatching();
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _minimizeRestore.RestoreTarget;
        }

        Activate();
    }

    private async void MinimizeWindow(bool toTray = true)
    {
        if (!IsVisible) return; // A redundant request must not replace the watch of an already hidden window.
        int request = ++_trayMinimizeRequest;
        // Keep a taskbar route while the asynchronous Linux host check runs.
        ShowInTaskbar = true;
        WindowState = WindowState.Minimized;
        if (!toTray) return;
        if (_trayIcon?.IsVisible != true)
        {
            Log.Information("Tray minimization requested, but no native tray icon is available; keeping taskbar access.");
            return;
        }
        bool linux = OperatingSystem.IsLinux();
        LinuxTrayHostMonitor? monitor = linux ? TrayHostMonitor() : null;
        bool available = !linux || (monitor != null
            && await monitor.IsAvailableAsync(_trayHostLifetime?.Token ?? new CancellationToken(true)));
        if (request != _trayMinimizeRequest || _isClosing || _trayIcon?.IsVisible != true) return;
        if (!available)
        {
            Log.Information("Tray minimization requested, but the Linux StatusNotifier host or registered application icon is unavailable; keeping taskbar access.");
            return;
        }
        Hide();
        ShowInTaskbar = false;
        // Reconfirm immediately after subscribing; a host lost during the transition may not have signalled us.
        monitor?.StartWatching(LinuxTrayHostMonitor.ProbeInterval(_session.Config.TrayHostProbeMinutes), () => OnTrayHostLost(request));
    }

    private LinuxTrayHostMonitor? TrayHostMonitor()
    {
        if (_trayHostLifetime == null || _isClosing) return null;
        return _trayHost ??= LinuxTrayHostMonitor.CreateForSessionBus();
    }

    // Runs on a bus or timer thread: a vanished panel, a restarted bus without a host or a missing icon brings the window back.
    private void OnTrayHostLost(int request) => Dispatcher.UIThread.Post(() =>
    {
        if (request != _trayMinimizeRequest || IsVisible || _isClosing || _trayHostLifetime == null) return;
        Log.Information("The Linux StatusNotifier host or the registered application icon disappeared; showing the window again.");
        RestoreWindow();
    });

    private void OnTrayWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Hidden or minimized claims the statistics for the tooltip; shown releases it again (the window samples for itself).
        if ((e.Property == IsVisibleProperty || e.Property == WindowStateProperty) && _trayIcon != null) RefreshTray();
        // Any way back to a visible window ends the tray watch: no timer, no subscriptions while shown.
        if (e.Property == IsVisibleProperty && IsVisible) _trayHost?.StopWatching();
        // Hidden forms (tray and minimize) publish their state through MainWindow.HiddenShell.UpdateShellHidden.
        // A user can restore from the taskbar while the host check is pending.
        if (e.Property == WindowStateProperty && !Equals(e.OldValue, e.NewValue)
            && WindowState != WindowState.Minimized && IsVisible)
            _trayMinimizeRequest++;
        // Any way back to a shown window retires the last tray import result, exactly like the tray's own restore.
        if ((e.Property == IsVisibleProperty || e.Property == WindowStateProperty)
            && TrayWindowShown && _trayClipboardOutcome != null)
        {
            _trayClipboardOutcome = null;
            RefreshTray();
        }
    }

    private void DisposeTrayIcon()
    {
        PropertyChanged -= OnTrayWindowPropertyChanged;
        if (_trayPlatformSettings != null)
            _trayPlatformSettings.ColorValuesChanged -= OnTrayColorValuesChanged;
        _trayPlatformSettings = null;
        _trayLogo?.Dispose();
        _trayLogo = null;
        DisposeTrayStats();
        TrayIcon? trayIcon = _trayIcon;
        _trayIcon = null;
        _clipboardMenuItem = null;
        _trayOpenItem = null;
        _trayFolderItem = null;
        _trayExitItem = null;
        DisposeTrayNavigation();
        _trayPauseItem = null;
        _trayUpdateItem = null;
        _trayUpdateKey = string.Empty;
        _trayPauseIconPaused = null;
        _trayMinimizeRequest++;
        // Releases the timer, both signal subscriptions and the held bus connection.
        _trayHost?.Dispose();
        _trayHost = null;
        _trayHostLifetime?.Cancel();
        _trayHostLifetime?.Dispose();
        _trayHostLifetime = null;
        try
        {
            if (trayIcon != null)
            {
                try { _applicationTrayIcons?.Remove(trayIcon); }
                finally { trayIcon.Dispose(); }
            }
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not dispose the tray icon.");
        }
        _applicationTrayIcons = null;
        foreach (Bitmap icon in _trayMenuIcons.Values)
            icon.Dispose();
        _trayMenuIcons.Clear();
    }

    internal static string? TrayShortcut(string command) =>
        EffectiveShortcutBindings.ExecutionContexts(command).Contains("shell") ? CommandCatalog.ShortcutDisplay(command) : null;

    private NativeMenuItem CreateTrayCommandItem(string command)
    {
        NativeMenuItem item = new();
        ApplyTrayCommandItem(item, command);
        return item;
    }

    private void ApplyTrayCommandItem(NativeMenuItem item, string command, string? icon = null)
    {
        // Pause and update reminders set their own headers.
        // The header names a shortcut only when it works from the whole window (shell): "Open folder" of the tray opens the download
        // folder, while Ctrl/Cmd+O opens the selected thread's folder, and the clipboard import key acts in the Downloads list only.
        if (icon == null) CommandBindings.Apply(item, command, shortcut: () => TrayShortcut(command), applyIcon: false);
        // Native menu exporters require actual tinted pixels, rather than an Avalonia mask.
        // The icon cache may share one instance between several native menu items.
        // CommandBindings updates labels/shortcuts only: this tray owns its icons,
        // never the shared native-menu cache. Cached tray icons are released
        // together with the tray in DisposeTrayIcon().
        if (item.Icon is Bitmap previous && !_trayMenuIcons.Values.Any(cached => ReferenceEquals(cached, previous)))
            previous.Dispose();
        icon ??= CommandCatalog.Get(command).Icon;
        bool dark = OperatingSystem.IsWindows() ? MeowChan.Desktop.Theming.ThemePreference.IsDark(ActualThemeVariant)
            : _trayPlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
        string cacheKey = icon + (dark ? ":light" : ":dark");
        if (!_trayMenuIcons.TryGetValue(cacheKey, out Bitmap? bitmap))
        {
            using Stream source = AssetLoader.Open(new Uri(CommandBindings.IconUri(icon)));
            using SkiaSharp.SKBitmap mask = SkiaSharp.SKBitmap.Decode(source);
            byte tone = dark ? (byte)240 : (byte)30;
            for (int y = 0; y < mask.Height; y++)
                for (int x = 0; x < mask.Width; x++)
                    mask.SetPixel(x, y, new SkiaSharp.SKColor(tone, tone, tone, mask.GetPixel(x, y).Alpha));
            using SkiaSharp.SKImage image = SkiaSharp.SKImage.FromBitmap(mask);
            using SkiaSharp.SKData png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using Stream stream = png.AsStream();
            bitmap = new Bitmap(stream);
            _trayMenuIcons.Add(cacheKey, bitmap);
        }
        item.Icon = bitmap;
    }

    private void OnTrayColorValuesChanged(object? sender, PlatformColorValues values)
    {
        Dispatcher.UIThread.Post(RefreshTrayMenuIcons);
    }

    private void RefreshTrayMenuIcons()
    {
        if (_isClosing || _trayIcon == null) return;
        if (_trayOpenItem != null) ApplyTrayCommandItem(_trayOpenItem, "app.show");
        RefreshTrayStatsIcons();
        if (_trayFolderItem != null) ApplyTrayCommandItem(_trayFolderItem, "location.open-folder");
        if (_clipboardMenuItem != null) ApplyTrayCommandItem(_clipboardMenuItem, "watch.import-clipboard");
        RefreshTrayNavigationIcons();
        if (_trayUpdateItem != null) ApplyTrayCommandItem(_trayUpdateItem, "updates.check", TrayMenuModel.UpdateIcon);
        if (_trayExitItem != null) ApplyTrayCommandItem(_trayExitItem, "app.quit");
        _trayPauseIconPaused = null;
        RefreshTray();
    }

    // Pause entry and tooltip follow the authoritative projection; the native menu is only touched when something changed.
    private void RefreshTray()
    {
        if (_isClosing || _trayIcon == null) return;
        bool paused = _session.Projection.IsPaused;
        if (_trayPauseItem is NativeMenuItem pause)
        {
            string header = TrayMenuModel.PauseHeader(paused, CommandCatalog.ShortcutDisplay("session.pause"));
            if (!Equals(pause.Header, header)) pause.Header = header;
            bool enabled = TrayMenuModel.PauseEnabled(_restoreCompleted, WorkspaceEditorBusy, _session.Projection.IsPauseTransitioning);
            if (pause.IsEnabled != enabled) pause.IsEnabled = enabled;
            if (_trayPauseIconPaused != paused)
            {
                _trayPauseIconPaused = paused;
                ApplyTrayCommandItem(pause, "session.pause", TrayMenuModel.PauseIcon(paused));
            }
        }
        if (_clipboardMenuItem is NativeMenuItem clipboardItem)
        {
            bool clipboardEnabled = TrayMenuModel.ClipboardEnabled(_restoreCompleted, _importing, WorkspaceCommandBusy);
            if (clipboardItem.IsEnabled != clipboardEnabled) clipboardItem.IsEnabled = clipboardEnabled;
            string header = TrayMenuModel.ClipboardHeader(TrayMenuModel.FormatClipboardOutcome(_trayClipboardOutcome));
            if (!Equals(clipboardItem.Header, header)) clipboardItem.Header = header;
        }
        if (_trayUpdateItem is NativeMenuItem updateItem)
        {
            MeowChan.Desktop.Updates.UpdateView updates = _session.Updates.View;
            bool available = updates.Update != null && !updates.EnvironmentDisabled;
            string key = available ? Texts.Language + "|" + updates.Update!.Version : string.Empty;
            if (key != _trayUpdateKey)
            {
                _trayUpdateKey = key;
                updateItem.Header = TrayMenuModel.UpdateHeader(available ? updates.Update!.Version.ToString() : null);
            }
            if (updateItem.IsVisible != available) updateItem.IsVisible = available;
        }
        // Tooltip text (with the statistics when set), the statistics claim and the menu lines: MainWindow.TrayStats.cs.
        _trayStats?.Refresh();
    }

    // OnClosing and CloseApplicationAsync: MainWindow.Shutdown.cs (bounded shutdown).

    private async Task FlushFinalPreferencesAsync(params Task[] shellWrites)
    {
        await Task.WhenAll(shellWrites);
        await _session.FlushPreferencesAsync();
    }

    private ThreadRow? SelectedThread => LeadThread;
    private BoardRow? SelectedBoard => LeadBoard;

    private void OnOpenThreadInBrowserClick(object? sender, RoutedEventArgs e)
    {
        if (!_isClosing && !_sessionRowsApplying && SelectedThread is ThreadRow row) OpenTarget(row.Url);
    }

    private void OnOpenBoardInBrowserClick(object? sender, RoutedEventArgs e)
    {
        if (!_isClosing && !_sessionRowsApplying && SelectedBoard is BoardRow row) OpenTarget(row.Url);
    }

    private void OnUserGuideClick(object? sender, RoutedEventArgs e) => OpenTarget(HelpGuide.Address);

    private void OpenTarget(string target) => OpenTarget(target, null);
    private async void OpenTarget(string target, Action<string>? localError)
    {
        try
        {
            await ExternalLauncher.OpenAsync(target);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to open {Target}", target);
            if (_allowClose) return;
            localError?.Invoke(Texts.T("location.openFailed"));
            ShowNotification(Texts.T("notification.error"), Texts.T("location.openFailed"), NotificationType.Error, context: target, operation: "target.open");
        }
    }

    private void OpenDirectory(string directory) => OpenDirectory(directory, null);
    private async void OpenDirectory(string directory, Action<string>? localError, Func<bool>? allowed = null)
    {
        // The folder may sit on a network share that does not answer: probe off the UI thread. If the probe times
        // out the folder is opened anyway, because the file manager runs out of process and reports its own failure.
        DirectoryProbeResult probe;
        try { probe = await DirectoryProbe.CheckAsync(directory); }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not check {Directory} before opening it", directory);
            probe = DirectoryProbeResult.Unknown;
        }
        if (_isClosing || allowed?.Invoke() == false) return;
        if (probe != DirectoryProbeResult.Missing) OpenTarget(directory, localError);
        else
        {
            localError?.Invoke(Texts.T("location.missing"));
            ShowNotification(Texts.T("location.missingTitle"), Texts.T("location.missing"), NotificationType.Warning, context: directory, operation: "directory.open");
        }
    }

    private void OnOpenThreadDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (!_isClosing && !_sessionRowsApplying && SelectedThread is ThreadRow row)
            OpenWatchFolders(row.Snapshot.Id, row.DownloadDirectory);
    }

    private void OnOpenBoardDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (!_isClosing && !_sessionRowsApplying && SelectedBoard is BoardRow row)
            OpenWatchFolders(row.Snapshot.Id, row.DownloadDirectory);
    }

    private void OpenWatchFolders(ResourceId id, string? fallback, Action<string>? localError = null) =>
        OpenActions.Start(() => OpenWatchFoldersAsync(id, fallback, localError), "location.open-folder");

    private async Task OpenWatchFoldersAsync(ResourceId id, string? fallback, Action<string>? localError)
    {
        IReadOnlyList<string> recorded = Array.Empty<string>();
        try
        {
            await using var reader = await _session.OpenArchiveReaderAsync();
            recorded = id.Thread == null
                ? await reader.GetBoardMediaDirectoriesAsync(id)
                : await reader.GetMediaDirectoriesAsync(id);
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not read the recorded media folders for {Resource}", id);
        }
        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var candidates = fallback == null ? recorded : recorded.Append(fallback);
        bool opened = false;
        foreach (string directory in candidates.Distinct(comparer))
        {
            DirectoryProbeResult probe = await DirectoryProbe.CheckAsync(directory);
            if (_isClosing) return;
            if (probe == DirectoryProbeResult.Missing) continue;
            OpenTarget(directory, localError);
            opened = true;
        }
        if (!opened && !_isClosing && (fallback ?? recorded.FirstOrDefault()) is string missing)
            OpenDirectory(missing, localError);
    }

    private async void OnRemoveThreadMenuItemClick(object? sender, RoutedEventArgs e) => await RemoveDownloadSelectionAsync(false);
    private async void OnRemoveBoardMenuItemClick(object? sender, RoutedEventArgs e) => await RemoveDownloadSelectionAsync(true);

    private void OnThreadPointerPressed(object? sender, PointerPressedEventArgs e) => SelectDownloadContextRow(sender, e);
    private void OnBoardPointerPressed(object? sender, PointerPressedEventArgs e) => SelectDownloadContextRow(sender, e);
    private async void OnThreadDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_sessionRowsApplying) return;
        if (e.Source is Visual tapped && (tapped is Button or TextBox || tapped.FindAncestorOfType<Button>() != null)) return;
        DataGridRow? target = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>();
        if (target?.DataContext is not ThreadRow row || SelectedThreads().Length != 1) return;
        e.Handled = true;
        await OpenActions.RunAsync(() => OpenDownloadReaderAsync(row.Snapshot.Id, target), "downloads.list.doubleClick");
    }
    // Interaction audit: a double click on a board row (not on the header, a button or empty space) opens its details, like Enter.
    private void OnBoardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_sessionRowsApplying || sender is not Visual grid || !MeowChan.Desktop.Controls.ItemActivation.IsItemDoubleClick(e, grid)) return;
        e.Handled = true;
        OpenWorkspaceDetails();
    }

    private void OnSettingsMenuItemClick(object? sender, RoutedEventArgs e) => NavigateWorkspace(WorkspacePage.Settings);

    private async Task ApplySettingsAsync(Config candidate)
    {
        if (!_restoreCompleted || _isClosing || _applyingPreferences)
            throw new InvalidOperationException("The session is not ready to apply settings.");
        List<HeldFocus> heldFocus = HoldFocusForSettingsApply();
        _applyingPreferences = true;
        try
        {
            UpdateInteractionState();
            await FlushGalleryPreferencesAsync();
            int mediaTagListWidthBefore = ConfiguredMediaTagListWidth();
            string readerColorSchemeBefore = _config.ReaderColorScheme;
            double readerFontDipBefore = _config.EffectiveReaderFontDip;
            bool readingFilesCleanedUp = await _session.ApplySettingsAsync(candidate);
            _session.SetDownloadCompletionTracking(!_isClosing && _config.SystemNotifyDownloads);
            if (_session.BackgroundWork.DeferBackgroundWork) _mediaPage?.DeferAudioProbe();
            _booruPage?.View.RefreshTabTitles();
            ApplyMediaTagListWidthAfterSettings(mediaTagListWidthBefore);
            ForgetDesiredGalleryLayout(); // N3: the applied settings hold the layout now (a failed earlier write must not mask a reset)
            InvalidateReadingResumeState();
            ApplyAppearance();
            if ((readerColorSchemeBefore != _config.ReaderColorScheme || readerFontDipBefore != _config.EffectiveReaderFontDip)
                && _archivePage?.ReaderQuickSettings is { IsOpen: true } readerSettings)
                readerSettings.Surface.SyncFromConfig();
            RefreshStoreLimitWarning(force: true);
            if (!readingFilesCleanedUp)
                ShowNotification(Texts.T("notification.error"), Texts.T("resume.optOutCleanupFailed"),
                    NotificationType.Warning, operation: "preferences.reading-position");
        }
        finally
        {
            _applyingPreferences = false;
            if (!_isClosing)
            {
                UpdateInteractionState();
                RestoreFocusAfterSettingsApply(heldFocus);
                TryCompleteBooruUnavailableFallback();
            }
        }
    }

    private void ApplyAppearance()
    {
        if (_isClosing) return;
        // Motion is switched off only for a real theme change; saving other settings must not cut running transitions short.
        Application? app = Application.Current;
        ThemeVariant? next = app == null ? null : ThemeChangeNeeded(app.RequestedThemeVariant, ThemePreference.Variant(_config));
        bool recolor = ThemeRuntime.NeedsApply(_config);
        ThemeOverridesApplyResult? applied = null;
        if (next != null || recolor)
            MeowChan.Desktop.Motion.MotionPolicy.WhileThemeChanges(() =>
            {
                if (recolor && !ThemeRuntime.TryApplyConfiguration(_config, out applied)) return;
                if (app != null && next != null) app.RequestedThemeVariant = next;
            });
        if (OperatingSystem.IsWindows()) RefreshTrayMenuIcons();
        WindowsShellBorderColor.Apply(this, _config);
        MeowChan.Desktop.Motion.MotionPolicy.SetSetting(_config.Animations);
        MeowChan.Desktop.Motion.MotionPolicy.SetDisableEffectsOnBatteryOrRdp(_config.DisableEffectsOnBatteryOrRdp);
        MeowChan.Desktop.Theming.DesignEffectsPolicy.SetSettings(_config.ElevationAndFocusGlow, _config.DisableEffectsOnBatteryOrRdp);
        Texts.SetLanguage(_config.Language);
        if (app != null) ReaderFonts.Apply(app, Texts.Language);
        // TS-30: a mascot mode saved in the settings reaches the header, every open window and the tray without a restart.
        MascotStore.SetMode(_config.MascotMode);
        UpdateWindowMaterial();
        NotifyThemeContrastFallback(applied);
        ApplyWorkspacePreferences();
        ApplyHeaderGraphMode();
        ApplyHeaderTaglineSetting();
        ApplyGalleryPreferences();
        SyncMediaAccentSettings();
    }

    private void NotifyThemeContrastFallback(ThemeOverridesApplyResult? applied)
    {
        if (applied == null) return;
        foreach (ThemeApplyOutcome outcome in new[] { applied.Dark, applied.Light })
        {
            if (outcome.Status != ThemeApplyStatus.Rejected) continue;
            string theme = _config.ActiveUserTheme?.Name ?? Texts.T(outcome.Theme == ThemeTokenTheme.Dark ? "theme.dark" : "theme.light");
            ShowNotification(Texts.T("notification.settings"), Texts.T("settings.themeColors.savedContrastFallback", theme),
                NotificationType.Warning, operation: "theme.savedContrastFallback");
        }
    }

    private void WireWorkspaceCommands()
    {
        WorkspaceModeComboBox.SelectionChanged += async (sender, e) =>
        {
            if (_updatingWorkspacePreferences) return;
            if (!_restoreCompleted || WorkspaceCommandBusy)
            {
                ApplyWorkspacePreferences();
                return;
            }
            if (WorkspaceModeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string mode && mode != _config.WorkspaceMode)
            {
                Config candidate = _config.Clone();
                candidate.WorkspaceMode = mode;
                await SaveAppearanceAsync(candidate);
            }
        };
        ThemeToggleButton.Click += async (sender, e) =>
        {
            if (!_restoreCompleted || WorkspaceCommandBusy) return;
            Config candidate = _config.Clone();
            // Flips what is shown; from System it stores the explicit opposite ("Follow system" in its context menu restores System).
            candidate.Theme = MeowChan.Desktop.Theming.ThemePreference.Toggled(_config.Theme, MeowChan.Desktop.Theming.ThemePreference.IsDark(ActualThemeVariant));
            await SaveAppearanceAsync(candidate);
        };
    }

    private async Task SaveAppearanceAsync(Config candidate)
    {
        bool themeChanged = candidate.Theme != _config.Theme;
        bool modeChanged = candidate.WorkspaceMode != _config.WorkspaceMode;
        bool noticeChanged = candidate.WorkViewNoticePending != _config.WorkViewNoticePending;
        try
        {
            await _session.SaveViewPreferencesAsync(current =>
            {
                if (themeChanged) current.Theme = candidate.Theme;
                if (modeChanged) current.WorkspaceMode = candidate.WorkspaceMode;
                if (noticeChanged) current.WorkViewNoticePending = candidate.WorkViewNoticePending;
            });
            ApplyAppearance();
            _settingsEditor?.RefreshConfirmedAppearance(themeChanged, modeChanged);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Could not save display preferences.");
            ApplyWorkspacePreferences();
            ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", exception.Message), NotificationType.Error, operation: "preferences.appearance");
        }
    }

    private Task CopyUrlsAsync(IEnumerable<string> urls) => CopyUrlsAsync(urls, null);
    private async Task<int> CopyUrlsAsync(IEnumerable<string> urls, Action<string>? localError)
    {
        string[] unique = urls.Distinct(StringComparer.Ordinal).ToArray();
        string text = string.Join(Environment.NewLine, unique);
        if (_isClosing || string.IsNullOrEmpty(text)) return 0;
        try
        {
            var clipboard = Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
            await _clipboardUrlMonitor.WriteOwnTextAsync(text, clipboard.SetTextAsync);
            if (!_isClosing) RefreshClipboardMonitor();
            return unique.Length;
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not copy URLs.");
            if (_allowClose) return 0;
            localError?.Invoke(Texts.T("clipboard.writeFailed"));
            ShowNotification(Texts.T("notification.error"), Texts.T("clipboard.writeFailed"), NotificationType.Error, operation: "clipboard.write");
            return 0;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e));
            return;
        }
        if (_isClosing) return;
        if (_gallery != null) { UpdateGalleryScope(); UpdateGalleryPosition(); }
        _sessionRefresh.Request();
        RefreshAdmissionStatus();
        RefreshClipboardMonitor();
        RefreshTrayMenuIcons();
        RefreshDownloadTargetWaitBanner(_session.Projection.TargetWaitStates);
    }

    private bool? _lastPauseIcon;

    private void UpdatePauseControls(bool enabled)
    {
        bool paused = _session.Projection.IsPaused;
        MenuItem menu = PauseMenuItem;
        menu.IsEnabled = enabled && !_session.Projection.IsPauseTransitioning;
        CommandBindings.ApplyStateful(menu, "session.pause", state: () => paused ? "paused" : "running",
            label: () => Texts.T(paused ? "action.resume" : "action.pause"));
        Button button = PauseButton;
        button.IsEnabled = enabled && !_session.Projection.IsPauseTransitioning;
        if (_lastPauseIcon != paused)
        {
            _lastPauseIcon = paused;
            button.Content = CommandBindings.Icon("session.pause", 16, paused ? "paused" : "running");
        }
        string label = Texts.T(_session.Projection.IsPauseTransitioning ? "action.pausingShort" : paused ? "action.resume" : "action.pause");
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        button.Classes.Set("selected", paused);
        string tip = CommandBindings.Tooltip("session.pause", visibleLabel: label);
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, tip);
    }

    private async void OnPauseClick(object? sender, RoutedEventArgs e)
    {
        if (!_restoreCompleted || WorkspaceEditorBusy || _session.Projection.IsPauseTransitioning) return;
        _applyingPreferences = true;
        try { UpdateInteractionState(); await _session.SetPausedAsync(!_session.Projection.IsPaused); }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", exception.Message), NotificationType.Error, operation: "preferences.pause");
        }
        finally
        {
            _applyingPreferences = false;
            if (!_isClosing)
            {
                UpdateInteractionState();
                // A composition can disappear while pause/resume owns the shell's busy gate.
                // Retry only after releasing that owner, through the ordinary navigation gate.
                TryCompleteBooruUnavailableFallback();
            }
        }
    }

    private async void OnAboutMenuItemClick(object? sender, RoutedEventArgs e)
        => await ShowUpdatesAsync(check: false);
}
