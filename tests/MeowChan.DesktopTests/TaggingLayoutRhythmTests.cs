using System.Runtime.CompilerServices;
using Ursa.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Tags;
using MeowChan.Gallery;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

// UX-LEDGER-28 package 1: real controls and design resources, without a native window.
[Collection("Gallery viewer construction")]
public sealed class TaggingLayoutRhythmTests
{
    internal static void WithPage(Action<TaggingPage> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        TaggingPage page = new(host);
        // A detached UserControl has no application resource parent. Give this fixture the product's actual resource scope.
        page.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://MeowChan/"))
            { Source = new Uri("avares://MeowChan/Desktop/WorkspaceStyles.axaml") });
        try { test(page); }
        finally { page.End(); host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    });

    private static T Find<T>(TaggingPage page, string name) where T : Control =>
        ((ILogical)page).GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    private static double Token(Control control, string key)
    {
        Assert.True(control.TryFindResource(key, out object? value), key);
        return Assert.IsType<double>(value);
    }

    [Fact]
    public void MajorSectionsAndRelatedRowsUseDifferentTokenRhythms() => WithPage(page =>
    {
        StackPanel sections = Find<StackPanel>(page, "TaggingSections");
        StackPanel queue = Find<StackPanel>(page, "TaggingQueueControls");
        Assert.Equal(Token(sections, "Workspace.Space.16"), sections.Spacing);
        Assert.Equal(Token(sections, "Workspace.Space.8"), sections.Margin.Bottom);
        Assert.Equal(PageHeader.PageTopOffset, sections.Margin.Top);
        Assert.Equal(Token(sections, "Workspace.Space.12"), sections.Margin.Left);
        Assert.Equal(Token(sections, "Workspace.Space.12"), sections.Margin.Right);
        Assert.Equal(Token(queue, "Workspace.Space.8"), queue.Spacing);
        Assert.Equal(new[] { "TaggingHeader", "TaggingFeedback", "TaggingClearConfirm" }, queue.Children.Select(c => c.Name));
        WrapPanel feedback = Find<WrapPanel>(page, "TaggingFeedback");
        Assert.Equal(Token(feedback, "Workspace.Space.8"), feedback.ItemSpacing);
        Assert.Equal(Token(feedback, "Workspace.Space.4"), feedback.LineSpacing);
        Assert.False(feedback.IsVisible);
        TaggingHeader heading = page.Header;
        Assert.Equal(Token(heading, "Workspace.Space.16"), TaggingHeader.GroupSpacing);
        Assert.Equal(Token(heading, "Workspace.Space.8"), TaggingHeader.LineSpacing);
        TaggingHeaderPair walk = Find<TaggingHeaderPair>(page, "TaggingWalk");
        Assert.Equal(Token(walk, "Workspace.Space.8"), walk.Gap);
        DockPanel progress = Find<DockPanel>(page, "TaggingProgress");
        Assert.Equal(Token(progress, "Workspace.Space.4"), progress.HorizontalSpacing);
        StackPanel error = Assert.IsType<StackPanel>(page.ErrorPanel.Child);
        Assert.Equal(Token(error, "Workspace.Space.8"), error.Spacing);
        Assert.Contains(page.StampButton, heading.Children);
        // Hidden feedback/secondary rows must not add phantom spacing.
        Assert.False(page.ErrorPanel.IsVisible);
    });
    internal static void RenderSnapshot(TaggingPage page, TagQueueSnapshot snapshot, TaggingQueueFilter filter = TaggingQueueFilter.All,
        string? group = null, bool ungrouped = false, bool loading = false, Exception? error = null)
    {
        // Feed immutable queue states into the actual presenter, not a parallel role model.
        TaggingQueueController work = QueueWork(page);
        SetQueue(work, snapshot);
        SetLoaded(work, !loading);
        SetLoading(work, loading);
        SetLoadError(work, error);
        SelectedGroup(page) = group;
        UngroupedSelected(page) = ungrouped;
        page.Filter = filter;
        PresentQueue(page, keepScroll: false);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Show")]
    private static extern void PresentQueue(TaggingPage page, bool keepScroll);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_queueWork")]
    private static extern ref TaggingQueueController QueueWork(TaggingPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_host")]
    private static extern ref DesktopSessionHost SessionHost(TaggingPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_selectedGroupId")]
    private static extern ref string? SelectedGroup(TaggingPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_ungroupedSelected")]
    private static extern ref bool UngroupedSelected(TaggingPage page);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_" + nameof(TaggingQueueController.Queue))]
    private static extern void SetQueue(TaggingQueueController controller, TagQueueSnapshot queue);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_" + nameof(TaggingQueueController.Loaded))]
    private static extern void SetLoaded(TaggingQueueController controller, bool loaded);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_" + nameof(TaggingQueueController.Loading))]
    private static extern void SetLoading(TaggingQueueController controller, bool loading);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_" + nameof(TaggingQueueController.LoadError))]
    private static extern void SetLoadError(TaggingQueueController controller, Exception? error);

    internal static TagQueueItem Item(TagQueueState state = TagQueueState.Open) =>
        new(new ResourceId("4chan", "g", "123"), "/media/123", "asset-1", new string('a', 64), 101, "media-1", "original",
            "p1", null, null, null, false, null, "file.png", SavedMediaKind.Image, state, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowAllFromAnEmptyGroupReturnsFocusToTheAssignableQueue(bool skippedFilter) => WithPage(page =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TagQueueGroup group = new("empty", "Empty", 0, []);
        TagQueueItem open = Item();
        TagQueueSnapshot queue = new(1, 0, [], [open], TagQueueLoadState.Ready, [group]);
        Window window = new() { Width = 1100, Height = 700, Content = page };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            RenderSnapshot(page, queue, skippedFilter ? TaggingQueueFilter.Skipped : TaggingQueueFilter.All, group.Id);
            window.UpdateLayout();
            Assert.Equal(TaggingEmptyKind.GroupEmpty, page.EmptyKind);
            Button showAll = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "TaggingEmptyShowAll");
            Assert.True(showAll.IsEffectivelyVisible);
            ContextGestures.Settle(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Settle(window);
            Point centre = Assert.IsType<Point>(showAll.TranslatePoint(new Rect(showAll.Bounds.Size).Center, window));
            Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(centre));
            Assert.Contains(showAll, hit.GetSelfAndVisualAncestors());
            ContextGestures.Click(showAll);

            Assert.Null(page.SelectedGroupId);
            Assert.Equal(TaggingQueueFilter.All, page.Filter);
            Assert.Equal(open.Key, Assert.Single(page.Rows).Key);
            ListBox results = Assert.Single(page.GetVisualDescendants().OfType<ListBox>(),
                list => AutomationProperties.GetAutomationId(list) == "tagging.list");
            Assert.True(results.IsKeyboardFocusWithin, $"Queue focus is on {window.FocusManager?.GetFocusedElement()}.");
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(420d)]
    [InlineData(700d)]
    public void EmptyQueueFitsTheReadingColumnAndCentersTheFullWidthPrimaryAction(double width) => WithPage(page =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(SessionHost(page).StartAsync());
        page.AddRequested = () => { };
        RenderSnapshot(page, TagQueueSnapshot.Empty);
        Window window = new() { Width = width, Height = 750, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            WorkspaceEmptyState state = Assert.IsType<WorkspaceEmptyState>(page.EmptyText.Parent);
            Assert.Equal(420, state.MaxWidth);
            if (width > 420) Assert.Equal(420, state.Bounds.Width);
            Assert.InRange(state.Bounds.Width, 0, 420);
            var lines = page.EmptyText.TextLayout.TextLines;
            string text = page.EmptyText.Text!;
            string lastLine = text[lines.Take(lines.Count - 1).Sum(line => line.Length)..];
            Assert.Contains('\u00a0', lastLine);

            Button action = page.EmptyMediaButton;
            Assert.True(action.IsEffectivelyVisible);
            Assert.Contains("primary", action.Classes);
            Assert.Equal(state.Bounds.Width, action.Bounds.Width);
            Assert.Equal(32, action.Bounds.Height);
            IconLabel group = Assert.Single(action.GetVisualDescendants().OfType<IconLabel>());
            Assert.Equal(Texts.T("tagging.page.empty.media"), group.Label.Text);
            Assert.True(group.IconSlot.IsEffectivelyVisible);
            Point groupCentre = group.TranslatePoint(new Rect(group.Bounds.Size).Center, action)!.Value;
            Assert.InRange(Math.Abs(groupCentre.X - action.Bounds.Width / 2), 0, 1);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryEmptyStateOwnsAtMostOneEnabledPrimaryAndStartRegainsItOnReturn(string language) => WithPage(page =>
    {
        Texts.SetLanguage(language);
        BooruComponentDispatcher.Wait(SessionHost(page).StartAsync());
        page.StartTagging = _ => Task.CompletedTask;
        page.AddRequested = () => { };
        TagQueueGroup group = new("empty", "Empty", 0, Array.Empty<string>());
        TagQueueSnapshot open = new(1, 0, Array.Empty<string>(), new[] { Item() }, TagQueueLoadState.Ready, new[] { group });
        TagQueueSnapshot done = new(1, 0, Array.Empty<string>(), new[] { Item(TagQueueState.Done) }, TagQueueLoadState.Ready);
        TagQueueSnapshot skipped = new(1, 0, Array.Empty<string>(), new[] { Item(TagQueueState.Skipped) }, TagQueueLoadState.Ready);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            Check(TagQueueSnapshot.Empty, TaggingQueueFilter.All, null, false, TaggingEmptyKind.QueueEmpty, page.EmptyMediaButton);
            Check(done, TaggingQueueFilter.Open, null, false, TaggingEmptyKind.AllDone, page.EmptyMediaButton);
            Check(skipped, TaggingQueueFilter.Open, null, false, TaggingEmptyKind.AllDone, page.EmptyReviewSkippedButton);
            Check(open, TaggingQueueFilter.Done, null, false, TaggingEmptyKind.FilterNoHits, page.EmptyShowAllButton);
            Check(open, TaggingQueueFilter.All, group.Id, false, TaggingEmptyKind.GroupEmpty, page.EmptyShowAllButton);
            // An all-grouped queue has an empty "Without group" scope, so it uses the group-empty recommendation.
            Check(new TagQueueSnapshot(1, 0, Array.Empty<string>(), new[] { Item() with { GroupId = group.Id } }, TagQueueLoadState.Ready, new[] { group }), TaggingQueueFilter.All, null, true,
                TaggingEmptyKind.GroupEmpty, page.EmptyShowAllButton);
            RenderSnapshot(page, open);
            Assert.True(page.StartButton.IsEnabled);
            Assert.True(page.StartButton.Classes.Contains("primary"));
            Assert.False(page.EmptyMediaButton.Classes.Contains("primary"));
            Assert.False(page.EmptyShowAllButton.Classes.Contains("primary"));
            RenderSnapshot(page, open, loading: true);
            Assert.Equal(TaggingEmptyKind.None, page.EmptyKind);
            Assert.False(page.StartButton.IsEnabled);
            RenderSnapshot(page, open, error: new IOException("unreadable"));
            Assert.Equal(TaggingEmptyKind.None, page.EmptyKind);
            Assert.False(page.StartButton.IsEnabled);
        }

        void Check(TagQueueSnapshot snapshot, TaggingQueueFilter filter, string? groupId, bool ungrouped, TaggingEmptyKind kind, Button primary)
        {
            RenderSnapshot(page, snapshot, filter, groupId, ungrouped);
            Assert.Equal(kind, page.EmptyKind);
            WorkspaceEmptyState empty = Assert.IsType<WorkspaceEmptyState>(page.EmptyText.Parent);
            Assert.True(empty.IsVisible);
            Assert.NotNull(empty.Mascot);
            Assert.False(string.IsNullOrWhiteSpace(empty.Title));
            Assert.False(string.IsNullOrWhiteSpace(empty.Sentence!.Text));
            Button[] recommendations = { page.StartButton, page.EmptyMediaButton, page.EmptyShowAllButton, page.EmptyReviewSkippedButton };
            Assert.Same(primary, Assert.Single(recommendations.Where(b => b.Classes.Contains("primary"))));
            Assert.True(primary.IsEnabled);
            Assert.True(primary.IsVisible);
            Assert.True(recommendations.Count(b => b.IsEnabled && b.IsVisible && b.Classes.Contains("primary")) <= 1);
            Assert.DoesNotContain("primary", page.StartButton.Classes);
        }
    });
    [Fact]
    public void HelpBelongsToTheEmptyQueueAndGroupDeletionRemainsInTheGroupMenu() => WithPage(page =>
    {
        DesktopSessionHost host = SessionHost(page);
        BooruComponentDispatcher.Wait(host.StartAsync());
        TagQueueGroup group = new("empty", "Empty", 0, Array.Empty<string>());
        TagQueueSnapshot queue = new(1, 0, Array.Empty<string>(), new[] { Item() }, TagQueueLoadState.Ready, new[] { group });
        foreach (string language in new[] { "en", "de" })
        {
            Texts.SetLanguage(language);
            Dispatcher.UIThread.RunJobs();
            RenderSnapshot(page, queue, group: group.Id);
            Assert.Equal(TaggingEmptyKind.GroupEmpty, page.EmptyKind);
            Assert.False(page.EmptyHowButton.IsVisible);
            Assert.Equal(Texts.T("tagging.page.empty.how"), page.EmptyHowButton.Content);
            Assert.Contains("link", page.EmptyHowButton.Classes);
            Assert.False(page.EmptyMoreButton.IsVisible);
            Assert.True(page.GroupManageMenuModel()!.Entries.Single(item => item.Id == "tagging.group.delete").Available);
            RenderSnapshot(page, new TagQueueSnapshot(1, 0, Array.Empty<string>(), new[] { Item() with { GroupId = group.Id } }, TagQueueLoadState.Ready, new[] { group }), ungrouped: true);
            Assert.False(page.GroupManageMenuModel()!.Entries.Single(item => item.Id == "tagging.group.delete").Available);
            RenderSnapshot(page, TagQueueSnapshot.Empty);
            Assert.True(page.EmptyHowButton.IsVisible);
            Assert.Equal(Texts.T("tagging.page.empty.how"), page.EmptyHowButton.Content);
        }
    });

    [Fact]
    public void ReviewingThreeSkippedEntriesKeepsTheGroupAndQueueStates() => WithPage(page =>
    {
        int adds = 0;
        page.AddRequested = () => adds++;
        TagQueueGroup review = new("review", "Review", 0, []);
        TagQueueGroup finished = new("finished", "Finished", 1, []);
        TagQueueItem[] items =
        [
            .. Enumerable.Range(1, 3).Select(index => Item(TagQueueState.Skipped) with { AssetId = $"skip-{index}", GroupId = review.Id }),
            Item(TagQueueState.Done) with { AssetId = "reviewed", GroupId = review.Id },
            Item(TagQueueState.Skipped) with { AssetId = "outside" },
            Item(TagQueueState.Done) with { AssetId = "done", GroupId = finished.Id }
        ];
        TagQueueSnapshot queue = new(1, 0, [], items, TagQueueLoadState.Ready, [review, finished]);
        RenderSnapshot(page, queue, TaggingQueueFilter.Open, group: review.Id);
        Assert.Equal(Texts.T("tagging.page.empty.reviewSkipped", "3"), page.EmptyReviewSkippedButton.Content);
        Assert.True(page.EmptyMediaButton.IsVisible);
        Assert.DoesNotContain("primary", page.EmptyMediaButton.Classes);
        Assert.Contains("primary", page.EmptyReviewSkippedButton.Classes);
        Assert.True(page.EmptyMoreButton.IsVisible);
        Assert.Equal(new[] { "tagging.empty.reopen", "tagging.clear-done" },
            page.EmptyMoreMenuModel()!.Entries.Select(entry => entry.Id));
        page.EmptyReviewSkippedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(review.Id, page.SelectedGroupId);
        Assert.Equal(TaggingQueueFilter.Skipped, page.Filter);
        Assert.Equal(items.Take(3).Select(item => item.Key), page.Rows.Select(row => row.Key));
        Assert.Same(queue, page.Queue);
        Assert.Equal(0, adds);

        TagQueueSnapshot unfinished = new(1, 0, [],
            [.. items, Item() with { AssetId = "unreviewed", GroupId = review.Id }], TagQueueLoadState.Ready, [review, finished]);
        RenderSnapshot(page, unfinished, TaggingQueueFilter.Open, group: review.Id);
        Assert.Equal(TaggingEmptyKind.None, page.EmptyKind);
        Assert.Equal("unreviewed", Assert.Single(page.Rows).Key.AssetId);

        RenderSnapshot(page, queue, TaggingQueueFilter.Open, group: finished.Id);
        Assert.Equal(Texts.T("tagging.page.empty.add"), page.EmptyMediaButton.Content);
        Assert.Contains("primary", page.EmptyMediaButton.Classes);
        Assert.Equal("tagging.clear-done", Assert.Single(page.EmptyMoreMenuModel()!.Entries).Id);
        page.EmptyMediaButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, adds);
    });
    [Fact]
    public void IconOnlyControlsUseTheSquareTokenButLabelledPresentationsDoNot() => WithPage(page =>
    {
        // Include returns to earlier policies: switching back must restore, not just add, the class.
        foreach (WorkView view in WorkViewSetting.All.Concat(WorkViewSetting.All.Reverse()))
        {
            page.ApplyWorkView(view);
            foreach (Button button in new[] { page.ClearButton, page.ClearDoneButton })
            {
                Assert.DoesNotContain(WorkspaceIcons.SquareClass, button.Classes);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.NotNull(ToolTip.GetTip(button));
            }
            Assert.Contains(WorkspaceIcons.SquareClass, page.SelectionClearButton.Classes);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(page.SelectionClearButton)));
            string clearTip = Texts.T("media.selection.clear") + (OperatingSystem.IsMacOS() ? " · ⎋" : " · Escape");
            Assert.Equal(clearTip, ToolTip.GetTip(page.SelectionClearButton)?.ToString());
            Assert.Equal(clearTip, AutomationProperties.GetHelpText(page.SelectionClearButton));
            Assert.DoesNotContain(WorkspaceIcons.SquareClass, page.AddButton.Classes);
            Assert.DoesNotContain(WorkspaceIcons.SquareClass, page.StartButton.Classes);
        }
        // Pin the shared class to its actual geometry tokens, not a duplicate hard-coded size.
        System.Xml.Linq.XNamespace x = "https://github.com/avaloniaui";
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Source())!, "../.."));
        var square = System.Xml.Linq.XDocument.Load(Path.Combine(root, "Desktop/WorkspaceStyles.axaml"))
            .Descendants(x + "Style").Single(e => (string?)e.Attribute("Selector") == "Button.icon-square");
        var setters = square.Elements(x + "Setter").ToDictionary(e => (string)e.Attribute("Property")!, e => (string)e.Attribute("Value")!);
        Assert.Equal("{DynamicResource Workspace.Size.Input}", setters["Width"]);
        Assert.Equal(setters["Width"], setters["Height"]);
    });

    [Fact]
    public void TheColumnsMenuFollowsThePreviewStateAndRemoveFinishedIsLabelled() => WithPage(page =>
    {
        Assert.Equal("View", AutomationProperties.GetName(page.ColumnsButton));
        Assert.NotNull(ToolTip.GetTip(page.ColumnsButton));
        IconLabel columnsFace = Assert.IsAssignableFrom<IconLabel>(page.ColumnsButton.Content);
        Assert.Equal(ViewFlyout.Icon, MenuIcons.KeyOf(columnsFace.Icon));
        IconGlyph chevron = Assert.IsType<IconGlyph>(columnsFace.Children[2]);
        Assert.Equal(WorkspaceIcons.ChevronDown, chevron.Role);
        Assert.Equal(["view.show", "view.arrange", "view.rows"], page.TaggingView.Model.Groups.Select(group => group.TitleKey));
        Assert.True(page.TaggingView.Model.Find("tagging.preview-column")!.Checked);
        page.RestorePreviewColumn(false);
        Assert.False(page.ShowPreviewColumn);
        Assert.False(page.TaggingView.Model.Find("tagging.preview-column")!.Checked);
        page.TogglePreviewColumn();
        Assert.True(page.ShowPreviewColumn);
        Assert.Equal("Remove finished", AutomationProperties.GetName(page.ClearDoneButton));
        Assert.Equal(OverflowMode.Always, ToolBar.GetOverflowMode(page.ClearDoneButton));
        Texts.SetLanguage("de");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Ansicht", AutomationProperties.GetName(page.ColumnsButton));
        Assert.Equal("Erledigte entfernen", Avalonia.Automation.AutomationProperties.GetName(page.ClearDoneButton));
    });

    private static string Source([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void ClosedStampShowsCountOrUpToTwoChipsAndKeepsTheEditorInTheFlyout(string language) => WithPage(page =>
    {
        Texts.SetLanguage(language);
        Dispatcher.UIThread.RunJobs();
        RenderSnapshot(page, TagQueueSnapshot.Empty);
        Assert.IsType<Flyout>(page.StampButton.Flyout);
        Assert.DoesNotContain(page.StampInput, ((ILogical)page).GetLogicalDescendants());
        Assert.Equal(Texts.T("tagging.page.stamp.empty"), ToolTip.GetTip(page.StampInput));
        TextBlock summary = Find<TextBlock>(page, "TaggingStampSummary");
        StackPanel preview = Find<StackPanel>(page, "TaggingStampPreview");
        Assert.Equal(Texts.T("tagging.page.stamp.summary", 0), summary.Text);
        Assert.Empty(preview.Children);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            Assert.False(page.StampOpen);
            Assert.True(page.StampButton.IsVisible);
        }
        RenderSnapshot(page, new TagQueueSnapshot(1, 0, new[] { "review" }, Array.Empty<TagQueueItem>(), TagQueueLoadState.Ready));
        Assert.Single(preview.Children);
        RenderSnapshot(page, new TagQueueSnapshot(1, 0, new[] { "review", "later", "third" }, Array.Empty<TagQueueItem>(), TagQueueLoadState.Ready));
        Assert.Equal(2, preview.Children.OfType<Border>().Count());
        Assert.Equal("+1", Assert.Single(preview.Children.OfType<TextBlock>()).Text);
        Assert.Contains("review", Assert.IsType<string>(ToolTip.GetTip(page.StampButton)), StringComparison.Ordinal);
    });

    [Fact]
    public void TheStampEditorShowsTheNewGroupsTagsImmediately() => WithPage(page =>
    {
        TagQueueGroup first = new("first", "First", new[] { "review" });
        TagQueueGroup second = new("second", "Second", new[] { "later", "keep" });
        RenderSnapshot(page, new TagQueueSnapshot(1, 0, Array.Empty<string>(), Array.Empty<TagQueueItem>(),
            TagQueueLoadState.Ready, new[] { first, second }), group: first.Id);
        Assert.Single(page.StampChips.Children);
        Assert.Contains(first.Name, AutomationProperties.GetName(page.StampButton));
        page.GroupBox.SelectedItem = page.GroupBox.Items.OfType<TaggingGroupChoice>().Single(choice => choice.Id == second.Id);
        Assert.Equal(second.Id, page.SelectedGroupId);
        Assert.Equal(2, page.StampChips.Children.Count);
        Assert.Contains(second.Name, AutomationProperties.GetName(page.StampButton));
        Assert.Contains("later", Assert.IsType<string>(ToolTip.GetTip(page.StampButton)), StringComparison.Ordinal);
    });

    [Fact]
    public void StateColumnUsesTheSameSingleGapAsEveryOtherColumnInRowsAndHeader() => WithPage(page =>
    {
        TagQueueGroup group = new("review", "Review", 0, []);
        RenderSnapshot(page, new TagQueueSnapshot(1, 0, [],
            [Item(), Item() with { AssetId = "asset-2", GroupId = group.Id }], TagQueueLoadState.Ready, [group]));
        foreach (bool preview in new[] { true, false })
        foreach (bool compact in new[] { true, false })
        {
            double width = compact ? 680 : 1440;
            UpdateTableLayout(page, width);
            page.RestorePreviewColumn(preview);
            TaggingQueueRowView row = new(showPreview: preview, compactTable: compact);
            Assert.Equal(Token(page, "Workspace.Space.12"), row.ColumnSpacing);
            // Measure the cells with the original margins and visibility, independent of text shaping.
            foreach (int column in new[] { 4, 5, 6 })
            {
                Control text = row.Children.Single(c => Grid.GetColumn(c) == column);
                Border probe = new() { Margin = text.Margin, HorizontalAlignment = text.HorizontalAlignment, IsVisible = text.IsVisible };
                Grid.SetColumn(probe, column);
                row.Children.Remove(text);
                row.Children.Add(probe);
            }
            Assert.Equal(row.ColumnSpacing, page.ColumnHeader.ColumnSpacing);
            Assert.Equal(Texts.T("archive.columns.rating"), page.ColumnHeader.Children.OfType<TextBlock>().Single(c => Grid.GetColumn(c) == 8).Text);
            Assert.Equal(Avalonia.Media.TextAlignment.Right, page.ColumnHeader.Children.OfType<TextBlock>().Single(c => Grid.GetColumn(c) == 6).TextAlignment);
            StackPanel rating = Assert.IsType<StackPanel>(row.Children.Single(c => Grid.GetColumn(c) == 8));
            Assert.Contains(rating.Children, child => AutomationProperties.GetAutomationId(child) == "TaggingQueueRowRating");

            foreach (Grid grid in new Grid[] { row, page.ColumnHeader })
            {
                grid.Measure(new Size(width, double.PositiveInfinity));
                grid.Arrange(new Rect(0, 0, width, 44));
                Control GroupCell(int column) => grid.Children.Single(c => Grid.GetColumn(c) == column);
                Control tags = GroupCell(6), state = GroupCell(7);
                Assert.Equal(!compact, GroupCell(5).IsVisible);
                Control preceding = GroupCell(compact ? 4 : 5);
                Assert.True(preceding.IsVisible && tags.IsVisible && state.IsVisible);
                Assert.Equal(default(Thickness), state.Margin);
                Assert.Equal(row.ColumnSpacing, tags.Bounds.Left - preceding.Bounds.Right, 6);
                Assert.Equal(row.ColumnSpacing, state.Bounds.Left - tags.Bounds.Right, 6);
            }
        }
    });

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern void UpdateTableLayout(TaggingPage page, double listWidth);
    [Fact]
    public void StartRequiresVisibleOpenRowsAndReclaimsPrimaryWhenTheyReturn() => WithPage(page =>
    {
        BooruComponentDispatcher.Wait(SessionHost(page).StartAsync());
        page.StartTagging = _ => Task.CompletedTask;
        page.AddRequested = () => { };
        TagQueueSnapshot open = new(1, 0, Array.Empty<string>(), new[] { Item() }, TagQueueLoadState.Ready);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            RenderSnapshot(page, open, TaggingQueueFilter.Done);
            Assert.Equal(TaggingEmptyKind.FilterNoHits, page.EmptyKind);
            Assert.False(page.StartButton.IsEnabled); // The filter hides the only open row.
            Assert.DoesNotContain("primary", page.StartButton.Classes);
            Assert.Same(page.EmptyShowAllButton, Assert.Single(EnabledPrimaries()));
            RenderSnapshot(page, open);
            Assert.True(page.StartButton.IsEnabled);
            Assert.Same(page.StartButton, Assert.Single(EnabledPrimaries()));
        }
        IEnumerable<Button> EnabledPrimaries() => ((ILogical)page).GetLogicalDescendants().OfType<Button>()
            .Concat(page.Header.Children.OfType<ActionToolBar>().SelectMany(toolbar => toolbar.Items).OfType<Button>()).Distinct()
            .Where(b => b.IsEffectivelyVisible && b.IsEnabled && b.Classes.Contains("primary"));
    });
}
