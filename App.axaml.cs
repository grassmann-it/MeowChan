using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Semi.Avalonia;
using Ursa.Themes.Semi;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using Serilog;
using System;
using System.Globalization;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan;

public partial class App : Application
{
    // Test-only injection point used by the source-built offline session fixture. Keeping the
    // actual Application type as App preserves the compiled App.axaml loader.
    internal static Func<MainWindow>? SmokeMainWindowFactory { get; set; }

    internal static Action<IClassicDesktopStyleApplicationLifetime, Window, LinuxVideoPreflightResult?>? StartupWindowReady { get; set; }

    public override void Initialize()
    {
        // Subscribe before constructing the splash or the shell so the first Apple event can be queued.
        if (OperatingSystem.IsMacOS() && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            _macBrowserLinks = new MacBrowserLinkActivation(desktop, activatable);
        LinuxVideoPreflight.Begin();
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.harfbuzz")) LinuxHarfBuzzBootstrap.EnsureLoaded();
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.xaml")) AvaloniaXamlLoader.Load(this);
        // TH1: the theme dictionaries come from the runtime palette (no overrides yet, so exactly the XAML colours).
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.theme-palette")) MeowChan.Desktop.Theming.ThemeRuntime.Install(this);
        MeowChan.Desktop.Controls.HeadingLevels.Install(Styles);
        ThemeLogo.FollowAllWindows();
        MeowChan.Desktop.Controls.WorkspaceFocusInput.Install();
        TransientPopupPolicy.Install();
        ApplyControlLanguage();
        Texts.Changed += OnLanguageChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs args) => ReaderFonts.Apply(this, Texts.Language);

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyControlLanguage();
        else Dispatcher.UIThread.Post(ApplyControlLanguage);
    }

    private void ApplyControlLanguage()
    {
        // Vendor controls require a specific culture they ship themselves; other languages, including the
        // bundled previews, keep the application's English fallback instead of the vendors' Chinese defaults.
        string language = Texts.Culture.TwoLetterISOLanguageName;
        CultureInfo semiCulture = CultureInfo.GetCultureInfo(VendorLocale(language, SemiLocales));
        CultureInfo ursaCulture = CultureInfo.GetCultureInfo(VendorLocale(language, UrsaLocales));
        foreach (Avalonia.Styling.IStyle style in Styles)
        {
            if (style is SemiTheme semi) semi.Locale = semiCulture;
            else if (style is UrsaSemiTheme ursa) ursa.Locale = ursaCulture;
        }
        // The CJK font that answers first follows the UI language (zh-Hans: SC, ja: JP).
        ReaderFonts.Apply(this, Texts.Language);
    }

    // Vendor locales the themes actually ship for the built-in languages and the newer bundled previews
    // (zh-Hans, ja, ko, it, pl, cs); es/fr/ru stay on English vendor strings until their own review.
    // Semi: zh-CN, ja-JP, ko-KR, it-IT, pl-PL (no cs/pt). Ursa: zh-CN, cs-CZ, pl-PL (no ja/ko/it/pt).
    internal static readonly (string Language, string Locale)[] SemiLocales =
        { ("de", "de-DE"), ("zh", "zh-CN"), ("ja", "ja-JP"), ("ko", "ko-KR"), ("it", "it-IT"), ("pl", "pl-PL") };
    internal static readonly (string Language, string Locale)[] UrsaLocales =
        { ("de", "de-DE"), ("zh", "zh-CN"), ("cs", "cs-CZ"), ("pl", "pl-PL") };

    internal static string VendorLocale(string language, (string Language, string Locale)[] locales) =>
        locales.FirstOrDefault(entry => entry.Language == language).Locale ?? "en-US";

    protected virtual MainWindow CreateMainWindow()
    {
        if (SmokeMainWindowFactory is { } factory) return factory();
        return new MainWindow();
    }

