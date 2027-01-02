using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsInspectorCopyTests
{
    [Fact]
    public void TheNarrowInspectorCopiesBothCompleteValuesFromTheKeyboardAndReportsAtEachField()
    {
        RecordingClipboard clipboard = new();
        Run(async fixture =>
        {
            fixture.Window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            BooruReviewTestPlatform.Resize(fixture.Window, 960);
            fixture.Window.SetRenderScaling(1.5);
            Assert.Equal(1.5, fixture.Window.RenderScaling);
            const string secondUrl = "https://downloads.invalid/a/thread/2";
            string url = "https://downloads.invalid/a/thread/1?value=" + new string('x', 1200) + "%2F%E2%98%83";
            using TempDirectory root = new();
            string folder = Path.Combine(root.Path, string.Concat(Enumerable.Repeat("日本語-e\u0301-🐈-", 35)), "Dateien");
            Assert.False(Directory.Exists(folder));
            DesktopThreadEntry first = Thread(1, url, folder), second = Thread(2, secondUrl);
            fixture.ShowThreads([first, second]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.SelectInspectorTab("InspectorInfoTab");
            fixture.Layout();
            Border panel = fixture.Find<Border>("WorkspaceInspector");
            Button copyUrl = fixture.Find<Button>("InspectorCopyUrlButton");
            Button copyFolder = fixture.Find<Button>("InspectorCopyDirectoryButton");
            TextBlock urlStatus = fixture.Find<TextBlock>("InspectorCopyUrlStatus");
            TextBlock folderStatus = fixture.Find<TextBlock>("InspectorCopyDirectoryStatus");
            Assert.Same(clipboard, fixture.Window.Clipboard);
            Assert.InRange(panel.Bounds.Width, 259, 321);
            foreach (Button button in new[] { copyUrl, copyFolder })
            {
                Point rightEdge = button.TranslatePoint(new Point(button.Bounds.Width, 0), panel)!.Value;
                Assert.InRange(rightEdge.X, button.Bounds.Width, panel.Bounds.Width + 1);
            }
            Assert.Equal(url, ToolTip.GetTip(fixture.Find<SelectableTextBlock>("InspectorUrl")));
            Assert.Equal(folder, ToolTip.GetTip(fixture.Find<SelectableTextBlock>("InspectorDirectory")));
            Assert.True(copyUrl.Focus());
            Press(fixture.Window, Key.Space, PhysicalKey.Space);
            await fixture.WindowField<Task>("_inspectorClipboardWrite");
            Assert.Equal(new[] { url }, clipboard.Writes);
            Assert.Equal("URL copied", urlStatus.Text);
            Assert.True(urlStatus.IsVisible);
            Assert.False(folderStatus.IsVisible);
            Assert.True(copyUrl.IsFocused);

            for (int i = 0; i < 4 && !copyFolder.IsFocused; i++) Press(fixture.Window, Key.Tab, PhysicalKey.Tab);
            Assert.True(copyFolder.IsFocused);
            Press(fixture.Window, Key.Space, PhysicalKey.Space);
            await fixture.WindowField<Task>("_inspectorClipboardWrite");
            Assert.Equal(new[] { url, folder }, clipboard.Writes);
            Assert.Equal(Texts.T("media.copyPath.done"), folderStatus.Text);
            Assert.True(folderStatus.IsVisible);

            clipboard.BeforeWrite = _ => Task.FromException(new InvalidOperationException("Fixture clipboard unavailable."));
            Press(fixture.Window, Key.Space, PhysicalKey.Space);
            await fixture.WindowField<Task>("_inspectorClipboardWrite");
            Assert.Equal(new[] { url, folder }, clipboard.Writes);
            Assert.Equal(Texts.T("ctxmenu.copyFailed"), folderStatus.Text);
            Assert.Contains("workspace-error", folderStatus.Classes);
            Assert.Equal("URL copied", urlStatus.Text);

            TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            clipboard.BeforeWrite = _ => pending.Task;
            Assert.True(copyUrl.Focus());
            Press(fixture.Window, Key.Space, PhysicalKey.Space);
            Task oldWrite = fixture.WindowField<Task>("_inspectorClipboardWrite");
            Assert.False(oldWrite.IsCompleted);
            fixture.Select(2);
            Assert.False(copyFolder.IsEnabled);
            Assert.False(copyFolder.IsEffectivelyVisible);
            Assert.False(fixture.Find<TextBlock>("InspectorDirectoryLabel").IsEffectivelyVisible);
            Assert.False(fixture.Find<SelectableTextBlock>("InspectorDirectory").IsEffectivelyVisible);
            Assert.False(folderStatus.IsVisible);
            pending.SetResult();
            await oldWrite;
            Assert.False(urlStatus.IsVisible);
            clipboard.BeforeWrite = null;
            Assert.True(copyUrl.Focus());
            Press(fixture.Window, Key.Space, PhysicalKey.Space);
            await fixture.WindowField<Task>("_inspectorClipboardWrite");
            Assert.Equal(new[] { url, folder, url, secondUrl }, clipboard.Writes);

            foreach (string language in Texts.BundledPackCodes().Concat(new[] { "de", "en" }))
            {
                Texts.SetLanguage(language);
                fixture.Layout();
                Assert.Equal(language, Texts.Language);
                Assert.Equal(Texts.T("action.copyUrl"), AutomationProperties.GetName(copyUrl));
                Assert.Equal(Texts.T("detail.copyDirectory"), AutomationProperties.GetName(copyFolder));
                Assert.Equal(Texts.T("detail.urlCopied"), urlStatus.Text);
                Point rightEdge = copyUrl.TranslatePoint(new Point(copyUrl.Bounds.Width, 0), panel)!.Value;
                Assert.InRange(rightEdge.X, copyUrl.Bounds.Width, panel.Bounds.Width + 1);
                Assert.False(copyFolder.IsEffectivelyVisible);
            }
            fixture.Select(1);
            foreach (string language in Texts.BundledPackCodes().Concat(new[] { "de", "en" }))
            {
                Texts.SetLanguage(language);
                fixture.Layout();
                Assert.True(copyFolder.IsEffectivelyVisible);
                Point rightEdge = copyFolder.TranslatePoint(new Point(copyFolder.Bounds.Width, 0), panel)!.Value;
                Assert.InRange(rightEdge.X, copyFolder.Bounds.Width, panel.Bounds.Width + 1);
            }
        }, () => AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard));
    }

    [Theory]
    [InlineData(760)]
    [InlineData(960)]
    [InlineData(1440)]
    public void TheBoardInspectorKeepsDirectCopyAndOffersOnlyApplicableMenuActions(int width)
    {
        RecordingClipboard clipboard = new();
        Run(async fixture =>
        {
            const string url = "https://downloads.invalid/a/";
            using TempDirectory folder = new();
            DesktopBoardEntry first = new(3, new(new("offline", "a"), url, "Board A", folder.Path, null, null), "Offline", "/a/");
            DesktopBoardEntry second = new(4, new(new("offline", "b"), "https://downloads.invalid/b/", "Board B", "", null, null), "Offline", "/b/");
            fixture.ShowRows([Thread(1), Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture:known")], [first, second]);
            BooruReviewTestPlatform.Resize(fixture.Window, width);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            fixture.SelectInspectorTab("InspectorPostTab");
            var more = fixture.Find<Button>("InspectorMoreActions");
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            Assert.True(more.IsEffectivelyVisible);
            menu.ShowAt(more);
            MenuItem export = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorHtmlExport");
            MenuItem retry = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRetryMenu");
            Assert.True(export.IsVisible);

            var tabs = fixture.Find<TabControl>("DownloadsTabs");
            tabs.SelectedItem = fixture.Find<TabItem>("BoardsTab");
            var boards = fixture.Find<DataGrid>("BoardsDataGrid");
            var rows = boards.ItemsSource!.Cast<BoardRow>().ToArray();
            boards.SelectedItem = rows.Single(row => row.WatchId == first.WatchId);
            fixture.Layout();
            Assert.True(more.IsEffectivelyVisible);
            Assert.False(menu.IsOpen);
            ContextGestures.Click(fixture.Find<TabItem>("InspectorInfoTab"));
            Assert.Same(fixture.Find<TabItem>("InspectorInfoTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
            menu = fixture.OpenInspectorMenu();
            Assert.False(export.IsVisible);
            Assert.False(retry.IsVisible);
            Assert.True(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton").IsEffectivelyVisible);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.IsVisible
                && item.Name is "InspectorCopyUrlMenu" or "InspectorCopyDirectoryMenu");
            menu.Hide();
            ContextGestures.Settle(fixture.Window);
            Assert.False(menu.IsOpen);

            fixture.Find<Expander>("InspectorInfoSourceFold").IsExpanded = true;
            fixture.Layout();
            foreach (string buttonName in new[] { "InspectorCopyUrlButton", "InspectorCopyDirectoryButton" })
            {
                var copy = fixture.Find<Button>(buttonName);
                Assert.True(copy.IsAttachedToVisualTree() && copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled);
                Assert.True(copy.Focus());
                Press(fixture.Window, Key.Space, PhysicalKey.Space);
                await fixture.WindowField<Task>("_inspectorClipboardWrite");
            }
            Assert.Equal(new[] { url, folder.Path }, clipboard.Writes);

            boards.SelectedItems.Add(rows.Single(row => row.WatchId == second.WatchId));
            fixture.Layout();
            Assert.Equal(2, boards.SelectedItems.Count);
            Assert.False(more.IsEffectivelyVisible);
            Assert.False(fixture.Find<Button>("InspectorCopyUrlButton").IsEffectivelyVisible);
            Button removeSelection = fixture.Find<Button>("InspectorRemoveAction");
            Assert.True(removeSelection.IsEffectivelyVisible && removeSelection.IsEffectivelyEnabled);
            Assert.Equal(CommandCatalog.Label("watch.remove") + " (2)", AutomationProperties.GetName(removeSelection));

            tabs.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
            fixture.Select(1, 2);
            Assert.True(more.IsEffectivelyVisible);
            menu.ShowAt(more);
            Assert.False(export.IsVisible);
            Assert.True(retry.IsVisible);
            menu.Hide();
        }, () => AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard));
    }

    [Fact]
    public void TheInspectorRemovesOnlyTheBoardsChosenAfterSwitchingFromThreads() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), DownloadsPaused = true,
            FirstRunSetupVersion = 1, WorkspaceMode = "Advanced", Language = "en", WindowWidth = 1440
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [new FourChanImageBoard()],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.True(session.IsPaused);

        long thread = Assert.IsType<long>((await session.AddAsync("https://boards.4chan.org/g/thread/101")).WatchId);
        List<long> ids = [];
        foreach (string board in new[] { "g", "a", "v", "fit" })
            ids.Add(Assert.IsType<long>((await session.AddAsync($"https://boards.4chan.org/{board}/")).WatchId));

        DownloadWindowFixture fixture = new(window, session);
        DataGrid boards = fixture.Find<DataGrid>("BoardsDataGrid");
        await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && window.BoardsList.Count == 4
            && window.UrlList.Count == 1, "live thread and board watches");
        fixture.Select(thread);
        if (!fixture.Find<Border>("WorkspaceInspector").IsVisible)
            ContextGestures.Click(fixture.Find<Button>("DetailsToggleButton"));
        MenuFlyout menu = fixture.OpenInspectorMenu();
        fixture.Find<TabControl>("DownloadsTabs").SelectedItem = fixture.Find<TabItem>("BoardsTab");
        Assert.False(menu.IsOpen);
        await BooruTestSupport.WaitAsync(() => boards.IsEffectivelyVisible && boards.CollectionView.Cast<BoardRow>().Count() == 4,
            "boards after switching from threads");
        Dictionary<long, BoardRow> rows = boards.CollectionView.Cast<BoardRow>().ToDictionary(row => row.WatchId);
        boards.SelectedItem = rows[ids[0]];
        fixture.Layout();
        MenuItem remove = Assert.Single(fixture.OpenInspectorMenu().Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton");
        Assert.True(remove.IsEffectivelyVisible && remove.IsEffectivelyEnabled);
        ContextGestures.ClickMenuItem(remove, TopLevel.GetTopLevel(remove)!);
        InspectorRemoveTests.ConfirmStopWatching(window);
        await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && window.BoardsList.Count == 3,
            "removal of the first board");
        Assert.Equal(ids.Skip(1).Order(), session.GetView().Boards.Select(board => board.WatchId).Order());

        boards.SelectedItem = rows[ids[1]];
        boards.SelectedItems.Add(rows[ids[2]]);
        fixture.Layout();
        Button removeSelection = fixture.Find<Button>("InspectorRemoveAction");
        Assert.True(removeSelection.IsEffectivelyVisible && removeSelection.IsEffectivelyEnabled);
        ContextGestures.Click(removeSelection);
        InspectorRemoveTests.ConfirmStopWatching(window);
        await BooruTestSupport.WaitAsync(() => session.GetView().Boards.Count == 1, "removal of the chosen pair of boards");
        Assert.Equal(ids[3], Assert.Single(session.GetView().Boards).WatchId);
        Assert.Equal(thread, Assert.Single(session.GetView().Threads).WatchId);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ListCopyConfirmsOnlyTheDistinctUrlsActuallyWritten(bool filter, bool fail)
    {
        RecordingClipboard clipboard = new();
        Run(async fixture =>
        {
            const string first = "https://downloads.invalid/a/thread/1";
            const string second = "https://downloads.invalid/a/thread/2";
            fixture.ShowThreads([Thread(1, first), Thread(2, second), Thread(3, second)]);
            MainWindow window = fixture.Window;
            BooruReviewTestPlatform.Resize(window, 1920);
            window.SessionHost.Config.DownloadToastLevel = ToastLevel.IncludeSuccesses;
            if (filter)
            {
                window.FocusDownloadSearch();
                fixture.Find<TextBox>("DownloadSearchInput").Text = "Thread 1";
                // The thread slice can finish before boards and selection repair enable commands.
                await BooruComponentDispatcher.WaitUntilAsync(
                    () => !window.SessionRowsApplying && window.VisibleThreads.Count == 1,
                    "the filtered download list to finish publishing");
            }

            TaskCompletionSource<string> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
            clipboard.BeforeWrite = value =>
            {
                started.TrySetResult(value);
                return releaseWrite.Task;
            };
            Button button = fixture.Find<Button>("CopyListUrlsButton");
            TextBlock status = fixture.Find<TextBlock>("CopyListUrlsStatus");
            string expected = filter ? first : first + Environment.NewLine + second;
            int count = filter ? 1 : 2;
            string success = Texts.T("downloads.listUrlsCopied", count);
            string searchSuccess = Texts.T("downloads.resultUrlsCopied", count);
            void AssertNoSuccess()
            {
                Assert.False(status.IsEffectivelyVisible);
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<FeedbackToastContent>(),
                    toast => toast.Message == success || toast.Message == searchSuccess);
            }
            try
            {
                // The new result count changes the button width. Confirm one click
                // on the rendered button before timing the clipboard operation.
                await ContextGestures.ClickStageButtonAsync(window, button);
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
                Assert.Equal(expected, await started.Task.WaitAsync(deadline.Token));
                AssertNoSuccess();
                Assert.Empty(clipboard.Writes);

                if (fail)
                {
                    releaseWrite.SetException(new IOException("Synthetic clipboard failure"));
                    TextBlock error = fixture.Find<TextBlock>("ShellActionError");
                    while (!error.IsEffectivelyVisible || error.Text != Texts.T("clipboard.writeFailed"))
                        await Task.Delay(10, deadline.Token);
                    AssertNoSuccess();
                    Assert.Empty(clipboard.Writes);
                }
                else
                {
                    releaseWrite.SetResult();
                    while (!status.IsEffectivelyVisible) await Task.Delay(10, deadline.Token);
                    Assert.Equal(success, status.Text);
                    Assert.Equal(expected, Assert.Single(clipboard.Writes));
                }
            }
            finally { releaseWrite.TrySetResult(); }
        }, () => AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard));
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private sealed class RecordingClipboard : IClipboard
    {
        internal List<string> Writes { get; } = [];
        internal Func<string, Task>? BeforeWrite { get; set; }

        public async Task SetDataAsync(IAsyncDataTransfer? dataTransfer)
        {
            using IAsyncDataTransfer transfer = dataTransfer!;
            string value = (await transfer.TryGetValueAsync(DataFormat.Text))!;
            if (BeforeWrite is { } beforeWrite) await beforeWrite(value);
            Writes.Add(value);
        }

        public Task<IAsyncDataTransfer?> TryGetDataAsync() => throw new InvalidOperationException("Unexpected read.");
        public Task<IAsyncDataTransfer?> TryGetInProcessDataAsync() => throw new InvalidOperationException("Unexpected read.");
        public Task ClearAsync() => throw new InvalidOperationException("Unexpected clear.");
        public Task FlushAsync() => throw new InvalidOperationException("Unexpected flush.");
    }
}
