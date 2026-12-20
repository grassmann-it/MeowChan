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
