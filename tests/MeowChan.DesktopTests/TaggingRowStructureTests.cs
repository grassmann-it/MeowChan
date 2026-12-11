using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using MeowChan.Tags;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class TaggingRowStructureTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private sealed class Root : Decorator, ILogicalRoot;

    private static void WithPage(Action<TaggingPage> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        TaggingPage page = new(host);
        page.Styles.Add(new StyleInclude(new Uri("avares://MeowChan/"))
            { Source = new Uri("avares://MeowChan/Desktop/WorkspaceStyles.axaml") });
        try { test(page); }
        finally { page.End(); host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    });

    private static T Find<T>(TaggingPage page, string name) where T : Control =>
        ((ILogical)page).GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public void ExactSectionAndRowOrderHasNoStandaloneProgressStatusSecondaryToolbarOrFooter() => WithPage(page =>
    {
        Grid root = Assert.IsType<Grid>(page.Content);
        Assert.Equal(3, root.ColumnDefinitions.Count);
        Assert.Equal(2, root.Children.Count);
        Grid column = Assert.IsType<Grid>(root.Children[0]);
        Assert.Equal("TaggingListColumn", column.Name);
        Assert.Equal(2, column.RowDefinitions.Count);
        Assert.Equal("TaggingPanelHandle", root.Children[1].Name);
        StackPanel sections = Find<StackPanel>(page, "TaggingSections");
        Assert.Same(sections, column.Children[0]);
        Assert.Equal(0, Grid.GetRow(sections));
        Assert.Equal(1, Grid.GetRow(column.Children[1]));
        Assert.Equal(1, Grid.GetRow(column.Children[2]));
        Assert.Equal(new[] { "TaggingQueueControls", "TaggingError" }, sections.Children.Select(c => c.Name));
        StackPanel queue = Find<StackPanel>(page, "TaggingQueueControls");
        TaggingHeader header = page.Header;
        Panel feedback = Find<Panel>(page, "TaggingFeedback");
        Border confirmation = Find<Border>(page, "TaggingClearConfirm");
        // The confirmation follows the header and its feedback, before the next major section.
        Assert.Equal(new Control[] { header, feedback, confirmation }, queue.Children);
        Assert.Contains(page.ClearYesButton, ((ILogical)confirmation).GetLogicalDescendants());
        Assert.Equal(new Control[] { page.StatusText, Find<Button>(page, "TaggingStampUndo") }, feedback.Children);
        Assert.Equal(new[] { "TaggingWalk", "TaggingAddAndHelp", "TaggingStamp", "TaggingResultFilters", "TaggingActions", "TaggingSelectionBar", "TaggingListPresentation", "TaggingSelectionMore" },
            header.Children.Select(c => c.Name));
        Assert.Same(page.Actions, header.Children[(int)TaggingHeaderGroup.Queue]);
        TaggingHeaderPair walk = Assert.IsType<TaggingHeaderPair>(header.Children[0]);
        Assert.Equal(new[] { "TaggingStart", "TaggingProgress" }, walk.Children.Select(c => c.Name));
        Assert.Equal(new[] { "TaggingProgressText", "TaggingProgressBar" }, Find<DockPanel>(page, "TaggingProgress").Children.Select(c => c.Name));
        Assert.Contains(page.ProgressText, ((ILogical)header).GetLogicalDescendants());
        StackPanel quickActions = Assert.IsType<StackPanel>(header.Children[1]);
        Assert.Equal(new Control[] { page.AddButton, page.HelpButton }, quickActions.Children);
        Assert.Equal(new Control[] { page.GroupManageButton, page.ClearDoneButton, page.ClearButton }, page.Actions.Children);
        Assert.DoesNotContain(((ILogical)header).GetLogicalDescendants().OfType<Control>(), control => control.Name == "TaggingResultCount");
        Assert.DoesNotContain(((ILogical)page).GetLogicalDescendants().OfType<Control>(), c => c.Name is "TaggingKeysHint" or "TaggingBrowseHint" or "TaggingSecondaryToolbar");
        Panel listArea = Find<Panel>(page, "TaggingListArea");
        Assert.Equal("TaggingListSurface", Assert.Single(listArea.Children).Name);
        Assert.Same(page.SelectionBar, header.Children[(int)TaggingHeaderGroup.Selection]);
        Assert.Same(page.SelectionMoreButton, header.Children[(int)TaggingHeaderGroup.More]);
        TaggingHeaderPair filters = Find<TaggingHeaderPair>(page, "TaggingResultFilters");
        Assert.Equal(new Control[] { page.GroupBox, page.FilterBox }, filters.Children);
        Assert.Equal(8, filters.Gap);
        Assert.Equal(OverflowMode.Always, ToolBar.GetOverflowMode(page.GroupManageButton));
        Assert.True(page.GroupManageButton.GetValue(ActionToolBar.PreferOverflowProperty));
        StackPanel presentation = Find<StackPanel>(page, "TaggingListPresentation");
        var slot = Assert.IsType<SidebarToggleGroup>(presentation.Children[^1]);
        Assert.Equal(new Control[] { page.ViewSwitch, page.ColumnsButton, slot }, presentation.Children);
        Assert.Same(page.PanelToggle, Assert.Single(slot.Children));
        page.ReadPanelLayout = () => MediaPageLayout.Standard with { PanelSide = MediaPanelSide.Left };
        page.ApplyPanelLayout();
        Assert.Same(slot, presentation.Children[^1]);
        Assert.Same(page.PanelToggle, Assert.Single(slot.Children));
    });

    [Fact]
    public void StatusStaysInFeedbackEvenForEmptyQueue() => WithPage(page =>
    {
        TaggingLayoutRhythmTests.RenderSnapshot(page, TagQueueSnapshot.Empty);
        Control feedback = Find<Control>(page, "TaggingFeedback");
        Assert.Empty(page.Queue.Items);
        Assert.True(Find<Control>(page, "TaggingEmptyState").IsEffectivelyVisible);
        Assert.False(page.ClearButton.Command!.CanExecute(null));
        Assert.False(feedback.IsVisible);

        page.ExecuteRowCommandAsync(TaggingCommands.MarkDone, explain: true).GetAwaiter().GetResult();

        Assert.Equal(Texts.T("tagging.menu.reason.none"), page.StatusText.Text);
        Assert.True(feedback.IsEffectivelyVisible);
        Assert.True(page.StatusText.IsEffectivelyVisible);
        Assert.Contains(page.StatusText, ((ILogical)feedback).GetLogicalDescendants());
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void HelpOwnsTheDynamicShortcutReferenceInEveryWorkView(string language) => WithPage(page =>
    {
        Texts.SetLanguage(language);
        typeof(TaggingPage).GetMethod("Localize", Private)!.Invoke(page, null);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            HelpContent content = page.HelpButton.Resolve()!;
            // Use the live catalog rather than a duplicated gesture in the expectation.
            string expected = Texts.T("tagging.page.keys", Key("tagging.continue-here"), Key("tagging.remove"), Key("tagging.move-up"), Key("tagging.move-down"));
            Assert.Contains(expected, content.Paragraphs);
            Assert.DoesNotContain("under the list", content.PlainText, StringComparison.OrdinalIgnoreCase);
        }
        static string Key(string id) => MeowChan.Desktop.Commands.CommandCatalog.ShortcutDisplay(id)
            ?? MeowChan.Desktop.Commands.CommandCatalog.Label(id);
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void HeaderIsInsideTheBorderedSurfaceAndUsesTheShared32DipRaisedPresentation(string theme) => WithPage(page =>
    {
        Application.Current!.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        Border header = Find<Border>(page, "TaggingColumnHeaderSurface");
        Border surface = Find<Border>(page, "TaggingListSurface");
        Assert.Contains(header, ((ILogical)surface).GetLogicalDescendants());
        Assert.Same(header, page.ColumnHeader.Parent);
        Grid table = Assert.IsType<Grid>(surface.Child);
        Assert.Equal(2, table.RowDefinitions.Count);
        Assert.Equal(0, Grid.GetRow(header));
        Assert.Equal(1, Grid.GetRow(Assert.IsAssignableFrom<Control>(page.List.Parent)));
        Assert.Contains("workspace-table-header", header.Classes);
        Root root = new() { Child = page };
        try
        {
            Assert.True(header.TryFindResource("Workspace.Size.TableHeader", out object? height));
            Assert.Equal(32d, Assert.IsType<double>(height));
            header.ApplyStyling();
            Assert.Equal(height, header.MinHeight);
            Assert.Equal(32, header.MinHeight);
            Assert.Equal(new Thickness(0, 0, 0, 1), header.BorderThickness);
            header.IsVisible = page.ColumnHeader.IsVisible = true;
            foreach (TextBlock text in page.ColumnHeader.Children.OfType<TextBlock>()) text.IsVisible = false;
            header.Measure(new Size(1100, double.PositiveInfinity));
            header.Arrange(new Rect(0, 0, 1100, header.DesiredSize.Height));
            Assert.Equal(32, header.Bounds.Height);
        }
        finally { root.Child = null; }
    });

    [Theory]
    [InlineData(false, false, false, 32)]
    [InlineData(false, true, true, 56)]
    [InlineData(true, false, true, 28)]
    [InlineData(true, true, false, 28)]
    public void RealSemiItemCompleteOuterHeightIncludesPaddingAndSelectionBorder(bool compact, bool showPreview, bool selected, double expected) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new() { CompactDensity = compact, AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(profile.Path, "media") };
        config.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, []);
        using TaggingPage page = new(host);
        page.RestorePreviewColumn(showPreview);
        page.RestorePanelEnabled(false);
        var resources = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(resources,
            ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!);
        page.Resources.MergedDictionaries.Add(resources);
        Window window = new() { Width = 1280, Height = 640, Content = page };
        try
        {
            BooruComponentDispatcher.Wait(host.StartAsync());
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync([TaggingLayoutRhythmTests.Item()]));
            window.Show();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.List.SelectedIndex = selected ? 0 : -1;
            ContextGestures.Settle(window);
            ListBoxItem item = Assert.IsType<ListBoxItem>(page.List.ContainerFromIndex(0));
            TaggingQueueRowView row = Assert.Single(item.GetVisualDescendants().OfType<TaggingQueueRowView>());
            Assert.Equal(selected, item.IsSelected);
            Assert.Equal(expected, item.DesiredSize.Height);
            Assert.Equal(expected, item.Bounds.Height);
            Assert.Equal(0, item.Margin.Top + item.Margin.Bottom);
            Assert.Equal(0, item.Padding.Top + item.Padding.Bottom + item.BorderThickness.Top + item.BorderThickness.Bottom);
            Assert.Equal(new Thickness(3, 0, 0, 0), item.BorderThickness);
            Assert.Equal(new Thickness(9, 0, 12, 0), item.Padding);
            ContentPresenter presenter = item.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(p => p.Name == "PART_ContentPresenter" && ReferenceEquals(p.TemplatedParent, item));
            Assert.Equal(item.Padding, presenter.Padding);
            Assert.Equal(item.BorderThickness, presenter.BorderThickness);
            Color border = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush).Color;
            Assert.Equal(selected ? Assert.IsAssignableFrom<ISolidColorBrush>(item.FindResource("Workspace.Accent")).Color : Colors.Transparent, border);
            Assert.Equal(expected, presenter.Bounds.Height);
            // Semi stretches the presenter and centers the natural row inside its padding and selection border.
            Assert.Equal(row.DesiredSize.Height, row.Bounds.Height, precision: 1);
            Assert.InRange(row.Bounds.Height, row.FileName.Bounds.Height, expected);
            Assert.True(row.FileName.Bounds.Height > 0);
            Point inner = row.TranslatePoint(default, presenter)!.Value;
            Assert.Equal((expected - row.Bounds.Height) / 2, inner.Y, precision: 1);
            Assert.Equal(item.BorderThickness.Left + item.Padding.Left, inner.X, precision: 1);
            Assert.Equal(presenter.Bounds.Width - item.BorderThickness.Left - item.Padding.Left - item.Padding.Right,
                row.Bounds.Width, precision: 1);
            Assert.Equal(showPreview, row.Preview.IsEffectivelyVisible);
            if (showPreview) Assert.Equal(compact ? TaggingQueueRowView.CompactPreviewSize : TaggingQueueRowView.PreviewSize, row.Preview.Bounds.Height);
        }
        finally
        {
            window.Close();
            page.End();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
        }
    });

    private static TaggingHeaderMetrics HeaderMetrics(bool selected = false) => new(204, 48, 8, true,
        new(76, 114), new(64, 118), 0, new(240, 312), new(105, 193), 132, 32,
        [new(new(46, 135), ToolbarItemLabel.Default, false, false, 15, Core: true),
            new(new(32, 132), ToolbarItemLabel.Default, false, false, 20),
            new(new(32, 136), ToolbarItemLabel.Default, false, false, 30)],
        [new(new(46, 126), ToolbarItemLabel.Default, false, false, 0),
            new(new(32, 130), ToolbarItemLabel.Default, false, false, 1)], selected, selected);

    [Theory]
    [InlineData(1896, "A", 1)]
    [InlineData(1530, "A", 1)]
    [InlineData(1250, "A", 1)]
    [InlineData(1210, "A", 1)]
    [InlineData(890, "B", 2)]
    [InlineData(926, "B", 2)]
    [InlineData(776, "B", 2)]
    [InlineData(616, "C", 2)]
    public void HeaderUsesTheListColumnWidthAndKeepsTheEndGroupOnTop(double width, string kind, int rows)
    {
        TaggingHeaderMetrics metrics = HeaderMetrics();
        TaggingHeaderPlan plan = TaggingHeaderPlan.Resolve(metrics, width, null);
        Assert.Equal(kind, plan.Kind.ToString());
        Assert.Equal(rows, plan.Placements.Select(slot => slot.Row).Distinct().Count());
        Assert.InRange(plan.Track, 120, 360);
        var end = Slot(plan, TaggingHeaderGroup.End);
        Assert.Equal(0, end.Row);
        Assert.Equal(width, end.Left + end.Width);
        if (width == 1896)
        {
            Assert.Equal(360, plan.Track);
            Assert.Equal(7, plan.QueueLabels);
            Assert.Equal(0, plan.QueueMenu);
        }
        TaggingHeaderPlan selection = TaggingHeaderPlan.Resolve(HeaderMetrics(selected: true), width, plan);
        Assert.Equal(kind, selection.Kind.ToString());
        Assert.Equal(2, selection.Placements.Select(slot => slot.Row).Distinct().Count());
        Assert.Equal(Slot(plan, TaggingHeaderGroup.Filters), Slot(selection, TaggingHeaderGroup.Filters));
        Assert.Equal(1, Slot(selection, TaggingHeaderGroup.Selection).Row);
        Assert.Equal(1, Slot(selection, TaggingHeaderGroup.More).Row);
        Assert.Equal(0, selection.QueueInline & selection.QueueMenu);
        Assert.Equal(7, selection.QueueInline | selection.QueueMenu);
    }

    [Fact]
    public void FullProgressTrackAndLabelledQueueActionsTakePriorityOverViewLabels()
    {
        TaggingHeaderMetrics metrics = HeaderMetrics() with { End = new(167, 392) };
        TaggingHeaderPlan narrow = TaggingHeaderPlan.Resolve(metrics, 1256, null);
        TaggingHeaderPlan wide = TaggingHeaderPlan.Resolve(metrics, 1896, narrow);

        Assert.Equal(360, wide.Track);
        Assert.True(wide.Track > narrow.Track);
        Assert.Equal(7, wide.QueueLabels);
        Assert.Equal(0, wide.QueueMenu);
        Assert.False(wide.ViewLabels);
        var filters = Slot(wide, TaggingHeaderGroup.Filters);
        Assert.Equal(metrics.Filters.Text, filters.Width);
        Assert.True(filters.Left + filters.Width <= Slot(wide, TaggingHeaderGroup.Queue).Left);
    }

    [Fact]
    public void HeaderRestoresLabelsAndRowsWithHysteresisAndWrapsIntactGroupsAtTheFloor()
    {
        TaggingHeaderMetrics metrics = HeaderMetrics();
        TaggingHeaderPlan compact = TaggingHeaderPlan.Resolve(metrics, 700, null);
        Assert.Equal(TaggingHeaderKind.B, compact.Kind);
        Assert.False(compact.ViewLabels);
        const double labelledEndFits = 204 + 48 + 8 + 120 + 114 + 118 + 193 + 48;
        TaggingHeaderPlan near = TaggingHeaderPlan.Resolve(metrics, labelledEndFits + 15, compact);
        Assert.False(near.ViewLabels);
        Assert.True(TaggingHeaderPlan.Resolve(metrics, labelledEndFits + 16, near).ViewLabels);
        const double singleRowFits = 204 + 48 + 8 + 120 + 114 + 118 + 240 + 105 + 32 + 80;
        Assert.Equal(TaggingHeaderKind.B, TaggingHeaderPlan.Resolve(metrics, singleRowFits + 7, near).Kind);
        Assert.Equal(TaggingHeaderKind.A, TaggingHeaderPlan.Resolve(metrics, singleRowFits + 8, near).Kind);
        foreach (double width in new[] { 440d, 220d })
        {
            TaggingHeaderPlan wrapped = TaggingHeaderPlan.Resolve(metrics, width, near);
            Assert.Equal(TaggingHeaderKind.Wrapped, wrapped.Kind);
            Assert.Equal(64, wrapped.Track);
            Assert.Equal(0, Slot(wrapped, TaggingHeaderGroup.End).Row);
            Assert.All(wrapped.Placements, slot => Assert.InRange(slot.Left + slot.Width, 0, width));
        }
    }

    [Theory]
    [InlineData(1069, 0, 0)]
    [InlineData(1123, 1, 0)]
    [InlineData(1163, 1, 0)]
    [InlineData(1212, 1, 1)]
    [InlineData(1252, 3, 1)]
    [InlineData(1260, 7, 1)]
    [InlineData(1360, 7, 3)]
    [InlineData(1456, 7, 7)]
    public void TheQueueRestoresManageGroupsBeforeTheOtherActionsAndLabels(double width, int inline, int labels)
    {
        TaggingHeaderMetrics metrics = HeaderMetrics();
        metrics.Queue[2] = metrics.Queue[2] with { Widths = new(40, 136) };
        TaggingHeaderPlan plan = TaggingHeaderPlan.Resolve(metrics, width, null);
        Assert.Equal(TaggingHeaderKind.A, plan.Kind);
        Assert.Equal(inline, plan.QueueInline);
        Assert.Equal(labels, plan.QueueLabels);
        Assert.Equal(7 & ~inline, plan.QueueMenu);
    }

    [Fact]
    public void FilterWideningReservesTheGapBeforeMoreWithAPinnedSelectionStamp()
    {
        TaggingHeaderAction pinnedStamp = new(new(32, 130), ToolbarItemLabel.Default, false, true, 2);
        TaggingHeaderMetrics unselected = HeaderMetrics(selected: false) with
        {
            Selection = [.. HeaderMetrics(selected: false).Selection, pinnedStamp]
        };
        TaggingHeaderMetrics selected = unselected with { HasSelection = true, HasSelectionMenu = true };

        TaggingHeaderPlan plan = TaggingHeaderPlan.Resolve(selected, 850, null);
        Assert.Equal(TaggingHeaderKind.B, plan.Kind);
        Assert.Equal(252, Slot(plan, TaggingHeaderGroup.Filters).Width);
        TaggingHeaderPlan.TaggingHeaderPlacement more = Slot(plan, TaggingHeaderGroup.More);
        Assert.Equal(850, more.Left + more.Width);
        Assert.Equal(Slot(TaggingHeaderPlan.Resolve(unselected, 850, null), TaggingHeaderGroup.Filters),
            Slot(plan, TaggingHeaderGroup.Filters));

        for (double width = 600; width <= 1600; width += 1)
        {
            TaggingHeaderPlan atWidth = TaggingHeaderPlan.Resolve(selected, width, null);
            foreach (IGrouping<int, TaggingHeaderPlan.TaggingHeaderPlacement> row in atWidth.Placements.GroupBy(slot => slot.Row))
            {
                double right = 0;
                foreach (TaggingHeaderPlan.TaggingHeaderPlacement slot in row)
                {
                    Assert.True(slot.Left >= right - 0.001, $"Overlap at {width} DIP: {slot} after {right}");
                    Assert.True(slot.Left + slot.Width <= width + 0.001, $"Right overflow at {width} DIP: {slot}");
                    right = slot.Left + slot.Width;
                }
            }
        }
    }

    [Fact]
    public void RenderedHeaderWithPinnedSelectionStampKeepsMoreInsideItsRightEdge() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        string previousLayouts = ToolbarCustomization.Current.Format();
        Func<string, Task>? previousSave = ToolbarCustomization.Save;
        ToolbarCustomization.Save = null;
        ToolbarCustomization.Load(string.Empty);
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(profile.Path, "media") }.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, []);
        TaggingPage? page = null;
        Window window = new() { Width = 874, Height = 640 };
        try
        {
            Texts.SetLanguage("en");
            BooruComponentDispatcher.Wait(host.StartAsync());
            BooruComponentDispatcher.Wait(host.DefinePrivateTagAsync("river"));
            BooruComponentDispatcher.Wait(host.DefinePrivateTagAsync("forest"));
            TagQueueItem[] items = Enumerable.Range(1, 3).Select(index => TaggingLayoutRhythmTests.Item() with
            {
                AssetId = "asset-" + index, MediaId = "media-" + index
            }).ToArray();
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync(items));
            page = new TaggingPage(host) { TagServices = host.SelectionTagServices() };
            page.StartTagging = _ => Task.CompletedTask;
            page.AddRequested = () => { };
            page.RestorePanelEnabled(false);
            window.Content = page;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.Filter = TaggingQueueFilter.All;
            page.Stamp = new QuickTagStamp(["river", "forest"]);
            page.SetSelectionStampPinned(true);
            page.ShownList.SelectedIndex = 0;

            foreach (double viewport in new[] { 760d, 800, 830, 850, 874, 900, 950 })
            {
                BooruReviewTestPlatform.Resize(window, viewport);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(page.SelectionStampButton.IsEffectivelyVisible, $"Pinned stamp hidden at {viewport} DIP.");
                Assert.True(page.SelectionMoreButton.IsEffectivelyVisible, $"More hidden at {viewport} DIP.");
                double headerWidth = page.Header.Bounds.Width;
                Assert.True(headerWidth > 0);
                foreach (Control child in page.Header.Children.Where(control => control.IsEffectivelyVisible))
                    Assert.True(child.Bounds.Right <= headerWidth + 0.5,
                        $"Header group {child.Name} {child.Bounds} exceeded {headerWidth} DIP at viewport {viewport} DIP.");
                Point moreOrigin = page.SelectionMoreButton.TranslatePoint(default, page.Header)!.Value;
                Assert.True(moreOrigin.X + page.SelectionMoreButton.Bounds.Width <= headerWidth + 0.5,
                    $"More button right edge {moreOrigin.X + page.SelectionMoreButton.Bounds.Width} exceeded {headerWidth} DIP at viewport {viewport} DIP.");
            }
        }
        finally
        {
            window.Close();
            page?.Dispose();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
            ToolbarCustomization.Save = null;
            ToolbarCustomization.Load(previousLayouts);
            ToolbarCustomization.Save = previousSave;
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void QueueSweepInBothDirectionsFollowsStrictOrderAndRespectsPinsAndExplicitLabels()
    {
        // Unmodified test metrics: at 1163 DIP Manage groups lacks its label, so neither cleanup action may jump ahead.
        TaggingHeaderMetrics standard = HeaderMetrics();
        TaggingHeaderPlan at1163 = TaggingHeaderPlan.Resolve(standard, 1163, null);
        Assert.Equal(TaggingHeaderKind.A, at1163.Kind);
        Assert.Equal(1, at1163.QueueInline);
        Assert.Equal(0, at1163.QueueLabels);

        // Sweep every single DIP in both directions with Clear icon = 40 so all 7 stages are distinct.
        TaggingHeaderMetrics distinct = HeaderMetrics();
        distinct.Queue[2] = distinct.Queue[2] with { Widths = new(40, 136) };
        (int Inline, int Labels)[] expectedStages = [(0, 0), (1, 0), (1, 1), (3, 1), (7, 1), (7, 3), (7, 7)];
        AssertMonotonicSweep(distinct, 1069, 1500, expectedStages);

        // Pinning Clear queue puts Clear inline first without breaking monotonicity when Manage groups takes its label.
        TaggingHeaderMetrics pinnedClear = HeaderMetrics();
        pinnedClear.Queue[1] = pinnedClear.Queue[1] with { Widths = new(48, 132) };
        pinnedClear.Queue[2] = pinnedClear.Queue[2] with { Widths = new(40, 136), Pinned = true };
        (int Inline, int Labels)[] pinnedStages = [(0, 0), (4, 0), (5, 0), (5, 1), (7, 1), (7, 5), (7, 7)];
        AssertMonotonicSweep(pinnedClear, 1069, 1500, pinnedStages);

        // Explicit Icon label on Manage groups completes its stage without a label so Remove and Clear proceed.
        TaggingHeaderMetrics iconManage = HeaderMetrics();
        iconManage.Queue[0] = iconManage.Queue[0] with { Label = ToolbarItemLabel.Icon };
        iconManage.Queue[2] = iconManage.Queue[2] with { Widths = new(40, 136) };
        (int Inline, int Labels)[] iconManageStages = [(0, 0), (1, 0), (3, 0), (7, 0), (7, 2), (7, 6)];
        AssertMonotonicSweep(iconManage, 1069, 1500, iconManageStages);

        // Explicit Text label on Manage groups skips the icon-only stage and keeps optional actions waiting until it fits.
        TaggingHeaderMetrics textManage = HeaderMetrics();
        textManage.Queue[0] = textManage.Queue[0] with { Label = ToolbarItemLabel.Text };
        textManage.Queue[2] = textManage.Queue[2] with { Widths = new(40, 136) };
        (int Inline, int Labels)[] textManageStages = [(0, 0), (1, 1), (3, 1), (7, 1), (7, 3), (7, 7)];
        AssertMonotonicSweep(textManage, 1069, 1500, textManageStages);

        // Explicit Icon label on Remove finished does not block Clear queue from getting its label.
        TaggingHeaderMetrics iconRemove = HeaderMetrics();
        iconRemove.Queue[1] = iconRemove.Queue[1] with { Label = ToolbarItemLabel.Icon };
        iconRemove.Queue[2] = iconRemove.Queue[2] with { Widths = new(40, 136) };
        (int Inline, int Labels)[] iconRemoveStages = [(0, 0), (1, 0), (1, 1), (3, 1), (7, 1), (7, 5)];
        AssertMonotonicSweep(iconRemove, 1069, 1500, iconRemoveStages);

        static void AssertMonotonicSweep(TaggingHeaderMetrics metrics, int from, int to, (int Inline, int Labels)[] stages)
        {
            TaggingHeaderPlan? previous = null;
            List<int> seenUp = [];
            for (int width = from; width <= to; width++)
            {
                TaggingHeaderPlan current = TaggingHeaderPlan.Resolve(metrics, width, previous);
                Assert.Equal(TaggingHeaderKind.A, current.Kind);
                int stage = Array.IndexOf(stages, (current.QueueInline, current.QueueLabels));
                Assert.True(stage >= 0, $"Unexpected queue state ({current.QueueInline}, {current.QueueLabels}) growing at {width} DIP.");
                if (seenUp.Count == 0 || seenUp[^1] != stage)
                {
                    Assert.True(seenUp.Count == 0 || stage > seenUp[^1], $"Queue stage regressed growing at {width} DIP.");
                    seenUp.Add(stage);
                }
                previous = current;
            }
            Assert.Equal(Enumerable.Range(0, stages.Length), seenUp);

            List<int> seenDown = [];
            for (int width = to; width >= from; width--)
            {
                TaggingHeaderPlan current = TaggingHeaderPlan.Resolve(metrics, width, previous);
                Assert.Equal(TaggingHeaderKind.A, current.Kind);
                int stage = Array.IndexOf(stages, (current.QueueInline, current.QueueLabels));
                Assert.True(stage >= 0, $"Unexpected queue state ({current.QueueInline}, {current.QueueLabels}) shrinking at {width} DIP.");
                if (seenDown.Count == 0 || seenDown[^1] != stage)
                {
                    Assert.True(seenDown.Count == 0 || stage < seenDown[^1], $"Queue stage jumped shrinking at {width} DIP.");
                    seenDown.Add(stage);
                }
                previous = current;
            }
            Assert.Equal(Enumerable.Range(0, stages.Length).Reverse(), seenDown);
        }
    }

    [Fact]
    public void HeaderTabOrderMatchesReadingOrderForwardAndBackwardAcrossPlansAndModes() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(profile.Path, "media") }.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        TaggingPage? page = null;
        Button before = new() { Name = "BeforeHeader", Content = "Before" };
        Grid hostGrid = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        Window window = new() { Width = 1920, Height = 640, Content = hostGrid };
        try
        {
            Texts.SetLanguage("en");
            BooruComponentDispatcher.Wait(host.StartAsync());
            TagQueueItem[] items = Enumerable.Range(1, 201).Select(index => TaggingLayoutRhythmTests.Item() with
            {
                AssetId = "asset-" + index, MediaId = "media-" + index
            }).ToArray();
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync(items));
            BooruComponentDispatcher.Wait(host.SetTagQueueCursorAsync(25));
            page = new TaggingPage(host) { TagServices = host.SelectionTagServices() };
            page.StartTagging = _ => Task.CompletedTask;
            page.AddRequested = () => { };
            page.RestorePanelEnabled(true);
            Grid.SetRow(page, 1);
            hostGrid.Children.AddRange([before, page]);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.Filter = TaggingQueueFilter.All;
            ContextGestures.Settle(window);

            var plans = new HashSet<TaggingHeaderKind>();
            foreach (TaggingViewMode mode in new[] { TaggingViewMode.List, TaggingViewMode.Grid })
            {
                page.RestoreViewMode(mode);
                foreach (bool selected in new[] { false, true })
                {
                    if (selected) page.ShownList.SelectedIndex = 0;
                    else page.ClearSelection();
                    foreach (double width in new[] { 1920d, 950, 760, 640, 580, 520, 460, 440, 360, 1920 })
                    {
                        BooruReviewTestPlatform.Resize(window, width);
                        ContextGestures.Settle(window);
                        plans.Add(page.Header.Plan!.Kind);
                        if (width == 1920)
                        {
                            Assert.True(page.IsPanelShown);
                            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
                            Assert.True(page.Header.Bounds.Width + sidebar.Bounds.Width <= page.Bounds.Width);
                        }

                        ToggleButton activeView = mode == TaggingViewMode.Grid ? page.GridViewAction : page.ListViewAction;
                        ToggleButton inactiveView = mode == TaggingViewMode.Grid ? page.ListViewAction : page.GridViewAction;
                        Assert.True(activeView.IsTabStop && !inactiveView.IsTabStop);
                        Control[] candidates = [page.StartButton, page.AddButton, page.HelpButton, page.StampButton, page.GroupBox, page.FilterBox,
                            .. page.Actions.Children.OfType<Button>(), activeView, page.ColumnsButton, page.PanelToggle,
                            page.SelectionTagButton, page.SelectionDoneButton, page.SelectionStampButton,
                            page.SelectionClearButton, page.SelectionMoreButton];
                        Control[] stops = ReadingOrder(page.Header, candidates
                            .Where(control => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable && control.IsTabStop));
                        Assert.NotEmpty(stops);
                        if (width == 360)
                        {
                            Assert.Equal(TaggingHeaderKind.Wrapped, page.Header.Plan!.Kind);
                            Assert.Same(activeView, stops[0]);
                        }

                        Assert.True(before.Focus(NavigationMethod.Tab));
                        foreach (Control stop in stops)
                        {
                            Tab();
                            Assert.True(stop.IsFocused || stop.IsKeyboardFocusWithin,
                                $"{mode}/sel={selected}/{width}: Next expected {stop.Name}, found {(window.FocusManager?.GetFocusedElement() as Control)?.Name ?? "<none>"}.");
                        }
                        Tab();
                        Assert.True(page.ShownList.IsKeyboardFocusWithin, $"{mode}/sel={selected}/{width}: Tab after the header missed the results.");
                        Tab(RawInputModifiers.Shift);
                        Assert.True(stops[^1].IsKeyboardFocusWithin, $"{mode}/sel={selected}/{width}: Shift+Tab from the results missed {stops[^1].Name}.");
                        for (int i = stops.Length - 2; i >= 0; i--)
                        {
                            Control stop = stops[i];
                            Tab(RawInputModifiers.Shift);
                            Assert.True(stop.IsFocused || stop.IsKeyboardFocusWithin,
                                $"{mode}/sel={selected}/{width}: Previous expected {stop.Name}, found {(window.FocusManager?.GetFocusedElement() as Control)?.Name ?? "<none>"}.");
                        }
                        Tab(RawInputModifiers.Shift);
                        Assert.Same(before, window.FocusManager?.GetFocusedElement());
                    }
                }
            }
            Assert.All(Enum.GetValues<TaggingHeaderKind>(), kind => Assert.Contains(kind, plans));

            void Tab(RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
            }
        }
        finally
        {
            window.Close();
            page?.Dispose();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
            Texts.SetLanguage(previousLanguage);
        }

        static Control[] ReadingOrder(Control root, IEnumerable<Control> controls)
        {
            (Control Control, double CenterY, double Left)[] placed = controls
                .Select(control =>
                {
                    Point origin = control.TranslatePoint(default, root)!.Value;
                    return (Control: control, CenterY: origin.Y + control.Bounds.Height / 2, Left: origin.X);
                })
                .OrderBy(item => item.CenterY).ToArray();
            List<Control> ordered = new(placed.Length);
            int i = 0;
            while (i < placed.Length)
            {
                double rowY = placed[i].CenterY;
                int end = i + 1;
                while (end < placed.Length && Math.Abs(placed[end].CenterY - rowY) <= 4) end++;
                foreach (var item in placed[i..end].OrderBy(entry => entry.Left)) ordered.Add(item.Control);
                i = end;
            }
            return ordered.ToArray();
        }
    });

    private static TaggingHeaderPlan.TaggingHeaderPlacement Slot(TaggingHeaderPlan plan, TaggingHeaderGroup group) =>
        Assert.Single(plan.Placements, slot => slot.Group == group);
}
