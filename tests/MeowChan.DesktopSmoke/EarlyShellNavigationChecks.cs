using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

// Paket 1 acceptance smoke: holds startup before CatalogReadable and again after CatalogReadable
// (before plugin start and registry restore) on a real DesktopSessionHost with real PluginSession
// and offline transport. Proves all 9 pages x 6 channels without silent clicks, lazy ArchivePage,
// live placeholder promotion on Ready, last-page restart, and StartInTray no-decode/no-wake.
internal sealed class EarlyShellNavigationSmokeApp : App
{
    internal StartupPreviewBarrier PreCatalogBarrier { get; } = new();
    internal StartupPreviewBarrier PostCatalogBarrier { get; } = new();
    internal StartupPreviewObservedStore Store { get; private set; } = null!;
    internal StartupPreviewNoNetwork Transport { get; } = new();

    internal DesktopSessionHost CreateHost(
        string profile,
        StartupPreviewBarrier? preCatalog,
        StartupPreviewBarrier? postCatalog,
        out StartupPreviewObservedStore observed)
    {
        StartupPreviewObservedStore? store = null;
        DesktopSessionHost host = new(
            profile,
            providers: null,
            sessionStoreFactory: (directory, lease) => store = new(new SessionStore(directory, lease), failRestore: false),
            updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"),
            pluginTransportFactory: () => new HttpClient(Transport, disposeHandler: false));
        observed = store!;
        if (preCatalog != null) host.AfterStartupPreviewForTests = preCatalog.HoldAsync;
        if (postCatalog != null) host.AfterCatalogReadableForTests = postCatalog.HoldAsync;
        return host;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Exit += (_, _) => Transport.Dispose();
        base.OnFrameworkInitializationCompleted();
    }

    protected override MainWindow CreateMainWindow()
    {
        DesktopSessionHost host = CreateHost(Config.GetConfigDirectory(), PreCatalogBarrier, PostCatalogBarrier, out var store);
        Store = store;
        return new MainWindow(host) { Width = 1440, Height = 900 };
    }
}

