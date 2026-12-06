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
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsPageHeader")]
    [InlineData("Desktop/Views/Status/StatusPage.axaml", "StatusPageHeader")]
    [InlineData("Desktop/Views/Rules/RulesPage.axaml", "RulesHeaderRow")]
    [InlineData("Desktop/Views/Archive/ArchivePage.axaml", "ArchivePageHeader")]
    public void ThePageHeadsWithActionsUseTheSharedPageHeaderAndLeavePlacementToIt(string file, string name)
    {
        XDocument markup = XDocument.Load(Root(file));
        XElement header = Assert.Single(markup.Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Equal(XName.Get("PageHeader", ControlsNs), header.Name);
        XElement[] children = header.Elements().ToArray();
        // The title block first (tab and reading order), then the actions; the header owns row, column, span and the actions' alignment.
        Assert.Contains("workspace-page-header", ((string?)children[0].Attribute("Classes") ?? "").Split(' '));
        Assert.Null(children[0].Attribute("MinWidth")); // a minimum width centred the block out of the page
        Assert.Contains(children.Skip(1), child => child.Attributes().Any(a => a.Name.LocalName == "PageHeader.Role" && a.Value == "Actions"));
        foreach (XElement child in children)
            Assert.DoesNotContain(child.Attributes(), a => a.Name.LocalName is "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan");
        Assert.Null(header.Attribute("ColumnDefinitions"));
    }

    // The Archive head was the same "*,Auto" grid as Sources: its toolbar (Import, Export, Clean up, Refresh) in the Auto column took the
    // whole width in a narrow window and pushed the title and description out. The toolbar keeps its name, work view ids and order (the
    // work view and entry point tests read them); the header owns its alignment and where it stands.
    [Fact]
    public void TheArchiveHeaderToolbarIsTheHeadersActionsAndKeepsItsIdentity()
    {
        XElement header = Assert.Single(XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Descendants(),
            e => (string?)e.Attribute(X + "Name") == "ArchivePageHeader");
        XElement bar = Assert.Single(header.Elements(), e => (string?)e.Attribute(X + "Name") == "ArchiveHeaderActions");
        Assert.Equal("ActionToolBar", bar.Name.LocalName);
        Assert.Contains(bar.Attributes(), a => a.Name.LocalName == "PageHeader.Role" && a.Value == "Actions");
        Assert.Null(bar.Attribute("HorizontalAlignment")); // the header sets Right beside the title and Left under it
        Assert.Equal(["ArchivePostLinkOpen", "ArchiveTransferPreview", "ArchiveTransferExport", "ArchiveCleanupOpen", "RefreshArchiveButton"],
            bar.Elements().Select(e => (string?)e.Attribute(X + "Name") ?? "").ToArray());
        string code = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml.cs"));
        Assert.Contains("ArchivePageHeader.IsVisible = !(_showReader && narrow);", code);
    }

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    [InlineData(640)]
    public void TheMediaPageMenuAndSortDirectionReachTheirRightEdges(double width) => BooruComponentDispatcher.Run(() =>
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
            PageHeader titleBar = Assert.Single(header.GetVisualDescendants().OfType<PageHeader>(), item => item.Name == "MediaTitleBar");
            StackPanel titleStack = Assert.Single(titleBar.Children.OfType<StackPanel>(), panel => panel.Classes.Contains("workspace-page-header"));
            Visual[] contents = header.GetVisualDescendants().ToArray();
            TextBlock title = Assert.Single(contents.OfType<TextBlock>(), text => text.Classes.Contains("page-title"));
            TextBlock subtitle = Assert.Single(contents.OfType<TextBlock>(), text => text.Text == Texts.T("media.subtitle"));
            Button more = Assert.Single(contents.OfType<Button>(), button => AutomationProperties.GetAutomationId(button) == "MediaMore");
            Assert.Equal(new Visual[] { title, subtitle, more, toolbar },
                contents.Where(item => item == title || item == more || item == subtitle || item == toolbar));
            Assert.Equal(Texts.T("media.title"), title.Text);
            Assert.StartsWith(Texts.T("media.toolbar.pageMenu"), AutomationProperties.GetName(more));

            BoundsWithin(header, page);
            Assert.False(titleBar.IsStacked);
            Rect titleBounds = BoundsWithin(title, header), menuBounds = BoundsWithin(more, header);
            Assert.InRange(titleBounds.Left, 0, 1);
            AssertTextFits(title, titleBounds);
            Assert.True(BoundsWithin(titleStack, header).Right <= menuBounds.Left + 0.5);
            Assert.InRange(menuBounds.Right, header.Bounds.Width - 1, header.Bounds.Width + 1);
            Rect subtitleBounds = BoundsWithin(subtitle, header);
            AssertTextFits(subtitle, subtitleBounds);
            Assert.True(subtitleBounds.Top >= titleBounds.Bottom - 0.5);
            Assert.True(BoundsWithin(toolbar, header).Top >= titleBar.Bounds.Bottom - 0.5);
            Assert.Equal(MediaToolbarLayout.For(toolbar.Bounds.Width), page.ToolbarLevel);
            Control[] tools = new[] { "MediaNameFilter", "MediaFilters", "MediaBooruMode", "MediaLayout", "MediaSort", "MediaSortDirection" }
                .Select(name => Assert.Single(toolbar.GetVisualDescendants().OfType<Control>(), child => child.Name == name && child.IsEffectivelyVisible)).ToArray();
            Rect[] slots = tools.Select(tool => BoundsWithin(tool, toolbar)).ToArray();
            foreach ((Rect before, Rect after) in slots.Zip(slots.Skip(1)))
                Assert.True(before.Right <= after.Left + 0.5, $"Media toolbar controls overlap at {width} DIP: {before}, {after}.");
            Assert.InRange(slots[^1].Right, toolbar.Bounds.Width - 1, toolbar.Bounds.Width + 1);

            window.Activate();
            Assert.True(more.Focus(NavigationMethod.Tab));
            MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            window.UpdateLayout();
            MenuItem open = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaManagedImages");
            Assert.Equal("Verwaltete Bilder…", AutomationProperties.GetName(open));
            Assert.True(open.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(1, openings);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(1920, false)]
    [InlineData(760, true)]
    [InlineData(640, true)]
    public void TheTaggingTitlePrecedesStartAndProgressAndTheToolbarWrapsWhenNarrow(double width, bool wraps) =>
        WithTaggingPage(width, async (host, page, window) =>
        {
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

            TaggingHeader header = page.Header;
            BoundsWithin(header, page);
            Grid walk = Assert.IsType<Grid>(header.Children[0]);
            Assert.Equal(new[] { "TaggingTitle", "TaggingStart", "TaggingProgress" }, walk.Children.Select(child => child.Name));
            TextBlock title = Assert.IsType<TextBlock>(walk.Children[0]);
            Assert.Equal(Texts.T("tagging.page.title"), title.Text);
            Assert.Same(page.StartButton, walk.Children[1]);
            string startText = Texts.T("tagging.page.continue", 2);
            Assert.Equal(startText, AutomationProperties.GetName(page.StartButton));
            TextBlock startLabel = Assert.Single(page.StartButton.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == startText);
            DockPanel progress = Assert.IsAssignableFrom<DockPanel>(walk.Children[2]);
            Rect titleBounds = BoundsWithin(title, walk);
            Rect startBounds = BoundsWithin(page.StartButton, walk), progressBounds = BoundsWithin(progress, walk);
            AssertTextFits(title, titleBounds);
            AssertTextFits(startLabel, BoundsWithin(startLabel, page.StartButton));
            Assert.True(titleBounds.Right <= startBounds.Left + 0.5 && startBounds.Right <= progressBounds.Left + 0.5);

            ProgressBar track = Assert.Single(progress.Children.OfType<ProgressBar>(),
                control => AutomationProperties.GetAutomationId(control) == "TaggingProgressBar");
            Assert.Equal(50d, track.Value);
            Assert.Equal(Texts.T("tagging.page.progress.reviewed", 1, 2), page.ProgressText.Text);
            Rect trackBounds = BoundsWithin(track, progress), countBounds = BoundsWithin(page.ProgressText, progress);
            Assert.True(trackBounds.Width >= TaggingHeaderSettings.ProgressMinWidth - 1 && trackBounds.Right <= countBounds.Left + 0.5);
            AssertTextFits(page.ProgressText, countBounds);

            Control presentation = Assert.Single(header.Children, group => group.Name == "TaggingListPresentation");
            Rect last = BoundsWithin(presentation, header);
            Assert.Equal(wraps, last.Top >= walk.Bounds.Bottom - 0.5);
            Rect[] groups = header.Children.Select(group => BoundsWithin(group, header)).ToArray();
            foreach ((Rect before, Rect after) in groups.Zip(groups.Skip(1)))
                Assert.True(after.Top >= before.Bottom - 0.5 || (after.Bottom > before.Top && after.Left >= before.Right - 0.5),
                    $"Tagging groups overlap or are out of order at {width} DIP: {before}, {after}.");

            TagQueueItem Item(int number) => new(new ResourceId("4chan", "g", "123"), host.ProfileDirectory,
                "asset-" + number, number.ToString("x64"), 100, "media-" + number, "original", "1",
                null, null, null, false, null, $"file-{number}.png", SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch);
        });

    [Fact]
    public void TaggingShowsProgressForALoadedEmptyQueueButNotBeforeLoading() =>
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
            Assert.True(progress.IsEffectivelyVisible);
            Assert.Equal(Texts.T("tagging.page.progress.reviewed", 0, 0), page.ProgressText.Text);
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
        Assert.InRange(page.Bounds.Width, width - 0.5, width + 0.5);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), child => child.IsSet(PageHeader.RoleProperty));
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
    [InlineData("de", 900)]
    [InlineData("de", 1100)]
    [InlineData("de", 1414)]
    [InlineData("ru", 900)]
    [InlineData("ru", 1100)]
    [InlineData("ru", 1414)]
    public void PluginsPageSearchStartsAfterTheCompleteSubtitle(string language, double width) =>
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
                LayoutPluginHeader();
                var subtitle = page.FindControl<TextBlock>("PluginsSubtitle")!;
                var search = page.FindControl<TextBox>("PluginListSearch")!;
                Assert.Equal(Texts.T("sources.subtitle"), subtitle.Text);
                Assert.Single(subtitle.TextLayout.TextLines);
                CheckGap();

                // Exercise PageHeader's finite-width measure both beside the actions and in the stacked layout.
                subtitle.Text = string.Join(" ", Enumerable.Repeat(subtitle.Text, 5));
                LayoutPluginHeader();
                Assert.True(subtitle.TextLayout.TextLines.Count > 1);
                CheckGap();

                void LayoutPluginHeader()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.InRange(page.Bounds.Width, width - 0.5, width + 0.5);
                }

                void CheckGap()
                {
                    Rect textBounds = BoundsWithin(subtitle, page);
                    Assert.True(subtitle.TextLayout.Height <= textBounds.Height + 1);
                    Assert.True(BoundsWithin(search, page).Top >= textBounds.Bottom + 11);
                }
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void ThePluginsHeaderNoLongerMovesItsPartsFromCode()
    {
        string code = File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.axaml.cs"));
        Assert.DoesNotContain("stackedHeader", code);
        Assert.DoesNotContain("Grid.SetRow(headerActions", code);
        Assert.Contains("StackBelowWidth=\"876\"", File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.axaml")));
    }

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
