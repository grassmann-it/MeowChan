using System;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Theming;
using Serilog;

namespace MeowChan;

/// <summary>
/// The title bar widget's context menu is shared by the graph, rates and status buttons.
/// </summary>
public partial class MainWindow
{
    private ContextMenuHost? _headerIoMenu;
    private bool _headerElementSavePending;

    /// <summary>The menu host of the header display; read by the smokes.</summary>
    internal ContextMenuHost? HeaderIoMenuHost => _headerIoMenu;

    private ContextMenuHost? _headerThemeMenu;

    /// <summary>The menu host of the header theme button ("Follow system"); read by the smokes.</summary>
    internal ContextMenuHost? HeaderThemeMenuHost => _headerThemeMenu;

    // The app menu template binds IsSubMenuOpen two-way to the popup's IsOpen.
    private bool HeaderPopupOpen => WorkspaceMenuItem.IsSubMenuOpen || _readingHistoryFlyout?.IsOpen == true
        || _headerIoMenu?.OpenMenu != null || _headerThemeMenu?.OpenMenu != null;

    private void InitializeHeaderIoMenu()
    {
        _headerIoMenu = new ContextMenuHost(TitleBarMonitor, ComposeHeaderIoMenu, fallbackFocus: FocusHeaderMonitor);
        TitleBarMonitor.AddHandler(InputElement.PointerPressedEvent,
            (_, e) => ContextClick.RequestOnMacControlPress(e, TitleBarMonitor), RoutingStrategies.Tunnel);
        _headerThemeMenu = new ContextMenuHost(ThemeToggleButton, ComposeHeaderThemeMenu);
        ObserveHeaderContextMenu(TitleBarMonitor);
        ObserveHeaderContextMenu(ThemeToggleButton);
        if (_readingHistoryFlyout is { } history)
        {
            history.Flyout.Opened += OnTitleBarPopupOpened;
            history.Flyout.Closed += (_, _) => QueueTitleBarDismissalUpdate();
        }
    }

    private void FocusHeaderMonitor()
    {
        foreach (Button button in new[] { TransferSpeed, TitleBarActiveDownloads, TitleBarProblems, TitleBarStorageProgress, PauseButton })
            if (button.IsEffectivelyVisible && button.Focus()) return;
    }

    private void ObserveHeaderContextMenu(Control anchor) => anchor.PropertyChanged += (_, change) =>
    {
        if (change.Property == Control.ContextMenuProperty && change.NewValue is ContextMenu menu)
        {
            menu.Opened += OnTitleBarPopupOpened;
            menu.Closed += (_, _) => QueueTitleBarDismissalUpdate();
        }
    };

    private void OnTitleBarPopupOpened(object? sender, EventArgs e) => _titleBarDismissTimer.Stop();

    // Let the popup's own close handler return focus before testing the title bar's focus and hover.
    private void QueueTitleBarDismissalUpdate() => Dispatcher.UIThread.Post(UpdateTitleBarDismissal, DispatcherPriority.ContextIdle);

    private ContextMenuBuilder? ComposeHeaderThemeMenu()
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy) return null;
        string preference = _config.ActiveUserTheme?.FollowsSystem == true ? ThemePreference.System : _config.Theme;
        return HeaderThemeMenu.Compose(preference, ThemePreference.IsDark(ActualThemeVariant), ChooseThemePreference);
    }

    /// <summary>Stores and applies a theme preference from the header menu (same save path as the theme button).</summary>
    private async void ChooseThemePreference(string preference)
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy || preference == _config.Theme) return;
        Config candidate = _config.Clone();
        candidate.Theme = preference;
        await SaveAppearanceAsync(candidate);
    }

    private ContextMenuBuilder? ComposeHeaderIoMenu() =>
        _isClosing || !_restoreCompleted || _headerElementSavePending || WorkspaceCommandBusy ? null
            : HeaderIoMenu.Compose(_config, ChooseHeaderGraph, SaveHeaderElement, () => ShowStatistics(), ShowStatisticsSettings);

    private async void SaveHeaderElement(Action<Config> change)
    {
        if (_isClosing || _headerElementSavePending || WorkspaceCommandBusy) return;
        _headerElementSavePending = true;
        try
        {
            await _session.SaveViewPreferencesAsync(change);
            if (_isClosing) return;
            Control? focused = TitleBarMonitor.IsKeyboardFocusWithin ? FocusManager?.GetFocusedElement() as Control : null;
            ApplyFooterDisplayPreferences();
            if (focused is { IsEffectivelyVisible: false }) FocusHeaderMonitor();
        }
        catch (Exception error)
        {
            Log.Error(error, "Could not save title bar visibility.");
            if (!_isClosing)
                ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                    NotificationType.Error, operation: "preferences.appearance");
        }
        finally { _headerElementSavePending = false; }
    }

    /// <summary>Applies the arrangement at once and saves it; a save that fails restores the previous value and says so.</summary>
    private async void ChooseHeaderGraph(string value)
    {
        string normalized = IoStatsDisplay.NormalizeHeaderGraph(value);
        string previous = _config.StatsHeaderGraph;
        if (_isClosing || _headerElementSavePending || WorkspaceCommandBusy || normalized == previous) return;
        _headerElementSavePending = true;
        try
        {
            _config.StatsHeaderGraph = normalized;
            ApplyHeaderGraphMode();
            try
            {
                await _session.SaveViewPreferencesAsync(config => config.StatsHeaderGraph = normalized);
            }
            catch (Exception error)
            {
                Log.Error(error, "Could not save the header graph arrangement.");
                _config.StatsHeaderGraph = previous;
                if (_isClosing) return;
                ApplyHeaderGraphMode();
                ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                    NotificationType.Error, operation: "preferences.appearance");
                return;
            }

            if (_isClosing) return;
            try { _settingsEditor?.RefreshConfirmedStatsHeaderGraph(); }
            catch (Exception error) { Log.Warning(error, "Could not refresh the saved header graph arrangement in settings."); }
        }
        finally { _headerElementSavePending = false; }
    }

    /// <summary>The settings page, scrolled to the "Header graph" row of the statistics block.</summary>
    private void ShowStatisticsSettings() =>
        OpenSettingsWithAction(editor =>
        {
            editor.RevealStatsHeaderGraph();
            return true;
        });
}
