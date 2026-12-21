using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>
/// Narrow-window sweep (Tom, 16.11.2026: "find and fix every place where headings and texts vanish into nowhere in small windows"). His example:
/// the Sources page at about 967 × 700, where the header's action row ("Show [Sources ▾] [+ Add plugin…] [Refresh status] [Open plugin folder]
/// [Review bundled repairs] [?]") took the whole width, so the title column of the "*,Auto" grid was 0 dip wide and the title block (MinWidth 200)
/// was centred on it: pushed out of the window to the left, the start of every line cut off. The shared <see cref="PageHeader"/> measures the
/// action row and stacks it under the title when the title would get less than its room. Layout runs without an Avalonia application (plain
/// borders with fixed widths stand for the texts, as in <see cref="HeaderBarContractTests"/>). The XAML pages are checked in their markup;
/// the code-built Media and Tagging headers are checked in a headless window with the workspace styles and text shaper.
/// </summary>
[Collection("Avalonia global state")]
public sealed class PageHeaderContractTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string ControlsNs = "clr-namespace:MeowChan.Desktop.Controls";

    private static Border Box(double width, double height = 32) => new() { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>A title block: the title (180 dip) over a subtitle whose single line is <paramref name="subtitle"/> dip long.</summary>
    private static StackPanel Title(double subtitle = 600) => new() { Spacing = 4, Children = { Box(180, 28), Box(subtitle, 20) } };

    /// <summary>An action row like the Sources one: <paramref name="count"/> buttons of 130 dip, 8 apart, wrapping.</summary>
    private static WrapPanel Actions(int count = 6)
    {
        WrapPanel row = new() { ItemSpacing = 8, LineSpacing = 8, VerticalAlignment = VerticalAlignment.Top };
        for (int index = 0; index < count; index++) row.Children.Add(Box(130));
        PageHeader.SetRole(row, PageHeaderRole.Actions);
        return row;
    }

    private static PageHeader Header(Control title, params Control[] rest)
    {
        PageHeader header = new();
        header.Children.Add(title);
        foreach (Control control in rest) header.Children.Add(control);
        return header;
    }

    private static void Layout(Control control, double width)
    {
        control.Measure(new Size(width, double.PositiveInfinity));
        control.Arrange(new Rect(0, 0, width, control.DesiredSize.Height));
    }

    [Theory]
    // available, actions, title natural, expected: the title keeps 280 dip beside the actions or the header stacks.
    [InlineData(1356, 820, 600, false)]  // a wide window: 524 dip for the title
    [InlineData(943, 820, 600, true)]    // Tom's 967 dip window: 111 dip would be left, the old grid gave the title nothing at all
    [InlineData(1112, 820, 600, false)]  // exactly 280 left
    [InlineData(1111, 820, 600, true)]   // one dip less
    [InlineData(600, 300, 120, false)]   // a short title alone needs only its own width
    [InlineData(600, 0, 600, false)]     // no visible action: nothing to stack
    public void TheDecisionKeepsTheTitleItsRoomOrStacks(double available, double actions, double title, bool stacked) =>
        Assert.Equal(stacked, PageHeader.ShouldStack(available, actions, title, PageHeader.DefaultTitleMinWidth, PageHeader.DefaultSpacing));

    [Fact]
    public void AnUnboundedRowNeverStacksAndAFixedBreakpointStacksBelowItsWidth()
    {
        Assert.False(PageHeader.ShouldStack(double.PositiveInfinity, 2000, 600, 280, 12));
        // The Plugins page keeps its documented 900 dip page breakpoint (876 dip of header) on top of the fit.
        Assert.True(PageHeader.ShouldStack(875, 200, 600, 280, 12, stackBelowWidth: 876));
        Assert.False(PageHeader.ShouldStack(876, 200, 600, 280, 12, stackBelowWidth: 876));
    }

    [Fact]
    public void AWideHeaderPutsTheActionsTopRightAndGivesTheTitleTheRest()
    {
        StackPanel title = Title();
        WrapPanel actions = Actions();
        Border count = Box(60, 16);
        PageHeader.SetRole(count, PageHeaderRole.Aside);
        PageHeader header = Header(title, actions, count);
        Layout(header, 1356);
        Assert.False(header.IsStacked);
        Assert.Equal(0, title.Bounds.Left, 1);
        Assert.Equal(1356 - 820 - PageHeader.DefaultSpacing, title.Bounds.Width, 1);
        Assert.Equal(1356, actions.Bounds.Right, 1);
        Assert.Equal(32, actions.Bounds.Height, 1); // one line
        Assert.Equal(0, Grid.GetRow(actions));
        // The count stands right-aligned under the actions.
        Assert.Equal(1356, count.Bounds.Right, 1);
        Assert.True(count.Bounds.Top >= actions.Bounds.Bottom - 0.5);
    }

    [Fact]
    public void TomsSourcesHeaderAt967DipStacksAndTheTitleStartsAtTheLeftEdgeOnTheFullWidth()
    {
        // The regression: the title block had MinWidth 200 in a 0 dip column and was centred, i.e. its left edge stood at about -100 dip.
        StackPanel title = Title();
        title.MinWidth = 200;
        WrapPanel actions = Actions(8);
        Border count = Box(60, 16);
        PageHeader.SetRole(count, PageHeaderRole.Aside);
        PageHeader header = Header(title, actions, count);
        Layout(header, 943);
        Assert.True(header.IsStacked);
        Assert.Equal(0, title.Bounds.Left, 1);
        Assert.Equal(943, title.Bounds.Width, 1);
        // Title, then the count, then the actions, all at the start edge; the actions wrap inside the row instead of running out of it.
        Assert.Equal(2, Grid.GetRow(actions));
        Assert.Equal(1, Grid.GetRow(count));
        Assert.Equal(0, count.Bounds.Left, 1);
        Assert.True(count.Bounds.Top >= title.Bounds.Bottom - 0.5);
        Assert.Equal(0, actions.Bounds.Left, 1);
        Assert.True(actions.Bounds.Top >= count.Bounds.Bottom + PageHeader.StackedActionsGap - 0.5);
        Assert.True(actions.Bounds.Right <= 943 + 0.5, $"actions {actions.Bounds} run out of the 943 dip row");
        Assert.True(actions.Bounds.Height > 32, "eight 130 dip buttons should take a second line at 943 dip");
    }

    [Theory]
    [InlineData(616)] // the compact shell minimum (640) minus the page inset
    [InlineData(736)] // the normal shell minimum (760) minus the page inset
    [InlineData(943)]
    [InlineData(1356)]
    public void AtEveryWidthEveryPartStaysInsideTheRow(double width)
    {
        StackPanel title = Title();
        WrapPanel actions = Actions();
        PageHeader header = Header(title, actions);
        Layout(header, width);
        foreach (Control part in new Control[] { title, actions })
        {
            Assert.True(part.Bounds.Left >= -0.5, $"{part.GetType().Name} {part.Bounds} starts left of the row at {width} dip");
            Assert.True(part.Bounds.Right <= width + 0.5, $"{part.GetType().Name} {part.Bounds} ends right of the row at {width} dip");
        }
        Assert.True(title.Bounds.Width >= Math.Min(PageHeader.DefaultTitleMinWidth, width) - 0.5);
    }

    [Fact]
    public void WideningAgainPutsTheActionsBackBesideTheTitle()
    {
        StackPanel title = Title();
        WrapPanel actions = Actions();
        PageHeader header = Header(title, actions);
        Layout(header, 700);
        Assert.True(header.IsStacked);
        Assert.Equal(new Thickness(0, PageHeader.StackedActionsGap, 0, 0), actions.Margin);
        Layout(header, 1400);
        Assert.False(header.IsStacked);
        Assert.Equal(0, Grid.GetRow(actions));
        Assert.True(Grid.GetColumn(actions) > Grid.GetColumn(title));
        Assert.Equal(default(Thickness), actions.Margin);
        Assert.Equal(HorizontalAlignment.Right, actions.HorizontalAlignment);
    }

    [Theory]
    [InlineData(0, 1112)]
    [InlineData(1200, 1200)]
    public void TheHeaderKeepsItsRowInsideTheBandEvenAfterAnUnboundedProbe(double stackBelowWidth, double inlineNeed)
    {
        WrapPanel actions = Actions();
        PageHeader header = Header(Title(), actions);
        header.TitleMinWidth = 280;
        header.StackBelowWidth = stackBelowWidth;

        AtWidth(inlineNeed + 35, stacked: false);
        AtWidth(inlineNeed, stacked: false);
        AtWidth(inlineNeed - 1, stacked: true);
        AtWidth(inlineNeed, stacked: true);
        AtWidth(inlineNeed + 15, stacked: true);
        header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        AtWidth(inlineNeed + 15, stacked: true);
        AtWidth(inlineNeed + 16, stacked: false);
        AtWidth(inlineNeed, stacked: false);

        void AtWidth(double width, bool stacked)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                header.InvalidateMeasure();
                Layout(header, width);
                Assert.Equal(stacked, header.IsStacked);
                Assert.Equal(stacked ? 2 : 0, Grid.GetRow(actions));
            }
        }
    }

    [Theory]
    [InlineData(424, true)]
    [InlineData(1100, false)]
    public void HelpStaysOnTheRightAndOnlyActionsWrap(double width, bool stacked)
    {
        WrapPanel actions = Actions(5);
        Border help = Box(32);
        PageHeader.SetRole(help, PageHeaderRole.Help);
        PageHeader header = Header(Title(), actions, help);

        Layout(header, width);

        Assert.Equal(stacked, header.IsStacked);
        Assert.Equal(width, help.Bounds.Right, 1);
        Assert.Equal(32, help.Bounds.Height, 1);
        Assert.True(actions.Bounds.Right <= help.Bounds.Left - 8 + 0.5);
        Assert.Equal(stacked, actions.Bounds.Height > 32);
        Assert.Equal(actions.Bounds.Y + actions.Children[^1].Bounds.Bottom, help.Bounds.Bottom, 1);
    }

    [Fact]
    public void HelpKeepsTheRightEdgeWhenTheActionsAreHidden()
    {
        StackPanel title = Title();
        WrapPanel actions = Actions();
        actions.IsVisible = false;
        Border help = Box(32);
        PageHeader.SetRole(help, PageHeaderRole.Help);
        PageHeader header = Header(title, actions, help);

        Layout(header, 616);

        Assert.False(header.IsStacked);
        Assert.Equal(616, help.Bounds.Right, 1);
        Assert.Equal(616 - 32 - PageHeader.DefaultSpacing, title.Bounds.Width, 1);
    }

    [Fact]
    public void AHiddenActionRowTakesNoRoomAndTheTitleGetsTheWholeRow()
    {
        StackPanel title = Title();
        WrapPanel actions = Actions();
        actions.IsVisible = false;
        PageHeader header = Header(title, actions);
        Layout(header, 616);
        Assert.False(header.IsStacked);
        Assert.Equal(616, title.Bounds.Width, 1);
    }

    [Fact]
    public void AHeaderBarContentThatCannotShrinkKeepsItsStartEdgeInsteadOfBeingCentredUnderTheBackSlot()
    {
        Border back = Box(100), content = new() { Height = 32, MinWidth = 300 }, more = Box(40);
        HeaderBar bar = HeaderBar.Create(back, content, more);
        bar.Measure(new Size(360, 40));
        bar.Arrange(new Rect(0, 0, 360, 40));
        // 360 - 100 - 24 - 40 - 16 = 180 dip of room for a 300 dip minimum: the content starts after the back gap and overflows to the end.
        Assert.Equal(back.Bounds.Right + HeaderBar.BackGap, content.Bounds.Left, 1);
        Assert.Equal(300, content.Bounds.Width, 1);
        Assert.Equal(300, HeaderBar.ContentFloor(content), 1);
    }

    [Theory]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsPageHeader", "Context,Actions,More")]
    [InlineData("Desktop/Views/Status/StatusPage.axaml", "StatusPageHeader", "LeadingTabs,More")]
    public void WorkspaceToolbarHeadersOwnPlacementAndHaveOneMoreSlot(string file, string name, string roles)
    {
        XElement header = Assert.Single(XDocument.Load(Root(file)).Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Equal(XName.Get("PageHeader", ControlsNs), header.Name);
        Assert.Equal("36", (string?)header.Attribute("MaxHeight"));
        Assert.Null(header.Attribute("StackBelowWidth"));
        Assert.Null(header.Attribute("ColumnDefinitions"));
        Assert.Equal(roles.Split(','),
            header.Elements().Select(child => (string?)child.Attribute(XName.Get("PageHeader.Role", ControlsNs))).ToArray());
        foreach (XElement child in header.Elements())
            Assert.DoesNotContain(child.Attributes(), a => a.Name.LocalName is "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan");
        Assert.DoesNotContain(header.Descendants(), e => ((string?)e.Attribute("Classes") ?? "").Split(' ').Contains("page-title"));
    }

    [Fact]
    public void TheArchiveSplitOccupiesTheFirstRowWithReaderActionsAndAListMenu()
    {
        XElement page = XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Root!;
        XElement Named(string name) => Assert.Single(page.Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        XElement root = Named("ArchiveRoot");
        Assert.Equal("*,0", (string?)root.Attribute("RowDefinitions"));
        XElement split = Named("ArchiveSplit");
        Assert.Same(root, split.Parent);
        Assert.Null(split.Attribute("Grid.Row"));
        Assert.DoesNotContain(root.Elements(), child => child.Name == XName.Get("PageHeader", ControlsNs));
        Assert.Contains(Named("ArchiveListPane"), Named("ArchivePageMenu").Ancestors());
        XElement toolbar = Named("ReaderToolbar");
        foreach (string action in new[] { "ArchivePostLinkOpen", "RefreshArchiveButton", "ReaderCopyPostLink", "ArchiveReaderPageMenu" })
            Assert.Same(toolbar, Named(action).Parent);
        Assert.Single(page.Descendants().Where(e => (string?)e.Attribute(X + "Name") == "ArchiveReaderTitle"));
    }

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    [InlineData(640)]
    public void TheMediaSearchLeadsTheOneHeaderRowAndThePanelSwitchesEndIt(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("de");
        MediaPage page = new(_ => throw new InvalidOperationException("The header does not need archive data."));
        Window window = new() { Width = width, Height = 640, Content = page };
        int openings = 0;
        page.AttachManagedImages(() => { openings++; return Task.CompletedTask; },
            (_, _, _) => throw new InvalidOperationException("This test only opens the manager."));
        try
        {
            page.IsAvailable = true;
            window.Show();
            LayoutAtWidth(window, page, width);
            Grid toolbar = page.ToolbarRow;
            StackPanel header = Assert.Single(toolbar.GetVisualAncestors().OfType<StackPanel>(), panel => panel.Classes.Contains("workspace-page-header"));
            Assert.Equal(Orientation.Vertical, header.Orientation);
            // No row of its own for the page actions: the search row is the first row of the page.
            Assert.Same(toolbar, header.Children[0]);
            PageHeader titleBar = Assert.Single(header.GetVisualDescendants().OfType<PageHeader>(), item => item.Name == "MediaTitleBar");
            Assert.Same(toolbar, titleBar.Parent);
            TrimTipTextBlock context = Assert.Single(titleBar.Children.OfType<TrimTipTextBlock>());
            string longContext = string.Join(" · ", Enumerable.Repeat("812 results", 80));
            context.Text = longContext;
            LayoutAtWidth(window, page, width);

            Button more = Assert.Single(titleBar.Children.OfType<Button>(), button => AutomationProperties.GetAutomationId(button) == "MediaMore");
            Assert.StartsWith(Texts.T("workview.pageActions", Texts.T("nav.media")), AutomationProperties.GetName(more));
            Assert.Same(more, Assert.Single(header.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible
                && button.Name is "MediaMore" or "MediaSelectionMore"));
            Assert.False(titleBar.IsStacked);
            Assert.InRange(titleBar.Bounds.Height, 1, 36);
            Assert.InRange(BoundsWithin(more, titleBar).Right, titleBar.Bounds.Width - 1, titleBar.Bounds.Width + 1);
            if (context.IsEffectivelyVisible)
            {
                Assert.True(context.IsTrimmed);
                Assert.Equal(longContext, ToolTip.GetTip(context));
            }
            Assert.DoesNotContain(titleBar.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text == Texts.T("nav.media"));
            Assert.Equal(MediaToolbarLayout.For(toolbar.Bounds.Width), page.ToolbarLevel);

            // Search, filter and order lead. The page menu stands before View and the joined panel switches.
            Control Tool(string name) => Assert.Single(toolbar.GetVisualDescendants().OfType<Control>(), child => child.Name == name);
            Control search = Tool("MediaNameFilter"), switches = Tool("MediaSidebarToggles");
            bool orderInMenu = width == 640;
            Assert.Equal(!orderInMenu, Tool("MediaSort").IsEffectivelyVisible);
            Assert.Equal(!orderInMenu, Tool("MediaSortDirection").IsEffectivelyVisible);
            Control[] tools = new[] { "MediaNameFilter", "MediaFilters", "MediaSort", "MediaSortDirection", "MediaMore", "MediaLayout", "MediaSidebarToggles" }
                .Where(name => !orderInMenu || name is not ("MediaSort" or "MediaSortDirection"))
                .Select(Tool).Where(tool => tool.Name != "MediaLayout" || tool.IsEffectivelyVisible).ToArray();
            Rect[] slots = tools.Select(tool => BoundsWithin(tool, toolbar)).ToArray();
            Rect first = slots[0];
            Assert.True(first.Top < first.Height, $"The search is not on the first line at {width} DIP: {first}.");
            Assert.True(first.Width >= 160, $"The search is squeezed to {first.Width} DIP at {width} DIP.");
            foreach ((Rect before, Rect after) in slots.Zip(slots.Skip(1)))
            {
                bool sameLine = after.Top < before.Bottom - 1 && before.Top < after.Bottom - 1;
                Assert.True(sameLine ? before.Right <= after.Left + 0.5 : after.Top >= before.Bottom - 0.5,
                    $"Media header controls overlap at {width} DIP: {before}, {after}.");
            }
            Assert.InRange(slots[^1].Right, toolbar.Bounds.Width - 1, toolbar.Bounds.Width + 1);
            Assert.All(slots, slot => Assert.True(slot.Top < first.Bottom - 1 && first.Top < slot.Bottom - 1,
                $"A header control left the search line at {width} DIP: {slot}."));
            Assert.InRange(toolbar.Bounds.Height, 1, 44);
            if (width >= 1280) Assert.True(page.LayoutButton.IsEffectivelyVisible);

            // Library upkeep is an entry of the page menu beside the recycle bin, not a button on an otherwise empty row.
            Button open = Assert.Single(titleBar.GetVisualDescendants().OfType<Button>(), item => item.Name == "MediaManagedImages");
            Assert.False(open.IsEffectivelyVisible);
            Assert.Contains("media.toolbar.managed-images", page.HeaderMoreIds);
            window.Activate();
            Assert.True(more.Focus(NavigationMethod.Tab));
            MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            MenuItem? sortMenu = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "MediaSortSubmenu");
            if (orderInMenu)
            {
                Assert.NotNull(sortMenu);
                Assert.Contains(sortMenu.Items.OfType<MenuItem>(), item => item.GroupName == "MediaSort" && item.IsChecked);
                Assert.Equal(2, sortMenu.Items.OfType<MenuItem>().Count(item => item.GroupName == "MediaSortDirection"));
            }
            else Assert.Null(sortMenu);
            MenuItem entry = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaManagedImages");
            Assert.Equal("Verwaltete Bilder…", entry.Header);
            Assert.True(menu.Items.OfType<MenuItem>().Count() > 1);
            entry.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, openings);
            menu.Hide();
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(1920, false, false)]
    [InlineData(1280, false, false)]
    [InlineData(1280, true, true)]
    [InlineData(800, false, true)]
    [InlineData(760, false, true)]
    [InlineData(640, false, true)]
    public void TaggingStartsWithThePrimaryActionAndKeepsTheEndGroupOnTheFirstLine(double width, bool panel, bool wraps) =>
        WithTaggingPage(width, async (host, page, window) =>
        {
            page.ReadPanelLayout = () => MediaPageLayout.Standard with { PanelWidth = 360, PanelSide = MediaPanelSide.Right };
            page.ConfigurePanelInfo(ReaderMediaPreferences.From(host.Config) with { TaggingPagePanelClosedWide = !panel });
            page.RestorePanelEnabled(panel);
            TagQueueItem reviewed = Item(1), pending = Item(2);
            await host.EnqueueTagQueueAsync([reviewed, pending]);
            await host.SetTagQueueStatesAsync([KeyValuePair.Create(reviewed.Key, TagQueueState.Done)]);
            await page.ActivateAsync();
            LayoutAtWidth(window, page, width);

            Assert.False(page.IsBusy);
            Assert.False(page.ErrorPanel.IsEffectivelyVisible);
            Assert.Equal(new[] { reviewed.Key, pending.Key }, page.Queue.Items.Select(item => item.Key));
            Assert.Equal(1, page.Queue.Done);
            Assert.Equal(1, page.Queue.Open);
            Assert.True(page.StartButton.IsEffectivelyEnabled);
            Assert.Contains("primary", page.StartButton.Classes);

            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), child => child.IsSet(PageHeader.RoleProperty));
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), child => child.Name == "TaggingTitle");
            TaggingHeader header = page.Header;
            BoundsWithin(header, page);
            Assert.Equal(panel, page.IsPanelShown);
            StackPanel queueControls = Assert.IsType<StackPanel>(header.Parent);
            Assert.Equal("TaggingQueueControls", queueControls.Name);
            Assert.Same(header, queueControls.Children[0]);
            StackPanel sections = Assert.IsType<StackPanel>(queueControls.Parent);
            Assert.Equal("TaggingSections", sections.Name);
            Grid body = Assert.IsType<Grid>(sections.Parent);
            Control listColumn = Assert.Single(body.Children, child => child.Name == "TaggingListColumn");
            Assert.Contains(listColumn, page.List.GetVisualAncestors());
            Assert.Equal(Grid.GetColumn(listColumn), Grid.GetColumn(sections));
            Assert.True(BoundsWithin(sections, body).Bottom <= BoundsWithin(listColumn, body).Top + 0.5);
            Assert.False(header.HasPendingProjection);
            TaggingHeaderPlan plan = Assert.IsType<TaggingHeaderPlan>(header.Plan);
            TaggingHeaderPair walk = Assert.IsType<TaggingHeaderPair>(header.Children[0]);
            Assert.Equal(new[] { "TaggingStart", "TaggingProgress" }, walk.Children.Select(child => child.Name));
            Assert.Same(page.StartButton, walk.Children[0]);
            string startText = Texts.T("tagging.page.continue", 2);
            Assert.Equal(startText, AutomationProperties.GetName(page.StartButton));
            TextBlock startLabel = Assert.Single(page.StartButton.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == startText);
            DockPanel progress = Assert.IsAssignableFrom<DockPanel>(walk.Children[1]);
            Rect startBounds = BoundsWithin(page.StartButton, header), progressBounds = BoundsWithin(progress, header);
            AssertTextFits(startLabel, BoundsWithin(startLabel, page.StartButton));
            Assert.InRange(startBounds.Left, 0, 0.5);
            Assert.True(startBounds.Right <= progressBounds.Left + 0.5);

            ProgressBar track = Assert.Single(progress.Children.OfType<ProgressBar>(),
                control => AutomationProperties.GetAutomationId(control) == "TaggingProgressBar");
            Assert.Equal(50d, track.Value);
            Assert.Equal("1/2", page.ProgressText.Text);
            Rect trackBounds = BoundsWithin(track, progress), countBounds = BoundsWithin(page.ProgressText, progress);
            double minimum = width == 640 && (plan.Kind is TaggingHeaderKind.C or TaggingHeaderKind.Wrapped)
                ? TaggingHeaderSettings.ProgressTrackFloor : TaggingHeaderSettings.ProgressTrackMin;
            Assert.InRange(trackBounds.Width, minimum - 1, TaggingHeaderSettings.ProgressTrackMax + 1);
            Assert.InRange(trackBounds.Width, plan.Track - 1, plan.Track + 1);
            Assert.InRange(countBounds.Left - trackBounds.Right, 3, 5);
            AssertTextFits(page.ProgressText, countBounds);

            Control presentation = Assert.Single(header.Children, group => group.Name == "TaggingListPresentation");
            Rect last = BoundsWithin(presentation, header);
            Assert.InRange(Math.Abs(last.Center.Y - startBounds.Center.Y), 0, 1);
            int filterLine = Assert.Single(plan.Placements, slot => slot.Group == TaggingHeaderGroup.Filters).Row;
            Assert.Equal(filterLine > 0, page.GroupBox.TranslatePoint(default, header)!.Value.Y >= walk.Bounds.Bottom - 1);
            Assert.Equal(wraps, page.GroupBox.TranslatePoint(default, header)!.Value.Y >= walk.Bounds.Bottom - 1);
            BoundsWithin(page.FilterBox, header);
            Assert.InRange(BoundsWithin(page.PanelToggle, header).Right, header.Bounds.Width - 1, header.Bounds.Width + 1);
            Assert.Equal(page.QueueOverflowCount > 0, page.SelectionMoreButton.IsEffectivelyVisible);
            Assert.Equal(page.QueueOverflowCount, page.HeaderMenuModel()?.Entries.Count() ?? 0);
            Assert.All(page.Actions.Children.OfType<Button>(), action =>
                Assert.NotEqual(action.IsEffectivelyVisible, page.IsQueueOverflowed(action)));
            Rect[] groups = header.Children.Where(group => group.IsEffectivelyVisible).Select(group => BoundsWithin(group, header)).ToArray();
            for (int i = 0; i < groups.Length; i++)
                Assert.All(groups.Skip(i + 1), after => Assert.False(after.Intersects(groups[i]), $"Tagging groups overlap at {width} DIP: {groups[i]}, {after}."));

            TagQueueItem Item(int number) => new(new ResourceId("4chan", "g", "123"), host.ProfileDirectory,
                "asset-" + number, number.ToString("x64"), 100, "media-" + number, "original", "1",
                null, null, null, false, null, $"file-{number}.png", SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch);
        });

    [Fact]
    public void TaggingShowsTheEmptyStateWithoutAZeroProgressLine() =>
        WithTaggingPage(640, async (_, page, window) =>
        {
            DockPanel progress = Assert.IsAssignableFrom<DockPanel>(page.ProgressText.Parent);
            Assert.Empty(page.Queue.Items);
            Assert.False(progress.IsEffectivelyVisible);
            Assert.False(page.EmptyText.IsEffectivelyVisible);

            await page.ActivateAsync();
            LayoutAtWidth(window, page, 640);

            Assert.Empty(page.Queue.Items);
            Assert.False(page.StartButton.IsEffectivelyEnabled);
            Assert.False(page.ErrorPanel.IsEffectivelyVisible);
            Assert.True(page.EmptyText.IsEffectivelyVisible);
            Assert.Equal(Texts.T("tagging.page.empty.queue"), page.EmptyText.Text);
            Assert.False(progress.IsEffectivelyVisible);
        });

    private static void WithTaggingPage(double width, Func<DesktopSessionHost, TaggingPage, Window, Task> exercise) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1 }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await host.StartAsync();
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        using TaggingPage page = new(host) { StartTagging = _ => Task.CompletedTask };
        page.RestorePanelEnabled(false);
        Window window = new() { Width = width, Height = 640, Content = page };
        try
        {
            window.Show();
            await exercise(host, page, window);
        }
        finally { window.Close(); }
    });

    private static void LayoutAtWidth(Window window, Control page, double width)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.InRange(page.Bounds.Width, width - 0.5, width + 0.5);

    }

    private static Rect BoundsWithin(Control control, Control parent)
    {
        Assert.True(control.IsEffectivelyVisible, $"{control.Name ?? control.GetType().Name} is hidden.");
        Rect bounds = new(control.TranslatePoint(default, parent)!.Value, control.Bounds.Size);
        Assert.True(bounds.Width > 0 && bounds.Height > 0 && new Rect(parent.Bounds.Size).Inflate(1).Contains(bounds),
            $"{control.Name ?? control.GetType().Name} {bounds} does not fit in {parent.Bounds.Size}.");
        return bounds;
    }

    private static void AssertTextFits(TextBlock text, Rect bounds)
    {
        Assert.InRange(text.TextLayout.WidthIncludingTrailingWhitespace, 1, bounds.Width + 1);
        Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
    }

    // The bug class itself: a page title in a Grid whose column definitions are "*,Auto" (the Auto column is measured at infinity). A page
    // head with actions is a PageHeader; any new page that writes the grid by hand fails here.
    [Fact]
    public void NoPageTitleSitsInAStarAutoGrid()
    {
        string root = Root("Desktop");
        foreach (string file in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            XDocument markup = XDocument.Load(file);
            foreach (XElement grid in markup.Descendants().Where(e => e.Name.LocalName == "Grid"
                && ((string?)e.Attribute("ColumnDefinitions"))?.Replace(" ", "").StartsWith("*,Auto", StringComparison.Ordinal) == true))
                Assert.DoesNotContain(grid.Elements().SelectMany(child => child.DescendantsAndSelf()).Take(40), e =>
                    e.Name.LocalName == "TextBlock" && ((string?)e.Attribute("Classes") ?? "").Split(' ').Contains("page-title"));
        }
    }

    [Theory]
    [InlineData("en", 800)]
    [InlineData("en", 1280)]
    [InlineData("en", 1920)]
    [InlineData("de", 800)]
    [InlineData("de", 1280)]
    [InlineData("de", 1920)]
    [InlineData("ru", 800)]
    [InlineData("ru", 1280)]
    [InlineData("ru", 1920)]
    public void PluginsSearchAndActionsFitInOneRow(string language, double width) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage(language);
            using PluginsPage page = new();
            Window window = new() { Width = width, Height = 760, Content = page };
            try
            {
                window.Show();
                LayoutAtWidth(window, page, width);
                var header = page.FindControl<PageHeader>("PluginsPageHeader")!;
                var search = page.FindControl<SearchBox>("PluginListSearch")!;
                var type = page.FindControl<ComboBox>("PluginCategory")!;
                var status = page.FindControl<ComboBox>("PluginListFilter")!;
                var select = page.FindControl<Button>("PluginListSelect")!;
                var add = page.FindControl<Button>("PluginsAdd")!;
                var help = page.FindControl<HelpButton>("PluginsHelpButton")!;
                var more = page.FindControl<Button>("PluginsMoreButton")!;

                Assert.False(header.IsStacked);
                Assert.InRange(header.Bounds.Height, 1, 36);
                Assert.Equal(header.Bounds.Width, BoundsWithin(more, header).Right, precision: 0);
                Assert.Null(search.ResultText);
                Assert.Null(page.FindControl<TextBlock>("SourcesShowLabel"));
                Assert.Equal(Texts.T("plugins.list.type.All"), type.SelectedItem);
                Assert.Equal(Texts.T("plugins.list.filter.All"), status.SelectedItem);
                Assert.Equal(Texts.T("plugins.list.selection"), AutomationProperties.GetName(select));
                Assert.Contains("primary", add.Classes);
                bool fullWidth = width >= 1280;
                Assert.All(new Control[] { type, status, select }, control => Assert.Equal(fullWidth, control.IsEffectivelyVisible));

                Control[] ordered = fullWidth ? [search, type, status, select, add, help, more] : [search, add, help, more];
                Rect searchBounds = BoundsWithin(search, header);
                Assert.Equal(0, searchBounds.Left, precision: 0);
                Assert.True(searchBounds.Width >= 180);
                double edge = 0;
                foreach (Control control in ordered)
                {
                    Rect bounds = BoundsWithin(control, header);
                    Assert.InRange(bounds.Center.Y, searchBounds.Center.Y - 1, searchBounds.Center.Y + 1);
                    Assert.True(bounds.Left >= edge - 1, $"{control.Name} overlaps its predecessor.");
                    edge = bounds.Right;
                }

                List<string> findings = [];
                VisualClipGuard.Inspect(window, finding =>
                {
                    if (finding.Path.Contains("/PluginsPageHeader/", StringComparison.Ordinal))
                        findings.Add(VisualClipGuard.TableRow("Plugins", "Inventar", (int)width, language, finding));
                });
                Assert.True(findings.Count == 0, string.Join("\n", findings));
                Assert.Contains(Texts.T("nav.sources"), AutomationProperties.GetName(more));
                Assert.DoesNotContain(header.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Texts.T("nav.sources"));
                Assert.True(search.IsEffectivelyEnabled);
                if (fullWidth)
                    Assert.All(new[] { type, status }, filter => Assert.True(filter.IsEffectivelyEnabled && filter.Focus()));
                else
                {
                    ContextGestures.Click(more);
                    ContextMenu menu = Assert.IsType<ContextMenu>(page.PluginSurfaceMenu);
                    try
                    {
                        Assert.True(menu.IsOpen);
                        foreach (string filter in new[] { "plugins.list.type", "plugins.list.status" })
                        {
                            MenuItem entry = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, filter));
                            Assert.True(entry.IsEffectivelyVisible && entry.IsEffectivelyEnabled && entry.Bounds.Width > 0);
                            Assert.All(entry.Items.OfType<MenuItem>(), choice => Assert.True(choice.Command!.CanExecute(choice.CommandParameter)));
                            Assert.NotEmpty(entry.Items);
                        }
                    }
                    finally { menu.Close(); }
                }
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(previousLanguage);
            }
        });

    // A horizontal StackPanel measures its children at infinite width, so a wrapping text inside it never wraps and is cut at the edge of a
    // narrow window (the Plugins status line, the Rules and Settings footer status). In the pages of this sweep such a line sits in a DockPanel.
    [Theory]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml")]
    [InlineData("Desktop/Views/Sources/SourcesPage.axaml")]
    [InlineData("Desktop/Views/Rules/RulesPage.axaml")]
    [InlineData("Desktop/Views/Status/StatusPage.axaml")]
    [InlineData("Desktop/Views/Statistics/StatisticsPage.axaml")]
    [InlineData("Desktop/Views/Diagnostics/DiagnosticsPage.axaml")]
    [InlineData("Desktop/Views/Settings/SettingsEditor.axaml")]
    public void NoWrappingTextSitsInAHorizontalStack(string file)
    {
        XDocument markup = XDocument.Load(Root(file));
        foreach (XElement stack in markup.Descendants().Where(e => e.Name.LocalName == "StackPanel" && (string?)e.Attribute("Orientation") == "Horizontal"))
            Assert.DoesNotContain(stack.Elements(), child => child.Name.LocalName is "TextBlock" or "SelectableTextBlock"
                && (string?)child.Attribute("TextWrapping") == "Wrap");
        if (file.EndsWith("PluginsPage.axaml", StringComparison.Ordinal))
            Assert.Equal("DockPanel", Assert.Single(markup.Descendants(), e => (string?)e.Attribute(X + "Name") == "PluginStatusRow").Name.LocalName);
    }

    [Fact]
    public void APageTitleWrapsInsteadOfBeingCutAtTheEdge()
    {
        XNamespace a = "https://github.com/avaloniaui";
        XElement style = Assert.Single(XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(a + "Style"),
            s => (string?)s.Attribute("Selector") == "TextBlock.page-title");
        Assert.Contains(style.Elements(a + "Setter"), setter => (string?)setter.Attribute("Property") == "TextWrapping" && (string?)setter.Attribute("Value") == "Wrap");
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
