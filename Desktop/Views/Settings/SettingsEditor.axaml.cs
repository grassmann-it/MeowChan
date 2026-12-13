using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;

namespace MeowChan
{
    public partial class SettingsEditor : UserControl, INotifyPropertyChanged, IShortcutDraftHost, IDisposable
    {
        /// <summary>The limits of the tag panel's suggestion box, read by the XAML so it never repeats the numbers (the Config constants are internal).</summary>
        public static decimal QuickTagPanelSuggestionLimitMinimum => Config.QuickTagPanelSuggestionLimitMinimum;
        public static decimal QuickTagPanelSuggestionLimitMaximum => Config.QuickTagPanelSuggestionLimitMaximum;
        public static IMultiValueConverter NumericActionNameConverter { get; } =
            new FuncMultiValueConverter<object?, string>((IReadOnlyList<object?> values) =>
                values.Count == 2 && values[0] is string format && values[1] is string field
                    ? string.Format(CultureInfo.CurrentCulture, format, field) : string.Empty);

        // Settings binds to LanguageChoices to refresh the hint whenever it rebuilds its localized labels.
        public static IValueConverter AppearanceHelp { get; } = new AppearanceHelpConverter();

        private sealed class AppearanceHelpConverter : IValueConverter
        {
            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                parameter is string key ? Texts.T(key) : AvaloniaProperty.UnsetValue;

            public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private readonly Config _config;
        private readonly Func<Config, Task>? _applySettings;
        private readonly bool _applySettingsPublishesConfig;
        private readonly Func<Task>? _forgetReadingPosition;
        private readonly bool _closeOnDiscard;
        private readonly bool _marketplaceEnabled = DesktopFeatureFlags.MarketplaceEnabled;
        private readonly bool _localTaggerEnabled = DesktopFeatureFlags.LocalTaggerEnabled;
        private readonly bool _showMinimizeToTray = WindowChrome.ShowsOwnCaptionButtons(WindowChrome.Mode);
        private bool _rememberReadingPosition;
        private bool _monitorClipboardUrls;
        private bool _submitUrlsOnPaste;
        private string _downloadPath = string.Empty;
        private decimal? _recheckTimer;
        private decimal? _maxParallelDownloads;
        private decimal? _parallelDownloadsSafetyLimit;
        private decimal? _parallelDownloadsPerSource;
        private decimal? _bandwidthLimiterMB;
        private bool _saveUrlsOnExit;
        private bool _showBoardAdmissionWizard;
        private bool _minimizeToTray;
        private bool _closeToTray;
        private bool _startInTray;
        private bool _isBusy;
        private bool _isClosed;
        private bool _draftReady;
        private bool _shortcutValidationBlocked;
        private Button? _goToFieldButton;
        private bool _errorRevealPending;
        private bool _suppressPassiveErrorReveal;
        private long _errorRevealRevision;
        private bool _refreshingLanguageLabels;
        private string? _errorMessage;
        private LocalizedMessage? _errorMessageState;
        private LocalizedMessage? _statusMessageState;

        // Only app-owned wrappers are localized; provider/exception arguments stay verbatim.
        private sealed record LocalizedMessage(string Key, object?[] Arguments)
        {
            public string Render() => Texts.T(Key, Arguments);
        }

        private void SetErrorMessage(string? key, params object?[] arguments)
        {
            _errorMessageState = key == null ? null : new LocalizedMessage(key, arguments);
            ErrorMessage = _errorMessageState?.Render();
        }

        // A success message describes the saved draft only; a later real edit must not keep promising it.
        // "settings.reset.done" and "settings.transfer.imported" are such messages too: they name the draft state at that moment.
        private void RetireSavedStatus()
        {
            // Language refresh rebinds controls while the same draft is displayed.
            if (_refreshingLanguageLabels) return;
            if (_statusMessageState?.Key is "settings.saved" or "settings.userThemes.saved" or "settings.userThemes.exported"
                or "settings.reset.done" or "settings.transfer.imported")
                SetStatusMessage("settings.unsaved");
        }

        private void SetStatusMessage(string? key, params object?[] arguments)
        {
            _statusMessageState = key == null ? null : new LocalizedMessage(key, arguments);
            StatusMessage = _statusMessageState?.Render();
        }

        private void RefreshLocalizedMessages()
        {
            if (_errorMessageState != null) ErrorMessage = _errorMessageState.Render();
            if (_statusMessageState != null) StatusMessage = _statusMessageState.Render();
            else Raise([nameof(BusyStatusMessage)]);
        }
        private SettingsChoice? _selectedTheme;
        private SettingsChoice? _selectedAnimations;
        private SettingsChoice? _selectedWorkspaceMode;
        private LanguageInfo? _selectedLanguage;
        private bool _compactDensity;
        private bool _initialCompactDensity;
        private string _initialReadingFontSize = "Normal";
        private string _initialWorkspaceMode = "Barebones";
        private int _initialVideoVolume;
        private GalleryPlaybackPreferences _initialGalleryPlayback = new();
        private SettingsChoice? _selectedGalleryPlaybackMode;
        private decimal? _gallerySlideshowSeconds = 5;
        private bool _galleryMediaFocus;
        private bool _galleryOverlayControls;
        private bool _galleryOverlayPostContext;
        private SettingsChoice? _selectedReadingFontSize;
        private SettingsChoice? _selectedReaderPostWidth;
        private bool _videoAutoplay;
        private readonly ToggleSwitch? _videoAutoplayInput;
        private bool _videoStartMuted;
        private int _videoVolume;
        private bool _showShortcutHelp;
        private bool _showInformationNotifications = true;
        private bool _showWarningNotifications = true;
        private bool _showErrorNotifications = true;
        private bool _automaticUpdateChecks;
        private bool _includePrereleaseUpdates;
        private decimal? _minimumFreeSpaceGiB;
        private UpdateSession? _updates;
        internal UpdateSession? Updates
        {
            get => _updates;
            set
            {
                if (_updates != null) _updates.Changed -= OnUpdateStateChanged;
                _updates = value;
                if (_updates != null) _updates.Changed += OnUpdateStateChanged;
                OnUpdateStateChanged();
            }
        }

