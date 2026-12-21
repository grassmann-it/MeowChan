using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>
/// Narrow-window sweep of the content pages (Tom, 16.11.2026: "headings and texts vanish into nowhere in small windows"), group Archive,
/// reader, Media and Tagging. The pure parts are checked here: the wrapping row with a minimum line height that replaced the Media status
/// line's <c>WrapPanel.ItemHeight</c> (which cut a second status line off), and the reader's find navigation under limited space.
/// </summary>
[Collection("Gallery viewer construction")]
public sealed class NarrowContentLayoutTests
{
    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static string Source(string relative) => File.ReadAllText(Root(relative));

    private static Border Box(double width, double height) =>
        new() { Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center };

    private static void Layout(Control control, double width)
    {
        control.Measure(new Size(width, double.PositiveInfinity));
        control.Arrange(new Rect(0, 0, width, control.DesiredSize.Height));
    }

    [Fact]
    public void DownloadsTitleKeepsRoomBesideLongOriginInANarrowDetailsPane() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TextBlock title = new() { Text = "/fox/ - Fox General " + new string('x', 45), TextWrapping = Avalonia.Media.TextWrapping.WrapWithOverflow,
            MaxLines = 2, TextTrimming = Avalonia.Media.TextTrimming.WordEllipsis };
        DockPanel metadata = new() { Children = { new ThreadStatus(), new TextBlock { Text = new string('m', 50) } } };
        DownloadsTitleLine line = new() { Children = { Box(28, 28), title, new Border { IsVisible = false }, metadata } };
        Layout(line, 260);
        Assert.InRange(title.Bounds.Width, DownloadsTitleLine.MinimumTitleWidth, 224);
        Assert.InRange(title.Bounds.Height, 12, 45);
        Assert.True(metadata.Bounds.Right <= 260);
    });

    // ---- the wrapping row with a minimum line height ------------------------------------------------------------------------------

    [Fact]
    public void ItemsFlowLeftToRightAndANewLineStartsWhereTheNextItemNoLongerFits()
    {
        Size[] items = [new(100, 20), new(100, 20), new(100, 20)];
        List<MinLineWrapPanel.Line> lines = MinLineWrapPanel.Lines(items, 220, 8, 32);
        Assert.Equal([new MinLineWrapPanel.Line(0, 1, 208, 32), new MinLineWrapPanel.Line(2, 2, 100, 32)], lines);
        // Room for all three on one line (100 + 8 + 100 + 8 + 100 = 316).
        Assert.Single(MinLineWrapPanel.Lines(items, 316, 8, 32));
        // An unmeasured (infinite) width keeps everything on one line; no items, no lines.
        Assert.Single(MinLineWrapPanel.Lines(items, double.PositiveInfinity, 8, 32));
        Assert.Empty(MinLineWrapPanel.Lines(Array.Empty<Size>(), 300, 8, 32));
    }

    [Fact]
    public void ALineIsAtLeastTheMinimumAndNeverLowerThanItsTallestItem()
    {
        // The regression: a status text that wraps to two lines (here 40 dip high) used to be measured into the 32 dip ItemHeight.
        List<MinLineWrapPanel.Line> lines = MinLineWrapPanel.Lines([new(300, 40), new(80, 24)], 600, 8, 32);
        Assert.Equal(40, Assert.Single(lines).Height);
        Assert.Equal(32, Assert.Single(MinLineWrapPanel.Lines([new(300, 18)], 600, 8, 32)).Height);
        // An item wider than the row stands alone on its line instead of opening an empty one before it.
        List<MinLineWrapPanel.Line> wide = MinLineWrapPanel.Lines([new(500, 18), new(50, 18)], 300, 8, 0);
        Assert.Equal([new MinLineWrapPanel.Line(0, 0, 500, 18), new MinLineWrapPanel.Line(1, 1, 50, 18)], wide);
    }

    [Fact]
    public void ATallItemKeepsItsFullHeightAndAOneLineItemIsCentredInTheMinimumLine()
    {
        Border text = Box(300, 40), link = Box(80, 18);
        MinLineWrapPanel row = new() { ItemSpacing = 8, LineSpacing = 2, MinLineHeight = 32, Children = { text, link } };
        Layout(row, 600);
        Assert.Equal(40, row.DesiredSize.Height, 3);
        Assert.Equal(40, text.Bounds.Height, 3); // not cut to 32
        Assert.Equal(308, link.Bounds.Left, 3);
        Assert.Equal((40 - 18) / 2.0, link.Bounds.Top, 3); // centred in the 40 dip line

        Border single = Box(120, 18);
        MinLineWrapPanel status = new() { ItemSpacing = 8, MinLineHeight = 32, Children = { single } };
        Layout(status, 600);
        Assert.Equal(32, status.DesiredSize.Height, 3);
        Assert.Equal(7, single.Bounds.Top, 3); // (32 - 18) / 2, as ItemHeight centred it
    }

    [Fact]
    public void HiddenItemsTakeNoRoomAndNoGapAndWrappedLinesAreSpaced()
    {
        Border first = Box(100, 20), hidden = Box(100, 20), second = Box(100, 20), third = Box(100, 20);
        hidden.IsVisible = false;
        MinLineWrapPanel row = new() { ItemSpacing = 8, LineSpacing = 2, MinLineHeight = 32, Children = { first, hidden, second, third } };
        Layout(row, 220);
        Assert.Equal(108, second.Bounds.Left, 3); // the hidden box leaves no 8 dip gap behind
        Assert.Equal(0, third.Bounds.Left, 3);
        Assert.Equal(32 + 2 + (32 - 20) / 2.0, third.Bounds.Top, 3);
        Assert.Equal(32 + 2 + 32, row.DesiredSize.Height, 3);
    }

    [Fact]
    public void MinLineWrapPanelFillExpandsUpToTrailingControlsAndWrapsCleanly()
    {
        Border leading = Box(170, 32);
        Border field = new() { MinWidth = 280, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        MinLineWrapPanel.SetFill(field, true);
        Border firstSwitch = Box(110, 24), secondSwitch = Box(110, 24);
        MinLineWrapPanel row = new()
        {
            ItemSpacing = 8, LineSpacing = 8, MinLineHeight = 32,
            Children = { leading, field, firstSwitch, secondSwitch }
        };

        Layout(row, 1000);
        Assert.Equal(32, row.DesiredSize.Height, 3);
        Assert.Equal(178, field.Bounds.Left, 3);
        Assert.Equal(1000 - 170 - 110 - 110 - 3 * 8, field.Bounds.Width, 3);
        Assert.Equal(field.Bounds.Right + 8, firstSwitch.Bounds.Left, 3);
        Assert.Equal(1000, secondSwitch.Bounds.Right, 3);

        Layout(row, 520);
        Assert.Equal(32 + 8 + 32, row.DesiredSize.Height, 3);
        Assert.Equal(178, field.Bounds.Left, 3);
        Assert.Equal(520 - 170 - 8, field.Bounds.Width, 3);
        Assert.Equal(0, firstSwitch.Bounds.Left, 3);
        Assert.True(firstSwitch.Bounds.Top >= 40 - 0.5);

        Layout(row, 1000);
        Assert.Equal(32, row.DesiredSize.Height, 3);
        Assert.Equal(1000, secondSwitch.Bounds.Right, 3);
    }

    // ---- the fixes on the pages (source contracts; the layout itself is checked by the central captures) ---------------------------

    [Fact]
    public void TheMediaStatusLineWrapsWithAMinimumLineHeightInsteadOfAFixedItemHeight()
    {
        string filters = Source("Desktop/Views/Media/MediaPage.Filters.cs");
        Assert.Contains("MinLineWrapPanel row = new() { ItemSpacing = ToolbarGap, LineSpacing = 2, KeepPairOnOneLine = true };", filters);
        Assert.Contains("row[!MinLineWrapPanel.MinLineHeightProperty]", filters);
        Assert.DoesNotContain("WrapPanel.ItemHeightProperty", filters);
        // The status stays a direct child of the row: the focus mode, the layout plan and the panel alignment find the row as its parent.
        Assert.Contains("row.Children.Add(status); row.Children.Add(_untaggedLink);", filters);
    }

    [Fact]
    public void TheFocusRowCounterTrimsBesideTheFilterCountInsteadOfBeingClippedWithIt()
    {
        string focus = Source("Desktop/Views/Media/MediaPage.Focus.cs");
        Assert.Contains("Grid left = new() { ColumnDefinitions = new ColumnDefinitions(\"*,Auto,Auto\")", focus);
        Assert.Contains("HorizontalAlignment = HorizontalAlignment.Left };", focus);
        Assert.DoesNotContain("StackPanel left = new() { Orientation = Orientation.Horizontal", focus);
        Assert.Contains("TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis", focus);
        Assert.Contains("ToolTip.SetTip(_focusText, string.IsNullOrWhiteSpace(_status.Text) ? null : _status.Text);", focus);
    }

    [Fact]
    public void TrimmedLabelsOfTheScopeCarryTheirFullTextAsATooltip()
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string longLabel = new('w', 100);
            var term = WorkspaceChips.CreateTermChip(longLabel, negatable: true, exclude: false, remove: () => { }, toggle: () => { });
            var termLabel = Assert.Single(Assert.IsType<StackPanel>(term.Content).Children.OfType<TextBlock>());
            AssertTrimmedTip(termLabel, longLabel, 80);
            var plain = WorkspaceChips.CreateTermChip(longLabel, negatable: false, exclude: false, remove: () => { });
            Assert.Contains(longLabel, Assert.IsType<string>(ToolTip.GetTip(plain)));

            var attachment = new ArchiveAttachmentView();
            var compact = new ArchiveAttachmentRow(new MeowChan.Archive.CapturedAttachment(0, "file", OriginalFileName: "file.png")) { Compact = true };
            attachment.DataContext = compact;
            var fileLine = attachment.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Text == compact.FileLine);
            var fileLineHost = Assert.IsType<Grid>(fileLine.GetLogicalParent());
            Assert.False(fileLineHost.IsVisible);
            Assert.Equal(compact.FileLine, ToolTip.GetTip(attachment.PreviewButton));
            attachment.DataContext = compact with { Compact = false };
            Assert.True(fileLineHost.IsVisible);
            Layout(fileLine, 300);
            Assert.Null(ToolTip.GetTip(fileLine));
            Assert.Equal(2, fileLine.MaxLines);

            MediaTagSession tags = new(new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(QuickTagSurfaceTests.Entry("a", 'a'))!),
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Unavailable, null, null),
                (_, _, _) => throw new InvalidOperationException(), (_, _, _, _) => throw new InvalidOperationException());
            using QuickTagSession quickSession = new(QuickTagTarget.For(tags));
            using QuickTagSurface quick = new(quickSession);
            var status = quick.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "QuickTagStatus");
            Assert.Equal(2, status.MaxLines);
            AssertTrimmedTip(status, MeowChan.Desktop.Localization.Texts.T("tags.unavailable"), 80);

            var sidebar = new MediaTagSidebar();
            var title = sidebar.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "MediaTagSidebarTitle");
            Assert.False(string.IsNullOrWhiteSpace(title.Text));
            title.Text = longLabel;
            AssertTrimmedTip(title, longLabel, 80);

            using TempDirectory temp = new();
            DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
            try
            {
                using TaggingPage page = new(host);
                Control[] controls = ((ILogical)page).GetLogicalDescendants().OfType<Control>().ToArray();
                Grid columnHeader = Assert.IsType<Grid>(controls.Single(control => control.Name == "TaggingColumns"));
                TextBlock header = columnHeader.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 3);
                Assert.False(string.IsNullOrWhiteSpace(header.Text));
                header.Text = longLabel;
                AssertTrimmedTip(header, longLabel, 80);
                StackPanel emptyActions = Assert.IsType<StackPanel>(controls.Single(control => control.Name == "TaggingEmptyActions"));
                Assert.Contains("workspace-empty-actions", emptyActions.Classes);
                DockPanel progress = Assert.IsAssignableFrom<DockPanel>(controls.Single(control => control.Name == "TaggingProgress"));
                Assert.True(progress.LastChildFill);
                Assert.Equal(Dock.Right, DockPanel.GetDock(progress.Children[0]));
                Assert.Equal(64, progress.Children[^1].MinWidth);
                TaggingHeaderPair boxes = Assert.IsType<TaggingHeaderPair>(controls.Single(control => control.Name == "TaggingResultFilters"));
                Assert.Equal(new Control[] { page.GroupBox, page.FilterBox }, boxes.Children);
                Assert.Equal(WorkspaceMetrics.Space8, boxes.Gap);
                const double iconSpace = WorkspaceMetrics.IconNormal + WorkspaceMetrics.IconTextGap;
                Assert.Equal(160d + iconSpace, page.GroupBox.MaxWidth);
                Assert.Equal(144d + iconSpace, page.FilterBox.MaxWidth);
                Layout(boxes, 240);
                Assert.Equal(120d, page.GroupBox.Bounds.Width, 1);
                Assert.Equal(112d, page.FilterBox.Bounds.Width, 1);
                Assert.Equal(8d, page.FilterBox.Bounds.Left - page.GroupBox.Bounds.Right, 1);
                Layout(boxes, 400);
                Assert.Equal(160d + iconSpace, page.GroupBox.Bounds.Width, 1);
                Assert.Equal(144d + iconSpace, page.FilterBox.Bounds.Width, 1);
                Assert.Equal(8d, page.FilterBox.Bounds.Left - page.GroupBox.Bounds.Right, 1);
                Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(page.GroupBox) as string));
                Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(page.FilterBox) as string));
                Assert.Equal(new[] { "TaggingProgressText", "TaggingProgressBar" }, progress.Children.Select(control => control.Name));
            }
            finally { host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        });
    }

    private static void AssertTrimmedTip(TextBlock text, string fullText, double width)
    {
        Assert.False(string.IsNullOrWhiteSpace(fullText));
        Layout(text, width);
        Assert.Equal(fullText, ToolTip.GetTip(text));
    }

    [Fact]
    public void TheTipOfATrimTipTextBlockFollowsTheAlwaysSwitch()
    {
        TrimTipTextBlock text = new();
        Assert.False(text.AlwaysTip);
        Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, text.TextWrapping);
        Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, text.TextTrimming);
        text.AlwaysTip = true;
        Assert.True(text.AlwaysTip);
    }

    [Theory]
    [InlineData(112, true)]
    [InlineData(240, false)]
    public void ReaderFindPositionKeepsItsFullTextAndLeavesRoomForBothArrows(int width, bool trimmed) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = new();
        Window window = new() { Width = width + 48, Height = 160 };
        try
        {
            Control navigation = page.FindControl<Control>("ReaderFindNavigation")!;
            Button previous = page.FindControl<Button>("ReaderFindPrevious")!;
            Button next = page.FindControl<Button>("ReaderFindNext")!;
            TrimTipTextBlock position = page.FindControl<TrimTipTextBlock>("ReaderFindPosition")!;
            string fullText = Texts.T("reader.sidebar.position", 123456, 234567);
            position.Text = fullText;
            position.IsVisible = true;
            // Host the actual row so the button templates and resource bindings take part in layout.
            Assert.IsAssignableFrom<Panel>(navigation.Parent).Children.Remove(navigation);
            navigation.IsVisible = true;
            navigation.Width = width;
            window.Content = navigation;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(previous.Bounds.Width > 0 && next.Bounds.Width > 0,
                $"Navigation {navigation.Bounds}, previous arrow {previous.Bounds}, next arrow {next.Bounds}");
            Assert.True(previous.Bounds.Right <= position.Bounds.Left && position.Bounds.Right <= next.Bounds.Left);
            Assert.True(next.Bounds.Right <= width);
            Assert.Equal(trimmed, position.IsTrimmed);
            Assert.Equal(trimmed ? fullText : null, ToolTip.GetTip(position));
            Assert.Equal(fullText, position.Text);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(position));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void TheReaderTitleThePreviewTitleAndTheThreadRowStatusTrimWithTheirFullTextAsTooltip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = new();
        try
        {
            string title = new('W', 140);
            foreach (string name in new[] { "ArchiveReaderTitle", "PreviewTitle" })
            {
                var heading = Assert.IsType<TrimTipTextBlock>(page.FindControl<TrimTipTextBlock>(name));
                heading.Text = title;
                AssertTrimmedTip(heading, title, 96);
                Assert.True(heading.IsTrimmed);
            }

            ResourceId id = new("4chan", "g", "43");
            ArchiveThreadRow row = new(new(id, "https://boards.4chan.org/g/thread/43", title, "", ThreadSourceState.Archived, true,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, int.MaxValue, 0));
            row.SetMatchGroup(null, title, "");
            var threads = page.FindControl<ListBox>("ArchiveThreads")!;
            Control card = Assert.IsAssignableFrom<Control>(threads.ItemTemplate!.Build(row));
            card.DataContext = row;
            Layout(card, 72);
            TrimTipTextBlock[] labels = card.GetLogicalDescendants().OfType<TrimTipTextBlock>().ToArray();
            foreach (string value in new[] { row.Status, title })
            {
                TrimTipTextBlock label = Assert.Single(labels, item => item.Text == value);
                AssertTrimmedTip(label, value, 40);
                Assert.True(label.IsTrimmed);
            }
        }
        finally { page.EndLifetime(); }

        string archive = Source("Desktop/Views/Archive/ArchivePage.axaml");
        // "Show more replies" and its range share a line while they fit and wrap in a narrow card.
        Assert.Contains("<WrapPanel ItemSpacing=\"{StaticResource Workspace.Space.8}\" LineSpacing=\"{StaticResource Workspace.Space.4}\" IsVisible=\"{Binding HasMoreReplies}\">", archive);
    });

    // ---- the head of the tag sidebar (narrow-window sweep) ----------------------------------------------------------

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    public void TheSortSwitchOfTheTagSidebarTakesItsOwnLineWhileTheListIsNarrow(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            Assert.False(string.IsNullOrWhiteSpace(Texts.T("media.tags.sort.count")));

            // 180 dip is the minimum the list edge can be dragged to: the title and the order box no longer share a line.
            (TrimTipTextBlock narrowTitle, TwoWayToggle narrowSort, Grid narrowHead) = TagSidebarHead(180);
            Assert.Equal(WorkspaceMetrics.Space8, narrowHead.ColumnSpacing);
            SearchBox narrowSearch = Assert.Single(narrowHead.Children.OfType<SearchBox>());
            Assert.Equal(4, Grid.GetRow(narrowSort));
            Assert.True(narrowSearch.Bounds.Top > narrowTitle.Bounds.Bottom);
            Assert.True(narrowSort.Bounds.Top > narrowSearch.Bounds.Bottom);
            Assert.Equal(0, Grid.GetColumn(narrowSort));
            Assert.Equal(2, Grid.GetColumnSpan(narrowSort));
            Assert.Equal(2, Grid.GetColumnSpan(narrowTitle));
            Assert.False(narrowTitle.Bounds.Intersects(narrowSort.Bounds),
                $"the title {narrowTitle.Bounds} and the sort switch {narrowSort.Bounds} must not share a line at 180 dip ({language}).");
            Assert.True(narrowSort.Bounds.Right <= narrowHead.Bounds.Width,
                $"the sort switch {narrowSort.Bounds} must stay inside the head {narrowHead.Bounds} at 180 dip ({language}).");
            Assert.False(narrowTitle.IsTrimmed, $"the title must keep its full text on its own line at 180 dip ({language}).");

            // 280 dip is room enough for both again: back on one line, title left, sort switch right.
            (TrimTipTextBlock wideTitle, TwoWayToggle wideSort, Grid wideHead) = TagSidebarHead(280);
            SearchBox wideSearch = Assert.Single(wideHead.Children.OfType<SearchBox>());
            Assert.InRange(Math.Abs(narrowSearch.Bounds.Center.Y - wideSearch.Bounds.Center.Y), 0, 1);
            Assert.Equal(0, Grid.GetRow(wideSort));
            Assert.Equal(1, Grid.GetColumn(wideSort));
            Assert.Equal(1, Grid.GetColumnSpan(wideSort));
            Assert.Equal(1, Grid.GetColumnSpan(wideTitle));
            Assert.True(wideTitle.Bounds.Right <= wideSort.Bounds.Left,
                $"the title {wideTitle.Bounds} and the sort switch {wideSort.Bounds} must sit side by side at 280 dip ({language}).");
            Assert.True(wideSort.Bounds.Right <= wideHead.Bounds.Width,
                $"the sort switch {wideSort.Bounds} must stay inside the head {wideHead.Bounds} at 280 dip ({language}).");
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    private static (TrimTipTextBlock Title, TwoWayToggle Sort, Grid Head) TagSidebarHead(double width)
    {
        MediaTagSidebar sidebar = new();
        TrimTipTextBlock title = sidebar.GetLogicalDescendants().OfType<TrimTipTextBlock>().Single(text => text.Name == "MediaTagSidebarTitle");
        TwoWayToggle sort = sidebar.GetLogicalDescendants().OfType<TwoWayToggle>().Single(toggle => toggle.Name == "MediaTagSidebarSort");
        // The gaps and input height are dynamic resources of the attached sidebar.
        Window window = new() { Width = width, Height = 480, Content = sidebar };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.Equal(width, sidebar.Bounds.Width);
            return (title, sort, Assert.IsType<Grid>(sort.Parent));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void TaggingFiltersKeepTheirBoundedWidthsOrderGapAndTooltipsAcrossNarrowAndWideHosts() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(profile.Path, "media") }.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        TaggingPage? page = null;
        Window window = new() { Width = 1600, Height = 640 };
        try
        {
            BooruComponentDispatcher.Wait(host.StartAsync());
            TagQueueItem item = TaggingLayoutRhythmTests.Item();
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync([item]));
            string longGroup = new('W', host.Config.TagQueueGroupNameLimit);
            BooruComponentDispatcher.Wait(host.CreateTagQueueGroupAsync(longGroup, [item.Key]));
            page = new TaggingPage(host);
            page.ConfigurePanelInfo(ReaderMediaPreferences.From(host.Config) with { TaggingPagePanelClosedWide = true });
            page.RestorePanelEnabled(false);
            window.Content = page;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.GroupBox.SelectedItem = page.GroupChoices.Single(choice => choice.Label == longGroup);
            string expectedFilterTip = TaggingQueueView.FilterText(page.Filter);

            double narrowGroupWidth = 0;
            foreach ((double hostWidth, bool expectMinimum) in new[] { (560d, true), (1600d, false), (560d, true) })
            {
                BooruReviewTestPlatform.Resize(window, hostWidth);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.False(page.IsPanelShown);
                Rect group = BoundsIn(page.GroupBox, page.Header);
                Rect filter = BoundsIn(page.FilterBox, page.Header);
                var planned = Assert.Single(page.Header.Plan!.Placements, slot => slot.Group == TaggingHeaderGroup.Filters);
                const double iconSpace = WorkspaceMetrics.IconNormal + WorkspaceMetrics.IconTextGap;
                Assert.InRange(group.Width, 119, 161 + iconSpace);
                Assert.InRange(filter.Width, 111, 145 + iconSpace);
                if (expectMinimum)
                {
                    Assert.InRange(group.Width, 119, 121);
                    Assert.InRange(filter.Width, 111, 113);
                    narrowGroupWidth = group.Width;
                }
                else
                {
                    Assert.True(group.Width > narrowGroupWidth + 4,
                        $"Expected wider group box at {hostWidth} DIP (narrow={narrowGroupWidth}, wide={group.Width}).");
                }
                Assert.InRange(filter.Left - group.Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
                Assert.InRange(Math.Abs(group.Left - planned.Left), 0, 1);
                Assert.InRange(Math.Abs(filter.Right - planned.Left - planned.Width), 0, 1);
                Assert.InRange(Math.Abs(group.Center.Y - filter.Center.Y), 0, 1);
                Assert.Equal(longGroup, ToolTip.GetTip(page.GroupBox));
                Assert.Equal(expectedFilterTip, ToolTip.GetTip(page.FilterBox));
            }
        }
        finally
        {
            window.Close();
            page?.Dispose();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
        }
    });

    [Fact]
    public void NarrowTaggingWalkWrapsUsingStartTrackFloorAndCounterTogether() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(profile.Path, "media") }.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        TaggingPage? page = null;
        Window window = new() { Width = 1200, Height = 640 };
        try
        {
            BooruComponentDispatcher.Wait(host.StartAsync());
            TagQueueItem[] items = Enumerable.Range(1, 201).Select(index => TaggingLayoutRhythmTests.Item() with
            {
                AssetId = "asset-" + index, MediaId = "media-" + index
            }).ToArray();
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync(items));
            BooruComponentDispatcher.Wait(host.SetTagQueueCursorAsync(25));
            page = new TaggingPage(host);
            page.StartTagging = _ => Task.CompletedTask;
            page.RestorePanelEnabled(false);
            window.Content = page;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ProgressBar bar = page.Header.GetVisualDescendants().OfType<ProgressBar>()
                .Single(control => control.Name == "TaggingProgressBar");
            TextBlock startLabel = page.StartButton.GetVisualDescendants().OfType<IconLabel>().Single().Label;
            double inset = window.Bounds.Width - page.Header.Bounds.Width;
            double threshold = page.StartButton.Bounds.Width + WorkspaceMetrics.Space8
                + TaggingHeaderSettings.ProgressTrackFloor + WorkspaceMetrics.Space4 + page.ProgressText.Bounds.Width;

            foreach ((double headerTarget, bool expectStacked) in new[]
            {
                (Math.Floor(threshold) - 24, true),
                (Math.Floor(threshold) - 1, true),
                (Math.Ceiling(threshold), false),
                (Math.Ceiling(threshold) + 16, false)
            })
            {
                BooruReviewTestPlatform.Resize(window, inset + headerTarget);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Rect start = BoundsIn(page.StartButton, page.Header);
                Rect track = BoundsIn(bar, page.Header);
                Rect counter = BoundsIn(page.ProgressText, page.Header);
                double headerWidth = page.Header.Bounds.Width;

                Assert.All(startLabel.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
                Assert.InRange(track.Width, TaggingHeaderSettings.ProgressTrackFloor - 1, TaggingHeaderSettings.ProgressTrackMax + 1);
                Assert.InRange(counter.Left - track.Right, WorkspaceMetrics.Space4 - 1, WorkspaceMetrics.Space4 + 1);
                Assert.InRange(Math.Abs(track.Center.Y - counter.Center.Y), 0, 1);
                Assert.True(start.Right <= headerWidth + 1, $"Start {start} overflowed {headerWidth} DIP (target {headerTarget}).");
                Assert.True(counter.Right <= headerWidth + 1, $"Counter {counter} overflowed {headerWidth} DIP (target {headerTarget}).");

                if (expectStacked)
                {
                    Assert.True(track.Top >= start.Bottom + WorkspaceMetrics.Space8 - 1,
                        $"Expected stacked walk at {headerTarget} DIP (threshold {threshold}): start={start}, track={track}, counter={counter}.");
                    Assert.True(counter.Top >= start.Bottom + WorkspaceMetrics.Space8 - 1);
                }
                else
                {
                    Assert.InRange(Math.Abs(start.Center.Y - track.Center.Y), 0, 1);
                    Assert.InRange(track.Left - start.Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
                }
            }
        }
        finally
        {
            window.Close();
            page?.Dispose();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
        }
    });

    private static Rect BoundsIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);
}
