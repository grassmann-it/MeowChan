using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaArchiveProjectionTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");
    private const string Url = "https://boards.4chan.org/g/thread/100";

    [Fact]
    public void CopyLinkAndPostMenuReadTheCurrentUrlWithoutLoadingPosts() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await CaptureAsync(catalog, temp.Path);
        Task<ArchiveReader> Reader(CancellationToken token) => ArchiveReader.OpenAsync(temp.Path, token);
        await using ArchiveReader reader = await Reader(default);
        ArchivedThreadView full;
        using (var baseline = PerformanceDiagnostics.BeginRun("media-archive-link-full", "", "", countEveryEvent: true))
        {
            full = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(Thread));
            Assert.Equal(300, Assert.Single(baseline.Snapshot().Events, item => item.Phase == "archive.posts.read").Value);
        }
        MediaLibraryEntry entry = Assert.Single(MediaLibraryIndexBuilder.EntriesOf(full, []), item => item.PostId == "100");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(Reader);
        Window window = new() { Content = page };
        try
        {
            window.Show();
            using (var trace = PerformanceDiagnostics.BeginRun("media-archive-link-summary", "", "", countEveryEvent: true))
            {
                await page.UseThreadSourceAsync(page, entry, () => true, copy: true);
                Assert.Equal(Url + "#p100", await window.Clipboard!.TryGetTextAsync());
                Assert.Equal(Url + "#p100", (await page.ReadCurrentArchivePostSourceAsync(entry, default))?.AbsoluteUri);
                Assert.Null(await page.ReadCurrentArchivePostSourceAsync(entry with { PostId = null }, default));
                Assert.Null(await page.ReadCurrentArchivePostSourceAsync(entry with { ThreadRevision = entry.ThreadRevision - 1 }, default));
                await page.UseThreadSourceAsync(page, entry with { PostId = null }, () => true, copy: true);
                Assert.Equal(Url, await window.Clipboard.TryGetTextAsync());
                Assert.DoesNotContain(trace.Snapshot().Events, item => item.Phase == "archive.posts.read");
            }
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => page.ReadCurrentArchivePostSourceAsync(entry, cancelled.Token));
            await catalog.DeleteThreadsAsync([Thread]);
            Assert.Null(await page.ReadCurrentArchivePostSourceAsync(entry, default));
            await page.UseThreadSourceAsync(page, entry, () => true, copy: true);
            Assert.Equal(Url, await window.Clipboard!.TryGetTextAsync());
        }
        finally { page.EndLifetime(); window.Close(); }
    });

    [Fact]
    public void FilteredThreadPositionReadKeepsDeletedSlotsAndOrderingWithoutPostText() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await CaptureAsync(catalog, temp.Path);
        Task<ArchiveReader> Reader(CancellationToken token) => ArchiveReader.OpenAsync(temp.Path, token);
        await using ArchiveReader reader = await Reader(default);
        ArchivedThreadView full;
        using (var baseline = PerformanceDiagnostics.BeginRun("media-position-full", "", "", countEveryEvent: true))
        {
            full = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(Thread));
            Assert.Equal(300, Assert.Single(baseline.Snapshot().Events, item => item.Phase == "archive.posts.read-text").Value);
        }

        MediaPage page = new(Reader);
        try
        {
            using var trace = PerformanceDiagnostics.BeginRun("media-position-projection", "", "", countEveryEvent: true);
            page.ShowOnlyThread(Thread, "Media");
            await page.ThreadPositionsForGalleryAsync([], [], [], [], BooruComponentDispatcher.Cancellation);
            ThreadMediaPositions actual = Assert.IsType<ThreadMediaPositions>(typeof(MediaPage)
                .GetField("_threadMedia", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            Assert.Equal(full.MediaPositions.Count, actual.Count);
            Assert.Null(actual.NumberOf("999", 0));
            Assert.Null(actual.NumberOf("101", 1)); // A deleted attachment is excluded; a remaining attachment of that post keeps its number.
            Assert.NotNull(actual.NumberOf("101", 0));
            for (int id = 100; id < 400; id++)
                for (int slot = 0; slot < 2; slot++)
                    Assert.Equal(full.MediaPositions.NumberOf(id.ToString(), slot), actual.NumberOf(id.ToString(), slot));
            Assert.Equal(300, Assert.Single(trace.Snapshot().Events, item => item.Phase == "archive.posts.read").Value);
            Assert.DoesNotContain(trace.Snapshot().Events, item => item.Phase == "archive.posts.read-text");
        }
        finally { page.EndLifetime(); }
    });

    private static Task CaptureAsync(ArchiveCatalog catalog, string root)
    {
        CapturedPost[] posts = Enumerable.Range(100, 300).Reverse().Select(id => new CapturedPost(id.ToString(), 400 - id,
            PostFieldPresence.All, Subject: "Subject " + id, Author: "Author", Html: "<p>Reply " + id + "</p>", IsDeleted: id == 101,
            Attachments: id == 101 ? [new(1, "deleted", IsDeleted: true), new(0, "kept")] : [new(0, "media" + id)])).ToArray();
        return catalog.CaptureAsync(new(Thread, Url, "Media", ThreadSourceState.Archived, DateTimeOffset.UtcNow,
            Directory.CreateDirectory(Path.Combine(root, "media")).FullName, posts) { DecimalPostOrder = true });
    }
}