    private MacBrowserLinkActivation? _macBrowserLinks;
    internal IBrowserLinkRegistration? BrowserLinks { get; set; }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (GetType() == typeof(App) && SmokeMainWindowFactory is null)
                OpenActions.Start(static () => Task.Run(BooruPlaybackTempDirectory.CleanupOrphans), "booru.playback-temp-cleanup");
            // D1: every window that opens follows the motion policy (class motion-off); the saved setting arrives with the main window.
            MeowChan.Desktop.Motion.MotionPolicy.Install();
            // FX-11: opt-in elevation shadows and focus/hover glow (off by default, suppressed on battery/RDP/high-contrast/fullscreen).
            MeowChan.Desktop.Theming.DesignEffectsPolicy.Install();
            // Esc closes every light-dismiss popup that has no Esc of its own (keyboard-only use, 16.11.2026).
            MeowChan.Desktop.Controls.PopupEscape.Install();
            WindowChrome.LogStartup();
            // Dock clicks restore the same main window after close, minimize or hide to tray.
            IDisposable? reopenSubscription = null;
            desktop.Exit += (_, _) =>
            {
                reopenSubscription?.Dispose();
                Texts.Changed -= OnLanguageChanged;
                ActualThemeVariantChanged -= OnActualThemeVariantChanged;
                MeowChan.Desktop.Theming.ThemeRuntime.ReleaseInstalledFonts();
            };
#pragma warning disable CA2000 // The registered desktop exit handler owns the subscription.
            reopenSubscription = AttachReopenActivation(TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime, desktop);
#pragma warning restore CA2000
            if (PlatformManners.CurrentDesktop == PlatformDesktop.MacOS)
            {
                desktop.ShutdownRequested += OnMacShutdownRequested;
                desktop.Exit += (_, _) => desktop.ShutdownRequested -= OnMacShutdownRequested;
                try { NativeDock.SetMenu(this, CreateMacDockMenu(desktop)); }
                catch (Exception error) { Log.Warning(error, "Could not create the macOS Dock menu."); }
            }
            LinuxVideoPreflightResult? video = null;
            try
            {
                using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.video-preflight")) video = LinuxVideoPreflight.CheckBegun();
                if (!video.Success)
                {
                    Log.Error("Video runtime startup check failed: {Kind}: {Diagnostic}", video.Kind, video.Diagnostic);
                    ShowStartupFailure(desktop, CreateVideoStartupError(video));
                }
                else if (ProfileStartup.FolderSession is { } folderSession)
                {
                    ShowFolderStartup(desktop, folderSession);
                }
                else if (GetType() == typeof(App) && SmokeMainWindowFactory is null)
                    ShowProfileStartup(desktop);
                else
                    SetMainWindow(desktop, CreateMainWindow());
            }
            catch (Exception exception) { ShowInitializationFailure(desktop, exception); }
            if (desktop.MainWindow is Window window)
                StartupWindowReady?.Invoke(desktop, window, video);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ShowProfileStartup(IClassicDesktopStyleApplicationLifetime desktop)
    {
        Texts.Initialize();
        Texts.SetLanguage(Texts.ResolveCulture(CultureInfo.CurrentUICulture));
        DesktopStartup startup = new();
        // Wait for the saved mascot mode before showing artwork in the splash.
        ProfileCopyWindow progress = new("MeowChan", modal: false, openLink: null, mascotMode: Config.MascotModeHidden);
        desktop.MainWindow = progress;
        progress.Opened += async (_, _) =>
        {
            startup.Mark("dialog-opened");
            bool activated = false;
            bool shown = false;
            try
            {
                DesktopSessionHost host = await OpenSessionAtStartupAsync(progress, Config.GetConfigDirectory, startup: startup, applyProcessAppearance: true);
                host.ReadKnownTrashProfiles = DesktopSessionHost.ReadLocalProfileRegistry;
                await ShowPreparedMainWindowAsync(desktop, progress, host, startup, allowStartInTray: true);
                shown = true;
            }
            catch (OperationCanceledException) { ProfileStartup.UrlRequest?.Fail(UrlResult.Canceled); }
            catch (Exception error)
            {
                if (error is IOException macConflict && ProfileLease.IsLockConflict(macConflict) &&
                    (Current as App)?._macBrowserLinks is { HasPending: true } macLinks &&
                    ProfileActivation.ResolveStartupWorkingProfile() is { } macOwner)
                {
                    await macLinks.ForwardAsync(macOwner);
                    activated = true;
                    desktop.Shutdown();
                    return;
                }
                if (error is IOException conflict && ProfileLease.IsLockConflict(conflict) &&
                    ProfileStartup.UrlRequest is { } urls && ProfileActivation.ResolveStartupWorkingProfile() is { } owner)
                {
                    long started = Stopwatch.GetTimestamp();
                    await urls.RunAsync(Task.FromResult<UrlResult?>(null), commands => Task.Run(() =>
                        ProfileActivation.ForwardAsync(owner, commands, Config.ReadProfileUrlLimits(owner), started)));
                    activated = true;
                    desktop.Shutdown();
                    return;
                }
                if (error is IOException io && ProfileLease.IsLockConflict(io) && ProfileStartup.TryActivationOnLockConflict &&
                    ProfileActivation.ResolveStartupWorkingProfile() is { } working && await ProfileActivation.TryActivateAsync(working))
                {
                    activated = true;
                    desktop.Shutdown(0);
                    return;
                }
                ShowInitializationFailure(desktop, error, Texts.Language);
                desktop.MainWindow?.Show();
            }
            finally
            {
                if (!activated) FinishStartup(progress, startup, shown);
            }
        };
    }

