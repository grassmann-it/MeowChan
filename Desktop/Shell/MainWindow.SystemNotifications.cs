using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Import;

namespace MeowChan;

public partial class MainWindow
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "DisposeSystemNotifications unsubscribes and disposes the coordinator on shutdown and replacement.")]
    private SystemNotificationCoordinator? _systemNotifications;

    /// <summary>Test seam allowing headless/unit tests to simulate background/foreground window states.</summary>
    internal Func<bool>? ForegroundOverrideForTests { get; set; }

    internal SystemNotificationCoordinator? SystemNotificationsForTests => _systemNotifications;

    private void InitializeSystemNotifications()
    {
        DisposeSystemNotifications();
        _systemNotifications = new SystemNotificationCoordinator(
            readSettings: () => SystemNotificationSettings.From(_config),
            isInForeground: IsApplicationInForeground,
            showFallback: ShowSystemNotificationFallback,
            resolveIconPath: ResolveSystemNotificationIconPath,
            runOnUi: action => Dispatcher.UIThread.Post(action));
        _systemNotifications.Activated += OnSystemNotificationActivated;
    }

    internal void ReplaceSystemNotificationBackendForTests(ISystemNotificationBackend? backend, TimeProvider? clock = null)
    {
        DisposeSystemNotifications();
        _systemNotifications = new SystemNotificationCoordinator(
            backend,
            readSettings: () => SystemNotificationSettings.From(_config),
            isInForeground: IsApplicationInForeground,
            showFallback: ShowSystemNotificationFallback,
            clock: clock,
            resolveIconPath: ResolveSystemNotificationIconPath,
            runOnUi: action => Dispatcher.UIThread.Post(action));
        _systemNotifications.Activated += OnSystemNotificationActivated;
    }

    /// <summary>
    /// Uses the profile's mascot when available, otherwise Mila in the dark theme or Simba in the light theme.
    /// </summary>
    private static string? ResolveSystemNotificationIconPath()
    {
        var variant = Application.Current?.ActualThemeVariant;
        return SystemNotificationIcon.Resolve(Desktop.Theming.ThemePreference.IsDark(variant), ThemeLogo.CustomFileFor(variant),
            System.IO.Path.Combine(ProcessEntry.PayloadDirectory(), "Assets"));
    }

    private void DisposeSystemNotifications()
    {
        if (_systemNotifications is not { } coordinator) return;
        coordinator.Activated -= OnSystemNotificationActivated;
        coordinator.Dispose();
        _systemNotifications = null;
    }

    /// <summary>
    /// True when the main window or any other visible MeowChan window (such as an active import/export modal)
    /// currently has foreground focus. False when minimized, hidden in the tray, or unfocused behind another app.
    /// </summary>
    internal bool IsApplicationInForeground()
    {
        if (ForegroundOverrideForTests is { } overrideCheck)
            return overrideCheck();
        if (IsVisible && WindowState != WindowState.Minimized && IsActive)
            return true;
        foreach (Window owned in OwnedWindows)
        {
            if (owned.IsVisible && owned.WindowState != WindowState.Minimized && owned.IsActive)
                return true;
        }
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (Window window in desktop.Windows)
            {
                if (window.IsVisible && window.WindowState != WindowState.Minimized && window.IsActive)
                    return true;
            }
        }
        return false;
    }

    internal SystemNotificationDelivery NotifyBackgroundOperation(SystemNotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => NotifyBackgroundOperation(request));
            return SystemNotificationDelivery.SkippedUnavailable;
        }
        if (!_hasOpened || _isClosing || _allowClose || _systemNotifications is not { } coordinator)
            return SystemNotificationDelivery.SkippedUnavailable;
        return coordinator.Notify(request);
    }

    private bool ShowSystemNotificationFallback(SystemNotificationRequest request)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_hasOpened || _allowClose || _isClosing) return false;
        TrackFeedbackReturnFocus();
        RefreshToastPlacement();
        FeedbackToastContent content = new(request.Title, request.Message, null, toast =>
        {
            if (_allowClose) return;
            if (toast.IsKeyboardFocusWithin) RestoreFeedbackDismissFocus();
            WorkspaceToasts.Close(toast);
        }, actions: null, copyText: CopyNotificationTextAsync, dismissAll: CloseAllNotifications);
        WorkspaceToasts.Show(content, request.FallbackType,
            ToastDuration.For(request.FallbackType, request.Title.Length + request.Message.Length, hasAction: false),
            onClose: () =>
            {
                if (!_isClosing && !ShellHidden && content.IsKeyboardFocusWithin) RestoreFeedbackDismissFocus();
            });
        return true;
    }

    private void OnSystemNotificationActivated(SystemNotificationActivation activation)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSystemNotificationActivated(activation));
            return;
        }
        if (!_hasOpened || _isClosing || _shutdownRunning || _allowClose) return;
        RestoreWindow();
    }

    private void OnThreadDownloadsCompleted(DownloadCompletionTracker tracker, IReadOnlyList<CompletedThreadDownload> completions)
    {
        Dispatcher.UIThread.Post(() => DeliverThreadDownloadsCompleted(tracker, completions), DispatcherPriority.Background);
    }

    private void DeliverThreadDownloadsCompleted(DownloadCompletionTracker tracker, IReadOnlyList<CompletedThreadDownload> completions)
    {
        if (!_restoreCompleted || _isClosing || !_session.IsCurrentDownloadCompletionTracking(tracker)) return;
        foreach (CompletedThreadDownload completed in completions)
        {
            // One event per thread, no thread name: the coordinator bundles them into a single digest.
            SystemNotificationDelivery delivery = NotifyBackgroundOperation(new SystemNotificationRequest(
                SystemNotificationKind.Download,
                Texts.T("systemNotify.download.title"),
                string.Empty,
                Tag: "download:threads",
                Units: completed.CompletedMedia));
            if (delivery is SystemNotificationDelivery.SuppressedForeground or SystemNotificationDelivery.SuppressedDisabled
                or SystemNotificationDelivery.SuppressedQuietHours)
                break;
        }
    }

    private void NotifyBackgroundBooruDownloadsCompleted(string _, int savedOriginals)
    {
        if (savedOriginals <= 0) return;
        NotifyBackgroundOperation(new SystemNotificationRequest(
            SystemNotificationKind.Download,
            Texts.T("systemNotify.download.title"),
            string.Empty,
            Tag: "download:booru",
            Units: savedOriginals));
    }

    private void NotifyBackgroundManualImportCompleted(ManualImportOutcome outcome)
    {
        int imported = outcome.Batch.Count(ManualImportItemState.Committed)
            + outcome.Batch.Count(ManualImportItemState.Duplicate);
        NotifyBackgroundOperation(new SystemNotificationRequest(
            SystemNotificationKind.Import,
            Texts.T("systemNotify.import.title"),
            Texts.T("systemNotify.import.manualBody", outcome.Batch.Name, imported),
            Tag: "import:manual",
            Units: imported));
    }

    private void NotifyBackgroundVideoImportCompleted(ManualImportBatch batch)
    {
        NotifyBackgroundOperation(new SystemNotificationRequest(
            SystemNotificationKind.Import,
            Texts.T("systemNotify.import.title"),
            Texts.T("systemNotify.import.videoBody", batch.Name),
            Tag: "import:video"));
    }
}
