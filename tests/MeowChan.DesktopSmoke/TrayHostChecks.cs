using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Stats;
using Tmds.DBus.Protocol;

namespace MeowChan.DesktopSmoke;

/// <summary>Real Avalonia DBus icon registration on the runner's private watcher.</summary>
internal static class TrayHostChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        // Await registration rather than assuming icon creation means the host has it.
        bool registered = false;
        for (int attempt = 0; attempt < 100 && !registered; attempt++)
        {
            registered = await LinuxTrayHost.IsAvailableAsync();
            if (!registered) await Task.Delay(50);
        }
        if (!registered) throw new InvalidOperationException("The native icon was not registered with the private watcher.");

        await ControlAsync("activate");
        await AssertHiddenAsync(window, "left click on visible window");
        await ControlAsync("activate");
        await AssertRestoredAsync(window, "left click on hidden window");
        window.WindowState = WindowState.Minimized;
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Minimized);
        await ControlAsync("activate");
        await AssertRestoredAsync(window, "left click on taskbar-minimized window");
        await ControlAsync("open-menu-item");
        await Task.Delay(200);
        await AssertRestoredAsync(window, "Open menu item on visible window");
        await ControlAsync("activate");
        await AssertHiddenAsync(window, "left click before Open menu item");
        await ControlAsync("open-menu-item");
        await AssertRestoredAsync(window, "Open menu item on hidden window");

        await ControlAsync("hide-own-item");
        Click(window, "WindowMinimizeButton");
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Minimized);
        await Task.Delay(200);
        if (!window.IsVisible || !window.ShowInTaskbar)
            throw new InvalidOperationException("A host with only another process's icon stranded the window.");
        window.WindowState = WindowState.Normal;
        window.Activate();
        await AssertRestoredAsync(window, "unregistered own icon fallback");
        await ControlAsync("restore-own-item");
        await CheckIndependentPreferencesAsync(window);
        Click(window, "WindowMinimizeButton");
        await AssertHiddenAsync(window, "first minimize");
        await CheckTrayMenuAsync(window);

        Click(window, "WindowCloseButton");
        await AssertHiddenAsync(window, "first close");
        await ControlAsync("lose-host");
        await AssertRestoredAsync(window, "lost host");
        Click(window, "WindowMinimizeButton");
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Minimized);
        await Task.Delay(200);
        if (!window.IsVisible || !window.ShowInTaskbar)
            throw new InvalidOperationException("A watcher without a host stranded the window.");
        window.WindowState = WindowState.Normal;
        window.Activate();
        await AssertRestoredAsync(window, "taskbar fallback");

        await ControlAsync("drop-watcher");
        await ControlAsync("restart-watcher");
        registered = false;
        for (int attempt = 0; attempt < 100 && !registered; attempt++)
        {
            registered = await LinuxTrayHost.IsAvailableAsync();
            if (!registered) await Task.Delay(50);
        }
        if (!registered) throw new InvalidOperationException("Avalonia did not register again after watcher restart.");
        Click(window, "WindowMinimizeButton");
        await AssertHiddenAsync(window, "minimize after watcher restart");
        await ControlAsync("drop-watcher");
        await AssertRestoredAsync(window, "lost watcher");
        Console.WriteLine("SMOKE tray host: native DBus registration; actual Activate toggled visible/hidden/minimized windows independent of minimize preference; Open menu item only restored; first minimize/close removed taskbar access; host loss, watcher restart and watcher loss remained reachable.");
    }

    private static async Task CheckTrayMenuAsync(MainWindow window)
    {
        TrayIcon icon = TrayIcon.GetIcons(Application.Current!)!.Single();
        IoStatsHub hub = window.SessionHost.IoStats;
        if (hub.SamplingMode != IoStatsVisibility.HiddenWindow)
            throw new InvalidOperationException("The hidden window is not keeping its graph history: " + hub.SamplingMode + ".");

        Config original = window.SessionHost.Config.Clone();
        Config candidate = original.Clone();
        candidate.ShortcutBindings = candidate.ShortcutBindings.Set("session.pause", [ShortcutGesture.Parse("Primary+Shift+F10")]);
        await window.SessionHost.ApplySettingsAsync(candidate);
        await Program.WaitUntilAsync(() => CommandBindings.Gesture("session.pause")?.Key == Avalonia.Input.Key.F10);
        string PauseLabel(string action) => $"{Texts.T(action)} · {Texts.T("key.ctrl")}+{Texts.T("key.shift")}+F10";
        string pause = PauseLabel("action.pause");
        string resume = PauseLabel("action.resume");
        string statisticsEntry = Texts.T("stats.settings.title");
        await Program.WaitUntilAsync(() => icon.Menu!.Items.OfType<NativeMenuItem>().Any(item => item.Header == pause));
        await AssertMenuGroupsAsync(pause, statisticsEntry);
        if (icon.ToolTipText is not { Length: <= TrayStatsModel.MaxTooltipLength } runningTooltip
            || !runningTooltip.StartsWith("MeowChan · ", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected running tray tooltip: " + icon.ToolTipText);
        await ClickMenuEntryAsync(pause);
        string PausedTooltip()
        {
            string? cpu = window.SessionHost.PerformanceMonitor.CurrentCpu is { } sample
                ? PerformanceCpu.Compact(sample.OneCorePercent, Environment.ProcessorCount, sample.SingleCore) : null;
            return TrayStatsModel.Tooltip(default(TrayStatsInput) with { Paused = true }, cpu);
        }
        await Program.WaitUntilAsync(() => window.SessionHost.Projection.IsPaused && !window.SessionHost.Projection.IsPauseTransitioning
            && icon.ToolTipText == PausedTooltip() && icon.ToolTipText.Contains(Texts.T("tray.tooltipPaused"), StringComparison.Ordinal)
            && window.FindControl<Button>("AddUrlButton")!.IsEnabled,
            () => $"Paused={window.SessionHost.Projection.IsPaused}, tooltip '{icon.ToolTipText}', expected '{PausedTooltip()}'.");
        await AssertMenuGroupsAsync(resume, statisticsEntry);
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage(language == "de" ? "en" : "de");
            await AssertMenuGroupsAsync(PauseLabel("action.resume"), Texts.T("stats.settings.title"));
        }
        finally { Texts.SetLanguage(language); }

        if (window.StatisticsSegmentShown)
            throw new InvalidOperationException("Statistics was already selected before clicking its tray entry.");
        await ClickMenuEntryAsync(statisticsEntry);
        await AssertRestoredAsync(window, "Statistics menu item on hidden window");
        await Program.WaitUntilAsync(() => window.StatisticsSegmentShown);

        candidate.StatsTrayMenu = false;
        candidate.StatsTrayTooltip = false;
        await window.SessionHost.ApplySettingsAsync(candidate);
        await Program.WaitUntilAsync(() => !icon.Menu!.Items.OfType<NativeMenuItem>()
            .Any(item => item.IsVisible && item.Header == statisticsEntry));
        await AssertMenuGroupsAsync(resume, statisticsEntry: null);
        await ClickMenuEntryAsync(resume);
        await Program.WaitUntilAsync(() => !window.SessionHost.Projection.IsPaused && !window.SessionHost.Projection.IsPauseTransitioning
            && icon.ToolTipText == "MeowChan" && window.FindControl<Button>("AddUrlButton")!.IsEnabled);
        await AssertMenuGroupsAsync(pause, statisticsEntry: null);

        if (!window.ShowStatus(StatusSegment.Diagnostics) || !window.DiagnosticsSegmentShown)
            throw new InvalidOperationException("Could not switch to Diagnostics before testing the tray's Status entry.");
        await ClickMenuEntryAsync(CommandLabel("navigation.status"));
        await Program.WaitUntilAsync(() => window.StatisticsSegmentShown);
        await window.SessionHost.ApplySettingsAsync(original);
        Console.WriteLine("SMOKE tray menu: native separators, Statistics entry visibility and navigation, pause/resume, rebound shortcut and idle tooltip passed.");
    }

    private static async Task AssertMenuGroupsAsync(string pause, string? statisticsEntry)
    {
        List<string> expected = [CommandLabel("app.show")];
        if (statisticsEntry != null) expected.Add(statisticsEntry);
        expected.AddRange([CommandLabel("location.open-folder"), CommandLabel("watch.import-clipboard"), pause, ""]);
        if (statisticsEntry is null) expected.Add(CommandLabel("navigation.status"));
        expected.AddRange([CommandLabel("navigation.settings"), "", CommandLabel("app.quit")]);

        using DBusConnection connection = new(DBusAddress.Session!);
        await connection.ConnectAsync();
        string[] entries = await connection.CallMethodAsync(CreateRequest(connection, "MenuEntries"), static (message, _) =>
        {
            var reader = message.GetBodyReader();
            return reader.ReadArrayOfString();
        }).WaitAsync(TimeSpan.FromSeconds(5));
        if (!entries.SequenceEqual(expected))
            throw new InvalidOperationException($"Unexpected native tray menu. Expected [{string.Join(" | ", expected)}], got [{string.Join(" | ", entries)}].");
    }

    private static string CommandLabel(string id) => CommandCatalog.Label(id) + (MainWindow.TrayShortcut(id) is { Length: > 0 } shortcut ? "  " + shortcut : "");

    private static Task ClickMenuEntryAsync(string label) => ControlAsync("click-menu-item:" + label);

    private static async Task CheckIndependentPreferencesAsync(MainWindow window)
    {
        SettingsEditor editor = window.SettingsEditor;
        editor.CloseToTray = false;
        editor.MinimizeToTray = false;
        editor.FindControl<Button>("CancelSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!editor.CloseToTray || !editor.MinimizeToTray)
            throw new InvalidOperationException("Cancel did not restore the two confirmed tray preferences.");
        editor.CloseToTray = false;
        editor.MinimizeToTray = true;
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => editor.IsAvailable && !editor.IsBusy && !Config.LoadConfig().CloseToTray);
        if (!Config.LoadConfig().MinimizeToTray)
            throw new InvalidOperationException("Saving CloseToTray changed MinimizeToTray.");
        editor.CloseToTray = true;
        editor.MinimizeToTray = false;
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => editor.IsAvailable && !editor.IsBusy && Config.LoadConfig().CloseToTray);
        if (Config.LoadConfig().MinimizeToTray)
            throw new InvalidOperationException("Saving MinimizeToTray changed CloseToTray.");
        await ControlAsync("activate");
        await AssertHiddenAsync(window, "explicit left click with MinimizeToTray disabled");
        await ControlAsync("activate");
        await AssertRestoredAsync(window, "left-click restore with MinimizeToTray disabled");
        Click(window, "WindowMinimizeButton");
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Minimized);
        await Task.Delay(100);
        if (!window.IsVisible || !window.ShowInTaskbar)
            throw new InvalidOperationException("Disabled MinimizeToTray still hid a window with an active tray.");
        window.WindowState = WindowState.Normal;
        window.Activate();
        await AssertRestoredAsync(window, "ordinary minimize");
        editor.MinimizeToTray = true;
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => editor.IsAvailable && !editor.IsBusy && Config.LoadConfig().MinimizeToTray);
    }

    private static void Click(MainWindow window, string control) =>
        window.FindControl<Button>(control)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task AssertHiddenAsync(MainWindow window, string step)
    {
        await Program.WaitUntilAsync(() => !window.IsVisible);
        if (window.ShowInTaskbar) throw new InvalidOperationException(step + " left a taskbar entry.");
    }

    private static async Task AssertRestoredAsync(MainWindow window, string step)
    {
        await Program.WaitUntilAsync(() => window.IsVisible && window.WindowState == WindowState.Normal);
        if (!window.ShowInTaskbar) throw new InvalidOperationException(step + " did not restore taskbar access.");
    }

    private static async Task ControlAsync(string command)
    {
        using DBusConnection connection = new(DBusAddress.Session!);
        await connection.ConnectAsync();
        await connection.CallMethodAsync(CreateRequest(connection, "Control", command)).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static MessageBuffer CreateRequest(DBusConnection connection, string method, string? command = null)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.meowchan.TraySmoke", path: "/StatusNotifierWatcher",
            @interface: "org.meowchan.TraySmoke", member: method, signature: command == null ? null : "s");
        if (command != null) writer.WriteString(command);
        return writer.CreateMessage();
    }
}