    internal static async Task<DesktopSessionHost> OpenSessionAtStartupAsync(ProfileCopyWindow progress,
        Func<string> resolveProfile, Action<string, long>? inspectProgress = null, DesktopStartup? startup = null,
        bool applyProcessAppearance = false)
    {
        var (profile, appearance) = await progress.RunAsync((_, token) =>
        {
            using var elapsed = startup?.Measure("profile-resolve");
            token.ThrowIfCancellationRequested();
            string path = resolveProfile();
            return (path, ReadStartupProfileAppearance(path));
        }, static _ => ValueTask.CompletedTask);
        Texts.SetLanguage(SettingsRecoveryRequiredException.StartupLanguage(appearance.Language, CultureInfo.CurrentUICulture));
        progress.SetMascotMode(appearance.MascotMode);
        if (applyProcessAppearance) ApplyStartupProcessAppearance(profile, appearance);
        progress.SetCheckingTitle(Texts.T("profile.switch.openName", ProfileRegistry.NormalizeName(null, profile)));

        bool needsCopy = await CheckProfileCopyAtStartupAsync(progress, profile, startup);
        using IDisposable? phaseObserver = startup is null ? null : progress.ObserveStartup(startup);
        return await progress.RunAsync((report, token) =>
        {
            Action<string, long>? onProgress = inspectProgress;
            if (needsCopy)
                onProgress = (path, bytes) =>
                {
                    report(path, bytes);
                    inspectProgress?.Invoke(path, bytes);
                };
            return new DesktopSessionHost(profile, admitProfileUpgrade: true, upgradeProgress: onProgress,
                upgradeCancellation: token, acceptBundledPlugins: ProfileStartup.AcceptBundledPlugins, startup: startup);
        }, static host => host.DisposeAsync());
    }

    private static async Task<bool> CheckProfileCopyAtStartupAsync(ProfileCopyWindow progress, string profile, DesktopStartup? startup)
    {
        ProfileUpgrade.StartupWork work = await progress.RunAsync((_, token) =>
        {
            using var elapsed = startup?.Measure("profile-check-copy");
            token.ThrowIfCancellationRequested();
            return ProfileUpgrade.StartupWorkFor(profile);
        }, static _ => ValueTask.CompletedTask);
        switch (work)
        {
            case ProfileUpgrade.StartupWork.Upgrade:
                progress.SetCopyTitle(ProfileUpgradeCatalog.MigratingTitle, ProfileUpgradeCatalog.MigratingStatus);
                break;
            case ProfileUpgrade.StartupWork.Backup:
                progress.SetCopyTitle(Texts.T("profile.backup.startupTitle"), Texts.T("profile.backup.startupStatus"));
                break;
        }
        return work != ProfileUpgrade.StartupWork.Open;
    }

