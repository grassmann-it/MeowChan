using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderToolbarProgressiveLabelsTests(ITestOutputHelper output)
{
    [Fact]
    public void ReproducesTheSidebarCase() => InReader(1920, "en", sidebar: true, (window, archive, bar) =>
    {
        Snapshot("1920, sidebar open");
        BooruReviewTestPlatform.Resize(window, 1280);
        Snapshot("1280, sidebar open");
        BooruReviewTestPlatform.Resize(window, 1920);
        Snapshot("1920, after resize");
        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false });
        Snapshot("1920, sidebar closed");
        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = true });
        Snapshot("1920, sidebar reopened");

        void Snapshot(string stage)
        {
            WindowClipGuardTests.Layout(window, stage);
            Assert.True(bar.IsEffectivelyVisible && bar.Bounds.Width > 0);
            output.WriteLine($"{stage} | LabelDecisionWidth={bar.LabelDecisionWidth:F2} | SpaceStep={bar.SpaceStep}");
            var widths = bar.GetActionWidths(window.RenderScaling);
            output.WriteLine($"Base need: {bar.StepNeeds[0]:F2}");
            foreach (var (step, index) in bar.Steps.Select((step, index) => (step, index)))
                output.WriteLine($"{index + 1} | {bar.GeneratedItems[step.Item].Name} | {step.Operation} | {bar.StepNeeds[index + 1]:F2}");
            for (int i = 0; i < widths.Length; i++)
            {
                Control item = bar.GeneratedItems[i];
                string host = bar.DirectHost?.Children.Contains(item) == true ? "Direct"
                    : bar.OverflowHost?.Children.Contains(item) == true ? "Popup"
                    : bar.OmittedHost.Children.Contains(item) ? "OmittedHost" : "None";
                output.WriteLine($"{item.Name} | {host} | icon={widths[i].Icon:F2} | text={widths[i].Text:F2}"
                    + $" | desired={item.DesiredSize.Width:F2} | overflow={bar.IsInOverflow(item)}");
            }
        }
    });

    private static void InReader(int width, string language, bool sidebar, Action<MainWindow, ArchivePage, ActionToolBar> exercise) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            try
            {
                await WindowClipGuardTests.WithSeededShellAsync(width, language, async (window, thread, _) =>
                {
                    Find<Button>(window, "ArchiveNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
                    ArchivePage archive = window.ArchivePage;
                    archive.ArchiveLayoutPreference = "List";
                    archive.ArchiveThreadListHiddenPreference = false;
                    ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                    await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                    archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = sidebar });
                    var deadline = TimeSpan.FromSeconds(15);
                    await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread)
                        .WaitAsync(deadline, BooruComponentDispatcher.Cancellation);
                    await archive.MediaLoadTask.WaitAsync(deadline, BooruComponentDispatcher.Cancellation);
                    WindowClipGuardTests.Layout(window);
                    Find<TabControl>(archive, "ArchiveContentTabs").SelectedItem = Find<TabItem>(archive, "ArchivePostsTab");
                    ListBox posts = Find<ListBox>(archive, "ArchivePosts");
                    await BooruTestSupport.WaitAsync(() => posts.Items.Count > 0, "the archived posts");
                    posts.SelectedIndex = 0;
                    Assert.NotNull(posts.SelectedItem);
                    WindowClipGuardTests.Layout(window);
                    exercise(window, archive, Find<ActionToolBar>(archive, "ReaderToolbar"));
                }, withPostLinks: true);
            }
            finally { Texts.SetLanguage(previousLanguage); }
        });

    private static T Find<T>(Control owner, string name) where T : Control =>
        Assert.IsAssignableFrom<T>(owner.FindControl<Control>(name));
}
