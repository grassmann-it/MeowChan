using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorRemoveTests
{
    private static readonly PropertyInfo CanRemove = typeof(MainWindow).GetProperty("CanRemoveFromInspector",
        BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InspectorNamesAndStopsBothSelectedWatches(bool boards) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        await ExerciseAsync();

        async Task ExerciseAsync()
        {
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), DownloadsPaused = true,
                FirstRunSetupVersion = 1, WorkspaceMode = "Advanced", Language = "en"
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.RecordPhase("creating the inspector session");
            DesktopSessionHost session = new(profile.Path, [new FourChanImageBoard()],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            MainWindow? window = null;
            Exception? failure = null;
            try
            {
                BooruComponentDispatcher.RecordPhase("creating the inspector window");
                window = new(session) { Width = 1440, Height = 800, Classes = { MotionPolicy.OffClass } };
                BooruComponentDispatcher.RecordPhase("restoring the inspector session");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                await ExerciseWindowAsync(window, session);
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                try { await DisposeFixtureAsync(window, session); }
                catch (Exception cleanupError) when (failure != null && !ReferenceEquals(failure, cleanupError))
                {
                    throw new AggregateException(failure, cleanupError);
                }
            }
        }

        async Task ExerciseWindowAsync(MainWindow window, DesktopSessionHost session)
        {
            Assert.True(session.IsPaused);
            string[] paths = boards ? ["g/", "a/", "v/"] : ["g/thread/101", "g/thread/102", "g/thread/103"];
            List<long> ids = [];
            foreach (string path in paths)
                ids.Add(Assert.IsType<long>((await session.AddAsync("https://boards.4chan.org/" + path)).WatchId));

            window.FindControl<TabControl>("DownloadsTabs")!.SelectedIndex = boards ? 1 : 0;
            DataGrid grid = window.FindControl<DataGrid>(boards ? "BoardsDataGrid" : "ThreadsDataGrid")!;
            await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && grid.CollectionView.Cast<object>().Count() == 3,
                "all watches shown in Downloads");
            Dictionary<long, object> rows = grid.CollectionView.Cast<object>()
                .ToDictionary(row => boards ? ((BoardRow)row).WatchId : ((ThreadRow)row).WatchId);
            grid.SelectedItem = rows[ids[0]];
            if (!window.FindControl<Border>("WorkspaceInspector")!.IsVisible)
                window.FindControl<Button>("DetailsToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Button more = window.FindControl<Button>("InspectorMoreActions")!;
            MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
            OpenMenu(keyboard: false);
            MenuItem remove = AssertRemoveLabel("Stop watching");

            grid.SelectedItems.Add(rows[ids[1]]);
            Assert.False(menu.IsOpen);
            remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Empty(window.OwnedWindows.Where(child => child.IsVisible));
            Assert.Equal(3, RemainingIds().Length);

            if (!boards)
            {
                Assert.True(await session.SetUserThreadPriorityAsync(ids[1], high: true));
                await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && ((ThreadRow)rows[ids[1]]).IsHighPriority,
                    "the high-priority thread projection");
                OpenMenu(keyboard: true);
                MenuItem priority = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorPriorityMenu");
                Assert.True(priority.IsVisible);
                Assert.Equal(new[] { "priority.menuHigh", "priority.menuNormal" }, priority.Items.Cast<MenuItem>().Select(item => (string)item.Tag!));
                menu.Hide();
                foreach ((long id, string action) in new[] { (ids[0], "priority.menuHigh"), (ids[1], "priority.menuNormal") })
                {
                    SelectOnly(id);
                    OpenMenu(keyboard: true);
                    MenuItem direct = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.IsVisible && Equals(item.Tag, action));
                    Assert.Empty(direct.Items);
                    Assert.False(priority.IsVisible);
                    if (id == ids[0])
                    {
                        SelectOnly(ids[1]);
                        Assert.False(menu.IsOpen);
                        Assert.False(direct.Command!.CanExecute(direct.CommandParameter));
                    }
                    else
                    {
                        Assert.True(direct.Focus(NavigationMethod.Tab));
                        Press(TopLevel.GetTopLevel(direct)!, Key.Enter, PhysicalKey.Enter);
                        await BooruTestSupport.WaitAsync(() => CanRemoveFromInspector()
                            && !window.SessionRowsApplying && !((ThreadRow)rows[id]).IsHighPriority,
                            "Enter to change the frozen thread to normal priority");
                    }
                }
                SelectOnly(ids[0]);
                grid.SelectedItems.Add(rows[ids[1]]);
            }

            Control removeSelection = OpenRemoveAction(keyboard: true);
            Assert.True(removeSelection.Focus(NavigationMethod.Tab));
            Press(TopLevel.GetTopLevel(removeSelection)!, Key.Enter, PhysicalKey.Enter);
            Window confirmation = await WaitForConfirmationAsync();
            Assert.Equal(3, RemainingIds().Length);
            Press(confirmation, Key.Escape, PhysicalKey.Escape);
            await BooruTestSupport.WaitAsync(() => confirmation.PlatformImpl == null && CanRemoveFromInspector(), "closing the confirmation");
            Assert.Equal(3, RemainingIds().Length);

            Click(OpenRemoveAction(keyboard: false));
            confirmation = await WaitForConfirmationAsync();
            SelectOnly(ids[2]);
            ConfirmStopWatching(window);
            await BooruTestSupport.WaitAsync(() => confirmation.PlatformImpl == null && CanRemoveFromInspector(), "closing the stale confirmation");
            Assert.Equal(3, RemainingIds().Length);
            SelectOnly(ids[0]);
            grid.SelectedItems.Add(rows[ids[1]]);

            Click(OpenRemoveAction(keyboard: false));
            await WaitForConfirmationAsync();
            ConfirmStopWatching(window);
            await BooruTestSupport.WaitAsync(() => RemainingIds().Length == 1 && CanRemoveFromInspector(),
                "the inspector to stop the selected watches");
            Assert.Equal(new[] { ids[2] }, RemainingIds());

            bool CanRemoveFromInspector() => (bool)CanRemove.GetValue(window)!;

            void SelectOnly(long id)
            {
                grid.SelectedItems.Clear();
                grid.SelectedItem = rows[id];
                Assert.Same(rows[id], Assert.Single(grid.SelectedItems.Cast<object>()));
            }

            async Task<Window> WaitForConfirmationAsync()
            {
                await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(IsConfirmation), "the stop-watching confirmation");
                Window prompt = Assert.Single(window.OwnedWindows, child => child.IsVisible);
                Assert.Equal("InspectorRemoveConfirm", AutomationProperties.GetAutomationId(prompt));
                return prompt;
            }

            Control OpenRemoveAction(bool keyboard)
            {
                if (!boards)
                {
                    OpenMenu(keyboard);
                    return AssertRemoveLabel("Stop watching (2)");
                }
                BooruComponentDispatcher.DrainJobs(DispatcherPriority.Input);
                window.UpdateLayout();
                Assert.False(more.IsEffectivelyVisible);
                Button action = window.FindControl<Button>("InspectorRemoveAction")!;
                Assert.True(action.IsEffectivelyVisible && action.IsEffectivelyEnabled);
                Assert.Equal("Stop watching (2)", AutomationProperties.GetName(action));
                return action;
            }

            MenuItem AssertRemoveLabel(string expected)
            {
                MenuItem remove = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton");
                Assert.True(remove.IsEffectivelyVisible && remove.IsEffectivelyEnabled);
                Assert.Equal(expected, remove.Header);
                Assert.Equal(expected, AutomationProperties.GetName(remove));
                return remove;
            }

            void OpenMenu(bool keyboard)
            {
                BooruComponentDispatcher.DrainJobs(DispatcherPriority.Input);
                window.UpdateLayout();
                if (keyboard)
                {
                    Assert.True(more.Focus(NavigationMethod.Tab));
                    Press(window, Key.Enter, PhysicalKey.Enter);
                }
                else Click(more);
                BooruComponentDispatcher.DrainJobs(DispatcherPriority.Input);
                window.UpdateLayout();
                Assert.True(menu.IsOpen);
            }

            long[] RemainingIds() => boards ? session.GetView().Boards.Select(row => row.WatchId).ToArray()
                : session.GetView().Threads.Select(row => row.WatchId).ToArray();
        }
    });

    private static async Task DisposeFixtureAsync(MainWindow? window, DesktopSessionHost session)
    {
        try
        {
            if (window == null) return;
            try
            {
                foreach (Window prompt in window.OwnedWindows.Where(IsConfirmation).ToArray()) prompt.Close();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            finally { await window.DisposeAsync(); }
        }
        finally { await session.DisposeAsync(); }
    }

    private static bool IsConfirmation(Window window) => window.IsVisible
        && AutomationProperties.GetAutomationId(window) == "InspectorRemoveConfirm";

    internal static void ConfirmStopWatching(MainWindow window)
    {
        Window confirmation = Assert.Single(window.OwnedWindows, child => child.IsVisible);
        Assert.Equal("InspectorRemoveConfirm", AutomationProperties.GetAutomationId(confirmation));
        Button accept = Assert.Single(confirmation.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "InspectorRemoveConfirm.accept");
        accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Click(Control control)
    {
        TopLevel top = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        if (control is MenuItem item)
        {
            ContextGestures.ClickMenuItem(item, top);
            return;
        }
        Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel top, Key key, PhysicalKey physicalKey)
    {
        top.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        if (top.PlatformImpl != null) top.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
