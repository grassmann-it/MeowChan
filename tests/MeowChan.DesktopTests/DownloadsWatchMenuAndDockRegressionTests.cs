using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsWatchMenuAndDockRegressionTests
{
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void TheBottomDockFillsTheRestoredClientSlotAndKeepsItsBoundsThroughWatcherChanges(string language) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            const double clientWidth = 904;
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1,
                WorkspaceMode = "Advanced", ShowBooruTools = true, AutomaticUpdateChecks = false,
                ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom, DownloadsInspectorDockWidth = 880,
                WindowWidth = clientWidth, WindowHeight = 850, Language = language
            }.SaveConfig(profile.Path);
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            BooruUiHarness harness = new();
            BooruWatcherView first = BooruUiFixtures.Watcher("w-first", "cat", clock: harness.Clock);
            BooruWatcherView target = BooruUiFixtures.Watcher("w-target", "dog", clock: harness.Clock);
            harness.Watchers.Seed(first, target);
            BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
            BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
            {
                Content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)))
            };
            session.BooruServices = services;
            await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.InRange(window.ClientSize.Width, clientWidth - 1, clientWidth + 1);
            Assert.Equal(language, Texts.Language);

            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            Find<TabControl>("DownloadsTabs").SelectedItem = Find<TabItem>("BooruWatchersTab");
            ListBox list = Find<ListBox>("DownloadsWatcherList");
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "both Watcher rows");
            ContextGestures.Settle(window);
            ContextGestures.KeyStroke(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1)), Key.Enter, PhysicalKey.Enter);
            Button check = Find<Button>("DownloadsWatcherCheck");
            await BooruTestSupport.WaitAsync(() => check.IsEffectivelyVisible && check.IsEffectivelyEnabled, "the active Watcher inspector");
            Assert.Equal(1, list.SelectedIndex);

            Grid body = Find<Grid>("WorkspaceBody");
            Border dock = Find<Border>("WorkspaceInspector");
            Grid inspector = Find<Grid>("InspectorLayout");
            ContextGestures.Settle(window);
            Assert.Same(Find<Grid>("WorkspaceContentGrid"), dock.Parent);
            Assert.Equal(2, Grid.GetRow(dock));
            Assert.InRange(Math.Abs(body.Bounds.Width - dock.Bounds.Width), 0, 1);
            Assert.InRange(Math.Abs(dock.Bounds.Width - inspector.Bounds.Width), 0, 1);
            Assert.Equal(0, Grid.GetRow(Find<Control>("InspectorActionRow")));
            Rect initial = BoundsIn(dock, window);

            BooruWatcherListModel model = session.GetBooruWatcherList(services);
            ContextMenu menu = OpenTargetMenu();
            ICommand oldCheck = Assert.IsAssignableFrom<ICommand>(Item(menu, "watch.check").Command);
            Assert.True(oldCheck.CanExecute(null));
            harness.Watchers.OnList = () => [first, target with { Status = BooruWatcherStatus.Checking, NextCheckAt = null }];
            await model.RefreshAsync();
            Assert.False(oldCheck.CanExecute(null));
            oldCheck.Execute(null);
            Assert.Equal(0, harness.Watchers.Checks);
            await BooruTestSupport.WaitAsync(() => !menu.IsOpen && !check.IsEffectivelyEnabled, "closing the menu at the Checking state");
            AssertDockBounds();

            harness.Watchers.OnList = null;
            await model.RefreshAsync();
            await BooruTestSupport.WaitAsync(() => check.IsEffectivelyEnabled, "the Watcher active again");
            Assert.False(oldCheck.CanExecute(null));
            list.SelectedIndex = 0;
            menu = OpenTargetMenu();
            MenuItem pause = Item(menu, "downloads.watcher.pauseForOneHour");
            ContextGestures.ClickMenuItem(pause, TopLevel.GetTopLevel(pause)!);
            DateTimeOffset deadline = harness.Clock.GetUtcNow().AddHours(1);
            await BooruTestSupport.WaitAsync(() => !menu.IsOpen && harness.Watchers.Snapshot.Any(watcher =>
                watcher.WatcherId == target.WatcherId && watcher.PauseUntilUtc == deadline), "one-hour pause on the pointed-to Watcher");
            Assert.Equal(0, list.SelectedIndex);
            Assert.Null(harness.Watchers.Snapshot.Single(watcher => watcher.WatcherId == first.WatcherId).PauseUntilUtc);
            Assert.Equal(["pause-hour:w-target"], harness.Watchers.Calls.Where(call => call != "list"));
            AssertDockBounds();

            const double setupClientWidth = 1340;
            BooruReviewTestPlatform.Resize(window, setupClientWidth);
            Grid header = Find<Grid>("DownloadsTabsHeaderGrid");
            Button setup = Find<Button>("DownloadsWatcherBrowse");
            ComboBox filter = Find<ComboBox>("DownloadsWatcherFilterPicker");
            CountedPopupOption paused = Assert.Single(filter.Items.OfType<CountedPopupOption>(),
                option => option.Label == Texts.T("downloads.watcher.state.Paused"));
            await BooruTestSupport.WaitAsync(() => paused.Count == "1", "count of paused Watchers before filtering");
            ContextGestures.Settle(window);
            Rect setupAnchor = BoundsIn(setup, header);
            Rect setupInWindow = BoundsIn(setup, window);
            Assert.True(setup.IsEffectivelyVisible && setupAnchor.Width > 0);
            Assert.True(filter.IsEffectivelyVisible);
            Assert.True(BoundsIn(filter, window).Top >= setupInWindow.Bottom);
            filter.SelectedItem = paused;
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 1 && paused.Count == "1", "filter to the paused Watcher");
            ContextGestures.Settle(window);
            Assert.InRange(window.ClientSize.Width, setupClientWidth - 1, setupClientWidth + 1);
            Assert.Equal(setupAnchor, BoundsIn(setup, header));
            Assert.Equal(setupInWindow, BoundsIn(setup, window));

            ContextMenu OpenTargetMenu()
            {
                ContextGestures.Settle(window);
                var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
                ContextGestures.RightClick(row);
                var opened = Assert.IsType<ContextMenu>(row.ContextMenu);
                Assert.True(opened.IsOpen);
                return opened;
            }

            void AssertDockBounds()
            {
                ContextGestures.Settle(window);
                Assert.InRange(window.ClientSize.Width, clientWidth - 1, clientWidth + 1);
                Rect current = BoundsIn(dock, window);
                Assert.InRange(Math.Abs(current.X - initial.X), 0, 1);
                Assert.InRange(Math.Abs(current.Width - initial.Width), 0, 1);
                Assert.InRange(Math.Abs(current.Y - initial.Y), 0, 1);
                Assert.InRange(Math.Abs(current.Height - initial.Height), 0, 1);
            }
        });

    private static MenuItem Item(ContextMenu menu, string id) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);
}
