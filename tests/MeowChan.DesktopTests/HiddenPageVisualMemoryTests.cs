using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class HiddenPageVisualMemoryTests
{
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void MediaPageSuspendHiddenPanelReleasesPictureLeaseWithoutDroppingSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Bitmap bitmap = CreateTestBitmap();
        using MediaTileEnterTests.Fixture fixture = new();
        fixture.ShowPanelOn(0);
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(fixture.Page.Panel);

        int releases = 0;
        panel.ShowPicture(bitmap, _ => releases++, playable: false, 400, 400, mediumKey: "media-hidden-1");
        Assert.Same(bitmap, panel.Shown);
        Assert.True(panel.Load.HasPicture);
        Assert.True(fixture.Page.IsPanelShown);
        Assert.NotNull(fixture.Page.PanelRow);

        fixture.Page.SuspendHiddenPanel();

        Assert.Equal(1, releases);
        Assert.Null(panel.Shown);
        Assert.False(panel.Load.HasPicture);
        Assert.True(fixture.Page.IsPanelShown);
        Assert.NotNull(fixture.Page.PanelRow);
        Assert.True((bool)typeof(MediaPage).GetField("_panelDirty", InstanceNonPublic)!.GetValue(fixture.Page)!);
    });

    [Fact]
    public void ArchiveMediaCountCacheReleasesWorkSnapshotReferencesWhileKeepingCounts()
    {
        ArchiveMediaCountCache cache = new();
        ResourceId id = new("4chan", "g", "101");
        const string url = "https://archive.test/g/thread/101";
        ArchiveThreadSummary summary = new(id, url, "Subject", "", ThreadSourceState.Active, false, default, null, 1, 0);
        ThreadWorkSnapshot snapshot = new(url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>());

        ArchiveMediaCountWorkStamp stamp = Assert.IsType<ArchiveMediaCountWorkStamp>(cache.Stamp(snapshot));
        Assert.True(cache.Store(cache.Epoch, summary, stamp, new ArchiveThreadMediaCount(5)));
        Assert.Equal(1, cache.Count);
        Assert.Equal(1, cache.RetainedWorkSnapshotCount);

        cache.ReleaseWorkSnapshotReferences();

        Assert.Equal(0, cache.RetainedWorkSnapshotCount);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet(summary, stamp, out ArchiveThreadMediaCount? hit));
        Assert.NotNull(hit);
        Assert.Equal(5, hit.SavedVersions);
    }

    [Fact]
    public void ArchivePageReleaseHiddenMediaAndStateReleaseSidebarBitmapsAndWorkSnapshotReferences() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Bitmap picture = CreateTestBitmap();
        using Bitmap stripPicture = CreateTestBitmap();
        ArchivePage page = new();
        try
        {
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(
                typeof(ArchivePage).GetMethod("EnsureMediaSidebar", InstanceNonPublic)!.Invoke(page, null));
            typeof(ArchivePage).GetField("_mediaSidebarShown", InstanceNonPublic)!.SetValue(page, true);

            int pictureReleases = 0;
            int stripReleases = 0;
            sidebar.ShowPicture(picture, _ => pictureReleases++, playable: false, 400, 400, mediumKey: "archive-hidden-1");
            // The Archive stage uses its position controls and returns unsolicited strip bitmaps immediately.
            Assert.False(sidebar.ShowStrip(2, 0, 4, index => "file-" + index, samePost: false));
            sidebar.SetStripPicture(0, stripPicture, _ => stripReleases++);
            Assert.Equal(1, stripReleases);

            ResourceId id = new("4chan", "g", "202");
            const string url = "https://archive.test/g/thread/202";
            ArchiveThreadSummary summary = new(id, url, "Subject", "", ThreadSourceState.Active, false, default, null, 1, 0);
            ThreadWorkSnapshot snapshot = new(url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>());
            ArchiveMediaCountWorkStamp stamp = Assert.IsType<ArchiveMediaCountWorkStamp>(page.ArchiveMediaCountCache.Stamp(snapshot));
            Assert.True(page.ArchiveMediaCountCache.Store(page.ArchiveMediaCountCache.Epoch, summary, stamp, new ArchiveThreadMediaCount(3)));
            Assert.Equal(1, page.ArchiveMediaCountCache.RetainedWorkSnapshotCount);

            page.ReleaseHiddenMedia();

            Assert.Equal(1, pictureReleases);
            Assert.Equal(1, stripReleases);
            Assert.Null(sidebar.Shown);
            Assert.False(sidebar.Load.HasPicture);
            Assert.False(sidebar.StripVisible);
            Assert.True(page.IsMediaSidebarShown);
            Assert.True((bool)typeof(ArchivePage).GetField("_mediaSidebarDirty", InstanceNonPublic)!.GetValue(page)!);

            page.ReleaseHiddenState();

            Assert.Equal(0, page.ArchiveMediaCountCache.RetainedWorkSnapshotCount);
            Assert.Equal(1, page.ArchiveMediaCountCache.Count);
        }
        finally
        {
            page.EndLifetime();
        }
    });

    [Fact]
    public async Task ArchiveParksLargeThreadAndDropsFindAndCalendarBeforeRestoringThePost()
    {
        using ReaderArchiveTestFixture archive = new();
        ResourceId thread = new("synthetic", "memory", "500");
        string padding = new(' ', 8192);
        CapturedPost[] captured = Enumerable.Range(1, 100).Select(index => new CapturedPost(
            index.ToString(), index, PostFieldPresence.All, DateTimeOffset.UnixEpoch.AddDays(index),
            Html: $"Post {index} <a href=\"#p1\" class=\"quotelink\">&gt;&gt;1</a>{padding}")).ToArray();
        ArchivedThreadView view = await archive.CaptureAsync(thread, "Memory fixture", captured);
        archive.Run(page =>
        {
            page.ReaderProjectionBudget = () => 1048576L;
            Window window = new() { Content = page, Width = 1440, Height = 880 };
            window.Show();
            try
            {
                ReaderArchiveTestFixture.Load(page, view);
                ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
                list.SelectedIndex = 42;
                list.ScrollIntoView(42);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("43", page.CurrentReaderPostId);

                typeof(ArchivePage).GetMethod("OnOpenThreadFind", InstanceNonPublic)!.Invoke(page, [null, new RoutedEventArgs()]);
                page.FindControl<MeowChan.Desktop.Controls.SearchBox>("ReaderFindQuery")!.Text = "Post 43";
                FieldInfo findResult = typeof(ArchivePage).GetField("_threadFindResult", InstanceNonPublic)!;
                BooruComponentDispatcher.WaitUntil(() => findResult.GetValue(page) != null, "the archived thread text search");
                page.OpenReaderThreadInfo(page.FindControl<Button>("ReaderThreadDayOpen")!, ArchivePage.ThreadInfoPage.Days);
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.IsReaderThreadInfoOpen);
                var anchor = Assert.IsType<(string PostId, double Top)>(page.CurrentReaderAnchor);

                page.ReleaseHiddenState();

                Assert.Null(page.CurrentThread);
                Assert.Null(page.Projection);
                Assert.Null(list.ItemsSource);
                Assert.Null(findResult.GetValue(page));
                Assert.False(page.IsReaderThreadInfoOpen);

                page.ResumeAfterHidden();
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    window.UpdateLayout();
                    return page.CurrentThread?.Summary.Id == thread && page.CurrentReaderPostId == "43"
                        && page.CurrentReaderAnchor?.PostId == anchor.PostId;
                }, "the archived thread to reload at the retained post");
                Assert.NotSame(view, page.CurrentThread);
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Fact]
    public void TaggingPageReleaseHiddenStateReleasesPanelPictureLease() => TaggingPageSelectionTests.WithPage((page, window, _) =>
    {
        using Bitmap bitmap = CreateTestBitmap();
        page.ApplyPanelLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);

        int releases = 0;
        panel.ShowPicture(bitmap, _ => releases++, playable: false, 400, 400, mediumKey: "tagging-hidden-1");
        Assert.Same(bitmap, panel.Shown);
        Assert.True(panel.Load.HasPicture);

        page.ReleaseHiddenState();

        Assert.Equal(1, releases);
        Assert.Null(panel.Shown);
        Assert.False(panel.Load.HasPicture);

        page.ResumeVisiblePanel();
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.IsPanelShown);
    });

    private static Bitmap CreateTestBitmap()
    {
        using SKBitmap source = new(8, 8);
        using SKImage image = SKImage.FromBitmap(source);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using MemoryStream stream = new(data.ToArray(), writable: false);
        return new Bitmap(stream);
    }
}