    private static async Task ShowPreparedMainWindowAsync(IClassicDesktopStyleApplicationLifetime desktop,
        ProfileCopyWindow progress, DesktopSessionHost host, DesktopStartup startup, bool allowStartInTray)
    {
        try
        {
            progress.SetMascotMode(host.Config.MascotMode);
            progress.BeginShellHandoff();
            // Let the progress window commit its new text and composited indicator before UI-bound construction.
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
        MainWindow main;
#pragma warning disable CA2000 // SetMainWindow transfers ownership to the desktop lifetime.
        using (startup.Measure("shell-build")) main = new MainWindow(host);
#pragma warning restore CA2000
        // The splash still owns input here. Dispatch clicks queued during the synchronous shell build before showing the shell.
        if (ReferenceEquals(desktop.MainWindow, progress))
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        SetMainWindow(desktop, main);
        EnableProfileActivation(desktop, main);
        StartupUrlRequest? urlRequest = ProfileStartup.UrlRequest;
        MacBrowserLinkActivation? macLinks = (Current as App)?._macBrowserLinks;
        if (urlRequest != null || macLinks is { HasPending: true }) main.EnsureVisibleForStartupDialog();
        else if (allowStartInTray) main.PrepareStartInTray();
        progress.SetStartupPhase("profile.startup.rendering");
        using (startup.Measure("shell-show")) main.Show();
        if (urlRequest != null) OpenActions.Start(() => main.RunStartupUrlsAsync(urlRequest), "profile.activation.startup");
        macLinks?.StartDrain(main);
        await startup.ObserveFirstFrameAsync(main);
    }

    private static void FinishStartup(ProfileCopyWindow progress, DesktopStartup startup, bool shown)
    {
        try
        {
            progress.FinishStartup();
            startup.Mark("dialog-closed");
        }
        finally { startup.ReleaseHandoff(shown); }
    }

    private static StartupAppearance ReadStartupProfileAppearance(string profile)
    {
        try
        {
            string working = ProfileUpgrade.WorkingDirectoryFor(profile);
            ProfileSnapshot.CheckProfileEntry(working);
            return Directory.Exists(working) ? Config.ReadStartupAppearance(working) : StartupAppearance.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            Log.Debug(error, "Could not read startup appearance before opening the profile.");
            return StartupAppearance.Empty;
        }
    }

    private static void ApplyStartupProcessAppearance(string profile, StartupAppearance appearance)
    {
        if (Application.Current is not App app) return;
        bool followSystemAccent = appearance.FollowSystemAccent && !ThemePreference.IsFixedPalette(appearance.Theme);
        bool canApplyOverrides = StartupSplashPresentation.CanPreApplyThemeOverrides(appearance.ThemeOverrides);
        if (canApplyOverrides || followSystemAccent)
            ThemeRuntime.ApplyOverrides(canApplyOverrides ? appearance.ThemeOverrides : ThemeColorOverrides.Empty, followSystemAccent);
        if (appearance.Theme is { } theme)
            app.RequestedThemeVariant = ThemePreference.Variant(theme);
        if (string.Equals(appearance.MascotMode, Config.MascotModeCustom, StringComparison.Ordinal))
        {
            try
            {
                string working = ProfileUpgrade.WorkingDirectoryFor(profile);
                ProfileSnapshot.CheckProfileEntry(working);
                if (Directory.Exists(working)) MascotStore.Bind(working, Config.MascotModeCustom);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                Log.Debug(error, "Could not bind custom mascot before opening the profile.");
            }
        }
    }

    private static void ShowInitializationFailure(IClassicDesktopStyleApplicationLifetime desktop, Exception error, string? startupLanguage = null)
    {
        Log.Error(error, "Desktop startup failed.");
        Texts.Initialize();
        string? language = error switch
        {
            SettingsRecoveryRequiredException settings => settings.SavedLanguage,
            BoardAdmissionStartupException board => board.SavedLanguage,
            _ => startupLanguage
        };
        Texts.SetLanguage(SettingsRecoveryRequiredException.StartupLanguage(language, CultureInfo.CurrentUICulture));
        string? profileDirectory = error is SettingsRecoveryRequiredException recovery ? recovery.ProfileDirectory : null;
        ShowStartupFailure(desktop, new StartupErrorWindow(StartupFailureMessage(error), null, profileDirectory, DesktopLog.Directory));
    }

    internal static string StartupFailureMessage(Exception error) => error switch
    {
        SettingsRecoveryRequiredException settings => settings.LocalizedMessage(),
        BoardAdmissionStartupException board => board.LocalizedMessage(),
        ProfileCopySpaceException space => ProfileCopySpaceMessage(space),
        ProfileLinkedEntryException linked => ProfileUpgradeCatalog.LinkedProfileEntry(linked.Path),
        ProfileDownloadRootUnavailableException downloads => ProfileUpgradeCatalog.DownloadRootUnavailable(downloads.Path),
        IOException io when ProfileLease.IsLockConflict(io) => Texts.T("profile.status.inUse"),
        _ => Texts.T("profile.status.unexpected")
    };

    private static string ProfileCopySpaceMessage(ProfileCopySpaceException error) =>
        Texts.T("profile.copy.insufficientSpace", SizeText.Format(error.RequiredBytes), SizeText.Format(error.AvailableBytes));

    private void ShowFolderStartup(IClassicDesktopStyleApplicationLifetime desktop, StartupFolderSession folderSession)
    {
        Texts.Initialize();
        Texts.SetLanguage(Texts.ResolveCulture(CultureInfo.CurrentUICulture));
        StartupFolderWindow chooser = new(folderSession, async (profile, temporary) =>
        {
            folderSession.SelectedProfile = profile;
            ProfileStartup.MediaFolder = folderSession.Registration;
            DesktopSessionHost? adopted = null;
            try
            {
                if (temporary)
                {
                    MainWindow main = CreateMainWindow();
                    main.TemporaryFolderSession = true;
                    SetMainWindow(desktop, main);
                    main.Show();
                    return;
                }

                DesktopStartup startup = new();
                ProfileCopyWindow progress = new(Texts.T("profile.switch.openName", ProfileRegistry.NormalizeName(null, profile)), modal: true);
                _ = progress.ShowDialog(desktop.MainWindow!);
                startup.Mark("dialog-opened");
                bool shown = false;
                try
                {
                    await CheckProfileCopyAtStartupAsync(progress, profile, startup);
                    using (progress.ObserveStartup(startup))
                    {
                        adopted = await progress.RunAsync((report, token) => new DesktopSessionHost(profile,
                            readOnlyStartupSource: folderSession.Source, admitProfileUpgrade: true, upgradeProgress: report, upgradeCancellation: token,
                            acceptBundledPlugins: ProfileStartup.AcceptBundledPlugins, startup: startup)
                            { ReadKnownTrashProfiles = DesktopSessionHost.ReadLocalProfileRegistry },
                            static host => host.DisposeAsync());
                    }
                    await ShowPreparedMainWindowAsync(desktop, progress, adopted, startup, allowStartInTray: false);
                    shown = true;
                }
                finally { FinishStartup(progress, startup, shown); }
            }
            catch
            {
                folderSession.SelectedProfile = null;
                ProfileStartup.MediaFolder = null;
                if (adopted != null) await adopted.DisposeAsync();
                throw;
            }
        });
        desktop.MainWindow = chooser;
    }

    internal static void SetMainWindow(IClassicDesktopStyleApplicationLifetime desktop, MainWindow main)
    {
        desktop.MainWindow = main;
        UnhandledErrors.Presenter = main.ShowUnexpectedError;
        main.Closed += (_, _) => UnhandledErrors.Presenter = null;
        if (main.SessionHost.PreUpgradeSnapshot is { } snapshot)
            InstallProfileReturn(main, snapshot);
    }

    internal static IDisposable? AttachReopenActivation(IActivatableLifetime? activatable,
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (activatable is null) return null;
        EventHandler<ActivatedEventArgs> handler = (_, args) =>
        {
            if (args.Kind != ActivationKind.Reopen) return;
            if (Dispatcher.UIThread.CheckAccess()) ReopenMainWindow(desktop);
            else Dispatcher.UIThread.Post(() => ReopenMainWindow(desktop));
        };
        activatable.Activated += handler;
        return new ReopenActivationSubscription(activatable, handler);
    }

    internal static bool ReopenMainWindow(IClassicDesktopStyleApplicationLifetime desktop) =>
        desktop.MainWindow is MainWindow main && main.RestoreFromReopen();

    internal static NativeMenu CreateMacDockMenu(IClassicDesktopStyleApplicationLifetime desktop) => new()
    {
        Items = { CommandBindings.CreateNativeMenuItem("app.show",
            () => { if (desktop.MainWindow is MainWindow main) main.RestoreFromReopen(activateVisible: true); },
            shortcut: () => null) }
    };

    internal static void OnMacShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (sender is not IClassicDesktopStyleApplicationLifetime
            { MainWindow: MainWindow { PlatformImpl: not null } main }) return;

        // Avalonia's application menu sends ⌘Q here, including when there is no visible window.
        // Let the window finish its asynchronous confirmations and cleanup before normal lifetime exit.
        e.Cancel = true;
        Dispatcher.UIThread.Post(main.RequestMacQuit);
    }

