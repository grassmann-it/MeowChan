using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private readonly MenuItem _submitOnPasteItem = new() { ToggleType = MenuItemToggleType.CheckBox };
    private readonly MenuItem _monitorClipboardItem = new() { ToggleType = MenuItemToggleType.CheckBox };
    private readonly MenuItem _importClipboardItem = new();
    private readonly MenuItem _archiveThreadOnceItem = new();
    private readonly MenuItem _collectDownloadLinksItem = new();
    private readonly MenuItem _importVideoLinkItem = new();
    private readonly MenuItem _lastAdmissionItem = new();
    private readonly MenuItem _downloadStorageItem = new();
    private readonly MenuItem _downloadRecheckSettingsItem = new();
    private readonly MenuItem _downloadsBottomDockItem = new() { ToggleType = MenuItemToggleType.CheckBox };
    private bool _downloadRecheckSettingsVisit;
    private bool _intakeSettingSaving;
    private int _urlInputRevision;
    private bool _clearingAcceptedInput;
    private bool _intakeCompact;

    private void InitializeDownloadsIntake()
    {
        InitializeAdmissionFlyout();
        InitializeDownloadsDisabledSourceBar();
        UrlInput.SizeChanged += (_, e) => AdmissionStatusButton.MaxWidth = Math.Floor(e.NewSize.Width * 0.45);
        UrlInput.TextChanging += (_, _) =>
        {
            _urlInputRevision++;
            if (!_clearingAcceptedInput && !_admissionPending) HideAdmissionStatus();
        };
        UrlInput.TextChanged += (_, _) => OnUrlInputTextChangedForDisabledSource();
        UrlInput.PastingFromClipboard += OnUrlInputPaste;
        AdmissionStatusButton.AddHandler(KeyDownEvent, OnAdmissionStatusKeyDown, RoutingStrategies.Tunnel);
        AdmissionStatusButton.GotFocus += (_, _) => StopAdmissionStatusTimeout();
        AdmissionStatusButton.LostFocus += (_, _) =>
        {
            if (!_admissionFlyout.IsOpen) ScheduleAdmissionStatusTimeout();
        };

        var menu = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            ItemsSource = new Control[]
            {
                _submitOnPasteItem, _monitorClipboardItem, new Separator(),
                _importClipboardItem, _collectDownloadLinksItem, _archiveThreadOnceItem, _importVideoLinkItem,
                new Separator(), _lastAdmissionItem
            }
        };
        menu.Opening += (_, _) => RefreshIntakeMenu();
        BindShellPopup(DownloadsIntakeMenuButton, menu);
        RestoreDownloadsMenuFocus(DownloadsIntakeMenuButton);
        var management = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            ItemsSource = new Control[] { _downloadRecheckSettingsItem, _downloadStorageItem, _confirmStorageItem, new Separator(), _downloadsBottomDockItem }
        };
        management.Opening += (_, _) => RefreshDownloadsManagementMenu();
        BindShellPopup(DownloadsPageMenuButton, management);
        RestoreDownloadsMenuFocus(DownloadsPageMenuButton);
        _downloadsBottomDockItem.Click += (_, _) => ToggleDownloadsBottomDock();
        AutomationProperties.SetAutomationId(_downloadsBottomDockItem, "DownloadsToggleBottomDock");
        InitializeStorageConfirmation();
        _submitOnPasteItem.Click += OnIntakeSettingClick;
        _monitorClipboardItem.Click += OnIntakeSettingClick;
        _importClipboardItem.Click += OnEmptyStateImportClick;
        _archiveThreadOnceItem.Click += (_, _) => OpenActions.Start(ArchiveThreadOnceAsync, "downloads.archive-once");
        _collectDownloadLinksItem.Click += (_, _) => Dispatcher.UIThread.Post(
            () => OpenActions.Start(OpenDownloadLinkCollectionAsync, "downloads.collect-links"), DispatcherPriority.Input);
        _importVideoLinkItem.Click += (_, _) => OpenActions.Start(OpenVideoImportAsync, "downloads.video-import");
        _downloadStorageItem.Click += OnDownloadStorageMenuClick;
        _downloadRecheckSettingsItem.Click += OnDownloadRecheckSettingsClick;
        _lastAdmissionItem.Click += (_, _) =>
            Dispatcher.UIThread.Post(() => ShowAdmissionFlyout(AdmissionStatusButton.IsVisible ? AdmissionStatusButton : DownloadsIntakeMenuButton),
                DispatcherPriority.Input);
    }

    private void LocalizeDownloadsIntake()
    {
        string hint = Texts.T("downloads.inputHint");
        ToolTip.SetTip(UrlInput, hint);
        AutomationProperties.SetHelpText(UrlInput, hint);
        AutomationProperties.SetName(UrlInput, Texts.T("downloads.urlPlaceholder"));
        string pasteLabel = Texts.T("downloads.pasteSubmits");
        string pasteHint = Texts.T("downloads.pasteSubmits.hint");
        _submitOnPasteItem.Header = pasteLabel;
        ToolTip.SetTip(_submitOnPasteItem, pasteHint);
        AutomationProperties.SetAutomationId(_submitOnPasteItem, "DownloadsSubmitOnPaste");
        AutomationProperties.SetName(_submitOnPasteItem, pasteLabel);
        AutomationProperties.SetHelpText(_submitOnPasteItem, pasteHint);
        RefreshSubmitOnPaste();
        WorkspaceIcons.MakeSquare(DownloadsIntakeMenuButton, WorkspaceIcons.More, Texts.T("downloads.intakeMenu"));
        WorkspaceIcons.MakeSquare(DownloadsPageMenuButton, WorkspaceIcons.More,
            Texts.T("downloads.title") + " · " + Texts.T("workview.moreSettings"));
        _monitorClipboardItem.Header = Texts.T("settings.monitorClipboard");
        CommandBindings.Apply(_importClipboardItem, "watch.import-clipboard");
        _collectDownloadLinksItem.Header = Texts.T("downloads.collectLinks.menu");
        _collectDownloadLinksItem.Icon = CommandBindings.Icon("input.focus-url");
        AutomationProperties.SetAutomationId(_collectDownloadLinksItem, "DownloadsCollectLinks");
        _archiveThreadOnceItem.Header = Texts.T("downloads.archiveOnce.menu");
        _archiveThreadOnceItem.Icon = CommandBindings.Icon("navigation.archive");
        AutomationProperties.SetAutomationId(_archiveThreadOnceItem, "DownloadsArchiveThreadOnce");
        AutomationProperties.SetHelpText(_archiveThreadOnceItem, Texts.T("downloads.archiveOnce.hint"));
        ToolTip.SetTip(_archiveThreadOnceItem, Texts.T("downloads.archiveOnce.hint"));
        _importVideoLinkItem.Header = Texts.T("ytdlp.menu");
        _importVideoLinkItem.Icon = CommandBindings.Icon("import.open");
        AutomationProperties.SetAutomationId(_importVideoLinkItem, "DownloadsImportVideoLink");
        _lastAdmissionItem.Header = Texts.T("admission.details.last");
        _lastAdmissionItem.Icon = CommandBindings.Icon("navigation.reading-history");
        AutomationProperties.SetAutomationId(_lastAdmissionItem, "DownloadsLastAdmissionResults");
        ToolTip.SetShowOnDisabled(_lastAdmissionItem, true);
        _downloadStorageItem.Header = Texts.T("downloadStorage.manage");
        _downloadStorageItem.Icon = CommandBindings.NamedIcon("hard-drive");
        AutomationProperties.SetAutomationId(_downloadStorageItem, "DownloadsManageStorage");
        _downloadsBottomDockItem.Header = Texts.T("bottomDock.name");
        _downloadRecheckSettingsItem.Header = Texts.T("settings.recheckLabel");
        _downloadRecheckSettingsItem.Icon = CommandBindings.NamedIcon("sliders");
        AutomationProperties.SetAutomationId(_downloadRecheckSettingsItem, "DownloadsRecheckSettings");
        RefreshStorageConfirmation();
        LocalizeAdmissionFlyout();
        LocalizeDownloadsDisabledSourceBar();
        RefreshAdmissionStatus();
        UpdateAddUrlButton();
    }

    private void RefreshSubmitOnPaste()
    {
        bool enabled = _config.SubmitUrlsOnPaste;
        _submitOnPasteItem.IsChecked = enabled;
        UrlInput.PlaceholderText = Texts.T(enabled ? "downloads.pasteSubmits.placeholder" : "downloads.urlPlaceholder");
    }

    private void UpdateDownloadsIntakeLayout()
    {
        if (_admissionFlyout is { IsOpen: true, Content: Control content }) SizeAdmissionFlyout(content);
        bool compact = Bounds.Width > 0 && Bounds.Width < 720;
        if (_intakeCompact == compact) return;
        _intakeCompact = compact;
        UpdateAddUrlButton();
        RefreshAdmissionStatus();
    }

    private void UpdateAddUrlButton()
    {
        string name = Texts.T("action.add");
        string tip = Texts.T("downloads.addHint");
        AddUrlButton.Classes.Set("icon-square", _intakeCompact);
        if (_intakeCompact) CommandBindings.Apply(AddUrlButton, "watch.add-url", iconOnly: true);
        else CommandBindings.ApplyLabeled(AddUrlButton, "watch.add-url", name, _ => tip);
        ToolTip.SetTip(AddUrlButton, tip);
        AutomationProperties.SetName(AddUrlButton, name);
        AutomationProperties.SetHelpText(AddUrlButton, tip);
        CommandBindings.ObservePresentation(AddUrlButton, UpdateAddUrlButton);
    }

    private bool CanUseDownloadsIntakeAction => _restoreCompleted && !_isClosing && !_importing && !_applyingPreferences
        && _selectedPage == WorkspacePage.Downloads && !WorkspaceCommandBusy;

    private bool CanChangeIntakeSettings => _restoreCompleted && !_isClosing && !_intakeSettingSaving && !_applyingPreferences;

    private void UpdateIntakeSettingsAvailability() =>
        _submitOnPasteItem.IsEnabled = _monitorClipboardItem.IsEnabled = CanChangeIntakeSettings;

    private void RefreshIntakeMenu()
    {
        RefreshSubmitOnPaste();
        _monitorClipboardItem.IsChecked = _config.MonitorClipboardUrls;
        UpdateIntakeSettingsAvailability();
        _importClipboardItem.IsEnabled = AddUrlButton.IsEnabled && !WorkspaceCommandBusy;
        _archiveThreadOnceItem.IsEnabled = _collectDownloadLinksItem.IsEnabled = CanUseDownloadsIntakeAction;
        _importVideoLinkItem.IsEnabled = CanOpenManualImport;
        _lastAdmissionItem.IsEnabled = !_admissionPending && _admissionResults.Count > 0;
        string? lastResultsHint = _admissionPending ? Texts.T("admission.status.busy")
            : _lastAdmissionItem.IsEnabled ? null : Texts.T("downloads.noSessionResults");
        ToolTip.SetTip(_lastAdmissionItem, lastResultsHint);
        AutomationProperties.SetHelpText(_lastAdmissionItem, lastResultsHint);
    }

    private void RefreshDownloadsManagementMenu()
    {
        _downloadStorageItem.IsEnabled = _restoreCompleted && !_isClosing && !WorkspaceCommandBusy
            && _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen;
        _downloadRecheckSettingsItem.IsEnabled = _downloadStorageItem.IsEnabled;
        _downloadsBottomDockItem.IsEnabled = !IsDownloadsWatcherTab;
        _downloadsBottomDockItem.IsChecked = DownloadsDock.CaptureState().Mode != DockMode.Hidden;
        RefreshStorageConfirmation();
    }

    private void OnDownloadRecheckSettingsClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            // Let the menu close and return focus to its owner before opening Settings.
            if (!_restoreCompleted || _isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen
                || !NavigateWorkspace(WorkspacePage.Settings)) return;
            _downloadRecheckSettingsVisit = true;
            _settingsEditor?.SetDownloadsReturn(ReturnFromDownloadRecheckSettings);
            RevealSettingsField(SettingsFieldId.RecheckTimer);
        }, DispatcherPriority.Input);

    private void ReturnFromDownloadRecheckSettings()
    {
        if (_isClosing || !_downloadRecheckSettingsVisit || _selectedPage != WorkspacePage.Settings
            || !NavigateWorkspace(WorkspacePage.Downloads)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen) return;
            if (!DownloadsPageMenuButton.Focus()) DownloadsNavigationButton.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void EndDownloadRecheckSettingsVisit()
    {
        if (!_downloadRecheckSettingsVisit) return;
        _downloadRecheckSettingsVisit = false;
        _settingsEditor?.SetDownloadsReturn(null);
    }

    private async void OnIntakeSettingClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeIntakeSettings) return;
        bool submit = !ReferenceEquals(sender, _monitorClipboardItem);
        bool enabled = ((MenuItem)sender!).IsChecked;
        _intakeSettingSaving = true;
        try
        {
            UpdateIntakeSettingsAvailability();
            await _session.SaveViewPreferencesAsync(config =>
            {
                if (submit) config.SubmitUrlsOnPaste = enabled;
                else config.MonitorClipboardUrls = enabled;
            });
            if (_isClosing) return;
            RefreshClipboardMonitor();
            _settingsEditor?.RefreshConfirmedSettings([submit ? SettingsFieldId.SubmitUrlsOnPaste : SettingsFieldId.MonitorClipboardUrls]);
        }
        catch (Exception error)
        {
            Log.Warning(error, "Could not save the Downloads clipboard preference.");
            if (!_isClosing)
                ShowNotification(Texts.T("notification.error"), Texts.T("settings.saveFailed", error.Message), Avalonia.Controls.Notifications.NotificationType.Error,
                    operation: "downloads.clipboard-setting");
        }
        finally
        {
            _intakeSettingSaving = false;
            if (!_isClosing) RefreshIntakeMenu();
        }
    }

    private async void OnUrlInputPaste(object? sender, RoutedEventArgs e)
    {
        if (e.Handled || !_config.SubmitUrlsOnPaste || !string.IsNullOrEmpty(UrlInput.Text) || !AddUrlButton.IsEnabled || Clipboard is not { } clipboard)
            return;

        // The native paste event is shared by the platform gesture and the text box's context menu.
        e.Handled = true;
        int revision = _urlInputRevision;
        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception error)
        {
            Log.Debug(error, "Could not read pasted URL text.");
            return;
        }
        if (_isClosing || string.IsNullOrEmpty(text) || UrlInput.IsReadOnly) return;
        bool submit = revision == _urlInputRevision && string.IsNullOrEmpty(UrlInput.Text)
            && _config.SubmitUrlsOnPaste && AddUrlButton.IsEnabled && _selectedPage == WorkspacePage.Downloads
            && ArePastedUrls(text)
            // Pasting a disabled experimental source offers inline activation. An explicit Add still opens its consent dialog.
            && !AddInput.Split(text).Any(entry => FindInlineDisabledSource(entry) is { IsExperimental: true });
        // SelectedText uses the TextBox's regular edit and undo path.
        UrlInput.SelectedText = text;
        if (submit) await SubmitUrlFieldAsync();
    }

    internal static bool ArePastedUrls(string text)
    {
        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length > 0 && lines.All(url => !url.Any(char.IsWhiteSpace)
            && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && (uri.IsWellFormedOriginalString() || BooruSearchLinks.IsGeneratedDerpibooruSearch(url))
            && AddInput.Split(url).SequenceEqual([url], StringComparer.Ordinal));
    }

    private void OnUrlInputKeyDown(object? sender, KeyEventArgs e)
    {
        // A button inside the text box owns its own Enter and Space.
        if (IsFromAdmissionStatus(e.Source)) return;
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            OnAddUrl(sender, new RoutedEventArgs());
        }
        else if (!e.Handled && IsAdmissionDetailsKey(e) && IntakeOwnsDetailsKey(e.Source))
        {
            e.Handled = true;
            ShowAdmissionFlyout(AdmissionStatusButton);
        }
        else if (IsIntakeEscape(e) && !e.Handled)
        {
            e.Handled = DismissIntakeStep();
        }
    }

    private void OnAdmissionStatusKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsIntakeEscape(e)) e.Handled = DismissIntakeStep();
        else if (!e.Handled && IsAdmissionDetailsKey(e) && IntakeOwnsDetailsKey(e.Source))
        {
            e.Handled = true;
            ShowAdmissionFlyout(AdmissionStatusButton);
        }
    }

    private static bool IsIntakeEscape(KeyEventArgs e) => e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None;
    private static bool IsAdmissionDetailsKey(KeyEventArgs e) =>
        (e.Key == Key.F6 && e.KeyModifiers == KeyModifiers.None) || (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt);

    private bool IntakeOwnsDetailsKey(object? source) =>
        AdmissionStatusButton.IsEffectivelyVisible && AdmissionStatusButton.Focusable && source is Control control
        && control.GetSelfAndVisualAncestors().Any(parent => ReferenceEquals(parent, UrlInput) || ReferenceEquals(parent, AdmissionStatusButton));

    private bool IsFromAdmissionStatus(object? source) => source is Control control
        && control.GetSelfAndVisualAncestors().Contains(AdmissionStatusButton);

    private bool IsAdmissionDismissSource(object? source)
    {
        if (source is not Control control) return false;
        bool intakeHasStep = _admissionFlyout.IsOpen || _admissionPending || _showAdmissionStatus || !string.IsNullOrEmpty(UrlInput.Text);
        return control.GetSelfAndVisualAncestors().Any(parent => ReferenceEquals(parent, _admissionFlyout.Content)
            || intakeHasStep && (ReferenceEquals(parent, UrlInput) || ReferenceEquals(parent, AdmissionStatusButton)));
    }
}
