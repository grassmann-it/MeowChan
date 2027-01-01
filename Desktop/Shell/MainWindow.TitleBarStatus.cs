using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private ((int Done, int Total) Progress, string Language)? _statusProgressKey;
    private string _statusProgressText = string.Empty;
    private StartupVerificationIndicator? _startupVerificationIndicator;
    private bool? _startupCatalogReadableOverride;

    internal StartupVerificationIndicator? StartupVerificationControl => _startupVerificationIndicator;

    /// <summary>Seam for startup capability notifications (catalog readable, plugins ready) to advance header and Settings/Status indicators.</summary>
    internal void SetStartupVerificationCapabilities(bool catalogReadable, bool pluginsReady)
    {
        _startupCatalogReadableOverride = catalogReadable;
        _startupPluginsReadyOverride = pluginsReady;
        if (!_isClosing)
        {
            SyncEarlySettingsReadiness();
            RefreshStartupVerificationIndicator();
        }
    }

    private void EnsureStartupVerificationIndicator()
    {
        if (_startupVerificationIndicator != null) return;
        _startupVerificationIndicator = new StartupVerificationIndicator();
        _startupVerificationIndicator.Click += OnStartupVerificationIndicatorClick;
        int warningIndex = WorkspaceHeaderTools.Children.IndexOf(WorkspaceStoreWarningButton);
        if (warningIndex >= 0) WorkspaceHeaderTools.Children.Insert(warningIndex, _startupVerificationIndicator);
        else WorkspaceHeaderTools.Children.Add(_startupVerificationIndicator);
    }

    private void RefreshStartupVerificationIndicator()
    {
        DesktopSessionView view = _session.Projection.View;
        bool catalogReadable = _startupCatalogReadableOverride ?? _session.CatalogReadable;
        bool pluginsReady = ArePluginsReadyForSettings;
        string? startupError = _session.StartupError ?? view.StartupError;

        ApplyStartupVerificationSnapshot(StartupVerificationIndicator.Resolve(
            view.State, catalogReadable, pluginsReady, _isClosing, startupError));

        bool isRecoveryFailed = view.State == DesktopSessionState.RecoveryFailed;
        _diagnosticsPage?.UpdateStartupPhase(view.State, catalogReadable, pluginsReady);
        if (_statusPage != null)
        {
            _statusPage.ApplySessionStartupError(!string.IsNullOrWhiteSpace(startupError));
            if (isRecoveryFailed)
                _statusPage.ApplySegmentAvailability(false, false, recoveryFailed: true);
        }
    }

    internal void ApplyStartupVerificationSnapshot(StartupVerificationSnapshot snapshot)
    {
        EnsureStartupVerificationIndicator();
        StartupVerificationIndicator indicator = _startupVerificationIndicator!;
        StartupVerificationSnapshot previous = indicator.Current;
        indicator.Apply(snapshot);
        if (previous.IsVisible != snapshot.IsVisible
            || (snapshot.IsVisible && (previous.Label != snapshot.Label || previous.IsError != snapshot.IsError)))
        {
            indicator.InvalidateMeasure();
            WorkspaceHeaderTools.InvalidateMeasure();
            ApplyHeaderMonitorVisibility();
        }
    }

    private void OnStartupVerificationIndicatorClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        StatusSegment? target = _session.Projection.View.State == DesktopSessionState.RecoveryFailed
            ? StatusSegment.Diagnostics
            : (StatusSegment?)null;
        ShowStatus(target);
    }

    private string FormatStatusProgress((int Done, int Total) progress)
    {
        var key = (progress, Texts.Language);
        if (_statusProgressKey == key) return _statusProgressText;
        _statusProgressKey = key;
        return _statusProgressText = Texts.T("footer.statistics.progress", progress.Done, progress.Total);
    }

    private void RefreshStatusDisplays()
    {
        SyncEarlySettingsReadiness();
        RefreshStartupVerificationIndicator();

        if (!_config.ShowTitleBarStatus)
        {
            SetTitleBarStorageProgress(string.Empty);
            ApplyHeaderMonitorVisibility();
            return;
        }

        DesktopSessionProjection projection = _session.Projection;
        bool ready = projection.View.State == DesktopSessionState.Ready;
        string? stateKey = _isClosing ? "shell.stopping" : projection.IsPauseTransitioning ? "shell.pausing" : _importing ? "shell.importing" : projection.View.State switch
        {
            DesktopSessionState.Ready => projection.IsPaused ? "shell.paused" : null,
            DesktopSessionState.RecoveryFailed => "shell.recoveryFailed",
            DesktopSessionState.Stopping or DesktopSessionState.Stopped => "shell.stopping",
            _ => "shell.starting"
        };
        (int Done, int Total)? progress = StorageProgress;
        bool checking = ready && (stateKey == null || stateKey == "shell.paused") && (progress != null || _storageCheck != null);
        string progressText = checking && progress is { Done: > 0, Total: > 0 } storageProgress
            ? FormatStatusProgress(storageProgress) : string.Empty;
        SetTitleBarStorageProgress(progressText);
        QueueTitleBarActivity(projection, stateKey, _session.StartupError);
        ApplyHeaderMonitorVisibility();
    }

    private readonly record struct TitleBarActivity(long? Active, long Queued, long? Problems, string? State, string? StartupError,
        int ConfiguredSlots, int EffectiveSlots, string Language);

    internal TimeProvider TitleBarStatusClock { get; init; } = TimeProvider.System;
    private CoalescedUiUpdate? _titleBarStatusUpdate;
    private TitleBarActivity _pendingTitleBarActivity;
    private TitleBarActivity _shownTitleBarActivity;

    private void QueueTitleBarActivity(DesktopSessionProjection projection, string? stateKey, string? startupError)
    {
        bool ready = projection.View.State == DesktopSessionState.Ready;
        DesktopWatchActivity activity = projection.StatusActivity;
        long? problems = ready ? activity.Problems : null;
        if (!string.IsNullOrWhiteSpace(startupError)) problems = problems.GetValueOrDefault() + 1;
        var concurrency = projection.MediaConcurrency;
        bool limited = ready && concurrency.DeferredSlots > 0;
        string? state = stateKey switch
        {
            null => null,
            "shell.starting" => DownloadResultsPendingText,
            _ => Texts.T(stateKey)
        };
        _pendingTitleBarActivity = new(ready ? activity.Active : null, ready ? activity.Queued : 0, problems,
            state, startupError, limited ? concurrency.Configured : 0, limited ? concurrency.Effective : 0, Texts.Language);
        if (_pendingTitleBarActivity == _shownTitleBarActivity) return;
        if (_isClosing || state != _shownTitleBarActivity.State || startupError != _shownTitleBarActivity.StartupError
            || Texts.Language != _shownTitleBarActivity.Language)
            ApplyTitleBarActivity();
        else
            (_titleBarStatusUpdate ??= new CoalescedUiUpdate(ApplyTitleBarActivity, TimeSpan.FromSeconds(1), TitleBarStatusClock)).Request();
    }

    private void ApplyTitleBarActivity()
    {
        var activity = _pendingTitleBarActivity;
        if (!_config.ShowTitleBarStatus || activity == _shownTitleBarActivity) return;
        _shownTitleBarActivity = activity;

        string activeTip = activity.Active is { } active
            ? Texts.Count("footer.statistics.active.count", active) : string.Empty;
        if (activity.Queued > 0)
            activeTip += Environment.NewLine + Texts.Count("footer.statistics.queued.count", activity.Queued);
        if (activity.ConfiguredSlots > 0)
            activeTip += Environment.NewLine + Texts.T("downloads.protectionDetails", activity.ConfiguredSlots, activity.EffectiveSlots);
        if (activity.State is { } state)
            activeTip = activeTip.Length > 0 ? state + Environment.NewLine + activeTip : state;
        string problemTip = activity.Problems is { } problems
            ? Texts.Count("footer.statistics.problems.count", problems) : activity.State ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(activity.StartupError) && activity.StartupError != problemTip)
            problemTip += Environment.NewLine + activity.StartupError;

        TitleBarDownloadCount.SetCount(activity.Active);
        TitleBarProblemCount.SetCount(activity.Problems);
        TitleBarDownloadBadge.Classes.Set("titlebar-badge-idle", !(activity.Active > 0));
        TitleBarProblemBadge.Classes.Set("titlebar-badge-idle", !(activity.Problems > 0));
        TitleBarProblems.Classes.Set("has-problems", activity.Problems > 0);
        SetTitleBarBadgeTip(TitleBarActiveDownloads, activeTip);
        SetTitleBarBadgeTip(TitleBarProblems, problemTip);
    }

    private void SetTitleBarStorageProgress(string progress)
    {
        Button button = TitleBarStorageProgress;
        button.IsVisible = _config.ShowTitleBarStatus && progress.Length > 0;
        if (!button.IsVisible) return;
        if (button.Content is not IconLabel content)
        {
            var label = new TextBlock { Classes = { "tnum" } }.CaptionText();
            Control glyph = CommandBindings.FollowLabel(CommandBindings.NamedIcon("hard-drive", (int)WorkspaceMetrics.IconCompact), label);
            content = new IconLabel(glyph, label)
            {
                LabelGap = WorkspaceMetrics.IconTextGapCompact, IsHitTestVisible = false
            };
            AutomationProperties.SetAccessibilityView(content, AccessibilityView.Raw);
            button.Content = content;
        }
        if (content.Text != progress) content.Text = progress;
        SetTitleBarBadgeTip(button, Texts.T("footer.statistics.storage") + " " + progress);
    }

    private static void SetTitleBarBadgeTip(Button button, string tip)
    {
        if (Equals(ToolTip.GetTip(button), tip)) return;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
    }

    private void OnTitleBarProblemsClick(object? sender, RoutedEventArgs e) => ShowStatus(StatusSegment.Diagnostics);
}
