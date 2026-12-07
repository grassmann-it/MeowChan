using MeowChan.Desktop.Feedback;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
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
            fixture.CallWindow("OpenInspectorSourceDetails");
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
            menu = fixture.OpenInspectorMenu();
            Assert.False(export.IsVisible);
            Assert.False(retry.IsVisible);
            Assert.True(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton").IsEffectivelyVisible);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.IsVisible
                && item.Name is "InspectorCopyUrlMenu" or "InspectorCopyDirectoryMenu");
            menu.Hide();

            foreach (string buttonName in new[] { "InspectorCopyUrlButton", "InspectorCopyDirectoryButton" })
            {
                var copy = fixture.Find<Button>(buttonName);
                Assert.True(copy.IsEffectivelyVisible && copy.IsEnabled);
                Assert.True(copy.Focus());
                Press(fixture.Window, Key.Space, PhysicalKey.Space);
                await fixture.WindowField<Task>("_inspectorClipboardWrite");
            }
            Assert.Equal(new[] { url, folder.Path }, clipboard.Writes);

            boards.SelectedItems.Add(rows.Single(row => row.WatchId == second.WatchId));
            fixture.Layout();
            Assert.Equal(2, boards.SelectedItems.Count);
            Assert.True(more.IsEffectivelyVisible);
            Assert.False(fixture.Find<Button>("InspectorCopyUrlButton").IsEffectivelyVisible);
            menu.ShowAt(more);
            Assert.Equal("InspectorRemoveButton", Assert.Single(menu.Items.OfType<Control>(), item => item.IsVisible).Name);
            menu.Hide();

            tabs.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
            fixture.Select(1, 2);
            Assert.True(more.IsEffectivelyVisible);
            menu.ShowAt(more);
            Assert.False(export.IsVisible);
            Assert.True(retry.IsVisible);
            menu.Hide();
        }, () => AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard));
    }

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
            window.SessionHost.Config.DownloadToastLevel = ToastLevel.IncludeSuccesses;
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
            if (filter)
            {
                window.FocusDownloadSearch();
                fixture.Find<TextBox>("DownloadSearchInput").Text = "Thread 1";
                while (window.VisibleThreads.Count != 1) await Task.Delay(10, deadline.Token);
            }

            TaskCompletionSource releaseWrite = new();
            clipboard.BeforeWrite = _ => releaseWrite.Task;
            var button = fixture.Find<Button>("CopyListUrlsButton");
            button.Command!.Execute(null);
            fixture.Layout();
            // With a search only the remaining results are copied, and the confirmation says so.
            string success = filter ? Texts.T("downloads.resultUrlsCopied", 1) : Texts.T("downloads.listUrlsCopied", 2);
            bool ShowsSuccess() => window.GetVisualDescendants().OfType<FeedbackToastContent>().Any(toast => toast.Message == success);
            Assert.False(ShowsSuccess());

            if (fail)
            {
                releaseWrite.SetException(new IOException("Synthetic clipboard failure"));
                var error = fixture.Find<TextBlock>("ShellActionError");
                while (error.Text != Texts.T("clipboard.writeFailed")) await Task.Delay(10, deadline.Token);
                Assert.False(ShowsSuccess());
                Assert.Empty(clipboard.Writes);
            }
            else
            {
                releaseWrite.SetResult();
                while (!ShowsSuccess())
                {
                    fixture.Layout();
                    await Task.Delay(10, deadline.Token);
                }
                Assert.Equal(filter ? first : first + Environment.NewLine + second, Assert.Single(clipboard.Writes));
            }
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
