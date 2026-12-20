using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Localization;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderToolbarProgressiveLabelsTests(ITestOutputHelper output)
{
    [Fact]
    public void ResizingAndReopeningTheSidebarRestoresTheReaderProjection() => InReader(1920, "en", sidebar: true, (window, archive, bar) =>
    {
        Snapshot("1920, sidebar open");
        var initial = Projection(bar);
        int step = bar.SpaceStep;
        BooruReviewTestPlatform.Resize(window, 1280);
        Snapshot("1280, sidebar open");
        BooruReviewTestPlatform.Resize(window, 1920);
        Snapshot("1920, after resize");
        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false, WideSidebarAutoOpen = false });
        Snapshot("1920, sidebar closed");
        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = true });
        Snapshot("1920, sidebar reopened");
        Assert.Equal(step, bar.SpaceStep);
        Assert.Equal(initial, Projection(bar));

        void Snapshot(string stage)
        {
            WindowClipGuardTests.Layout(window, stage);
            Assert.True(bar.IsEffectivelyVisible && bar.Bounds.Width > 0);
            CheckProjection(window, bar);
            output.WriteLine($"{stage} | LabelDecisionWidth={bar.LabelDecisionWidth:F2} | LabelBudget={bar.LabelBudget:F2}"
                + $" | SpaceStep={bar.SpaceStep} | UnusedWidth={bar.UnusedWidth:F2}");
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

    [Theory]
    [InlineData(1380)]
    [InlineData(1920)]
    public void LargeReaderOffersCopyWithoutTheArchiveOpener(int width) =>
        InReader(width, "en", sidebar: false, (window, archive, bar) =>
        {
            ContextGestures.Click(Find<Button>(archive, "ArchiveReadPosts"));
            BooruComponentDispatcher.WaitUntil(() => archive.IsLargeReader && !archive.IsBusy, "large reader reload");
            BooruComponentDispatcher.Wait(archive.MediaLoadTask);
            WindowClipGuardTests.Layout(window);
            Assert.False(Find<Button>(archive, "ArchivePostLinkOpen").IsVisible);
            Button copy = Find<Button>(archive, "ReaderCopyPostLink");
            Assert.True(copy.IsEffectivelyVisible && copy.IsEnabled);
            Assert.Contains(copy, bar.DirectHost!.Children);
            Assert.False(bar.IsInOverflow(copy));
            Assert.True(HasLabel(copy));
        });

    public static IEnumerable<object[]> Viewports()
    {
        foreach (string language in new[] { "en", "de", "ru" })
        foreach (bool sidebar in new[] { false, true })
        foreach (int width in new[] { 640, 950, 1280, 1600, 1920 })
            yield return [width, language, sidebar];
    }

    [Theory]
    [MemberData(nameof(Viewports))]
    public void TheReaderFitsProgressiveLabelsAtWorkspaceWidths(int width, string language, bool sidebar) =>
        InReader(width, language, sidebar, (window, archive, bar) =>
        {
            Assert.Equal(width, window.ClientSize.Width, precision: 1);
            Assert.Equal(language, Texts.Language);
            Assert.Equal(sidebar, archive.ReaderMedia.Sidebar);
            if (width == 1920) Assert.Equal(sidebar, archive.IsMediaSidebarShown);
            CheckProjection(window, bar);

            if (width == 1920)
            {
                ContextGestures.CommitRender(window);
                int wideStep = bar.SpaceStep;
                foreach (string name in new[] { "ArchiveReadPosts", "ArchiveOpenGallery", "ReaderThreadOpen", "ReaderSettingsOpen" })
                    Assert.True(HasLabel(Find<Button>(archive, name)), name);
                Assert.Contains(Find<Button>(archive, "ArchivePostLinkOpen"), bar.DirectHost!.Children);

                // Returning labels need extra room. Compare two returns from the
                // same narrow layout, keeping the initial wide step as the baseline.
                var initial = Projection(bar);
                ReturnToWide();
                var wideProjection = Projection(bar);
                Assert.Equal(initial.Select(item => (item.Item, item.Inline)),
                    wideProjection.Select(item => (item.Item, item.Inline)));
                ReturnToWide();

                void ReturnToWide()
                {
                    BooruReviewTestPlatform.Resize(window, 950);
                    WindowClipGuardTests.Layout(window);
                    CheckProjection(window, bar);
                    BooruReviewTestPlatform.Resize(window, 1920);
                    WindowClipGuardTests.Layout(window);
                    ContextGestures.CommitRender(window);
                    CheckProjection(window, bar);
                    Assert.Equal(wideStep, bar.SpaceStep);
                }

                Assert.Collection(Projection(bar), wideProjection.Select(expected =>
                    (Action<(Control Item, bool Inline, bool Labelled)>)(actual =>
                    {
                        Assert.Same(expected.Item, actual.Item);
                        Assert.True(expected.Inline == actual.Inline && expected.Labelled == actual.Labelled,
                            $"{actual.Item.Name}: expected inline={expected.Inline}, label={expected.Labelled}, "
                            + $"actual inline={actual.Inline}, label={actual.Labelled}, slot={bar.LabelDecisionWidth}.");
                    })).ToArray());
            }

            // Offer the same toolbar controls the history and return states use.
            Button back = Find<Button>(archive, "ArchiveHistoryBack");
            Button forward = Find<Button>(archive, "ArchiveHistoryForward");
            Button unread = Find<Button>(archive, "ReaderUnreadReturn");
            Button skip = Find<Button>(archive, "ReaderSkipUnavailableGroupMember");
            CommandBindings.Apply(skip, "reader.skip-unavailable-group-member");
            back.IsVisible = forward.IsVisible = unread.IsVisible = skip.IsVisible = true;
            WindowClipGuardTests.Layout(window);
            CheckProjection(window, bar);
            Assert.All(new[] { unread, skip }, action => Assert.Contains(action, bar.DirectHost!.Children));
            if (width == 1920)
                Assert.All(new[] { back, forward }, action => Assert.True(bar.DirectHost!.Children.Contains(action),
                    $"{action.Name} missing at {bar.LabelDecisionWidth} DIP, step {bar.SpaceStep}, budget {bar.LabelBudget}. "
                    + string.Join(", ", bar.Steps.Select((s, i) => $"{bar.GeneratedItems[s.Item].Name} {s.Operation} {bar.StepNeeds[i + 1]}"))));
        });

    [Fact]
    public void AnActiveReaderFilterMarksThePostFilterButton() => InReader(1920, "en", sidebar: false, (window, archive, bar) =>
    {
        archive.ReaderView.HideMedia = true;
        WindowClipGuardTests.Layout(window);
        Assert.True(bar.SetLabelLayout(ToolbarLayout.Default with { Labels = ToolbarLabels.Icons }));
        WindowClipGuardTests.Layout(window);
        Button filter = Find<Button>(archive, "ReaderPostFiltersOpen");
        Assert.True(filter.Classes.Contains("popup-open"));
        Assert.Contains(Texts.T("reader.settings.active"), Assert.IsType<string>(ToolTip.GetTip(filter)));
        Assert.False(Find<Button>(archive, "ReaderSettingsOpen").Classes.Contains("popup-open"));
    });

    private static void CheckProjection(Window window, ActionToolBar bar)
    {
        ActionToolBarPanel direct = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
        Panel menu = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
        Control[] shown = direct.Children.Where(item => item.IsEffectivelyVisible).ToArray();
        Assert.NotEmpty(shown);
        Assert.InRange(bar.LabelDecisionWidth, direct.Bounds.Width - 0.5, direct.Bounds.Width + 0.5);
        Assert.True(bar.UnusedWidth >= -ActionToolBarPanel.SlotTolerance,
            $"{Texts.Language}: {bar.ProjectedActionWidth:F2} DIP occupied in {direct.Bounds.Width:F2} DIP, "
            + $"step {bar.SpaceStep}/{bar.Steps.Count}, More={bar.More!.IsVisible}. "
            + string.Join(", ", shown.Select(item => $"{item.Name}={item.DesiredSize.Width:F2}")));
        Assert.Equal(menu.Children.Count(item => item.IsVisible), bar.OverflowCount);
        Assert.All(bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)), item =>
        {
            Assert.NotEqual(shown.Contains(item), bar.IsInOverflow(item));
            Assert.False(shown.Contains(item) && menu.Children.Contains(item));
        });
        Assert.All(shown, item => Assert.InRange(item.Bounds.Right, 0, direct.Bounds.Width + 0.5));

        Control[] faces = shown.Where(HasLabel).ToArray();
        string[] main = ["reader.toolbar.read", "reader.toolbar.gallery"];
        string[] returns = ["reader.toolbar.unread-return", "reader.toolbar.skip-unavailable", "reader.toolbar.gallery-return", "reader.toolbar.media-return"];
        string[] history = ["reader.toolbar.history-back", "reader.toolbar.history-forward"];
        Assert.All(shown.Where(item => main.Contains(WorkViewElement.GetId(item))),
            item => Assert.True(HasLabel(item), item.Name));
        if (shown.Any(item => history.Contains(WorkViewElement.GetId(item))))
            Assert.All(shown.Where(item => returns.Contains(WorkViewElement.GetId(item))), item => Assert.True(HasLabel(item), item.Name));

        var visibleButtons = shown.OfType<Button>().Concat(shown.OfType<SidebarToggleGroup>()
            .SelectMany(group => group.Children.OfType<Button>()).Where(button => button.IsEffectivelyVisible));
        var duplicate = visibleButtons.Where(button => !HasLabel(button))
            .Select(button => (Button: button, Glyph: GlyphOf(button)))
            .Where(item => item.Glyph != null).GroupBy(item => item.Glyph)
            .Where(group => group.Count() > 1 && !group.All(item => history.Contains(WorkViewElement.GetId(item.Button))));
        Assert.Empty(duplicate);

        Control postLink = Assert.Single(bar.GeneratedItems, item => item.Name == "ArchivePostLinkOpen");
        Control copy = Assert.Single(bar.GeneratedItems, item => item.Name == "ReaderCopyPostLink");
        if (shown.Contains(copy)) Assert.Contains(postLink, faces);

        var widths = bar.GetActionWidths(window.RenderScaling);
        // Only labels in the current phase are eligible to use its remaining room.
        for (int i = bar.SpaceStep; bar.CanBackfillStep(i); i++)
        {
            var step = bar.Steps[i];
            if (step.Operation != ToolbarSpaceOperation.Label) continue;
            Control item = bar.GeneratedItems[step.Item];
            if (!shown.Contains(item) || HasLabel(item)) continue;
            double cost = widths[step.Item].Text - widths[step.Item].Icon;
            Assert.True(bar.UnusedWidth < cost + ToolbarLabelTiers.LabelReturnRoom + ActionToolBarPanel.SlotTolerance,
                $"{item.Name}: {bar.UnusedWidth:F2} DIP left, label costs {cost:F2} DIP");
        }
    }

    private static string? GlyphOf(Button button)
    {
        object? icon = button.Content is IconLabel face ? face.Icon : button.Content;
        return IconButtons.KeyOf(button) ?? WorkspaceIcons.KeyOf(icon)
            ?? (icon is Control control ? MenuIcons.KeyOf(control) : null);
    }

    private static (Control Item, bool Inline, bool Labelled)[] Projection(ActionToolBar bar) =>
        bar.GeneratedItems.Select(item =>
        {
            bool inline = bar.DirectHost!.Children.Contains(item);
            return (item, inline, inline && HasLabel(item));
        }).ToArray();

    internal static bool HasLabel(Control item) => item.GetVisualDescendants().OfType<TextBlock>()
        .Any(label => label.IsEffectivelyVisible && label.Opacity > 0 && label.Bounds.Width > 0 && !string.IsNullOrWhiteSpace(label.Text));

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
                    archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = sidebar, SidebarAlways = sidebar, WideSidebarAutoOpen = false });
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
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        }, timeout: TimeSpan.FromSeconds(45));

    private static T Find<T>(Control owner, string name) where T : Control =>
        Assert.IsAssignableFrom<T>(owner.FindControl<Control>(name));
}
