using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveExportOriginFocusTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void ClosingReturnsToTheWorkItemForDirectAndOverflowedExports(bool results, bool overflow, bool macOS) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: macOS);
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            var thread = RateAndTagWindowFixture.View(media);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);
            ResourceId leadId = thread.Summary.Id with { Thread = "51" };
            if (results)
            {
                var lead = new ArchivedThreadView(thread.Summary with
                {
                    Id = leadId, Url = "https://offline.invalid/thread/51", Title = "Second result"
                }, [new CapturedPost("51", 0, PostFieldPresence.All, Html: "Second result")]);
                await RateAndTagWindowFixture.SeedAsync(profile.Path, lead);
            }
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask,
                _ => { }, (_, _) => Task.FromResult(media.Snapshot))
            {
                IsAvailable = true, ArchiveColumnModePreference = WorkViewSetting.AdvancedName,
                LastExportDirectoryPreference = profile.Path
            };
            Window window = new() { Width = 1920, Height = 840, Content = page };
            string barId = results ? "ArchiveResultActions" : "ReaderToolbar";
            string workViewId = results ? "archive.results.export" : "reader.toolbar.export";
            ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
            ToolbarLayout layout = overflow ? ToolbarLayout.Default : new(ToolbarLabels.Text, [], [new(workViewId, ToolbarPlacement.Bar, true)]);
            try
            {
                ToolbarCustomization.Load(originalLayouts.With(barId, layout).Format());
                page.ApplyToolbarLayouts();
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                if (results) await page.ApplySearchAsync();
                else await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread);
                window.UpdateLayout();

                var bar = Assert.Single(window.GetVisualDescendants().OfType<ActionToolBar>(), item => Id(item) == barId);
                string actionId = results ? "ArchiveResultsExport" : "ExportArchiveButton";
                Button action = Assert.Single(bar.Items.OfType<Button>(), item => Id(item) == actionId);
                Button origin = action;
                if (overflow)
                {
                    Assert.True(ActionToolBar.GetOmitted(action));
                    Button menuHost = Assert.IsType<Button>(page.FindControl<Button>(results ? "ArchivePageMenu" : "ReaderThreadOpen"));
                    origin = menuHost.IsEffectivelyVisible ? menuHost : Assert.IsAssignableFrom<Button>(bar.More);
                }
                else Assert.Contains(bar, action.GetVisualAncestors());
                Assert.True(origin.IsEffectivelyVisible);

                string listId = results ? "ArchiveThreads" : "ArchivePosts";
                var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), item => Id(item) == listId);
                Assert.True(list.ItemCount > 0);
                Control row;
                if (results)
                {
                    var primary = list.Items.OfType<ArchiveThreadRow>().Single(hit => hit.Summary.Id == thread.Summary.Id);
                    var lead = list.Items.OfType<ArchiveThreadRow>().Single(hit => hit.Summary.Id == leadId);
                    list.SelectedItem = primary;
                    await BooruTestSupport.WaitAsync(() => !page.IsBusy, "the primary result preview");
                    window.UpdateLayout();
                    row = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(lead));
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Point point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
                    var toggle = macOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.MouseDown(point, MouseButton.Left, toggle);
                    window.MouseUp(point, MouseButton.Left, toggle);
                    await BooruTestSupport.WaitAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id == leadId,
                        "the added lead result preview");
                    Assert.Same(primary, list.SelectedItem);
                    AssertSelection();
                }
                else
                {
                    list.SelectedItem = list.Items.OfType<ArchivePostRow>().Single(post => post.Id == "44");
                    await BooruTestSupport.WaitAsync(() => !page.IsBusy, "the selected thread preview");
                    window.UpdateLayout();
                    row = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(list.SelectedItem!));
                }
                Assert.True(row.Focus());

                foreach (string close in new[] { "Escape", "ArchiveExportHeaderClose", "ArchiveExportClose" })
                {
                    if (results) await page.OpenExportForAllResultsAsync(origin);
                    else await page.OpenExportForThreadAsync(thread.Summary.Id, origin);
                    Assert.True(page.IsReaderDialogOpen);
                    var destination = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), item => Id(item) == "ArchiveExportDestination");
                    Assert.True(destination.IsKeyboardFocusWithin, $"Expected the export destination, focused {window.FocusManager!.GetFocusedElement()}.");
                    Assert.False(list.IsKeyboardFocusWithin);
                    if (close == "Escape") RateAndTagWindowFixture.Escape(window);
                    else
                    {
                        Button button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), item => Id(item) == close);
                        window.UpdateLayout();
                        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                        Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                        window.MouseDown(point, MouseButton.Left);
                        window.MouseUp(point, MouseButton.Left);
                    }
                    Assert.False(page.IsReaderDialogOpen);
                    Assert.Same(row, window.FocusManager!.GetFocusedElement());
                    Dispatcher.UIThread.RunJobs();
                    Assert.Same(row, window.FocusManager.GetFocusedElement());
                    if (results) AssertSelection();
                }

                void AssertSelection() => Assert.True(new[] { thread.Summary.Id, leadId }.ToHashSet()
                    .SetEquals(list.SelectedItems!.Cast<ArchiveThreadRow>().Select(hit => hit.Summary.Id)));
            }
            finally
            {
                page.EndLifetime();
                window.Close();
                ToolbarCustomization.Load(originalLayouts.Format());
            }
        });

    private static string? Id(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetAutomationId();
}
