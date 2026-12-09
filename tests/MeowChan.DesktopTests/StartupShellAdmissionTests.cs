using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.Warmstart;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StartupShellAdmissionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    private static ShellNavigationContext Context(
        DesktopSessionState state = DesktopSessionState.Starting,
        bool restoreCompleted = false,
        bool canOpenBooru = true,
        bool isClosing = false,
        bool applyingPreferences = false,
        bool workspaceCommandBusy = false,
        bool hasBlockingProfileDecision = false,
        bool largeReaderOpen = false,
        bool galleryOpen = false) => new(
            IsClosing: isClosing,
            ApplyingPreferences: applyingPreferences,
            WorkspaceCommandBusy: workspaceCommandBusy,
            HasBlockingProfileDecision: hasBlockingProfileDecision,
            SessionState: state,
            RestoreCompleted: restoreCompleted,
            CanOpenBooru: canOpenBooru,
            LargeReaderOpen: largeReaderOpen,
            GalleryOpen: galleryOpen);

    [Fact]
    public void WarmstartContractsExposeNoOpDefaultsAndTypedHitMiss()
    {
        WarmstartRead disabled = NoOpWarmstartStore.Instance.TryRead("downloads", 1);
        Assert.False(disabled.IsHit);
        Assert.Null(disabled.Header);
        Assert.True(disabled.Payload.IsEmpty);
        Assert.Equal(WarmstartMissReason.Disabled, disabled.Reason);

        int captureCalls = 0;
        NoOpWarmstartStore.Instance.Offer("downloads", 1, "rev-1", () =>
        {
            captureCalls++;
            return new byte[] { 1, 2, 3 };
        });
        NoOpWarmstartStore.Instance.Invalidate("downloads");
        NoOpWarmstartStore.Instance.InvalidateAll();
        Assert.True(NoOpWarmstartStore.Instance.FlushTerminalAsync().IsCompletedSuccessfully);
        Assert.Equal(0, captureCalls);

        WarmstartHeader header = new(
            Format: WarmstartEnvelope.Format,
            Section: "downloads",
            Schema: 1,
            AppVersion: "1.2.0",
            ProfileId: Guid.NewGuid(),
            ProfileGeneration: Guid.NewGuid(),
            ProfileDirIdentity: "dir-1",
            SourceRevision: "rev-1",
            CapturedAtUtc: new DateTimeOffset(2026, 12, 8, 5, 0, 0, TimeSpan.Zero),
            PayloadLength: 3,
            PayloadSha256: "abc");
        WarmstartRead hit = WarmstartRead.Hit(header, new byte[] { 1, 2, 3 });
        Assert.True(hit.IsHit);
        Assert.Equal(header, hit.Header);
        Assert.Equal(3, hit.Payload.Length);
        Assert.Null(hit.Reason);
    }

    [Fact]
    public void ConfigWarmstartLimitsAndLastWorkspacePageValidateClampCloneAndTransfer()
    {
        Config defaults = new();
        Assert.Equal(Config.LastWorkspacePageDownloads, defaults.LastWorkspacePage);
        Assert.Equal(Config.WarmstartCacheLimitMiBDefault, defaults.WarmstartCacheLimitMiB);
        Assert.Equal(Config.WarmstartSectionLimitKiBDefault, defaults.WarmstartSectionLimitKiB);
        Assert.Equal(Config.WarmstartMemoryLimitMiBDefault, defaults.WarmstartMemoryLimitMiB);

        defaults.LastWorkspacePage = "  ARCHIVE  ";
        Assert.Equal(Config.LastWorkspacePageArchive, defaults.LastWorkspacePage);
        defaults.LastWorkspacePage = "nonexistent-page";
        Assert.Equal(Config.LastWorkspacePageDownloads, defaults.LastWorkspacePage);

        Config custom = new()
        {
            LastWorkspacePage = Config.LastWorkspacePageMedia,
            WarmstartCacheLimitMiB = 64,
            WarmstartSectionLimitKiB = 512,
            WarmstartMemoryLimitMiB = 16
        };
        custom.Validate();

        Config cloned = custom.Clone();
        Assert.Equal(Config.LastWorkspacePageMedia, cloned.LastWorkspacePage);
        Assert.Equal(64, cloned.WarmstartCacheLimitMiB);
        Assert.Equal(512, cloned.WarmstartSectionLimitKiB);
        Assert.Equal(16, cloned.WarmstartMemoryLimitMiB);

        Config copiedAll = new();
        copiedAll.CopyFrom(custom);
        Assert.Equal(Config.LastWorkspacePageMedia, copiedAll.LastWorkspacePage);
        Assert.Equal(64, copiedAll.WarmstartCacheLimitMiB);

        // CopySettingsFieldsFrom copies portable warmstart limits, but keeps the local view preference LastWorkspacePage.
        Config settingsTarget = new() { LastWorkspacePage = Config.LastWorkspacePageStatus };
        settingsTarget.CopySettingsFieldsFrom(custom);
        Assert.Equal(Config.LastWorkspacePageStatus, settingsTarget.LastWorkspacePage);
        Assert.Equal(64, settingsTarget.WarmstartCacheLimitMiB);
        Assert.Equal(512, settingsTarget.WarmstartSectionLimitKiB);
        Assert.Equal(16, settingsTarget.WarmstartMemoryLimitMiB);

        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartCacheLimitMiB = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartCacheLimitMiB = Config.WarmstartCacheLimitMiBMaximum + 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartSectionLimitKiB = Config.WarmstartSectionLimitKiBMinimum - 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartSectionLimitKiB = Config.WarmstartSectionLimitKiBMaximum + 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartMemoryLimitMiB = Config.WarmstartMemoryLimitMiBMinimum - 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WarmstartMemoryLimitMiB = Config.WarmstartMemoryLimitMiBMaximum + 1 }.Validate());

        // Disk load clamps out-of-range warmstart values rather than failing startup.
        using TempDirectory temp = new();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        Config seed = new() { DownloadPath = Path.Combine(profile, "downloads") };
        seed.SaveConfig(profile);
        string settingsPath = Path.Combine(profile, "settings.json");
        Dictionary<string, object?> raw = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(settingsPath))!;
        raw["WarmstartCacheLimitMiB"] = 9999;
        raw["WarmstartSectionLimitKiB"] = 1;
        raw["WarmstartMemoryLimitMiB"] = 0;
        raw["LastWorkspacePage"] = "Rules";
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(raw));

        Config loaded = Config.LoadConfig(profile);
        Assert.Equal(Config.WarmstartCacheLimitMiBMaximum, loaded.WarmstartCacheLimitMiB);
        Assert.Equal(Config.WarmstartSectionLimitKiBMinimum, loaded.WarmstartSectionLimitKiB);
        Assert.Equal(Config.WarmstartMemoryLimitMiBMinimum, loaded.WarmstartMemoryLimitMiB);
        Assert.Equal(Config.LastWorkspacePageRules, loaded.LastWorkspacePage);
    }

    [Fact]
    public void StartupTimingTraceRecordsFirstNamedMarksAndPeakUiGap()
    {
        StartupTimingTrace trace = new();
        Assert.True(trace.MarkNamedAt("page-shown:downloads", 100));
        Assert.False(trace.MarkNamedAt("page-shown:downloads", 200));
        Assert.Equal(100, trace.ReadNamed("page-shown:downloads"));
        Assert.Null(trace.ReadNamed("input-accepted:downloads"));

        trace.Mark(StartupTimingPoint.PluginsReady);
        trace.Mark(StartupTimingPoint.TaggingOffered);
        trace.Mark(StartupTimingPoint.BooruOffered);
        trace.Mark(StartupTimingPoint.StatusOffered);
        Assert.NotNull(trace.Read(StartupTimingPoint.PluginsReady));
        Assert.NotNull(trace.Read(StartupTimingPoint.TaggingOffered));
        Assert.NotNull(trace.Read(StartupTimingPoint.BooruOffered));
        Assert.NotNull(trace.Read(StartupTimingPoint.StatusOffered));

        Assert.Equal(0.0, trace.UiMaxGapMs);
        trace.RecordUiGapMs(12.5);
        trace.RecordUiGapMs(4.0);
        trace.RecordUiGapMs(double.NaN);
        trace.RecordUiGapMs(double.PositiveInfinity);
        trace.RecordUiGapMs(-5.0);
        Assert.Equal(12.5, trace.UiMaxGapMs);
        trace.RecordUiGapMs(47.25);
        Assert.Equal(47.25, trace.UiMaxGapMs);
        Assert.True(trace.SnapshotNamed().ContainsKey("page-shown:downloads"));
    }

    [Fact]
    public void StartupPageAdmissionAllowsAllNinePagesDuringStartingAndGatesFailuresAndOverlays()
    {
        MainWindow.WorkspacePage[] allPages = Enum.GetValues<MainWindow.WorkspacePage>();
        Assert.Equal(9, allPages.Length);

        ShellNavigationContext startingWithBooru = Context(DesktopSessionState.Starting, restoreCompleted: false, canOpenBooru: true);
        Assert.All(allPages, page => Assert.True(StartupPageAdmission.CanSelectPage(page, startingWithBooru)));

        ShellNavigationContext startingWithoutBooru = Context(DesktopSessionState.Starting, restoreCompleted: false, canOpenBooru: false);
        Assert.False(StartupPageAdmission.CanSelectPage(MainWindow.WorkspacePage.Booru, startingWithoutBooru));
        Assert.All(allPages.Where(page => page != MainWindow.WorkspacePage.Booru),
            page => Assert.True(StartupPageAdmission.CanSelectPage(page, startingWithoutBooru)));

        // Ready state before _restoreCompleted flips on UI thread must never flicker disabled.
        ShellNavigationContext readyHandoff = Context(DesktopSessionState.Ready, restoreCompleted: false, canOpenBooru: true);
        Assert.All(allPages, page => Assert.True(StartupPageAdmission.CanSelectPage(page, readyHandoff)));

        // RecoveryFailed admits Status only.
        ShellNavigationContext failed = Context(DesktopSessionState.RecoveryFailed, restoreCompleted: false, canOpenBooru: true);
        Assert.True(StartupPageAdmission.CanSelectPage(MainWindow.WorkspacePage.Status, failed));
        Assert.All(allPages.Where(page => page != MainWindow.WorkspacePage.Status),
            page => Assert.False(StartupPageAdmission.CanSelectPage(page, failed)));

        // Blocking states close all page navigation.
        foreach (ShellNavigationContext blocked in new[]
        {
            Context(isClosing: true),
            Context(applyingPreferences: true),
            Context(workspaceCommandBusy: true),
            Context(hasBlockingProfileDecision: true),
            Context(state: DesktopSessionState.Stopping),
            Context(state: DesktopSessionState.Stopped),
        })
        {
            Assert.All(allPages, page => Assert.False(StartupPageAdmission.CanSelectPage(page, blocked)));
            Assert.False(StartupPageAdmission.CanOpenToolsMenu(blocked, allPages));
        }

        // Tagging surface respects active reader/gallery overlays.
        Assert.True(StartupPageAdmission.CanSelectTaggingSurface(startingWithBooru));
        Assert.False(StartupPageAdmission.CanSelectTaggingSurface(Context(largeReaderOpen: true)));
        Assert.False(StartupPageAdmission.CanSelectTaggingSurface(Context(galleryOpen: true)));

        // Tools More menu is enabled whenever any overflow page is selectable.
        Assert.False(StartupPageAdmission.CanOpenToolsMenu(startingWithBooru, []));
        Assert.True(StartupPageAdmission.CanOpenToolsMenu(startingWithBooru, [MainWindow.WorkspacePage.Media]));
        Assert.False(StartupPageAdmission.CanOpenToolsMenu(Context(galleryOpen: true), [MainWindow.WorkspacePage.Tagging]));
        Assert.True(StartupPageAdmission.CanOpenToolsMenu(failed, [MainWindow.WorkspacePage.Archive, MainWindow.WorkspacePage.Status]));
        Assert.False(StartupPageAdmission.CanOpenToolsMenu(failed, [MainWindow.WorkspacePage.Archive, MainWindow.WorkspacePage.Media]));
    }

    [Fact]
    public void StartupPageAdmissionPlaceholderAndInitialPageRulesMatchContract()
    {
        StartupCapabilities preCatalog = new(false, false, false, false, false);
        StartupCapabilities catalogOnly = new(true, false, false, false, false);
        StartupCapabilities ready = new(true, true, true, true, false);

        // Downloads, Archive, Status and Settings never use a placeholder shell.
        foreach (MainWindow.WorkspacePage direct in new[]
        {
            MainWindow.WorkspacePage.Downloads, MainWindow.WorkspacePage.Archive,
            MainWindow.WorkspacePage.Status, MainWindow.WorkspacePage.Settings
        })
        {
            Assert.False(StartupPageAdmission.UsesStartupPlaceholder(direct, preCatalog, hasLiveBooruWorkbench: false));
            Assert.False(StartupPageAdmission.UsesStartupPlaceholder(direct, ready, hasLiveBooruWorkbench: true));
        }

        // Rules needs its own authoritative read. The page also opens to show a read failure.
        Assert.True(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Rules, preCatalog, hasLiveBooruWorkbench: false));
        Assert.True(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Rules, catalogOnly, hasLiveBooruWorkbench: false));
        Assert.False(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Rules, preCatalog with { RulesReadable = true }, hasLiveBooruWorkbench: false));
        Assert.False(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Rules, preCatalog with { RulesReadFailed = true }, hasLiveBooruWorkbench: false));
        Assert.False(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Sources, preCatalog with { ChanSourcesRead = true }, hasLiveBooruWorkbench: false));
        Assert.False(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Sources, preCatalog with { PluginsReady = true }, hasLiveBooruWorkbench: false));

        // Media and Tagging wait for SessionReady; Booru waits for the live workbench.
        foreach (MainWindow.WorkspacePage deferred in new[]
        {
            MainWindow.WorkspacePage.Media, MainWindow.WorkspacePage.Tagging, MainWindow.WorkspacePage.Sources
        })
        {
            Assert.True(StartupPageAdmission.UsesStartupPlaceholder(deferred, catalogOnly, hasLiveBooruWorkbench: false));
            Assert.False(StartupPageAdmission.UsesStartupPlaceholder(deferred, ready, hasLiveBooruWorkbench: false));
        }
        Assert.True(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Booru, ready, hasLiveBooruWorkbench: false));
        Assert.False(StartupPageAdmission.UsesStartupPlaceholder(MainWindow.WorkspacePage.Booru, ready, hasLiveBooruWorkbench: true));

        // ResolveInitialPage: Booru requires ShowBooruTools + RestoreBooruSearchTabs + CanOpenBooru; folder override wins.
        Assert.Equal(MainWindow.WorkspacePage.Archive, StartupPageAdmission.ResolveInitialPage("archive", true, true, true, false));
        Assert.Equal(MainWindow.WorkspacePage.Status, StartupPageAdmission.ResolveInitialPage("STATUS", true, true, true, false));
        Assert.Equal(MainWindow.WorkspacePage.Booru, StartupPageAdmission.ResolveInitialPage("booru", true, true, true, false));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, StartupPageAdmission.ResolveInitialPage("booru", true, false, true, false));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, StartupPageAdmission.ResolveInitialPage("booru", false, true, true, false));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, StartupPageAdmission.ResolveInitialPage("booru", true, true, false, false));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, StartupPageAdmission.ResolveInitialPage("archive", true, true, true, openMediaFolderOverride: true));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, StartupPageAdmission.ResolveInitialPage("unknown", true, true, true, false));
    }

    [Fact]
    public void StartupPagePlaceholderUpdatesPhaseOpensStatusAndKeepsBooruDraftNeutral() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");

        int statusClicks = 0;
        using StartupPagePlaceholder booru = new(MainWindow.WorkspacePage.Booru,
            new StartupCapabilities(false, false, false, false, false), () => statusClicks++);
        TextBlock phase = booru.FindControl<TextBlock>("StartupPlaceholderPhase")!;
        TextBox draft = booru.FindControl<TextBox>("StartupPlaceholderSearchDraft")!;
        Button search = booru.FindControl<Button>("StartupPlaceholderSearchButton")!;
        Button status = booru.FindControl<Button>("StartupPlaceholderStatusButton")!;

        Assert.Contains(Texts.T("startup.shell.phase.catalog"), phase.Text, StringComparison.Ordinal);
        Assert.False(search.IsEnabled);
        draft.Text = "cat_ears rating:general";
        Assert.Equal("cat_ears rating:general", booru.SearchDraftText);

        booru.UpdateStartupCapabilities(new StartupCapabilities(true, true, false, false, false));
        Assert.Contains(Texts.T("startup.shell.phase.plugins"), phase.Text, StringComparison.Ordinal);

        booru.UpdateStartupCapabilities(new StartupCapabilities(true, true, true, false, false));
        Assert.Contains(Texts.T("startup.shell.phase.downloads"), phase.Text, StringComparison.Ordinal);

        booru.UpdateStartupCapabilities(new StartupCapabilities(true, true, false, false, true));
        Assert.Contains(Texts.T("startup.shell.phase.recoveryFailed"), phase.Text, StringComparison.Ordinal);

        status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, statusClicks);

        using StartupPagePlaceholder media = new(MainWindow.WorkspacePage.Media,
            new StartupCapabilities(false, false, false, false, false), () => { });
        Assert.Null(media.FindControl<TextBox>("StartupPlaceholderSearchDraft"));
        return Task.CompletedTask;
    });

    [Fact]
    public void StartupDefersArchivePageAndRestoresLastWorkspacePageAndHonorsStartInTray() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();

        // 1. Default Downloads start keeps ArchivePage lazy even after Ready; first Archive click builds it.
        using (TempDirectory temp = new())
        {
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile");
            CreateProfileConfig(profile, Path.Combine(root, "downloads")).SaveConfig(profile);

            await using DesktopSessionHost host = CreateOfflineHost(profile);
            await using MainWindow main = CreateMainWindow(host, root);
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask.WaitAsync(Deadline);

            Assert.Equal(MainWindow.WorkspacePage.Downloads, main.SelectedPage);
            Assert.False(main.HasArchivePageForTests);
            Assert.False(main.HasMediaPageForTests);

            main.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Archive, main.SelectedPage);
            Assert.True(main.HasArchivePageForTests);
            Assert.IsType<ArchivePage>(main.FindControl<ContentControl>("ArchivePageHost")!.Content);

            await host.FlushPreferencesAsync().WaitAsync(Deadline);
            Assert.Equal(Config.LastWorkspacePageArchive, Config.LoadConfig(profile).LastWorkspacePage);
        }

        // 2. Restart with saved LastWorkspacePage="status" opens Status on Frame 1 without constructing ArchivePage.
        using (TempDirectory temp = new())
        {
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile");
            Config config = CreateProfileConfig(profile, Path.Combine(root, "downloads"));
            config.LastWorkspacePage = Config.LastWorkspacePageStatus;
            config.SaveConfig(profile);

            await using DesktopSessionHost host = CreateOfflineHost(profile);
            await using MainWindow main = CreateMainWindow(host, root);
            Assert.Equal(MainWindow.WorkspacePage.Status, main.SelectedPage);
            Assert.False(main.HasArchivePageForTests);
            Assert.IsType<StatusPage>(main.FindControl<ContentControl>("StatusPageHost")!.Content);
            await main.StartupTimingRestoreTask.WaitAsync(Deadline);
            Assert.False(main.HasArchivePageForTests);
        }

        // 3. StartInTray with LastWorkspacePage="archive" defers ArchivePage construction until restored.
        using (TempDirectory temp = new())
        {
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile");
            Config config = CreateProfileConfig(profile, Path.Combine(root, "downloads"));
            config.LastWorkspacePage = Config.LastWorkspacePageArchive;
            config.StartInTray = true;
            config.SaveConfig(profile);

            MainWindow.TrayAvailableOverrideForTests = true;
            try
            {
                await using DesktopSessionHost host = CreateOfflineHost(profile);
                await using MainWindow main = CreateMainWindow(host, root);
                Assert.Equal(MainWindow.WorkspacePage.Archive, main.SelectedPage);
                Assert.False(main.HasArchivePageForTests);
                Assert.Null(main.FindControl<ContentControl>("ArchivePageHost")!.Content);
                await main.StartupTimingRestoreTask.WaitAsync(Deadline);
                Assert.False(main.HasArchivePageForTests);
                Assert.Null(main.FindControl<ContentControl>("ArchivePageHost")!.Content);
            }
            finally { MainWindow.TrayAvailableOverrideForTests = null; }
        }
    });

    [Fact]
    public void TrayShowAndQuitWaitUntilTheShellOpens() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        CreateProfileConfig(profile, Path.Combine(root, "downloads")).SaveConfig(profile);

        await using DesktopSessionHost host = CreateOfflineHost(profile);
        await using MainWindow main = CreateMainWindow(host, root);
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo trayField = typeof(MainWindow).GetField("_trayIcon", privateInstance)!;
        if (trayField.GetValue(main) == null)
        {
            // Use the real menu callbacks even when the headless platform has no native tray.
            TrayIcon tray = new();
            trayField.SetValue(main, tray);
            typeof(MainWindow).GetMethod("ConfigureTrayIcon", privateInstance)!.Invoke(main, [tray]);
        }
        var show = Assert.IsType<NativeMenuItem>(typeof(MainWindow).GetField("_trayOpenItem", privateInstance)!.GetValue(main));
        var quit = Assert.IsType<NativeMenuItem>(typeof(MainWindow).GetField("_trayExitItem", privateInstance)!.GetValue(main));
        MethodInfo click = typeof(NativeMenuItem).GetMethods(privateInstance | BindingFlags.Public)
            .Single(method => method.Name.EndsWith("INativeMenuItemExporterEventsImplBridge.RaiseClicked", StringComparison.Ordinal));

        click.Invoke(quit, null);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Assert.Null(main.ShutdownBudgetForTests);
        click.Invoke(show, null);
        Assert.False(main.IsVisible);

        main.Show();
        await main.StartupTimingRestoreTask.WaitAsync(Deadline);
        main.Hide();
        click.Invoke(show, null);
        Assert.True(main.IsVisible);

        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        main.Closed += (_, _) => closed.TrySetResult();
        click.Invoke(quit, null);
        await closed.Task.WaitAsync(Deadline);
        Assert.NotNull(main.ShutdownBudgetForTests);
    });

    [Fact]
    public void HeldStartupOffersAllNonBooruPagesViaFooterMoreAndShortcutsAndPromotesPlaceholdersOnReady() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        Config config = CreateProfileConfig(profile, Path.Combine(root, "downloads"));
        config.FooterPages = ["downloads", "archive", "-media", "-tagging", "-booru", "rules", "sources", "status"];
        config.SaveConfig(profile);

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using DesktopSessionHost host = CreateOfflineHost(profile);
        host.AfterCatalogReadableForTests = async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        };

        await using MainWindow main = CreateMainWindow(host, root);
        try
        {
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await entered.Task.WaitAsync(Deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Assert.Equal(DesktopSessionState.Starting, host.State);
            Assert.True(host.CatalogReadable);
            await host.WaitForEarlyLocalReadsAsync().WaitAsync(Deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(main.FindControl<Button>("AddUrlButton")!.IsEnabled);
            Assert.True(main.FindControl<TextBox>("UrlInput")!.IsEnabled);

            // Footer More button is enabled during Starting even though Media/Tagging are in overflow.
            Button tools = main.FindControl<Button>("ToolsNavigationButton")!;
            Assert.True(tools.IsVisible);
            Assert.True(tools.IsEnabled);

            // Rules is already promoted to RulesPage at CatalogReadable (read-only: IsAvailable=false).
            main.FindControl<Button>("RulesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Rules, main.SelectedPage);
            RulesPage rulesPage = Assert.IsType<RulesPage>(main.FindControl<ContentControl>("RulesPageHost")!.Content);
            Assert.False(rulesPage.IsAvailable);

            // This host has no plugin session. Sources admits navigation while its catalog is still pending.
            main.FindControl<Button>("SourcesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Sources, main.SelectedPage);
            Assert.IsType<StartupPagePlaceholder>(main.FindControl<ContentControl>("SourcesPageHost")!.Content);

            // The chosen Status segment is also available while Starting.
            main.FindControl<Button>("StatusNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Status, main.SelectedPage);
            Assert.True(main.StatisticsSegmentShown);

            // Keyboard shortcut navigates to Media placeholder during Starting.
            ShortcutGesture mediaGesture = Assert.Single(ShortcutService.Current.For("navigation.media").Take(1));
            KeyGesture resolved = mediaGesture.Resolve(ShortcutService.Current.Platform);
            KeyEventArgs press = new()
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Source = main,
                Key = resolved.Key,
                KeyModifiers = resolved.KeyModifiers,
                KeySymbol = mediaGesture.Symbol
            };
            main.RaiseEvent(press);
            Assert.True(press.Handled);
            Assert.Equal(MainWindow.WorkspacePage.Media, main.SelectedPage);
            Assert.IsType<StartupPagePlaceholder>(main.FindControl<ContentControl>("MediaPageHost")!.Content);
            Assert.False(main.HasMediaPageForTests);

            // Releasing startup keeps Media selected and promotes the placeholder to the live MediaPage.
            release.TrySetResult();
            await main.StartupTimingRestoreTask.WaitAsync(Deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Equal(MainWindow.WorkspacePage.Media, main.SelectedPage);
            Assert.True(main.HasMediaPageForTests);
            Assert.IsType<MediaPage>(main.FindControl<ContentControl>("MediaPageHost")!.Content);
        }
        finally { release.TrySetResult(); }
    });

    private static Config CreateProfileConfig(string profile, string downloads) => new()
    {
        DownloadPath = downloads,
        DownloadsPaused = true,
        FirstRunSetupVersion = 1,
        Language = "en",
        SaveUrlsOnExit = false,
        WorkspaceMode = "Advanced",
        AutomaticUpdateChecks = false
    };

    private static DesktopSessionHost CreateOfflineHost(string profile) => new(
        profile,
        [],
        updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"));

    private static MainWindow CreateMainWindow(DesktopSessionHost host, string root) => new(host)
    {
        Width = 1440,
        Height = 900,
        Classes = { MotionPolicy.OffClass },
        ProfileRegistryPath = Path.Combine(root, "profiles.json")
    };
}

[Collection("Localization")]
public sealed class StartupShellLocalizationTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public StartupShellLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void StartupShellTextsExistInEnglishGermanAndAllTenBundledLanguagePacks()
    {
        string[] expectedPacks = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
        string[] keys = StartupShellCatalog.Entries.Select(entry => entry.Key).ToArray();
        Assert.Equal(15, keys.Length);
        Assert.Contains("startup.shell.settings.loading", keys);

        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), key);
            Assert.NotEqual(en, de);
        }
        Assert.Contains("{0}", BuiltInCatalog.English["startup.shell.preparing"], StringComparison.Ordinal);
        Assert.Contains("{0}", BuiltInCatalog.German["startup.shell.preparing"], StringComparison.Ordinal);

        IReadOnlyList<string> bundled = Texts.BundledPackCodes();
        foreach (string code in expectedPacks)
        {
            Assert.Contains(code, bundled);
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            foreach (string key in keys)
            {
                string localized = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(localized), $"{code}: {key}");
                Assert.NotEqual(key, localized);
                Assert.NotEqual(BuiltInCatalog.English[key], localized);
            }
            Assert.Contains("{0}", Texts.T("startup.shell.preparing"), StringComparison.Ordinal);
        }
    }
}
