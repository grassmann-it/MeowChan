using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DownloadsPostsLayoutTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaultsBoundsCloneAndNumericRepair()
    {
        Assert.True(DownloadsPostsLayoutSettings.SideRepliesEnabledDefault);
        Assert.True(DownloadsPostsLayoutSettings.ShortPostMaxCharsMinimum < DownloadsPostsLayoutSettings.ShortPostMaxCharsDefault
            && DownloadsPostsLayoutSettings.ShortPostMaxCharsDefault < DownloadsPostsLayoutSettings.ShortPostMaxCharsMaximum);
        Assert.True(DownloadsPostsLayoutSettings.ShortPostMaxLinesMinimum < DownloadsPostsLayoutSettings.ShortPostMaxLinesDefault
            && DownloadsPostsLayoutSettings.ShortPostMaxLinesDefault < DownloadsPostsLayoutSettings.ShortPostMaxLinesMaximum);
        Assert.True(DownloadsPostsLayoutSettings.SidePostTextMinWidthMinimum < DownloadsPostsLayoutSettings.SidePostTextMinWidthDefault
            && DownloadsPostsLayoutSettings.SidePostTextMinWidthDefault < DownloadsPostsLayoutSettings.SidePostTextMinWidthMaximum);
        Assert.True(DownloadsPostsLayoutSettings.SideReplyMinWidthMinimum < DownloadsPostsLayoutSettings.SideReplyMinWidthDefault
            && DownloadsPostsLayoutSettings.SideReplyMinWidthDefault < DownloadsPostsLayoutSettings.SideReplyMinWidthMaximum);
        Assert.True(DownloadsPostsLayoutSettings.SideReplyMaxWidthMinimum < DownloadsPostsLayoutSettings.SideReplyMaxWidthDefault
            && DownloadsPostsLayoutSettings.SideReplyMaxWidthDefault < DownloadsPostsLayoutSettings.SideReplyMaxWidthMaximum);
        Assert.True(DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMinimum < DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesDefault
            && DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesDefault < DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMaximum);
        Assert.True(DownloadsPostsLayoutSettings.InitialVisibleRepliesMinimum < DownloadsPostsLayoutSettings.InitialVisibleRepliesDefault
            && DownloadsPostsLayoutSettings.InitialVisibleRepliesDefault < DownloadsPostsLayoutSettings.InitialVisibleRepliesMaximum);
        Assert.True(DownloadsPostsLayoutSettings.FilterActionLabelsWidthMinimum < DownloadsPostsLayoutSettings.FilterActionLabelsWidthDefault
            && DownloadsPostsLayoutSettings.FilterActionLabelsWidthDefault < DownloadsPostsLayoutSettings.FilterActionLabelsWidthMaximum);
        Assert.True(DownloadsPostsLayoutSettings.FilterSearchMinWidthMinimum < DownloadsPostsLayoutSettings.FilterSearchMinWidthDefault
            && DownloadsPostsLayoutSettings.FilterSearchMinWidthDefault < DownloadsPostsLayoutSettings.FilterSearchMinWidthMaximum);

        DownloadsPostsLayoutSettings clampedLow = new()
        {
            SideRepliesEnabled = false,
            ShortPostMaxChars = 1,
            ShortPostMaxLines = 0,
            SidePostTextMinWidth = 10,
            SideReplyMinWidth = 10,
            SideReplyMaxWidth = 10,
            ReplyPreviewMaxLines = 0,
            InitialVisibleReplies = 0,
            FilterActionLabelsWidth = 10,
            FilterSearchMinWidth = 10
        };
        Assert.False(clampedLow.SideRepliesEnabled);
        Assert.Equal(DownloadsPostsLayoutSettings.ShortPostMaxCharsMinimum, clampedLow.ShortPostMaxChars);
        Assert.Equal(DownloadsPostsLayoutSettings.ShortPostMaxLinesMinimum, clampedLow.ShortPostMaxLines);
        Assert.Equal(DownloadsPostsLayoutSettings.SidePostTextMinWidthMinimum, clampedLow.SidePostTextMinWidth);
        Assert.Equal(DownloadsPostsLayoutSettings.SideReplyMinWidthMinimum, clampedLow.SideReplyMinWidth);
        Assert.Equal(DownloadsPostsLayoutSettings.SideReplyMaxWidthMinimum, clampedLow.SideReplyMaxWidth);
        Assert.Equal(DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMinimum, clampedLow.ReplyPreviewMaxLines);
        Assert.Equal(DownloadsPostsLayoutSettings.InitialVisibleRepliesMinimum, clampedLow.InitialVisibleReplies);
        Assert.Equal(DownloadsPostsLayoutSettings.FilterActionLabelsWidthMinimum, clampedLow.FilterActionLabelsWidth);
        Assert.Equal(DownloadsPostsLayoutSettings.FilterSearchMinWidthMinimum, clampedLow.FilterSearchMinWidth);

        DownloadsPostsLayoutSettings invertedReplyBounds = new()
        {
            SideReplyMinWidth = 460,
            SideReplyMaxWidth = 340
        };
        Assert.Equal(460, invertedReplyBounds.SideReplyMaxWidth);

        Config config = new() { DownloadsPostsLayout = clampedLow };
        Config clone = config.Clone();
        Assert.Equal(config.DownloadsPostsLayout, clone.DownloadsPostsLayout);

        string tempDir = Path.Combine(Path.GetTempPath(), "meowchan-d51-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(settingsPath, """
            {
              "SchemaVersion": 1,
              "DownloadsPostsLayout": {
                "ShortPostMaxChars": 9999,
                "SideReplyMinWidth": 450,
                "SideReplyMaxWidth": 330,
                "FilterSearchMinWidth": 20
              }
            }
            """);
            Config loaded = Config.LoadConfig(tempDir);
            Assert.Equal(DownloadsPostsLayoutSettings.ShortPostMaxCharsMaximum, loaded.DownloadsPostsLayout.ShortPostMaxChars);
            Assert.Equal(450, loaded.DownloadsPostsLayout.SideReplyMinWidth);
            Assert.Equal(450, loaded.DownloadsPostsLayout.SideReplyMaxWidth);
            Assert.Equal(DownloadsPostsLayoutSettings.FilterSearchMinWidthMinimum, loaded.DownloadsPostsLayout.FilterSearchMinWidth);
            Assert.Null(loaded.TakeNumericRepairNotice());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SideReplyRulesUseSharedColumnAxisAndExactThresholds()
    {
        DownloadsPostsLayoutSettings settings = new();
        const int opWidth = ReaderDisplayPreferences.ReaderOpeningMediaWidthDefault; // 200

        // Pure image post has 0 visible chars and 0 lines; emoji counts as 1 grapheme cluster.
        Assert.Equal(0, DownloadsPostsLayoutRules.CountVisibleCharacters("   "));
        Assert.Equal(0, DownloadsPostsLayoutRules.CountExplicitLines("   "));
        Assert.Equal(2, DownloadsPostsLayoutRules.CountVisibleCharacters("a👍"));
        Assert.Equal(3, DownloadsPostsLayoutRules.CountExplicitLines("one\r\ntwo\nthree"));

        // At innerWidth = 946 (980 DIP list minus 10 DIP scrollbar and 24 DIP inset), R = clamp(946 - 508, 320, 440) = 438.
        SideReplyPlacement textOnly = DownloadsPostsLayoutRules.EvaluateSideReplies(
            946, 0, opWidth, "New thread: >>22510470", false, true, false, false, settings);
        SideReplyPlacement withThumb = DownloadsPostsLayoutRules.EvaluateSideReplies(
            946, 132, opWidth, "Short caption", false, true, false, false, settings);
        SideReplyPlacement opPost = DownloadsPostsLayoutRules.EvaluateSideReplies(
            946, 212, opWidth, "Old Thread: >>22481812", false, true, false, false, settings);
        SideReplyPlacement imageOnly = DownloadsPostsLayoutRules.EvaluateSideReplies(
            946, 132, opWidth, "", false, true, false, false, settings);

        Assert.True(textOnly.Allowed);
        Assert.True(withThumb.Allowed);
        Assert.True(opPost.Allowed);
        Assert.True(imageOnly.Allowed);
        Assert.Equal(438, textOnly.ReplyColumnWidth);
        Assert.Equal(438, withThumb.ReplyColumnWidth);
        Assert.Equal(438, opPost.ReplyColumnWidth);
        Assert.Equal(textOnly.ReplyColumnLeft, opPost.ReplyColumnLeft);
        Assert.Equal(textOnly.ReplyColumnLeft, withThumb.ReplyColumnLeft);
        Assert.Equal(492, textOnly.LeftTextWidth);
        Assert.Equal(360, withThumb.LeftTextWidth);
        Assert.Equal(280, opPost.LeftTextWidth);

        // Exact lower width cutoffs: 616 (text-only), 748 (120 thumb), 828 (200 OP thumb).
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(615, 0, opWidth, "hi", false, true, false, false, settings).Allowed);
        Assert.True(DownloadsPostsLayoutRules.EvaluateSideReplies(616, 0, opWidth, "hi", false, true, false, false, settings).Allowed);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(747, 132, opWidth, "hi", false, true, false, false, settings).Allowed);
        Assert.True(DownloadsPostsLayoutRules.EvaluateSideReplies(748, 132, opWidth, "hi", false, true, false, false, settings).Allowed);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(827, 212, opWidth, "hi", false, true, false, false, settings).Allowed);
        Assert.True(DownloadsPostsLayoutRules.EvaluateSideReplies(828, 212, opWidth, "hi", false, true, false, false, settings).Allowed);

        // At 520 DIP narrow list (I = 496), replies always stack below.
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(496, 0, opWidth, "hi", false, true, false, false, settings).Allowed);

        // Long text, too many explicit lines, nested card, or disabled setting disable side replies.
        string overLimit = new('a', settings.ShortPostMaxChars + 1);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(946, 0, opWidth, overLimit, false, true, false, false, settings).Allowed);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(946, 0, opWidth, "1\n2\n3", false, true, false, false, settings).Allowed);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(946, 0, opWidth, "hi", false, true, hasNested: true, false, settings).Allowed);
        Assert.False(DownloadsPostsLayoutRules.EvaluateSideReplies(946, 0, opWidth, "hi", false, true, false, false,
            settings with { SideRepliesEnabled = false }).Allowed);
    }

    [Fact]
    public void FilterBarReflowsLabelsAndWrapsSearchBeforeClipping()
    {
        DownloadsPostsLayoutSettings settings = new();

        PostsFilterBarLayout wide = DownloadsPostsLayoutRules.EvaluateFilterBar(956, 180, 168, 68, settings);
        Assert.True(wide.ShowActionLabels);
        Assert.False(wide.WrapSearchToSecondRow);
        Assert.Equal(DownloadsPostsLayoutRules.FilterWideGroupGap, wide.GroupGap);

        // Below 600 DIP: drop action labels first while keeping search on row 1.
        PostsFilterBarLayout narrowSingle = DownloadsPostsLayoutRules.EvaluateFilterBar(520, 180, 168, 68, settings);
        Assert.False(narrowSingle.ShowActionLabels);
        Assert.False(narrowSingle.WrapSearchToSecondRow);
        Assert.Equal(DownloadsPostsLayoutRules.FilterNarrowGroupGap, narrowSingle.GroupGap);

        // Long translations at >= 600 DIP that leave less than 160 DIP for search drop action labels first.
        PostsFilterBarLayout longTranslations = DownloadsPostsLayoutRules.EvaluateFilterBar(600, 260, 200, 68, settings);
        Assert.False(longTranslations.ShowActionLabels);
        Assert.False(longTranslations.WrapSearchToSecondRow);

        // When remaining space for search falls below 160 DIP even with icon-only actions, search wraps to row 2.
        PostsFilterBarLayout wrapped = DownloadsPostsLayoutRules.EvaluateFilterBar(360, 180, 168, 68, settings);
        Assert.False(wrapped.ShowActionLabels);
        Assert.True(wrapped.WrapSearchToSecondRow);
    }

    [Fact]
    public void FilterBarControlAppliesResponsiveStagesAndTabOrder() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");

        ToggleButton all = new() { Classes = { "posts-filter-segment" } };
        ToggleButton withMedia = new() { Classes = { "posts-filter-segment" } };
        InspectorPostFilterBar.ConfigureSegment(all, "All", 25, "All 25", isChecked: true);
        InspectorPostFilterBar.ConfigureSegment(withMedia, "With media", 21, "With media 21", isChecked: false);
        StackPanel filters = new() { Orientation = Orientation.Horizontal, Spacing = 16, Children = { all, withMedia } };
        SearchBox search = new() { MinWidth = 0, Height = 32, PlaceholderText = "Search posts" };
        Button reader = new() { Classes = { "ghost", "posts-toolbar-action" } };
        Button gallery = new() { Classes = { "ghost", "posts-toolbar-action" } };
        InspectorPostFilterBar.ConfigureActionButton(reader, "book-open", "Reader", "Open in reader");
        InspectorPostFilterBar.ConfigureActionButton(gallery, "image", "Gallery", "Open gallery");
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, Children = { reader, gallery } };
        InspectorPostFilterBar bar = new() { Children = { filters, search, actions } };
        Border host = new() { Classes = { "posts-filter-bar-host" }, Child = bar, VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Width = 980, Height = 200, Content = host };

        try
        {
            window.Show();
            ContextGestures.Settle(window);

            Assert.True(all.IsTabStop);
            Assert.False(withMedia.IsTabStop);
            Assert.True(bar.ActionLabelsVisible);
            Assert.False(bar.SearchWrapped);
            Assert.Equal("Open in reader", ToolTip.GetTip(reader));
            Assert.Equal("Open gallery", ToolTip.GetTip(gallery));
            Assert.Equal("Open in reader", AutomationProperties.GetName(reader));
            Assert.Equal("Open gallery", AutomationProperties.GetName(gallery));
            Assert.True(KeyboardNavigation.GetTabIndex(search) < KeyboardNavigation.GetTabIndex(actions));
            Rect searchWide = WorkspaceToolTipTests.Bounds(search, window);
            Rect filtersWide = WorkspaceToolTipTests.Bounds(filters, window);
            Rect actionsWide = WorkspaceToolTipTests.Bounds(actions, window);
            Assert.True(filtersWide.Right <= searchWide.Left + 1);
            Assert.True(searchWide.Right <= actionsWide.Left + 1);

            BooruReviewTestPlatform.Resize(window, 520);
            ContextGestures.Settle(window);
            Assert.False(bar.ActionLabelsVisible);
            Assert.False(bar.SearchWrapped);
            Assert.InRange(reader.Bounds.Width, 31.5, 32.5);
            Assert.InRange(gallery.Bounds.Width, 31.5, 32.5);

            BooruReviewTestPlatform.Resize(window, 340);
            ContextGestures.Settle(window);
            Assert.False(bar.ActionLabelsVisible);
            Assert.True(bar.SearchWrapped);
            Assert.True(KeyboardNavigation.GetTabIndex(actions) < KeyboardNavigation.GetTabIndex(search));
            Rect filtersWrapped = WorkspaceToolTipTests.Bounds(filters, window);
            Rect searchWrapped = WorkspaceToolTipTests.Bounds(search, window);
            Assert.True(searchWrapped.Top >= filtersWrapped.Bottom + WorkspaceMetrics.Space8 - 1);
            Assert.InRange(searchWrapped.Width, bar.Bounds.Width - 1, bar.Bounds.Width + 1);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RepliesFlowUnderImageCaptionWhileTextOnlyPostsUseSideColumnOrStack() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        ResourceId thread = new("fixture", "g", "1");
        CapturedPost captured = new("1", 0, PostFieldPresence.All);
        GalleryEntry entry = new(new(thread, fixture.Directory, fixture.Asset.AssetId), fixture.Snapshot,
            fixture.Asset, captured, fixture.Attachment, false, false);

        string longPostText = string.Join(" ", Enumerable.Repeat("This long post explains every detail of the series.", 5));
        string longReplyText = string.Join(" ", Enumerable.Repeat("Detailed reply commentary that wraps beyond three preview lines in the reply column.", 18));
        InspectorRecentPost[] posts =
        [
            new("1", "#1", "", "Old Thread: >>22481812", "Old Thread: >>22481812", "") { SummaryNumber = "#1", SummaryAuthor = "Anonymous", SummaryDate = "Nov 7 11:10 AM" },
            new("2", "#2", "", "New thread: >>22510470", "New thread: >>22510470", "") { SummaryNumber = "#2", SummaryAuthor = "Anonymous", SummaryDate = "Dec 12 1:59 AM" },
            new("3", "#3", "", "", "", "") { SummaryNumber = "#3", SummaryAuthor = "Anonymous", SummaryDate = "Dec 12 3:30 AM" },
            new("4", "#4", "", longPostText, longPostText, "") { SummaryNumber = "#4", SummaryAuthor = "Anonymous", SummaryDate = "Dec 12 4:18 AM" }
        ];

        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts", "downloads-posts" }, SplitMode = true };
        list.SetPostThumbnailSizes(thumbnailWidth: 140, openingMediaWidth: 220, compactBelow: 520);
        list.SetReplyExpansion(Config.ReaderRepliesAlways, 12);
        list.SetPosts(posts, openingPostId: "1");
        list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { ["1"] = [entry], ["3"] = [entry] });
        Window window = new() { Width = 980, Height = 1200, Content = list };

        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            list.SetDecodePaused(false);
            ContextGestures.Settle(window);

            await BooruTestSupport.WaitAsync(() => posts.All(post => list.CanShowReplies(post.Id)),
                "visible Downloads post rows admitting automatic replies");
            list.SetReplies("1", new([
                new("11", ">>11") { Metadata = "Anonymous", Posted = "Nov 7 11:11 AM", Excerpt = ">>1", FullText = ">>1" },
                new("12", ">>12") { Metadata = "Anonymous", Posted = "Dec 9 2:27 AM", Excerpt = longReplyText, FullText = longReplyText }
            ], 0));
            list.SetReplies("2", new([
                new("21", ">>21") { Metadata = "Anonymous", Posted = "Dec 12 2:10 AM", Excerpt = ">>2 Short answer", FullText = ">>2 Short answer" },
                new("22", ">>22") { Metadata = "Anonymous", Posted = "Dec 12 2:11 AM", Excerpt = ">>2 Second answer", FullText = ">>2 Second answer" },
                new("23", ">>23") { Metadata = "Anonymous", Posted = "Dec 12 2:12 AM", Excerpt = ">>2 Third answer", FullText = ">>2 Third answer" },
                new("24", ">>24") { Metadata = "Anonymous", Posted = "Dec 12 2:13 AM", Excerpt = ">>2 Fourth answer", FullText = ">>2 Fourth answer" }
            ], 0));
            list.SetReplies("3", new([
                new("31", ">>31") { Metadata = "Anonymous", Posted = "Dec 12 3:35 AM", Excerpt = ">>3 Image-only host", FullText = ">>3 Image-only host" }
            ], 0));
            list.SetReplies("4", new([
                new("41", ">>41") { Metadata = "Anonymous", Posted = "Dec 12 4:26 AM", Excerpt = ">>4 Under long post", FullText = ">>4 Under long post" }
            ], 0));
            ContextGestures.Settle(window);

            Assert.True(list.IsRepliesBeside("1"));
            Assert.True(list.IsRepliesBeside("2"));
            Assert.True(list.IsRepliesBeside("3"));
            Assert.False(list.IsRepliesBeside("4"));

            Rect RepliesBounds(int index)
            {
                Control row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
                StackPanel replies = row.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "RecentPostReplies");
                return WorkspaceToolTipTests.Bounds(replies, window);
            }

            Rect textReplies = RepliesBounds(1);
            Rect longReplies = RepliesBounds(3);
            Assert.True(longReplies.X < textReplies.X - 100);

            (Rect Image, Rect Reply) ImageAndReply(int index, string replyId)
            {
                Control row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
                Border image = row.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "RecentPostThumbnail");
                Button reply = row.GetVisualDescendants().OfType<Button>().Single(c => Equals(c.Tag, replyId));
                return (WorkspaceToolTipTests.Bounds(image, window), WorkspaceToolTipTests.Bounds(reply, window));
            }

            var (opImage, firstReply) = ImageAndReply(0, "11");
            var (replyImage, imageReply) = ImageAndReply(2, "31");
            Assert.InRange(firstReply.Left - opImage.Right, 11, 13);
            Assert.InRange(imageReply.Left - replyImage.Right, 11, 13);
            Assert.True(firstReply.Bottom <= opImage.Bottom + 1);
            Assert.True(imageReply.Bottom <= replyImage.Bottom + 1);
            Control opRow = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            Control caption = opRow.GetVisualDescendants().OfType<Control>()
                .Single(c => (c.Name is "RecentPostExcerpt" or "RecentPostText") && c.IsEffectivelyVisible);
            Assert.True(firstReply.Top >= WorkspaceToolTipTests.Bounds(caption, window).Bottom);

            // Initial reply cap shows 2 replies + "+2 more replies"; clicking expands in-place while staying beside.
            Control post2Row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(1));
            StackPanel post2Replies = post2Row.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "RecentPostReplies");
            Assert.Equal(2, post2Replies.Children.OfType<Button>().Count());
            Button expandGroup = post2Replies.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostRepliesExpand");
            expandGroup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.Equal(4, post2Replies.Children.OfType<Button>().Count());
            Assert.True(list.IsRepliesBeside("2"));
            Assert.InRange(RepliesBounds(1).X, textReplies.X - 1, textReplies.X + 1);

            // Long reply text shows "more" and expands in-place without opening Reader or breaking side alignment.
            bool openedReader = false;
            list.NestedReaderRequested += (_, _) => openedReader = true;
            Button moreReply = opRow.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostReplyMore" && button.IsVisible);
            Assert.Equal("more", moreReply.Content);
            moreReply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.False(openedReader);
            Assert.True(list.IsReplyTextExpanded("1", "12"));
            Assert.True(list.IsRepliesBeside("1"));
            var (expandedImage, fullReply) = ImageAndReply(0, "12");
            Assert.True(fullReply.Top >= expandedImage.Bottom);
            Assert.InRange(fullReply.Left, expandedImage.Left - 1, expandedImage.Left + 1);
            Assert.True(fullReply.Width > firstReply.Width);
            Button lessReply = opRow.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostReplyMore" && button.IsVisible);
            Assert.Equal("less", lessReply.Content);

            // Collapsing via the replies header hides reply rows and stays preserved across same-thread SetPosts refresh.
            Button toggle = opRow.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostRepliesToggle");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.True(list.AreRepliesCollapsed("1"));
            Assert.Empty(opRow.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "RecentPostReplies").Children.OfType<Button>());

            // At 520 DIP narrow width, all posts stack their replies below.
            BooruReviewTestPlatform.Resize(window, 520);
            ContextGestures.Settle(window);
            Assert.False(list.IsRepliesBeside("1"));
            Assert.False(list.IsRepliesBeside("2"));
            Assert.False(list.IsRepliesBeside("3"));
            Assert.False(list.IsRepliesBeside("4"));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PostQueryMatchesIdBodySubjectAndAuthor()
    {
        InspectorRecentPost post = new("22497012", "#22497012", "", "Old Thread", "Old Thread: >>22481812", "")
        {
            Subject = "Training log",
            SummaryAuthor = "CoachAnon"
        };

        Assert.True(MainWindow.MatchesInspectorPostQuery(post, "22497012"));
        Assert.True(MainWindow.MatchesInspectorPostQuery(post, "22481812"));
        Assert.True(MainWindow.MatchesInspectorPostQuery(post, "training"));
        Assert.True(MainWindow.MatchesInspectorPostQuery(post, "coachanon"));
        Assert.False(MainWindow.MatchesInspectorPostQuery(post, "unrelated"));
    }

    [Fact]
    public void RepliesKeepFullVisibleTextForInlineExpansion()
    {
        string body = string.Join(" ", Enumerable.Repeat("Full reply text for D28/D30 expansion.", 14));
        ArchivedThreadView view = new(
            new ArchiveThreadSummary(new ResourceId("4chan", "g", "100"), "https://boards.4chan.org/g/thread/100", "", "",
                ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 2, 1),
            [
                new("100", 0, PostFieldPresence.All, Html: "opening"),
                new("101", 1, PostFieldPresence.All, Html: "<a href=\"#p100\" class=\"quotelink\">&gt;&gt;100</a> " + body)
            ],
            decimalPostOrder: true);
        ReaderQuoteGraph graph = ReaderQuoteGraph.Build(view, CancellationToken.None);

        InspectorReplyList replies = InspectorQuoteTargets.Replies(view, graph, null, "100", 12);
        InspectorReplyRef reply = Assert.Single(replies.Shown);
        Assert.Equal(1, replies.TotalCount);
        Assert.True(reply.ExcerptShortened);
        Assert.True(reply.FullText.Length > reply.Excerpt.Length);
        Assert.Contains(body, reply.FullText);
    }

    [Fact]
    public void AllNewPostsFilterAndReplyTextsExistInEveryLanguage()
    {
        Texts.Initialize();
        try
        {
            string[] baseKeys =
            [
                "detail.repliesToggle",
                "detail.replyExpand",
                "detail.replyCollapse",
                "detail.repliesMoreCount",
                "detail.repliesFewer",
                "detail.postFilter.group",
                "detail.postFilter.allLabel",
                "detail.postFilter.withMediaLabel",
                "detail.postFilter.searchPlaceholder",
                "detail.postFilter.reader",
                "detail.postFilter.gallery",
                "settings.downloads.posts.sideRepliesEnabled",
                "settings.downloads.posts.sideRepliesEnabledHint",
                "settings.downloads.posts.shortPostMaxChars",
                "settings.downloads.posts.shortPostMaxLines",
                "settings.downloads.posts.sidePostTextMinWidth",
                "settings.downloads.posts.sideReplyMinWidth",
                "settings.downloads.posts.sideReplyMaxWidth",
                "settings.downloads.posts.replyPreviewMaxLines",
                "settings.downloads.posts.initialVisibleReplies",
                "settings.downloads.posts.filterActionLabelsWidth",
                "settings.downloads.posts.filterSearchMinWidth"
            ];

            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                foreach (string key in baseKeys)
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
                foreach (int count in new[] { 1, 2, 5 })
                {
                    string toggle = Texts.Count("detail.repliesToggle", count);
                    string more = Texts.Count("detail.repliesMoreCount", count);
                    Assert.DoesNotContain("{0}", toggle);
                    Assert.DoesNotContain("{0}", more);
                    Assert.Contains(count.ToString(), toggle);
                    Assert.Contains(count.ToString(), more);
                }
            }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    }
}
