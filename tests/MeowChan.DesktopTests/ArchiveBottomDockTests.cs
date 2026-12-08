using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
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
        Window embedded = new() { Content = page, Width = 1280, Height = 800 };
        try
        {
            embedded.Show();
            ArchivedThreadView thread = View(7);
            await page.LoadThreadAsync(thread.Summary.Id, true, thread);
            Border content = page.FindControl<Border>("ArchiveReaderContent")!;
            TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            ContentPresenter presenter = page.FindControl<ContentPresenter>("ReaderTabContent")!;
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;

            ContextGestures.Settle(embedded);
            Assert.Contains(tabs, page.GetVisualDescendants());
            Assert.Contains(presenter, content.GetVisualDescendants());
            Assert.Contains(posts, presenter.GetVisualDescendants());
            Assert.True(posts.IsEffectivelyVisible);
            Assert.Equal(7, posts.ItemCount);
            Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());

            Control largeReader = page.DetachReader();
            Window large = new() { Content = largeReader, Width = 1280, Height = 800 };
            try
            {
                large.Show();
                ContextGestures.Settle(large);
                Assert.Contains(tabs, largeReader.GetVisualDescendants());
                Assert.Contains(posts, presenter.GetVisualDescendants());
                Assert.True(posts.IsEffectivelyVisible);
                Assert.Equal(7, posts.ItemCount);
                Assert.Empty(largeReader.GetLogicalDescendants().OfType<BottomDockHost>());
            }
            finally
            {
                large.Content = null;
                large.Close();
                page.AttachReader(largeReader);
            }

            ContextGestures.Settle(embedded);
            Assert.Contains(posts, presenter.GetVisualDescendants());
            Assert.True(posts.IsEffectivelyVisible);
            Assert.Empty(content.GetLogicalDescendants().OfType<BottomDockHost>());
        }
        finally
        {
            embedded.Close();
            page.EndLifetime();
        }
    });
}
