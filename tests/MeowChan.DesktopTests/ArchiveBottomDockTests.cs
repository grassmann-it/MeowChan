using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;
using static MeowChan.DesktopTests.ReaderMediaSidebarLayoutTests;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveBottomDockTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShallowDockKeepsActionsAfterIdleAndResizeWithoutPointerActivity(bool top) => OnDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using RenderTargetBitmap bitmap = new(new PixelSize(320, 180));
        ReaderMediaSidebar sidebar = new() { Height = 200, VerticalAlignment = top
            ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Bottom };
        MediaStageBar bar = sidebar.AttachStageBar("Shallow", sections: true);
        sidebar.SetDockPlacement(true, 960);
        Button outside = new() { Focusable = true, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Window window = new() { Width = 960, Height = 700, Content = new Grid { Children = { sidebar, outside } },
            Classes = { MeowChan.Desktop.Motion.MotionPolicy.OffClass } };
        try
        {
            window.Show();
            sidebar.Describe("#7", "portrait.png", "320 × 180", true, mediumKey: "portrait");
            sidebar.SetImageVerification(true);
            sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
            ContextGestures.Settle(window);
            Assert.True(outside.Focus(NavigationMethod.Tab));
            void Idle()
            {
                long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + 10 * System.Diagnostics.Stopwatch.Frequency;
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + System.Diagnostics.Stopwatch.Frequency);
            }
            Idle();
            Assert.Equal(0, bar.Opacity);
            Assert.False(bar.IsHitTestVisible);
            foreach (int height in new[] { 199, 160 })
            {
                sidebar.Height = height;
                ContextGestures.Settle(window);
                Idle();
                Assert.False(bar.IsKeyboardFocusWithin || bar.IsPointerOver);
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible && bar.IsEffectivelyVisible && bar.IsEffectivelyEnabled);
                Assert.Equal(DockStageMetrics.CompactBandHeight, bar.Bounds.Height);
                Assert.Equal(height, bar.TranslatePoint(new Point(0, bar.Bounds.Height), sidebar)!.Value.Y);
            }
            sidebar.Height = 200;
            ContextGestures.Settle(window);
            Assert.Equal(0, bar.Opacity);
            sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaDockKeepActionsBelow = 201 });
            ContextGestures.Settle(window);
            Idle();
            Assert.Equal(1, bar.Opacity);
            Assert.True(bar.IsHitTestVisible);
            sidebar.SetDockPlacement(false);
            ContextGestures.Settle(window);
            Idle();
            Assert.Equal(0, bar.Opacity);
        }
        finally
        {
            window.Close();
            sidebar.ReleasePicture();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WideDockWithoutPostSplitsSpaceBetweenTagsAndFile(bool overlay) => OnDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using RenderTargetBitmap bitmap = new(new PixelSize(320, 180));
        ReaderMediaSidebar sidebar = new();
        sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = overlay });
        MediaStageBar bar = sidebar.AttachStageBar("Wide", sections: true);
        sidebar.SetDockPlacement(true, 1920);
        Window window = new() { Content = sidebar, Width = 1920, Height = 340 };
        try
        {
            window.Show();
            sidebar.Describe("#7", "portrait.png", "320 × 180", true, mediumKey: "portrait");
            sidebar.SetImageVerification(true);
            sidebar.SetTags(["alpha", "beta"], null);
            sidebar.SetSectionTagTarget(() => true, null);
            sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
            ContextGestures.Settle(window);
            MediaStageLayout stage = Assert.IsType<MediaStageLayout>(bar.Parent);
            foreach (int width in new[] { 1920, 2560 })
            {
                window.PlatformImpl!.Resize(new Size(width, 340), WindowResizeReason.User);
                ContextGestures.Settle(window);
                DockStageMetricsTests.AssertWideColumns(stage, withPost: false);
                Assert.True(sidebar.Card.Bounds.Width < stage.Sections.Bounds.Left);
                Assert.True(stage.Sections.Bounds.Bottom <= bar.Bounds.Top);
            }
            var file = stage.Sections.Sections.Single(s => s.Kind == MediaInfoSectionKind.File);
            var facts = stage.Sections.Sections.Single(s => s.Kind == MediaInfoSectionKind.Facts);
            ContextGestures.Click(facts.Header);
            ContextGestures.Settle(window);
            Assert.True(facts.Expanded);
            Assert.False(file.Expanded);
            Assert.Equal(file.Bounds, facts.Bounds);
            Assert.True(stage.Sections.Sections.Single(s => s.Kind == MediaInfoSectionKind.Tags).Expanded);
            foreach (int width in new[] { 1599, 1600 })
            {
                window.PlatformImpl!.Resize(new Size(width, 340), WindowResizeReason.User);
                ContextGestures.Settle(window);
                Assert.Equal(width == 1600, stage.Sections.Horizontal);
                Assert.Equal(width == 1600, file.Expanded);
                Assert.False(facts.Expanded);
            }
        }
        finally
        {
            window.Close();
            sidebar.ReleasePicture();
        }
    });

    [Theory]
    [InlineData(MediaSidebarPlacement.Top)]
    [InlineData(MediaSidebarPlacement.Bottom)]
    public void DockHeightRespondsToPageResizeUntilManuallySized(MediaSidebarPlacement placement) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = Page();
            Window window = new() { Content = page, Width = 1440, Height = 900 };
            try
            {
                page.IsAvailable = true;
                page.ArchiveThreadListHiddenPreference = true;
                page.ApplyReaderMediaPreferences(page.ReaderMedia with
                {
                    Sidebar = true, SidebarAlways = true, SidebarPlacement = placement, MediaDockAutoHeightPercent = 40
                });
                window.Show();
                ArchivedThreadView thread = View(3);
                await page.LoadThreadAsync(thread.Summary.Id, true, thread);
                await page.WaitForReaderViewAsync();
                ContextGestures.Settle(window);
                var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                var host = page.FindControl<Grid>("ArchiveReaderPane")!;
                var header = page.FindControl<StackPanel>("ReaderHeaderRows")!;
                void CheckHeight(int height, bool manual)
                {
                    window.PlatformImpl!.Resize(new Size(1440, height), WindowResizeReason.User);
                    ContextGestures.Settle(window);
                    double expected = manual ? 340 : Math.Round((host.Bounds.Height - header.Bounds.Height) * 0.40);
                    Assert.Equal(expected, sidebar.Bounds.Height);
                }
                CheckHeight(900, false);
                CheckHeight(1200, false);
                page.ApplyMediaSidebarDockHeight(340);
                CheckHeight(1200, true);
                CheckHeight(900, true);
                page.MediaSidebarResizeGrip!.ResetRequested!();
                CheckHeight(900, false);
                Assert.False(page.ReaderMedia.SidebarDockHeightManual);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    internal static ArchivedThreadView View(int count, int firstPost = 100, bool attachMedia = true) => new(
        new ArchiveThreadSummary(new ResourceId("4chan", "g", firstPost.ToString()), $"https://boards.4chan.org/g/thread/{firstPost}", "", "",
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, count, 7),
        Enumerable.Range(0, count).Select(index => new CapturedPost((firstPost + index).ToString(), index, PostFieldPresence.All,
            Html: "post " + index, Author: "anon",
            Attachments: attachMedia && index % 2 == 0 ? new[] { new CapturedAttachment(0, "m" + index, OriginalFileName: index + ".png") } : null))
            .ToArray(),
        decimalPostOrder: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TagPopoverReceivesKeysBeforeArchiveAndLargeReaderCommands(bool largeReader) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using WriteableBitmap picture = new(new PixelSize(320, 180), new Vector(96, 96));
        PrivateTagStore store = new(profile.Path, lease);
        ShortcutBindingsSection saved = ShortcutService.CurrentSection;
        ShortcutService.Publish(new());
        ArchivePage page = Page();
        Window window = new() { Content = page, Width = 1440, Height = 900 };
        try
        {
            page.IsAvailable = true;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarPlacement = MediaSidebarPlacement.Bottom
            });
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ArchivedThreadView thread = View(3);
            await page.LoadThreadAsync(thread.Summary.Id, true, thread);
            await page.WaitForReaderViewAsync();
            if (largeReader) window.Content = page.DetachReader();
            ContextGestures.Settle(window);
            await page.MediaSidebarTask;
            ContextGestures.Settle(window);
            Assert.True(page.IsMediaSidebarAtBottom);

            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            string hash = new('a', 64);
            MediaLibraryEntry entry = new(thread.Summary.Id, "Thread", 1, DateTimeOffset.UtcNow, null,
                "100", 1, null, 0, "att-v1:" + hash, "/dir", "asset", hash, 1, "m1", "original", "one.png",
                SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
            var subject = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry));
            store.DefineAndSetMediaSubjects("portrait", [subject], null, default);
            sidebar.OpenTagsAsync = async (anchor, token) =>
            {
                var target = new MediaTagSession(subject, () => new(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                    (_, _, _) => throw new InvalidOperationException("Unexpected tag write."),
                    (_, _, _, _) => throw new InvalidOperationException("Unexpected tag write."));
                using QuickTagSession session = new(QuickTagTarget.For(target));
                await QuickTagPopover.Open(anchor, session, "one.png",
                    new QuickTagPopoverOptions { IsCurrent = () => !token.IsCancellationRequested }).Result;
            };
            sidebar.SetPostWithoutMedia(false);
            sidebar.Describe("No. 100", "one.png", "", true, mediumKey: "one");
            sidebar.SetImageVerification(true);
            sidebar.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "one", picture.PixelSize);
            ContextGestures.Settle(window);
            Task edit = sidebar.EditTagsFromShortcutAsync();
            await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current?.Surface?.AssignedButtons.Count == 1,
                "the assigned chip in the Reader tag editor");
            QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
            QuickTagSurface editor = Assert.IsType<QuickTagSurface>(popover.Surface);

            var received = new List<(Key Key, bool Handled)>();
            var editorHost = Assert.IsAssignableFrom<Control>(editor.GetVisualParent());
            editorHost.AddHandler(InputElement.KeyDownEvent, (_, e) => received.Add((e.Key, e.Handled)),
                RoutingStrategies.Tunnel, handledEventsToo: true);
            Button chip = Assert.Single(editor.AssignedButtons).Chip;
            Assert.True(chip.Focus());
            Assert.True(popover.OwnsKeySource(chip));
            Assert.False(CommandRouter.IsNativeInput(chip, Key.R));
            Key[] keys = [Key.I, Key.R, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D0, Key.F, Key.G, Key.M, Key.U, Key.H];
            foreach (Key key in keys) Press(chip, key, key == Key.I ? KeyModifiers.Shift : KeyModifiers.None);
            Assert.Equal(keys.Select(key => (key, false)), received);

            editor.FocusField();
            Assert.True(editor.Input.IsKeyboardFocusWithin);
            Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(editor.Input)).KeyTextInput("ir123450fgmuh");
            Assert.Equal("ir123450fgmuh", editor.Input.Text);
            Assert.True(popover.IsOpen);
            Assert.Equal("portrait", Assert.Single(store.ReadSnapshot().TagsOf(subject)).Name.Display);
            popover.Close();
            await edit;
            Assert.True(Press(sidebar, Key.I, KeyModifiers.Shift).Handled);
        }
        finally
        {
            QuickTagPopover.Current?.Close();
            window.Close();
            page.EndLifetime();
            ShortcutService.Publish(saved);
        }

        static KeyEventArgs Press(Control source, Key key, KeyModifiers modifiers)
        {
            KeyEventArgs press = new() { RoutedEvent = InputElement.KeyDownEvent, Source = source, Key = key, KeyModifiers = modifiers };
            source.RaiseEvent(press);
            // The popover tracks held keys across openings to swallow repeats.
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Source = source, Key = key, KeyModifiers = modifiers });
            return press;
        }
    });

    [Fact]
    public void EmbeddedAndLargeReaderShowPostsWithoutABottomDock() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        page.IsAvailable = true;
        Window embedded = new() { Content = page, Width = 1280, Height = 800 };
        try
        {
            embedded.Show();
            ArchivedThreadView thread = View(7);
            await page.LoadThreadAsync(thread.Summary.Id, true, thread);
            await page.WaitForReaderViewAsync();
            TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;

            AssertReader(embedded, page);

            Control largeReader = page.DetachReader();
            Window large = new() { Content = largeReader, Width = 1280, Height = 800 };
            try
            {
                large.Show();
                AssertReader(large, largeReader);
            }
            finally
            {
                large.Content = null;
                large.Close();
                page.AttachReader(largeReader);
            }

            AssertReader(embedded, page);

            void AssertReader(Window host, Control root)
            {
                ContextGestures.Settle(host);
                Assert.Contains(tabs, root.GetVisualDescendants());
                Assert.Same(posts, Assert.Single(root.GetVisualDescendants().OfType<ListBox>(),
                    list => list.Name == "ArchivePosts" && list.IsEffectivelyVisible));
                Assert.Same(host, TopLevel.GetTopLevel(posts));
                Assert.Equal(7, posts.ItemCount);
                Assert.Equal(thread.Posts.Select(post => post.PostId), posts.Items.OfType<ArchivePostRow>().Select(post => post.Id));
                Assert.Contains(posts.GetVisualDescendants().OfType<ListBoxItem>(),
                    card => card.IsEffectivelyVisible && card.Bounds.Height > 0);
                Assert.Empty(root.GetLogicalDescendants().OfType<BottomDockHost>());
                Assert.Empty(root.GetVisualDescendants().OfType<BottomDockHost>());
            }
        }
        finally
        {
            embedded.Close();
            page.EndLifetime();
        }
    });
}
