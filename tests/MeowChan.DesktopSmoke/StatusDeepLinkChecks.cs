using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// Deep links into the Status page (SM5): the Sources page opens Status > Diagnostics with its source filter preset, and the
// recovery route (a session that failed to restore) still reaches the Diagnostics segment while Statistics is unavailable.
// Managed routed input, no network.
internal static class StatusDeepLinkChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await SourcesLeadToTheFilteredDiagnosticsAsync(window);
        MacFindTargetsTheVisibleDiagnostics(window);
        await RecoveryRouteReachesDiagnosticsAsync(window);
        Console.WriteLine("SMOKE status deep links: Sources > Status > Diagnostics with the source filter preset and clearable; recovery route reaches the Diagnostics segment, Statistics falls back to it and the filter deep link works.");
    }

    private static async Task SourcesLeadToTheFilteredDiagnosticsAsync(MainWindow window)
    {
        await PresentationChecks.SwitchModeAsync(window, "Simple");
        try { await SourcesLeadToTheFilteredDiagnosticsInSimpleAsync(window); }
        finally { await PresentationChecks.SwitchModeAsync(window, "Barebones"); }
    }

    private static async Task SourcesLeadToTheFilteredDiagnosticsInSimpleAsync(MainWindow window)
    {
        window.Width = 1000;
        window.Height = 700;
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Sources, () => "page " + window.SelectedPage);
        SourcesPage sources = (SourcesPage)window.FindControl<ContentControl>("SourcesPageHost")!.Content!;
        Button[] actions = [sources.FindControl<Button>("SourcesMoreButton")!, sources.FindControl<Button>("SourcePluginMore")!];
        Button direct = sources.FindControl<Button>("SourceDiagnosticsButton")!;
        TextBlock identityText = sources.FindControl<TextBlock>("SourceIdentity")!;
        static bool Ready(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0;
        await Program.WaitUntilAsync(() =>
        {
            if (sources.IsBusy) return false;
            if (identityText.Text?.Contains("4chan", StringComparison.Ordinal) != true) sources.SelectSource("4chan");
            return identityText.Text?.Contains("4chan", StringComparison.Ordinal) == true
                && (Ready(direct) || actions.Any(Ready));
        },
            () => "The Sources page shows no source identity: heading '" + sources.FindControl<TextBlock>("SourceHeading")!.Text + "'.");
        string identity = identityText.Text ?? string.Empty;
        if (Ready(direct))
            SmokeActionClick.Execute(direct);
        else
        {
            Button more = actions.Single(Ready);
            SmokeActionClick.Execute(more);
            if (!window.DiagnosticsSegmentShown)
            {
                ContextMenu? menu = null;
                await Program.WaitUntilAsync(() =>
                {
                    ContextMenu? pluginActions = sources.PluginManagement.PluginActionMenu;
                    menu = pluginActions is { IsOpen: true } && ReferenceEquals(pluginActions.PlacementTarget, more)
                        ? pluginActions
                        : window.OpenedPopups.Where(popup => ReferenceEquals(popup.PlacementTarget, more))
                            .Select(popup => popup.Child).OfType<ContextMenu>().SingleOrDefault(candidate => candidate.IsOpen);
                    return menu != null;
                }, () => $"Source actions for {identity} did not open on {more.Name}");
                MenuItem diagnostics = menu!.Items.OfType<MenuItem>().Single(item =>
                    Equals(item.Tag, "navigation.diagnostics") || AutomationProperties.GetAutomationId(item) == "navigation.diagnostics");
                Require(diagnostics.IsEffectivelyEnabled, "The Diagnostics entry in the source actions is disabled.");
                SmokeActionClick.Execute(diagnostics);
            }
        }
        await Program.WaitUntilAsync(() => window.DiagnosticsSegmentShown,
            () => "segment " + window.StatusSegmentSelected + " page " + window.SelectedPage + ", sources busy " + sources.IsBusy);
        DiagnosticsPage page = (DiagnosticsPage)window.DiagnosticsPageHost.Content!;
        string? source = page.SourceFilter;
        Require(source != null && identity.Contains(source, StringComparison.Ordinal),
            "The Sources page did not preset the Diagnostics source filter to the source it showed: filter=" + source + " identity=" + identity);
        Require(page.FindControl<ComboBox>("DiagnosticSourceFilter")!.SelectedItem?.ToString() == source,
            "The source box does not show the preset source.");
        // The preset is an ordinary filter: the clear button resets it.
        page.FindControl<Button>("DiagnosticClearFilters")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(page.SourceFilter == null, "The preset source filter cannot be cleared.");
    }

    private static void MacFindTargetsTheVisibleDiagnostics(MainWindow window)
    {
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        ShortcutGesture archiveFind = ShortcutGesture.Parse("Primary+Alt+Shift+R");
        ShortcutBindingsSection changed = original.Set("input.focus-search", [archiveFind])
            .Set("input.focus-diagnostics-search", []);
        MacMenuNode find = MacMenuModel.Build().Single(menu => menu.Id == "edit").Items
            .Single(node => node.TitleKey == "macmenu.find").Items!.Single(node => node.TitleKey == "macmenu.find.entry");
        EffectiveShortcutBindings mac = EffectiveShortcutBindings.Build(changed, ShortcutPlatform.MacOS);
        Require(MacMenuModel.Gesture(mac, find) is { } advertised
            && EffectiveShortcutBindings.Equivalent(advertised, archiveFind, ShortcutPlatform.MacOS)
            && mac.For("diagnostics.retry-selection").Any(gesture =>
                EffectiveShortcutBindings.Equivalent(gesture, archiveFind, ShortcutPlatform.MacOS)),
            "The Mac Find fixture no longer shares a chord with the Diagnostics retry command.");
        Require(window.ShowStatus(StatusSegment.Diagnostics), "Could not open Diagnostics for the Mac Find command.");
        DiagnosticsPage page = (DiagnosticsPage)window.DiagnosticsPageHost.Content!;
        ComboBox source = page.FindControl<ComboBox>("DiagnosticSourceFilter")!;
        TextBox text = page.FindControl<TextBox>("DiagnosticTextFilter")!;
        DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
        var oldRetry = page.RetryMediaAsync;
        var oldCanRetry = page.CanRetryMedia;
        int retries = 0;
        const string failure = "Fixture media failure";
        DesktopThreadEntry thread = SnapshotFixtures.Thread(98110, "123", "Offline Mac Find fixture");
        thread = thread with { Snapshot = thread.Snapshot with
        {
            MediaFailures = new Dictionary<string, FailureInfo> { ["file"] = new(FailureKind.Network, failure) }
        } };
        try
        {
            // Exercise the Mac collision even when this smoke is hosted on Windows or Linux.
            ShortcutService.Publish(changed.Set("diagnostics.retry-selection", [archiveFind]));
            page.RetryMediaAsync = _ =>
            {
                retries++;
                return Task.FromResult(1);
            };
            page.CanRetryMedia = target => target.WatchId == thread.WatchId;
            page.Refresh(new DesktopSessionView([thread], [], [], DesktopSessionState.Ready, null), true);
            grid.SelectedItem = grid.ItemsSource!.Cast<DiagnosticEntry>().Single(entry => entry.Kind == DiagnosticKind.Media);
            window.UpdateLayout();
            Button retry = page.FindControl<Button>("RetryDiagnosticSelectionButton")!;
            Require(retry.IsVisible && retry.IsEffectivelyEnabled && grid.Focus() && grid.IsKeyboardFocusWithin,
                "The smoke fixture lacks a focused diagnosis grid with a retryable selection.");
            window.RunMacMenuNode(find);
            Require(text.IsKeyboardFocusWithin,
                "The Mac Find entry did not focus the visible Diagnostics filter independently of its shortcut.");
            Require(retries == 0, "The Mac Find entry retried the selected diagnosis.");

            // Positive control: routing the colliding chord (rather than the menu command) really retries it.
            Require(grid.Focus() && grid.IsKeyboardFocusWithin, "Could not return focus to the selected diagnosis.");
            KeyGesture chord = archiveFind.Resolve(ShortcutService.Current.Platform);
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = grid, Key = chord.Key,
                KeyModifiers = chord.KeyModifiers, KeySymbol = archiveFind.Symbol };
            grid.RaiseEvent(key);
            Require(key.Handled && retries == 1, "The colliding chord did not retry the selected diagnosis exactly once.");
            retries = 0;

            // The unfixed action also selects all filter text, even if the native popup refuses its focus request.
            text.Text = failure;
            text.CaretIndex = 0;
            text.ClearSelection();
            window.UpdateLayout();
            Require(source.Focus(), "Could not focus the diagnostic source filter.");
            source.IsDropDownOpen = true;
            object? popupFocus = window.FocusManager?.GetFocusedElement();
            Require(source.IsDropDownOpen && !text.IsKeyboardFocusWithin && text.Text == failure
                && text.SelectionStart == text.SelectionEnd,
                "The diagnostic source dropdown did not open with the text filter inactive.");
            window.RunMacMenuNode(find);
            Require(source.IsDropDownOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), popupFocus)
                && !text.IsKeyboardFocusWithin && text.SelectionStart == text.SelectionEnd && retries == 0,
                "The Mac Find entry disturbed the open diagnostic source dropdown or triggered a retry.");
        }
        finally
        {
            source.IsDropDownOpen = false;
            page.FindControl<Button>("DiagnosticClearFilters")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.RetryMediaAsync = oldRetry;
            page.CanRetryMedia = oldCanRetry;
            page.Refresh(window.SessionHost.Projection.View, true);
            ShortcutService.Publish(original);
        }
    }

    private static async Task RecoveryRouteReachesDiagnosticsAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("status-recovery-route-");
        DesktopSessionHost? host = null;
        MainWindow? shell = null;
        try
        {
            await using DesktopSessionHost ownedHost = new(profile, Array.Empty<IImageBoard>(), (_, _) => new FailedStore());
            host = ownedHost;
            await using MainWindow ownedShell = new(host);
            shell = ownedShell;
            shell.Show(owner);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Require(host.State == DesktopSessionState.RecoveryFailed, "The fixture session did not fail to restore: " + host.State);
            Button status = shell.FindControl<Button>("StatusNavigationButton")!;
            await Program.WaitUntilAsync(() => status.IsEnabled, () => "The Status button stays disabled after a failed recovery.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            // The statistics request falls back to the diagnostics segment without a restored session.
            Require(shell.ShowStatus(StatusSegment.Statistics), "The Status page cannot be opened after a failed recovery.");
            await Program.WaitUntilAsync(() => shell.DiagnosticsSegmentShown, () => "segment " + shell.StatusSegmentSelected + " page " + shell.SelectedPage);
            Require(!shell.StatisticsSegmentShown, "Statistics was shown without a restored session.");
            Require(!shell.StatusPage.StatisticsTab.IsEnabled, "The statistics segment is offered without a restored session.");
            // The deep link with a source works on this route too.
            Require(shell.ShowStatus(StatusSegment.Diagnostics, "4chan"), "The filtered diagnostics link failed after a failed recovery.");
            Require(((DiagnosticsPage)shell.DiagnosticsPageHost.Content!).SourceFilter == "4chan",
                "The recovery route did not apply the source filter.");
        }
        finally
        {
            if (shell != null) { await CloseAsync(shell); await shell.DisposeAsync(); }
            if (host != null)
            {
                // The failed restore refuses the final preference writes by contract; the host reports that once more on dispose.
                try { await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (AggregateException expected) when (expected.InnerExceptions.All(inner => inner.GetType().Name == "FinalWriteUnavailableException"))
                { Console.WriteLine("SMOKE status deep links: the failed-restore host reported its refused final preference write on dispose, as designed."); }
            }
            owner.Activate();
        }
    }

    private sealed class FailedStore : ISessionStore
    {
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromException<SessionLoadResult>(new IOException("fixture failed restore"));
        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static async Task CloseAsync(MainWindow shell)
    {
        var close = typeof(MainWindow).GetMethod("CloseApplicationAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await ((Task)close.Invoke(shell, null)!).WaitAsync(TimeSpan.FromSeconds(15));
        // A failed restore intentionally refuses the final preference writes (see StartupPreviewChecks): the shutdown
        // contract then leaves a safely disposed shell for error acknowledgement. Wait for the real stop and release, then
        // acknowledge with a second real Close instead of forcing the lifecycle flags.
        System.Reflection.BindingFlags nonPublic = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        await Program.WaitUntilAsync(() => shell.SessionHost.State == DesktopSessionState.Stopped && shell.SessionHost.IsProfileReleased
            && !(bool)typeof(MainWindow).GetField("_shutdownRunning", nonPublic)!.GetValue(shell)!,
            () => "host " + shell.SessionHost.State + ", profile released " + shell.SessionHost.IsProfileReleased);
        if (shell.IsVisible)
        {
            Require((bool)typeof(MainWindow).GetField("_allowClose", nonPublic)!.GetValue(shell)!, "The terminal shell cannot acknowledge its shutdown error.");
            shell.Close();
        }
        await Program.WaitUntilAsync(() => !shell.IsVisible);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
