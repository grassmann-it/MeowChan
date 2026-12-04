using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

/// <summary>Carbon: the media page's sound check awaits its opener instead of blocking a thread per video.</summary>
public sealed class MediaLibraryAudioScanAsyncTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly byte[] WithSound = File.ReadAllBytes(Fixture("release102", "playback-h264-audio.mp4"));
    private static readonly byte[] Silent = File.ReadAllBytes(Fixture("release102", "playback-h264-silent.mp4"));

    [Fact]
    public async Task TheAsynchronousScanAwaitsEachOpenerAndFallsBackToTheNextOccurrence()
    {
        MediaLibraryEntry first = Entry("1", 'a'), second = Entry("2", 'a'), silent = Entry("3", 'b');
        List<string> opened = new();
        MediaAudioMap result = await MediaLibraryAudioScanner.ScanAsync(Snapshot(first, second, silent), MediaAudioMap.Empty,
            async (entry, token) =>
            {
                await Task.Yield(); // a real opener completes later, on another thread
                token.ThrowIfCancellationRequested();
                lock (opened) opened.Add(entry.Thread.Thread!);
                return entry.Thread.Thread == "1" ? null : new MemoryStream(entry.Sha256 == Hash('a') ? WithSound : Silent);
            });

        Assert.Equal(new[] { "1", "2", "3" }, opened); // thread 1 has no file, so the same bytes are probed through thread 2
        Assert.Equal(MediaAudio.HasSound, result.Get(Key('a')));
        Assert.Equal(MediaAudio.Silent, result.Get(Key('b')));
    }

    [Fact]
    public async Task ACancelledAsynchronousScanStopsBeforeTheNextVideo()
    {
        using CancellationTokenSource cancel = new();
        int opened = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaLibraryAudioScanner.ScanAsync(
            Snapshot(Entry("1", 'a'), Entry("2", 'b')), MediaAudioMap.Empty, async (_, _) =>
            {
                await Task.Yield();
                Interlocked.Increment(ref opened);
                await cancel.CancelAsync();
                return new MemoryStream(Silent);
            }, cancellationToken: cancel.Token));
        Assert.Equal(1, opened);
    }

    private static string Fixture(params string[] parts)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "tests", "Fixtures"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine([root!.FullName, "tests", "Fixtures", .. parts]);
    }

    private static string Hash(char c) => new(c, 64);
    private static string Key(char c) => MediaAudioMap.KeyOf(Hash(c), 1);

    private static MediaLibraryEntry Entry(string thread, char hash) =>
        new(new ResourceId("s", "b", thread), "T" + thread, 1, Day, Day, "1", 1, null, 0, "att-v1:" + Hash(hash),
            "/dir/" + thread, "asset-" + thread, Hash(hash), 1, "m" + thread, "original", "clip.mp4", SavedMediaKind.Video,
            MediaLibraryPresence.Present, false, false);

    private static MediaLibrarySnapshot Snapshot(params MediaLibraryEntry[] entries) =>
        new(entries, Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), true);
}
