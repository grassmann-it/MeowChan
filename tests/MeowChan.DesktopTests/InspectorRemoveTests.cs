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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InspectorNamesAndStopsBothSelectedWatches(bool boards) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), DownloadsPaused = true,
                FirstRunSetupVersion = 1, WorkspaceMode = "Advanced", Language = "en"
            }.SaveConfig(profile.Path);
            await using DesktopSessionHost session = new(profile.Path, [new FourChanImageBoard()],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Width = 1440, Height = 800, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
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
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
                    grid.SelectedItem = rows[id];
                    OpenMenu(keyboard: true);
                    MenuItem direct = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.IsVisible && Equals(item.Tag, action));
                    Assert.Empty(direct.Items);
                    Assert.False(priority.IsVisible);
                    if (id == ids[0])
                    {
                        grid.SelectedItem = rows[ids[1]];
                        Assert.False(menu.IsOpen);
                        Assert.False(direct.Command!.CanExecute(direct.CommandParameter));
                    }
                    else
                    {
                        Assert.True(direct.Focus(NavigationMethod.Tab));
                        Press(TopLevel.GetTopLevel(direct)!, Key.Enter, PhysicalKey.Enter);
                        await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && !((ThreadRow)rows[id]).IsHighPriority,
                            "Enter to change the frozen thread to normal priority");
                    }
                }
                grid.SelectedItem = rows[ids[0]];
                grid.SelectedItems.Add(rows[ids[1]]);
            }

            Control removeSelection = OpenRemoveAction(keyboard: true);
            Assert.True(removeSelection.Focus(NavigationMethod.Tab));
            Press(TopLevel.GetTopLevel(removeSelection)!, Key.Enter, PhysicalKey.Enter);
            Window confirmation = Assert.Single(window.OwnedWindows, child => child.IsVisible);
            Assert.Equal("InspectorRemoveConfirm", AutomationProperties.GetAutomationId(confirmation));
            Assert.Equal(3, RemainingIds().Length);
            Press(confirmation, Key.Escape, PhysicalKey.Escape);
            await BooruTestSupport.WaitAsync(() => !confirmation.IsVisible, "closing the confirmation");
            Assert.Equal(3, RemainingIds().Length);

            Click(OpenRemoveAction(keyboard: false));
            grid.SelectedItem = rows[ids[2]];
            ConfirmStopWatching(window);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(3, RemainingIds().Length);
            grid.SelectedItem = rows[ids[0]];
            grid.SelectedItems.Add(rows[ids[1]]);

            Click(OpenRemoveAction(keyboard: false));
            ConfirmStopWatching(window);
            await BooruTestSupport.WaitAsync(() => RemainingIds().Length == 1, "the inspector to stop the selected watches");
            Assert.Equal(new[] { ids[2] }, RemainingIds());

            Control OpenRemoveAction(bool keyboard)
            {
                if (!boards)
                {
                    OpenMenu(keyboard);
                    return AssertRemoveLabel("Stop watching (2)");
                }
                Dispatcher.UIThread.RunJobs();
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
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (keyboard)
                {
                    Assert.True(more.Focus(NavigationMethod.Tab));
                    Press(window, Key.Enter, PhysicalKey.Enter);
                }
                else Click(more);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(menu.IsOpen);
            }

            long[] RemainingIds() => boards ? session.GetView().Boards.Select(row => row.WatchId).ToArray()
                : session.GetView().Threads.Select(row => row.WatchId).ToArray();
        }
    });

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
        TopLevel top = TopLevel.GetTopLevel(control)!;
        Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel top, Key key, PhysicalKey physicalKey)
    {
        top.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        top.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