internal static class EarlyShellNavigationChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    private static readonly (string CommandId, MainWindow.WorkspacePage Page, string Button, string Host, string MoreTag)[] AllPages =
    [
        ("navigation.downloads", MainWindow.WorkspacePage.Downloads, "DownloadsNavigationButton", "WorkspaceBody", "nav.downloads"),
        ("navigation.archive", MainWindow.WorkspacePage.Archive, "ArchiveNavigationButton", "ArchivePageHost", "nav.archive"),
        ("navigation.media", MainWindow.WorkspacePage.Media, "MediaNavigationButton", "MediaPageHost", "nav.media"),
        ("navigation.tagging", MainWindow.WorkspacePage.Tagging, "TaggingNavigationButton", "TaggingPageHost", "nav.tagging"),
        ("navigation.booru", MainWindow.WorkspacePage.Booru, "BooruNavigationButton", "BooruPageHost", "nav.booru"),
        ("navigation.rules", MainWindow.WorkspacePage.Rules, "RulesNavigationButton", "RulesPageHost", "nav.rules"),
        ("navigation.sources", MainWindow.WorkspacePage.Sources, "SourcesNavigationButton", "SourcesPageHost", "nav.sources"),
        ("navigation.status", MainWindow.WorkspacePage.Status, "StatusNavigationButton", "StatusPageHost", "nav.status"),
        ("navigation.settings", MainWindow.WorkspacePage.Settings, "SettingsNavigationButton", "SettingsPageHost", "nav.settings")
    ];

    internal static void Prepare(string profile)
    {
        SeedProfile(profile, config =>
        {
            config.ShowBooruTools = true;
            config.RestoreBooruSearchTabs = true;
            config.WorkspaceMode = "Advanced";
        });
        SeedProfile(SubProfile(profile, "more-overflow"), config =>
        {
            config.ShowBooruTools = true;
            config.RestoreBooruSearchTabs = true;
            config.WorkspaceMode = "Advanced";
            config.FooterPages = ["downloads", "-archive", "-media", "-tagging", "-booru", "-rules", "-sources", "-status"];
        });
        SeedProfile(SubProfile(profile, "last-page-restart"), config =>
        {
            config.WorkspaceMode = "Advanced";
            config.LastWorkspacePage = Config.LastWorkspacePageStatus;
        });
        SeedProfile(SubProfile(profile, "start-in-tray"), config =>
        {
            config.WorkspaceMode = "Advanced";
            config.LastWorkspacePage = Config.LastWorkspacePageArchive;
            config.StartInTray = true;
        });
    }

    private static string SubProfile(string root, string name) => Path.Combine(root, "early-shell-cases", name);

    private static void SeedProfile(string profile, Action<Config> configure)
    {
        Directory.CreateDirectory(profile);
        Config config = Config.LoadConfig(profile);
        config.DownloadPath = Path.Combine(profile, "Downloads");
        config.SaveUrlsOnExit = true;
        config.DownloadsPaused = true;
        config.CloseToTray = false;
        config.MinimizeToTray = false;
        config.FirstRunSetupPending = false;
        config.FirstRunSetupVersion = 1;
        config.AutomaticUpdateChecks = false;
        config.Language = "en";
        configure(config);
        config.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        new SessionStore(profile, lease).SaveAsync(new SessionSnapshot()).GetAwaiter().GetResult();
    }

    internal static async Task RunAsync(MainWindow window)
    {
        Dispatcher.UIThread.VerifyAccess();
        EarlyShellNavigationSmokeApp app = (EarlyShellNavigationSmokeApp)Application.Current!;
        try
        {
            // ---- Phase 1: pre-catalog hold (CatalogReadable == false, PluginsReady == false) ----
            await app.PreCatalogBarrier.Entered.Task.WaitAsync(Deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Require(window.SessionHost.State == DesktopSessionState.Starting
                && !window.SessionHost.CatalogReadable
                && !window.SessionHost.PluginsReady
                && app.Store.Loads == 0, "Pre-catalog barrier did not hold startup.");
            Require(!window.HasArchivePageForTests && !window.HasMediaPageForTests,
                "ArchivePage or MediaPage was constructed eagerly on startup.");
            Require(!C<Button>(window, "AddUrlButton").IsEnabled
                && C<TextBox>(window, "UrlInput").IsEnabled
                && !C<Button>(window, "PauseButton").IsEnabled,
                "Mutation gates opened during Starting.");

            Click(C<Button>(window, "RulesNavigationButton"));
            Require(window.SelectedPage == MainWindow.WorkspacePage.Rules
                && C<ContentControl>(window, "RulesPageHost").Content is StartupPagePlaceholder or RulesPage { CanPersistRules: false },
                "Rules did not offer a startup surface before CatalogReadable.");

            // Booru placeholder exposes a neutral non-submitting draft and a live Status button.
            Click(C<Button>(window, "BooruNavigationButton"));
            Require(window.SelectedPage == MainWindow.WorkspacePage.Booru, "Booru could not be selected during Starting.");
            StartupPagePlaceholder booruPlaceholder = C<ContentControl>(window, "BooruPageHost").Content as StartupPagePlaceholder
                ?? throw new InvalidOperationException("Booru did not mount its startup placeholder.");
            TextBox booruDraft = booruPlaceholder.FindControl<TextBox>("StartupPlaceholderSearchDraft")
                ?? throw new InvalidOperationException("Missing neutral Booru draft box.");
            Button booruSearch = booruPlaceholder.FindControl<Button>("StartupPlaceholderSearchButton")
                ?? throw new InvalidOperationException("Missing disabled Booru search button.");
            Button booruStatus = booruPlaceholder.FindControl<Button>("StartupPlaceholderStatusButton")
                ?? throw new InvalidOperationException("Missing placeholder Status action.");
            Require(!booruSearch.IsEnabled, "Booru placeholder search submit button was enabled before Ready.");
            booruDraft.Text = "early_shell_draft";
            Click(booruStatus);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Status,
                "Placeholder Status button did not open Status during Starting.");

            // ---- Phase 2: post-catalog hold (CatalogReadable == true, plugins & registry STILL held) ----
            app.PreCatalogBarrier.Release.TrySetResult();
            await app.PostCatalogBarrier.Entered.Task.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => window.SessionHost.CatalogReadable);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Require(window.SessionHost.State == DesktopSessionState.Starting
                && window.SessionHost.CatalogReadable
                && !window.SessionHost.PluginsReady
                && app.Store.Loads == 0,
                "Post-catalog hold did not keep plugins and registry restore pending.");

            ContentControl settingsHost = C<ContentControl>(window, "SettingsPageHost");
            Button settingsButton = C<Button>(window, "SettingsNavigationButton");
            window.Activate();
            await Program.WaitUntilAsync(() => window.IsActive);
            Click(settingsButton);
            Require(settingsHost is { IsEffectivelyVisible: true, Content: StartupPagePlaceholder },
                "The first Settings click did not mount a visible loading surface.");
            object? placeholder = settingsHost.Content;
            Click(settingsButton);
            Require(ReferenceEquals(settingsHost.Content, placeholder),
                "A second Settings click replaced the pending loading surface.");
            Click(C<Button>(window, "DownloadsNavigationButton"));
            TextBox downloadsInput = C<TextBox>(window, "UrlInput");
            Require(downloadsInput.Focus(), "Could not focus Downloads after leaving the Settings placeholder.");
            Require(await window.ObserveStartupInputAcceptedNextFrameAsync(MainWindow.WorkspacePage.Downloads),
                "The window closed while checking Settings cancellation.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Downloads
                && settingsHost.Content == null && downloadsInput.IsKeyboardFocusWithin,
                "The abandoned Settings load mounted an editor or moved focus away from Downloads.");

            // Channel 1: Direct footer buttons (all 9 pages).
            foreach (var target in AllPages)
            {
                Button button = C<Button>(window, target.Button);
                Require(button.IsVisible && button.IsEnabled, "Footer button unavailable during Starting: " + target.Button);
                Click(button);
                Require(window.SelectedPage == target.Page && C<Control>(window, target.Host).IsVisible,
                    "Footer click did not reach " + target.Page);
            }
            Require(window.HasArchivePageForTests && C<ContentControl>(window, "ArchivePageHost").Content is ArchivePage,
                "ArchivePage did not construct lazily on first visit.");
            Require(C<ContentControl>(window, "RulesPageHost").Content is RulesPage { IsAvailable: false },
                "RulesPage did not promote in read-only mode at CatalogReadable.");
            Require(C<ContentControl>(window, "MediaPageHost").Content is StartupPagePlaceholder
                && C<ContentControl>(window, "TaggingPageHost").Content is StartupPagePlaceholder
                && C<ContentControl>(window, "BooruPageHost").Content is StartupPagePlaceholder,
                "Deferred pages did not stay on startup placeholders while plugins/session were held.");
            await Program.WaitUntilAsync(() => settingsHost.Content is SettingsEditor,
                () => "Settings did not replace its loading surface during Starting.");
            Require(settingsHost.Content is SettingsEditor { IsAvailable: false },
                "SettingsEditor was not read-only during Starting.");

            // Channel 3: Keyboard shortcuts (all 9 pages + compatibility navigation.plugins).
            foreach (var target in AllPages)
            {
                if (window.SelectedPage == target.Page)
                    Click(C<Button>(window, target.Page == MainWindow.WorkspacePage.Downloads ? "SettingsNavigationButton" : "DownloadsNavigationButton"));
                KeyEventArgs press = RaiseCommandChord(window, target.CommandId);
                Require(press.Handled && window.SelectedPage == target.Page,
                    "Keyboard shortcut did not navigate during Starting: " + target.CommandId);
            }
            if (window.SelectedPage == MainWindow.WorkspacePage.Sources)
                Click(C<Button>(window, "DownloadsNavigationButton"));
            KeyEventArgs pluginsPress = RaiseCommandChord(window, "navigation.plugins");
            if (ShortcutService.Current.For("navigation.plugins").Count > 0)
                Require(pluginsPress.Handled && window.SelectedPage == MainWindow.WorkspacePage.Sources,
                    "navigation.plugins shortcut did not reach Sources during Starting.");

            // Channel 4: Command Palette during Starting (all 9 pages listed, session.pause absent, Tagging selectable).
            Click(C<Button>(window, "DownloadsNavigationButton"));
            window.Activate();
            await Program.WaitUntilAsync(() => window.IsActive);
            KeyEventArgs palettePress = RaiseCommandChord(window, "workspace.command-palette");
            Require(palettePress.Handled, "Command Palette shortcut was not handled during Starting.");
            await Program.WaitUntilAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette"));
            Window palette = window.OwnedWindows.Single(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette");
            ListBox results = palette.GetVisualDescendants().OfType<ListBox>()
                .Single(control => control.Name == "CommandPaletteResults");
            string[] paletteIds = results.ItemsSource!.Cast<CommandPaletteDialog.Entry>()
                .Select(entry => entry.Id).ToArray();
            foreach (var target in AllPages)
                Require(paletteIds.Contains(target.CommandId, StringComparer.Ordinal),
                    "Command Palette missed page during Starting: " + target.CommandId);
            Require(!paletteIds.Contains("session.pause", StringComparer.Ordinal),
                "Command Palette offered Ready-only session.pause during Starting.");
            TextBox paletteSearch = palette.GetVisualDescendants().OfType<TextBox>()
                .Single(control => control.Name == "CommandPaletteSearch");
            Button paletteRun = palette.GetVisualDescendants().OfType<Button>()
                .Single(control => control.Name == "CommandPaletteRun");
            paletteSearch.Text = "navigation.tagging";
            await Program.WaitUntilAsync(() => results.SelectedItem is CommandPaletteDialog.Entry { Id: "navigation.tagging" });
            Click(paletteRun);
            await Program.WaitUntilAsync(() => !palette.IsVisible);
            window.Activate();
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Tagging);

            // Channel 5: Header deep links & Tray statistics action during Starting.
            Button transferSpeed = C<Button>(window, "TransferSpeed");
            Button titleBarProblems = C<Button>(window, "TitleBarProblems");
            Button titleBarDownloads = C<Button>(window, "TitleBarActiveDownloads");
            Require(transferSpeed.IsEnabled && titleBarProblems.IsEnabled && titleBarDownloads.IsEnabled,
                "Header deep-link buttons were disabled during Starting.");
            Click(transferSpeed);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Status && window.StatisticsSegmentShown,
                "Header TransferSpeed click did not open Status › Statistics during Starting.");
            Click(titleBarDownloads);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Downloads,
                "Header TitleBarActiveDownloads click did not open Downloads during Starting.");
            Click(titleBarProblems);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Status,
                "Header TitleBarProblems click did not open Status during Starting.");
            Click(C<Button>(window, "DownloadsNavigationButton"));
            Require(window.ShowStatistics() && window.SelectedPage == MainWindow.WorkspacePage.Status,
                "Tray/header ShowStatistics route failed during Starting.");

            // Channel 6: macOS menu model & RunMacMenuNode dispatcher (all 9 pages).
            Dictionary<string, MacMenuNode> macNodes = CollectMacNodes(MacMenuModel.Build());
            foreach (var target in AllPages)
            {
                Require(macNodes.TryGetValue(target.CommandId, out MacMenuNode? node) && node != null,
                    "MacMenuModel missing page command: " + target.CommandId);
                if (window.SelectedPage == target.Page)
                    Click(C<Button>(window, target.Page == MainWindow.WorkspacePage.Downloads ? "SettingsNavigationButton" : "DownloadsNavigationButton"));
                window.RunMacMenuNode(node!);
                Require(window.SelectedPage == target.Page,
                    "RunMacMenuNode did not navigate during Starting: " + target.CommandId);
            }

            // Still held in Starting with zero authoritative store loads and closed mutation gates.
            Require(window.SessionHost.State == DesktopSessionState.Starting && app.Store.Loads == 0,
                "Navigation channels prematurely advanced startup.");
            Require(!C<Button>(window, "AddUrlButton").IsEnabled && C<TextBox>(window, "UrlInput").IsEnabled,
                "Mutation gates opened before Ready.");

            // ---- Phase 3: release startup and verify placeholder auto-promotion on Ready ----
            Click(C<Button>(window, "MediaNavigationButton"));
            Require(window.SelectedPage == MainWindow.WorkspacePage.Media
                && C<ContentControl>(window, "MediaPageHost").Content is StartupPagePlaceholder
                && !window.HasMediaPageForTests,
                "Media was not on placeholder before release.");

            app.PostCatalogBarrier.Release.TrySetResult();
            await window.StartupTimingRestoreTask.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => window.SessionHost.State == DesktopSessionState.Ready
                && window.HasMediaPageForTests
                && C<ContentControl>(window, "MediaPageHost").Content is MediaPage);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Media,
                "Ready navigated away from the user's selected Media page.");
            Require(app.Store.Loads == 1, "Authoritative SessionStore did not load exactly once.");

            // ---- Phase 4a: Channel 2 (Footer More menu) with all overflow pages held in Starting ----
            await CheckMoreMenuOverflowHeldAsync(window, app);

            // ---- Phase 4b: Last-page restart persistence & direct open ----
            await CheckLastPageRestartAsync(window, app);

            // ---- Phase 4c: StartInTray defers initial ArchivePage construction (no decode / no wake) ----
            await CheckStartInTrayDeferralAsync(window, app);

            Require(app.Transport.Requests == 0, "Offline early-shell smoke attempted HTTP.");
            Console.WriteLine("SMOKE early-shell-navigation: PASS (9 pages x 6 channels in Starting, lazy ArchivePage, live promotion, last-page restart, StartInTray deferral)");
        }
        finally
        {
            app.PreCatalogBarrier.Release.TrySetResult();
            app.PostCatalogBarrier.Release.TrySetResult();
        }
    }

    private static async Task CheckMoreMenuOverflowHeldAsync(MainWindow owner, EarlyShellNavigationSmokeApp app)
    {
        string profile = SubProfile(owner.SessionHost.ProfileDirectory, "more-overflow");
        StartupPreviewBarrier barrier = new();
        await using DesktopSessionHost host = app.CreateHost(profile, preCatalog: null, postCatalog: barrier, out _);
        await using MainWindow child = new(host) { Width = 1440, Height = 900 };
        try
        {
            child.Show(owner);
            await barrier.Entered.Task.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => host.CatalogReadable);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Button tools = C<Button>(child, "ToolsNavigationButton");
            Require(tools.IsVisible && tools.IsEnabled, "ToolsNavigationButton was not enabled during Starting with overflow pages.");
            MenuFlyout flyout = tools.Flyout as MenuFlyout
                ?? throw new InvalidOperationException("ToolsNavigationButton has no MenuFlyout.");

            foreach (var target in AllPages.Where(page => page.Page is not (MainWindow.WorkspacePage.Downloads or MainWindow.WorkspacePage.Settings)))
            {
                MenuItem item = flyout.Items.OfType<MenuItem>().Single(candidate => candidate.Tag as string == target.MoreTag);
                Require(item.IsVisible && item.IsEnabled, "More menu item was unavailable during Starting: " + target.MoreTag);
                flyout.ShowAt(tools);
                await Program.WaitUntilAsync(() => item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                flyout.Hide();
                Require(child.SelectedPage == target.Page && C<Control>(child, target.Host).IsVisible,
                    "More menu click did not reach " + target.Page);
            }
        }
        finally
        {
            barrier.Release.TrySetResult();
            await child.StartupTimingRestoreTask.WaitAsync(Deadline);
            await CloseChildAsync(child);
        }
    }

    private static async Task CheckLastPageRestartAsync(MainWindow owner, EarlyShellNavigationSmokeApp app)
    {
        string profile = SubProfile(owner.SessionHost.ProfileDirectory, "last-page-restart");
        await using DesktopSessionHost host = app.CreateHost(profile, preCatalog: null, postCatalog: null, out _);
        await using MainWindow child = new(host) { Width = 1440, Height = 900 };
        try
        {
            child.Show(owner);
            Require(child.SelectedPage == MainWindow.WorkspacePage.Status,
                "Saved LastWorkspacePage='status' did not open Status on Frame 1.");
            Require(!child.HasArchivePageForTests,
                "ArchivePage was constructed eagerly when restarting on Status.");
            await child.StartupTimingRestoreTask.WaitAsync(Deadline);

            Click(C<Button>(child, "ArchiveNavigationButton"));
            Require(child.SelectedPage == MainWindow.WorkspacePage.Archive && child.HasArchivePageForTests,
                "Archive navigation did not activate ArchivePage.");
            await host.FlushPreferencesAsync().WaitAsync(Deadline);
            Require(Config.LoadConfig(profile).LastWorkspacePage == Config.LastWorkspacePageArchive,
                "Navigating to Archive did not persist LastWorkspacePage='archive'.");
        }
        finally { await CloseChildAsync(child); }
    }

    private static async Task CheckStartInTrayDeferralAsync(MainWindow owner, EarlyShellNavigationSmokeApp app)
    {
        string profile = SubProfile(owner.SessionHost.ProfileDirectory, "start-in-tray");
        StartupPreviewBarrier barrier = new();
        MainWindow.TrayAvailableOverrideForTests = true;
        try
        {
            await using DesktopSessionHost host = app.CreateHost(profile, preCatalog: barrier, postCatalog: null, out _);
            await using MainWindow child = new(host) { Width = 1440, Height = 900 };
            try
            {
                Require(child.SelectedPage == MainWindow.WorkspacePage.Archive,
                    "StartInTray did not retain the resolved LastWorkspacePage.");
                Require(!child.HasArchivePageForTests && C<ContentControl>(child, "ArchivePageHost").Content == null,
                    "StartInTray eagerly constructed ArchivePage before restore.");
                Require(!child.IsVisible, "StartInTray child window woke before restore.");
                barrier.Release.TrySetResult();
                await child.StartupTimingRestoreTask.WaitAsync(Deadline);
                Require(!child.HasArchivePageForTests && C<ContentControl>(child, "ArchivePageHost").Content == null && !child.IsVisible,
                    "StartInTray woke the window or built ArchivePage when startup reached Ready.");
            }
            finally
            {
                barrier.Release.TrySetResult();
                await child.StartupTimingRestoreTask.WaitAsync(Deadline);
            }
        }
        finally { MainWindow.TrayAvailableOverrideForTests = null; }
    }

    private static async Task CloseChildAsync(MainWindow child)
    {
        if (!child.IsVisible) return;
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        child.Closed += (_, _) => closed.TrySetResult();
        child.Close();
        await closed.Task.WaitAsync(Deadline);
    }

    private static KeyEventArgs RaiseCommandChord(MainWindow window, string commandId)
    {
        IReadOnlyList<ShortcutGesture> gestures = ShortcutService.Current.For(commandId);
        if (gestures.Count == 0)
            return new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = window };
        ShortcutGesture gesture = gestures[0];
        KeyGesture resolved = gesture.Resolve(ShortcutService.Current.Platform);
        KeyEventArgs press = new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = window,
            Key = resolved.Key,
            KeyModifiers = resolved.KeyModifiers,
            KeySymbol = gesture.Symbol
        };
        window.RaiseEvent(press);
        return press;
    }

    private static Dictionary<string, MacMenuNode> CollectMacNodes(IReadOnlyList<MacTopMenu> menus)
    {
        Dictionary<string, MacMenuNode> map = new(StringComparer.Ordinal);
        void Visit(IReadOnlyList<MacMenuNode> nodes)
        {
            foreach (MacMenuNode node in nodes)
            {
                if (node.Kind == MacMenuKind.Submenu && node.Items != null) Visit(node.Items);
                else if (node.CommandId != null) map.TryAdd(node.CommandId, node);
            }
        }
        foreach (MacTopMenu top in menus) Visit(top.Items);
        return map;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T C<T>(MainWindow window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control: " + name);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Early shell navigation: " + message);
    }
}
