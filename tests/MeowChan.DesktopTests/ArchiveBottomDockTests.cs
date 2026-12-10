using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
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
