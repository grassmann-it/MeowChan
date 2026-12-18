using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.WorkViews;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    internal const string DefaultExampleSourceId = "4chan";

    private readonly Flyout _admissionFlyout = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private readonly SelectableTextBlock _admissionRepair = new() { Name = "AdmissionRepairText", TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _admissionSources = new() { Name = "AdmissionSourcesHelp", TextWrapping = TextWrapping.Wrap };
    private TextBox? _admissionReport;
    private readonly Button _copyAdmissionReport = new() { Name = "AdmissionCopyReport", Classes = { "subtle", "stretch-action" } };
    private readonly TextBlock _admissionHelp = new() { TextWrapping = TextWrapping.Wrap };
    private IDisposable? _admissionStatusTimeout;
    private Control? _admissionAnchor;

    internal Flyout AdmissionFlyoutForTests => _admissionFlyout;
    private int _admissionAdded, _admissionDuplicate, _admissionRejected;
    private bool _admissionPending, _admissionFailure, _showAdmissionStatus;
    private string? _admissionStatusIconKey;

    private void InitializeAdmissionFlyout()
    {
        InitializeAdmissionProblemTools();
        InitializeArchiveBridgeHint();
        BindShellPopovers();
        _admissionLinkStrip = new StackPanel { Name = "AdmissionShowInListLinks", Spacing = 4 };
        var rows = new StackPanel { Spacing = 8, Children =
        {
            _admissionRepair.MetaText(), _admissionProblemTools!, _admissionLinkStrip,
            _admissionSources.MetaText(), _archiveBridgeHint!, _admissionHelp.MetaText()
        }};
        // One scroll area only: the report TextBox grows with its text (its own scroller is off) and this viewer scrolls everything.
        var scroll = new ScrollViewer
        {
            Name = "AdmissionResultsScroll", MaxHeight = 260, Content = rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        WorkViewElement.SetId(scroll, "downloads.results.panel");
        scroll.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!IsIntakeEscape(e)) return;
            e.Handled = true;
            _admissionFlyout.Hide();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        TextBlock heading = new() { Name = "AdmissionResultsTitle" };
        Button cross = new() { Name = "AdmissionResultsClose" };
        cross.Click += (_, _) => _admissionFlyout.Hide();
        _admissionFlyout.Content = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { OverlayFrame.Header(heading, cross, Texts.T("action.close")), scroll }
        };
        _admissionFlyout.FlyoutPresenterClasses.Add("admission-results");
        PopupToggle.Prepare(AdmissionStatusButton);
        _admissionFlyout.Opened += (_, _) => PopupToggle.Present(AdmissionStatusButton, ReferenceEquals(_admissionFlyout.Target, AdmissionStatusButton));
        _admissionFlyout.Closed += (_, _) => PopupToggle.Present(AdmissionStatusButton, false);
        _admissionFlyout.Opening += (_, _) =>
        {
            heading.Text = Texts.T("admission.results");
            OverlayFrame.MakeClose(cross, Texts.T("action.close"));
            SizeAdmissionFlyout(scroll);
            if (_admissionReport == null)
            {
                _admissionReport = new TextBox
                {
                    Name = "AdmissionReport", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap
                };
                ScrollViewer.SetVerticalScrollBarVisibility(_admissionReport, ScrollBarVisibility.Disabled);
                AutomationProperties.SetAutomationId(_admissionReport, "admission.results");
                rows.Children.Insert(rows.Children.IndexOf(_admissionSources), _admissionReport);
            }
            AutomationProperties.SetName(_admissionReport, Texts.T("admission.results"));
            RefreshAdmissionReport();
        };
        _admissionFlyout.Closed += (_, _) =>
        {
            if (_admissionReport is { } report) report.Text = null;
            if (_isClosing) return;
            if (_admissionAnchor is { IsEffectivelyVisible: true } anchor) anchor.Focus();
            else UrlInput.Focus();
            ScheduleAdmissionStatusTimeout();
        };
        _copyAdmissionReport.Click += async (_, _) => await CopyUrlsAsync([_admissionReport?.Text ?? string.Empty]);
    }

    /// <summary>
    /// Binds a shell button to the popup it owns (<see cref="PopupToggle.BindFlyout"/>: open state and item status) and keeps it in the Tab
    /// order, which <see cref="PopupToggle.Prepare"/> would otherwise take out; its automation id stays as declared.
    /// </summary>
    private static void BindShellPopup(Button button, FlyoutBase? flyout)
    {
        if (flyout == null) return;
        string? id = AutomationProperties.GetAutomationId(button);
        PopupToggle.BindFlyout(button, flyout, string.IsNullOrEmpty(id) ? null : id);
        button.Focusable = true;
    }

    /// <summary>The shell's popup buttons that open a flyout from XAML: the inspector's preview settings and More, and Tools.</summary>
    private void BindShellPopovers()
    {
        // The (dormant) in-window help is a scrim modal: Tab cycle, Escape and the focus return like every overlay.
        OverlayFrame.Attach(ShellHelpOverlay, () => DismissShellHelp());
        BindShellPopup(InspectorMoreActions, InspectorMoreActions.Flyout);
        BindShellPopup(ToolsNavigationButton, ToolsNavigationButton.Flyout);
        if (InspectorMediaSettings.Flyout is not Flyout settings) return;
        BindShellPopup(InspectorMediaSettings, settings);
        // The popover's header (title and ×) is filled when it opens, so it follows the language.
        settings.Opening += (_, _) =>
        {
            InspectorMediaSettingsTitle.Text = Texts.T("detail.previewSettings");
            OverlayFrame.MakeClose(InspectorMediaSettingsClose, Texts.T("action.close"));
        };
        InspectorMediaSettingsClose.Click += (_, _) => settings.Hide();
    }

    private void SizeAdmissionFlyout(Control content) =>
        content.Width = Math.Min(464, Math.Max(0, Bounds.Width - 40));

    private void LocalizeAdmissionFlyout()
    {
        if (_admissionReport is { } report) AutomationProperties.SetName(report, Texts.T("admission.results"));
        _copyAdmissionReport.Content = Texts.T("admission.details.copy");
        AutomationProperties.SetName(_copyAdmissionReport, (string)_copyAdmissionReport.Content);
        CommandBindings.EnsureIconBeforeText(_copyAdmissionReport, "copy", wrapLabel: true);
        _admissionHelp.Text = string.Join(Environment.NewLine, Texts.T("help.admissionResults.li1"), Texts.T("help.admissionResults.li2"));
        if (_admissionFlyout.IsOpen) RefreshAdmissionReport();
    }

    private void OnAdmissionStatusClick(object? sender, RoutedEventArgs e)
    {
        if (_admissionRejected == 0 && _admissionAdded == 0 && _admissionDuplicate == 1
            && _admissionResults.FirstOrDefault()?.WatchId is long watchId)
            ShowAdmissionDuplicate(watchId);
        else ShowAdmissionFlyout(AdmissionStatusButton);
    }

    private void ShowAdmissionFlyout(Control anchor)
    {
        if (_isClosing || _admissionPending || _admissionResults.Count == 0 || _admissionFlyout.IsOpen
            || !anchor.IsEffectivelyVisible) return;
        _admissionAnchor = anchor;
        StopAdmissionStatusTimeout();
        _admissionFlyout.ShowAt(anchor);
    }

    private bool DismissIntakeStep()
    {
        if (_admissionFlyout.IsOpen) _admissionFlyout.Hide();
        else if (_admissionPending) return true;
        else if (_downloadsDisabledSource is not null && !_downloadsDisabledSourceActivating) HideDownloadsDisabledSourceBar(focusUrlInput: true);
        else if (_showAdmissionStatus) HideAdmissionStatus();
        else if (!string.IsNullOrEmpty(UrlInput.Text)) UrlInput.Clear();
        else return false;
        return true;
    }

    private void HideAdmissionStatus()
    {
        if (!_showAdmissionStatus) return;
        StopAdmissionStatusTimeout();
        if (AdmissionStatusButton.IsKeyboardFocusWithin) UrlInput.Focus();
        _showAdmissionStatus = false;
        RefreshAdmissionStatus();
    }

    private void RefreshAdmissionResults()
    {
        _admissionPending = false;
        _admissionAdded = _admissionResults.Count(item => item.Status == AdmissionStatus.Added);
        _admissionDuplicate = _admissionResults.Count(item => item.Status == AdmissionStatus.AlreadyPresent);
        _admissionRejected = _admissionResults.Count(IsRejectedAdmission);
        _showAdmissionStatus = _admissionResults.Count > 0 || _admissionFailure;
        OfferArchiveBridgeHint(_admissionAdded);
        RefreshAdmissionStatus(announce: true);
        ScheduleAdmissionStatusTimeout();
    }

    private void RefreshAdmissionStatus(bool announce = false)
    {
        bool show = _showAdmissionStatus;
        bool details = show && !_admissionPending && _admissionResults.Count > 0;
        bool warning = details && _admissionRejected > 0;
        bool oneDuplicate = details && _admissionAdded == 0 && _admissionDuplicate == 1 && !warning
            && _admissionResults[0].WatchId.HasValue;
        int opened = details ? _admissionResults.Count(item => item.Opened) : 0;
        int count = warning ? _admissionRejected : _admissionAdded > 0 ? _admissionAdded : Math.Max(_admissionDuplicate, opened);
        bool failed = _admissionFailure && !warning;
        string full = _admissionPending ? Texts.T("admission.status.busy") : details
            ? CountPhrases.AdmissionSummary(_admissionAdded, _admissionDuplicate, _admissionRejected)
            : Texts.T("admission.status.failed");
        if (opened > 0)
        {
            string openedText = Texts.T("urlLaunch.openedCount", opened);
            full = _admissionAdded + _admissionDuplicate + _admissionRejected == 0 ? openedText : full + " · " + openedText;
        }
        if (failed && details) full = Texts.T("admission.status.failed") + " · " + full;
        string accessible = details ? PlatformKeyNames.AdmissionDetailsOpen(full) : full;
        string display = details && _intakeCompact && !failed ? count.ToString(CultureInfo.CurrentCulture) : full;
        if (oneDuplicate && !_intakeCompact) display += " · " + Texts.T("admission.showInList");
        string icon = _admissionPending ? WorkspaceIcons.SeverityInfo : warning ? WorkspaceIcons.SeverityWarning
            : failed ? WorkspaceIcons.SeverityError : _admissionAdded > 0 ? WorkspaceIcons.Check : WorkspaceIcons.SeverityInfo;

        AdmissionStatusButton.IsVisible = show;
        AdmissionStatusButton.Focusable = details;
        AdmissionStatusButton.IsHitTestVisible = show;
        AdmissionStatusText.Text = show ? display : null;
        AdmissionStatusText.Classes.Set("workspace-status-warning", warning);
        AdmissionStatusText.Classes.Set("workspace-status-success", details && !warning && !failed && _admissionAdded > 0);
        AdmissionStatusText.Classes.Set("workspace-status-error", show && failed);
        AdmissionStatusChevron.IsVisible = details && !oneDuplicate;
        if (show && _admissionStatusIconKey != icon)
        {
            AdmissionStatusIcon.Content = WorkspaceIcons.Create(icon);
            _admissionStatusIconKey = icon;
        }
        UrlInput.Classes.Set("workspace-invalid", warning);
        ToolTip.SetTip(AdmissionStatusButton, show ? accessible : null);
        AutomationProperties.SetName(AdmissionStatusButton, show ? accessible : null);
        AutomationProperties.SetLiveSetting(AdmissionStatusButton, warning ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        if (!show) AdmissionLiveStatus.Text = null;
        else if (announce)
        {
            AutomationProperties.SetLiveSetting(AdmissionLiveStatus, warning ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            AdmissionLiveStatus.Text = accessible;
        }
        RefreshIntakeMenu();
    }

    private void StopAdmissionStatusTimeout()
    {
        _admissionStatusTimeout?.Dispose();
        _admissionStatusTimeout = null;
    }

    private void ScheduleAdmissionStatusTimeout()
    {
        if (!_showAdmissionStatus || _admissionPending || _admissionAdded == 0 || _admissionRejected > 0
            || _admissionFailure || AdmissionStatusButton.IsKeyboardFocusWithin || _admissionFlyout.IsOpen) return;
        StopAdmissionStatusTimeout();
        _admissionStatusTimeout = DispatcherTimer.RunOnce(HideAdmissionStatus, ToastDuration.For(
            NotificationType.Success, AdmissionStatusText.Text?.Length ?? 0, _archiveBridgeHintVisible,
            _config.GetFeedbackLimitOptions().Clamped()) ?? ToastDuration.Minimum);
    }

    private void RefreshAdmissionReport()
    {
        if (_admissionReport is not { } report) return;
        RefreshAdmissionProblemTools(_admissionRejected, _admissionResults.Count);
        RefreshAdmissionDuplicateLinks(_admissionProblemsOnly);
        _admissionSources.Text = FormatAdmissionRepair();
        _admissionSources.IsVisible = _admissionRejected > 0;
        _admissionRepair.IsVisible = _admissionRejected > 0;
        // One selectable report keeps large batches from creating a control per URL.
        report.Text = string.Join(Environment.NewLine, _admissionResults
            .Where(item => !_admissionProblemsOnly || IsRejectedAdmission(item)).Select(item =>
            {
                string key = item.Opened ? "urlLaunch.opened" : item.Skipped ? "activation.skippedLabel" : item.Status switch
                {
                    AdmissionStatus.Added => "admission.added",
                    AdmissionStatus.AlreadyPresent => "admission.alreadyPresent",
                    AdmissionStatus.Invalid => "admission.invalid",
                    AdmissionStatus.Unsupported => "admission.unsupported",
                    AdmissionStatus.ArchiveOncePending => "admission.archiveOncePending",
                    _ => "admission.failed"
                };
                return Texts.T(key) + " · " + DesktopLog.RedactText(item.Url)
                    + (item.Error == null ? string.Empty : " · " + DesktopLog.RedactText(item.Error));
            }));
    }

    private string? FormatAdmissionRepair()
    {
        AdmissionFeedback? first = _admissionResults.FirstOrDefault(IsRejectedAdmission);
        if (first == null) return null;
        if (first.Status == AdmissionStatus.ArchiveOncePending) return Texts.T("admission.archiveOncePending");
        string cause = first.Error ?? Texts.T(first.Status == AdmissionStatus.Invalid ? "admission.repairInvalid" : "admission.repairUnsupported");
        ProviderDescriptor[] providers = _session.GetProviderDescriptors().ToArray();
        string sources = providers.Length == 0 ? Texts.T("admission.repairNoSources") : Texts.T("admission.repairSources",
            string.Join(" · ", providers.Select(provider => provider.DisplayName + " (" + provider.BaseUri.AbsoluteUri + ")")));
        Uri.TryCreate(first.Url, UriKind.Absolute, out Uri? rejected);
        string? example = UrlList.Select(row => row.Url).Concat(BoardsList.Select(row => row.Url))
            .FirstOrDefault(url => Uri.TryCreate(url, UriKind.Absolute, out Uri? known) &&
                (rejected == null || string.Equals(known.Host, rejected.Host, StringComparison.OrdinalIgnoreCase)));
        bool sessionExample = example != null;
        if (example == null)
        {
            // These examples were validated by the source parsers on the single capture worker. A mistyped
            // host never borrows another source's example: without a host match only the default source
            // (4chan) is shown, never whichever plugin source happens to come first.
            static bool OnHost(string url, Func<string, bool> host) => Uri.TryCreate(url, UriKind.Absolute, out Uri? known) && host(known.Host);
            ProviderDescriptor? fallback = providers.FirstOrDefault(provider => provider.SourceId == DefaultExampleSourceId);
            example = _session.Projection.AdmissionExamples.FirstOrDefault(url => rejected != null
                    && OnHost(url, host => string.Equals(host, rejected.Host, StringComparison.OrdinalIgnoreCase)))
                ?? (fallback == null ? null : _session.Projection.AdmissionExamples.FirstOrDefault(url => OnHost(url,
                    host => fallback.SupportedHosts.Prepend(fallback.BaseUri.Host).Contains(host, StringComparer.OrdinalIgnoreCase))));
        }
        // A Booru address redacts the rest of its line. Keep the separately sanitized repair guidance.
        string repair = DesktopLog.RedactText(first.Url) + " · " + DesktopLog.RedactText(cause)
            + (example == null ? string.Empty : Environment.NewLine
                + DesktopLog.RedactText(Texts.T(sessionExample ? "admission.repairExample" : "admission.repairFormat", example)));
        _admissionRepair.Text = repair;
        AutomationProperties.SetName(_admissionRepair, repair);
        return sources;
    }
}
