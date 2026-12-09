using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// Paket 6 ("Settings und Status ab Frame 1, Abgleich-Hinweis"):
// 1. Settings opens while startup is still in Starting: drafts, search (EN/DE), and discard work immediately;
//    Save and immediate-commit actions stay gated with tooltips; dynamic service areas show loading states;
//    late Ready preserves draft values, active category, search text, popup state, and focus, and unlocks Save.
// 2. RecoveryFailed opens Status > Diagnostics with a non-zero Diagnostics badge, StartupError directly visible
//    in DiagnosticsGrid without expanding PlatformGrid, Copy enabled, and DesiredSegment preserved across fallback.
// 3. Global StartupVerificationIndicator shows live phases in the fixed-height title bar and hides immediately at
//    Ready with <= 1 line (0 DIP) vertical layout shift.
internal static class EarlySettingsStatusChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync(MainWindow owner)
    {
        CheckStatusAndVerificationContracts();
        await CheckEarlySettingsAndIndicatorAsync(owner);
        await CheckRecoveryFailedDiagnosticsAsync(owner);
        Console.WriteLine("SMOKE early-settings-status: PASS (early Settings drafts/search/Ready continuity, RecoveryFailed diagnostics truth, global verification indicator)");
    }

    private static void CheckStatusAndVerificationContracts()
    {
        // F2: Statistics & Performance open in Starting and Ready; unavailable in RecoveryFailed/Stopping/Stopped/closing.
        Require(StatusPage.ResolveSegmentAvailability(DesktopSessionState.Starting, closing: false) == (true, true),
            "Statistics and Performance must be available during Starting.");
        Require(StatusPage.ResolveSegmentAvailability(DesktopSessionState.Ready, closing: false) == (true, true),
            "Statistics and Performance must be available during Ready.");
        Require(StatusPage.ResolveSegmentAvailability(DesktopSessionState.RecoveryFailed, closing: false) == (false, false),
            "Statistics and Performance must be unavailable on RecoveryFailed.");
        Require(StatusPage.ResolveSegmentAvailability(DesktopSessionState.Starting, closing: true) == (false, false),
            "Statistics and Performance must be unavailable while closing.");

        // F5: Effective segment falls back to Diagnostics without overwriting desired choice.
        Require(StatusPage.ResolveEffectiveSegment(StatusSegment.Statistics, false, false) == StatusSegment.Diagnostics,
            "Unavailable Statistics must fall back to Diagnostics.");
        Require(StatusPage.ResolveEffectiveSegment(StatusSegment.Performance, false, false) == StatusSegment.Diagnostics,
            "Unavailable Performance must fall back to Diagnostics.");
        Require(StatusPage.ResolveEffectiveSegment(StatusSegment.Performance, true, true) == StatusSegment.Performance,
            "Available Performance must stay selected.");

        // F9: StartupVerificationIndicator phase progression and immediate hide on Ready/closing.
        StartupVerificationSnapshot catalog = StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, false, false, false);
        StartupVerificationSnapshot plugins = StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, true, false, false);
        StartupVerificationSnapshot downloads = StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, true, true, false);
        StartupVerificationSnapshot ready = StartupVerificationIndicator.Resolve(DesktopSessionState.Ready, true, true, false);
        StartupVerificationSnapshot failed = StartupVerificationIndicator.Resolve(DesktopSessionState.RecoveryFailed, false, false, false, "store failure");
        StartupVerificationSnapshot closing = StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, true, false, true);

        Require(catalog.IsVisible && catalog.Phase == StartupVerificationPhase.Catalog && !catalog.IsError, "Expected Catalog phase.");
        Require(plugins.IsVisible && plugins.Phase == StartupVerificationPhase.Plugins && !plugins.IsError, "Expected Plugins phase.");
        Require(downloads.IsVisible && downloads.Phase == StartupVerificationPhase.Downloads && !downloads.IsError, "Expected Downloads phase.");
        Require(!ready.IsVisible && ready.Phase == StartupVerificationPhase.Hidden, "Indicator must hide immediately on Ready.");
        Require(failed.IsVisible && failed.Phase == StartupVerificationPhase.RecoveryFailed && failed.IsError
            && failed.Tooltip.Contains("store failure", StringComparison.Ordinal), "Indicator must report RecoveryFailed error.");
        Require(!closing.IsVisible && closing.Phase == StartupVerificationPhase.Hidden, "Indicator must hide while closing.");

        // F4: DiagnosticsPage startup-phase synthesis and PrimaryProblemCount.
        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask);
        DesktopSessionView startingView = new([], [], [], DesktopSessionState.Starting, null);
        page.UpdateStartupPhase(DesktopSessionState.Starting, catalogReadable: true, pluginsReady: false);
        page.Refresh(startingView, available: false);
        DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
        DiagnosticEntry[] startingRows = grid.ItemsSource!.Cast<DiagnosticEntry>().ToArray();
        Require(startingRows.Any(DiagnosticsPage.IsStartupPhaseEntry), "Starting diagnostics must show the live startup phase row.");
        Require(page.PrimaryProblemCount == 0, "Normal startup phase must not count as a problem.");

        DesktopSessionView readyView = new([], [], [], DesktopSessionState.Ready, null);
        page.UpdateStartupPhase(DesktopSessionState.Ready, catalogReadable: true, pluginsReady: true);
        page.Refresh(readyView, available: true);
        DiagnosticEntry[] readyRows = grid.ItemsSource!.Cast<DiagnosticEntry>().ToArray();
        Require(!readyRows.Any(DiagnosticsPage.IsStartupPhaseEntry), "Startup phase row must disappear cleanly at Ready.");
    }

    private static async Task CheckEarlySettingsAndIndicatorAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("early-settings-status-");
        string previousLanguage = Texts.Language;
        DesktopSessionHost? host = null;
        MainWindow? shell = null;
        Task? startup = null;
        Exception? failure = null;
        StartupPreviewBarrier readable = new();
        using StartupPreviewNoNetwork transport = new();
        try
        {
            Config seed = new()
            {
                DownloadPath = Path.Combine(profile, "Downloads"),
                DownloadsPaused = true,
                AutomaticUpdateChecks = false,
                FirstRunSetupPending = false,
                FirstRunSetupVersion = 1,
                Language = "en",
                WorkspaceMode = "Simple",
                MaxParallelDownloads = 3
            };
            seed.SaveConfig(profile);

            // The account category requires a PluginSession. Supplying providers bypasses it.
            host = new(profile, pluginTransportFactory: () => new HttpClient(transport, disposeHandler: false));
            host.AfterCatalogReadableForTests = readable.HoldAsync;
            shell = new(host);
            shell.Show(owner);
            startup = host.StartAsync();
            await readable.Entered.Task.WaitAsync(Deadline);

            Button settingsButton = C<Button>(shell, "SettingsNavigationButton");
            await Program.WaitUntilAsync(() => settingsButton.IsEnabled
                && shell.StartupVerificationControl is { IsVisible: true, Current.Phase: StartupVerificationPhase.Plugins },
                () => "Settings navigation or the catalog-readable verification phase did not become active during Starting.");
            Require(host.State == DesktopSessionState.Starting && host.CatalogReadable && !host.PluginsReady,
                "Expected held Starting state after CatalogReadable and before PluginsReady.");

            StartupVerificationIndicator indicator = shell.StartupVerificationControl!;
            Require(indicator.Current.Phase == StartupVerificationPhase.Plugins && !indicator.Current.IsError,
                "Unexpected startup indicator phase during held Plugins wait: " + indicator.Current.Phase);

            // Open Settings while still in Starting.
            settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => C<ContentControl>(shell, "SettingsPageHost").IsVisible,
                () => "Settings page did not open during Starting.");

            SettingsEditor editor = shell.SettingsEditor;
            await Program.WaitUntilAsync(() => editor.CanEditDraft && !editor.CanApplySettings,
                () => $"Expected CanEditDraft=true, CanApplySettings=false; got {editor.CanEditDraft}/{editor.CanApplySettings}");
            Require(editor.IsEditable && !editor.CanCommit && !editor.IsAvailable,
                "Early Settings availability split did not keep draft editable while commit stayed gated.");

            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            Button cancel = editor.FindControl<Button>("CancelSettingsButton")!;
            Button themeColors = editor.FindControl<Button>("ThemeColorsButton")!;
            Button mascotLight = editor.FindControl<Button>("MascotLightButton")!;
            Require(!save.IsEnabled && ToolTip.GetShowOnDisabled(save)
                && Equals(ToolTip.GetTip(save), SettingsStatusEarlyCatalog.T("settings.early.savePending")),
                "Save button must stay disabled during Starting with the startup pending tooltip.");
            Require(cancel.IsEnabled, "Discard button must stay enabled during Starting.");
            Require(!themeColors.IsEnabled && !mascotLight.IsEnabled,
                "Immediate-commit Theme/Mascot actions must stay disabled during Starting.");

            // The account category stays visible and localizes the loading state while plugins are pending.
            editor.SelectCategory("settings.booru-accounts");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            ContentControl booruHost = editor.FindControl<ContentControl>("BooruAccountsHost")!;
            const string booruLoadingKey = "settings.early.booruAccountsLoading";
            string englishBooruLoading = SettingsStatusEarlyCatalog.T(booruLoadingKey);
            Require(booruHost.Content is TextBlock { Name: "BooruAccountsLoadingStatus", IsEffectivelyVisible: true } englishLoading
                && englishLoading.Text == englishBooruLoading,
                "Booru accounts category must show the English loading placeholder while plugins are pending.");

            Texts.SetLanguage("de");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(booruHost.Content is TextBlock { Name: "BooruAccountsLoadingStatus", IsEffectivelyVisible: true } germanLoading
                && germanLoading.Text == SettingsStatusEarlyCatalog.T(booruLoadingKey)
                && germanLoading.Text != englishBooruLoading,
                "The visible Booru accounts loading placeholder must switch to German while plugins are pending.");

            // Edit a draft value during Starting and verify EN + DE search without stall/reset.
            editor.SelectCategory("settings.downloads");
            NumericUpDown parallelInput = editor.FindControl<NumericUpDown>("ParallelDownloadsInput")!;
            editor.MaxParallelDownloads = 5;
            parallelInput.Text = "5";
            Require(editor.BusyStatusMessage == SettingsStatusEarlyCatalog.T("settings.early.savePending"),
                "Dirty draft during Starting must explain that save unlocks once verification finishes.");

            SearchBox searchBox = (SearchBox)editor.FindControl<ContentControl>("SettingsSearchHost")!.Content!;
            Border searchPanel = editor.GetLogicalDescendants().OfType<Border>()
                .First(border => border.Name == "SettingsSearchPanel");
            ListBox searchList = editor.GetLogicalDescendants().OfType<ListBox>()
                .First(list => list.Name == "SettingsSearchResults");

            searchBox.Text = "bandwidth";
            searchBox.FlushQuery();
            Require(searchPanel.IsVisible && searchList.ItemCount > 0, "English query in German UI did not find settings during Starting.");

            Texts.SetLanguage("en");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            searchBox.Focus();
            searchBox.Text = "recheck";
            searchBox.FlushQuery();
            Require(searchPanel.IsVisible && searchList.ItemCount > 0 && searchBox.IsKeyboardFocusWithin,
                "Search panel did not list hits or hold focus during Starting.");

            // Measure vertical position before Ready hides the title-bar indicator (layout-shift check).
            ContentControl settingsHost = C<ContentControl>(shell, "SettingsPageHost");
            double topBeforeReady = settingsHost.TranslatePoint(default, shell)?.Y ?? 0;

            // Release startup and verify Ready preserves category, draft, search text, popup state, focus, and unlocks Save.
            readable.Release.TrySetResult();
            await startup.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => host.State == DesktopSessionState.Ready && editor.CanApplySettings && editor.IsAvailable,
                () => "Settings did not unlock when session reached Ready.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Require(shell.SelectedPage == MainWindow.WorkspacePage.Settings && settingsHost.IsVisible,
                "Ready navigated away from Settings.");
            Require(editor.MaxParallelDownloads == 5, "Ready discarded the early Settings draft edit.");
            Require(searchBox.Text == "recheck" && searchPanel.IsVisible && searchBox.IsKeyboardFocusWithin,
                "Ready reset the Settings search query, focus, or closed the open search panel.");
            Require(!indicator.IsVisible && indicator.Current.Phase == StartupVerificationPhase.Hidden,
                "StartupVerificationIndicator did not hide immediately on Ready.");
            double topAfterReady = settingsHost.TranslatePoint(default, shell)?.Y ?? 0;
            Require(Math.Abs(topAfterReady - topBeforeReady) <= 1.0,
                $"Hiding StartupVerificationIndicator caused vertical layout shift: {topBeforeReady:F1} -> {topAfterReady:F1} DIP.");

            Require(save.IsEnabled, "Save button did not unlock after Ready.");
            if (CommandCatalog.ShortcutTooltipDisplay("settings.save") is null)
                Require(ToolTip.GetTip(save) is null, "Save button kept stale pending tooltip after Ready.");

            // Persist the early draft cleanly now that Ready has arrived.
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => !editor.IsBusy && Config.LoadConfig(profile).MaxParallelDownloads == 5,
                () => "Saving the early Settings draft after Ready did not persist MaxParallelDownloads=5.");

            editor.SelectCategory("settings.booru-accounts");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(booruHost.Content is BooruAccountsPanel { IsEffectivelyVisible: true },
                "Booru accounts category must show the account panel when plugins are ready.");
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                try
                {
                    readable.Release.TrySetResult();
                    await CloseFixtureAsync(shell, startup, failure);
                }
                finally
                {
                    try
                    {
                        if (shell != null) await shell.DisposeAsync().AsTask().WaitAsync(Deadline);
                    }
                    finally
                    {
                        if (host != null) await host.DisposeAsync().AsTask().WaitAsync(Deadline);
                    }
                }
            }
            catch (Exception cleanupError) when (failure != null)
            {
                throw new AggregateException(failure, cleanupError);
            }
            finally
            {
                Texts.SetLanguage(previousLanguage);
                owner.Activate();
            }
        }
    }

    private static async Task CheckRecoveryFailedDiagnosticsAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("early-recovery-diagnostics-");
        DesktopSessionHost? host = null;
        MainWindow? shell = null;
        Task? startup = null;
        Exception? failure = null;
        try
        {
            host = new(profile, Array.Empty<IImageBoard>(), (_, _) => new FailedStore());
            shell = new(host);
            shell.Show(owner);
            startup = host.StartAsync();
            await startup.WaitAsync(Deadline);
            Require(host.State == DesktopSessionState.RecoveryFailed, "Expected RecoveryFailed state.");

            Button statusButton = C<Button>(shell, "StatusNavigationButton");
            await Program.WaitUntilAsync(() => statusButton.IsEnabled && shell.StartupVerificationControl is { IsVisible: true },
                () => "Status button or recovery indicator stayed inactive on RecoveryFailed.");

            StartupVerificationIndicator indicator = shell.StartupVerificationControl!;
            Require(indicator.Current.Phase == StartupVerificationPhase.RecoveryFailed
                && indicator.Current.IsError
                && indicator.Classes.Contains("has-problems"),
                "StartupVerificationIndicator did not switch to RecoveryFailed error state.");

            // Open Status requesting Statistics -> falls back to Diagnostics while keeping DesiredSegment=Statistics.
            Require(shell.ShowStatus(StatusSegment.Statistics), "Status could not open on RecoveryFailed.");
            await Program.WaitUntilAsync(() => shell.DiagnosticsSegmentShown, () => "Fallback did not show Diagnostics segment.");
            Require(!shell.StatusPage.StatisticsTab.IsEnabled && !shell.StatusPage.PerformanceTab.IsEnabled,
                "Statistics and Performance must be disabled on RecoveryFailed.");
            Require(shell.StatusPage.DesiredSegment == StatusSegment.Statistics,
                "Forced fallback to Diagnostics overwrote DesiredSegment.");
            Require(shell.StatusPage.DisplayedProblemCount >= 1,
                "Diagnostics badge must be non-zero on RecoveryFailed.");
            Require(AutomationProperties.GetName(shell.StatusPage.DiagnosticsTab) == StatusPage.DiagnosticsHeader(shell.StatusPage.DisplayedProblemCount),
                "Diagnostics tab accessible name does not reflect the startup error problem count.");

            DiagnosticsPage diagnostics = (DiagnosticsPage)shell.DiagnosticsPageHost.Content!;
            Expander platformSection = diagnostics.FindControl<Expander>("DiagnosticPlatformSection")!;
            DataGrid grid = diagnostics.FindControl<DataGrid>("DiagnosticsGrid")!;
            Require(!platformSection.IsExpanded, "Platform section should stay collapsed by default.");

            DiagnosticEntry[] primaryRows = grid.ItemsSource!.Cast<DiagnosticEntry>().ToArray();
            DiagnosticEntry? startupRow = primaryRows.FirstOrDefault(DiagnosticsPage.IsStartupErrorEntry);
            Require(startupRow != null, "StartupError must be visible in DiagnosticsGrid without expanding PlatformGrid.");

            // "Only problems" filter must keep StartupError visible.
            CheckBox problemsOnly = diagnostics.FindControl<CheckBox>("DiagnosticProblemsOnly")!;
            problemsOnly.IsChecked = true;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            DiagnosticEntry[] filteredRows = grid.ItemsSource!.Cast<DiagnosticEntry>().ToArray();
            Require(filteredRows.Any(DiagnosticsPage.IsStartupErrorEntry),
                "StartupError disappeared when 'Only problems' filter was enabled.");

            // Selecting StartupError must enable CopyDiagnosticButton even on RecoveryFailed.
            grid.SelectedItem = filteredRows.First(DiagnosticsPage.IsStartupErrorEntry);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Button copy = diagnostics.FindControl<Button>("CopyDiagnosticButton")!;
            Require(copy.IsEnabled, "CopyDiagnosticButton must be enabled on RecoveryFailed when StartupError is selected.");
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                try { await CloseFixtureAsync(shell, startup, failure); }
                finally
                {
                    try
                    {
                        if (shell != null) await shell.DisposeAsync().AsTask().WaitAsync(Deadline);
                    }
                    finally
                    {
                        if (host != null)
                        {
                            Task disposal = host.DisposeAsync().AsTask();
                            try { await disposal.WaitAsync(Deadline); }
                            catch (AggregateException expected) when (host.IsProfileReleased
                                && expected.InnerExceptions.All(inner => inner.GetType().Name == "FinalWriteUnavailableException")) { }
                        }
                    }
                }
            }
            catch (Exception cleanupError) when (failure != null)
            {
                throw new AggregateException(failure, cleanupError);
            }
            finally { owner.Activate(); }
        }
    }

    private sealed class FailedStore : ISessionStore
    {
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromException<SessionLoadResult>(new IOException("fixture failed restore"));
        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static async Task CloseFixtureAsync(MainWindow? shell, Task? startup, Exception? failure)
    {
        try
        {
            if (startup != null) await startup.WaitAsync(Deadline);
            if (shell != null) await shell.StartupTimingRestoreTask.WaitAsync(Deadline);
        }
        catch (Exception error) when (ReferenceEquals(error, failure)) { }
        finally
        {
            if (shell != null) await CloseAsync(shell);
        }
    }

    private static async Task CloseAsync(MainWindow shell)
    {
        MethodInfo close = typeof(MainWindow).GetMethod("CloseApplicationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await ((Task)close.Invoke(shell, null)!).WaitAsync(Deadline);
        BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
        await Program.WaitUntilAsync(() => shell.SessionHost.State == DesktopSessionState.Stopped && shell.SessionHost.IsProfileReleased
            && !(bool)typeof(MainWindow).GetField("_shutdownRunning", nonPublic)!.GetValue(shell)!,
            () => "host " + shell.SessionHost.State + ", profile released " + shell.SessionHost.IsProfileReleased);
        if (shell.PlatformImpl != null)
        {
            Require((bool)typeof(MainWindow).GetField("_allowClose", nonPublic)!.GetValue(shell)!, "The terminal shell cannot acknowledge its shutdown error.");
            shell.Close();
        }
        await Program.WaitUntilAsync(() => shell.PlatformImpl == null,
            () => "The terminal shell has not closed its window.");
    }

    private static T C<T>(MainWindow window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException("Missing " + name);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
