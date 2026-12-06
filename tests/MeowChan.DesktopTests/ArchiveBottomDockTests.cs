using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Archive;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
using static MeowChan.DesktopTests.ReaderMediaSidebarLayoutTests;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveBottomDockTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");

    private static ArchivedThreadView View(int count) => new(
        new ArchiveThreadSummary(Thread, "https://boards.4chan.org/g/thread/100", "", "",
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, count, 7),
        Enumerable.Range(0, count).Select(index => new CapturedPost((100 + index).ToString(), index, PostFieldPresence.All,
            Html: "post " + index, Author: "anon",
            Attachments: index % 2 == 0 ? new[] { new CapturedAttachment(0, "m" + index, OriginalFileName: index + ".png") } : null))
            .ToArray(),
        decimalPostOrder: true);

    [Fact]
    public void EmbeddedAndLargeReaderShowPostsWithoutABottomDock() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        try
        {
            ArchivedThreadView thread = View(7);
            await page.LoadThreadAsync(thread.Summary.Id, true, thread);
            Border content = page.FindControl<Border>("ArchiveReaderContent")!;
            TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;

            Assert.Contains(tabs, content.GetLogicalDescendants());
            Assert.Contains(posts, content.GetLogicalDescendants());
            Assert.Equal(7, posts.ItemCount);
            Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());

            Control largeReader = page.DetachReader();
            try
            {
                Assert.Contains(posts, largeReader.GetLogicalDescendants());
                Assert.Equal(7, posts.ItemCount);
                Assert.Empty(largeReader.GetLogicalDescendants().OfType<BottomDockHost>());
            }
            finally { page.AttachReader(largeReader); }

            Assert.Contains(posts, content.GetLogicalDescendants());
            Assert.Empty(content.GetLogicalDescendants().OfType<BottomDockHost>());
        }
        finally { page.EndLifetime(); }
    });
}
