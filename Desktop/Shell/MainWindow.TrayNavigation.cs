using Avalonia.Controls;

namespace MeowChan;

/// <summary>
/// The tray menu's two page entries, below pause and the update reminder and above Exit: the Status page (it opens on its statistics
/// segment) and the settings. Like the other tray entries they restore the window first, also from the
/// tray or a minimized state.
/// </summary>
public partial class MainWindow
{
    private NativeMenuItem? _trayStatusItem, _traySettingsItem;

    private void AddTrayNavigationItems(NativeMenu menu)
    {
        _trayStatusItem = CreateTrayCommandItem("navigation.status");
        _trayStatusItem.Click += (_, _) => ShowStatisticsFromTray();
        if (LinuxTrayStatisticsShortcut is { } shortcut)
        {
            NativeMenuItem fallback = _trayStatusItem;
            fallback.IsVisible = !shortcut.IsVisible;
            shortcut.PropertyChanged += (_, args) =>
            {
                if (args.Property == NativeMenuItem.IsVisibleProperty) fallback.IsVisible = !shortcut.IsVisible;
            };
        }
        menu.Items.Add(_trayStatusItem);
        _traySettingsItem = CreateTrayCommandItem("navigation.settings");
        _traySettingsItem.Click += (_, _) =>
        {
            if (!CanRunTrayWindowAction) return;
            RestoreWindow();
            if (NavigateWorkspace(WorkspacePage.Settings)) RecordStartupInputAccepted(WorkspacePage.Settings);
        };
        menu.Items.Add(_traySettingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        RefreshTrayNavigationAvailability();
    }

    private void RefreshTrayNavigationAvailability()
    {
        bool canStatus = CanSelectPage(WorkspacePage.Status);
        bool canSettings = CanSelectPage(WorkspacePage.Settings);
        if (_trayStatusItem != null && _trayStatusItem.IsEnabled != canStatus)
            _trayStatusItem.IsEnabled = canStatus;
        if (LinuxTrayStatisticsShortcut is { } shortcut && shortcut.IsEnabled != canStatus)
            shortcut.IsEnabled = canStatus;
        if (_traySettingsItem != null && _traySettingsItem.IsEnabled != canSettings)
            _traySettingsItem.IsEnabled = canSettings;
    }

    private void RefreshTrayNavigationIcons()
    {
        if (_trayStatusItem != null) ApplyTrayCommandItem(_trayStatusItem, "navigation.status");
        if (_traySettingsItem != null) ApplyTrayCommandItem(_traySettingsItem, "navigation.settings");
    }

    private void DisposeTrayNavigation()
    {
        _trayStatusItem = null;
        _traySettingsItem = null;
    }
}
