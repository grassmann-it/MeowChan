using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// The macOS menu bar, generated from MacMenuModel (command catalog + main-page order). Entries never own a key equivalent
// (NativeMenuItem.Gesture stays null, as for the tray): the window's routing owns every gesture because only it knows
// the page, the focus and the open dialogs. Some entries delegate to that routing, others execute by identity.
// Guarded by OperatingSystem.IsMacOS().
public partial class MainWindow
{
    private NativeMenu? _macMenu;
    private NativeMenu? _macProfileMenu;
    // Titles of the top menus and submenus that follow the language: one handler on the static Texts.Changed for the
    // whole menu bar, removed when the window goes away (the menu tree must not outlive its window through Texts).
    private readonly List<(NativeMenuItem Item, string Key)> _macMenuTitles = new();
    private readonly List<(NativeMenuItem Item, string CommandId)> _macMenuIcons = new();
    private EventHandler? _macMenuTextsChanged;
    private IPlatformSettings? _macMenuPlatformSettings;
    private bool _macQuitPending;
    private IReadOnlyList<Window>? _macHiddenOwnedWindows;

    private bool IsMacMainWindow => PlatformManners.CurrentDesktop == PlatformDesktop.MacOS
        && (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
            || desktop.MainWindow == this);

    private void HideMacMainWindow()
    {
        if (!IsVisible || !IsEnabled) return;
        // Avalonia hides and disowns modeless children with their owner. Keep them for reopen or quit.
        _macHiddenOwnedWindows = OwnedWindows;
        Hide();
    }

    private void RestoreMacOwnedWindows()
    {
        if (_macHiddenOwnedWindows is not { } children) return;
        _macHiddenOwnedWindows = null;
        foreach (Window child in children)
            if (child.PlatformImpl != null && !child.IsVisible) child.Show(this);
    }

    internal void RequestMacQuit() => OpenActions.Start(QuitMacApplicationAsync, "session.shutdown");

    private async Task QuitMacApplicationAsync()
    {
        if (_macQuitPending || _shutdownRunning || PlatformImpl == null) return;
        if (_allowClose) { Close(); return; }
        _macQuitPending = true;
        try
        {
            if (_macHiddenOwnedWindows != null && (_postBookmarkEditor != null || _postBookmarksDialog != null))
                RestoreWindow();
            await CloseApplicationAsync();
        }
        finally { _macQuitPending = false; }
    }

    private void InstallMacMenu()
    {
        if (!OperatingSystem.IsMacOS() || _macMenu != null) return;
        try
        {
            _macMenu = BuildMacMenu();
            NativeMenu.SetMenu(this, _macMenu);
            _macMenuTextsChanged = (_, _) => RefreshMacMenuTitles();
            Texts.Changed += _macMenuTextsChanged;
            _macMenuPlatformSettings = Avalonia.Application.Current?.PlatformSettings;
            if (_macMenuPlatformSettings != null)
                _macMenuPlatformSettings.ColorValuesChanged += OnMacMenuColorValuesChanged;
        }
        catch (Exception error)
        {
            DisposeMacMenu();
            // A broken menu bar must never keep the application from starting; the window shortcuts still work.
            Serilog.Log.Warning(error, "Could not create the macOS menu bar.");
            _macMenu = null;
        }
    }

    private void RefreshMacMenuTitles()
    {
        foreach ((NativeMenuItem item, string key) in _macMenuTitles) item.Header = Texts.T(key);
    }

    private void OnMacMenuColorValuesChanged(object? sender, PlatformColorValues values) =>
        Dispatcher.UIThread.Post(RefreshMacMenuIcons);

    private void RefreshMacMenuIcons()
    {
        if (_isClosing || _macMenu == null) return;
        foreach ((NativeMenuItem item, string commandId) in _macMenuIcons)
            CommandBindings.RefreshNativeIcon(item, commandId);
    }

    /// <summary>Stops following the language and drops the menu bar; called when the window is closed.</summary>
    private void DisposeMacMenu()
    {
        if (_macMenuTextsChanged is { } handler) Texts.Changed -= handler;
        _macMenuTextsChanged = null;
        if (_macMenuPlatformSettings != null)
            _macMenuPlatformSettings.ColorValuesChanged -= OnMacMenuColorValuesChanged;
        _macMenuPlatformSettings = null;
        _macMenuTitles.Clear();
        _macMenuIcons.Clear();
        _macProfileMenu = null;
    }