    internal static void EnableProfileActivation(IClassicDesktopStyleApplicationLifetime desktop, MainWindow main) =>
        main.SessionHost.EnableProfileActivation(async token => await Dispatcher.UIThread.InvokeAsync(
            () => desktop.MainWindow == main && main.RestoreFromReopen(activateVisible: true), DispatcherPriority.Normal, token),
            async (commands, token) => await (await Dispatcher.UIThread.InvokeAsync<Task<UrlResult[]>>(
                () => desktop.MainWindow == main ? main.DispatchUrlCommandsAsync(commands, token)
                    : Task.FromResult(ProfileActivation.Repeat(UrlResult.Unavailable, Math.Max(1, commands.Length))),
                DispatcherPriority.Normal, token)));

    private sealed class ReopenActivationSubscription(IActivatableLifetime activatable, EventHandler<ActivatedEventArgs> handler) : IDisposable
    {
        private IActivatableLifetime? _activatable = activatable;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _activatable, null) is { } lifetime)
                lifetime.Activated -= handler;
        }
    }

    private static void InstallProfileReturn(MainWindow main, string snapshot)
    {
        MenuItem action = new() { Icon = MeowChan.Desktop.Commands.CommandBindings.Icon("plugins.rollback") };
        AutomationProperties.SetAutomationId(action, "ProfileUpgradeReturnAction");
        NativeMenuItem? nativeAction = null;
        nativeAction = main.AddMacProfileReturnAction(ShowReturnAsync);
        void Localize()
        {
            string title = ProfileUpgradeCatalog.Title + "…";
            action.Header = title;
            if (nativeAction != null) nativeAction.Header = title;
        }
        Localize();
        EventHandler languageChanged = (_, _) => Dispatcher.UIThread.Post(Localize);
        Texts.Changed += languageChanged;
        main.Closed += (_, _) => Texts.Changed -= languageChanged;

        async Task ShowReturnAsync()
        {
            if (!action.IsEnabled) return;
            action.IsEnabled = false;
            if (nativeAction != null) nativeAction.IsEnabled = false;
            try { await OfferProfileReturnAsync(main, snapshot); }
            finally
            {
                action.IsEnabled = true;
                if (nativeAction != null) nativeAction.IsEnabled = true;
            }
        }

        if (main.FindControl<MenuItem>("WorkspaceMenuItem") is { } workspaceMenu)
        {
            MenuItem menu = workspaceMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Name == "ProfileMenuItem")
                ?? workspaceMenu;
            menu.Items.Add(action);
        }
        action.Click += async (_, _) => await ShowReturnAsync();
        if (main.SessionHost.LegacyProfileSourceChanged)
        {
            main.Opened += (_, _) => main.StartupProfileDecision = ShowSourceChangedAsync();

            async Task ShowSourceChangedAsync()
            {
                try
                {
                    main.EnsureVisibleForStartupDialog();
                    DialogPrompt.Parts notice = DialogPrompt.Build(ProfileUpgradeCatalog.SourceChangedTitle, ProfileUpgradeCatalog.SourceChangedMessage,
                        ProfileUpgradeCatalog.ShowBackup, ProfileUpgradeCatalog.Continue, danger: false, automationId: "ProfileUpgradeSourceChanged");
                    AutomationProperties.SetAutomationId(notice.Cancel, "ProfileUpgradeSourceChanged.continue");
                    if (await notice.Window.ShowDialog<bool>(main)) await ShowReturnAsync();
                }
                catch (Exception error) when (UnhandledErrors.TryRecover(error, "profile.upgrade.sourceChanged")) { }
            }
        }
    }

    internal static async Task OfferProfileReturnAsync(MainWindow main, string directory)
    {
        try
        {
            ProfileSnapshot snapshot = await Task.Run(() => ProfileSnapshot.Read(directory));
            string savedAt = snapshot.CreatedUtc.ToLocalTime().ToString("g", Texts.Culture);
            string title = ProfileUpgradeCatalog.Title;
            string close = Texts.T("profile.switch.close");
            bool hasBooruTabs = snapshot.Files.Any(file => file.Name.Equals(BooruTabDocument.FileName, StringComparison.OrdinalIgnoreCase));
            if (!await DialogPrompt.ConfirmAsync(main, title,
                ProfileUpgradeCatalog.Return(savedAt, directory, hasBooruTabs), ProfileUpgradeCatalog.Restore, close,
                danger: false, automationId: "ProfileUpgradeReturn")) return;

            while (main.IsVisible)
            {
                var selected = await LocalFolderPicker.PickAsync(main.StorageProvider, Texts.T("profile.new.chooseFolder"));
                if (selected.Path is not { } parent) return;
                string? destination = null;
                string? failure = null;
                bool legacyAccessDenied = false;
                ProfileCopyWindow progress = new(title, modal: true);
                _ = progress.ShowDialog(main);
                try
                {
                    destination = await progress.RunAsync((report, token) =>
                    {
                        string target = ProfileOpenPolicy.FreeFolder(parent, "MeowChan-1.1.3");
                        snapshot.Restore(directory, target, progress: report, token: token, forLegacy113: true);
                        return target;
                    });
                }
                catch (OperationCanceledException) { return; }
                catch (ProfileCopySpaceException error) { failure = ProfileCopySpaceMessage(error); }
                catch (ProfileRestoreOverlapException) { failure = Texts.T("profile.upgrade.restoreOverlap"); }
                catch (ProfileLegacyWriterAccessException)
                {
                    failure = Texts.T("profile.upgrade.restoreLegacyAccess");
                    legacyAccessDenied = true;
                }
                finally { progress.Close(); }
                if (!main.IsVisible) return;
                await CreateProfileRestoreNotice(destination, failure).ShowDialog(main);
                if (destination != null || legacyAccessDenied) return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning(error, "The profile snapshot was not restored.");
            if (main.IsVisible) await CreateProfileRestoreNotice(destination: null).ShowDialog(main);
        }
    }

    internal static Window CreateProfileRestoreNotice(string? destination, string? failureMessage = null)
    {
        string close = Texts.T("profile.switch.close");
        return destination is null
            ? DialogPrompt.BuildNotice(ProfileUpgradeCatalog.Failed, failureMessage ?? Texts.T("profile.status.unexpected"), close, "ProfileUpgradeRestoreFailed")
            : DialogPrompt.BuildNotice(ProfileUpgradeCatalog.Title,
                Texts.T("postFilter.recovery.done") + "\n\n" + Texts.T("settings.profileFolder") + "\n" + destination
                    + "\n\n" + Texts.T("profile.upgrade.restoreLaunch"),
                close, "ProfileUpgradeRestored", selectable: true);
    }

    internal static StartupErrorWindow CreateVideoStartupError(LinuxVideoPreflightResult video)
    {
        // Video preflight runs before the profile opens, so only bundled languages and the OS culture are available.
        Texts.Initialize();
        Texts.SetLanguage(SettingsRecoveryRequiredException.StartupLanguage(null, CultureInfo.CurrentUICulture));
        return new StartupErrorWindow(Texts.T(video.MessageKey), null, null, DesktopLog.Directory);
    }

    private static void ShowStartupFailure(IClassicDesktopStyleApplicationLifetime desktop, StartupErrorWindow error)
    {
        ProfileStartup.UrlRequest?.Fail(UrlResult.StartupFailed);
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        error.Closed += (_, _) => desktop.Shutdown(2);
        desktop.MainWindow = error;
    }
}
