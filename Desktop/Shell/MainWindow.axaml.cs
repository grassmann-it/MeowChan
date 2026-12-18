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
    private bool _archiveIndexDeferredForTray;
    internal static bool? TrayAvailableOverrideForTests { get; set; }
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
    private readonly List<AdmissionFeedback> _admissionResults = new List<AdmissionFeedback>();

    private sealed record AdmissionFeedback(string Url, AdmissionStatus? Status, string? Error, bool Skipped = false, long? WatchId = null, bool Opened = false);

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
            using (session?.Startup?.Measure("shell-xaml"))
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
        SetValue(Desktop.Controls.SlotImage.CropProperty, _config.MediaTileCrop);
        _playbackGate = new PlaybackArbitrationGate { VideoDecoding = _session.VideoDecoding };
        try
        {
            InitializeLocalMediaPreviewPrivacy();
            InitializeStartupWindowSize();
            AttachStartupTiming();
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.texts-init"))
                Texts.Initialize(Path.Combine(_session.ProfileDirectory, "LanguagePacks"), _config.LanguagePackEntries);
            Texts.SetLanguage(_config.Language);
            if (Application.Current != null)
            {
                ApplySystemAppearance();
                if (ThemeRuntime.TryApplyConfiguration(_config, out _startupThemeColors))
                    Application.Current.RequestedThemeVariant = ThemePreference.Variant(_config);
            }
            MeowChan.Desktop.Motion.MotionPolicy.SetSetting(_config.Animations);
            SyncMediaAccentSettings();
            MeowChan.Desktop.Motion.MotionPolicy.SetDisableEffectsOnBatteryOrRdp(_config.DisableEffectsOnBatteryOrRdp);
            MeowChan.Desktop.Theming.DesignEffectsPolicy.SetSettings(_config.ElevationAndFocusGlow, _config.DisableEffectsOnBatteryOrRdp);
            // Before the first logo is decoded, so the header, the window and the tray start with the stored mascot.
            MascotStore.Bind(_session.ProfileDirectory, _config.MascotMode);
            MeowChan.Desktop.Motion.MotionRuntime.SetCategories(_config.MotionCategories);
            // After the saved theme, so the first logo decoded is the one shown. The header has one
            // theme-appropriate cat; the About window owns the documentation/credits pair.
            AttachThemeStudioLive();
            ThemeLogo.Follow(this);
            ThemeLogo.FollowHeader(WorkspaceLogo, this);
            // Progress-only changes are spaced (first comparison variant of PF-03: 100 ms, background priority);
            // lifecycle, pause, warnings, watch-set and failure changes use RequestImmediate.
            _sessionRefresh = new CoalescedUiUpdate(RefreshSession, SessionProgressIntervalForTests);
            _session.ProjectionPublished += OnSessionChanged;
            _session.ThreadDownloadsCompleted += OnThreadDownloadsCompleted;
            _session.StartupPreviewChanged += OnStartupPreviewChanged;
            _session.CatalogReadableChanged += OnCatalogReadableChanged;
            _session.PluginsReadyChanged += OnPluginsReadyChanged;
            _session.RulesReadableChanged += OnRulesReadableChanged;
            Closed += OnMainWindowPluginsReadyDetach;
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

            WorkspaceToasts.Configure(_config);
            InitializeToastPlacement();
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
            try
            {
                using var tray = _session.Startup?.Measure("shell-tray");
                using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.ctor.tray")) SetupTrayIcon();
            }
            finally { RecordStartupTiming(StartupTimingPoint.TrayEnd); }
            InitializeClipboardMonitor();
            InitializeUrlDrop();
            InitializeHiddenShell();
            InitializeWindowMaterialActivity();
            Opened += OnMainWindowOpened;
            ApplyInitialWorkspacePage();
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
                DisposeLocalMediaPreviewPrivacy();
                DetachStartupTiming();
                ReleaseWindowMaterial();
                Texts.Changed -= OnLanguageChanged;
                _session.ProjectionPublished -= OnSessionChanged;
                _session.ThreadDownloadsCompleted -= OnThreadDownloadsCompleted;
                _session.SetDownloadCompletionTracking(false);
                DisposeHiddenShell();
                ThemeRuntime.StopFollowingSystemAccent();
                MeowChan.Desktop.Theming.SystemFontService.Shutdown();
                DisposeSystemNotifications();
                _session.StartupPreviewChanged -= OnStartupPreviewChanged;
                _session.CatalogReadableChanged -= OnCatalogReadableChanged;
                _session.PluginsReadyChanged -= OnPluginsReadyChanged;
                _session.RulesReadableChanged -= OnRulesReadableChanged;
                Closed -= OnMainWindowPluginsReadyDetach;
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
        StartStartupUiGapSampling();
        bool hiddenForTray = _startedInTrayPending || ShellHiddenNow || IsStartingInTrayNow();
        if (hiddenForTray)
            _archiveIndexDeferredForTray = true;
        else
        {
            StartArchiveIndex();
            ActivateDeferredInitialWorkspacePage();
            if (IsVisible && WindowState != WindowState.Minimized)
                RecordStartupPageShown(_selectedPage);
        }
        UpdateShellHidden();
        UpdateSpeedSamplingState();
        _mainWindowOpened.TrySetResult();
        PlatformSummary.LogOnce(this);
        RefreshClipboardMonitor();
        TryOfferFirstRunSetup();
        RestoreWindowPreferences();
        BeginStartupWindowFit();
        CompleteStartInTrayAfterOpen();
        if (hiddenForTray)
            Activated += ShowNumericRepairAfterActivation;
        else
            ShowNumericRepairNotice();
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
                : [new FeedbackToastAction(() => Texts.T("crashLog.action.openFolder"),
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
                NotificationType.Warning, operation: "profile.upgrade.completed");

        if (SessionHost.UpgradeMediaLinksSkipped > 0)
            ShowNotification(ProfileUpgradeCatalog.UpgradeTitle, ProfileUpgradeCatalog.MediaLinksSkipped(SessionHost.UpgradeMediaLinksSkipped),
                NotificationType.Warning, operation: "profile.upgrade.mediaLinks");

        if (EffectiveShortcutBindings.Build(_config.ShortcutBindings).Issues.Any(EffectiveShortcutBindings.NeedsStartupWarning))
            ShowNotification(Texts.T("shortcuts.title"), Texts.T("shortcuts.warning"), NotificationType.Warning, operation: "shortcuts.load");

        foreach (string warning in Texts.Warnings)
        {
            ShowNotification(Texts.T("notification.settings"), warning, NotificationType.Warning, operation: "localization.load");
        }

        while (_startupNotifications.First is { } pending)
        {
            _startupNotifications.RemoveFirst();
            RenderNotification(pending.Value);
        }
    }

    private void ResumeDeferredTrayStartup()
    {
        if (_isClosing || _shutdownRunning) return;
        if (_archiveIndexDeferredForTray)
        {
            _archiveIndexDeferredForTray = false;
            StartArchiveIndex();
        }
        bool hadDeferredPage = _deferredInitialPageActivation;
        ActivateDeferredInitialWorkspacePage();
        PromoteStartupPlaceholderIfNeeded();
        if (hadDeferredPage && IsVisible && WindowState != WindowState.Minimized)
            RecordStartupPageShown(_selectedPage);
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
        WakeArchiveIndex(previous, current);
        if (previous == null || DesktopSessionProjection.RequiresPrompt(previous, current)) _sessionRefresh.RequestImmediate();
        else _sessionRefresh.Request();
    }

    private bool TrayIconAvailableForStartup => TrayAvailableOverrideForTests ?? (_trayIcon?.IsVisible == true);

    private bool IsStartingInTrayNow() =>
        _startedInTrayPending
        || (!_startupDialogForcedVisible && StartInTrayPolicy.ShouldStartInTray(
            _config.StartInTray,
            ProfileStartup.StartMinimized,
            TemporaryFolderSession,
            HasBlockingStartupDialogBeforeOpen(),
            TrayIconAvailableForStartup));

    private void OnPluginsReadyChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isClosing) return;
        SyncBooruNavigation();
        UpdateInteractionState();
        RefreshStartupVerificationIndicator();
    });

    private void OnRulesReadableChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_isClosing) UpdateInteractionState();
    });

    private void OnMainWindowPluginsReadyDetach(object? sender, EventArgs args)
    {
        _session.PluginsReadyChanged -= OnPluginsReadyChanged;
        _session.RulesReadableChanged -= OnRulesReadableChanged;
    }

    private bool HasBlockingProfileDecision =>
        _profileDialog != null
        || !_startupProfileDecision.IsCompleted
        || InterruptedTransfersDialogForTests != null
        || _folderDiscardPromptOpen;

    private ShellNavigationContext CurrentShellNavigationContext => new(
        IsClosing: _isClosing,
        ApplyingPreferences: _applyingPreferences,
        WorkspaceCommandBusy: WorkspaceCommandBusy,
        HasBlockingProfileDecision: HasBlockingProfileDecision,
        SessionState: _session.State,
        RestoreCompleted: _restoreCompleted,
        CanOpenBooru: CanOpenBooru,
        LargeReaderOpen: _largeReaderOpen,
        GalleryOpen: _gallery != null);

    internal StartupCapabilities CurrentStartupCapabilities => new(
        CatalogReadable: _session.CatalogReadable,
        RulesReadable: _session.RulesReadable,
        PluginsReady: _session.PluginsReady,
        SessionReady: _restoreCompleted,
        RecoveryFailed: _session.State == DesktopSessionState.RecoveryFailed
            || _session.Projection.View.State == DesktopSessionState.RecoveryFailed,
        ChanSourcesRead: _session.ChanSourcesEarlyReadable || _session.EarlyChanSourcesUnreadable,
        RulesReadFailed: _session.RulesLoadFailed);

    private bool CanSelectPage(WorkspacePage page) =>
        StartupPageAdmission.CanSelectPage(page, CurrentShellNavigationContext);

    private bool HasSelectableMoreMenuItem()
    {
        if (ToolsNavigationButton.Flyout is not MenuFlyout flyout) return false;
        ShellNavigationContext context = CurrentShellNavigationContext;
        List<WorkspacePage> visibleOverflow = new();
        foreach (MenuItem item in flyout.Items.OfType<MenuItem>())
        {
            if (!item.IsVisible || item.Tag is not string tag) continue;
            string? commandId = MainPageOrder.CommandIds.FirstOrDefault(id => MainPageOrder.Tag(id) == tag);
            if (commandId != null) visibleOverflow.Add(PageFor(commandId));
        }
        return StartupPageAdmission.CanOpenToolsMenu(context, visibleOverflow);
    }

    private void ForwardStartupCapabilities()
    {
        StartupCapabilities capabilities = CurrentStartupCapabilities;
        foreach (StartupPagePlaceholder placeholder in _startupPlaceholders.Values)
            placeholder.UpdateStartupCapabilities(capabilities);
        ForwardStartupCapabilitiesTo(_archivePage, capabilities);
        ForwardStartupCapabilitiesTo(_mediaPage, capabilities);
        ForwardStartupCapabilitiesTo(_taggingPage, capabilities);
        ForwardStartupCapabilitiesTo(_booruPage, capabilities);
        SyncEarlyRulesReadiness(capabilities);
        SyncEarlySourcesReadiness(capabilities);
        ForwardStartupCapabilitiesTo(_statusPage, capabilities);
        ForwardStartupCapabilitiesTo(_diagnosticsPage, capabilities);
        ForwardStartupCapabilitiesTo(_settingsEditor, capabilities);
    }

    private void ForwardStartupCapabilitiesTo(object? target) =>
        ForwardStartupCapabilitiesTo(target, CurrentStartupCapabilities);

    private static void ForwardStartupCapabilitiesTo(object? target, StartupCapabilities capabilities)
    {
        if (target is IStartupCapabilityObserver observer)
            observer.UpdateStartupCapabilities(capabilities);
    }

    private bool WorkspaceEditorsAvailable => _restoreCompleted && !_isClosing && !_applyingPreferences;

    private void UpdateInteractionState()
    {
        RefreshStartupPreview();
        RefreshClipboardMonitor();
        bool ready = WorkspaceEditorsAvailable;
        bool navigationReady = ready && !WorkspaceCommandBusy;
        ShellNavigationContext navContext = CurrentShellNavigationContext;
        bool canDownloads = StartupPageAdmission.CanSelectPage(WorkspacePage.Downloads, navContext);
        bool canArchive = StartupPageAdmission.CanSelectPage(WorkspacePage.Archive, navContext);
        bool canMedia = StartupPageAdmission.CanSelectPage(WorkspacePage.Media, navContext);
        bool canTagging = StartupPageAdmission.CanSelectPage(WorkspacePage.Tagging, navContext);
        bool canTaggingSurface = StartupPageAdmission.CanSelectTaggingSurface(navContext);
        bool canBooru = StartupPageAdmission.CanSelectPage(WorkspacePage.Booru, navContext);
        bool canRules = StartupPageAdmission.CanSelectPage(WorkspacePage.Rules, navContext);
        bool canSources = StartupPageAdmission.CanSelectPage(WorkspacePage.Sources, navContext);
        bool canStatus = StartupPageAdmission.CanSelectPage(WorkspacePage.Status, navContext);
        bool canSettings = StartupPageAdmission.CanSelectPage(WorkspacePage.Settings, navContext);
        UpdatePauseControls(ready && !WorkspaceEditorBusy);
        RefreshTray();
        if (_postBookmarksMenu != null) _postBookmarksMenu.IsEnabled = navigationReady;

        SyncEarlySettingsReadiness();
        if (_archivePage != null)
        {
            _archivePage.IsAvailable = ready;
            _archivePage.IsReadable = !_isClosing && _session.CatalogReadable;
        }
        AddUrlButton.IsEnabled = ready && !_importing;
        UrlInput.IsEnabled = ready || (!_restoreCompleted && canDownloads);
        UpdateIntakeSettingsAvailability();
        ThreadsEmptyImportButton.IsEnabled = ready && !_importing;
        BoardsEmptyImportButton.IsEnabled = ready && !_importing;
        SettingsMenuItem.IsEnabled = canSettings;
        DownloadsNavigationButton.IsEnabled = canDownloads;
        SettingsNavigationButton.IsEnabled = canSettings;
        ArchiveNavigationButton.IsEnabled = canArchive;
        MediaNavigationButton.IsEnabled = canMedia;
        BooruNavigationButton.IsEnabled = canBooru;
        TaggingNavigationButton.IsEnabled = canTagging;
        if (_mediaPage != null) _mediaPage.IsAvailable = ready;
        RulesNavigationButton.IsEnabled = canRules;
        SourcesNavigationButton.IsEnabled = canSources;
        RefreshReadingResumeState();
        // The pages' entries of the footer's More menu (the ⋯ menu holds none): they follow their footer buttons.
        SetMoreMenuItemEnabled("nav.sources", canSources);
        SetMoreMenuItemEnabled("nav.archive", canArchive);
        SetMoreMenuItemEnabled("nav.media", canMedia);
        SetMoreMenuItemEnabled("nav.tagging", canTaggingSurface);
        SetMoreMenuItemEnabled("nav.booru", canBooru);
        RefreshReaderGroupsEntry(); // URSA-12 shared session-readiness refresh.
        SetMoreMenuItemEnabled("nav.rules", canRules);
        StatusNavigationButton.IsEnabled = canStatus;
        TitleBarProblems.IsEnabled = canStatus;
        TransferSpeed.IsEnabled = canStatus;
        TitleBarActiveDownloads.IsEnabled = TitleBarStorageProgress.IsEnabled = canDownloads;
        SetMoreMenuItemEnabled("nav.status", canStatus);
        ToolsNavigationButton.IsEnabled = HasSelectableMoreMenuItem();
        SyncStatusSegmentAvailability();
        if (_clipboardMenuItem != null)
        {
            _clipboardMenuItem.IsEnabled = navigationReady && !_importing;
        }
        WorkspaceModeComboBox.IsEnabled = navigationReady;
        ThemeToggleButton.IsEnabled = navigationReady;
        RefreshWorkViewMenu();
        ForwardStartupCapabilities();
        PromoteStartupPlaceholderIfNeeded();
        RefreshDiagnosticPage();
        RefreshSourcesPage();
        RefreshWorkspace();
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
                actions: [new(() => Texts.T("plugins.repair.action"), ReviewStartupPluginRepairsAsync)]);
        }

        _knownWarnings.Clear();
        _knownWarnings.UnionWith(currentWarnings);
    }

    private void ShowNumericRepairAfterActivation(object? sender, EventArgs e)
    {
        Activated -= ShowNumericRepairAfterActivation;
        ShowNumericRepairNotice();
    }

    private void ShowNumericRepairNotice()
    {
        if (_config.TakeNumericRepairNotice() is not { } message) return;
        ShowNotification(Texts.T("settings.load.numericRepairTitle"), message, NotificationType.Warning,
            operation: "config.numeric-repair");
    }

    private async Task RestoreSessionAsync()
    {
        if (_session.Startup is { } startup && (!await startup.Handoff || _isClosing)) return;
        _session.InterruptedTransferDecision = (operations, token) => Dispatcher.UIThread.InvokeAsync(
            () => DecideInterruptedTransfersAsync(operations)).WaitAsync(token);
        await _session.StartAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isClosing) return;
            RefreshSession();
            _restoreCompleted = _session.Projection.View.State == DesktopSessionState.Ready;
            _session.SetDownloadCompletionTracking(_restoreCompleted && _config.SystemNotifyDownloads);
            if (_restoreCompleted)
            {
                StartPluginRecoveryNotices();
                StartMediaTrashRetention();
            }
            if (_selectedPage == WorkspacePage.Settings) _settingsEditor?.RefreshVisibleBooruAccounts();
            if (!_restoreCompleted)
            {
                EnsureVisibleForStartupDialog();
                ShowNotification(Texts.T("restore.title"),
                    Texts.T("restore.failure", _session.StartupError ?? string.Empty), NotificationType.Error, operation: "session.restore");
            }
            else ShowPendingStorageConfirmationNotice();
            if (_session.BoardAdmissionRecovered)
                ShowNotification(Texts.T("notification.session"), Texts.T("boardAdmission.recoveredBackup"),
                    NotificationType.Warning, operation: "session.warning");
            SyncBooruNavigation();
            UpdateInteractionState();
            RefreshWorkViewNotice();
            OpenActions.Start(OfferWhatsNewAfterUpgradeIfNeededAsync, "about.whatsNew.upgrade");
            NotifyFavoritesUnreadable();
            TryOfferFirstRunSetup();
        });
        // The restore body has returned from its existing UI continuation, independently of any
        // render observer. On an exception this remains unobserved, rather than inventing success.
        FinishStartupUiGapSampling();
        if (_restoreCompleted) RecordLivePromoted("downloads");
        RecordStartupTiming(StartupTimingPoint.ShellRestoreCompleted);
        _session.Startup?.Mark(_restoreCompleted ? "shell-session-ready" : "shell-session-not-ready");
    }

    private bool _firstRunSetupScheduled;
    private Task? _firstRunSetupSettled;
    private Task _startupProfileDecision = Task.CompletedTask;
    internal Task StartupProfileDecision
    {
        get => _startupProfileDecision;
        set
        {
            Task decision = value ?? Task.CompletedTask;
            _startupProfileDecision = decision;
            if (!_isClosing) UpdateInteractionState();
            if (!decision.IsCompleted)
            {
                _ = decision.ContinueWith(
                    _ => Dispatcher.UIThread.Post(() =>
                    {
                        if (!_isClosing) UpdateInteractionState();
                    }),
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default);
            }
        }
    }

    private void TryOfferFirstRunSetup()
    {
        if (_firstRunSetupScheduled || !_hasOpened || !_restoreCompleted || _isClosing
            || !FirstRunSetupCoordinator.CanOffer(_config, _session.State)) return;
        _firstRunSetupScheduled = true;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _firstRunSetupSettled = settled.Task;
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
            finally { settled.TrySetResult(); }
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

    private async Task<bool> SubmitInputAsync(string? input, InlineExperimentalAdmissions? inline = null,
        ExternalUrlAdmission? external = null)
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
            allAccepted = await SubmitAdmissionBatchAsync(input, inline, external);
            bool fromClipboard = external == null && string.IsNullOrWhiteSpace(input);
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
        catch (OperationCanceledException) when (external?.Token.IsCancellationRequested == true)
        {
            throw;
        }
        catch (OperationCanceledException) when (_isClosing)
        {
            return false;
        }
        catch (DesktopSessionBusyException exception)
        {
            _admissionFailure = true;
            external?.Finish(UrlResult.Busy);
            Log.Warning(exception, "The session was busy while adding URLs.");
            ShowNotification(Texts.T("notification.error"), Texts.T("admission.sessionBusy"), NotificationType.Error,
                context: DesktopLog.RedactText(MeowChan.Booru.DanbooruAddress.RedactForLog(input)), operation: "admission.busy");
            return false;
        }
        catch (Exception exception)
        {
            Log.Error(exception, external == null ? "Failed to read URLs from the clipboard." : "External URL admission failed.");
            if (_isClosing) return false;
            _admissionFailure = true;
            if (external == null)
                ShowNotification(Texts.T("notification.error"), Texts.T("clipboard.readFailed"), NotificationType.Error, operation: "clipboard.read");
            else
                ShowNotification(Texts.T("notification.error"), Texts.T("admission.failed"), NotificationType.Error, operation: "profile.activation.add");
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
        if (_archivePage?.IsInlineMediaTagSource(e.Source) == true) return;
        if (RouteWorkspaceShortcut(e)) return;
        if (e.Handled || HasBlockingPageDecision() || !IsEnabled || (_gallery != null && !_gallerySuspended)) return;
        if (_largeReaderOpen)
        {
            RoutePaneCycle(e);
            return;
        }
        if (!IsNativeShortcutSource(e.Source))
        {
            if (CommandBindings.Matches(e, "input.focus-url"))
            {
                e.Handled = true;
                if (NavigateWorkspace(WorkspacePage.Downloads)) UrlInput.Focus();
                return;
            }
            if (CommandBindings.Matches(e, "watch.import-clipboard") && _restoreCompleted && _selectedPage == WorkspacePage.Downloads
                && CanExecuteShellPowerCommand(e.Source, e.Key))
            {
                e.Handled = true;
                await ImportClipboardAsync();
                return;
            }
        }
        RoutePaneCycle(e);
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
        WorkspaceToasts.SetPresentationHidden(hidden);
        if (hidden)
        {
            if (_workspaceInitialized) ReleaseLargeInspectorProjection();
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
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isClosing || ShellHiddenNow || !_mediaWorkspaceSelected) return;
                    page.ResumeVisiblePanel();
                    RememberMediaProjection();
                    OpenActions.Start(() => page.ActivateAsync(rebuild: TakePendingLegacyMediaRebuild()), "media.restore");
                }, DispatcherPriority.Background);
            }
            if (_selectedPage == WorkspacePage.Archive || _largeReaderOpen) _archivePage?.ResumeAfterHidden();
            if (_selectedPage == WorkspacePage.Tagging) _taggingPage?.ResumeVisiblePanel();
            if (_selectedPage == WorkspacePage.Booru) _booruPage?.RestoreVisibleBitmaps();
            if (_selectedPage == WorkspacePage.Settings) ResumeDeferredSettingsActivation();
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

    // The tray is registered while the splash still owns the desktop lifetime's main window.
    private bool CanRunTrayWindowAction => _hasOpened && !_isClosing;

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
            if (CanRunTrayWindowAction) RestoreWindow();
        };
        menu.Items.Add(openItem);
        AddTrayStatsItems(menu);
        NativeMenuItem folderItem = CreateTrayCommandItem("location.open-folder");
        _trayFolderItem = folderItem;
        folderItem.Click += (sender, e) => OpenDirectory(_config.DownloadPath);
        menu.Items.Add(folderItem);
        _clipboardMenuItem = CreateTrayCommandItem("watch.import-clipboard");
        _clipboardMenuItem.Click += async (sender, e) =>
        {
            if (CanRunTrayWindowAction) await ImportClipboardFromTrayAsync();
        };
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
        exitItem.Click += async (sender, e) =>
        {
            if (CanRunTrayWindowAction) await CloseApplicationAsync();
        };
        menu.Items.Add(exitItem);
        trayIcon.Menu = menu;
        RefreshTray();
        trayIcon.Clicked += (sender, e) =>
        {
            if (!CanRunTrayWindowAction) return;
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

        RestoreMacOwnedWindows();
        Activate();
        ResumeDeferredTrayStartup();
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
        if ((e.Property == IsVisibleProperty || e.Property == WindowStateProperty)
            && TrayWindowShown && !_startedInTrayPending)
            ResumeDeferredTrayStartup();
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
        string role = icon ?? CommandCatalog.Get(command).Icon;
        IconRuntime.FollowNative(item, role, () => OperatingSystem.IsWindows() ? ThemePreference.IsDark(ActualThemeVariant)
            : _trayPlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark);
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
            bool enabled = TrayMenuModel.PauseEnabled(_restoreCompleted, WorkspaceEditorBusy, _session.Projection.IsPauseTransitioning)
                || (!WorkspaceEditorBusy && _session.CanPauseBeforeReady);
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
        RefreshTrayNavigationAvailability();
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

    internal Func<string, Task>? OpenLocationForTests { get; set; }

    private void OpenTarget(string target) => OpenTarget(target, null);
    private async void OpenTarget(string target, Action<string>? localError)
    {
        try
        {
            await (OpenLocationForTests?.Invoke(target) ?? ExternalLauncher.OpenAsync(target));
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

    private void OnThreadPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedPage == WorkspacePage.Downloads) RecordStartupInputAccepted(WorkspacePage.Downloads);
        SelectDownloadContextRow(sender, e);
    }

    private void OnBoardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedPage == WorkspacePage.Downloads) RecordStartupInputAccepted(WorkspacePage.Downloads);
        SelectDownloadContextRow(sender, e);
    }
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
            int mediaTagListHeightBefore = ConfiguredMediaTagListHeight();
            int mediaTileGapBefore = ConfiguredMediaTileGap();
            string readerColorSchemeBefore = _config.ReaderColorScheme;
            double readerFontDipBefore = _config.EffectiveReaderFontDip;
            bool readingFilesCleanedUp = await _session.ApplySettingsAsync(candidate);
            LocalMediaPreviewPrivacy.Apply(_config);
            WorkspaceToasts.Configure(_config);
            _session.SetDownloadCompletionTracking(!_isClosing && _config.SystemNotifyDownloads);
            if (_session.BackgroundWork.DeferBackgroundWork) _mediaPage?.DeferAudioProbe();
            _booruPage?.View.RefreshTabTitles();
            if (candidate.ImportedSettings is { } imported)
                ApplyImportedViewPreferences(imported);
            ApplyMediaLayoutAfterSettings(mediaTagListWidthBefore, mediaTagListHeightBefore, mediaTileGapBefore);
            ForgetDesiredGalleryLayout(); // N3: the applied settings hold the layout now (a failed earlier write must not mask a reset)
            InvalidateReadingResumeState();
            ApplyAppearance();
            if (readerColorSchemeBefore != _config.ReaderColorScheme || readerFontDipBefore != _config.EffectiveReaderFontDip)
                _archivePage?.RefreshReaderViewFlyout();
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
        ApplySystemAppearance();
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
            MeowChan.Desktop.Motion.MotionRuntime.SetCategories(_config.MotionCategories);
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
            RefreshWorkspaceModeTooltip(WorkspaceModeComboBox);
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
            ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(exception)), NotificationType.Error, operation: "preferences.appearance");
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
        UpdateWorkspaceWindowTitle();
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
        if (_session.State == DesktopSessionState.Starting)
        {
            await PauseDownloadsDuringStartupAsync();
            return;
        }
        if (!_restoreCompleted || WorkspaceEditorBusy || _session.Projection.IsPauseTransitioning) return;
        _applyingPreferences = true;
        try { UpdateInteractionState(); await _session.SetPausedAsync(!_session.Projection.IsPaused); }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(exception)), NotificationType.Error, operation: "preferences.pause");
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
