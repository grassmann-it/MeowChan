using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private const string FooterDisplaysKey = "settings.footer.displays";
    private ContextMenuHost? _footerNavigationMenu;
    private ContextMenuHost? _footerStatusMenu;
    private bool _footerDisplaySavePending;
    private FooterDisplayPreferences? _appliedFooterDisplays;
    private int _appliedFooterStatusMinWidth = -1;

    internal bool UseMacFooterContextClick { get; set; } = OperatingSystem.IsMacOS();

    private bool FooterCovered => GalleryHost.IsVisible || ReaderHost.IsVisible;
    private bool FooterRatesShown => WorkspaceStatusBar.IsVisible && !FooterCovered
        && (FooterNetworkRate.IsVisible || FooterDiskRate.IsVisible);
    private bool CanChangeFooterDisplays => _restoreCompleted && !WorkspaceCommandBusy
        && !_footerDisplaySavePending && !FooterCovered && WorkspaceNavigation.IsVisible;

    private void InitializeFooterDisplays()
    {
        _footerNavigationMenu = new ContextMenuHost(WorkspaceNavigation, ComposeFooterDisplayMenu,
            // UIX-12: the status strip now sits inside the band; its own menu host owns clicks on it.
            acceptSource: source => IsFooterMenuSource(source, WorkspaceNavigation) && !IsInside(source, WorkspaceStatusBar));
        _footerStatusMenu = new ContextMenuHost(WorkspaceStatusBar, ComposeFooterDisplayMenu,
            fallbackFocus: () => WorkspaceNavigation.Focus(),
            acceptSource: source => IsFooterMenuSource(source, WorkspaceStatusBar));
        WorkspaceNavigation.AddHandler(PointerReleasedEvent, OnFooterPointerReleased, RoutingStrategies.Bubble);
        WorkspaceStatusBar.AddHandler(PointerReleasedEvent, OnFooterPointerReleased, RoutingStrategies.Bubble);
        WorkspaceStatisticsButton.AddHandler(PointerPressedEvent, OnStatisticsPointerPressed, RoutingStrategies.Tunnel);
        GalleryHost.PropertyChanged += OnFooterCoverChanged;
        ReaderHost.PropertyChanged += OnFooterCoverChanged;
    }

    private void DisposeFooterDisplays()
    {
        _footerNavigationMenu?.Dispose();
        _footerStatusMenu?.Dispose();
        WorkspaceNavigation.RemoveHandler(PointerReleasedEvent, OnFooterPointerReleased);
        WorkspaceStatusBar.RemoveHandler(PointerReleasedEvent, OnFooterPointerReleased);
        WorkspaceStatisticsButton.RemoveHandler(PointerPressedEvent, OnStatisticsPointerPressed);
        GalleryHost.PropertyChanged -= OnFooterCoverChanged;
        ReaderHost.PropertyChanged -= OnFooterCoverChanged;
    }

    private bool IsFooterMenuSource(object? source, Control surface)
    {
        if (source is not Visual visual) return false;
        foreach (Visual ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor == surface) return true;
            if (ancestor == WorkspaceStatisticsButton && surface == WorkspaceStatusBar) continue;
            if (ancestor is Button or ComboBox or Control { ContextMenu: not null } or Control { ContextFlyout: not null })
                return false;
        }
        return false;
    }

    private void OnStatisticsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (UseMacFooterContextClick && CanChangeFooterDisplays)
            ContextClick.RequestOnMacControlPress(e, WorkspaceStatisticsButton);
    }

    // The native secondary click uses ContextRequested. Also accept a Ctrl+left
    // click when macOS delivers it as a primary mouse gesture.
    private void OnFooterPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!UseMacFooterContextClick || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.Control
            || e.InitialPressMouseButton != MouseButton.Left || sender is not Control surface
            || !IsFooterMenuSource(e.Source, surface) || !CanChangeFooterDisplays
            || surface == WorkspaceNavigation && IsInside(e.Source, WorkspaceStatusBar)) return;
        e.Handled = true;
        ContextMenuHost? host = surface == WorkspaceNavigation ? _footerNavigationMenu : _footerStatusMenu;
        if (host?.OpenMenu == null) host?.Show(atPointer: true);
    }

    private static bool IsInside(object? source, Control surface) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().Contains(surface);

    private ContextMenuBuilder? ComposeFooterDisplayMenu()
    {
        if (!CanChangeFooterDisplays) return null;
        bool network = _config.ShowFooterNetwork, disk = _config.ShowFooterDisk, status = _config.ShowFooterStatus, iconsOnly = _config.FooterIconsOnly;
        return new ContextMenuBuilder().Named(Texts.T(FooterDisplaysKey))
            .Check("footer.network", IoStatsDisplay.NetworkTitle(), network,
                () => SaveFooterDisplay(config => config.ShowFooterNetwork = !network), icon: "activity")
            .Check("footer.disk", IoStatsDisplay.DiskTitle(), disk,
                () => SaveFooterDisplay(config => config.ShowFooterDisk = !disk), icon: "hard-drive")
            .Check("footer.status", Texts.T("settings.footer.statistics"), status,
                () => SaveFooterDisplay(config => config.ShowFooterStatus = !status), icon: "info")
            .Check("footer.iconsOnly", Texts.T("settings.footer.iconsOnly"), iconsOnly,
                () => SaveFooterDisplay(config => config.FooterIconsOnly = !iconsOnly), icon: "grid");
    }

    private async void SaveFooterDisplay(Action<Config> change)
    {
        if (!CanChangeFooterDisplays) return;
        _footerDisplaySavePending = true;
        try
        {
            await _session.SaveViewPreferencesAsync(change);
            if (_isClosing) return;
            ApplyFooterDisplayPreferences();
        }
        catch (Exception error)
        {
            Log.Error(error, "Could not save the footer displays.");
            if (!_isClosing)
                ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", error.Message),
                    NotificationType.Error, operation: "preferences.appearance");
        }
        finally { _footerDisplaySavePending = false; }
    }

    /// <summary>Applies the footer displays of the current configuration. A change plans the navigation exactly once.</summary>
    internal void ApplyFooterDisplayPreferences()
    {
        FooterDisplayPreferences displays = FooterDisplayPreferences.FromConfig(_config);
        int statusMinWidth = _config.FooterStatusMinWidth;
        if (_appliedFooterDisplays == displays && _appliedFooterStatusMinWidth == statusMinWidth) return;
        _appliedFooterDisplays = displays;
        _appliedFooterStatusMinWidth = statusMinWidth;
        WorkspaceStatisticsButton.IsVisible = displays.Status;
        FooterNetworkRate.IsVisible = displays.Network;
        FooterDiskRate.IsVisible = displays.Disk;
        WorkspaceStatusRow.FillFirst = displays.Status;
        RefreshFooterStatistics();
        // Review of 6.12.2026 (UIX-12): the strip's visibility, the icons-only choice and the reserved width all feed one plan.
        // The strip only updates its visibility here; the next line plans once for the whole change (each plan measures the localized buttons).
        UpdateFooterStatusStrip(replan: false);
        UpdatePageNavigation();
        ApplyIoSnapshot(force: true);
        _settingsEditor?.RefreshConfirmedFooterDisplays();
    }

    /// <summary>
    /// Shows the status strip while the navigation and any status display are visible, and replans the navigation when that
    /// visibility changed (the strip shares the band's width with the navigation).
    /// </summary>
    /// <param name="replan">False when the caller plans the navigation itself right after this call
    /// (<see cref="ApplyFooterDisplayPreferences"/>): the change is then planned once, by the caller.</param>
    private void UpdateFooterStatusStrip(bool replan = true)
    {
        bool showStatus = WorkspaceStatisticsButton.IsVisible || FooterNetworkRate.IsVisible
            || FooterDiskRate.IsVisible || FooterCpuUsage.IsVisible || WorkspaceStoreWarningButton.IsVisible || _updateNotice?.IsVisible == true;
        if (!showStatus) _footerStatusMenu?.Close();
        // The status strip hides on its own when no status display is on; the navigation band keeps its row.
        bool show = WorkspaceNavigation.IsVisible && showStatus;
        bool changed = WorkspaceStatusBar.IsVisible != show;
        WorkspaceStatusBar.IsVisible = show;
        // UIX-12: the status strip lives inside the one footer band, so its visibility changes the width reserved next to the navigation.
        if (changed) UpdateWindowMaterial();
        if (changed && replan && IsInitialized) UpdatePageNavigation();
        UpdateSpeedSamplingState();
    }

    private void OnFooterCoverChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (FooterCovered) CloseFooterDisplayMenus();
        UpdateWindowMaterial();
        UpdateSpeedSamplingState();
    }

    private bool CloseFooterDisplayMenus()
    {
        bool wasOpen = _footerNavigationMenu?.OpenMenu != null || _footerStatusMenu?.OpenMenu != null;
        _footerNavigationMenu?.Close();
        _footerStatusMenu?.Close();
        return wasOpen;
    }

    private void ApplyFooterRates(IoRates rates)
    {
        if (!FooterRatesShown) return;
        if (FooterNetworkRate.IsVisible) FooterNetworkRate.Text = IoStatsDisplay.NetworkLine(rates);
        if (FooterDiskRate.IsVisible) FooterDiskRate.Text = IoStatsDisplay.DiskLine(rates);
    }
}
