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
    private static ResourceDictionary Published(int shapePercent)
    {
        Config config = new() { PersonalAppearance = new() { ShapePercent = shapePercent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Light, config.PersonalDesignTokens).Tokens!;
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
            Assert.DoesNotContain(media.GetVisualDescendants().OfType<Image>(), image => image.Source is Bitmap);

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
                return returned.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap);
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
            Assert.Equal(WorkspaceMetrics.PostThumbnailEdge, summary.ColumnDefinitions[0].ActualWidth, 0);
            list.SetReplies("4244", new InspectorReplyList(
                [new("4246", ">>4246"), new("4247", ">>4247"), new("4248", ">>4248")], 1));

            list.SetNested("4244", new InspectorNestedPost("4243", "#4243 · 11:59", "2026-12-06 11:59", "",
                new ReaderBodyDocument("Quoted text", [], false)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(replies.IsVisible);
            Assert.Equal(3, replies.Children.OfType<Button>().Count());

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
}
