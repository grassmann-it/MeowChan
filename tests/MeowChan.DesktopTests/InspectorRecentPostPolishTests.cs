using System.Collections.Specialized;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class InspectorRecentPostPolishTests
{
    private static ResourceDictionary Published(int shapePercent, ThemeTokenTheme theme = ThemeTokenTheme.Light)
    {
        Config config = new() { PersonalAppearance = new() { ShapePercent = shapePercent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, theme, config.PersonalDesignTokens).Tokens!;
        ResourceDictionary resources = new();
        DesignTokenRuntime.WriteResources(resources, tokens);
        return resources;
    }

    private static void Publish(Window window, int shapePercent)
    {
        foreach ((object key, object? value) in Published(shapePercent))
            window.Resources[key] = value;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuotePreviewKeepsAGapAndDoesNotTakeThePointer(bool anchorAtTop) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MiniReaderQuotePreview preview = new();
        Border target = new()
        {
            Width = 120, Height = 24, Background = Brushes.Transparent,
            VerticalAlignment = anchorAtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom
        };
        Window window = new()
        {
            Width = 400, Height = 300,
            Content = new Grid { Children = { target, preview } }
        };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Rect area = new(0, 0, 40, 16);
            Rect anchor = area.TransformToAABB(target.TransformToVisual(window)!.Value);
            window.MouseMove(anchor.Center);
            ContextGestures.Settle(window);
            int opened = 0;
            preview.Opened += (_, _) => opened++;
            preview.Request(target, area, TimeSpan.Zero, 3,
                _ => Task.FromResult<MiniReaderQuoteContent?>(new("No. 4244 · 12:00", "Quoted post body")));
            ContextGestures.Settle(window);

            Border card = Assert.IsType<Border>(preview.Child);
            Assert.Equal(new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8), card.Padding);
            Grid content = Assert.IsType<Grid>(card.Child);
            Assert.Equal(WorkspaceMetrics.Space4, content.RowSpacing);
            TextBlock header = Assert.IsType<TextBlock>(content.Children[0]);
            Assert.Contains("workspace-meta", header.Classes);
            Assert.Contains("tnum", header.Classes);
            TextBlock body = Assert.IsType<TextBlock>(content.Children[2]);
            Assert.Equal(3, body.MaxLines);
            Assert.Equal("Quoted post body", body.Text);
            OverlayPopupHost host = Assert.IsType<OverlayPopupHost>(card.FindAncestorOfType<OverlayPopupHost>());
            Assert.False(preview.IsHitTestVisible);
            Assert.False(host.IsHitTestVisible);
            Assert.True(preview.IsUsingOverlayLayer);
            Rect bounds = WorkspaceToolTipTests.Bounds(host, window);
            Assert.True(anchorAtTop ? bounds.Top >= anchor.Bottom + 6 : bounds.Bottom <= anchor.Top - 6, $"{bounds} / {anchor}");
            Assert.True(new Rect(window.ClientSize).Contains(bounds));
            window.InvalidateArrange();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Settle(window);
            window.MouseMove(anchor.Center + new Vector(1, 0));
            ContextGestures.Settle(window);
            Assert.True(target.IsPointerOver);
            Assert.True(preview.IsOpen);
            Assert.Equal(1, opened);

            window.MouseMove(bounds.Center);
            ContextGestures.Settle(window);
            Assert.False(preview.IsOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheConfiguredExcerptLinesApplyToExistingAndNewRows() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InspectorRecentPostList list = new();
        Window window = new() { Width = 480, Height = 400, Content = list };
        InspectorRecentPost post = new("1", "Post 1", "", "First excerpt", "Full text", "");
        try
        {
            list.SetPosts([post]);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextBlock Excerpt(int index, string text) => Assert.IsType<ReaderPostItem>(list.ContainerFromIndex(index))
                .GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == text);

            Assert.Equal(3, Excerpt(0, post.Excerpt).MaxLines);
            list.SetExcerptLines(8);
            Assert.Equal(8, Excerpt(0, post.Excerpt).MaxLines);
            InspectorRecentPost later = post with { Id = "2", Excerpt = "Second excerpt" };
            list.SetPosts([post, later]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(8, Excerpt(1, later.Excerpt).MaxLines);
            list.SetExcerptLines(1);
            Assert.Equal(1, Excerpt(1, later.Excerpt).MaxLines);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(465)]
    [InlineData(760)]
    public void MovingSelectionMeasuresEachPostBeforePlacingRepliesAndActions(int width) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        ResourceId thread = new("fixture", "g", "1");
        CapturedPost captured = new("1", 0, PostFieldPresence.All);
        GalleryEntry entry = new(new(thread, fixture.Directory, fixture.Asset.AssetId), fixture.Snapshot,
            fixture.Asset, captured, fixture.Attachment, false, false);
        string text = string.Join(" ", Enumerable.Repeat("The post text wraps at the available reading width.", 3));
        InspectorRecentPost[] posts = Enumerable.Range(1, 4).Select(index => new InspectorRecentPost(
            index.ToString(), "Anonymous", "", text, text, "")).ToArray();
        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts", "downloads-posts" } };
        list.CanCopyPostLink = _ => true;
        list.SetReplyExpansion(Config.ReaderRepliesAlways, 8);
        list.SetPosts(posts, "1");
        list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { ["1"] = [entry], ["3"] = [entry] });
        Window window = new() { Width = width, Height = 1100, Content = list };
        try
        {
            window.Show();
            list.SplitMode = true;
            foreach (int index in new[] { 0, 1, 2, 3, 1, 0 })
            {
                list.SelectedIndex = index;
                list.ContainerFromIndex(index)?.Focus();
                ContextGestures.Settle(window);
                foreach (string id in new[] { "1", "2" })
                    list.SetReplies(id, new([new("42", ">>42") { Metadata = "Anonymous", Excerpt = text }], 0));
                ContextGestures.Settle(window);
                foreach (Control row in list.GetRealizedContainers())
                {
                    var visible = row.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).ToArray();
                    Rect? BoundsOf(string name) => visible.FirstOrDefault(control => control.Name == name) is { } control
                        ? WorkspaceToolTipTests.Bounds(control, window) : null;
                    Rect rowBounds = WorkspaceToolTipTests.Bounds(row, window);
                    string id = Assert.IsType<InspectorRecentPost>(row.DataContext).Id;
                    Rect? body = BoundsOf("RecentPostText") ?? BoundsOf("RecentPostExcerpt");
                    Rect? replies = BoundsOf("RecentPostReplies");
                    Rect? actions = BoundsOf("RecentPostActions");
                    if (body is { } textBounds && replies is { } replyBounds)
                        Assert.True(textBounds.Bottom <= replyBounds.Top + 1, $"{id}: {textBounds} / {replyBounds}");
                    if (actions is { } actionBounds)
                    {
                        Assert.Equal(posts[index].Id, id);
                        Assert.True((replies ?? body)?.Bottom <= actionBounds.Top + 1);
                        Assert.True(actionBounds.Bottom <= rowBounds.Bottom + 1);
                    }
                    if (id is "2" or "4")
                    {
                        Assert.Null(BoundsOf("RecentPostThumbnail"));
                        Assert.Null(BoundsOf("RecentPostGallery"));
                        Assert.Null(BoundsOf("RecentPostQueue"));
                        if (body is { } fullWidth)
                            Assert.InRange(fullWidth.X, rowBounds.X, rowBounds.X + 24);
                    }
                    if (id == "1" && BoundsOf("RecentPostThumbnail") is { } thumbnail)
                        Assert.Equal(width < 520 ? WorkspaceMetrics.PostThumbnailEdge : ReaderDisplayPreferences.ReaderOpeningMediaWidthDefault, thumbnail.Width);
                }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ScrollingPastAnExpandedPostSurvivesRefreshAndLateDecode() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        ResourceId thread = new("fixture", "g", "1");
        const int openedIndex = 2;
        const string openedId = "3";
        CapturedPost captured = new(openedId, openedIndex, PostFieldPresence.All);
        GalleryEntry entry = new(new(thread, fixture.Directory, fixture.Asset.AssetId), fixture.Snapshot,
            fixture.Asset, captured, fixture.Attachment, false, false);
        Assert.Null(entry.Attachment!.Width);
        Assert.Null(entry.Attachment.Height);

        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts" } };
        Window window = new() { Width = 380, Height = 540, Content = list };
        InspectorRecentPost[] posts = Enumerable.Range(1, 80).Select(number =>
        {
            string excerpt = number % 3 == 0 ? "First line\nSecond line\nThird line" : "Short reply";
            return new InspectorRecentPost(number.ToString(), $"Post {number}", "", excerpt, excerpt, "");
        }).ToArray();
        Bitmap thumbnail = Assert.IsType<Bitmap>(await ArchiveListThumbnails.LoadAsync(
            new(entry.Manifest, entry.Asset), null, CancellationToken.None));
        TaskCompletionSource<bool> allowDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] held = Enumerable.Range(0, ThumbnailDecodeGate.InspectorPostMediaSlots).Select(_ =>
            list.PreviewGate.RunAsync(ThumbnailDecodePriority.Image, () => allowDecode.Task, CancellationToken.None)).ToArray();
        try
        {
            Publish(window, 100);
            list.SetPosts(posts);
            list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { [openedId] = [entry] });
            list.SetDecodePaused(false);
            window.Show();
            Layout();
            list.SelectedIndex = openedIndex;
            Assert.True(list.FocusPosts());
            Press(Key.Space);
            Layout();
            Assert.Equal(openedId, list.OpenPostId);
            var row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(openedIndex));
            PostMediaView media = row.GetVisualDescendants().OfType<PostMediaView>().Single();
            double reservedHeight = Assert.Single(media.Cells).Bounds.Height;
            Assert.True(reservedHeight > 120);
            Assert.Equal(entry.EntryKey, Assert.IsType<GalleryEntry>(media.Current).EntryKey);
            Assert.All(media.GetVisualDescendants().OfType<Image>().Select(image => image.Source).OfType<Bitmap>(),
                shown => Assert.Same(thumbnail, shown));

            var scroll = Assert.IsType<ScrollViewer>(list.Scroll);
            var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            double offset = scroll.Offset.Y + 2000;
            scroll.Offset = new Vector(scroll.Offset.X, offset);
            Layout();
            Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
            var anchor = FirstVisible();
            Assert.NotEqual(openedId, anchor.Id);

            // A capture rereads the post/document objects while the panel-sized decode is still queued.
            posts = posts.Select(post => post with { Body = new(() => new ReaderBodyDocument(post.ExpandedText, [], false)) }).ToArray();
            list.SetPosts(posts);
            Layout();
            AssertPosition();

            allowDecode.TrySetResult(true);
            await Task.WhenAll(held);
            Layout();
            Assert.DoesNotContain(media.GetVisualDescendants().OfType<Image>(), image => image.Source is Bitmap);
            Assert.InRange(Assert.Single(media.Cells).Bounds.Height, reservedHeight - 1, reservedHeight + 1);
            AssertPosition();

            // A change to the selected row must retain the visible anchor even if the old container is recycled.
            posts = posts.Select(post => post.Id == openedId ? post with { Metadata = "Edited post" } : post).ToArray();
            list.SetPosts(posts);
            Layout();
            AssertPosition();
            Assert.Equal(openedId, Assert.IsType<InspectorRecentPost>(list.SelectedItem).Id);

            // A new reply ahead of the viewport changes row indices. The same post stays at the same viewport Y.
            int corrections = list.AnchorCorrections;
            list.SetPosts([posts[0], posts[1] with { Id = "new", Metadata = "New reply" }, .. posts.Skip(1)]);
            Assert.Equal(corrections, list.AnchorCorrections);
            Layout();
            Assert.InRange(list.AnchorCorrections, corrections, corrections + 1);
            AssertAnchor();
            Assert.Equal(openedId, list.OpenPostId);
            scroll.ScrollToHome();
            Layout();
            var returned = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(openedIndex + 1));
            Assert.True(returned.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "RecentPostDetails").IsVisible);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout();
                return returned.GetVisualDescendants().OfType<Image>()
                    .Any(image => image.Source is Bitmap decoded && !ReferenceEquals(decoded, thumbnail));
            }, "the expanded post's preview after returning to the viewport");

            void AssertPosition()
            {
                Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
                AssertAnchor();
                Assert.Equal(openedId, list.OpenPostId);
            }

            void AssertAnchor()
            {
                var now = FirstVisible();
                Assert.Equal(anchor.Id, now.Id);
                Assert.InRange(now.Top, anchor.Top - 1, anchor.Top + 1);
            }

            (string Id, double Top) FirstVisible() => list.GetRealizedContainers()
                .Select(item => (Item: item, Top: item.TranslatePoint(default, viewport)?.Y ?? double.NaN))
                .Where(row => row.Top + row.Item.Bounds.Height > 0 && row.Top < viewport.Bounds.Height)
                .OrderBy(row => row.Top)
                .Select(row => (((InspectorRecentPost)row.Item.DataContext!).Id, row.Top)).First();
        }
        finally
        {
            allowDecode.TrySetResult(true);
            await Task.WhenAll(held);
            window.Close();
            MediaTileThumbnails.Release(thumbnail);
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        void Press(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        }
    });

    [Fact]
    public void SwitchingBetweenSplitAndInlineKeepsAnExistingAllowedThumbnail() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        ResourceId thread = new("fixture", "g", "1");
        CapturedPost captured = new("2", 1, PostFieldPresence.All);
        GalleryEntry entry = new(new(thread, fixture.Directory, fixture.Asset.AssetId), fixture.Snapshot,
            fixture.Asset, captured, fixture.Attachment, false, false);
        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts" }, SplitMode = true };
        Window window = new() { Width = 480, Height = 520, Content = list };
        InspectorRecentPost first = new("1", "Earlier post", "", "Short reply", "Short reply", "");
        InspectorRecentPost second = new("2", "Post with an image", "", "Short reply", "Short reply", "");
        Dictionary<string, IReadOnlyList<GalleryEntry>> entries = new() { [second.Id] = [entry] };
        try
        {
            Publish(window, 100);
            list.SetPosts([first, second], openingPostId: second.Id);
            list.SetThumbnails(entries);
            list.SetDecodePaused(false);
            window.Show();
            ContextGestures.Settle(window);
            ListBoxItem row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(1));
            PostMediaView media = row.GetVisualDescendants().OfType<PostMediaView>().Single();
            Border picture = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RecentPostThumbnail");
            var host = Assert.IsType<Grid>(picture.Parent);
            var frame = Assert.IsType<Border>(host.Parent);
            const string elevation = "Workspace.Elevation.E0";
            var light = window.Resources[elevation];
            Assert.NotNull(light);
            Assert.Equal(light, frame.Background);
            var dark = Published(100, ThemeTokenTheme.Dark)[elevation];
            Assert.NotEqual(light, dark);
            window.Resources[elevation] = dark;
            ContextGestures.Settle(window);
            Assert.Equal(dark, frame.Background);
            window.Resources[elevation] = light;
            ContextGestures.Settle(window);
            Assert.Equal(light, frame.Background);
            ImageBrush brush = Assert.IsType<ImageBrush>(picture.Background);
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return brush.Source is Bitmap;
            }, "the row thumbnail");
            Bitmap bitmap = Assert.IsType<Bitmap>(brush.Source);
            using ScrollWorkProbe work = new();
            list.SelectedIndex = 1;
            ContextGestures.Settle(window);
            Assert.True(picture.IsEffectivelyVisible);
            Assert.False(media.IsVisible);

            list.SplitMode = false;
            ContextGestures.Settle(window);
            Assert.False(picture.IsEffectivelyVisible);
            Assert.True(media.IsEffectivelyVisible);

            list.SplitMode = true;
            ContextGestures.Settle(window);
            Assert.True(picture.IsEffectivelyVisible);
            Assert.False(media.IsVisible);
            Assert.Same(bitmap, brush.Source);
            Assert.Equal(0, work[ScrollWorkProbe.Phase.ThumbnailRequest].Calls);

            list.SetReplies(second.Id, new InspectorReplyList([new(first.Id, "#" + first.Id) { Metadata = first.Metadata, Excerpt = first.Excerpt }], 0));
            ContextGestures.Settle(window);
            StackPanel replies = Assert.Single(row.GetVisualDescendants().OfType<StackPanel>(), part => part.Name == "RecentPostReplies");
            Assert.True(replies.IsEffectivelyVisible && replies.Bounds.Height > 0);
            Assert.True(replies.TranslatePoint(new Point(0, replies.Bounds.Height), row)!.Value.Y <= row.Bounds.Height);
            list.SetReplies(second.Id, new InspectorReplyList([], 0));
            double shortHeight = RowHeight();
            Assert.False(replies.IsEffectivelyVisible);

            list.PreviewAllowed = _ => false;
            list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>>(entries));
            Assert.False(picture.IsEffectivelyVisible);
            Assert.Null(brush.Source);

            var earlier = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(0));
            Point earlierTop = earlier.TranslatePoint(default, list)!.Value;
            list.SetPosts([first, second with { ExpandedText = string.Join('\n', Enumerable.Repeat("Longer reply", 12)) }],
                openingPostId: second.Id);
            Assert.True(RowHeight() > shortHeight);
            var currentEarlier = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(0));
            Assert.Equal(first.Id, Assert.IsType<InspectorRecentPost>(currentEarlier.DataContext).Id);
            Assert.Equal(earlierTop, currentEarlier.TranslatePoint(default, list)!.Value);

            double RowHeight()
            {
                ContextGestures.Settle(window);
                return Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(1)).Bounds.Height;
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ExpandedPostFitsTheViewportAndWrapsBesideItsMedia() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var image = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        using var clip = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        ResourceId thread = new("fixture", "g", "1");
        CapturedPost captured = new("1", 0, PostFieldPresence.All);
        GalleryEntry Medium(ArchiveAttachmentMatchingTests.Fixture fixture, int width, int height, int position = 1) =>
            new(new(thread, fixture.Directory, fixture.Asset.AssetId), fixture.Snapshot, fixture.Asset, captured,
                fixture.Attachment with { Width = width, Height = height, Position = position }, false, false);

        GalleryEntry portrait = Medium(image, 540, 960);
        GalleryEntry landscape = Medium(image, 960, 540);
        GalleryEntry video = Medium(clip, 540, 960);
        string longText = string.Join('\n', Enumerable.Repeat("Long text wraps inside the reading column even when the dock is very wide.", 48));
        (string Text, GalleryEntry[] Media)[] cases =
        [
            ("Portrait", [portrait]), ("Landscape", [landscape]), ("Video with another attachment", [video, Medium(image, 960, 540, 2)]),
            ("Text only", []), (longText, [portrait])
        ];
        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts" } };
        list.VideoController = new ReaderInlineVideoController();
        // Poster verification opens the video on a separate gate before entering PreviewGate.
        var posterReads = Assert.IsType<ThumbnailDecodeGate>(typeof(InspectorVideoPosters)
            .GetField("_posterReads", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list.VideoPosters));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        Window window = new() { Width = 1920, Height = 650, Content = list };
        TaskCompletionSource<bool> allowDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] held = Enumerable.Range(0, ThumbnailDecodeGate.InspectorPostMediaSlots).Select(_ =>
            list.PreviewGate.RunAsync(ThumbnailDecodePriority.Image, () => allowDecode.Task, CancellationToken.None)).ToArray();
        using DockLayoutCycleProbe cycles = new();
        try
        {
            Publish(window, 100);
            list.SetDecodePaused(false);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            foreach ((string text, GalleryEntry[] entries) in cases)
            {
                InspectorRecentPost post = new("1", "Author · 1 minute ago", "", text, text, "") { SummaryNumber = "#1" };
                list.SetPosts([post], openingPostId: post.Id);
                list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { [post.Id] = entries });
                list.SetReplies(post.Id, new InspectorReplyList([new("2", "#2") { Metadata = "Author · just now", Excerpt = "One reply" }], 0));
                foreach (int width in new[] { 360, 700, 1100, 1880 })
                foreach (int height in new[] { 300, 600 })
                {
                    list.Width = width;
                    list.Height = height;
                    ContextGestures.Settle(window);
                    var row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(0));
                    var scroll = Assert.IsType<ScrollViewer>(list.Scroll);
                    var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
                    Rect InViewport(Control control) => new(control.TranslatePoint(default, viewport)!.Value, control.Bounds.Size);
                    T Part<T>(string name) where T : Control => row.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
                    Rect header = InViewport(Part<Grid>("RecentPostSummary"));
                    ReaderBodyTextBlock body = Part<ReaderBodyTextBlock>("RecentPostText");
                    Rect bodyBounds = InViewport(body);
                    Rect replies = InViewport(Part<StackPanel>("RecentPostReplies"));
                    ActionLabelRow actions = Part<ActionLabelRow>("RecentPostActions");
                    Rect actionBounds = InViewport(actions);
                    PostMediaView media = Part<PostMediaView>("RecentPostMedia");
                    Assert.True(replies.Top >= bodyBounds.Bottom - 1 && actionBounds.Top >= replies.Bottom - 1);
                    if (entries.Length == 0)
                    {
                        Assert.False(media.IsVisible);
                        Assert.InRange(header.Width, row.Bounds.Width - 24, row.Bounds.Width);
                        Assert.True(bodyBounds.Top >= header.Bottom - 1);
                    }
                    else
                    {
                        Rect picture = InViewport(Part<Border>("PostMediaPicture"));
                        Rect cell = media.Cells[0].Bounds;
                        double aspect = (double)entries[0].Attachment!.Width!.Value / entries[0].Attachment!.Height!.Value;
                        Assert.Equal(aspect, cell.Width / cell.Height, 6);
                        Assert.InRange(picture.Height, 1, scroll.Viewport.Height - header.Height + 1);
                        if (aspect > 1) Assert.True(picture.Width <= .6 * row.Bounds.Width + 1);
                        if (width >= 700)
                        {
                            Assert.InRange(header.Top, picture.Top - 1, picture.Top + 1);
                            Assert.InRange(bodyBounds.Left, header.Left - 1, header.Left + 1);
                            Assert.True(header.Left >= picture.Right + WorkspaceMetrics.Space12 - 1);
                            Assert.InRange(bodyBounds.Width, 359, InspectorPostMediaLayout.PostReadingWidth(body.FontSize) + 1);
                            if (text == longText) Assert.True(bodyBounds.Height > picture.Height);
                        }
                        else
                        {
                            Assert.True(picture.Top >= header.Bottom - 1);
                            Assert.True(bodyBounds.Top >= InViewport(media).Bottom - 1);
                        }
                        if (entries.Length > 1)
                        {
                            Assert.Equal(new[] { 0, 1 }, media.Filmstrip.AllIndexes);
                            Assert.True(InViewport(media.Filmstrip).Top >= picture.Bottom);
                            if (width >= 700) Assert.True(InViewport(media.Filmstrip).Right < bodyBounds.Left);
                        }
                    }
                    if (width == 1880 && height == 600 && text != longText)
                    {
                        Rect visible = new Rect(scroll.Viewport).Inflate(1);
                        Assert.Equal(0, scroll.Offset.Y);
                        Assert.True(visible.Contains(actionBounds));
                        Assert.All(actions.Children.OfType<Button>().Where(button => button.IsVisible),
                            button => Assert.True(visible.Contains(InViewport(button))));
                        if (media.IsVisible) Assert.True(visible.Contains(InViewport(media)));
                        if (text == "Portrait")
                        {
                            Assert.True(row.Focus(NavigationMethod.Tab));
                            Tab();
                            Assert.True(Part<Border>("PostMediaPicture").IsFocused);
                            Tab();
                            Assert.True(Assert.Single(Part<StackPanel>("RecentPostReplies").Children.OfType<Button>()).IsFocused);
                            Tab();
                            Assert.True(Part<Button>("RecentPostRead").IsFocused);
                        }
                    }
                }
            }
            cycles.AssertNoCycles("expanded post viewport matrix");
        }
        finally
        {
            try { window.Close(); }
            finally
            {
                allowDecode.TrySetResult(true);
                try
                {
                    await Task.WhenAll(held);
                    await list.VideoController.CloseForShutdownAsync();
                }
                finally
                {
                    await BooruComponentDispatcher.WaitUntilAsync(
                        () => posterReads.Free == ThumbnailDecodeGate.InspectorPostMediaSlots
                           && list.PreviewGate.Free == ThumbnailDecodeGate.InspectorPostMediaSlots,
                        "video poster and thumbnail reads to finish before deleting clip.webm");
                }
            }
        }

        void Tab()
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
        }
    });

    [Fact]
    public void RecentPostRowUsesMutedCenteredDisclosureReplyGapsDynamicCardRadiusAndReadIcon() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();

        InspectorRecentPostList list = new();
        Window window = new()
        {
            Width = 480,
            Height = 400,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = list
        };
        try
        {
            Publish(window, 100);
            InspectorRecentPost post = new("4244", "#4244 · 12:00", "2026-12-06 12:00", "First line", "Full body", "0 media");
            list.SetPosts([post]);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ReaderPostItem row = Assert.IsType<ReaderPostItem>(list.ContainerFromIndex(0));
            Panel disclosure = row.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "RecentPostDisclosure");
            Assert.Equal(VerticalAlignment.Center, disclosure.VerticalAlignment);
            var glyph = Assert.IsType<IconGlyph>(Assert.Single(disclosure.Children));
            var chevron = Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child);

            Assert.True(window.TryFindResource("Workspace.Muted", ThemeVariant.Light, out object? lightMuted));
            Assert.Equal(lightMuted, chevron.Stroke);
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.TryFindResource("Workspace.Muted", ThemeVariant.Dark, out object? darkMuted));
            Assert.NotEqual(lightMuted, darkMuted);
            Assert.Equal(darkMuted, chevron.Stroke);
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();

            Assert.True(list.FocusPosts());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("4244", list.OpenPostId);
            Assert.Equal(VerticalAlignment.Top, disclosure.VerticalAlignment);

            StackPanel replies = row.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "RecentPostReplies");
            Assert.Equal(WorkspaceMetrics.Space8, replies.Spacing);
            Grid summary = Assert.Single(row.GetVisualDescendants().OfType<Grid>(), grid => grid.Name == "RecentPostSummary");
            double thumbnailEdge = ReaderDisplayPreferences.PostPreviewEdge(Config.ReaderThumbnailWidthDefault,
                summary.Bounds.Width, textRoom: 220);
            Assert.Equal(thumbnailEdge, summary.ColumnDefinitions[0].Width.Value);
            Control summaryText = Assert.Single(summary.Children, child => Grid.GetColumn(child) == 1);
            Assert.Equal(thumbnailEdge + WorkspaceMetrics.Space12, summaryText.Bounds.Left, 0);
            list.SetReplies("4244", new InspectorReplyList(
                [new("4246", ">>4246"), new("4247", ">>4247"), new("4248", ">>4248")], 1));

            list.SetNested("4244", new InspectorNestedPost("4243", "#4243 · 11:59", "2026-12-06 11:59", "",
                new ReaderBodyDocument("Quoted text", [], false)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(replies.IsVisible);
            Assert.Equal(new[] { "4246", "4247", "4248" }, replies.Children.OfType<Button>().Select(button => button.Tag as string));

            Border nested = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RecentPostNested");
            Assert.True(nested.IsVisible);
            Assert.Equal(new Thickness(2, 0, 0, 0), nested.BorderThickness);
            foreach (int shapeScale in new[] { 0, 150 })
            {
                Publish(window, shapeScale);
                Assert.Equal(default, nested.CornerRadius);
                Assert.Equal(new Thickness(2, 0, 0, 0), nested.BorderThickness);
            }

            Button read = row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostRead");
            Assert.Equal(Texts.T("detail.openRecentPost"), ToolTip.GetTip(read));
            Assert.Equal(CommandCatalog.Get("thread.read").Icon, IconButtons.KeyOf(read));

            ContentPresenter presenter = read.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(part => part.Name == "PART_ContentPresenter");
            IconLabel iconLabel = Assert.IsAssignableFrom<IconLabel>(presenter.Child);
            Assert.Equal(2, iconLabel.Children.Count);
            Assert.IsType<Border>(iconLabel.Icon);
            TextBlock label = iconLabel.Label;
            Assert.Equal(Texts.T("detail.openRecentPost"), label.Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void InitialSetPostsUsesSingleBatchResetWhileLiveUpdatesStayIncremental() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InspectorRecentPostList list = new();
        var notifications = new List<NotifyCollectionChangedAction>();
        var items = Assert.IsAssignableFrom<INotifyCollectionChanged>(list.ItemsSource);
        items.CollectionChanged += (_, e) => notifications.Add(e.Action);

        list.SetPosts([]);
        Assert.Empty(notifications);

        InspectorRecentPost[] initial = Enumerable.Range(1, 20).Select(index => new InspectorRecentPost(
            index.ToString(), $"Post {index}", "", $"Excerpt {index}", $"Full text {index}", "",
            Body: new(() => new ReaderBodyDocument($"Full text {index}", [], false)))).ToArray();
        list.SetPosts(initial, openingPostId: "1");

        Assert.Equal([NotifyCollectionChangedAction.Reset], notifications);
        Assert.Equal(20, list.ItemCount);
        Assert.All(list.Items.OfType<InspectorRecentPost>(), item => Assert.Null(item.Body));
        Assert.Equal("1", Assert.IsType<InspectorRecentPost>(list.SelectedItem).Id);

        notifications.Clear();
        list.SelectedIndex = 5;
        InspectorRecentPost added = new("21", "Post 21", "", "Excerpt 21", "Full text 21", "");
        InspectorRecentPost[] updated = [initial[0], added, .. initial.Skip(1).Select(post =>
            post.Id == "6" ? post with { Metadata = "Edited" } : post)];
        list.SetPosts(updated, openingPostId: "1");

        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, notifications);
        Assert.Contains(NotifyCollectionChangedAction.Add, notifications);
        Assert.Contains(NotifyCollectionChangedAction.Replace, notifications);
        Assert.Equal(21, list.ItemCount);
        Assert.Equal("6", Assert.IsType<InspectorRecentPost>(list.SelectedItem).Id);

        list.SetPosts(null);
        Assert.Equal(0, list.ItemCount);
        notifications.Clear();

        list.SetPosts(initial, openingPostId: "1");
        Assert.Equal([NotifyCollectionChangedAction.Reset], notifications);
        Assert.Equal(20, list.ItemCount);
    });
}