    private NativeMenu BuildMacMenu()
    {
        NativeMenu bar = new();
        foreach (MacTopMenu top in MacMenuModel.Build())
        {
            NativeMenuItem title = new(top.TitleKey is { } key ? Texts.T(key) : "MeowChan") { Menu = BuildMacMenuItems(top.Items) };
            if (top.TitleKey is { } titleKey) _macMenuTitles.Add((title, titleKey));
            bar.Items.Add(title);
        }
        return bar;
    }

    private NativeMenu BuildMacMenuItems(IReadOnlyList<MacMenuNode> nodes)
    {
        NativeMenu menu = new();
        foreach (MacMenuNode node in nodes)
        {
            if (node.Kind == MacMenuKind.Separator) { menu.Items.Add(new NativeMenuItemSeparator()); continue; }
            if (node.Kind == MacMenuKind.Submenu)
            {
                string submenuKey = node.TitleKey!;
                NativeMenuItem submenu = new(Texts.T(submenuKey)) { Menu = BuildMacMenuItems(node.Items!) };
                if (node.IconCommandId is { } iconCommand)
                {
                    CommandBindings.ApplyNativeIcon(submenu, iconCommand);
                    _macMenuIcons.Add((submenu, iconCommand));
                }
                if (submenuKey == "profile.menu") _macProfileMenu = submenu.Menu;
                _macMenuTitles.Add((submenu, submenuKey));
                menu.Items.Add(submenu);
                continue;
            }
            MacMenuNode captured = node;
            NativeMenuItem item = CommandBindings.CreateNativeMenuItem(node.CommandId!, () => RunMacMenuNode(captured),
                () => CanRunMacMenuNode(captured), () => MacMenuModel.Title(captured),
                () => MacMenuModel.Shortcut(ShortcutService.Current, captured));
            _macMenuIcons.Add((item, node.CommandId!));
            menu.Items.Add(item);
        }
        return menu;
    }

    private Window ActiveMacWindow =>
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .FirstOrDefault(window => window.IsActive) ?? this;

    internal bool CanRunMacMenuNode(MacMenuNode node) => node.CommandId switch
    {
        "window.close" => ActiveMacWindow.IsEnabled,
        "window.minimize" => ActiveMacWindow is { IsEnabled: true, CanMinimize: true } window
            && !HasVisibleShellDialog() && window.ShowInTaskbar,
        _ => CanRunMainMacMenuNode(node)
    };

    private bool CanRunMainMacMenuNode(MacMenuNode node)
    {
        if (!_workspaceInitialized || _isClosing || !IsEnabled || HasVisibleShellDialog()) return false;
        // The same chord opens a local file externally in the gallery.
        if (node.CommandId == "location.open-source") return _gallery == null || _gallerySuspended;
        if (node.CommandId == "window.fullscreen")
            return CanChangeFullscreen && _archivePage?.IsReaderDialogOpen != true
                && !HasBlockingPageDecision() && !ShortcutService.IsCapturing;
        if (node.CommandId == "navigation.continue-reading") return CanResumeReading;
        if (node.CommandId is "profile.new" or "profile.switch") return CanUseProfiles;
        if (node.CommandId == "navigation.settings" || (node.CommandId != null && MainPageOrder.CommandIds.Contains(node.CommandId)))
            return CanNavigateByShellCommand(node.CommandId);
        if (node.CommandId == "navigation.plugins") return CanSelectPage(WorkspacePage.Sources);
        if (node.CommandId != null && MainPageOrder.StatusSegmentCommandIds.Contains(node.CommandId))
            return CanSelectPage(WorkspacePage.Status);
        return true;
    }

    internal NativeMenuItem? AddMacProfileReturnAction(Func<Task> open)
    {
        if (_macProfileMenu is not { } menu) return null;
        NativeMenuItem item = new();
        CommandBindings.ApplyNativeIcon(item, "plugins.rollback");
        _macMenuIcons.Add((item, "plugins.rollback"));
        item.Click += (_, _) =>
        {
            if (CanUseProfiles) MeowChan.Desktop.OpenActions.Start(open, "profile.upgrade.return");
        };
        menu.Items.Add(item);
        return item;
    }

