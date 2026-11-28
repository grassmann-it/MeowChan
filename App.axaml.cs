using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Semi.Avalonia;
using Ursa.Themes.Semi;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;
using Serilog;
using System;
using System.Globalization;
using System.Linq;
using System.IO;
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
        LinuxVideoPreflight.Begin();
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.harfbuzz")) LinuxHarfBuzzBootstrap.EnsureLoaded();
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.xaml")) AvaloniaXamlLoader.Load(this);
        // TH1: the theme dictionaries come from the runtime palette (no overrides yet, so exactly the XAML colours).
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("startup.app.theme-palette")) MeowChan.Desktop.Theming.ThemeRuntime.Install(this);
        MeowChan.Desktop.Controls.HeadingLevels.Install(Styles);
        ThemeLogo.FollowAllWindows();
        TransientPopupPolicy.Install();
        ApplyControlLanguage();
        Texts.Changed += OnLanguageChanged;
    }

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

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // D1: every window that opens follows the motion policy (class motion-off); the saved setting arrives with the main window.
            MeowChan.Desktop.Motion.MotionPolicy.Install();
            // Esc closes every light-dismiss popup that has no Esc of its own (keyboard-only use, 16.11.2026).
            MeowChan.Desktop.Controls.PopupEscape.Install();
            WindowChrome.LogStartup();
            desktop.Exit += (_, _) => Texts.Changed -= OnLanguageChanged;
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
                else if (GetType() == typeof(App) && SmokeMainWindowFactory is null && NeedsProfileCopyWindow(Config.GetConfigDirectory()))
                {
                    ShowProfileStartup(desktop, Config.GetConfigDirectory());
                }
                else
                {
                    SetMainWindow(desktop, CreateMainWindow());
                }
            }
            catch (Exception exception) { ShowInitializationFailure(desktop, exception); }
            if (desktop.MainWindow is Window window)
                StartupWindowReady?.Invoke(desktop, window, video);
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static bool NeedsProfileCopyWindow(string profile) =>
        ProfileUpgrade.HasPublishedGeneration(profile) || Directory.Exists(profile) && (!File.Exists(Path.Combine(profile, ProfileManifest.FileName))
            || ProfileUpgrade.SnapshotFor(profile) is not null || ProfileSnapshotRequest.HasPending(profile));

    private static void ShowProfileStartup(IClassicDesktopStyleApplicationLifetime desktop, string profile)
    {
        Texts.Initialize();
        Texts.SetLanguage(Texts.ResolveCulture(CultureInfo.CurrentUICulture));
        ProfileCopyWindow progress = new(Texts.T("profile.switch.openName", Path.GetFileName(profile)));
        desktop.MainWindow = progress;
        progress.Opened += async (_, _) =>
        {
            try
            {
                DesktopSessionHost host = await progress.RunAsync((report, token) =>
                    new DesktopSessionHost(profile, admitProfileUpgrade: true, upgradeProgress: report, upgradeCancellation: token),
                    static host => host.DisposeAsync());
                MainWindow main = new(host);
                SetMainWindow(desktop, main);
                main.Show();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                ShowInitializationFailure(desktop, error);
                desktop.MainWindow?.Show();
            }
            finally { progress.Close(); }
        };
    }

    private static void ShowInitializationFailure(IClassicDesktopStyleApplicationLifetime desktop, Exception error)
    {
        Log.Error(error, "Desktop startup failed.");
        string message = error.Message;
        if (error is SettingsRecoveryRequiredException settings)
        {
            Texts.Initialize();
            Texts.SetLanguage(SettingsRecoveryRequiredException.StartupLanguage(settings.SavedLanguage, CultureInfo.CurrentUICulture));
            message = settings.LocalizedMessage();
        }
        else if (error is BoardAdmissionStartupException board)
        {
            Texts.Initialize();
            Texts.SetLanguage(board.SavedLanguage);
            message = board.LocalizedMessage();
        }
        ShowStartupFailure(desktop, new(message));
    }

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
                if (!temporary)
                {
                    ProfileCopyWindow progress = new(Texts.T("profile.switch.openName", Path.GetFileName(profile)), modal: true);
                    _ = progress.ShowDialog(desktop.MainWindow!);
                    try
                    {
                        adopted = await progress.RunAsync((report, token) => new DesktopSessionHost(profile,
                            readOnlyStartupSource: folderSession.Source, admitProfileUpgrade: true, upgradeProgress: report, upgradeCancellation: token),
                            static host => host.DisposeAsync());
                    }
                    finally { progress.Close(); }
                }
                MainWindow main = adopted == null ? CreateMainWindow() : new MainWindow(adopted);
                main.TemporaryFolderSession = temporary;
                SetMainWindow(desktop, main);
                main.Show();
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

    private static void SetMainWindow(IClassicDesktopStyleApplicationLifetime desktop, MainWindow main)
    {
        desktop.MainWindow = main;
        UnhandledErrors.Presenter = main.ShowUnexpectedError;
        main.Closed += (_, _) => UnhandledErrors.Presenter = null;
        if (main.SessionHost.PreUpgradeSnapshot is { } snapshot)
            InstallProfileReturn(main, snapshot);
    }

    private static void InstallProfileReturn(MainWindow main, string snapshot)
    {
        MenuItem action = new();
        AutomationProperties.SetAutomationId(action, "ProfileUpgradeReturnAction");
        void Localize() => action.Header = ProfileUpgradeCatalog.Title + "…";
        Localize();
        EventHandler languageChanged = (_, _) => Dispatcher.UIThread.Post(Localize);
        Texts.Changed += languageChanged;
        main.Closed += (_, _) => Texts.Changed -= languageChanged;

        async Task ShowReturnAsync()
        {
            if (!action.IsEnabled) return;
            action.IsEnabled = false;
            try { await OfferProfileReturnAsync(main, snapshot); }
            finally { action.IsEnabled = true; }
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
            main.Opened += async (_, _) =>
            {
                DialogPrompt.Parts notice = DialogPrompt.Build(ProfileUpgradeCatalog.SourceChangedTitle, ProfileUpgradeCatalog.SourceChangedMessage,
                    ProfileUpgradeCatalog.ShowBackup, ProfileUpgradeCatalog.Continue, danger: false, automationId: "ProfileUpgradeSourceChanged");
                AutomationProperties.SetAutomationId(notice.Cancel, "ProfileUpgradeSourceChanged.continue");
                if (await notice.Window.ShowDialog<bool>(main)) await ShowReturnAsync();
            };
        }
        else if (main.SessionHost.OfferProfileReturnAtStartup)
            main.Opened += async (_, _) => await ShowReturnAsync();
    }

    private static async Task OfferProfileReturnAsync(MainWindow main, string directory)
    {
        try
        {
            ProfileSnapshot snapshot = await Task.Run(() => ProfileSnapshot.Read(directory));
            string savedAt = snapshot.CreatedUtc.ToLocalTime().ToString("g", Texts.Culture);
            string title = ProfileUpgradeCatalog.Title;
            string close = Texts.T("profile.switch.close");
            if (!await DialogPrompt.ConfirmAsync(main, title,
                string.Format(Texts.Culture, ProfileUpgradeCatalog.Return, savedAt, directory), ProfileUpgradeCatalog.Restore, close,
                danger: false, automationId: "ProfileUpgradeReturn")) return;

            var selected = await LocalFolderPicker.PickAsync(main.StorageProvider, Texts.T("profile.new.chooseFolder"));
            if (selected.Path is not { } parent) return;
            string destination = ProfileOpenPolicy.FreeFolder(parent, "MeowChan-1.1.3");
            ProfileCopyWindow progress = new(title, modal: true);
            _ = progress.ShowDialog(main);
            try
            {
                await progress.RunAsync((report, token) =>
                {
                    snapshot.Restore(directory, destination, progress: report, token: token);
                    return true;
                });
            }
            catch (OperationCanceledException) { return; }
            finally { progress.Close(); }
            await CreateProfileRestoreNotice(destination).ShowDialog(main);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning(error, "The profile snapshot was not restored.");
            await CreateProfileRestoreNotice(destination: null).ShowDialog(main);
        }
    }

    internal static Window CreateProfileRestoreNotice(string? destination)
    {
        string close = Texts.T("profile.switch.close");
        return destination is null
            ? DialogPrompt.BuildNotice(ProfileUpgradeCatalog.Failed, Texts.T("profile.status.unexpected"), close, "ProfileUpgradeRestoreFailed")
            : DialogPrompt.BuildNotice(ProfileUpgradeCatalog.Title,
                Texts.T("postFilter.recovery.done") + "\n\n" + Texts.T("settings.profileFolder") + "\n" + destination,
                close, "ProfileUpgradeRestored");
    }

    internal static StartupErrorWindow CreateVideoStartupError(LinuxVideoPreflightResult video)
    {
        // Video preflight runs before the profile opens, so only bundled languages and the OS culture are available.
        Texts.Initialize();
        Texts.SetLanguage(SettingsRecoveryRequiredException.StartupLanguage(null, CultureInfo.CurrentUICulture));
        return new(Texts.T(video.MessageKey));
    }

    private static void ShowStartupFailure(IClassicDesktopStyleApplicationLifetime desktop, StartupErrorWindow error)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        error.Closed += (_, _) => desktop.Shutdown(2);
        desktop.MainWindow = error;
    }
}
