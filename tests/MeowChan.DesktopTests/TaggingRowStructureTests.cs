using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using MeowChan.Tags;
using Semi.Avalonia;
using Ursa.Controls;
using Ursa.Themes.Semi;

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
    public void RealSemiItemCompleteOuterHeightIncludesPaddingAndSelectionBorder(bool compact, bool showPreview, bool selected, double expected) => WithPage(page =>
    {
        Application app = Application.Current!;
        app.Styles.Insert(0, new SemiTheme());
        app.Styles.Insert(1, new UrsaSemiTheme());
        page.RestorePreviewColumn(showPreview);
        page.List.ItemsSource = null;
        var config = new Config { CompactDensity = compact };
        var resources = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(resources,
            ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!);
        page.Resources.MergedDictionaries.Add(resources);
        TaggingQueueRowView row = new(showPreview: showPreview);
        // Real row and thumbnail geometry; isolate from native text shaping, which this non-window fixture does not initialize.
        foreach (TextBlock text in ((ILogical)row).GetLogicalDescendants().OfType<TextBlock>()) text.IsVisible = false;
        ListBoxItem item = new() { Content = row, IsSelected = selected };
        page.List.Items.Add(item);
        Root root = new() { Child = page };
        item.Theme = (ControlTheme)app.FindResource(typeof(ListBoxItem))!;
        item.ApplyStyling();
        item.ApplyTemplate();
        foreach (Control child in item.GetVisualDescendants().OfType<Control>().ToArray())
        {
            child.ApplyStyling();
            if (child is TemplatedControl templated) templated.ApplyTemplate();
        }
        try
        {
            item.Measure(new Size(1100, double.PositiveInfinity));
            item.Arrange(new Rect(0, 0, 1100, item.DesiredSize.Height));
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
            Assert.Equal(expected, presenter.Bounds.Height);
            Assert.Equal(expected, row.Bounds.Height);
        }
        finally { root.Child = null; }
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

    private static TaggingHeaderPlan.TaggingHeaderPlacement Slot(TaggingHeaderPlan plan, TaggingHeaderGroup group) =>
        Assert.Single(plan.Placements, slot => slot.Group == group);
}
