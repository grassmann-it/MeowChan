using System.Collections.Concurrent;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopTests;

// P-059: image orientation outlives one presentation. Header shapes are remembered against the file identity, length and digest,
// so a second filter pass over the same files reads no header; an exchanged file is read again; a cancelled probe leaves nothing
// behind; missing headers are read within the configured parallelism. Fixtures: ExifOrientationTests' 64x32 JPEG with an EXIF tag.
public sealed class LibraryProbeLifecycleTests
{
    private const string Digest = "0000000000000000000000000000000000000000000000000000000000000000";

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

    [Theory]
    [InlineData(1, false, "landscape")]
    [InlineData(3, false, "landscape")]
    [InlineData(5, true, "portrait")]
    [InlineData(6, true, "portrait")]
    [InlineData(7, true, "portrait")]
    [InlineData(8, true, "portrait")]
    public async Task ExifRotationSwapsTheDisplayedAxesOnlyForQuarterTurns(int exif, bool swapped, string expected)
    {
        FakeFiles files = new();
        files.Put("a.jpg", ExifOrientationTests.Jpeg(exif));
        ImageShapeMemo memo = files.Memo();

        ImageHeaderShape shape = await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None);

        Assert.Equal((SKEncodedOrigin)exif, shape.Origin);
        Assert.Equal((64, 32), (shape.StoredWidth, shape.StoredHeight));
        Assert.Equal(swapped ? (32, 64) : (64, 32), (shape.DisplaySize.Width, shape.DisplaySize.Height));
        Assert.Equal(expected, shape.Orientation);
        // The remembered shape keeps the rotation: a second look reports the same displayed axes without reading.
        ImageHeaderShape again = await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None);
        Assert.Equal(shape, again);
        Assert.Equal(1, memo.HeaderReads);
    }

    [Fact]
    public void ExistingOrientationReaderKeepsItsValues()
    {
        using MemoryStream rotated = new(ExifOrientationTests.Jpeg(6));
        Assert.Equal("portrait", MediaPage.ReadImageOrientation(rotated, CancellationToken.None));
        using MemoryStream unreadable = new([0, 1, 2]);
        Assert.Equal("unknown", MediaPage.ReadImageOrientation(unreadable, CancellationToken.None));
        Assert.Null(ImageHeaderShape.Animation.Orientation);
    }

    [Fact]
    public void SecondFilterPassOverIdenticalImagesReadsNoKnownHeader()
    {
        FakeFiles files = new();
        List<MediaLibraryEntry> entries = new();
        for (int index = 0; index < 12; index++)
        {
            string name = "image" + index + ".jpg";
            files.Put(name, ExifOrientationTests.Jpeg(index % 2 == 0 ? 1 : 6));
            entries.Add(Entry(name, files.Length(name)));
        }
        ImageShapeMemo memo = files.Memo();

        MediaOrientationFilter first = new("portrait", memo, files.Resolver, parallelism: 2);
        first.Prefetch(entries, CancellationToken.None);
        Assert.Equal(6, entries.Count(entry => first.Matches(entry, CancellationToken.None)));
        Assert.Equal(12, memo.HeaderReads);
        Assert.Equal(12, files.Opens);

        // A new presentation (sorting, refiltering, the other orientation) over the same unchanged files.
        MediaOrientationFilter second = new("landscape", memo, files.Resolver, parallelism: 2);
        second.Prefetch(entries, CancellationToken.None);
        Assert.Equal(6, entries.Count(entry => second.Matches(entry, CancellationToken.None)));
        Assert.Equal(12, memo.HeaderReads);
        Assert.Equal(12, files.Opens);
    }

    [Fact]
    public void RowsAndTallyNamingTheSameAssetAreSettledOnce()
    {
        FakeFiles files = new();
        files.Put("same.jpg", ExifOrientationTests.Jpeg(8));
        MediaLibraryEntry row = Entry("same.jpg", files.Length("same.jpg"));
        MediaLibraryEntry tallied = row with { PostId = "other-occurrence" };
        ImageShapeMemo memo = files.Memo();
        MediaOrientationFilter filter = new("portrait", memo, files.Resolver, parallelism: 4);

        filter.Prefetch([row, tallied], CancellationToken.None);

        Assert.True(filter.Matches(row, CancellationToken.None));
        Assert.True(filter.Matches(tallied, CancellationToken.None));
        Assert.Equal(1, files.Opens);
    }

    [Fact]
    public async Task ExchangedFileIsReadAgainAndReplacesTheRememberedShape()
    {
        FakeFiles files = new();
        files.Put("a.jpg", ExifOrientationTests.Jpeg(1));
        ImageShapeMemo memo = files.Memo();
        Assert.Equal("landscape", (await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None)).Orientation);

        // Same path, same length (only the EXIF byte differs), same recorded digest: only the file identity tells the exchange.
        files.Put("a.jpg", ExifOrientationTests.Jpeg(6));
        Assert.Equal("portrait", (await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None)).Orientation);
        Assert.Equal(2, memo.HeaderReads);
        Assert.Equal("portrait", (await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None)).Orientation);
        Assert.Equal(2, memo.HeaderReads);
        Assert.Equal(1, memo.Count);

        // A new manifest digest or length for the same file is read again too.
        await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest.Replace('0', 'a'), files.Opener("a.jpg"), CancellationToken.None);
        Assert.Equal(3, memo.HeaderReads);
    }

    [Fact]
    public async Task FileWithoutReadableIdentityIsNeverRemembered()
    {
        FakeFiles files = new();
        files.Put("a.jpg", ExifOrientationTests.Jpeg(6));
        ImageShapeMemo memo = new(identity: _ => null);
        await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None);
        await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None);
        Assert.Equal(2, memo.HeaderReads);
        Assert.Equal(0, memo.Count);
    }

    [Fact]
    public async Task FileChangedWhileItsHeaderIsReadIsNotRemembered()
    {
        FakeFiles files = new();
        files.Put("a.jpg", ExifOrientationTests.Jpeg(1));
        ImageShapeMemo memo = files.Memo();
        Func<CancellationToken, Task<Stream>> openThenExchange = async token =>
        {
            Stream old = await files.Opener("a.jpg")(token);
            files.Put("a.jpg", ExifOrientationTests.Jpeg(6));
            return old;
        };
        await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, openThenExchange, CancellationToken.None);
        Assert.Equal(0, memo.Count);
        Assert.Equal("portrait", (await memo.GetOrReadAsync("a.jpg", files.Length("a.jpg"), Digest, files.Opener("a.jpg"), CancellationToken.None)).Orientation);
    }

    [Fact]
    public async Task ExchangedFileOnDiskIsReadAgain()
    {
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-orientation-probe-");
        try
        {
            string path = Path.Combine(directory, "photo.jpg");
            await File.WriteAllBytesAsync(path, ExifOrientationTests.Jpeg(1));
            long length = new FileInfo(path).Length;
            ImageShapeMemo memo = new();
            Func<CancellationToken, Task<Stream>> open = _ => Task.FromResult<Stream>(File.OpenRead(path));
            bool identity = RegularProfileFile.TryGetIdentity(path) is not null;

            Assert.Equal("landscape", (await memo.GetOrReadAsync(path, length, Digest, open, CancellationToken.None)).Orientation);
            Assert.Equal("landscape", (await memo.GetOrReadAsync(path, length, Digest, open, CancellationToken.None)).Orientation);
            Assert.Equal(identity ? 1 : 2, memo.HeaderReads);

            // Replaced by a new file of the same length: another inode / file id, so the remembered shape no longer applies.
            string replacement = Path.Combine(directory, "replacement.jpg");
            await File.WriteAllBytesAsync(replacement, ExifOrientationTests.Jpeg(8));
            File.Move(replacement, path, overwrite: true);
            int before = memo.HeaderReads;
            Assert.Equal("portrait", (await memo.GetOrReadAsync(path, length, Digest, open, CancellationToken.None)).Orientation);
            Assert.Equal(before + 1, memo.HeaderReads);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task CancelledProbeLeavesNoWrongEntry()
    {
        FakeFiles files = new();
        byte[] bytes = ExifOrientationTests.Jpeg(6);
        files.Put("a.jpg", bytes);
        ImageShapeMemo memo = files.Memo();
        using CancellationTokenSource cancel = new();
        // The read is cancelled after the first bytes and sees a cut-off header that alone would look "unreadable".
        Func<CancellationToken, Task<Stream>> cutOff = _ => Task.FromResult<Stream>(new CancellingStream(bytes, cut: 20, cancel));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => memo.GetOrReadAsync("a.jpg", bytes.Length, Digest, cutOff, cancel.Token));

        Assert.Equal(0, memo.Count);
        ImageHeaderShape shape = await memo.GetOrReadAsync("a.jpg", bytes.Length, Digest, files.Opener("a.jpg"), CancellationToken.None);
        Assert.Equal("portrait", shape.Orientation);
        Assert.Equal(2, memo.HeaderReads);
    }

    [Fact]
    public void CancelledPrefetchIsNotRememberedAndTheNextPresentationReadsAgain()
    {
        FakeFiles files = new();
        files.Put("a.jpg", ExifOrientationTests.Jpeg(6));
        MediaLibraryEntry entry = Entry("a.jpg", files.Length("a.jpg"));
        ImageShapeMemo memo = files.Memo();
        using CancellationTokenSource cancel = new();
        files.OnOpen = () => cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new MediaOrientationFilter("portrait", memo, files.Resolver, 2).Prefetch([entry], cancel.Token));
        Assert.Equal(0, memo.Count);

        files.OnOpen = null;
        MediaOrientationFilter next = new("portrait", memo, files.Resolver, 2);
        next.Prefetch([entry], CancellationToken.None);
        Assert.True(next.Matches(entry, CancellationToken.None));
        Assert.Equal(1, memo.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void HeaderReadsStayWithinTheConfiguredParallelism(int parallelism)
    {
        FakeFiles files = new() { OpenDelay = TimeSpan.FromMilliseconds(15) };
        List<MediaLibraryEntry> entries = new();
        for (int index = 0; index < 24; index++)
        {
            string name = "p" + index + ".jpg";
            files.Put(name, ExifOrientationTests.Jpeg(1));
            entries.Add(Entry(name, files.Length(name)));
        }
        ImageShapeMemo memo = files.Memo();
        MediaOrientationFilter filter = new("landscape", memo, files.Resolver, parallelism);

        filter.Prefetch(entries, CancellationToken.None);

        Assert.Equal(parallelism, filter.Parallelism);
        Assert.InRange(files.MaximumConcurrent, 1, parallelism);
        Assert.Equal(24, memo.HeaderReads);
        Assert.All(entries, entry => Assert.True(filter.Matches(entry, CancellationToken.None)));
    }

    [Fact]
    public void ParallelismIsClampedToTheFolderHashingSettingRange()
    {
        ImageShapeMemo memo = new();
        Assert.Equal(FolderSources.FolderSourceHasher.MinimumParallelism,
            new MediaOrientationFilter("square", memo, (_, _, _) => Task.FromResult<MediaOrientationSource?>(null), 0).Parallelism);
        Assert.Equal(FolderSources.FolderSourceHasher.ParallelismCeiling,
            new MediaOrientationFilter("square", memo, (_, _, _) => Task.FromResult<MediaOrientationSource?>(null), 1000).Parallelism);
    }

    [Fact]
    public void EntriesWithoutSavedBytesKeepTheirEarlierAnswers()
    {
        FakeFiles files = new();
        ImageShapeMemo memo = files.Memo();
        MediaLibraryEntry unhashed = Entry("folder.jpg", 10) with { Sha256 = null };
        MediaLibraryEntry missing = Entry("gone.jpg", 10) with { Presence = MediaLibraryPresence.Missing };
        MediaLibraryEntry gif = Entry("anim.gif", 10);
        MediaOrientationFilter unknown = new("unknown", memo, files.Resolver, 2);
        unknown.Prefetch([unhashed, missing, gif], CancellationToken.None);
        Assert.True(unknown.Matches(unhashed, CancellationToken.None));
        Assert.False(unknown.Matches(missing, CancellationToken.None));
        Assert.False(unknown.Matches(gif, CancellationToken.None));
        Assert.Equal(0, files.Opens);
        Assert.Equal(0, memo.HeaderReads);
    }

    private static MediaLibraryEntry Entry(string name, long length) =>
        new(new ResourceId("t", "g", "1"), "T", 1, DateTimeOffset.UnixEpoch, null, name, 0, null, 0, null,
            "dir", name, Digest, length, name, "original", name, SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

    /// <summary>In-memory files with an identity that changes whenever a file is written, like an inode and change time do.</summary>
    private sealed class FakeFiles
    {
        private readonly ConcurrentDictionary<string, (byte[] Bytes, long Generation)> _files = new(StringComparer.Ordinal);
        private long _generation;
        private int _opens, _concurrent, _maximumConcurrent;

        internal TimeSpan OpenDelay { get; init; }
        internal Action? OnOpen { get; set; }
        internal int Opens => Volatile.Read(ref _opens);
        internal int MaximumConcurrent => Volatile.Read(ref _maximumConcurrent);

        internal void Put(string path, byte[] bytes) => _files[path] = (bytes, Interlocked.Increment(ref _generation));
        internal long Length(string path) => _files[path].Bytes.Length;

        internal ImageShapeMemo Memo() => new(identity: path => _files.TryGetValue(path, out var file)
            ? new RegularProfileFileIdentity(1, file.Generation, file.Bytes.Length, file.Generation, 0, file.Generation, 0) : null);

        internal Task<MediaOrientationSource?> Resolver(MediaLibraryEntry entry, string directory, CancellationToken token) =>
            Task.FromResult<MediaOrientationSource?>(new MediaOrientationSource(entry.AssetId!, entry.Length!.Value, entry.Sha256!, Opener(entry.AssetId!)));

        internal Func<CancellationToken, Task<Stream>> Opener(string path) => async token =>
        {
            Interlocked.Increment(ref _opens);
            int now = Interlocked.Increment(ref _concurrent);
            int seen;
            while (now > (seen = Volatile.Read(ref _maximumConcurrent)) && Interlocked.CompareExchange(ref _maximumConcurrent, now, seen) != seen) { }
            try
            {
                OnOpen?.Invoke();
                if (OpenDelay > TimeSpan.Zero) await Task.Delay(OpenDelay, CancellationToken.None);
                token.ThrowIfCancellationRequested();
            }
            catch { Interlocked.Decrement(ref _concurrent); throw; }
            return new ReleasingStream(_files[path].Bytes, () => Interlocked.Decrement(ref _concurrent));
        };
    }

    /// <summary>The header read counts as running until its stream is disposed.</summary>
    private sealed class ReleasingStream(byte[] bytes, Action released) : MemoryStream(bytes, writable: false)
    {
        private int _released;
        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) released();
            base.Dispose(disposing);
        }
    }

    /// <summary>Reports the full length, cancels on the first read and then ends after <c>cut</c> bytes.</summary>
    private sealed class CancellingStream(byte[] bytes, int cut, CancellationTokenSource cancel) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            cancel.Cancel();
            long left = cut - Position;
            return left <= 0 ? 0 : base.Read(buffer, offset, (int)Math.Min(count, left));
        }

        public override int Read(Span<byte> buffer)
        {
            cancel.Cancel();
            long left = cut - Position;
            return left <= 0 ? 0 : base.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
        }
    }
}
