using MeowChan.Desktop;
using MeowChan.Gallery;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-V6 · P-059: orientation answers kept per byte identity and read within the parallelism budget.</summary>
public sealed class LibraryProbeLifecycleTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);

    private static MediaLibraryEntry Image(string thread, string sha, long length = 100, string directory = "/dir") =>
        new(new ResourceId("s", "b", thread), "T", 1, Day, Day, "1", 1, null, 0, null, directory + "/" + thread, "asset-" + thread, sha, length,
            "m" + thread, "original", thread + ".jpg", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, 40, 30, "landscape")]
    [InlineData(SKEncodedOrigin.BottomRight, 40, 30, "landscape")] // a half turn keeps the shape
    [InlineData(SKEncodedOrigin.LeftTop, 40, 30, "portrait")]
    [InlineData(SKEncodedOrigin.RightTop, 40, 30, "portrait")]     // 90 degrees
    [InlineData(SKEncodedOrigin.LeftBottom, 40, 30, "portrait")]   // 270 degrees
    [InlineData(SKEncodedOrigin.RightTop, 30, 40, "landscape")]
    [InlineData(SKEncodedOrigin.RightBottom, 30, 30, "square")]
    [InlineData(SKEncodedOrigin.TopLeft, 0, 30, "unknown")]
    public void TheShapeIsTakenFromTheShownAxes(SKEncodedOrigin origin, int width, int height, string expected) =>
        Assert.Equal(expected, ImageOrientation.Classify(ImageOrientation.DisplaySize(width, height, origin)));

    [Fact]
    public void AnAnswerIsKeptPerBytesAcrossOccurrencesAndAnExchangedFileIsProbedAgain()
    {
        ImageOrientationMemo memo = new();
        string sha = new('a', 64);
        MediaLibraryEntry first = Image("1", sha), copy = Image("2", sha.ToUpperInvariant(), directory: "/elsewhere"),
            exchanged = Image("1", new string('b', 64)), longer = Image("3", sha, 101);
        int probes = 0;

        Assert.Equal("portrait", memo.Get(ImageOrientationMemo.KeyOf(first)!.Value, () => { probes++; return "portrait"; }));
        // The same bytes elsewhere (any hash case) read no header; another digest or length is other bytes.
        Assert.Equal("portrait", memo.Get(ImageOrientationMemo.KeyOf(copy)!.Value, () => { probes++; return "landscape"; }));
        Assert.Equal(1, probes);
        Assert.Equal("landscape", memo.Get(ImageOrientationMemo.KeyOf(exchanged)!.Value, () => { probes++; return "landscape"; }));
        Assert.Null(memo.Get(ImageOrientationMemo.KeyOf(longer)!.Value, () => { probes++; return null; })); // an animation is an answer too
        Assert.Equal(3, probes);
        Assert.Null(memo.Get(ImageOrientationMemo.KeyOf(longer)!.Value, () => { probes++; return "square"; }));
        Assert.Equal(3, probes);
        // An unreadable header is not remembered: once the file is readable again it is probed again.
        MediaLibraryEntry later = Image("4", new string('c', 64));
        Assert.Equal("unknown", memo.Get(ImageOrientationMemo.KeyOf(later)!.Value, () => { probes++; return "unknown"; }));
        Assert.Equal("square", memo.Get(ImageOrientationMemo.KeyOf(later)!.Value, () => { probes++; return "square"; }));
        Assert.Equal(5, probes);
        Assert.Equal(4, memo.Count);
        // Without a saved file there are no bytes to key by.
        Assert.Null(ImageOrientationMemo.KeyOf(first with { Sha256 = null }));
        Assert.Null(ImageOrientationMemo.KeyOf(first with { Presence = MediaLibraryPresence.Missing }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void PrefetchReadsEachMissingHeaderOnceWithinTheBudget(int budget)
    {
        ImageOrientationMemo memo = new();
        MediaLibraryEntry[] entries = Enumerable.Range(1, 24).Select(i => Image(i.ToString(), (i % 12).ToString("x64"))).ToArray();
        int running = 0, peak = 0, probes = 0;
        string? Probe(MediaLibraryEntry entry)
        {
            int now = Interlocked.Increment(ref running);
            int seen;
            while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            Interlocked.Increment(ref probes);
            Thread.Sleep(5);
            Interlocked.Decrement(ref running);
            return "landscape";
        }

        memo.Prefetch(entries, budget, Probe, CancellationToken.None);

        Assert.Equal(12, probes); // 24 occurrences, 12 distinct byte identities
        Assert.InRange(peak, 1, budget);
        // A second filter pass over the same images reads no header.
        memo.Prefetch(entries, budget, Probe, CancellationToken.None);
        Assert.Equal(12, probes);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => memo.Prefetch(
            Enumerable.Range(100, 4).Select(i => Image(i.ToString(), i.ToString("x64"))), budget, Probe, cancelled.Token));
    }

    [Theory]
    [InlineData(1, "landscape")]
    [InlineData(3, "landscape")]
    [InlineData(6, "portrait")]
    [InlineData(8, "portrait")]
    public void TheHeaderOfARotatedJpegAnswersOnceForAllItsOccurrences(int exif, string expected)
    {
        ImageOrientationMemo memo = new();
        byte[] jpeg = ExifOrientationTests.Jpeg(exif);
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(jpeg)).ToLowerInvariant();
        MediaLibraryEntry[] occurrences = [Image("1", sha, jpeg.Length), Image("2", sha, jpeg.Length), Image("3", sha, jpeg.Length)];
        int reads = 0;
        foreach (MediaLibraryEntry entry in occurrences)
            Assert.Equal(expected, memo.Get(ImageOrientationMemo.KeyOf(entry)!.Value, () =>
            {
                reads++;
                using MemoryStream stream = new(jpeg);
                return MediaPage.ReadImageOrientation(stream, CancellationToken.None);
            }));
        Assert.Equal(1, reads);
    }
}
