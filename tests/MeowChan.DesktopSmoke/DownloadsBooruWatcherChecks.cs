using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsBooruWatcherChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        BooruUiHarness fixture = new();
        fixture.Watchers.Seed(
            BooruUiFixtures.Watcher("w-first", "landscape", clock: fixture.Clock, baseline: false),
            BooruUiFixtures.Watcher("w-target", "landscape", BooruWatcherStatus.Paused, fixture.Clock),
            BooruUiFixtures.Watcher("w-wait", "flowers", BooruWatcherStatus.Cooldown, fixture.Clock,
                cooldownUntil: fixture.Clock.GetUtcNow().AddMinutes(6), errorCode: "provider-throttled"),
            BooruUiFixtures.Watcher("w-error", "sky", BooruWatcherStatus.Error, fixture.Clock, errorCode: "http-network"));
        var overrideField = typeof(MeowChan.Desktop.DesktopSessionHost).GetField("_booruServicesOverride", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var reconcile = typeof(MainWindow).GetMethod("OnBooruChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalService = (BooruWorkbenchServices?)overrideField.GetValue(window.SessionHost);
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            window.SessionHost.BooruServices = fixture.Services;
            reconcile.Invoke(window, null);
            await WorkViewCaptures.ResizeAsync(window, 1340, 850);
            TabControl tabs = Find<TabControl>("DownloadsTabs");
            DataGrid threads = Find<DataGrid>("ThreadsDataGrid");
            var syntheticThread = SnapshotFixtures.Thread(982000001, "982000001", "Unrelated selected thread", 0, 0, board: "wg");
            await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window, [syntheticThread]);
            threads.SelectedItem = rows.Threads[0];
            TabItem watchersTab = Find<TabItem>("BooruWatchersTab");
            tabs.SelectedItem = watchersTab;
            ListBox watchers = Find<ListBox>("DownloadsWatcherList");
            await Program.WaitUntilAsync(() => watchers.ItemCount == 4);
            Require(!threads.IsEffectivelyVisible && ReferenceEquals(threads.SelectedItem, rows.Threads[0]), "The old thread selection was disturbed on entry.");
            Require(fixture.Watchers.Calls.All(call => call == "list") && fixture.ProviderRequests == 0, "Opening Downloads Watchers started work.");

            SelectFilter("Waiting");
            Require(watchers.ItemCount == 1, "Waiting includes a paused or blocked watcher.");
            watchers.SelectedIndex = 0;
            Require(Find<TextBlock>("DownloadsWatcherReason").Text!.Contains(Texts.T("booru.ui.watcher.createHint")), "The baseline explanation is missing.");
            SelectFilter("Blocked");
            Require(watchers.ItemCount == 2, "Blocked did not include both cooldown and error.");
            watchers.SelectedIndex = 0;
            Require(Find<TextBlock>("DownloadsWatcherTiming").Text!.Contains(Texts.T("downloads.watcher.retryAt", BooruText.Time(fixture.Clock.GetUtcNow().AddMinutes(6)))),
                "The earliest retry was missing or computed from another watch.");
            Require(!Find<Button>("DownloadsWatcherCheck").IsEnabled, "A watcher in cooldown offered to check.");

            SelectFilter("Paused");
            Require(watchers.ItemCount == 1, "Paused did not isolate the second watcher.");
            watchers.SelectedIndex = 0;
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherCheck"));
            await Program.WaitUntilAsync(() => Find<TextBlock>("DownloadsWatcherMessage").Text?.Contains("still paused", StringComparison.Ordinal) == true);
            Require(fixture.Watchers.Calls.Count(call => call == "check:w-target") == 1 && fixture.Watchers.Checks == 1,
                "The explicit check did not target exactly the paused watcher.");
            Require(watchers.ItemCount == 1 && threads.SelectedItems.Count == 1, "The one-time check changed a pause or the thread selection.");
            Control shortcutOrigin = watchers.ContainerFromIndex(0) ?? watchers;
            shortcutOrigin.Focus();
            shortcutOrigin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Count(call => call == "check:w-target") == 2);
            Require(threads.SelectedItem == rows.Threads[0], "The watcher shortcut changed the selected thread.");
            Program.CaptureWindow(window, "smoke-downloads-booru-watchers-wide.png");

            await WorkViewCaptures.ResizeAsync(window, 500, 640);
            Border inspector = Find<Border>("WorkspaceInspector");
            Require(inspector.IsEffectivelyVisible, "The inspector disappeared in a narrow window.");
            SmokeActionClick.Execute(Find<Button>("InspectorCloseButton"));
            await Program.WaitUntilAsync(() => !inspector.IsVisible && watchers.IsKeyboardFocusWithin);
            Require(watchers.SelectedIndex == 0, "Closing details lost the original watcher selection.");
            Program.CaptureWindow(window, "smoke-downloads-booru-watchers-narrow.png");

            Control row = watchers.ContainerFromIndex(0) ?? watchers;
            row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible);
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherOpenBooru"));
            await Program.WaitUntilAsync(() => window.BooruPageForTests is { IsEffectivelyVisible: true }
                && window.FocusManager?.GetFocusedElement() is Border { Name: "BooruWatcher:w-target" });
            Require(ReferenceEquals(window.SessionHost.GetBooruWatcherList(fixture.Services), window.BooruPageForTests!.Model.Watchers),
                "Downloads and the exact Booru destination use different watcher models.");
            Require(fixture.Search.Requests == 0 && fixture.Queue.Loads.Count == 0, "Exact navigation started a search or transfer.");

            SmokeActionClick.Execute(Find<Button>("DownloadsNavigationButton"));
            await Program.WaitUntilAsync(() => watchers.IsEffectivelyVisible && watchers.SelectedItem is not null);
            SelectFilter("All");
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherPause"));
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Contains("resume:w-target")
                && Equals(Find<Button>("DownloadsWatcherPause").Content, Texts.T("booru.ui.watcher.pause")));
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherPause"));
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Contains("pause:w-target")
                && Equals(Find<Button>("DownloadsWatcherPause").Content, Texts.T("booru.ui.watcher.resume")));
            tabs.SelectedItem = Find<TabItem>("ThreadsTab");
            Require(threads.IsEffectivelyVisible && ReferenceEquals(threads.SelectedItem, rows.Threads[0]), "Returning to Threads lost its selection.");
        }
        finally
        {
            Texts.SetLanguage(language);
            window.SessionHost.BooruServices = originalService;
            reconcile.Invoke(window, null);
        }

        T Find<T>(string name) where T : Control => window.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control " + name);
        void SelectFilter(string state)
        {
            var picker = Find<ComboBox>("DownloadsWatcherFilterPicker");
            picker.SelectedItem = picker.Items.Cast<object>().Single(item => item.ToString() == Texts.T("downloads.watcher.state." + state));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
