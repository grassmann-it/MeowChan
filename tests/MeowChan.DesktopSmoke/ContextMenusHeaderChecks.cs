using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// The context menu of the header's network and disk display on the real window: it opens from the Menu key and from a context
/// request, offers the seven arrangements (the stored one checked) and the statistics and settings entries, a choice changes the
/// header at once and survives in the profile file, the settings row shows the same value, "Settings: Statistics…" lands on that
/// row, Escape closes the menu and the focus returns to the display. No request leaves the process.
/// </summary>
internal static class ContextMenusHeaderChecks
{
    private static readonly string[] Values = ["Auto", "Network", "Disk", "NetworkAndDisk", "SideBySide", "Text", "Off"];

    internal static async Task RunAsync(MainWindow window)
    {
        await FooterNavigationChecks.PersistLanguageAsync(window, "en");
        await PresentationChecks.SwitchModeAsync(window, "Advanced");
        Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window) ?? throw new InvalidOperationException("The header menu smoke has no screen.");
        double frame = Math.Max(0, (window.FrameSize?.Width ?? window.ClientSize.Width) - window.ClientSize.Width);
        double width = Math.Min(1400, Math.Floor(screen.WorkingArea.Width / window.RenderScaling - frame));
        window.Width = width;
        window.Height = Math.Max(window.MinHeight, 820);
        await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - width) <= 1 && window.FindControl<Control>("TransferSpeedGraph")!.IsVisible,
            () => $"width {window.Bounds.Width}, wanted {width}");
        Require(width >= IoStatsDisplay.HeaderGraphsMinimumWidth, "The smoke screen is too narrow for the header display: " + width);
        Button speed = window.FindControl<Button>("TransferSpeed")!;
        ContextMenuHost host = window.HeaderIoMenuHost ?? throw new InvalidOperationException("The header display has no context menu host.");
        Require(window.SessionHost.Config.StatsHeaderGraph == "Auto", "The smoke profile does not start with the Auto arrangement.");

        // The Menu key opens the menu with the arrangements, visibility switches, statistics and settings.
        speed.Focus();
        await Program.WaitUntilAsync(() => speed.IsFocused);
        speed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps, Source = speed });
        await WaitOpenAsync(host);
        RequireMenu(host, "Auto");
        Program.CaptureWindow(window, "smoke-context-menu-header-auto.png");

        // A choice applies at once, is written to the profile and the menu closes; the focus returns to the display.
        Choose(host, "Disk");
        await Program.WaitUntilAsync(() => Config.LoadConfig().StatsHeaderGraph == "Disk" && window.SessionHost.Config.StatsHeaderGraph == "Disk",
            () => $"file {Config.LoadConfig().StatsHeaderGraph}, session {window.SessionHost.Config.StatsHeaderGraph}");
        await Program.WaitUntilAsync(() => !window.FindControl<Control>("TransferSpeedText")!.IsVisible && window.FindControl<Control>("TransferDiskText")!.IsVisible,
            () => "the header did not switch to the disk display");
        await Program.WaitUntilAsync(() => host.OpenMenu == null && speed.IsFocused, () => $"menu open {host.OpenMenu != null}, focus on the display {speed.IsFocused}");

        // A context request (the right-click without a pointer position) shows the new state, and Escape closes it.
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        RequireMenu(host, "Disk");
        Program.CaptureWindow(window, "smoke-context-menu-header-disk.png");
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => host.OpenMenu == null, () => "Escape did not close the header menu");

        // Settings: the row shows the same value, and the entry opens the page at that row.
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        Invoke(host, "navigation.settings");
        await Program.WaitUntilAsync(() => window.SettingsPageVisible, () => "the settings page did not open");
        SettingsEditor settings = window.SettingsEditor;
        ComboBox input = settings.FindControl<ComboBox>("StatsHeaderGraphInput")!;
        await Program.WaitUntilAsync(() => input.IsEffectivelyVisible && input.Bounds.Width > 0 && input.IsFocused,
            () => $"the header graph row is not shown and focused: visible {input.IsEffectivelyVisible}, width {input.Bounds.Width}, focus {input.IsFocused}");
        Require(settings.SelectedStatsHeaderGraph?.Value == "Disk", "The settings row does not show the arrangement chosen in the menu: " + settings.SelectedStatsHeaderGraph?.Value);
        Program.CaptureWindow(window, "smoke-context-menu-header-settings.png");

        // Back to Auto through the menu, then the statistics page.
        speed.Focus();
        speed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps, Source = speed });
        await WaitOpenAsync(host);
        Choose(host, "Auto");
        await Program.WaitUntilAsync(() => Config.LoadConfig().StatsHeaderGraph == "Auto" && settings.SelectedStatsHeaderGraph?.Value == "Auto",
            () => $"file {Config.LoadConfig().StatsHeaderGraph}, settings row {settings.SelectedStatsHeaderGraph?.Value}");
        await Program.WaitUntilAsync(() => host.OpenMenu == null, () => "the menu stayed open");
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        Invoke(host, "navigation.status");
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Status, () => "page " + window.SelectedPage);

        await CheckOffAsync(window);
        Console.WriteLine("SMOKE context menus header: menu key and context request open it, seven arrangements (the last one, Off, hides the display while recording continues. Settings › Appearance brings it back) with the stored one checked, a choice applies at once and persists, settings and statistics entries work, Escape closes, focus returns.");
    }

    /// <summary>"Off" hides the display and its sampling claim; the Settings › Appearance switch shows the display again.</summary>
    private static async Task CheckOffAsync(MainWindow window)
    {
        Button speed = window.FindControl<Button>("TransferSpeed")!;
        ContextMenuHost host = window.HeaderIoMenuHost!;
        // From the settings page (no statistics page open), so only the header could claim samples.
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        Invoke(host, "navigation.settings");
        await Program.WaitUntilAsync(() => window.SettingsPageVisible, () => "the settings page did not open");
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        Choose(host, "Off");
        await Program.WaitUntilAsync(() => Config.LoadConfig().StatsHeaderGraph == "Off" && !speed.IsVisible && window.IoStatsClaim == IoStatsVisibility.None,
            () => $"file {Config.LoadConfig().StatsHeaderGraph}, display visible {speed.IsVisible}, claim {window.IoStatsClaim}");
        window.ShowStatistics();
        await Program.WaitUntilAsync(() => window.IoStatsClaim == IoStatsVisibility.Window, () => "the open statistics page does not claim samples: " + window.IoStatsClaim);
        Program.CaptureWindow(window, "smoke-context-menu-header-off.png");

        await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Settings);
        SettingsEditor settings = window.SettingsEditor;
        const string monitorId = "StatsHeaderMonitorInput";
        Require(settings.RevealSetting(SettingsFieldId.FromInputName(monitorId)!), "Settings could not reveal the header monitor field.");
        Control? monitor = null;
        await Program.WaitUntilAsync(() =>
        {
            monitor = settings.GetVisualDescendants().OfType<Control>().SingleOrDefault(control =>
                control.IsEffectivelyVisible && control.Bounds.Width > 0
                && ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == monitorId);
            return monitor is { IsEffectivelyEnabled: true };
        }, () => "the header monitor switch is not visible and enabled in Settings");
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(monitor!)!;
        IToggleProvider toggle = peer.GetProvider<IToggleProvider>()
            ?? throw new InvalidOperationException("The header monitor field exposes no accessible toggle state.");
        Require(peer.GetName() == Texts.T("stats.headerMonitor.show"), "The header monitor switch has the wrong accessible name.");
        Require(toggle.ToggleState == ToggleState.Off && !settings.StatsHeaderMonitorShown,
            "The Settings header switch is not cleared while the display is off.");

        await GalleryPointerFocusChecks.ClickAsync(window, monitor!);
        await Program.WaitUntilAsync(() => Config.LoadConfig().StatsHeaderGraph == "Auto"
            && window.SessionHost.Config.StatsHeaderGraph == "Auto" && speed.IsEffectivelyVisible
            && toggle.ToggleState == ToggleState.On && settings.StatsHeaderMonitorShown,
            () => $"file {Config.LoadConfig().StatsHeaderGraph}, display visible {speed.IsEffectivelyVisible}, switch {toggle.ToggleState}");
        await RequestContextAsync(speed);
        await WaitOpenAsync(host);
        RequireMenu(host, "Auto");
        host.Close();
        Console.WriteLine("SMOKE header monitor: visible Settings switch exposes its localized name, restores the header and persistence, and rechecks Auto in the menu.");
    }

    // A positionless ContextRequested right after a Menu-key opening is the pair Avalonia sends with the key and is consumed
    // (ContextMenuHost.PairedRequestWindow, 400 ms). This is the separate, deliberate request, so it waits that window out.
    private static async Task RequestContextAsync(Control origin)
    {
        await Task.Delay(450);
        origin.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
    }

    private static async Task WaitOpenAsync(ContextMenuHost host) =>
        await Program.WaitUntilAsync(() => host.OpenMenu is { IsOpen: true }, () => "the header menu did not open");

    private static MenuItem[] Items(ContextMenuHost host) => host.OpenMenu!.Items.OfType<MenuItem>().ToArray();

    private static void RequireMenu(ContextMenuHost host, string selected)
    {
        MenuItem[] items = Items(host);
        Require(host.OpenMenu!.Items.Count == 16 && host.OpenMenu.Items[7] is Separator && host.OpenMenu.Items[13] is Separator,
            "The header menu does not have the arrangement, visibility and navigation sections.");
        Require(Values.Select(HeaderIoMenu.EntryId).SequenceEqual(items.Take(7).Select(item => (string)item.Tag!)), "The header menu does not offer the seven arrangements in the settings order.");
        Require(items.Take(7).All(item => item.ToggleType == MenuItemToggleType.Radio), "A header menu choice is not a radio entry.");
        MenuItem[] isChecked = items.Take(7).Where(item => item.IsChecked).ToArray();
        Require(isChecked.Length == 1 && (string)isChecked[0].Tag! == HeaderIoMenu.EntryId(selected), $"The header menu does not check {selected}.");
        Require(new[] { "graph", "network", "disk", "downloads", "problems" }.Select(key => "header.io.show." + key)
            .SequenceEqual(items.Skip(7).Take(5).Select(item => item.Tag as string)), "The header menu lacks the five visibility entries.");
        Require(items.Skip(7).Take(5).All(item => item.ToggleType == MenuItemToggleType.CheckBox), "A visibility entry is not a checkbox.");
        Require(items[12].Tag as string == "navigation.status" && items[13].Tag as string == "navigation.settings", "The header menu lacks the statistics and settings entries.");
    }

    private static void Choose(ContextMenuHost host, string value) => Invoke(host, HeaderIoMenu.EntryId(value));

    private static void Invoke(ContextMenuHost host, string tag)
    {
        MenuItem item = Items(host).Single(candidate => candidate.Tag as string == tag);
        System.Windows.Input.ICommand command = item.Command!;
        Require(item.IsEnabled && command.CanExecute(null), "The header menu entry " + tag + " is disabled.");
        command.Execute(null);
        host.Close();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
