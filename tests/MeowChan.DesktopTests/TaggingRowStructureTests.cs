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
        Assert.Equal(2, root.RowDefinitions.Count);
        Assert.Equal(2, root.Children.Count);
        StackPanel sections = Find<StackPanel>(page, "TaggingSections");
        Assert.Equal(new[] { "TaggingQueueControls", "TaggingError" }, sections.Children.Select(c => c.Name));
        StackPanel queue = Find<StackPanel>(page, "TaggingQueueControls");
        TaggingHeader header = page.Header;
        Panel feedback = Find<Panel>(page, "TaggingFeedback");
        Border confirmation = Find<Border>(page, "TaggingClearConfirm");
        // The confirmation follows the header and its feedback, before the next major section.
        Assert.Equal(new Control[] { header, feedback, confirmation }, queue.Children);
        Assert.Contains(page.ClearYesButton, ((ILogical)confirmation).GetLogicalDescendants());
        Assert.Equal(new Control[] { page.StatusText, Find<Button>(page, "TaggingStampUndo") }, feedback.Children);
        Assert.Equal(new[] { "TaggingWalk", "TaggingAddAndHelp", "TaggingStamp", "TaggingResultFilters", "TaggingActions", "TaggingListPresentation" },
            header.Children.Select(c => c.Name));
        Assert.Same(page.Actions, header.Children[^2]);
        Grid walk = Assert.IsType<Grid>(header.Children[0]);
        Assert.Equal(new[] { "TaggingStart", "TaggingProgress" }, walk.Children.Select(c => c.Name));
        Assert.Equal(new[] { "TaggingProgressText", "TaggingProgressBar" }, Find<DockPanel>(page, "TaggingProgress").Children.Select(c => c.Name));
        Assert.Contains(page.ProgressText, ((ILogical)header).GetLogicalDescendants());
        ActionToolBar quickActions = Assert.IsType<ActionToolBar>(header.Children[1]);
        Assert.Equal(new Control[] { page.AddButton, page.HelpButton }, quickActions.Items.Cast<Control>());
        Assert.Equal(new Control[] { page.GroupManageButton, page.ClearDoneButton, page.ClearButton }, page.Actions.Items.Cast<Control>());
        Assert.DoesNotContain(((ILogical)header).GetLogicalDescendants().OfType<Control>(), control => control.Name == "TaggingResultCount");
        Assert.DoesNotContain(((ILogical)page).GetLogicalDescendants().OfType<Control>(), c => c.Name is "TaggingKeysHint" or "TaggingBrowseHint" or "TaggingSecondaryToolbar");
        Grid listArea = Find<Grid>(page, "TaggingListArea");
        Assert.Equal(new[] { "TaggingSelectionBar", "TaggingListSurface" }, listArea.Children.Select(c => c.Name));
        Assert.Equal(new[] { 0, 1 }, listArea.Children.Select(Grid.GetRow));
        Grid filters = Find<Grid>(page, "TaggingResultFilters");
        Assert.Equal(new Control[] { page.GroupBox, page.FilterBox }, filters.Children);
        Assert.Equal(8, filters.ColumnSpacing);
        Assert.Equal(OverflowMode.Always, ToolBar.GetOverflowMode(page.GroupManageButton));
        Assert.True(page.GroupManageButton.GetValue(ActionToolBar.PreferOverflowProperty));
        ActionToolBar presentation = Find<ActionToolBar>(page, "TaggingListPresentation");
        var slot = Assert.IsType<SidebarToggleGroup>(presentation.Items[^1]);
        Assert.Equal(new Control[] { page.ViewSwitch, page.ColumnsButton, slot }, presentation.Items.Cast<Control>());
        Assert.Equal(ToolBarPanelSlot.Right, ActionToolBar.GetPanelSlot(slot));
        Assert.Same(page.PanelToggle, Assert.Single(slot.Children));
        page.ReadPanelLayout = () => MediaPageLayout.Standard with { PanelSide = MediaPanelSide.Left };
        page.ApplyPanelLayout();
        Assert.Same(slot, presentation.Items[^1]);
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

    [Fact]
    public void IdenticalGroupsWrapAccordingToTheirOwnMeasuredSizesNotAWindowBreakpoint() => BooruComponentDispatcher.Run(() =>
    {
        TaggingControlRow row = new();
        Border first = new() { Width = 240, Height = 32 };
        Border second = new() { Width = 180, Height = 32 };
        Border presentation = new() { Width = 160, Height = 32 };
        row.Children.Add(first); row.Children.Add(second); row.Children.Add(presentation);
        Layout(row, 620);
        Assert.Equal(0, presentation.Bounds.Y);
        Assert.Equal(612, presentation.Bounds.Right);
        row.TrailingChild = presentation;
        Layout(row, 620);
        Assert.Equal(620, presentation.Bounds.Right);
        Layout(row, 600);
        Assert.Equal(40, presentation.Bounds.Y); // sum = 612: wrap, even far below the old 1100 threshold.
        first.Width = 280;
        Layout(row, 640);
        Assert.Equal(40, presentation.Bounds.Y); // same controls, same viewport, different content size.
        first.Width = 200;
        Layout(row, 640);
        Assert.Equal(0, presentation.Bounds.Y);
        Layout(row, 580);
        Assert.Equal(0, presentation.Bounds.Y); // measured total is now 572.
        Assert.Equal(new Control[] { first, second, presentation }, row.Children);
    });

    [Fact]
    public void HeaderKeepsTheViewControlsRightAndRestoresLabelsWithEightDipToSpare() => BooruComponentDispatcher.Run(() =>
    {
        Border walk = new() { MinWidth = 330, Height = 32 };
        Border actions = new() { Width = 120, Height = 32 };
        Border stamp = new() { Height = 32 };
        Border filters = new() { Width = 240, MinWidth = 240, Height = 32 };
        Border more = new() { Width = 32, Height = 32 };
        Border views = new() { Height = 32 };
        TaggingHeader header = new(walk, actions, stamp, filters, more, views,
            compact => stamp.Width = compact ? 100 : 130, compact => views.Width = compact ? 80 : 180, _ => { });

        Layout(header, 652);
        Assert.Equal(180, views.Bounds.Width);
        Assert.Equal(652, views.Bounds.Right);
        Assert.Equal(40, views.Bounds.Top);
        Assert.Equal(330, walk.Bounds.Width);
        Assert.Equal(346, actions.Bounds.Left);

        Layout(header, 629);
        Assert.Equal(80, views.Bounds.Width);
        Assert.Equal(130, stamp.Bounds.Width);
        Layout(header, 637);
        Assert.Equal(80, views.Bounds.Width);
        Layout(header, 638);
        Assert.Equal(180, views.Bounds.Width);

        walk.MinWidth = 548;
        Layout(header, 648);
        Assert.Equal(40, actions.Bounds.Top);
        Assert.Equal(actions.Bounds.Top, stamp.Bounds.Top);
        Assert.Equal(actions.Bounds.Top, views.Bounds.Top);
        Assert.Equal(648, views.Bounds.Right);

        walk.MinWidth = 330;
        Layout(header, 416);
        Assert.Equal(100, stamp.Bounds.Width);
        Assert.Equal(40, actions.Bounds.Top);
        Assert.Equal(40, stamp.Bounds.Top);
        Assert.Equal(80, filters.Bounds.Top);
        Assert.Equal(filters.Bounds.Top, views.Bounds.Top);
        Assert.Equal(416, views.Bounds.Right);
        Assert.True(more.Bounds.Right + TaggingHeader.GroupSpacing <= views.Bounds.Left);
        Assert.Equal(new Control[] { walk, actions, stamp, filters, more, views }, header.Children);
    });

    [Fact]
    public void TheResumeLabelYieldsBeforeAddAndHelpLeaveTheFirstLine() => BooruComponentDispatcher.Run(() =>
    {
        Border walk = new() { Height = 32 };
        Border actions = new() { Width = 150, Height = 32 };
        Border stamp = new() { Width = 130, Height = 32 };
        Border filters = new() { Width = 240, MinWidth = 240, Height = 32 };
        Border more = new() { Width = 32, Height = 32 };
        Border views = new() { Width = 125, Height = 32 };
        TaggingHeader header = new(walk, actions, stamp, filters, more, views,
            _ => { }, _ => { }, excess => walk.MinWidth = Math.Max(400, 630 - excess));

        Layout(header, 736);
        Assert.Equal(570, walk.Bounds.Width);
        Assert.Equal(0, actions.Bounds.Top);
        Assert.Equal(40, stamp.Bounds.Top);
        Assert.Equal(40, views.Bounds.Top);

        Layout(header, 520);
        Assert.Equal(520, walk.Bounds.Width);
        Assert.Equal(40, actions.Bounds.Top);
    });

    [Fact]
    public void WrapHysteresisPreventsOnePixelResizeFlickerWithoutReparentingOrOverlap() => BooruComponentDispatcher.Run(() =>
    {
        TaggingControlRow row = new();
        Border first = new() { Width = 300, Height = 32 };
        Border second = new() { Width = 200, Height = 32 };
        row.Children.Add(first); row.Children.Add(second);
        Layout(row, 600);
        Assert.Equal(0, second.Bounds.Y);
        Layout(row, 515);
        Assert.Equal(40, second.Bounds.Y);
        foreach (double width in new double[] { 516, 517, 515, 531, 516, 531 })
        {
            Layout(row, width);
            Assert.Equal(40, second.Bounds.Y);
            Assert.Same(row, second.Parent);
        }
        Layout(row, 532); // measured 516 + a 16-dip group-gap of hysteresis.
        Assert.Equal(0, second.Bounds.Y);
        foreach (double width in new double[] { 531, 517, 516 })
        {
            Layout(row, width);
            Assert.Equal(0, second.Bounds.Y);
            Assert.True(first.Bounds.Right + row.GroupSpacing <= second.Bounds.Left);
        }
    });

    private static void Layout(Panel row, double width)
    {
        row.InvalidateMeasure();
        row.Measure(new Size(width, double.PositiveInfinity));
        row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
    }
}