        private void OnUpdateStateChanged() => Dispatcher.UIThread.Post(() =>
        {
            if (_isClosed) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdatesDisabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdatesEnabled)));
        });
        private decimal? _productionWorkers;
        private decimal? _workerIdleMinutes;
        private decimal? _sourceHeapMiB;
        private decimal? _filterHeapMiB;
        private decimal? _booruCatalogMiB;
        private decimal? _booruRetryAfterCooldownHours;
        private decimal? _privateTagLimit;
        private decimal? _privateTagFileMiB;
        private decimal? _privateTagCustomKindLimit;
        private decimal? _privateTagParentLimit;
        private decimal? _savedMediaFilterLimit;
        private decimal? _mediaIndexCacheMiB;
        private decimal? _writerManifestCacheMiB;
        private decimal? _journalStartupCacheMiB;
        private decimal? _favoriteEntryLimit;
        private decimal? _favoriteFileLimitMiB;
        private decimal? _postBookmarkLimit;
        private decimal? _savedSearchLimit;
        private decimal? _readerGroupLimit;
        private decimal? _profileRegistryLimit;
        private decimal? _sourcesWatchPreviewRows;
        private decimal? _exportConfirmFiles;
        private decimal? _exportConfirmGiB;
        private decimal? _posterCacheLimitMiB;
        private decimal? _posterCacheFileLimit;
        private decimal? _audioProbeCacheLimitMiB;
        private decimal? _audioProbeCacheEntries;
        private decimal? _thumbnailCacheTiles;
        private decimal? _clipboardUrlLimit;
        private decimal? _clipboardTextLimitKiB;
        private decimal? _galleryImageCacheMiB;
        private decimal? _galleryPreloadAhead;
        private decimal? _galleryPreloadBehind;
        private decimal? _imageTileDiskCacheMiB;
        private decimal? _pixelBufferReleaseSeconds;
        private decimal? _importMaxFilesPerBatch;
        private decimal? _importMaxBatchGiB;
        private decimal? _importMaxFileMiB;
        private decimal? _importMaxTotalFiles;
        private decimal? _importMaxTagsPerBatch;
        private decimal? _importMaxBatches;
        private decimal? _mediaIndexMaxEntries;
        private decimal? _mediaIndexMaxThreads;
        private decimal? _importCatalogLimitMiB;


        public IReadOnlyList<SettingsChoice> ThemeChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<SettingsChoice> AnimationsChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<SettingsChoice> ReadingFontSizeChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<SettingsChoice> ReaderPostWidthChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<SettingsChoice> GalleryPlaybackModeChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<SettingsChoice> WorkspaceChoices { get; private set; } = Array.Empty<SettingsChoice>();
        public IReadOnlyList<LanguageInfo> LanguageChoices { get; private set; } = Array.Empty<LanguageInfo>();

        public new event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? BusyChanged;
        public event EventHandler? Saved;
        public event EventHandler? Cancelled;
        private bool _canEditDraft = true;
        private bool _canApplySettings = true;
        private Config? _importedSettings;
        private System.Text.Json.Nodes.JsonObject? _importedFormBaseline;
        private bool _saveButtonPendingApplied;
        private readonly Dictionary<Control, IDisposable> _commitGateHandles = new();
        private readonly HashSet<string> _compactCategories = new(StringComparer.Ordinal);
        private const double FormWidthHysteresis = 24;
        private const double FormFieldWidth = 400;
        private const double FormSwitchLabelWidth = 440;
        private bool _formWide;
        private double _lastContentWidth = double.NaN;
        private bool? _lastLayoutNarrow;
        private string? _statusMessage;
        private Action? _returnToWorkspace;
        private string _settingsReturnLabelKey = "quicksettings.reader.return";

        /// <summary>Shell opt-in so early startup keeps drafts editable while commit/apply waits for readiness.</summary>
        internal Func<bool>? AllowEarlyDraftEditing { get; set; }

        public bool CanEditDraft
        {
            get => _canEditDraft;
            set => ApplyAvailability(value, _canApplySettings);
        }

        public bool CanApplySettings
        {
            get => _canApplySettings;
            set => ApplyAvailability(_canEditDraft, value);
        }

        public bool CanCommit => CanApplySettings && !IsBusy;

        public bool IsAvailable
        {
            get => _canEditDraft && _canApplySettings;
            set => ApplyAvailability(value || (AllowEarlyDraftEditing?.Invoke() == true), value);
        }

        internal void SetStartupAvailability(bool canEditDraft, bool canApplySettings, bool? storageRelocationReady = null, bool? pluginsReady = null)
        {
            bool storageChanged = storageRelocationReady.HasValue && _downloadStorageReady != storageRelocationReady.Value;
            if (storageRelocationReady.HasValue) _downloadStorageReady = storageRelocationReady.Value;
            bool pluginsChanged = pluginsReady.HasValue && _pluginsReady != pluginsReady.Value;
            if (pluginsReady.HasValue) _pluginsReady = pluginsReady.Value;
            ApplyAvailability(canEditDraft, canApplySettings);
            if (_isClosed) return;
            if (storageChanged) UpdateDownloadStorageAvailability();
            if (pluginsChanged) OnPluginsReadinessChanged();
        }

        private void ApplyAvailability(bool canEditDraft, bool canApplySettings)
        {
            bool oldAvailable = _canEditDraft && _canApplySettings;
            bool newAvailable = canEditDraft && canApplySettings;
            bool draftChanged = _canEditDraft != canEditDraft;
            bool applyChanged = _canApplySettings != canApplySettings;
            bool availableChanged = oldAvailable != newAvailable;
            if (!draftChanged && !applyChanged)
            {
                if (!_isClosed) UpdateCommitControlsAvailability();
                return;
            }
            _canEditDraft = canEditDraft;
            _canApplySettings = canApplySettings;
            if (draftChanged)
            {
                _draftRevision++;
                RetireSavedStatus();
                _destinationWait?.Cancel();
                _destinationStatus = null;
                if (!canEditDraft)
                {
                    CloseOpenMenus();
                    _settingsExportCancellation?.Cancel();
                    _settingsImportCancellation?.Cancel();
                }
            }
            if (!_isClosed)
            {
                if (draftChanged)
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanEditDraft)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditable)));
                    if (_config != null)
                    {
                        NotifyDestinationPreviewChanged();
                        NotifyDestinationStatusChanged();
                    }
                }
                if (applyChanged)
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanApplySettings)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanCommit)));
                }
                if (availableChanged)
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BusyStatusMessage)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanForgetReadingPosition)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PostFilterRuleLimitHint)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PostFilterRuleLimitHelp)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BooruTabSourcePrefixHint)));
                RaiseAccentColorEditability();
                RaisePersonalAppearanceResetAvailability();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanResetGalleryFrameDirectory)));
                UpdateResetControlsAvailability();
                UpdateGoToFieldButton();
                UpdateCommitControlsAvailability();
            }
        }

        private void SetControlCommitGate(Control? control, bool blocked, string? blockedTooltip = null, bool clearTipOnRelease = true)
        {
            if (control == null || _isClosed) return;
            if (blocked)
            {
                if (!_commitGateHandles.ContainsKey(control))
                {
                    if (control.SetValue(InputElement.IsEnabledProperty, false, BindingPriority.Animation) is { } handle)
                        _commitGateHandles[control] = handle;
                }
                if (blockedTooltip != null)
                {
                    ToolTip.SetShowOnDisabled(control, true);
                    ToolTip.SetTip(control, blockedTooltip);
                }
                else if (clearTipOnRelease)
                {
                    control.ClearValue(ToolTip.TipProperty);
                }
            }
            else if (_commitGateHandles.Remove(control, out IDisposable? handle))
            {
                handle.Dispose();
                if (clearTipOnRelease)
                    control.ClearValue(ToolTip.TipProperty);
            }
        }

        private void ReleaseAllCommitGates()
        {
            foreach (IDisposable handle in _commitGateHandles.Values)
                handle.Dispose();
            _commitGateHandles.Clear();
        }

        private void ApplySaveButtonPendingPresentation()
        {
            if (_isClosed) return;
            bool pendingStartup = CanEditDraft && !CanApplySettings;
            if (pendingStartup)
            {
                _saveButtonPendingApplied = true;
                string reason = SettingsStatusEarlyCatalog.T("settings.early.savePending");
                ToolTip.SetShowOnDisabled(SaveSettingsButton, true);
                ToolTip.SetTip(SaveSettingsButton, reason);
                AutomationProperties.SetHelpText(SaveSettingsButton, reason);
            }
            else if (_saveButtonPendingApplied)
            {
                _saveButtonPendingApplied = false;
                CommandBindings.ApplyLabeled(SaveSettingsButton, "settings.save", SaveLabel, describe: null, wrapLabel: true);
                if (CommandCatalog.ShortcutTooltipDisplay("settings.save") is null)
                    SaveSettingsButton.ClearValue(ToolTip.TipProperty);
                AutomationProperties.SetHelpText(SaveSettingsButton, SettingsSaveHint);
            }
        }

        private void UpdateCommitControlsAvailability()
        {
            if (_isClosed) return;
            bool startupPending = CanEditDraft && !CanApplySettings;
            SetControlCommitGate(SaveSettingsButton, !CanCommit, blockedTooltip: null, clearTipOnRelease: false);
            ApplySaveButtonPendingPresentation();

            string? pendingReason = startupPending ? SettingsStatusEarlyCatalog.T("settings.early.actionPending") : null;
            bool actionBlocked = !CanCommit;
            SetControlCommitGate(ForgetReadingPositionButton, actionBlocked && _forgetReadingPosition != null, pendingReason);
            SetControlCommitGate(ThemeColorsButton, actionBlocked, pendingReason);
            SetControlCommitGate(CreateThemeButton, actionBlocked, pendingReason);
            SetControlCommitGate(ImportThemeButton, actionBlocked, pendingReason);
            SetControlCommitGate(ImportDesktopThemeButton, actionBlocked, pendingReason);
            SetControlCommitGate(RemoveThemeButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotLightButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotDarkButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotSingleButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotSepiaButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotTrayLightButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotTrayDarkButton, actionBlocked, pendingReason);
            SetControlCommitGate(MascotResetButton, actionBlocked, pendingReason);
            UpdateDownloadStorageAvailability();
            UpdateMarketplaceAvailability();
            UpdateMediaFoldersAvailability();
        }

        public bool IsEditable => CanEditDraft && !IsBusy;
        public string? BusyStatusMessage => IsBusy ? Texts.T("feedback.working")
            : StatusMessage ?? (HasDraftChangesForStatus()
                ? (CanApplySettings ? Texts.T("settings.unsaved") : SettingsStatusEarlyCatalog.T("settings.early.savePending"))
                : (CanEditDraft && !CanApplySettings ? SettingsStatusEarlyCatalog.T("settings.early.draftBanner") : null));
        public string? StatusMessage
        {
            get => _statusMessage;
            private set
            {
                SetField(ref _statusMessage, value, nameof(StatusMessage));
                if (!_isClosed)
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BusyStatusMessage)));
            }
        }

        private bool HasDraftChangesForStatus()
        {
            if (_isClosed || !_draftReady) return false;
            if (HasUnsavedChanges) return true;
            return SelectedWorkspaceMode is { } mode && !string.Equals(mode.Value, _config.WorkspaceMode, StringComparison.Ordinal)
                || SelectedLanguage is { } language && !string.Equals(language.Code, _config.Language, StringComparison.OrdinalIgnoreCase)
                || NumberDraftChanged(ReserveInput, MinimumFreeSpaceGiB, _config.MinimumFreeSpaceGiB)
                || AutomaticUpdateChecks != _config.AutomaticUpdateChecks
                || IncludePrereleaseUpdates != _config.IncludePrereleaseUpdates
                || ShowInformationNotifications != _config.ShowInformationNotifications
                || ShowWarningNotifications != _config.ShowWarningNotifications
                || ShowErrorNotifications != _config.ShowErrorNotifications
                || NumberDraftChanged(WorkViewSwitchNoticeSecondsInput, WorkViewSwitchNoticeSeconds, _config.WorkViewSwitchNoticeSeconds)
                || ShowBooruActions != _config.ShowBooruTools;
        }

        private void NotifyDraftStatusChanged()
        {
            if (!_isClosed && _draftReady)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BusyStatusMessage)));
        }

        public SettingsEditor() : this(new Config())
        {
        }

        /// <param name="applySettings">Commits the validated candidate and applies it to the running session. The compatibility host can omit this to save an isolated profile directly.</param>
        public SettingsEditor(Config config, Func<Config, Task>? applySettings = null, Func<Task>? forgetReadingPosition = null, bool closeOnDiscard = false)
            : this(config, applySettings, forgetReadingPosition, closeOnDiscard, applySettingsPublishesConfig: false)
        {
        }

        // The shell session publishes its reconciled settings into the same Config this editor reads.
        internal SettingsEditor(Config config, Func<Config, Task>? applySettings, Func<Task>? forgetReadingPosition,
            bool closeOnDiscard, bool applySettingsPublishesConfig)
        {
            ArgumentNullException.ThrowIfNull(config);
            InitializeComponent();
            _mountedCategory = SettingsInterfacePage;
            BandwidthInput.RejectDraft = (text, rate) => Config.IsBandwidthRoundedToZero(text, rate) ||
                !Config.TryConvertBandwidthMiB(rate, out _);
            _videoAutoplayInput = VideoAutoplayFieldLabel.FindLogicalAncestorOfType<Grid>()?.Children.OfType<ToggleSwitch>().FirstOrDefault();
            if (_videoAutoplayInput != null) _videoAutoplayInput.Name = "VideoAutoplayInput";
            MarketplaceSettingsRow.IsVisible = _marketplaceEnabled;
            SettingsLocalTaggerLimits.IsVisible = _localTaggerEnabled;
            MinimizeToTrayRow.IsVisible = _showMinimizeToTray;
            InitializeBooruListFields();
            InitializeResetIcons();
            InitializeValidationJumpButton();
            WorkViewElement.SetId(SettingsMoreButton, "settings.more");
            CommandBindings.EnsureIconBeforeText(ThemeColorsButton, "droplet", wrapLabel: true);
            CommandBindings.EnsureIconBeforeText(SettingsReaderReturn, "arrow-left");
            CommandBindings.ShowIconBeforeText(CreateThemeButton, "plus", wrapLabel: true);
            CommandBindings.ShowIconBeforeText(ImportThemeButton, "download-cloud");
            CommandBindings.ShowIconBeforeText(ExportThemeButton, "upload", wrapLabel: true);
            CommandBindings.ShowIconBeforeText(ExportThemePackButton, "upload", wrapLabel: true);
            CommandBindings.ShowIconBeforeText(RemoveThemeButton, "minus", wrapLabel: true);
            CommandBindings.EnsureIconBeforeText(ManageDownloadStorageButton, "hard-drive", wrapLabel: true);
            CommandBindings.EnsureIconBeforeText(GalleryFrameDirectoryBrowseButton, CommandCatalog.Get("settings.browse-folder").Icon, wrapLabel: true);
            CommandBindings.EnsureIconBeforeText(MarketplaceSettingsButton, CommandCatalog.Get("navigation.sources").Icon);
            CommandBindings.EnsureIconBeforeText(GalleryLayoutResetButton, "rotate-ccw");
            CommandBindings.EnsureIconBeforeText(ForgetReadingPositionButton, "x-circle");
            CommandBindings.EnsureIconBeforeText(CheckDestinationButton, "check", wrapLabel: true);
            CommandBindings.EnsureIconBeforeText(ProfileFolderOpenButton, CommandCatalog.Get("location.open-folder").Icon);
            CommandBindings.EnsureIconBeforeText(CancelDestinationCheckButton, "x");
            WorkspaceModeHelpButton.Source = HelpSources.WorkViews;
            FooterLayoutHelpButton.Source = () => new HelpContent(
                Texts.T("settings.footer.title"),
                [PlatformKeyNames.FooterShortcutsHelp(), Texts.T("settings.footer.booruHint")],
                []);
            _config = config;
            LoadSettingsColumnsWidth(config);
            ShortcutsEditor.Load(config.ShortcutBindings);
            ShortcutsEditor.Host = this;
            ShortcutsEditor.DraftEdited += (_, _) =>
            {
                _shortcutValidationBlocked = false;
                RetireSavedStatus();
                UpdateGoToFieldButton();
                NotifyDraftStatusChanged();
            };
            _initialCompactDensity = config.CompactDensity;
            _initialReadingFontSize = config.ReadingFontSize;
            _initialReaderColorScheme = config.ReaderColorScheme;
            _initialWorkspaceMode = config.WorkspaceMode;
            _initialVideoVolume = config.VideoVolume;
            _applySettings = applySettings;
            _applySettingsPublishesConfig = applySettingsPublishesConfig;
            _forgetReadingPosition = forgetReadingPosition ?? (applySettings == null
                ? () => Task.Run(config.ForgetReadingPositionFile) : null);
            _closeOnDiscard = closeOnDiscard;
            DownloadPath = config.DownloadPath;
            RecheckTimer = config.RecheckTimer;
            MaxParallelDownloads = config.MaxParallelDownloads;
            ParallelDownloadsSafetyLimit = config.ParallelDownloadsSafetyLimit;
            ParallelDownloadsPerSource = config.ParallelDownloadsPerSource;
            SaveUrlsOnExit = config.SaveUrlsOnExit;
            ShowBoardAdmissionWizard = config.ShowBoardAdmissionWizard;
            MinimizeToTray = config.MinimizeToTray;
            CloseToTray = config.CloseToTray;
            StartInTray = config.StartInTray;
            BandwidthLimiterMB = config.BandwidthLimiter / (1024m * 1024m);
            SetCompactDensityWithoutDraftEdit(config.CompactDensity);
            DisableEffectsOnBatteryOrRdp = config.DisableEffectsOnBatteryOrRdp;
            VideoAutoplay = config.VideoAutoplay;
            VideoStartMuted = config.VideoStartMuted;
            VideoVolume = config.VideoVolume;
            SelectVideoDecoding(config.VideoHardwareDecoding);
            ResetGalleryPlaybackDraft();
            ShowShortcutHelp = config.ShowShortcutHelp;
            RememberReadingPosition = config.RememberReadingPosition;
            MonitorClipboardUrls = config.MonitorClipboardUrls;
            SubmitUrlsOnPaste = config.SubmitUrlsOnPaste;
            AutomaticUpdateChecks = config.AutomaticUpdateChecks;
            ShowInformationNotifications = config.ShowInformationNotifications;
            ShowWarningNotifications = config.ShowWarningNotifications;
            ShowErrorNotifications = config.ShowErrorNotifications;
            IncludePrereleaseUpdates = config.IncludePrereleaseUpdates;
            LoadUpdateScheduleDraft(config);
            LoadBudgetsDraft(config);

            LoadStatisticsDraft(config);
            LoadReaderDraft(config);
            LoadReaderTypographyDraft(config);
            LoadBooruSearchDraft(config);
            LoadYtDlpDraft(config);
            LoadTagQueueDraft(config);
            LoadBooruGalleryDraft(config);
            LoadBooruListDraft(config);
            LoadTaggingDraft(config);
            LoadViewerDraft(config);
            LoadExportFilenameTemplateDraft(config);
            LoadQuickTagDraft(config);
            LoadDesignEffectsDraft(config);
            LoadLimitsDraft(config);
            LoadWorkViewSwitchNoticeDraft(config);
            LoadToastDraft(config);
            LoadSystemNotificationsDraft(config);
            LoadReaderFindHistoryDraft(config);
            LoadReaderTagQuickSuggestionDraft(config);
            LoadShutdownLimitDraft(config);
            LoadBulkRetryDraft(config);
            LoadAdaptiveRecheckDraft(config);
            LoadMediaVerificationDraft(config);
            LoadArchiveThumbnailsDraft(config);
            LoadFooterDraft(config);
            LoadEffectsDraft(config);
            LoadWindowMaterialDraft(config);
            LoadPlatformMannersDraft(config);
            LoadViewerBackdropInterfaceDraft(config);
            LoadAccentEffectsDraft(config);
            LoadMascotDraft(config);
            RefreshChoices(config.Theme, config.WorkspaceMode, config.Language);
            InitializeAccentColorPicker();
            DataContext = this;
            InitializePersonalAppearanceInputs();
            ApplyCommandIcons();
            InitializeSectionNavigation();
            InitializeSearch();
            InitializeSettingsRowMenu();
            AddHandler(KeyDownEvent, OnSettingsEscapeKeyDown, RoutingStrategies.Bubble);
            ResetNumber(RecheckTimerInput, RecheckTimer!.Value);
            ResetNumber(ParallelDownloadsInput, MaxParallelDownloads!.Value);
            ResetNumber(ParallelDownloadsSafetyInput, ParallelDownloadsSafetyLimit!.Value);
            ResetNumber(ParallelDownloadsPerSourceInput, ParallelDownloadsPerSource!.Value);
            ResetNumber(BandwidthInput, BandwidthLimiterMB!.Value);
            ResetNumber(GallerySlideshowSecondsInput, GallerySlideshowSeconds!.Value);
            ResetNumber(VideoVolumeInput, VideoVolume);
            InitializeWorkViews();
            InitializeModifiedRows();
            // Attaching the editor should only style and mount the category that is shown.
            DetachInactiveCategories();
            _draftReady = true;

            Texts.Changed += OnLanguageChanged;
            DownloadDestinationValidator.Shared.CleanupFailed += OnDestinationCleanupFailed;
        }

        private void CloseOpenMenus()
        {
            CloseSettingsMoreMenu();
            CloseSectionResetMenu();
            _rowMenu?.Close();
            CloseSearchPanel();
        }

        private void OnSettingsEscapeKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || _isClosed || ShortcutService.IsCapturing || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            if (!IsCheckingDestination) return;
            _destinationWait?.Cancel();
            e.Handled = true;
        }

        private void InitializeSettingsRowMenu()
        {
            _rowTarget = new ContextMenuTarget(SettingsScrollViewer);
            ContextMenuHost host = _rowMenu = new ContextMenuHost(SettingsScrollViewer, ComposeRowMenuForCurrentState,
                fallbackFocus: () => FocusSettingsContent(), resolveOrigin: ResolveRowMenuOrigin);
            // A number field and a combo box keep the key for their own menu elsewhere; on this page the row menu is the more useful one, so it
            // opens from them too. A free-text field (the download folder) keeps its text menu.
            SettingsScrollViewer.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || _isClosed || !IsEditable || !IsContextGesture(e) || e.Source is not Visual source) return;
                if (source.GetSelfAndVisualAncestors().Any(node => node is NumericUpDown or ComboBox)
                    && !source.GetSelfAndVisualAncestors().Any(node => node is ComboBox { IsDropDownOpen: true }))
                {
                    e.Handled = true;
                    host.Show(atPointer: false);
                    ContextClick.ConsumeOpeningKeyRelease(host.OpenMenu, e.Key, (Control?)TopLevel.GetTopLevel(this) ?? this);
                }
            }, RoutingStrategies.Tunnel);
        }

        private ContextMenuBuilder? ComposeRowMenuForCurrentState() =>
            _isClosed || !IsEditable ? null : ComposeRowMenu();

        private Control ResolveRowMenuOrigin()
        {
            if (_rowTarget is { IsPointer: false, Source: Visual source } && FindSettingRow(source) is { Element: Control row }
                && row.IsAttachedToVisualTree() && row.IsEffectivelyVisible)
            {
                return row;
            }
            return SettingsScrollViewer;
        }

        private void InitializeValidationJumpButton()
        {
            Button button = new()
            {
                Name = "SettingsGoToFieldButton",
                Classes = { "subtle" },
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = false
            };
            DockPanel.SetDock(button, Dock.Right);
            AutomationProperties.SetAutomationId(button, "SettingsGoToFieldButton");
            WorkViewElement.SetId(button, "settings.error.go-to-field");
            CommandBindings.EnsureIconBeforeText(button, "crosshair");
            button.Click += (_, _) => FocusInvalidField();
            _goToFieldButton = button;
            RefreshGoToFieldButtonTexts();
            int statusIndex = SettingsFooterStatus.Children.IndexOf(SettingsFooterStatusText);
            if (statusIndex >= 0) SettingsFooterStatus.Children.Insert(statusIndex, button);
            else SettingsFooterStatus.Children.Add(button);
        }

        private void RefreshGoToFieldButtonTexts()
        {
            if (_goToFieldButton == null) return;
            string label = Texts.T("rules.goToField");
            _goToFieldButton.Content = label;
            AutomationProperties.SetName(_goToFieldButton, label);
        }

        private Control? ResolveInvalidFieldTarget()
        {
            if (_firstInvalidInput != null) return _firstInvalidInput;
            if (_shortcutValidationBlocked && ShortcutsEditor.HasIssues) return ShortcutsEditor;
            if (!HasError) return null;
            foreach (string fieldName in _fieldHelpErrors.Keys)
            {
                Control? found = this.FindControl<Control>(fieldName)
                    ?? this.GetLogicalDescendants().OfType<Control>().FirstOrDefault(control => control.Name == fieldName);
                if (found != null) return found;
            }
            if (GallerySlideshowSecondsInputError.IsVisible) return GallerySlideshowSecondsInput;
            if (ExportFilenameTemplateInputError.IsVisible) return ExportFilenameTemplateInput;
            if (DownloadPathInputError.IsVisible) return DownloadPathInput;
            if (GalleryFrameDirectoryInputError.IsVisible) return GalleryFrameDirectoryInput;
            if (YtDlpExecutablePathInputError.IsVisible) return YtDlpExecutablePathInput;
            return null;
        }

        private void UpdateGoToFieldButton()
        {
            if (_goToFieldButton == null || _isClosed) return;
            bool canJump = IsEditable && (HasError || _shortcutValidationBlocked && ShortcutsEditor.HasIssues)
                && ResolveInvalidFieldTarget() != null;
            _goToFieldButton.IsVisible = canJump;
            _goToFieldButton.IsEnabled = canJump;
        }

        /// <summary>Moves focus and scrolls to the first invalid setting field (switching category and expanding collapsed groups if needed).</summary>
        internal bool FocusInvalidField()
        {
            if (_isClosed || !IsEditable) return false;
            Control? target = ResolveInvalidFieldTarget();
            if (target == null) return false;
            _suppressPassiveErrorReveal = false;
            _errorRevealRevision++;
            if (ReferenceEquals(target, ShortcutsEditor))
            {
                SelectCategory("settings.shortcuts");
                if (ShortcutsEditor.MoreGroup is { } shortcutGroup) shortcutGroup.IsExpanded = true;
                ShortcutsEditor.ValidateDraft();
                return true;
            }
            if (IsModifiedFilterActive && IsHiddenByModifiedFilter(target))
                SetModifiedFilterActive(false);
            SelectCategoryContaining(target);
            if (SettingsConditional.HiddenRowsAround(target).Count > 0)
                _conditionalReveal.Reveal(target);
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosed) return;
                NumericUpDown? numeric = target as NumericUpDown;
                string? rawDraft = numeric?.Text;
                for (var parent = target.Parent; parent != null; parent = parent.Parent)
                    if (parent is Expander expander) expander.IsExpanded = true;
                TopLevel.GetTopLevel(target)?.UpdateLayout();
                numeric?.ApplyTemplate();
                if (numeric != null && numeric.Text != rawDraft)
                    numeric.SetCurrentValue(NumericUpDown.TextProperty, rawDraft);
                (target.Parent as Control ?? target).BringIntoView();
                if (numeric != null)
                    numeric.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(text => text.Name == "PART_TextBox")?.Focus(NavigationMethod.Tab);
                else target.Focus(NavigationMethod.Tab);
                VisibleFieldError(target)?.BringIntoView();
            }, DispatcherPriority.Loaded);
            return true;
        }

        public string NotificationsTitle => Texts.T("feedback.settings");
        public string InformationNotificationsLabel => Texts.T("feedback.information");
        public string WarningNotificationsLabel => Texts.T("feedback.warnings");
        public string ErrorNotificationsLabel => Texts.T("feedback.errors");
        public string NotificationsHint => Texts.T("feedback.hint");
        public bool ShowInformationNotifications { get => _showInformationNotifications; set => SetField(ref _showInformationNotifications, value, nameof(ShowInformationNotifications)); }
        public bool ShowWarningNotifications { get => _showWarningNotifications; set => SetField(ref _showWarningNotifications, value, nameof(ShowWarningNotifications)); }
        public bool ShowErrorNotifications { get => _showErrorNotifications; set => SetField(ref _showErrorNotifications, value, nameof(ShowErrorNotifications)); }
        public string UpdatesTitle => Texts.T("updates.title");
        public string AutomaticUpdateChecksLabel => Texts.T("updates.automatic");
        public string IncludePrereleaseUpdatesLabel => Texts.T("updates.prereleases");
        public string UpdatePrivacyHint => Texts.T("updates.privacy");
        public string UpdateDisabledReason => Texts.T("updates.disabled");
        public string UpdateDisabledTooltip => UpdatePresentation.EnvironmentDisableAssignment;
        public bool UpdatesDisabled => Updates?.View.EnvironmentDisabled ?? Environment.GetEnvironmentVariable("MEOWCHAN_DISABLE_UPDATE_CHECK") == "1";
        public bool UpdatesEnabled => !UpdatesDisabled;
        public string ReserveLabel => Texts.T("budgets.reserve");
        public string ReserveHint => NumberHint("budgets.reserveHint", ReserveInput, ResetDefaults.Values.MinimumFreeSpaceGiB);
        public string AdvancedBudgetsLabel => Texts.T("budgets.advanced");
        public string StorageLimitsLabel => Texts.T("settings.storageLimits");
        public string StorageLimitsIntro => Texts.T("budgets.intro");
        public string BudgetRestartHint => Texts.T("budgets.nextSession");
        public bool AutomaticUpdateChecks { get => _automaticUpdateChecks; set => SetField(ref _automaticUpdateChecks, value, nameof(AutomaticUpdateChecks)); }
        public bool IncludePrereleaseUpdates { get => _includePrereleaseUpdates; set => SetField(ref _includePrereleaseUpdates, value, nameof(IncludePrereleaseUpdates)); }
        public decimal? MinimumFreeSpaceGiB { get => _minimumFreeSpaceGiB; set => SetField(ref _minimumFreeSpaceGiB, value, nameof(MinimumFreeSpaceGiB)); }
        public string ProductionWorkersLabel => Texts.T("budgets.workers");
        public decimal? ProductionWorkers { get => _productionWorkers; set => SetField(ref _productionWorkers, value, nameof(ProductionWorkers)); }
        public string WorkerIdleMinutesLabel => Texts.T("budgets.idle");
        public decimal? WorkerIdleMinutes { get => _workerIdleMinutes; set => SetField(ref _workerIdleMinutes, value, nameof(WorkerIdleMinutes)); }
        public string SourceHeapMiBLabel => Texts.T("budgets.sourceHeap");
        public decimal? SourceHeapMiB { get => _sourceHeapMiB; set => SetField(ref _sourceHeapMiB, value, nameof(SourceHeapMiB)); }
        public string FilterHeapMiBLabel => Texts.T("budgets.filterHeap");
        public decimal? FilterHeapMiB { get => _filterHeapMiB; set => SetField(ref _filterHeapMiB, value, nameof(FilterHeapMiB)); }
        public string BooruCatalogMiBLabel => Texts.T("budgets.booruCatalog");
        public string BooruCatalogMiBHint => NumberHint("budgets.booruCatalogHint", BooruCatalogMiBInput, ResetDefaults.Values.BooruCatalogLimitMiB);
        public decimal? BooruCatalogMiB { get => _booruCatalogMiB; set => SetField(ref _booruCatalogMiB, value, nameof(BooruCatalogMiB)); }
        public string BooruRetryAfterCooldownHoursLabel => Texts.T("budgets.booruRetryAfterCooldown");
        public string BooruRetryAfterCooldownHoursHint => NumberHint("budgets.booruRetryAfterCooldownHint", BooruRetryAfterCooldownHoursInput, ResetDefaults.Values.BooruRetryAfterCooldownHours);
        public decimal? BooruRetryAfterCooldownHours { get => _booruRetryAfterCooldownHours; set => SetField(ref _booruRetryAfterCooldownHours, value, nameof(BooruRetryAfterCooldownHours)); }
        public string PrivateTagLimitLabel => Texts.T("budgets.privateTags");
        public string PrivateTagLimitHint => NumberHint("budgets.privateTagsHint", PrivateTagLimitInput, ResetDefaults.Values.PrivateTagLimit);
        public decimal? PrivateTagLimit { get => _privateTagLimit; set => SetField(ref _privateTagLimit, value, nameof(PrivateTagLimit)); }
        public string PrivateTagFileMiBLabel => Texts.T("budgets.privateTagFile");
        public string PrivateTagFileMiBHint => NumberHint("budgets.privateTagFileHint", PrivateTagFileMiBInput, ResetDefaults.Values.PrivateTagFileLimitMiB);
        public decimal? PrivateTagFileMiB { get => _privateTagFileMiB; set => SetField(ref _privateTagFileMiB, value, nameof(PrivateTagFileMiB)); }
        public string PrivateTagCustomKindLimitLabel => Texts.T("budgets.privateTagCustomKinds");
        public string PrivateTagParentLimitLabel => Texts.T("budgets.privateTagParentLimit");
        public string SavedMediaFilterLimitLabel => Texts.T("budgets.savedMediaFilterLimit");
        public string PrivateTagCustomKindLimitHint => NumberHint("budgets.privateTagCustomKindsHint", PrivateTagCustomKindLimitInput, ResetDefaults.Values.PrivateTagCustomKindLimit);
        public string PrivateTagParentLimitHint => NumberHint("budgets.privateTagParentLimitHint", PrivateTagParentLimitInput, ResetDefaults.Values.PrivateTagParentLimit);
        public string SavedMediaFilterLimitHint => NumberHint("budgets.savedMediaFilterLimitHint", SavedMediaFilterLimitInput, ResetDefaults.Values.SavedMediaFilterLimit);
        public decimal? PrivateTagCustomKindLimit { get => _privateTagCustomKindLimit; set => SetField(ref _privateTagCustomKindLimit, value, nameof(PrivateTagCustomKindLimit)); }
        public decimal? PrivateTagParentLimit { get => _privateTagParentLimit; set => SetField(ref _privateTagParentLimit, value, nameof(PrivateTagParentLimit)); }
        public decimal? SavedMediaFilterLimit { get => _savedMediaFilterLimit; set => SetField(ref _savedMediaFilterLimit, value, nameof(SavedMediaFilterLimit)); }
        public string MediaIndexCacheMiBLabel => Texts.T("budgets.mediaIndexCache");
        public string WriterManifestCacheMiBLabel => Texts.T("budgets.writerManifestCache");
        public string MediaIndexCacheMiBHint => NumberHint("budgets.mediaIndexCacheHint", MediaIndexCacheMiBInput, ResetDefaults.Values.MediaIndexCacheLimitMiB);
        public string WriterManifestCacheMiBHint => Texts.T("budgets.writerManifestCacheHint",
            ResetDefaults.Values.WriterManifestCacheMiB, WriterManifestCacheMiBMinimum, WriterManifestCacheMiBMaximum);
        public decimal? MediaIndexCacheMiB { get => _mediaIndexCacheMiB; set => SetField(ref _mediaIndexCacheMiB, value, nameof(MediaIndexCacheMiB)); }
        public decimal? WriterManifestCacheMiB { get => _writerManifestCacheMiB; set => SetField(ref _writerManifestCacheMiB, value, nameof(WriterManifestCacheMiB)); }
        public string JournalStartupCacheMiBLabel => Texts.T("budgets.journalStartupCache");
        public string JournalStartupCacheMiBHint => NumberHint("budgets.journalStartupCacheHint", JournalStartupCacheMiBInput, ResetDefaults.Values.JournalStartupCacheMiB);
        public decimal? JournalStartupCacheMiB { get => _journalStartupCacheMiB; set => SetField(ref _journalStartupCacheMiB, value, nameof(JournalStartupCacheMiB)); }
        public string FavoriteEntryLimitLabel => Texts.T("budgets.favoriteEntries");
        public string FavoriteEntryLimitHint => NumberHint("budgets.favoriteEntriesHint", FavoriteEntryLimitInput, ResetDefaults.Values.FavoriteEntryLimit);
        public decimal? FavoriteEntryLimit { get => _favoriteEntryLimit; set => SetField(ref _favoriteEntryLimit, value, nameof(FavoriteEntryLimit)); }
        public string FavoriteFileLimitMiBLabel => Texts.T("budgets.favoriteFile");
        public string FavoriteFileLimitMiBHint => NumberHint("budgets.favoriteFileHint", FavoriteFileLimitMiBInput, ResetDefaults.Values.FavoriteFileLimitMiB);
        public decimal? FavoriteFileLimitMiB { get => _favoriteFileLimitMiB; set => SetField(ref _favoriteFileLimitMiB, value, nameof(FavoriteFileLimitMiB)); }
        public string PostBookmarkLimitLabel => Texts.T("budgets.postBookmarks");
        public string PostBookmarkLimitHint => NumberHint("budgets.postBookmarksHint", PostBookmarkLimitInput, ResetDefaults.Values.PostBookmarkLimit);
        public decimal? PostBookmarkLimit { get => _postBookmarkLimit; set => SetField(ref _postBookmarkLimit, value, nameof(PostBookmarkLimit)); }
        public string SavedSearchLimitLabel => Texts.T("budgets.savedSearches");
        public string SavedSearchLimitHint => NumberHint("budgets.savedSearchesHint", SavedSearchLimitInput, ResetDefaults.Values.SavedSearchLimit);
        public decimal? SavedSearchLimit { get => _savedSearchLimit; set => SetField(ref _savedSearchLimit, value, nameof(SavedSearchLimit)); }
        public string ReaderGroupLimitLabel => Texts.T("budgets.readerGroups");
        public string ReaderGroupLimitHint => NumberHint("budgets.readerGroupsHint", ReaderGroupLimitInput, ResetDefaults.Values.ReaderGroupLimit);
        public decimal? ReaderGroupLimit { get => _readerGroupLimit; set => SetField(ref _readerGroupLimit, value, nameof(ReaderGroupLimit)); }
        public string ProfileRegistryLimitLabel => Texts.T("budgets.profileRegistry");
        public string ProfileRegistryLimitHint => NumberHint("budgets.profileRegistryHint", ProfileRegistryLimitInput, ResetDefaults.Values.ProfileRegistryLimit);
        public decimal? ProfileRegistryLimit { get => _profileRegistryLimit; set => SetField(ref _profileRegistryLimit, value, nameof(ProfileRegistryLimit)); }
        // PR1: where this window's profile lives, read-only; other profiles open in their own window (⋯ › Profile).
        public string ProfileFolderLabel => Texts.T("settings.profileFolder");
        public string ProfileFolderHint => Texts.T("settings.profileFolderHint");
        public string ProfileFolderOpenLabel => Texts.T("settings.profileFolderOpen");
        public string ProfileFolderPath => _config.ProfileDirectory ?? string.Empty;
        public string SourcesWatchPreviewRowsLabel => Texts.T("budgets.sourcesWatchPreviewRows");
        public string SourcesWatchPreviewRowsHint => NumberHint("budgets.sourcesWatchPreviewRowsHint", SourcesWatchPreviewRowsInput, ResetDefaults.Values.SourcesWatchPreviewRows);
        public decimal? SourcesWatchPreviewRows { get => _sourcesWatchPreviewRows; set => SetField(ref _sourcesWatchPreviewRows, value, nameof(SourcesWatchPreviewRows)); }
        public string ExportConfirmFilesLabel => Texts.T("budgets.exportConfirmFiles");
        public string ExportConfirmFilesHint => NumberHint("budgets.exportConfirmFilesHint", ExportConfirmFilesInput, ResetDefaults.Values.ExportConfirmFiles);
        public decimal? ExportConfirmFiles { get => _exportConfirmFiles; set => SetField(ref _exportConfirmFiles, value, nameof(ExportConfirmFiles)); }
        public string ExportConfirmGiBLabel => Texts.T("budgets.exportConfirmGiB");
        public string ExportConfirmGiBHint => NumberHint("budgets.exportConfirmGiBHint", ExportConfirmGiBInput, ResetDefaults.Values.ExportConfirmGiB);
        public decimal? ExportConfirmGiB { get => _exportConfirmGiB; set => SetField(ref _exportConfirmGiB, value, nameof(ExportConfirmGiB)); }
        public string PosterCacheLimitMiBLabel => Texts.T("budgets.posterCacheMiB");
        public string PosterCacheLimitMiBHint => NumberHint("budgets.posterCacheMiBHint", PosterCacheLimitMiBInput, ResetDefaults.Values.PosterCacheLimitMiB);
        public decimal? PosterCacheLimitMiB { get => _posterCacheLimitMiB; set => SetField(ref _posterCacheLimitMiB, value, nameof(PosterCacheLimitMiB)); }
        public string PosterCacheFileLimitLabel => Texts.T("budgets.posterCacheFiles");
        public string ThumbnailCacheTilesLabel => Texts.T("budgets.thumbnailCacheTiles");
        public string GalleryImageCacheMiBLabel => Texts.T("budgets.galleryImageCacheMiB");
        public string GalleryPreloadAheadLabel => Texts.T("budgets.galleryPreloadAhead");
        public string GalleryPreloadBehindLabel => Texts.T("budgets.galleryPreloadBehind");
        public string PosterCacheFileLimitHint => NumberHint("budgets.posterCacheFilesHint", PosterCacheFileLimitInput, ResetDefaults.Values.PosterCacheFileLimit);
        public string ThumbnailCacheTilesHint => NumberHint("budgets.thumbnailCacheTilesHint", ThumbnailCacheTilesInput, ResetDefaults.Values.ThumbnailCacheTiles);
        public string GalleryImageCacheMiBHint => NumberHint("budgets.galleryImageCacheMiBHint", GalleryImageCacheMiBInput, ResetDefaults.Values.GalleryImageCacheMiB);
        public string GalleryPreloadAheadHint => NumberHint("budgets.galleryPreloadAheadHint", GalleryPreloadAheadInput, ResetDefaults.Values.GalleryPreloadAhead);
        public string GalleryPreloadBehindHint => NumberHint("budgets.galleryPreloadBehindHint", GalleryPreloadBehindInput, ResetDefaults.Values.GalleryPreloadBehind);
        public string ImageTileDiskCacheMiBLabel => Texts.T("budgets.imageTileDiskCacheMiB");
        public string ImageTileDiskCacheMiBHint => NumberHint("budgets.imageTileDiskCacheMiBHint", ImageTileDiskCacheMiBInput, ResetDefaults.Values.ImageTileDiskCacheMiB);
        public string PixelBufferReleaseSecondsLabel => Texts.T("budgets.pixelBufferReleaseSeconds");
        public string PixelBufferReleaseSecondsHint => NumberHint("budgets.pixelBufferReleaseSecondsHint", PixelBufferReleaseSecondsInput, ResetDefaults.Values.PixelBufferReleaseSeconds);
        public decimal? PosterCacheFileLimit { get => _posterCacheFileLimit; set => SetField(ref _posterCacheFileLimit, value, nameof(PosterCacheFileLimit)); }
        public string AudioProbeCacheLimitMiBLabel => Texts.T("budgets.audioCacheMiB");
        public string AudioProbeCacheLimitMiBHint => NumberHint("budgets.audioCacheMiBHint", AudioProbeCacheLimitMiBInput, ResetDefaults.Values.AudioProbeCacheLimitMiB);
        public decimal? AudioProbeCacheLimitMiB { get => _audioProbeCacheLimitMiB; set => SetField(ref _audioProbeCacheLimitMiB, value, nameof(AudioProbeCacheLimitMiB)); }
        public string AudioProbeCacheEntriesLabel => Texts.T("budgets.audioCacheEntries");
        public string AudioProbeCacheEntriesHint => NumberHint("budgets.audioCacheEntriesHint", AudioProbeCacheEntriesInput, ResetDefaults.Values.AudioProbeCacheEntries);
        public decimal? AudioProbeCacheEntries { get => _audioProbeCacheEntries; set => SetField(ref _audioProbeCacheEntries, value, nameof(AudioProbeCacheEntries)); }
        public decimal? ThumbnailCacheTiles { get => _thumbnailCacheTiles; set => SetField(ref _thumbnailCacheTiles, value, nameof(ThumbnailCacheTiles)); }
        public string ClipboardUrlLimitLabel => Texts.T("budgets.clipboardUrls");
        public string ClipboardUrlLimitHint => NumberHint("budgets.clipboardUrlsHint", ClipboardUrlLimitInput, ResetDefaults.Values.ClipboardUrlLimit);
        public decimal? ClipboardUrlLimit { get => _clipboardUrlLimit; set => SetField(ref _clipboardUrlLimit, value, nameof(ClipboardUrlLimit)); }
        public string ClipboardTextLimitKiBLabel => Texts.T("budgets.clipboardText");
        public string ClipboardTextLimitKiBHint => NumberHint("budgets.clipboardTextHint", ClipboardTextLimitKiBInput, ResetDefaults.Values.ClipboardTextLimitKiB);
        public decimal? ClipboardTextLimitKiB { get => _clipboardTextLimitKiB; set => SetField(ref _clipboardTextLimitKiB, value, nameof(ClipboardTextLimitKiB)); }
        public decimal? GalleryImageCacheMiB { get => _galleryImageCacheMiB; set => SetField(ref _galleryImageCacheMiB, value, nameof(GalleryImageCacheMiB)); }
        public decimal? GalleryPreloadAhead { get => _galleryPreloadAhead; set => SetField(ref _galleryPreloadAhead, value, nameof(GalleryPreloadAhead)); }
        public decimal? GalleryPreloadBehind { get => _galleryPreloadBehind; set => SetField(ref _galleryPreloadBehind, value, nameof(GalleryPreloadBehind)); }
        public decimal? ImageTileDiskCacheMiB { get => _imageTileDiskCacheMiB; set => SetField(ref _imageTileDiskCacheMiB, value, nameof(ImageTileDiskCacheMiB)); }
        public decimal? PixelBufferReleaseSeconds { get => _pixelBufferReleaseSeconds; set => SetField(ref _pixelBufferReleaseSeconds, value, nameof(PixelBufferReleaseSeconds)); }
        public string ImportMaxFilesPerBatchLabel => Texts.T("budgets.importFiles");
        public string ImportMaxFilesPerBatchHint => NumberHint("budgets.importFilesHint", ImportMaxFilesPerBatchInput, ResetDefaults.Values.ImportMaxFilesPerBatch) + " " + Texts.T("drop.files.settingsHint");
        public decimal? ImportMaxFilesPerBatch { get => _importMaxFilesPerBatch; set => SetField(ref _importMaxFilesPerBatch, value, nameof(ImportMaxFilesPerBatch)); }
        public string ImportMaxBatchGiBLabel => Texts.T("budgets.importBatchGiB");
        public string ImportMaxBatchGiBHint => NumberHint("budgets.importBatchGiBHint", ImportMaxBatchGiBInput, ResetDefaults.Values.ImportMaxBatchGiB);
        public decimal? ImportMaxBatchGiB { get => _importMaxBatchGiB; set => SetField(ref _importMaxBatchGiB, value, nameof(ImportMaxBatchGiB)); }
        public string ImportMaxFileMiBLabel => Texts.T("budgets.importFileMiB");
        public string ImportMaxFileMiBHint => NumberHint("budgets.importFileMiBHint", ImportMaxFileMiBInput, ResetDefaults.Values.ImportMaxFileMiB);
        public decimal? ImportMaxFileMiB { get => _importMaxFileMiB; set => SetField(ref _importMaxFileMiB, value, nameof(ImportMaxFileMiB)); }
        public string ImportMaxTotalFilesLabel => Texts.T("budgets.importTotal");
        public string ImportMaxTotalFilesHint => NumberHint("budgets.importTotalHint", ImportMaxTotalFilesInput, ResetDefaults.Values.ImportMaxTotalFiles);
        public decimal? ImportMaxTotalFiles { get => _importMaxTotalFiles; set => SetField(ref _importMaxTotalFiles, value, nameof(ImportMaxTotalFiles)); }
        public string ImportMaxTagsPerBatchLabel => Texts.T("budgets.importTags");
        public string ImportMaxTagsPerBatchHint => NumberHint("budgets.importTagsHint", ImportMaxTagsPerBatchInput, ResetDefaults.Values.ImportMaxTagsPerBatch);
        public decimal? ImportMaxTagsPerBatch { get => _importMaxTagsPerBatch; set => SetField(ref _importMaxTagsPerBatch, value, nameof(ImportMaxTagsPerBatch)); }
        public string ImportMaxBatchesLabel => Texts.T("budgets.importBatches");
        public string ImportMaxBatchesHint => NumberHint("budgets.importBatchesHint", ImportMaxBatchesInput, ResetDefaults.Values.ImportMaxBatches);
        public decimal? ImportMaxBatches { get => _importMaxBatches; set => SetField(ref _importMaxBatches, value, nameof(ImportMaxBatches)); }
        public string MediaIndexMaxEntriesLabel => Texts.T("budgets.mediaIndexEntries");
        public string MediaIndexMaxEntriesHint => NumberHint("budgets.mediaIndexEntriesHint", MediaIndexMaxEntriesInput, ResetDefaults.Values.MediaIndexMaxEntries);
        public decimal? MediaIndexMaxEntries { get => _mediaIndexMaxEntries; set => SetField(ref _mediaIndexMaxEntries, value, nameof(MediaIndexMaxEntries)); }
        public string MediaIndexMaxThreadsLabel => Texts.T("budgets.mediaIndexThreads");
        public string MediaIndexMaxThreadsHint => NumberHint("budgets.mediaIndexThreadsHint", MediaIndexMaxThreadsInput, ResetDefaults.Values.MediaIndexMaxThreads);
        public decimal? MediaIndexMaxThreads { get => _mediaIndexMaxThreads; set => SetField(ref _mediaIndexMaxThreads, value, nameof(MediaIndexMaxThreads)); }
        public string ImportCatalogLimitMiBLabel => Texts.T("budgets.importCatalogMiB");
        public string ImportCatalogLimitMiBHint => NumberHint("budgets.importCatalogMiBHint", ImportCatalogLimitMiBInput, ResetDefaults.Values.ImportCatalogLimitMiB);
        public decimal? ImportCatalogLimitMiB { get => _importCatalogLimitMiB; set => SetField(ref _importCatalogLimitMiB, value, nameof(ImportCatalogLimitMiB)); }
        public string ListsGroupLabel => Texts.T("budgets.group.lists");
        public string PreviewsGroupLabel => Texts.T("budgets.group.previews");
        public string ImportGroupLabel => Texts.T("budgets.group.import");

        public string SettingsTitle => Texts.T("settings.title");
        public string SettingsReturnLabel => Texts.T(_settingsReturnLabelKey);

        internal void SetReaderReturn(Action? returnToReader) =>
            SetWorkspaceReturn(returnToReader, "quicksettings.reader.return");

        internal void SetDownloadsReturn(Action? returnToDownloads) =>
            SetWorkspaceReturn(returnToDownloads, "command.reader.close.toDownloads");

        private void SetWorkspaceReturn(Action? returnToWorkspace, string labelKey)
        {
            _returnToWorkspace = returnToWorkspace;
            _settingsReturnLabelKey = labelKey;
            SettingsReaderReturn.IsVisible = returnToWorkspace != null;
            Raise([nameof(SettingsReturnLabel)]);
        }

        private void OnSettingsReturnClick(object? sender, RoutedEventArgs e) => _returnToWorkspace?.Invoke();
        public string SettingsSaveHint => Texts.T("settings.save.hint");
        public string DownloadsTitle => Texts.T("settings.downloads");
        public string InterfaceTitle => Texts.T("settings.interface");
        public string ReadingMediaTitle => Texts.T("r08d.settings.readingMedia");
        public string ReadingFontSizeLabel => Texts.T("r08d.settings.readingFontSize");
        public string ReaderPostWidthLabel => Texts.T("reader.postWidth");
        public string ReaderPostWidthHint => Texts.T("reader.postWidth.hint");
        public string VideoAutoplayLabel => Texts.T("r08d.settings.videoAutoplay");
        public string VideoStartMutedLabel => Texts.T("r08d.settings.videoStartMuted");
        public string VideoVolumeLabel => Texts.T("r08d.settings.videoVolume");
        public string VideoVolumeHint => DefaultAndRange(ResetDefaults.Values.VideoVolume, VideoVolumeInput.Minimum, VideoVolumeInput.Maximum);
        public string GalleryPlaybackTitle => GalleryPlaybackCatalog.Title;
        public string GalleryPlaybackModeLabel => GalleryPlaybackCatalog.Mode;
        public string GallerySlideshowSecondsLabel => GalleryPlaybackCatalog.ImageSeconds;
        public string GallerySlideshowSecondsHelp => GallerySlideshowSecondsInputError.IsVisible
            ? GallerySlideshowSecondsInputError.Text ?? GalleryPlaybackCatalog.ImageSecondsHelp : GalleryPlaybackCatalog.ImageSecondsHelp;
        public string GalleryPlaybackModeHelp => GalleryPlaybackCatalog.ModeHelp;
        public string GalleryMediaFocusLabel => GalleryPlaybackCatalog.MediaFocus;
        public string GalleryOverlayControlsLabel => GalleryPlaybackCatalog.OverlayControls;
        public string GalleryAutoHideControlsLabel => GalleryPlaybackCatalog.AutoHideControls;
        public string GalleryOverlayPostContextLabel => GalleryPlaybackCatalog.OverlayPostContext;
        public string GalleryOverlayHelp => GalleryPlaybackCatalog.OverlayHelp;
        public string GalleryPlaybackProfileHelp => GalleryPlaybackCatalog.ProfileHelp;
        public string ShowShortcutHelpLabel => Texts.T("r08d.settings.shortcutHelp");
        public string AboutLabel => Texts.T("r08d.settings.about");
        public string BehaviorTitle => Texts.T("settings.behavior");
        public string DownloadPathLabel => Texts.T("settings.downloadPath");
        public string BrowseLabel => Texts.T("settings.browse");
        public string PathHint => Texts.T(HasDownloadStorage ? "downloadStorage.pathHint" : "settings.pathHint");
        public string RecheckLabel => Texts.T("settings.recheckSeconds");
        /// <summary>Shown under the fixed interval while the adaptive schedule decides instead.</summary>
        public string RecheckFallbackHint => Texts.T("settings.recheckFallbackHint");
        public string BandwidthLabel => Texts.T("settings.bandwidth");
        public string ParallelLabel => Texts.T("settings.parallelDownloads");
        public string ParallelSafetyLabel => Texts.T("settings.parallelSafetyLimit");
        public string ParallelSafetyHint => Texts.T("settings.parallelSafetyHint",
            Downloader.DownloadQueue.ProtectiveParallelDownloadsCeiling, Config.MaxParallelDownloadsMinimum,
            Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit);
        public string ParallelDownloadsPerSourceLabel => Texts.T("settings.parallelDownloadsPerSource");
        public string ParallelDownloadsPerSourceHint => NumberHint("settings.parallelDownloadsPerSourceHint", ParallelDownloadsPerSourceInput, ResetDefaults.Values.ParallelDownloadsPerSource);
        public string ParallelHint => NumberHint("settings.parallelHint", ParallelDownloadsInput, ResetDefaults.Values.MaxParallelDownloads);
        public string BandwidthHint => Texts.T("settings.bandwidthHint", Config.BandwidthLimiterDefaultMiB, Config.BandwidthLimiterMinimumMiB, Config.BandwidthLimiterMaximumMiB);
        // Live from the two drafts: the smaller value is what the queue applies. Empty while
        // either draft is not a valid whole number (the field errors already say why).
        public string ParallelEffectiveText =>
            MaxParallelDownloads is { } requested && ParallelDownloadsSafetyLimit is { } cap
            && requested >= Config.MaxParallelDownloadsMinimum && requested == decimal.Truncate(requested) && requested <= Config.MaxParallelDownloadsMaximum
            && cap >= 1 && cap == decimal.Truncate(cap) && cap <= Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit
                ? Texts.Count("settings.parallelEffective", (int)Math.Min(requested, cap)) : string.Empty;
        private void RaiseParallelEffectiveChanged()
        {
            if (!_isClosed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ParallelEffectiveText)));
        }
        public string RestoreSessionLabel => Texts.T("settings.restoreSession");
        public string BoardAdmissionWizardLabel => Texts.T("settings.boardAdmissionWizard");
        public string SubmitUrlsOnPasteLabel => Texts.T("downloads.pasteSubmits");
        public string SubmitUrlsOnPasteHint => Texts.T("downloads.pasteSubmits.hint");
        public string MonitorClipboardLabel => Texts.T("settings.monitorClipboard");
        public string MonitorClipboardHint => Texts.T("settings.monitorClipboardHint");
        public string CloseToTrayLabel => Texts.T("settings.closeToTray");
        public string MinimizeToTrayLabel => Texts.T("settings.minimizeToTray");
        public string StartInTrayLabel => Texts.T("settings.startInTray");
        public string StartInTrayHint => Texts.T("settings.startInTrayHint");
        public string ThemeLabel => Texts.T("settings.theme");
        public string EffectsTitleLabel => Texts.T("settings.effects.title");
        public string AnimationsLabel => Texts.T("settings.effects.motion");
        public string AnimationsHint => Texts.T("settings.effects.motion.hint");
        public string LanguageLabel => Texts.T("settings.language");
        public string LanguagePacksLabel => Texts.T("settings.languagePacksTitle");
        public string LanguagePacksHint => Texts.T("settings.languagePacks");
        public string WorkspaceModeLabel => Texts.T("settings.viewMode");
        public string DensityLabel => Texts.T("settings.density");
        public string CompactLabel => Texts.T("density.compact");
        public string ModeHint => Texts.T("settings.modeHint");
        public string SaveLabel => Texts.T("settings.save");
        public string CancelLabel => Texts.T(_closeOnDiscard ? "settings.cancel" : "rules.discard");
        public string RememberReadingPositionLabel => Texts.T("resume.remember");
        public string ReadingPositionHint => Texts.T("resume.hint");
        public string ForgetReadingPositionLabel => Texts.T("resume.forget");
        public string SecondsHelp => Texts.T("settings.unitSeconds");
        public string BandwidthHelp => Texts.T("settings.unitBandwidth");
        public string VolumeHelp => Texts.T("settings.unitPercent") + ". " + VideoVolumeHint;
        public string IncreaseNumericValueFormat => Texts.T("settings.increaseValue");
        public string DecreaseNumericValueFormat => Texts.T("settings.decreaseValue");
        public bool CanForgetReadingPosition => _forgetReadingPosition != null && CanCommit;
        public bool RememberReadingPosition { get => _rememberReadingPosition; set => SetField(ref _rememberReadingPosition, value, nameof(RememberReadingPosition)); }
        public string SupportedSources => Texts.T("settings.supportedSources");

        public SettingsChoice? SelectedAnimations
        {
            get => _selectedAnimations;
            set => SetField(ref _selectedAnimations, value, nameof(SelectedAnimations));
        }

        public SettingsChoice? SelectedTheme
        {
            get => _selectedTheme;
            set
            {
                if (_selectedTheme == value) return;
                SetField(ref _selectedTheme, value, nameof(SelectedTheme));
                RaiseSelectedThemeActions();
            }
        }

        public SettingsChoice? SelectedReadingFontSize
        {
            get => _selectedReadingFontSize;
            set
            {
                if (_selectedReadingFontSize == value) return;
                SetField(ref _selectedReadingFontSize, value, nameof(SelectedReadingFontSize));
                if (!_syncingPersonalAppearanceDraft && !_refreshingLanguageLabels && value != null)
                    OnReadingFontSizeDraftEdited(value.Value);
            }
        }
        public SettingsChoice? SelectedReaderPostWidth
        {
            get => _selectedReaderPostWidth;
            set => SetField(ref _selectedReaderPostWidth, value, nameof(SelectedReaderPostWidth));
        }
        public bool VideoAutoplay { get => _videoAutoplay; set => SetField(ref _videoAutoplay, value, nameof(VideoAutoplay)); }
        public bool VideoStartMuted { get => _videoStartMuted; set => SetField(ref _videoStartMuted, value, nameof(VideoStartMuted)); }
        public int VideoVolume { get => _videoVolume; set => SetField(ref _videoVolume, value, nameof(VideoVolume)); }
        public SettingsChoice? SelectedGalleryPlaybackMode
        {
            get => _selectedGalleryPlaybackMode;
            set
            {
                SetField(ref _selectedGalleryPlaybackMode, value, nameof(SelectedGalleryPlaybackMode));
                // Replacing localized ItemsSource values can transiently clear the
                // TwoWay ComboBox selection. Do not let that transient null hide
                // the focused slideshow editor; publish the final semantic state
                // once RefreshChoices has restored the selection.
                if (!_refreshingLanguageLabels)
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGallerySlideshow)));
                    RaiseViewerVisibilityChanged();
                }
            }
        }
        public bool IsGallerySlideshow => SelectedGalleryPlaybackMode?.Value == "Slideshow";
        public decimal? GallerySlideshowSeconds { get => _gallerySlideshowSeconds; set => SetField(ref _gallerySlideshowSeconds, value, nameof(GallerySlideshowSeconds)); }
        public bool GalleryMediaFocus
        {
            get => _galleryMediaFocus;
            set => SetField(ref _galleryMediaFocus, value, nameof(GalleryMediaFocus));
        }
        public bool GalleryOverlayControls
        {
            get => _galleryOverlayControls;
            set
            {
                if (_galleryOverlayControls == value) return;
                // One backing value keeps both aliases coherent even during notifications.
                SetField(ref _galleryOverlayControls, value, nameof(GalleryOverlayControls));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GalleryAutoHideControls)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowGalleryOverlayOptions)));
            }
        }
        public bool ShowGalleryOverlayOptions => GalleryOverlayControls;
        public bool GalleryAutoHideControls { get => GalleryOverlayControls; set => GalleryOverlayControls = value; }
        public bool GalleryOverlayPostContext { get => _galleryOverlayPostContext; set => SetField(ref _galleryOverlayPostContext, value, nameof(GalleryOverlayPostContext)); }

        private void ResetGalleryPlaybackDraft()
        {
            // Capture at editor creation, explicit discard and successful save only.
            // A later runtime gallery change must not become this draft's baseline.
            _initialGalleryPlayback = GalleryPlaybackPreferences.FromConfig(_config);
            string mode = _initialGalleryPlayback.Mode.ToString();
            SelectedGalleryPlaybackMode = GalleryPlaybackModeChoices.FirstOrDefault(item => item.Value == mode) ?? new(mode, mode);
            GallerySlideshowSeconds = _initialGalleryPlayback.ImageSeconds;
            GalleryMediaFocus = _initialGalleryPlayback.MediaFocus;
            GalleryOverlayControls = _initialGalleryPlayback.OverlayControls;
            GalleryOverlayPostContext = _initialGalleryPlayback.OverlayPostContext;
            LoadGalleryVideoDraft(_initialGalleryPlayback);
        }

        public bool ShowShortcutHelp { get => _showShortcutHelp; set => SetField(ref _showShortcutHelp, value, nameof(ShowShortcutHelp)); }

        public SettingsChoice? SelectedWorkspaceMode
        {
            get => _selectedWorkspaceMode;
            set { SetField(ref _selectedWorkspaceMode, value, nameof(SelectedWorkspaceMode)); UpdateFooterNumberingContext(); }
        }

        public LanguageInfo? SelectedLanguage
        {
            get => _selectedLanguage;
            set => SetField(ref _selectedLanguage, value, nameof(SelectedLanguage));
        }

        public bool CompactDensity
        {
            get => _compactDensity;
            set
            {
                if (_compactDensity == value) return;
                SetField(ref _compactDensity, value, nameof(CompactDensity));
                if (!_syncingPersonalAppearanceDraft && !_refreshingLanguageLabels)
                    OnCompactDensityDraftEdited();
            }
        }

        public string DownloadPath
        {
            get => _downloadPath;
            set => SetField(ref _downloadPath, value, nameof(DownloadPath));
        }

        public decimal? RecheckTimer
        {
            get => _recheckTimer;
            set => SetField(ref _recheckTimer, value, nameof(RecheckTimer));
        }

        public decimal? MaxParallelDownloads
        {
            get => _maxParallelDownloads;
            set { SetField(ref _maxParallelDownloads, value, nameof(MaxParallelDownloads)); RaiseParallelEffectiveChanged(); }
        }

        public decimal? ParallelDownloadsSafetyLimit
        {
            get => _parallelDownloadsSafetyLimit;
            set { SetField(ref _parallelDownloadsSafetyLimit, value, nameof(ParallelDownloadsSafetyLimit)); RaiseParallelEffectiveChanged(); }
        }

        public decimal? ParallelDownloadsPerSource
        {
            get => _parallelDownloadsPerSource;
            set => SetField(ref _parallelDownloadsPerSource, value, nameof(ParallelDownloadsPerSource));
        }

        public decimal? BandwidthLimiterMB
        {
            get => _bandwidthLimiterMB;
            set => SetField(ref _bandwidthLimiterMB, value, nameof(BandwidthLimiterMB));
        }

        public bool SaveUrlsOnExit
        {
            get => _saveUrlsOnExit;
            set => SetField(ref _saveUrlsOnExit, value, nameof(SaveUrlsOnExit));
        }

        // Opt-in stays in this draft until the explicit Save commits its candidate.
        public bool SubmitUrlsOnPaste
        {
            get => _submitUrlsOnPaste;
            set => SetField(ref _submitUrlsOnPaste, value, nameof(SubmitUrlsOnPaste));
        }

        public bool MonitorClipboardUrls
        {
            get => _monitorClipboardUrls;
            set => SetField(ref _monitorClipboardUrls, value, nameof(MonitorClipboardUrls));
        }

        public bool ShowBoardAdmissionWizard
        {
            get => _showBoardAdmissionWizard;
            set => SetField(ref _showBoardAdmissionWizard, value, nameof(ShowBoardAdmissionWizard));
        }

        public bool CloseToTray
        {
            get => _closeToTray;
            set => SetField(ref _closeToTray, value, nameof(CloseToTray));
        }

        public bool MinimizeToTray
        {
            get => _minimizeToTray;
            set => SetField(ref _minimizeToTray, value, nameof(MinimizeToTray));
        }

        public bool StartInTray
        {
            get => _startInTray;
            set => SetField(ref _startInTray, value, nameof(StartInTray));
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (_isBusy == value) return;
                SetField(ref _isBusy, value, nameof(IsBusy));
                if (value) CloseOpenMenus();
                if (!_isClosed)
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BusyStatusMessage)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditable)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanCommit)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanForgetReadingPosition)));
                    RaiseAccentColorEditability();
                    RaisePersonalAppearanceResetAvailability();
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanResetGalleryFrameDirectory)));
                    UpdateResetControlsAvailability();
                    UpdateGoToFieldButton();
                    UpdateCommitControlsAvailability();
                    BusyChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public string? ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (_isClosed)
                    return;
                if (value == null)
                {
                    ClearFieldErrors();
                    ClearGalleryPlaybackError();
                }
                else if (!_refreshingLanguageLabels) { _suppressPassiveErrorReveal = false; _sectionNavigation?.CancelPendingNavigation(); }
                SetField(ref _errorMessage, value, nameof(ErrorMessage));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasError)));
                UpdateGoToFieldButton();
                if (!_refreshingLanguageLabels) RevealErrorAfterLayout();
            }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        private void OnSettingsScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            // Native window limits can change the viewport after the initial layout.
            // Ignore offset-only changes so users can still scroll away from an error.
            if (ReferenceEquals(e.Source, SettingsScrollViewer) &&
                (e.ViewportDelta.X != 0 || e.ViewportDelta.Y != 0 || e.ExtentDelta.X != 0 || e.ExtentDelta.Y != 0))
            {
                if (e.ViewportDelta.Y != 0) UpdateFormViewport();
                RevealErrorAfterLayout();
            }
        }

        private void UpdateFormViewport()
        {
            if (CategoryPages().FirstOrDefault(item => item.Id == _selectedCategoryId).Page is SettingsFormRows form)
                form.SetValue(SettingsFormRows.LayoutProperty, (_formWide, SettingsScrollViewer.Viewport.Height));
        }

        private void RevealErrorAfterLayout()
        {
            if (_isClosed || !IsVisible || !HasError || _errorRevealPending || _suppressPassiveErrorReveal)
                return;

            _errorRevealPending = true;
            long revealRevision = _errorRevealRevision;
            Dispatcher.UIThread.Post(() =>
            {
                _errorRevealPending = false;
                if (!_suppressPassiveErrorReveal && revealRevision == _errorRevealRevision && !_isClosed && IsVisible && HasError && SettingsError.IsAttachedToVisualTree() && SettingsError.Bounds.Height > 0)
                {
                    if (_firstInvalidInput != null)
                        FieldRevealTarget(_firstInvalidInput).BringIntoView();
                    else
                        SettingsError.BringIntoView();
                }
            }, DispatcherPriority.Loaded);
        }

        public void EndLifetime() => Dispose();

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposing || _isClosed) return;
            _isClosed = true;
            _searchIndexGeneration++;
            ReleaseAllCommitGates();
            SettingsConditional.RowAppeared -= OnConditionalRowAppeared;
            _destinationWait?.Cancel();
            _destinationWait?.Dispose();
            _destinationWait = null;
            EndSettingsTransferLifetime();
            EndThemeEditorLifetime();
            CloseWindowMaterialDemo();
            EndBooruAccounts();
            EndSearchVisit();
            _conditionalReveal.Release(keepEdited: false);
            _rowTarget?.Detach();
            _rowMenu?.Dispose();
            EndModifiedRowsLifetime();
            DownloadDestinationValidator.Shared.CleanupFailed -= OnDestinationCleanupFailed;
            SettingsDownloadsPage.PropertyChanged -= OnSectionResetPagePropertyChanged;
            SettingsWorkerBudgetsPage.PropertyChanged -= OnSectionResetPagePropertyChanged;
            _sectionNavigation?.Dispose();
            EndResetLifetime();
            EndWorkViewOverviewLifetime();
            Texts.Changed -= OnLanguageChanged;
            if (_updates != null) _updates.Changed -= OnUpdateStateChanged;
            SettingsScrollViewer.ScrollChanged -= OnSettingsScrollChanged;
        }

        internal void RefreshConfirmedAppearance(bool theme, bool workspaceMode)
        {
            if (_isClosed) return;
            if (theme) RefreshThemeChoices(_config.Theme);
            if (workspaceMode) SelectedWorkspaceMode = WorkspaceChoices.First(item => item.Value == _config.WorkspaceMode);
            RefreshModifiedRows();
            NotifyDraftStatusChanged();
        }

        // The shell creates this editor before the first-run modal is offered.
        // Refresh only the fields that setup durably committed; do not discard an
        // unrelated settings draft or re-read values merely on page navigation.
        internal void RefreshConfirmedFirstRunSetup()
        {
            if (_isClosed) return;
            _downloadRootReselected = false;
            DownloadPath = _config.DownloadPath;
            MaxParallelDownloads = _config.MaxParallelDownloads;
            BandwidthLimiterMB = _config.BandwidthLimiter / (1024m * 1024m);
            // Settings validates raw numeric text, not just the bound Value.
            ResetNumber(ParallelDownloadsInput, MaxParallelDownloads.Value);
            ResetNumber(BandwidthInput, BandwidthLimiterMB.Value);
            RefreshModifiedRows();
            NotifyDraftStatusChanged();
        }

        internal void RevealCurrentError() => RevealErrorAfterLayout();

        internal void CancelChanges()
        {
            if (IsBusy || !CanEditDraft || _isClosed) return;
            using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
            ClearImportedSettings();
            _initialReaderColorScheme = _config.ReaderColorScheme;
            ShortcutsEditor.Load(_config.ShortcutBindings);
            _downloadRootReselected = false;
            DownloadPath = _config.DownloadPath;
            RecheckTimer = _config.RecheckTimer;
            MaxParallelDownloads = _config.MaxParallelDownloads;
            ParallelDownloadsSafetyLimit = _config.ParallelDownloadsSafetyLimit;
            ParallelDownloadsPerSource = _config.ParallelDownloadsPerSource;
            SaveUrlsOnExit = _config.SaveUrlsOnExit;
            ShowBoardAdmissionWizard = _config.ShowBoardAdmissionWizard;
            MinimizeToTray = _config.MinimizeToTray;
            CloseToTray = _config.CloseToTray;
            StartInTray = _config.StartInTray;
            BandwidthLimiterMB = _config.BandwidthLimiter / (1024m * 1024m);
            SetCompactDensityWithoutDraftEdit(_config.CompactDensity);
            DisableEffectsOnBatteryOrRdp = _config.DisableEffectsOnBatteryOrRdp;
            VideoAutoplay = _config.VideoAutoplay;
            VideoStartMuted = _config.VideoStartMuted;
            _initialVideoVolume = _config.VideoVolume;
            VideoVolume = _config.VideoVolume;
            SelectVideoDecoding(_config.VideoHardwareDecoding);
            ResetGalleryPlaybackDraft();
            ShowShortcutHelp = _config.ShowShortcutHelp;
            RememberReadingPosition = _config.RememberReadingPosition;
            MonitorClipboardUrls = _config.MonitorClipboardUrls;
            SubmitUrlsOnPaste = _config.SubmitUrlsOnPaste;
            AutomaticUpdateChecks = _config.AutomaticUpdateChecks;
            ShowInformationNotifications = _config.ShowInformationNotifications;
            LoadWorkViewSwitchNoticeDraft(_config);
            LoadToastDraft(_config);
            LoadSystemNotificationsDraft(_config);
            LoadReaderFindHistoryDraft(_config);
            LoadReaderTagQuickSuggestionDraft(_config);
            LoadShutdownLimitDraft(_config);
            ShowWarningNotifications = _config.ShowWarningNotifications;
            ShowErrorNotifications = _config.ShowErrorNotifications;
            IncludePrereleaseUpdates = _config.IncludePrereleaseUpdates;
            LoadUpdateScheduleDraft(_config);
            LoadBudgetsDraft(_config);

            LoadStatisticsDraft(_config);
            LoadReaderDraft(_config);
            LoadReaderTypographyDraft(_config);
            LoadBooruSearchDraft(_config);
            LoadYtDlpDraft(_config);
            LoadTagQueueDraft(_config);
            LoadBooruGalleryDraft(_config);
            LoadBooruListDraft(_config);
            LoadTaggingDraft(_config);
            LoadViewerDraft(_config);
            LoadMascotDraft(_config);
            LoadExportFilenameTemplateDraft(_config);
            LoadQuickTagDraft(_config);
            LoadDesignEffectsDraft(_config);
            LoadLimitsDraft(_config);
            LoadWorkViewSwitchNoticeDraft(_config);
            LoadToastDraft(_config);
            LoadSystemNotificationsDraft(_config);
            LoadReaderFindHistoryDraft(_config);
            LoadReaderTagQuickSuggestionDraft(_config);
            LoadShutdownLimitDraft(_config);
            LoadBulkRetryDraft(_config);
            LoadAdaptiveRecheckDraft(_config);
            LoadMediaVerificationDraft(_config);
            LoadArchiveThumbnailsDraft(_config);
            LoadFooterDraft(_config);
            LoadEffectsDraft(_config);
            LoadWindowMaterialDraft(_config);
            LoadSettingsColumnsWidth(_config);
            LoadPlatformMannersDraft(_config);
            LoadViewerBackdropInterfaceDraft(_config);
            LoadAccentEffectsDraft(_config);
            LoadMascotDraft(_config);
            RefreshChoices(_config.Theme, _config.WorkspaceMode, _config.Language);
            if (SelectedIconPack?.Value != _config.IconPreference) RefreshIconPackChoices(_config.IconPreference);
            ResetNumber(RecheckTimerInput, RecheckTimer!.Value);
            ResetNumber(ParallelDownloadsInput, MaxParallelDownloads!.Value);
            ResetNumber(ParallelDownloadsSafetyInput, ParallelDownloadsSafetyLimit!.Value);
            ResetNumber(ParallelDownloadsPerSourceInput, ParallelDownloadsPerSource!.Value);
            ResetNumber(BandwidthInput, BandwidthLimiterMB!.Value);
            ResetNumber(GallerySlideshowSecondsInput, GallerySlideshowSeconds!.Value);
            ResetNumber(VideoVolumeInput, VideoVolume);
            ResetGroupBaselines();
            _shortcutValidationBlocked = false;

            SetErrorMessage(null);
            SetStatusMessage(null);
            UpdateGoToFieldButton();
            NotifyDraftStatusChanged();
        }

        private static void ResetNumber(NumericUpDown input, decimal value)
        {
            input.Value = value;
            input.Text = value.ToString(CultureInfo.CurrentCulture);
        }

        private decimal? _settingsColumnsWidth;
        public decimal? SettingsColumnsWidth
        {
            get => _settingsColumnsWidth;
            set
            {
                if (_settingsColumnsWidth == value) return;
                SetField(ref _settingsColumnsWidth, value, nameof(SettingsColumnsWidth));
                if (Bounds.Width > 0) ApplyEditorWidth(Bounds.Width);
            }
        }
        public int SettingsColumnsWidthMinimum => Config.SettingsColumnsWidthMinimum;
        public int SettingsColumnsWidthMaximum => Config.SettingsColumnsWidthMaximum;
        public string SettingsColumnsWidthLabel => Texts.T("settings.form.columnsWidth");
        public string SettingsColumnsWidthHelp => Texts.T("settings.form.columnsWidth.hint", Config.SettingsColumnsWidthDefault,
            Config.SettingsColumnsWidthMinimum, Config.SettingsColumnsWidthMaximum);

        private void LoadSettingsColumnsWidth(Config config)
        {
            SettingsColumnsWidth = config.SettingsColumnsWidth;
            ResetNumber(SettingsColumnsWidthInput, config.SettingsColumnsWidth);
        }

        private void OnEditorSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyEditorWidth(e.NewSize.Width);

        private void ApplyEditorWidth(double editorWidth)
        {
            bool categories = SettingsHeaderLayout.ShowsCategories(editorWidth);
            bool presentationChanged = categories != SettingsCategories.IsVisible;
            bool navigationFocus = SettingsCategories.IsKeyboardFocusWithin || SettingsSections.IsKeyboardFocusWithin;
            string? selectedSection = SelectedSectionId;
            TopLevel? focusOwner = TopLevel.GetTopLevel(this);
            Control? focusOrigin = focusOwner?.FocusManager?.GetFocusedElement() as Control;
            if (presentationChanged && !navigationFocus && _pendingSectionFocusTransfer is { } pending
                && ReferenceEquals(pending.Owner, focusOwner)
                && ReferenceEquals(pending.Focus, focusOrigin))
            {
                navigationFocus = true;
                selectedSection = pending.SectionId;
            }
            if (presentationChanged)
            {
                _sectionFocusTransferRevision++;
                _pendingSectionFocusTransfer = null;
                if (navigationFocus) _sectionNavigation?.CancelPendingNavigation();
            }
            SettingsCategories.IsVisible = categories;
            SettingsSections.IsVisible = !categories;
            double navigationWidth = categories ? SettingsHeaderLayout.NavigationWidth : 0;
            double navigationGap = categories ? SettingsHeaderLayout.NavigationGap : 0;
            SettingsFormLayout.ColumnDefinitions[0].Width = new GridLength(navigationWidth);
            SettingsFormLayout.ColumnSpacing = navigationGap;
            Grid.SetColumn(SettingsContentColumn, categories ? 1 : 0);
            Grid.SetColumnSpan(SettingsContentColumn, categories ? 1 : 2);
            double threshold = (double)(_settingsColumnsWidth ?? _config.SettingsColumnsWidth);
            _formWide = editorWidth >= threshold - (_formWide ? FormWidthHysteresis : 0);
            double sharedWidth = Math.Min(_formWide ? 1800 : 1088, Math.Max(0, editorWidth - 40));
            UpdateFormViewport();
            SettingsFormLayout.Width = sharedWidth;
            SettingsHeader.Width = sharedWidth;
            SettingsFooter.Width = sharedWidth;
            double width = Math.Max(0, sharedWidth - navigationWidth - navigationGap - 2 * SettingsHeaderLayout.ContentInset);
            SettingsSectionHeaders.Width = SettingsContentLayout.Width = width;
            if (presentationChanged && navigationFocus && focusOwner != null)
                QueueSectionNavigationFocus(focusOwner, focusOrigin, categories, selectedSection);
            PositionSearchPanelLater();
            bool narrow = width < 700;
            _lastContentWidth = width;
            _lastLayoutNarrow = narrow;
            ApplyCategoryRowLayout(_selectedCategoryId, narrow, width);
            // Use the value column (340 DIP) as the minimum for the equal-width footer buttons.
            SettingsFooterActions.MinWidth = Math.Min(width, 340);
            bool narrowFooter = width < 700;
            Grid.SetColumn(SettingsFooterActions, narrowFooter ? 0 : 1);
            Grid.SetRow(SettingsFooterActions, narrowFooter ? 1 : 0);
            Grid.SetColumnSpan(SettingsFooterActions, narrowFooter ? 2 : 1);
            Grid.SetColumnSpan(SettingsFooter.Children[0], narrowFooter ? 2 : 1);
            RevealErrorAfterLayout();
        }

        private void ApplyActiveCategoryLayoutIfNeeded()
        {
            if (_isClosed || _lastLayoutNarrow is not { } narrow || double.IsNaN(_lastContentWidth)) return;
            ApplyCategoryRowLayout(_selectedCategoryId, narrow, _lastContentWidth);
            UpdateFormViewport();
        }

        private void ApplyCategoryRowLayout(string categoryId, bool narrow, double width)
        {
            const double formTextFieldMinWidth = 320;
            Control? page = CategoryPages().FirstOrDefault(item => item.Id == categoryId).Page;
            if (_compactCategories.Add(categoryId) && page is not null)
            {
                List<TextBox> standaloneTextInputs = [];
                foreach (Grid row in page.GetLogicalDescendants().OfType<Grid>()
                    .Where(row => row.Classes.Contains("settings-row")))
                {
                    Control editor = row.Children[1];
                    bool inline = editor is ToggleSwitch;
                    row.ColumnDefinitions[0].MaxWidth = inline ? FormSwitchLabelWidth : double.PositiveInfinity;
                    row.ColumnDefinitions[1].Width = inline ? GridLength.Auto : new GridLength(0);
                    row.RowSpacing = inline ? 0 : WorkspaceTokens.Space(8);
                    row.ColumnSpacing = inline ? WorkspaceTokens.Space(12) : 0;
                    if (!inline && row.RowDefinitions.Count < 2)
                        row.RowDefinitions = new RowDefinitions("Auto,Auto");
                    Grid.SetColumn(editor, inline ? 1 : 0);
                    Grid.SetRow(editor, inline ? 0 : 1);
                    foreach (Control input in editor.GetSelfAndLogicalDescendants().OfType<Control>())
                    {
                        if (input is TextBox textBox)
                        {
                            if (IsCompositeTextRow(textBox, out Grid? compositeRow))
                            {
                                compositeRow!.ColumnDefinitions[0].MaxWidth = FormFieldWidth;
                                textBox.MaxWidth = Math.Min(textBox.MaxWidth, FormFieldWidth);
                                textBox.MinWidth = 0;
                                textBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                            }
                            else
                            {
                                textBox.MaxWidth = Math.Min(textBox.MaxWidth, FormFieldWidth);
                                textBox.HorizontalAlignment = HorizontalAlignment.Left;
                                standaloneTextInputs.Add(textBox);
                            }
                        }
                        else if (input is ComboBox)
                        {
                            input.MaxWidth = Math.Min(input.MaxWidth, FormFieldWidth);
                            input.HorizontalAlignment = HorizontalAlignment.Left;
                        }
                        else if (ReferenceEquals(input, editor) && input is Button)
                            input.HorizontalAlignment = HorizontalAlignment.Left;
                    }
                }
                _categoryTextInputs[categoryId] = [.. standaloneTextInputs];
            }

            double columnAvailable = Math.Max(0, Math.Min(width, SettingsFormRows.ReadingWidth));
            if (_formWide && width >= SettingsFormRows.MinimumTwoColumnWidth)
                columnAvailable = Math.Min(columnAvailable, (width - WorkspaceMetrics.Space24) / 2);
            double textMinWidth = Math.Min(formTextFieldMinWidth, columnAvailable);
            if (_categoryTextInputs.TryGetValue(categoryId, out TextBox[]? textInputs))
            {
                foreach (TextBox textBox in textInputs)
                    textBox.MinWidth = textMinWidth;
            }

            switch (categoryId)
            {
                case "settings.notifications":
                    double inset = Math.Clamp(columnAvailable - formTextFieldMinWidth, 0, WorkspaceMetrics.Space24);
                    QuietHoursStartRow.Margin = QuietHoursEndRow.Margin = new Thickness(inset, 0, 0, 0);
                    break;
                case "settings.downloads":
                    ExportFilenameTemplateInput.MinWidth = Math.Min(formTextFieldMinWidth, Math.Max(0, width));
                    ExportFilenameTemplateInput.MaxWidth = FormFieldWidth;
                    ExportFilenameTemplateInput.HorizontalAlignment = HorizontalAlignment.Left;
                    ApplyFolderRowLayout(DownloadPathRow, DownloadPathInput, DownloadPathActions);
                    break;
                case "settings.reading-media":
                    ApplyFolderRowLayout(GalleryFrameDirectoryRow, GalleryFrameDirectoryInput, GalleryFrameDirectoryActions);
                    break;
                case "settings.booru-accounts":
                    SettingsBooruAccountsPage.HorizontalAlignment = HorizontalAlignment.Left;
                    SettingsBooruAccountsPage.Width = Math.Max(0, Math.Min(width, SettingsFormRows.ReadingWidth));
                    break;
            }

            static bool IsCompositeTextRow(TextBox textBox, out Grid? compositeRow)
            {
                if (textBox.Parent is Grid parent
                    && !parent.Classes.Contains("settings-row")
                    && parent.ColumnDefinitions.Count >= 2
                    && Grid.GetColumn(textBox) == 0
                    && parent.ColumnDefinitions[0].Width.IsStar)
                {
                    compositeRow = parent;
                    return true;
                }
                compositeRow = null;
                return false;
            }

            void ApplyFolderRowLayout(Grid row, TextBox input, Grid actions)
            {
                // Both Browse buttons get half the two-action row. The reset is a single square.
                double actionsWidth = Math.Min(width, 340);
                double gap = WorkspaceTokens.Space(8);
                double browseWidth = Math.Max(0, (actionsWidth - gap) / 2);
                double actionColumn = actions == DownloadPathActions
                    ? actionsWidth : Math.Min(actionsWidth, browseWidth + gap + WorkspaceMetrics.InputHeight);
                row.ColumnDefinitions[1].Width = new GridLength(actionColumn);
                row.Width = Math.Min(width, narrow ? FormFieldWidth : FormFieldWidth + gap + actionColumn);
                row.RowSpacing = narrow ? WorkspaceTokens.Space(8) : 0;
                Grid.SetColumnSpan(input, narrow ? 2 : 1);
                Grid.SetRow(actions, narrow ? 1 : 0);
            }
        }

        private readonly Dictionary<string, TextBox[]> _categoryTextInputs = new(StringComparer.Ordinal);

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            void Refresh()
            {
                if (_isClosed)
                    return;

                bool wasRefreshing = _refreshingLanguageLabels;
                _refreshingLanguageLabels = true;
                try { RefreshPresentation(); }
                finally { _refreshingLanguageLabels = wasRefreshing; }
            }

            void RefreshPresentation()
            {
                TextBox? input = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as TextBox;
                Rect visibleInput = default;
                if (input is { IsEffectivelyVisible: true }
                    && SettingsScrollViewer.IsVisualAncestorOf(input)
                    && input.FindAncestorOfType<NumericUpDown>() != null
                    && input.FindAncestorOfType<Avalonia.Controls.Presenters.ScrollContentPresenter>() is { } presenter
                    && presenter.TranslatePoint(default, input) is Point viewportOrigin)
                {
                    visibleInput = new Rect(input.Bounds.Size).Intersect(new Rect(viewportOrigin, presenter.Viewport));
                }

                RefreshChoiceLabels();
                RefreshProfileBackupText();
                Raise([nameof(SettingsReturnLabel), nameof(SettingsColumnsWidthLabel), nameof(SettingsColumnsWidthHelp)]);
                // Refresh only labels/help; a language change is not a numeric Value change.
                foreach (string property in new[]
                {
                    nameof(NotificationsTitle), nameof(InformationNotificationsLabel), nameof(WarningNotificationsLabel), nameof(ErrorNotificationsLabel), nameof(NotificationsHint), nameof(UpdatesTitle), nameof(AutomaticUpdateChecksLabel), nameof(IncludePrereleaseUpdatesLabel), nameof(UpdatePrivacyHint),
                    nameof(UpdateIntervalLabel), nameof(UpdateRetryLabel), nameof(UpdateIntervalHint), nameof(UpdateRetryHint),
                    nameof(UpdateDisabledReason), nameof(WorkViewSwitchNoticeSecondsLabel), nameof(WorkViewSwitchNoticeSecondsHint),
                    nameof(WorkViewSwitchNoticeSecondsHelp), nameof(ReserveLabel), nameof(ReserveHint), nameof(AdvancedBudgetsLabel), nameof(StorageLimitsLabel), nameof(StorageLimitsIntro), nameof(ParallelEffectiveText),
                    nameof(BudgetRestartHint), nameof(ProductionWorkersLabel), nameof(WorkerIdleMinutesLabel), nameof(SourceHeapMiBLabel),
                    nameof(FilterHeapMiBLabel), nameof(BooruCatalogMiBLabel), nameof(BooruCatalogMiBHint), nameof(BooruCatalogMiBHelp),
                    nameof(TagSuggestionConfidencePercentLabel), nameof(TagSuggestionConfidencePercentHint), nameof(TagSuggestionConfidencePercentHelp),
                    nameof(TagSuggestionStoreMiBLabel), nameof(TagSuggestionStoreMiBHint), nameof(TagSuggestionStoreMiBHelp),
                    nameof(LocalTaggerLimitsLabel), nameof(LocalTaggerManifestKiBLabel), nameof(LocalTaggerWeightsMiBLabel), nameof(LocalTaggerInputTensorMiBLabel),
                    nameof(LocalTaggerManifestKiBHint), nameof(LocalTaggerWeightsMiBHint), nameof(LocalTaggerInputTensorMiBHint),
                    nameof(MarketplaceTitleLabel), nameof(MarketplaceSettingsLabel),
                    nameof(BooruRetryAfterCooldownHoursLabel), nameof(BooruRetryAfterCooldownHoursHint), nameof(BooruRetryAfterCooldownHoursHelp),
                    nameof(PrivateTagLimitLabel), nameof(PrivateTagLimitHint), nameof(PrivateTagLimitHelp),
                    nameof(PrivateTagCustomKindLimitLabel), nameof(PrivateTagCustomKindLimitHint), nameof(PrivateTagCustomKindLimitHelp),
                    nameof(PrivateTagParentLimitLabel), nameof(PrivateTagParentLimitHint), nameof(PrivateTagParentLimitHelp),
                    nameof(SavedMediaFilterLimitLabel), nameof(SavedMediaFilterLimitHint), nameof(SavedMediaFilterLimitHelp),
                    nameof(ProfileRegistryLimitLabel), nameof(ProfileRegistryLimitHint), nameof(ProfileRegistryLimitHelp), nameof(ProfileFolderLabel), nameof(ProfileFolderHint), nameof(ProfileFolderOpenLabel),
                    nameof(PrivateTagFileMiBLabel), nameof(PrivateTagFileMiBHint), nameof(PrivateTagFileMiBHelp), nameof(MediaIndexCacheMiBLabel), nameof(MediaIndexCacheMiBHint), nameof(MediaIndexCacheMiBHelp), nameof(WriterManifestCacheMiBLabel), nameof(WriterManifestCacheMiBHint), nameof(WriterManifestCacheMiBHelp), nameof(JournalStartupCacheMiBLabel), nameof(JournalStartupCacheMiBHint), nameof(JournalStartupCacheMiBHelp), nameof(FavoriteEntryLimitLabel), nameof(FavoriteEntryLimitHint), nameof(FavoriteEntryLimitHelp), nameof(FavoriteFileLimitMiBLabel), nameof(FavoriteFileLimitMiBHint), nameof(FavoriteFileLimitMiBHelp), nameof(PostBookmarkLimitLabel), nameof(PostBookmarkLimitHint), nameof(PostBookmarkLimitHelp), nameof(SavedSearchLimitLabel), nameof(SavedSearchLimitHint), nameof(SavedSearchLimitHelp), nameof(ReaderGroupLimitLabel), nameof(ReaderGroupLimitHint), nameof(ReaderGroupLimitHelp), nameof(SourcesWatchPreviewRowsLabel), nameof(SourcesWatchPreviewRowsHint), nameof(SourcesWatchPreviewRowsHelp), nameof(ExportConfirmFilesLabel), nameof(ExportConfirmFilesHint), nameof(ExportConfirmFilesHelp), nameof(ExportConfirmGiBLabel), nameof(ExportConfirmGiBHint), nameof(ExportConfirmGiBHelp), nameof(PosterCacheLimitMiBLabel), nameof(PosterCacheLimitMiBHint), nameof(PosterCacheLimitMiBHelp), nameof(PosterCacheFileLimitLabel), nameof(PosterCacheFileLimitHint), nameof(PosterCacheFileLimitHelp), nameof(AudioProbeCacheLimitMiBLabel), nameof(AudioProbeCacheLimitMiBHint), nameof(AudioProbeCacheLimitMiBHelp), nameof(AudioProbeCacheEntriesLabel), nameof(AudioProbeCacheEntriesHint), nameof(AudioProbeCacheEntriesHelp), nameof(ThumbnailCacheTilesLabel), nameof(ThumbnailCacheTilesHint), nameof(ThumbnailCacheTilesHelp), nameof(GalleryImageCacheMiBLabel), nameof(GalleryImageCacheMiBHint), nameof(GalleryImageCacheMiBHelp), nameof(GalleryPreloadAheadLabel), nameof(GalleryPreloadAheadHint), nameof(GalleryPreloadAheadHelp), nameof(GalleryPreloadBehindLabel), nameof(GalleryPreloadBehindHint), nameof(GalleryPreloadBehindHelp), nameof(ImageTileDiskCacheMiBLabel), nameof(ImageTileDiskCacheMiBHint), nameof(ImageTileDiskCacheMiBHelp), nameof(PixelBufferReleaseSecondsLabel), nameof(PixelBufferReleaseSecondsHint), nameof(PixelBufferReleaseSecondsHelp), nameof(ClipboardUrlLimitLabel), nameof(ClipboardUrlLimitHint), nameof(ClipboardUrlLimitHelp), nameof(ClipboardTextLimitKiBLabel), nameof(ClipboardTextLimitKiBHint), nameof(ClipboardTextLimitKiBHelp), nameof(ImportMaxFilesPerBatchLabel), nameof(ImportMaxFilesPerBatchHint), nameof(ImportMaxFilesPerBatchHelp), nameof(ImportMaxBatchGiBLabel), nameof(ImportMaxBatchGiBHint), nameof(ImportMaxBatchGiBHelp), nameof(ImportMaxFileMiBLabel), nameof(ImportMaxFileMiBHint), nameof(ImportMaxFileMiBHelp), nameof(ImportMaxTotalFilesLabel), nameof(ImportMaxTotalFilesHint), nameof(ImportMaxTotalFilesHelp), nameof(ImportCatalogLimitMiBLabel), nameof(ImportCatalogLimitMiBHint), nameof(ImportCatalogLimitMiBHelp), nameof(ImportMaxTagsPerBatchLabel), nameof(ImportMaxTagsPerBatchHint), nameof(ImportMaxTagsPerBatchHelp), nameof(ImportMaxBatchesLabel), nameof(ImportMaxBatchesHint), nameof(ImportMaxBatchesHelp), nameof(MediaIndexMaxEntriesLabel), nameof(MediaIndexMaxEntriesHint), nameof(MediaIndexMaxEntriesHelp), nameof(MediaIndexMaxThreadsLabel), nameof(MediaIndexMaxThreadsHint), nameof(MediaIndexMaxThreadsHelp), nameof(ListsGroupLabel), nameof(PreviewsGroupLabel), nameof(ImportGroupLabel), nameof(SettingsTitle), nameof(SettingsSaveHint), nameof(DownloadsTitle),
                    nameof(InterfaceTitle), nameof(ReadingMediaTitle), nameof(ReadingFontSizeLabel), nameof(ReaderPostWidthLabel), nameof(ReaderPostWidthHint), nameof(VideoAutoplayLabel),
                    nameof(VideoStartMutedLabel), nameof(VideoVolumeLabel), nameof(VideoVolumeHint), nameof(VideoDecodingLabel), nameof(VideoDecodingHint), nameof(ShowShortcutHelpLabel), nameof(AboutLabel),
                    nameof(GalleryPlaybackTitle), nameof(GalleryPlaybackModeLabel), nameof(GallerySlideshowSecondsLabel), nameof(GallerySlideshowSecondsHelp),
                    nameof(GalleryPlaybackModeHelp), nameof(GalleryMediaFocusLabel), nameof(GalleryOverlayControlsLabel),
                    nameof(GalleryAutoHideControlsLabel), nameof(GalleryOverlayPostContextLabel), nameof(GalleryOverlayHelp), nameof(GalleryPlaybackProfileHelp),
                    nameof(BehaviorTitle), nameof(DownloadPathLabel), nameof(BrowseLabel), nameof(PathHint),
                    nameof(RecheckLabel), nameof(RecheckFallbackHint), nameof(BandwidthLabel), nameof(BandwidthHint), nameof(ParallelLabel), nameof(ParallelHint), nameof(ParallelSafetyLabel), nameof(ParallelSafetyHint), nameof(RestoreSessionLabel),
                    nameof(ParallelDownloadsPerSourceLabel), nameof(ParallelDownloadsPerSourceHint), nameof(ParallelDownloadsPerSourceHelp),
                    nameof(MonitorClipboardLabel), nameof(MonitorClipboardHint), nameof(SubmitUrlsOnPasteLabel), nameof(SubmitUrlsOnPasteHint),
                    nameof(BoardAdmissionWizardLabel), nameof(CloseToTrayLabel), nameof(MinimizeToTrayLabel), nameof(StartInTrayLabel), nameof(StartInTrayHint), nameof(ThemeLabel), nameof(EffectsTitleLabel), nameof(AnimationsLabel), nameof(AnimationsHint),
                    nameof(LanguageLabel), nameof(LanguagePacksLabel), nameof(LanguagePacksHint), nameof(WorkspaceModeLabel),
                    nameof(DensityLabel), nameof(CompactLabel), nameof(ModeHint), nameof(SaveLabel),
                    nameof(CancelLabel), nameof(RememberReadingPositionLabel), nameof(ReadingPositionHint), nameof(ForgetReadingPositionLabel),
                    nameof(SecondsHelp), nameof(BandwidthHelp), nameof(VolumeHelp), nameof(IncreaseNumericValueFormat),
                    nameof(DecreaseNumericValueFormat), nameof(SupportedSources), nameof(DownloadPathHelp), nameof(CheckDestinationLabel), nameof(CancelDestinationCheckLabel),
                    nameof(DestinationPolicyHint), nameof(DestinationScopeHint), nameof(NormalizedDestination), nameof(ManageDownloadStorageLabel),
                    nameof(DestinationStatusText), nameof(DestinationCleanupWarning), nameof(RecheckTimerHelp),
                    nameof(BandwidthInputHelp), nameof(ParallelDownloadsHelp), nameof(ParallelDownloadsSafetyHelp), nameof(ReserveInputHelp), nameof(ProductionWorkersHelp),
                    nameof(WorkerIdleMinutesHelp), nameof(SourceHeapMiBHelp), nameof(FilterHeapMiBHelp), nameof(ErrorDetailsLabel),
                })
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
                foreach (string property in FolderSourceTextProperties())
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
                RaiseStatisticsTextsChanged();
                PerfCpuDisplayInput.SelectedIndex = PerfCpuDisplayIndex;
                RaiseReaderTextsChanged();
                RaiseTagQueueTextsChanged();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BooruAccountsLabel)));
                _booruAccountsPanel?.RefreshText();
                _danbooruUserAgentPanel?.RefreshText();
                RaiseBooruGalleryTextsChanged();
                UpdateBooruListTexts();
                RaiseViewerTextsChanged();
                RaiseExportFilenameTemplateTextsChanged();
                RaiseQuickTagTextsChanged();
                RaiseLimitsTextsChanged();
                RaiseWorkViewNoticeTextsChanged();
                RaiseToastTextsChanged();
                RaiseSystemNotificationsTextsChanged();
                RaiseReaderFindTextsChanged();
                RaiseReaderTagTextsChanged();
                RaiseShutdownLimitTextsChanged();
                RaiseBulkRetryTextsChanged();
                RaiseAdaptiveRecheckTextsChanged();
                RaiseMediaVerificationTextsChanged();
                RaiseArchiveThumbnailsTextsChanged();
                RaiseFooterTextsChanged();
                RaiseViewerBackdropTextsChanged();
                RaiseAccentEffectsTextsChanged();
                RaiseDesignEffectsTextsChanged();
                RaiseMascotTextsChanged();
                RaiseTransferTextsChanged();
                RaiseThemeEditorTextsChanged();
                RefreshWorkViewOverviewTexts();
                RaiseResetTextsChanged();
                RefreshGoToFieldButtonTexts();
                _rowMenu?.Close();
                RefreshFieldErrorMessages();
                ApplyCommandIcons();
                UpdateCommitControlsAvailability();
                RefreshBooruAccountsLoadingText();
                RefreshMediaFoldersNoticeText();
                RefreshSectionNavigation();
                RefreshModifiedRowsLanguage();
                RefreshLocalizedMessages();

                if (input != null && visibleInput is { Width: > 0, Height: > 0 })
                {
                    // Translated labels can move the text box while it keeps keyboard focus.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_isClosed && input is { IsFocused: true, IsEffectivelyVisible: true }
                            && SettingsScrollViewer.IsVisualAncestorOf(input))
                        {
                            input.BringIntoView(visibleInput.Intersect(new Rect(input.Bounds.Size)));
                        }
                    }, DispatcherPriority.Loaded);
                }
            }

            if (Dispatcher.UIThread.CheckAccess())
                Refresh();
            else
                Dispatcher.UIThread.Post(Refresh);
        }

        private void ApplyCommandIcons()
        {
            MeowChan.Desktop.WorkViews.WorkViewMoreSurface.Apply(SettingsMoreButton, SettingsMoreLabel);
            string moreTip = CommandBindings.Tooltip(MoreActionsCommandId);
            ToolTip.SetTip(SettingsMoreButton, moreTip);
            Avalonia.Automation.AutomationProperties.SetHelpText(SettingsMoreButton, moreTip);
            CommandBindings.ApplyLabeled(BrowseButton, "settings.browse-folder", BrowseLabel, describe: null, wrapLabel: true);
            IconButtons.Apply(GalleryFrameDirectoryResetButton, "rotate-ccw", GalleryFrameDirectoryResetLabel);
            CommandBindings.ApplyLabeled(AboutSettingsButton, "navigation.about", AboutLabel);
            ApplyFooterButton(CancelSettingsButton, "settings.discard", CancelLabel);
            ApplyFooterButton(SaveSettingsButton, "settings.save", SaveLabel);
        }

        private void ApplyFooterButton(Button button, string commandId, string visibleLabel)
        {
            void Refresh()
            {
                CommandBindings.ApplyLabeled(button, commandId, visibleLabel, describe: null, wrapLabel: true);
                // Rule 2.11 / E2: a labelled footer button gets no tooltip that only repeats its label; keep it only when a shortcut adds information.
                if (CommandCatalog.ShortcutTooltipDisplay(commandId) is null) button.ClearValue(ToolTip.TipProperty);
                if (ReferenceEquals(button, SaveSettingsButton)) ApplySaveButtonPendingPresentation();
            }
            Refresh();
            CommandBindings.ObservePresentation(button, Refresh);
        }

        private void RefreshChoiceLabels()
        {
            // Capture semantic values before ItemsSource notifications can transiently
            // clear bound selections. Label rebinding must not invalidate pending work.
            string theme = SelectedTheme?.Value ?? _config.Theme;
            string mode = SelectedWorkspaceMode?.Value ?? _config.WorkspaceMode;
            string language = SelectedLanguage?.Code ?? _config.Language;
            string? readingFontSize = SelectedReadingFontSize?.Value ?? ThemeCustomization.EffectiveReadingFontSizeChoice(
                PendingImportedReadingFontSize ?? _config.ReadingFontSize, PersonalAppearanceDraft.ReaderFontDip);
            string animations = SelectedAnimations?.Value ?? _config.Animations;
            string statsHeaderGraph = SelectedStatsHeaderGraph?.Value ?? _config.StatsHeaderGraph;
            string readerPostWidth = SelectedReaderPostWidth?.Value ?? _config.ReaderPostWidth;
            string headerTagline = SelectedHeaderTagline?.Value ?? _config.HeaderTagline;
            string headerTaglineFixed = SelectedHeaderTaglineFixed?.Value ?? _config.HeaderTaglineFixedId;
            string viewerBackdropMode = SelectedViewerBackdropMode?.Value ?? _config.ViewerBackdropMode;
            string accentColorMode = SelectedAccentColorMode?.Value ?? _config.AccentColorMode;
            RefreshChoices(theme, mode, language, readingFontSize, animations, statsHeaderGraph, readerPostWidth, headerTagline, headerTaglineFixed, viewerBackdropMode, accentColorMode);
            RefreshEffectsTexts();
            RefreshBooruSearchLabels();
            RefreshWindowMaterialLabels();
            RefreshYtDlpLabels();
            RefreshPlatformMannersLabels();
        }

        private void RefreshChoices(string theme, string mode, string language, string? readingFontSize = null, string? animations = null, string? statsHeaderGraph = null, string? readerPostWidth = null, string? headerTagline = null, string? headerTaglineFixed = null, string? viewerBackdropMode = null, string? accentColorMode = null)
        {
            RefreshThemeChoices(theme);
            AnimationsChoices = new SettingsChoice[]
            {
                new SettingsChoice(MeowChan.Desktop.Motion.MotionPolicy.System, Texts.T("settings.effects.motion.auto")),
                new SettingsChoice(MeowChan.Desktop.Motion.MotionPolicy.On, Texts.T("settings.effects.motion.full")),
                new SettingsChoice(MeowChan.Desktop.Motion.MotionPolicy.ReducedMode, Texts.T("settings.effects.motion.reduced")),
                new SettingsChoice(MeowChan.Desktop.Motion.MotionPolicy.Off, Texts.T("settings.effects.motion.off"))
            };
            ReadingFontSizeChoices = new SettingsChoice[]
            {
                new SettingsChoice("Small", Texts.T("r08d.settings.fontSmall")),
                new SettingsChoice("Normal", Texts.T("r08d.settings.fontNormal")),
                new SettingsChoice("Large", Texts.T("r08d.settings.fontLarge"))
            };
            ReaderPostWidthChoices = new SettingsChoice[]
            {
                new SettingsChoice(Config.ReaderPostWidthFit, Texts.T("reader.postWidth.fit")),
                new SettingsChoice(Config.ReaderPostWidthFull, Texts.T("reader.postWidth.full")),
                new SettingsChoice(Config.ReaderPostWidthColumn, Texts.T("reader.postWidth.column"))
            };
            string galleryMode = SelectedGalleryPlaybackMode?.Value ?? _initialGalleryPlayback.Mode.ToString();
            GalleryPlaybackModeChoices = new SettingsChoice[]
            {
                new("Manual", GalleryPlaybackCatalog.Manual),
                new("Slideshow", GalleryPlaybackCatalog.Slideshow)
            };
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GalleryPlaybackModeChoices)));
            SelectedGalleryPlaybackMode = GalleryPlaybackModeChoices.FirstOrDefault(item => item.Value == galleryMode) ?? GalleryPlaybackModeChoices[0];
            // Emit one stable visibility update after the semantic selection is back.
            // During the replacement above the setter intentionally suppresses the
            // transient null notification to preserve focus/raw input state.
            if (_refreshingLanguageLabels)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGallerySlideshow)));
            RefreshViewerChoices();
            RefreshViewerBackdropChoices(viewerBackdropMode ?? _config.ViewerBackdropMode);
            RefreshVideoDecodingChoices();
            WorkspaceChoices = new SettingsChoice[]
            {
                new SettingsChoice("Barebones", Texts.T("mode.barebones")),
                new SettingsChoice("Simple", Texts.T("mode.simple")),
                new SettingsChoice("Advanced", Texts.T("mode.advanced"))
            };
            List<LanguageInfo> languages = new List<LanguageInfo>(Texts.Languages);
            if (!languages.Any(item => string.Equals(item.Code, language, StringComparison.OrdinalIgnoreCase)))
                languages.Add(new LanguageInfo(language, Texts.T("settings.unavailableLanguage", language)));
            LanguageChoices = languages;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnimationsChoices)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReadingFontSizeChoices)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReaderPostWidthChoices)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WorkspaceChoices)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanguageChoices)));
            SelectedAnimations = AnimationsChoices.First(item => item.Value == MeowChan.Desktop.Motion.MotionPolicy.NormalizeSetting(animations ?? _config.Animations));
            string? effectiveReadingFontSize = readingFontSize
                ?? ThemeCustomization.EffectiveReadingFontSizeChoice(PendingImportedReadingFontSize ?? _config.ReadingFontSize, PersonalAppearanceDraft.ReaderFontDip);
            SetReadingFontSizeChoiceWithoutDraftEdit(effectiveReadingFontSize == null
                ? null
                : Choice(ReadingFontSizeChoices, effectiveReadingFontSize));
            SelectedReaderPostWidth = ReaderPostWidthChoices.First(item => item.Value == (readerPostWidth ?? _config.ReaderPostWidth));
            SelectedWorkspaceMode = WorkspaceChoices.First(item => item.Value == mode);
            SelectedLanguage = LanguageChoices.First(item => string.Equals(item.Code, language, StringComparison.OrdinalIgnoreCase));
            RefreshStatsHeaderGraphChoices(statsHeaderGraph ?? _config.StatsHeaderGraph);
            RefreshHeaderTaglineChoices(headerTagline ?? _config.HeaderTagline, headerTaglineFixed ?? _config.HeaderTaglineFixedId);
            RefreshViewerBackdropChoices(viewerBackdropMode ?? _config.ViewerBackdropMode);
            RefreshAccentEffectsChoices(accentColorMode ?? _config.AccentColorMode);
            RefreshReaderChoiceLabels();
            RefreshTaggingChoiceLabels();
        }

        private void OnCancelButtonClick(object? sender, RoutedEventArgs e)
        {
            if (IsBusy || !CanEditDraft || _isClosed) return;
            CancelChanges();
            Cancelled?.Invoke(this, EventArgs.Empty);
        }

        private async void OnForgetReadingPositionClick(object? sender, RoutedEventArgs e)
        {
            if (!CanForgetReadingPosition || _isClosed) return;
            IsBusy = true;
            SetErrorMessage(null);
            SetStatusMessage(null);
            try
            {
                await _forgetReadingPosition!();
                SetStatusMessage("resume.forgotten");
            }
            catch (Exception exception) { SetErrorMessage("resume.forgetFailed", exception.Message); }
            finally { IsBusy = false; }
        }

        private async void OnAboutButtonClick(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                AboutWindow about = new(Updates);
                WindowsShellBorderColor.Apply(about, _config);
                about.ApplyWindowMaterial(WindowMaterialDraft);
                await about.ShowDialog(owner);
            }
        }

        private async void OnBrowseButtonClick(object? sender, RoutedEventArgs e)
        {
            if (IsBusy || !CanEditDraft || _isClosed)
            {
                return;
            }

            long pickerRevision = _draftRevision;
            bool restorePickerFocus = false;
            IsBusy = true;
            SetErrorMessage(null);
            SetStatusMessage(null);
            try
            {
                LocalFolderPickResult result = await LocalFolderPicker.PickAsync(
                    TopLevel.GetTopLevel(this)?.StorageProvider, Texts.T("settings.pickerTitle"),
                    DownloadDestinationValidator.Normalize(DownloadPath, _config.DownloadPathBaseDirectory).NormalizedPath);
                if (_isClosed || !CanEditDraft || pickerRevision != _draftRevision) return;
                restorePickerFocus = true;
                switch (result.Status)
                {
                    case LocalFolderPickStatus.Selected:
                        _downloadRootReselected = true;
                        DownloadPath = result.Path!;
                        break;
                    case LocalFolderPickStatus.Unavailable: SetErrorMessage("settings.pickerUnavailable"); break;
                    case LocalFolderPickStatus.NonLocal: SetErrorMessage("settings.pickerLocalOnly"); break;
                    case LocalFolderPickStatus.Failed: SetErrorMessage("settings.pickerFailed", result.Error); break;
                }
            }
            finally
            {
                IsBusy = false;
                if (restorePickerFocus && !_isClosed && IsEffectivelyVisible && CanEditDraft)
                    BrowseButton.Focus();
            }
        }

        ShortcutDraftSession IShortcutDraftHost.ShortcutSession => ShortcutsEditor.Session;
        VideoStepLimitOptions IShortcutDraftHost.VideoSteps => _config.GetVideoStepLimitOptions();
        bool IShortcutDraftHost.IsShortcutCommitBlocked => IsBusy || !CanApplySettings || _isClosed;

        /// <summary>The shortcuts window's Save: only the bindings, through the same commit path as Save here (KS2).</summary>
        async Task IShortcutDraftHost.CommitShortcutsAsync(ShortcutBindingsSection draft)
        {
            if (IsBusy || !CanApplySettings || _isClosed) throw new InvalidOperationException("The settings are busy or unavailable.");
            IsBusy = true;
            try { await ShortcutBindingsCommit.CommitAsync(_config, draft, _applySettings); }
            finally { IsBusy = false; }
        }

        private async void OnSaveButtonClick(object? sender, RoutedEventArgs e)
        {
            if (IsBusy || !CanApplySettings || _isClosed)
            {
                return;
            }

            IsBusy = true;
            _shortcutValidationBlocked = false;
            SetErrorMessage(null);
            SetStatusMessage(null);
            try
            {
                if (!ValidateDestinationSyntax(out string? normalizedPath) || !ValidateNumericDraft() || !ValidateExportFilenameTemplateDraft() || !ValidateGalleryPlaybackDraft() || !ValidateGalleryFrameDirectoryDraft() || !ValidateSystemNotificationsDraft())
                    return;

                // Reveal before shortcut validation captures focus for its guarded
                // deferred error reveal. A valid draft keeps the current page.
                if (EffectiveShortcutBindings.Build(ShortcutsEditor.Draft).Issues.Any(issue => issue.BlocksSave))
                    SelectCategory("settings.shortcuts");
                if (!ShortcutsEditor.ValidateDraft())
                {
                    _shortcutValidationBlocked = true;
                    return;
                }
                // Edits made to the shared shortcuts draft while this save runs stay pending.
                ShortcutBindingsSection savedShortcuts = ShortcutsEditor.Draft;
                Config candidate = BuildSettingsCandidate(normalizedPath!, savedShortcuts);
                if (_importedSettings is { ImportedSettings: { } fields } imported && _importedFormBaseline is { } baseline)
                {
                    fields.RestoreUnedited(imported, baseline, candidate);
                    if (fields.Contains(nameof(Config.Theme)) || fields.Contains(nameof(Config.UserThemes))
                        || fields.Contains(nameof(Config.ThemeOverrides)) || fields.Contains(nameof(Config.FollowSystemAccent)))
                        candidate.SettingsBaselineTheme = null;
                }
                try { candidate.Validate(); }
                catch (ArgumentException exception) when (exception.ParamName == nameof(Config.DownloadPath))
                {
                    SetDownloadPathError("settings.pathInvalid");
                    _firstInvalidInput = DownloadPathInput;
                    FinishFieldValidation();
                    return;
                }
                bool confirmRoot = _downloadRootReselected || DestinationPathChanged(candidate.DownloadPath);
                if (confirmRoot || candidate.MinimumFreeSpaceGiB != _config.MinimumFreeSpaceGiB)
                {
                    DownloadDestinationResult? check = await CheckDestinationAsync(candidate.DownloadPath, candidate.MinimumFreeSpaceGiB);
                    if (check?.CanApply != true) return;
                    if (confirmRoot)
                        candidate.StoredDownloadRoot = candidate.PendingDownloadRootBinding = check.VerifiedRoot;
                }
                if (_isClosed || !CanApplySettings) return;
                if (!await SaveWithDownloadStorageChoiceAsync(candidate)) return;
                bool readingFilesCleanedUp = _applySettings != null || candidate.RememberReadingPosition
                    || await Task.Run(candidate.TryCleanUpReadingPositionAfterOptOut);

                if (_applySettings == null)
                {
                    bool changedTheme = _config.Theme != candidate.Theme || _config.UsesSystemAccent != candidate.UsesSystemAccent;
                    bool changedTokens = !_config.PersonalAppearance.Equals(candidate.PersonalAppearance)
                        || _config.CompactDensity != candidate.CompactDensity
                        || _config.ReadingFontSize != candidate.ReadingFontSize;
                    _config.CopyFrom(candidate);
                    if (changedTheme) ApplyTrialVariant(null);
                    else if (changedTokens) ThemeRuntime.TryApplyConfiguration(_config, out _);
                }
                else if (!_applySettingsPublishesConfig)
                    _config.CopySettingsFieldsFrom(candidate);
                _initialCompactDensity = _config.CompactDensity;
                _initialReadingFontSize = _config.ReadingFontSize;
                _initialReaderColorScheme = _config.ReaderColorScheme;
                _initialWorkspaceMode = _config.WorkspaceMode;
                if (!_isClosed)
                {
                    CancelChangesAfterSave(savedShortcuts);
                    SetStatusMessage(ShortcutsEditor.IsDirty ? "settings.unsaved" : "settings.saved");
                    if (!readingFilesCleanedUp) SetErrorMessage("resume.optOutCleanupFailed");
                    IsBusy = false;
                    Saved?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception exception)
            {
                ErrorDetails = exception.ToString();
                SetErrorMessage("settings.saveProblem");
                SetStatusMessage("settings.unsaved");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private Config BuildSettingsCandidate(string normalizedPath, ShortcutBindingsSection savedShortcuts)
        {
            Config candidate = _config.Clone();
            if (_importedSettings is { ImportedSettings: { } fields } imported)
            {
                fields.Apply(imported, candidate);
                candidate.ImportedSettings = fields;
            }
            ShortcutBindingsCommit.ApplyTo(candidate, savedShortcuts);
            candidate.DownloadPath = normalizedPath;
            candidate.RecheckTimer = GetPositiveInteger(RecheckTimer, Texts.T("settings.recheckLabel"));
            ApplyAdaptiveRecheckDraft(candidate);
            ApplyMediaVerificationDraft(candidate);
            ApplyArchiveThumbnailsDraft(candidate);
            candidate.MaxParallelDownloads = GetInteger(MaxParallelDownloads, Texts.T("settings.parallelLabel"), Config.MaxParallelDownloadsMinimum, Config.MaxParallelDownloadsMaximum);
            candidate.ParallelDownloadsSafetyLimit = GetInteger(ParallelDownloadsSafetyLimit, ParallelSafetyLabel, 1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit);
            candidate.ParallelDownloadsPerSource = GetInteger(ParallelDownloadsPerSource, ParallelDownloadsPerSourceLabel,
                1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit);
            candidate.SaveUrlsOnExit = SaveUrlsOnExit;
            candidate.ShowBoardAdmissionWizard = ShowBoardAdmissionWizard;
            candidate.MinimizeToTray = MinimizeToTray;
            candidate.CloseToTray = CloseToTray;
            candidate.StartInTray = StartInTray;
            candidate.Theme = SelectedTheme?.Value ?? _config.Theme;
            candidate.IconPreference = SelectedIconPack?.Value ?? _config.IconPreference;
            candidate.WindowBorderColor = SelectedWindowBorderColor?.Value ?? _config.WindowBorderColor;
            WindowMaterialDraft.ApplyTo(candidate);
            ApplyPlatformMannersDraft(candidate);
            candidate.Animations = SelectedAnimations?.Value ?? _config.Animations;
            ApplyDesignEffectsDraft(candidate);
            candidate.WorkspaceMode = SelectedWorkspaceMode?.Value ?? _config.WorkspaceMode;
            candidate.SettingsColumnsWidth = GetInteger(SettingsColumnsWidth, SettingsColumnsWidthLabel,
                Config.SettingsColumnsWidthMinimum, Config.SettingsColumnsWidthMaximum);
            bool viewChanged = WorkViewSetting.Parse(candidate.WorkspaceMode) != WorkViewSetting.Parse(_initialWorkspaceMode);
            if (CompactDensity != _initialCompactDensity || _importedSettings != null)
                candidate.CompactDensity = CompactDensity;
            if (PendingImportedReadingFontSize is { } importedSize && (viewChanged || importedSize != _initialReadingFontSize))
                candidate.ReadingFontSize = importedSize;
            SaveDesignTokenDraft(candidate);
            candidate.StatsHeaderGraph = SelectedStatsHeaderGraph?.Value ?? _config.StatsHeaderGraph;
            candidate.HeaderTagline = SelectedHeaderTagline?.Value ?? _config.HeaderTagline;
            candidate.HeaderTaglineFixedId = HeaderTaglineFixedEnabled ? SelectedHeaderTaglineFixed?.Value ?? _config.HeaderTaglineFixedId : _config.HeaderTaglineFixedId;
            candidate.Language = SelectedLanguage?.Code ?? _config.Language;
            candidate.SettingsBaselineCompactDensity = _initialCompactDensity;
            if (_readingFontSizeEdited && SelectedReadingFontSize?.Value is { } selectedReadingFontSize)
                candidate.ChooseReadingFontSize(selectedReadingFontSize);
            ApplyReaderTypographyDraft(candidate);
            candidate.SettingsBaselineReadingFontSize = _initialReadingFontSize;
            candidate.SettingsBaselineWorkspaceMode = _initialWorkspaceMode;
            candidate.ReaderPostWidth = SelectedReaderPostWidth?.Value ?? _config.ReaderPostWidth;
            candidate.VideoAutoplay = VideoAutoplay;
            candidate.VideoStartMuted = VideoStartMuted;
            candidate.VideoVolume = VideoVolume;
            candidate.VideoHardwareDecoding = SelectedVideoDecoding?.Value ?? Config.VideoDecodingAutomatic;
            candidate.SettingsBaselineVideoVolume = _initialVideoVolume;
            CaptureGalleryPlaybackDraft().ApplyTo(candidate);
            candidate.SettingsBaselineGalleryPlayback = _initialGalleryPlayback;
            candidate.ShowShortcutHelp = ShowShortcutHelp;
            candidate.RememberReadingPosition = RememberReadingPosition;
            candidate.MonitorClipboardUrls = MonitorClipboardUrls;
            candidate.SubmitUrlsOnPaste = SubmitUrlsOnPaste;
            candidate.AutomaticUpdateChecks = AutomaticUpdateChecks;
            candidate.ShowInformationNotifications = ShowInformationNotifications;
            ApplyWorkViewSwitchNoticeDraft(candidate);
            ApplyToastDraft(candidate);
            ApplySystemNotificationsDraft(candidate);
            ApplyReaderFindHistoryDraft(candidate);
            ApplyReaderTagQuickSuggestionDraft(candidate);
            ApplyShutdownLimitDraft(candidate);
            ApplyBulkRetryDraft(candidate);
            candidate.ShowWarningNotifications = ShowWarningNotifications;
            candidate.ShowErrorNotifications = ShowErrorNotifications;
            candidate.IncludePrereleaseUpdates = IncludePrereleaseUpdates;
            candidate.UpdateIntervalHours = GetInteger(UpdateIntervalHours, UpdateIntervalLabel, Config.UpdateIntervalMinimumHours, Config.UpdateIntervalMaximumHours);
            candidate.UpdateRetryMinutes = GetInteger(UpdateRetryMinutes, UpdateRetryLabel, Config.UpdateRetryMinimumMinutes, Config.UpdateRetryMaximumMinutes);
            candidate.MinimumFreeSpaceGiB = GetInteger(MinimumFreeSpaceGiB, ReserveLabel, Config.MinimumFreeSpaceGiBMinimum, Config.MinimumFreeSpaceGiBMaximum);
            candidate.PluginMaximumProductionWorkers = GetInteger(ProductionWorkers, ProductionWorkersLabel, 1, 8);
            candidate.PluginWorkerIdleMinutes = GetInteger(WorkerIdleMinutes, WorkerIdleMinutesLabel, 1, 30);
            candidate.PluginSourceHeapMiB = GetInteger(SourceHeapMiB, SourceHeapMiBLabel, 128, 1024);
            candidate.PluginFilterHeapMiB = GetInteger(FilterHeapMiB, FilterHeapMiBLabel, 256, 2048);
            SaveLocalTaggerLimits(candidate);
            candidate.BooruCatalogLimitMiB = GetInteger(BooruCatalogMiB, BooruCatalogMiBLabel, Config.BooruCatalogMinimumLimitMiB, Config.BooruCatalogMaximumLimitMiB);
            candidate.BooruRetryAfterCooldownHours = GetInteger(BooruRetryAfterCooldownHours, BooruRetryAfterCooldownHoursLabel, Config.BooruRetryAfterCooldownMinimumHours, Config.BooruRetryAfterCooldownMaximumHours);
            candidate.PrivateTagLimit = GetInteger(PrivateTagLimit, PrivateTagLimitLabel, Config.PrivateTagMinimumLimit, Config.PrivateTagMaximumLimit);
            candidate.PrivateTagFileLimitMiB = GetInteger(PrivateTagFileMiB, PrivateTagFileMiBLabel, Config.PrivateTagFileMinimumLimitMiB, Config.PrivateTagFileMaximumLimitMiB);
            candidate.PrivateTagCustomKindLimit = GetInteger(PrivateTagCustomKindLimit, PrivateTagCustomKindLimitLabel, Config.PrivateTagCustomKindMinimum, Config.PrivateTagCustomKindMaximum);
            candidate.PrivateTagParentLimit = GetInteger(PrivateTagParentLimit, PrivateTagParentLimitLabel, Config.PrivateTagParentMinimum, Config.PrivateTagParentMaximum);
            candidate.SavedMediaFilterLimit = GetInteger(SavedMediaFilterLimit, SavedMediaFilterLimitLabel, Config.SavedMediaFilterMinimum, Config.SavedMediaFilterMaximum);
            candidate.MediaIndexCacheLimitMiB = GetInteger(MediaIndexCacheMiB, MediaIndexCacheMiBLabel, Config.MediaIndexCacheMinimumLimitMiB, Config.MediaIndexCacheMaximumLimitMiB);
            candidate.JournalStartupCacheMiB = GetInteger(JournalStartupCacheMiB, JournalStartupCacheMiBLabel, Persistence.WorkStateStore.JournalStartupCacheMinMiB, Persistence.WorkStateStore.JournalStartupCacheMaxMiB);
            candidate.FavoriteEntryLimit = GetInteger(FavoriteEntryLimit, FavoriteEntryLimitLabel, Config.FavoriteEntryLimitMinimum, Config.FavoriteEntryLimitMaximum);
            candidate.FavoriteFileLimitMiB = GetInteger(FavoriteFileLimitMiB, FavoriteFileLimitMiBLabel, Config.FavoriteFileLimitMiBMinimum, Config.FavoriteFileLimitMiBMaximum);
            candidate.PostBookmarkLimit = GetInteger(PostBookmarkLimit, PostBookmarkLimitLabel, Config.PostBookmarkLimitMinimum, Config.PostBookmarkLimitMaximum);
            candidate.SavedSearchLimit = GetInteger(SavedSearchLimit, SavedSearchLimitLabel, Config.SavedSearchLimitMinimum, Config.SavedSearchLimitMaximum);
            candidate.ReaderGroupLimit = GetInteger(ReaderGroupLimit, ReaderGroupLimitLabel, Config.ReaderGroupLimitMinimum, Config.ReaderGroupLimitMaximum);
            candidate.ProfileRegistryLimit = GetInteger(ProfileRegistryLimit, ProfileRegistryLimitLabel, Config.ProfileRegistryLimitMinimum, Config.ProfileRegistryLimitMaximum);
            candidate.SourcesWatchPreviewRows = GetInteger(SourcesWatchPreviewRows, SourcesWatchPreviewRowsLabel, Config.SourcesWatchPreviewRowsMinimum, Config.SourcesWatchPreviewRowsMaximum);
            candidate.ExportConfirmFiles = GetInteger(ExportConfirmFiles, ExportConfirmFilesLabel, Config.ExportConfirmFilesMinimum, Config.ExportConfirmFilesMaximum);
            candidate.ExportConfirmGiB = GetInteger(ExportConfirmGiB, ExportConfirmGiBLabel, Config.ExportConfirmGiBMinimum, Config.ExportConfirmGiBMaximum);
            candidate.PosterCacheLimitMiB = GetInteger(PosterCacheLimitMiB, PosterCacheLimitMiBLabel, Config.PosterCacheLimitMiBMinimum, Config.PosterCacheLimitMiBMaximum);
            candidate.PosterCacheFileLimit = GetInteger(PosterCacheFileLimit, PosterCacheFileLimitLabel, Config.PosterCacheFileLimitMinimum, Config.PosterCacheFileLimitMaximum);
            candidate.AudioProbeCacheLimitMiB = GetInteger(AudioProbeCacheLimitMiB, AudioProbeCacheLimitMiBLabel, Config.AudioProbeCacheLimitMiBMinimum, Config.AudioProbeCacheLimitMiBMaximum);
            candidate.AudioProbeCacheEntries = GetInteger(AudioProbeCacheEntries, AudioProbeCacheEntriesLabel, Config.AudioProbeCacheEntriesMinimum, Config.AudioProbeCacheEntriesMaximum);
            candidate.ThumbnailCacheTiles = GetInteger(ThumbnailCacheTiles, ThumbnailCacheTilesLabel, Config.ThumbnailCacheTilesMinimum, Config.ThumbnailCacheTilesMaximum);
            candidate.ClipboardUrlLimit = GetInteger(ClipboardUrlLimit, ClipboardUrlLimitLabel, Config.ClipboardUrlLimitMinimum, Config.ClipboardUrlLimitMaximum);
            candidate.ClipboardTextLimitKiB = GetInteger(ClipboardTextLimitKiB, ClipboardTextLimitKiBLabel, Config.ClipboardTextLimitKiBMinimum, Config.ClipboardTextLimitKiBMaximum);
            candidate.GalleryImageCacheMiB = GetInteger(GalleryImageCacheMiB, GalleryImageCacheMiBLabel, Config.GalleryImageCacheMiBMinimum, Config.GalleryImageCacheMiBMaximum);
            candidate.GalleryPreloadAhead = GetInteger(GalleryPreloadAhead, GalleryPreloadAheadLabel, Config.GalleryPreloadAheadMinimum, Config.GalleryPreloadAheadMaximum);
            candidate.GalleryPreloadBehind = GetInteger(GalleryPreloadBehind, GalleryPreloadBehindLabel, Config.GalleryPreloadBehindMinimum, Config.GalleryPreloadBehindMaximum);
            candidate.ImageTileDiskCacheMiB = GetInteger(ImageTileDiskCacheMiB, ImageTileDiskCacheMiBLabel, Config.ImageTileDiskCacheMiBMinimum, Config.ImageTileDiskCacheMiBMaximum);
            candidate.PixelBufferReleaseSeconds = GetInteger(PixelBufferReleaseSeconds, PixelBufferReleaseSecondsLabel, Config.PixelBufferReleaseSecondsMinimum, Config.PixelBufferReleaseSecondsMaximum);
            candidate.ImportMaxFilesPerBatch = GetInteger(ImportMaxFilesPerBatch, ImportMaxFilesPerBatchLabel, Config.ImportMaxFilesPerBatchMinimum, Config.ImportMaxFilesPerBatchMaximum);
            candidate.ImportMaxBatchGiB = GetInteger(ImportMaxBatchGiB, ImportMaxBatchGiBLabel, Config.ImportMaxBatchGiBMinimum, Config.ImportMaxBatchGiBMaximum);
            candidate.ImportMaxFileMiB = GetInteger(ImportMaxFileMiB, ImportMaxFileMiBLabel, Config.ImportMaxFileMiBMinimum, Config.ImportMaxFileMiBMaximum);
            candidate.ImportMaxTotalFiles = GetInteger(ImportMaxTotalFiles, ImportMaxTotalFilesLabel, Config.ImportMaxTotalFilesMinimum, Config.ImportMaxTotalFilesMaximum);
            candidate.ImportMaxTagsPerBatch = GetInteger(ImportMaxTagsPerBatch, ImportMaxTagsPerBatchLabel, Config.ImportMaxTagsPerBatchMinimum, Config.ImportMaxTagsPerBatchMaximum);
            candidate.ImportMaxBatches = GetInteger(ImportMaxBatches, ImportMaxBatchesLabel, Config.ImportMaxBatchesMinimum, Config.ImportMaxBatchesMaximum);
            candidate.FolderSourceMaxFiles = GetInteger(FolderSourceMaxFiles, FolderSourceMaxFilesLabel, Config.FolderSourceMaxFilesMinimum, Config.FolderSourceMaxFilesMaximum);
            candidate.FolderSourceMaxRoots = GetInteger(FolderSourceMaxRoots, FolderSourceMaxRootsLabel, Config.FolderSourceMaxRootsMinimum, Config.FolderSourceMaxRootsMaximum);
            candidate.FolderSourceHashParallelism = GetInteger(FolderSourceHashParallelism, FolderSourceHashParallelismLabel, Config.FolderSourceHashParallelismMinimum, Config.FolderSourceHashParallelismMaximum);
            candidate.FolderSourceHashMaxFileGiB = GetInteger(FolderSourceHashMaxFileGiB, FolderSourceHashMaxFileGiBLabel, Config.FolderSourceHashMaxFileGiBMinimum, Config.FolderSourceHashMaxFileGiBMaximum);
            candidate.FolderSourceRescanMinutes = GetInteger(FolderSourceRescanMinutes, FolderSourceRescanMinutesLabel, Config.FolderSourceRescanMinutesMinimum, Config.FolderSourceRescanMinutesMaximum);
            candidate.FolderSourceCatalogLimitMiB = GetInteger(FolderSourceCatalogLimitMiB, FolderSourceCatalogLimitMiBLabel, Config.FolderSourceCatalogLimitMiBMinimum, Config.FolderSourceCatalogLimitMiBMaximum);
            candidate.FolderSourceGalleryHashWindow = GetInteger(FolderSourceGalleryHashWindow, FolderSourceGalleryHashWindowLabel, Config.FolderSourceGalleryHashWindowMinimum, Config.FolderSourceGalleryHashWindowMaximum);
            candidate.FolderSourceBackgroundHashing = FolderSourceBackgroundHashing;
            candidate.MediaIndexMaxEntries = GetInteger(MediaIndexMaxEntries, MediaIndexMaxEntriesLabel, Config.MediaIndexMaxEntriesMinimum, Config.MediaIndexMaxEntriesMaximum);
            candidate.MediaIndexMaxThreads = GetInteger(MediaIndexMaxThreads, MediaIndexMaxThreadsLabel, Config.MediaIndexMaxThreadsMinimum, Config.MediaIndexMaxThreadsMaximum);
            candidate.ImportCatalogLimitMiB = GetInteger(ImportCatalogLimitMiB, ImportCatalogLimitMiBLabel, Config.ImportCatalogLimitMiBMinimum, Config.ImportCatalogLimitMiBMaximum);
            ApplyStatisticsDraft(candidate, _config);
            ApplyReaderDraft(candidate);
            ApplyBooruSearchDraft(candidate);
            ApplyYtDlpDraft(candidate);
            ApplyTagQueueDraft(candidate);
            ApplyBooruGalleryDraft(candidate);
            candidate.BooruListLayout = CaptureBooruListDraft();
            ApplyViewerDraft(candidate);
            if (_importedSettings != null && candidate.GalleryLayoutResetRequested)
                GalleryLayoutPreferences.Default.ApplyTo(candidate);
            ApplyExportFilenameTemplateDraft(candidate);
            ApplyQuickTagDraft(candidate);
            ApplyLimitsDraft(candidate);
            ApplyFooterDraft(candidate);
            ApplyViewerBackdropDraft(candidate);
            ApplyAccentEffectsDraft(candidate);
            ApplyMascotDraft(candidate);

            if (BandwidthLimiterMB is not decimal rate || !Config.TryConvertBandwidthMiB(rate, out long bandwidth))
                throw new ArgumentException(Texts.T("settings.bandwidthRange", BandwidthLabel, Config.BandwidthLimiterMaximumMiB));
            candidate.BandwidthLimiter = bandwidth;
            return candidate;
        }

        private void CancelChangesAfterSave(ShortcutBindingsSection savedShortcuts)
        {
            using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
            ShortcutsEditor.CommitSaved(savedShortcuts);
            ClearImportedSettings();
            _downloadRootReselected = false;
            DownloadPath = _config.DownloadPath;
            RecheckTimer = _config.RecheckTimer;
            MaxParallelDownloads = _config.MaxParallelDownloads;
            ParallelDownloadsSafetyLimit = _config.ParallelDownloadsSafetyLimit;
            ParallelDownloadsPerSource = _config.ParallelDownloadsPerSource;
            BandwidthLimiterMB = _config.BandwidthLimiter / (1024m * 1024m);
            DisableEffectsOnBatteryOrRdp = _config.DisableEffectsOnBatteryOrRdp;
            SetCompactDensityWithoutDraftEdit(_config.CompactDensity);
            VideoAutoplay = _config.VideoAutoplay;
            VideoStartMuted = _config.VideoStartMuted;
            _initialVideoVolume = _config.VideoVolume;
            VideoVolume = _config.VideoVolume;
            SelectVideoDecoding(_config.VideoHardwareDecoding);
            ResetGalleryPlaybackDraft();
            ShowShortcutHelp = _config.ShowShortcutHelp;
            RememberReadingPosition = _config.RememberReadingPosition;
            MonitorClipboardUrls = _config.MonitorClipboardUrls;
            SubmitUrlsOnPaste = _config.SubmitUrlsOnPaste;
            AutomaticUpdateChecks = _config.AutomaticUpdateChecks;
            ShowInformationNotifications = _config.ShowInformationNotifications;
            LoadWorkViewSwitchNoticeDraft(_config);
            LoadToastDraft(_config);
            LoadSystemNotificationsDraft(_config);
            LoadReaderFindHistoryDraft(_config);
            LoadReaderTagQuickSuggestionDraft(_config);
            LoadShutdownLimitDraft(_config);
            ShowWarningNotifications = _config.ShowWarningNotifications;
            ShowErrorNotifications = _config.ShowErrorNotifications;
            IncludePrereleaseUpdates = _config.IncludePrereleaseUpdates;
            LoadUpdateScheduleDraft(_config);
            LoadBudgetsDraft(_config);

            LoadStatisticsDraft(_config);
            LoadReaderDraft(_config);
            LoadReaderTypographyDraft(_config);
            LoadBooruSearchDraft(_config);
            LoadYtDlpDraft(_config);
            LoadTagQueueDraft(_config);
            LoadBooruGalleryDraft(_config);
            LoadBooruListDraft(_config);
            LoadTaggingDraft(_config);
            LoadViewerDraft(_config);
            LoadMascotDraft(_config);
            LoadExportFilenameTemplateDraft(_config);
            LoadQuickTagDraft(_config);
            LoadDesignEffectsDraft(_config);
            LoadLimitsDraft(_config);
            LoadWorkViewSwitchNoticeDraft(_config);
            LoadToastDraft(_config);
            LoadSystemNotificationsDraft(_config);
            LoadReaderFindHistoryDraft(_config);
            LoadReaderTagQuickSuggestionDraft(_config);
            LoadShutdownLimitDraft(_config);
            LoadBulkRetryDraft(_config);
            LoadAdaptiveRecheckDraft(_config);
            LoadMediaVerificationDraft(_config);
            LoadArchiveThumbnailsDraft(_config);
            LoadFooterDraft(_config);
            LoadEffectsDraft(_config);
            LoadWindowMaterialDraft(_config);
            LoadSettingsColumnsWidth(_config);
            LoadPlatformMannersDraft(_config);
            LoadViewerBackdropInterfaceDraft(_config);
            LoadAccentEffectsDraft(_config);
            LoadMascotDraft(_config);
            RefreshChoices(_config.Theme, _config.WorkspaceMode, _config.Language);
            if (SelectedIconPack?.Value != _config.IconPreference) RefreshIconPackChoices(_config.IconPreference);
            ResetNumber(RecheckTimerInput, RecheckTimer!.Value);
            ResetNumber(ParallelDownloadsInput, MaxParallelDownloads!.Value);
            ResetNumber(ParallelDownloadsSafetyInput, ParallelDownloadsSafetyLimit!.Value);
            ResetNumber(ParallelDownloadsPerSourceInput, ParallelDownloadsPerSource!.Value);
            ResetNumber(BandwidthInput, BandwidthLimiterMB!.Value);
            ResetNumber(GallerySlideshowSecondsInput, GallerySlideshowSeconds!.Value);
            ResetNumber(VideoVolumeInput, VideoVolume);
            ResetGroupBaselines();
            _shortcutValidationBlocked = false;
            UpdateGoToFieldButton();
            NotifyDraftStatusChanged();
        }

        private void ClearGalleryPlaybackError()
        {
            GallerySlideshowSecondsInputError.IsVisible = false;
            GallerySlideshowSecondsInputError.Text = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GallerySlideshowSecondsHelp)));
        }

        internal static bool TryParseGalleryImageSeconds(string? text, NumberStyles style, IFormatProvider? format, out int seconds)
        {
            seconds = 0;
            if (!decimal.TryParse(text, style, format, out decimal number) || number < 1 || number > 300 || decimal.Truncate(number) != number)
                return false;
            seconds = decimal.ToInt32(number);
            return true;
        }

        private bool ValidateGalleryPlaybackDraft(bool focusError = true)
        {
            if (!IsGallerySlideshow) return true;
            if (TryParseGalleryImageSeconds(GallerySlideshowSecondsInput.Text, GallerySlideshowSecondsInput.ParsingNumberStyle,
                GallerySlideshowSecondsInput.NumberFormat, out _) && !DataValidationErrors.GetHasErrors(GallerySlideshowSecondsInput)) return true;
            GallerySlideshowSecondsInputError.Text = Texts.T("settings.fieldInteger", GallerySlideshowSecondsLabel, 1, 300);
            GallerySlideshowSecondsInputError.IsVisible = true;
            SweepGroups();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GallerySlideshowSecondsHelp)));
            _firstInvalidInput ??= GallerySlideshowSecondsInput;
            return FinishFieldValidation(focusError);
        }

        private GalleryPlaybackPreferences CaptureGalleryPlaybackDraft()
        {
            // Inactive slideshow controls cannot block an unrelated save with rejected hidden text.
            int seconds = TryParseGalleryImageSeconds(GallerySlideshowSecondsInput.Text, GallerySlideshowSecondsInput.ParsingNumberStyle,
                GallerySlideshowSecondsInput.NumberFormat, out int parsed) ? parsed : _initialGalleryPlayback.ImageSeconds;
            GalleryPlaybackMode mode = SelectedGalleryPlaybackMode?.Value == "Slideshow" ? GalleryPlaybackMode.Slideshow : GalleryPlaybackMode.Manual;
            var video = CaptureGalleryVideoDraft();
            return new(mode, seconds, GalleryMediaFocus, GalleryOverlayControls, GalleryAutoHideControls, GalleryOverlayPostContext,
                video.Repeat, video.Rule, video.Seconds, video.Repeats,
                _initialGalleryPlayback.PauseOnFocusLoss, _initialGalleryPlayback.PictureOnly, _initialGalleryPlayback.Order,
                video.KeepSpeed);
        }

        private static int GetInteger(decimal? value, string label, int minimum, int maximum)
        {
            if (!value.HasValue || value < minimum || value > maximum || decimal.Truncate(value.Value) != value.Value)
                throw new ArgumentException(Texts.T("budgets.range", label, minimum, maximum));
            return decimal.ToInt32(value.Value);
        }

        private static int GetPositiveInteger(decimal? value, string label)
        {
            if (!value.HasValue || value.Value <= 0 || value.Value > int.MaxValue || decimal.Truncate(value.Value) != value.Value)
            {
                throw new ArgumentException(Texts.T("settings.positiveInteger", label));
            }

            return decimal.ToInt32(value.Value);
        }

        private void SetField<T>(ref T field, T value, string propertyName)
        {
            // Replacing the translated CPU labels temporarily clears the bound SelectedIndex.
            if (_refreshingLanguageLabels && propertyName == nameof(PerfCpuDisplayIndex)) return;
            if (!EqualityComparer<T>.Default.Equals(field, value))
            {
                field = value;
                // Replacing a translated ItemsSource can write a new choice object or
                // a transient null through the binding during the language refresh.
                bool rebindingChoice = _refreshingLanguageLabels &&
                    (typeof(T) == typeof(SettingsChoice) || typeof(T) == typeof(LanguageInfo));
                bool draftEdit = !rebindingChoice && propertyName is not (nameof(IsBusy) or nameof(ErrorMessage) or nameof(ErrorDetails) or nameof(StatusMessage));
                if (draftEdit)
                {
                    _draftRevision++;
                    RetireSavedStatus();
                    _destinationWait?.Cancel();
                    _destinationStatus = null;
                    if (!_isClosed && _config != null)
                    {
                        NotifyDestinationPreviewChanged();
                        NotifyDestinationStatusChanged();
                    }
                }
                if (!_isClosed)
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
                    if (draftEdit)
                        NotifyDraftStatusChanged();
                }
            }
        }
    }

    public sealed record SettingsChoice(string Value, string Label);
}