    internal void RunMacMenuNode(MacMenuNode node)
    {
        if (!CanRunMacMenuNode(node)) return;
        if (node.TitleKey == "macmenu.find.entry")
        {
            RunMacFind();
            return;
        }
        switch (node.CommandId)
        {
            case "window.close": ActiveMacWindow.Close(); return;
            case "window.minimize":
                if (ActiveMacWindow == this) MinimizeWindow(toTray: false);
                else ActiveMacWindow.WindowState = WindowState.Minimized;
                return;
            case "window.fullscreen": ToggleFullscreen(); return;
            case "help.user-guide": OpenTarget(HelpGuide.Address); return;
            case "about.whats-new": MeowChan.Desktop.OpenActions.Start(ShowWhatsNewAsync, "about.whats-new"); return;
            case "navigation.about": WorkspaceControl<MenuItem>("AboutMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); return;
            case "updates.check": MeowChan.Desktop.OpenActions.Start(() => ShowUpdatesAsync(check: true), "updates.check"); return;
            case "profile.new": MeowChan.Desktop.OpenActions.Start(OpenNewProfileDialogAsync, "profile.new"); return;
            case "profile.switch": MeowChan.Desktop.OpenActions.Start(OpenSwitchProfileDialogAsync, "profile.switch"); return;
            case "profile.open-folder": OpenProfileFolder(); return;
            case "app.quit": RequestMacQuit(); return;
            case "navigation.continue-reading": ActivateReadingResume(keyboard: true); return;
            // No default gesture: runs directly, like the app-menu entry (a gesture the user assigns reaches the router).
            case "workspace.view-cycle": _ = CycleWorkViewAsync(); return;
            // Help opens the shortcuts window directly, also when the user removed its gesture (KS2).
            case "viewer.shortcut-help": ShowShellHelp(); return;
        }
        if (node.CommandId == "navigation.settings" || (node.CommandId != null && MainPageOrder.CommandIds.Contains(node.CommandId)))
        {
            if (NavigateByShellCommand(node.CommandId)) RecordStartupInputAccepted(_selectedPage);
            return;
        }
        if (node.CommandId == "navigation.plugins")
        {
            if (_gallery != null) CloseGallery(restoreOrigin: false);
            if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
            if (NavigateWorkspace(WorkspacePage.Sources, sourcesFilter: SourcesPluginsFilter.AllPlugins))
                RecordStartupInputAccepted(WorkspacePage.Sources);
            return;
        }
        if (node.CommandId != null && MainPageOrder.StatusSegmentCommandIds.Contains(node.CommandId)
            && StatusSegmentFor(node.CommandId) is { } segment)
        {
            if (_gallery != null) CloseGallery(restoreOrigin: false);
            if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
            if (ShowStatus(segment)) RecordStartupInputAccepted(WorkspacePage.Status);
            return;
        }
        foreach (string id in node.Commands)
            if (PressMenuGesture(id)) return;
    }

    private void RunMacFind()
    {
        // A gesture belonging to another page may be a different action here. Resolve the
        // search surface first and execute its action, even if its own shortcut is unbound.
        if (ShortcutService.IsCapturing || HasBlockingPageDecision() || ShellHelpOverlay.IsVisible
            || _archivePage?.IsReaderDialogOpen == true || (_gallery != null && !_gallerySuspended)) return;
        object? focused = FocusManager?.GetFocusedElement();
        if (_largeReaderOpen || (_selectedPage == WorkspacePage.Archive && _archivePage?.IsReaderFindContext(focused) == true))
        {
            if (_largeReaderOpen && _archivePage?.IsThreadListVisible == true && !_archivePage.IsReaderFindContext(focused))
                _archivePage.FocusArchiveTextSearch();
            else _archivePage?.ToggleThreadFindFromMenu(focused);
            return;
        }
        if (MeowChan.ArchivePage.ReaderInputIsComposing(focused)) return;
        switch (_selectedPage)
        {
            case WorkspacePage.Archive: _archivePage?.FocusArchiveTextSearch(); break;
            case WorkspacePage.Downloads when CanExecuteShellPowerCommand(this, Key.None) && CanFocusDownloadSearch && !DownloadSearchIsComposing():
                ToggleDownloadSearch();
                break;
            case WorkspacePage.Media: _mediaPage?.FocusSearch(); break;
            case WorkspacePage.Settings: _settingsEditor?.FocusSearch(); break;
            case WorkspacePage.Status when DiagnosticsSegmentShown: _diagnosticsPage?.FocusSearchFromMenu(); break;
        }
    }

    // Presses the first chord of a command on the focused element, like the keyboard would; false when it has none
    // (for example after the user removed it) or nothing handled it.
    private bool PressMenuGesture(string id)
    {
        ShortcutGesture? gesture = ShortcutService.Current.For(id).FirstOrDefault(MacMenuModel.IsMenuGesture);
        if (gesture == null) return false;
        KeyGesture resolved = gesture.Resolve(ShortcutService.Current.Platform);
        InputElement target = FocusManager?.GetFocusedElement() as InputElement ?? this;
        KeyEventArgs press = new()
        {
            RoutedEvent = InputElement.KeyDownEvent, Source = target, Key = resolved.Key, KeyModifiers = resolved.KeyModifiers,
            KeySymbol = gesture.Symbol
        };
        target.RaiseEvent(press);
        return press.Handled;
    }
}
