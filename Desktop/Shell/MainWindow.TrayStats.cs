using System;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;

namespace MeowChan;

/// <summary>
/// Network and disk statistics in the tray tooltip and menu. The logic is <see cref="TrayStatsPresenter"/>;
/// this file connects it to the window. Nothing here owns a timer.
/// </summary>
public partial class MainWindow
{
    private TrayStatsPresenter? _trayStats;
    private NativeMenuItem? LinuxTrayStatisticsShortcut => OperatingSystem.IsLinux() && _trayStats is { } presenter
        ? presenter.Items[0] : null;

    // Implemented in Shell/MainWindow.StatisticsTray.cs: a click on a statistics line opens the statistics page.
    partial void ShowStatisticsFromTray();

    private bool TrayWindowShown => IsVisible && WindowState != WindowState.Minimized;

    private void AddTrayStatsItems(NativeMenu menu)
    {
        _trayStats = new TrayStatsPresenter(_session.IoStats, menu, new TrayStatsHost(
            TooltipEnabled: () => _config.StatsTrayTooltip,
            MenuEnabled: () => _config.StatsTrayMenu,
            WindowShown: () => TrayWindowShown,
            Closing: () => _isClosing,
            Downloads: TrayDownloadState,
            SetTooltip: tip => { if (_trayIcon != null && _trayIcon.ToolTipText != tip) _trayIcon.ToolTipText = tip; },
            OpenStatistics: () => ShowStatisticsFromTray(),
            Post: action => Dispatcher.UIThread.Post(action),
            ExtraStatus: TrayClipboardTooltipStatus,
            CpuStatus: PerformanceCpuStatus),
            // DBusMenu resets the root layout on property changes and provides no menu lifecycle events.
            // Windows keeps the existing three-line live mode through header bindings, without menu lifecycle events.
            useStatisticsShortcut: OperatingSystem.IsLinux());
        RefreshTrayStatsIcons();
    }

    private void RefreshTrayStatsIcons()
    {
        if (_trayStats == null) return;
        string icon = CommandCatalog.Get("navigation.status").Icon;
        foreach (NativeMenuItem item in _trayStats.Items)
            ApplyTrayCommandItem(item, "navigation.status", icon);
    }

    private void DisposeTrayStats()
    {
        _trayStats?.Dispose();
        _trayStats = null;
    }

    private (bool Paused, int Active) TrayDownloadState() =>
        ResolveTrayDownloadState(_session.Projection.IsPaused, _session.ActiveDownloadCount);

    internal static (bool Paused, int Active) ResolveTrayDownloadState(bool paused, int activeDownloads) =>
        (paused, paused ? 0 : Math.Max(0, activeDownloads));
}
