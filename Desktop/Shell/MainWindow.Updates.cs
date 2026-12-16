using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private Button? _updateNotice;
    private MenuItem? _checkUpdatesMenu;
    private readonly UpdateNotifier _updateNotifier = new();
    private bool _whatsNewUpgradeHandled;

    private void RegisterWhatsNewCommand() => _shortcutRouter?.RegisterOwned(
        new MeowChan.Desktop.Commands.CommandRegistration("about.whats-new", this, () => true,
            () => !_isClosing && IsVisible && !HasVisibleShellDialog(),
            () => MeowChan.Desktop.OpenActions.Start(ShowWhatsNewAsync, "about.whats-new")));

    private void InitializeUpdates()
    {
        _updateNotice = new Button
        {
            Name = "UpdateNoticeButton", IsVisible = false, Classes = { "subtle", "header-icon" },
            Content = MeowChan.Desktop.Commands.CommandBindings.NamedIcon("download", (int)WorkspaceMetrics.IconCompact)
        };
        _updateNotice.Click += OnUpdateNoticeClick;
        WorkspaceHeaderTools.Children.Insert(1, _updateNotice);
        if (this.FindControl<MenuItem>("WorkspaceMenuItem") is { } menu)
        {
            _checkUpdatesMenu = new MenuItem { Name = "CheckUpdatesMenuItem" };
            _checkUpdatesMenu.Click += OnCheckUpdatesMenuClick;
            int index = menu.Items.IndexOf(this.FindControl<MenuItem>("AboutMenuItem"));
            menu.Items.Insert(Math.Max(0, index), _checkUpdatesMenu);
        }
        _session.Updates.Changed += OnUpdatesChanged;
        Texts.Changed += OnUpdateTextsChanged;
        RefreshUpdates();
    }

    private void OnUpdatesChanged() => Dispatcher.UIThread.Post(() => { if (!_isClosing) RefreshUpdates(); });
    private void OnUpdateTextsChanged(object? sender, EventArgs e) => OnUpdatesChanged();

    private void RefreshUpdates()
    {
        UpdateView view = _session.Updates.View;
        RefreshTray();
        // The title bar notice and tray entry stay while an update is available; the toast is the one interruption.
        if (_updateNotifier.Evaluate(view, _config.AutomaticUpdateChecks,
                ToastPolicy.Allows(_config, "update.available", FeedbackCategory.Information, hasAction: true)) is { } announced)
            ShowUpdateAvailableToast(announced);
        if (_updateNotice != null)
        {
            bool show = view.Update != null && !view.EnvironmentDisabled;
            bool visibilityChanged = _updateNotice.IsVisible != show;
            _updateNotice.IsVisible = show;
            string label = view.Update == null ? string.Empty : Texts.T("updates.available", view.Update.Version);
            AutomationProperties.SetName(_updateNotice, label);
            ToolTip.SetTip(_updateNotice, label);
            if (visibilityChanged) ApplyHeaderMonitorVisibility();
        }
        if (_checkUpdatesMenu != null)
        {
            // The entry carries its command (S3 P2-3): a key bound to "Check for updates" presses it (TryRunUnroutedShellCommand finds menu entries by
            // their command). Label, icon, gesture and tip come from the command; the tip names why checks are off when packaging disabled them.
            MeowChan.Desktop.Commands.CommandBindings.Apply(_checkUpdatesMenu, "updates.check",
                () => _session.Updates.View.EnvironmentDisabled ? Texts.T("updates.disabled") : null, () => Texts.T("updates.check"));
            // The entry stays reachable when packaging disabled checks: About explains the reason.
            _checkUpdatesMenu.IsEnabled = !view.IsChecking;
        }
    }

    // Release notes open in the browser through the same launcher as every other link; nothing is downloaded or installed.
    private void ShowUpdateAvailableToast(UpdateInfo update)
    {
        bool trackedByUpdateService = _session.Updates.View.Update is { } current && current.Version.Equals(update.Version);
        Func<(string Title, string Message)> getText = () => (Texts.T("updates.toastTitle", update.Version), Texts.T("updates.toastMessage"));
        var (title, message) = getText();
        ShowNotificationCore(title, message,
            NotificationType.Information, context: null, operation: "update.available",
            actions:
            [
                new FeedbackToastAction(() => Texts.T("updates.toastNotes"), () => { OpenTarget(update.ReleaseUri.AbsoluteUri); return Task.CompletedTask; }),
                new FeedbackToastAction(() => Texts.T("updates.toastLater"), () => Task.CompletedTask),
                new FeedbackToastAction(() => Texts.T("updates.skip"), () => SkipAnnouncedUpdateAsync(update))
            ],
            isStillValid: () => IsUpdateToastStillValid(update, trackedByUpdateService),
            getText: getText);
    }

    private bool IsUpdateToastStillValid(UpdateInfo update, bool trackedByUpdateService)
    {
        if (_isClosing || !ToastPolicy.Allows(_config, "update.available", FeedbackCategory.Information, hasAction: true))
            return false;
        UpdateView view = _session.Updates.View;
        if (view.EnvironmentDisabled) return false;
        if (trackedByUpdateService)
            return view.Update is { } current && current.Version.Equals(update.Version);
        return view.Update == null || view.Update.Version.Equals(update.Version);
    }

    private async Task SkipAnnouncedUpdateAsync(UpdateInfo update)
    {
        try { await _session.Updates.SkipAsync(update.Version); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warning(error, "Could not skip update.");
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("updates.error.skip"), NotificationType.Warning, operation: "update.skip");
        }
    }

    private async void OnTrayUpdateClick(object? sender, EventArgs e)
    {
        if (!CanRunTrayWindowAction) return;
        RestoreWindow();
        await ShowUpdatesAsync(false);
    }

    private async void OnUpdateNoticeClick(object? sender, RoutedEventArgs e) => await ShowUpdatesAsync(false);
    private async void OnCheckUpdatesMenuClick(object? sender, RoutedEventArgs e) => await ShowUpdatesAsync(true);

    internal static bool ShouldOfferWhatsNewAfterUpgrade(string? seenVersion, string currentVersion, bool hasBundledNotes) =>
        hasBundledNotes && !string.IsNullOrWhiteSpace(currentVersion)
        && !string.Equals(seenVersion, currentVersion, StringComparison.Ordinal);

    private async Task OfferWhatsNewAfterUpgradeIfNeededAsync()
    {
        if (_whatsNewUpgradeHandled || _isClosing || !_restoreCompleted || !_config.AllowsOrdinaryWrites) return;
        string currentVersion = Config.CurrentInstalledVersion();
        if (!ShouldOfferWhatsNewAfterUpgrade(_config.WhatsNewSeenVersion, currentVersion, hasBundledNotes: true)) return;
        bool hasBundledNotes = false;
        try { hasBundledNotes = await Task.Run(() => AboutReleaseNotes.ReadBundled(currentVersion) != null); }
        catch (IOException error) { Log.Warning(error, "Could not read the bundled changelog."); }
        if (_whatsNewUpgradeHandled || _isClosing || !_config.AllowsOrdinaryWrites) return;
        if (!ShouldOfferWhatsNewAfterUpgrade(_config.WhatsNewSeenVersion, currentVersion, hasBundledNotes)) return;
        _whatsNewUpgradeHandled = true;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(c => c.WhatsNewSeenVersion = currentVersion), "whatsNew.seen");
        Func<(string Title, string Message)> getText = () => (Texts.T("about.whatsNew.toastTitle", currentVersion), Texts.T("about.whatsNew.toastMessage"));
        var (title, message) = getText();
        ShowNotificationCore(title, message,
            NotificationType.Information, context: null, operation: "about.whatsNew",
            actions: [new FeedbackToastAction(() => Texts.T("about.whatsNew.open"), ShowWhatsNewAsync)],
            isStillValid: () => !_isClosing && ToastPolicy.Allows(_config, "about.whatsNew", FeedbackCategory.Information, hasAction: true),
            getText: getText);
    }

    internal async Task ShowWhatsNewAsync()
    {
        if (_isClosing || !IsVisible || HasVisibleShellDialog()) return;
        AboutWindow about = new(_session.Updates);
        about.SelectWhatsNewTab();
        await about.ShowDialog(this);
    }

    private async Task ShowUpdatesAsync(bool check)
    {
        if (_isClosing || !IsVisible || HasVisibleShellDialog()) return;
        AboutWindow about = new(_session.Updates);
        WindowsShellBorderColor.Apply(about, _config);
        about.ApplyWindowMaterial(SettingsPageHost.IsVisible && _settingsEditor != null
            ? _settingsEditor.WindowMaterialDraft : WindowMaterialPreferences.FromConfig(_config));
        Task dialog = about.ShowDialog(this);
        if (check) await about.CheckUpdatesAsync();
        await dialog;
    }

    private void DisposeUpdates()
    {
        _session.Updates.Changed -= OnUpdatesChanged;
        Texts.Changed -= OnUpdateTextsChanged;
        if (_updateNotice != null) _updateNotice.Click -= OnUpdateNoticeClick;
        if (_checkUpdatesMenu != null) _checkUpdatesMenu.Click -= OnCheckUpdatesMenuClick;
    }
}
