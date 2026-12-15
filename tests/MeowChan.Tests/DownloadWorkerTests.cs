using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading.Channels;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class DownloadWorkerTests
{
    private static readonly byte[] Payload = [1, 2, 3, 5, 8, 13, 21, 34];
    private const string WebMFixture = "gallery-playback-vp8.webm";
    private const string Mp4Fixture = "reader-portrait-poster.mp4";
    private static readonly string?[] ChanMediaContentTypes = [null, "application/octet-stream", "text/html", "application/xhtml+xml", "text/plain"];

    [Fact]
    public async Task FailedBodyIsObservableAndTheNextAttemptDownloadsTheWholeFile()
    {
        using TempDirectory directory = new TempDirectory();
        int requests = 0;
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
        {
            int attempt = Interlocked.Increment(ref requests);
            HttpContent content = attempt == 1
                ? new StreamContent(new PartialFailureStream(Payload))
                : new ByteArrayContent(Payload);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        DownloadItem item = CreateItem(board, directory);
        long bytes = 0;
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            BytesReceived = count => Interlocked.Add(ref bytes, count)
        };

        await Assert.ThrowsAsync<IOException>(() => worker.ExecuteAsync(CancellationToken.None));
        Assert.Equal(3, bytes);

        Assert.False(File.Exists(item.DestinationPath));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));

        await worker.ExecuteAsync(CancellationToken.None);

        Assert.Equal(2, requests);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(3 + Payload.Length, bytes);
        await worker.ExecuteAsync(CancellationToken.None);
        Assert.Equal(3 + Payload.Length, bytes);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task CancellationDuringBodyDoesNotPublishOrRemoveTheThread()
    {
        using TempDirectory directory = new TempDirectory();
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new PartialFailureStream(Payload, cancellation.Cancel))
            }));
        DownloadItem item = CreateItem(board, directory);
        int removals = 0;
        using IDisposable removalRegistration = item.Thread.RegisterRemovalSink(_ => Interlocked.Increment(ref removals));
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ExecuteAsync(cancellation.Token));

        Assert.Equal(0, Volatile.Read(ref removals));
        Assert.False(File.Exists(item.DestinationPath));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Fact]
    public async Task ReceivedBodyProgressIsVisibleBeforePublicationAndSurvivesCancellation()
    {
        using TempDirectory directory = new();
        using CancellationTokenSource cancellation = new();
        using GatedBodyStream body = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        long bytes = 0;
        DownloadWorker worker = new(item, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            BytesReceived = count => Interlocked.Add(ref bytes, count)
        };
        Task execution = worker.ExecuteAsync(cancellation.Token);
        try
        {
            await TestWait.UntilAsync(() => body.Reads == 1);
            body.Supply(Payload[..3]);
            await TestWait.UntilAsync(() => body.Reads == 2);
            Assert.Equal(3, Interlocked.Read(ref bytes));
            Assert.False(execution.IsCompleted);
            Assert.False(File.Exists(item.DestinationPath));
            Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        }
        finally
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TestWait.Timeout));
        }
        Assert.Equal(3, Interlocked.Read(ref bytes));
        Assert.False(File.Exists(item.DestinationPath));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Fact]
    public async Task Media404IsAnObservableMediaFailureAndDoesNotRemoveTheThread()
    {
        using TempDirectory directory = new TempDirectory();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        DownloadItem item = CreateItem(board, directory);
        int removals = 0;
        using IDisposable removalRegistration = item.Thread.RegisterRemovalSink(_ => Interlocked.Increment(ref removals));
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore());

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => worker.ExecuteAsync(CancellationToken.None));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(0, Volatile.Read(ref removals));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task ManifestBackedRestartReusesMediaWithoutAnHttpRequest()
    {
        using TempDirectory directory = new TempDirectory();
        int requests = 0;
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        });
        DownloadItem first = CreateItem(board, directory, provideHash: false);
        await new DownloadWorker(first, new BandwidthLimiter(1L << 30), new MediaStore())
            .ExecuteAsync(CancellationToken.None);
        DownloadItem restarted = CreateItem(board, directory, provideHash: false);
        Assert.False(restarted.Thread.IsMediaDownloaded(restarted.MediaIdentifier));

        await new DownloadWorker(restarted, new BandwidthLimiter(1L << 30), new MediaStore())
            .ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, requests);
        Assert.True(restarted.Thread.IsMediaDownloaded(restarted.MediaIdentifier));
        Assert.Equal(Payload, await File.ReadAllBytesAsync(restarted.DestinationPath));
    }

    [Fact]
    public async Task InvalidatingOneDestinationPreservesAnotherVerifiedCopyOfTheSameMedium()
    {
        using TempDirectory directory = new TempDirectory();
        HttpStatusCode responseStatus = HttpStatusCode.OK;
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(responseStatus) { Content = new ByteArrayContent(Payload) }));
        DownloadItem first = CreateItem(board, directory);
        DownloadItem second = new DownloadItem(first.DownloadUri,
            Path.Combine(directory.Path, "second", "456.bin"), board, first.Thread, first.MediaIdentifier,
            first.ExpectedSize, first.ExpectedMd5, first.OriginalFileName);
        MediaStore store = new MediaStore();
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30, store);
        try
        {
            Assert.True(queue.TryEnqueue(first));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.True(queue.TryEnqueue(second));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.True(first.Thread.IsMediaDownloaded(first.MediaIdentifier));
            responseStatus = HttpStatusCode.ServiceUnavailable;
            File.Delete(first.DestinationPath);

            Assert.True(queue.TryEnqueue(first));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            Assert.True(first.Thread.IsMediaDownloaded(first.MediaIdentifier));
            Assert.Equal(Payload, await File.ReadAllBytesAsync(second.DestinationPath));
            Assert.NotEmpty(first.Thread.MediaFailures);

            // Revalidating the healthy target must not erase the other target's failure.
            Assert.True(queue.TryEnqueue(second));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.True(first.Thread.IsMediaDownloaded(first.MediaIdentifier));
            Assert.NotEmpty(first.Thread.MediaFailures);

            File.Delete(second.DestinationPath);
            Assert.True(queue.TryEnqueue(second));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.False(first.Thread.IsMediaDownloaded(first.MediaIdentifier));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task ASizeMismatchDoesNotMarkTheMediumCompleted()
    {
        using TempDirectory directory = new TempDirectory();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) }));
        DownloadItem item = CreateItem(board, directory, Payload.Length + 1);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore());

        await Assert.ThrowsAsync<InvalidDataException>(() => worker.ExecuteAsync(CancellationToken.None));

        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task FailedManifestCommitDoesNotMarkTheMediumCompletedEvenWhenFileWasPublished()
    {
        using TempDirectory directory = new TempDirectory();
        int requests = 0;
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        });
        DownloadItem item = CreateItem(board, directory);
        MediaStore failingStore = new MediaStore((source, destination, overwrite) =>
        {
            if (Path.GetFileName(destination) == ".meowchan-manifest.json")
                throw new IOException("Synthetic manifest publication failure.");
            File.Move(source, destination, overwrite);
        });
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), failingStore);

        await Assert.ThrowsAsync<IOException>(() => worker.ExecuteAsync(CancellationToken.None));

        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));

        await new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore())
            .ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, requests);
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContradictoryOrTruncatedHttpContentLengthCannotProduceSuccess(bool hasProviderSize)
    {
        using TempDirectory directory = new TempDirectory();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
        {
            ByteArrayContent content = new ByteArrayContent(Payload);
            content.Headers.ContentLength = Payload.Length + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem item = new DownloadItem(new Uri("https://stub.test/media/456.bin"),
            Path.Combine(directory.Path, "456.bin"), board, thread, "456",
            expectedSize: hasProviderSize ? Payload.Length : null);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore());

        await Assert.ThrowsAsync<InvalidDataException>(() => worker.ExecuteAsync(CancellationToken.None));

        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task UnexpectedPartialResponseCannotBecomeACompletedMedium()
    {
        using TempDirectory directory = new TempDirectory();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(Payload[..3])
            }));
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem item = new DownloadItem(new Uri("https://stub.test/media/456.bin"),
            Path.Combine(directory.Path, "456.bin"), board, thread, "456");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new DownloadWorker(item, new BandwidthLimiter(1L << 30)).ExecuteAsync(CancellationToken.None));

        Assert.False(thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.ResetContent)]
    public async Task SuccessfulStatusWithoutAMediaRepresentationDoesNotPublish(HttpStatusCode status)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(status)));
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem item = new(new Uri("https://stub.test/media/456.jpg"),
            Path.Combine(directory.Path, "456.jpg"), board, thread, "456");

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new DownloadWorker(item, new BandwidthLimiter(1L << 30)).ExecuteAsync(CancellationToken.None));

        Assert.Equal(status, error.StatusCode);
        Assert.False(thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
    }

    public static IEnumerable<object?[]> ChanMediaResponses()
    {
        foreach (var (extension, bytes) in new[] { (".jpg", ChanImageFixture.Jpeg), (".png", ChanImageFixture.Png), (".gif", ChanImageFixture.Gif) })
        {
            foreach (string? mime in ChanMediaContentTypes)
                yield return [extension, mime, bytes];
        }
        yield return [".webp", "text/html", Convert.FromHexString("5249464612000000574542505650384C050000002F00000000")];
        yield return [".MP4", "application/octet-stream", ChanImageFixture.Gif]; // Real media with the wrong extension.
        yield return [".avif", null, Convert.FromHexString("00000018667479706176696600000000617669666D696631")];
        yield return [".mov", null, Convert.FromHexString("0000000877696465")];
        yield return [".bmp", null, Convert.FromHexString("424D3A000000000000003600000028000000")];
        // Complete 1x1 grayscale BigTIFFs written by libtiff (w8l/w8b).
        byte[] littleEndianBigTiff = Convert.FromBase64String(
            "SUkrAAgAAAASAAAAAAAAAH8ACgAAAAAAAAAAAQMAAQAAAAAAAAABAAAAAAAAAAEBAwABAAAAAAAAAAEAAAAAAAAAAgEDAAEAAAAAAAAACAAAAAAAAAADAQMAAQAAAAAAAAABAAAAAAAAAAYBAwABAAAAAAAAAAEAAAAAAAAAEQEQAAEAAAAAAAAAEAAAAAAAAAAVAQMAAQAAAAAAAAABAAAAAAAAABYBAwABAAAAAAAAAAEAAAAAAAAAFwEQAAEAAAAAAAAAAQAAAAAAAAAcAQMAAQAAAAAAAAABAAAAAAAAAAAAAAAAAAAA");
        byte[] bigEndianBigTiff = Convert.FromBase64String(
            "TU0AKwAIAAAAAAAAAAAAEn8AAAAAAAAAAAoBAAADAAAAAAAAAAEAAQAAAAAAAAEBAAMAAAAAAAAAAQABAAAAAAAAAQIAAwAAAAAAAAABAAgAAAAAAAABAwADAAAAAAAAAAEAAQAAAAAAAAEGAAMAAAAAAAAAAQABAAAAAAAAAREAEAAAAAAAAAABAAAAAAAAABABFQADAAAAAAAAAAEAAQAAAAAAAAEWAAMAAAAAAAAAAQABAAAAAAAAARcAEAAAAAAAAAABAAAAAAAAAAEBHAADAAAAAAAAAAEAAQAAAAAAAAAAAAAAAAAA");
        foreach (string extension in new[] { ".tif", ".tiff" })
        {
            yield return [extension, "application/octet-stream", littleEndianBigTiff];
            yield return [extension, "text/html", bigEndianBigTiff];
        }
        yield return [".mp3", null, Convert.FromHexString("49443304000000000000")];
        yield return [".ogg", null, "OggS\0"u8.ToArray()];
        yield return [".opus", null, "OggS\0"u8.ToArray()];
        yield return [".flac", null, "fLaC"u8.ToArray()];
        yield return [".wav", null, Convert.FromHexString("524946462400000057415645")];
        yield return [".pdf", null, "%PDF-1.7\n"u8.ToArray()];
        yield return [".swf", null, Convert.FromHexString("4657530914000000")];
        yield return [".txt", "text/plain", "An ordinary text attachment"u8.ToArray()];
        yield return [".bin", "application/octet-stream", "<div>Unclassified attachment</div>"u8.ToArray()];
    }

    [Theory]
    [MemberData(nameof(ChanMediaResponses))]
    public Task ChanAcceptsMediaRegardlessOfContentTypeAndToleratesUnknownExtensions(string extension, string? mime, byte[] bytes)
        => AssertChanPublishesAsync(extension, mime, bytes);

    public static IEnumerable<object?[]> ChanVideoResponses()
    {
        foreach (string? mime in ChanMediaContentTypes)
        {
            yield return [".webm", mime, WebMFixture];
            yield return [".mp4", mime, Mp4Fixture];
        }
        yield return [".mkv", null, WebMFixture];
    }

    [Theory]
    [MemberData(nameof(ChanVideoResponses))]
    public Task ChanAcceptsCompleteVideosRegardlessOfContentType(string extension, string? mime, string fixture)
        => AssertChanPublishesAsync(extension, mime, ReadVideoFixture(fixture));

    private static async Task AssertChanPublishesAsync(string extension, string? mime, byte[] bytes)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = ChanBody(bytes, mime) }));
        DownloadItem item = CreateChanItem(board, directory, extension);
        DownloadWorker worker = new(item, new BandwidthLimiter(1L << 30));

        await worker.ExecuteAsync(CancellationToken.None);

        Assert.NotNull(worker.CompletedResult);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(bytes.Length, worker.ReceivedBodyBytes);
    }

    public static IEnumerable<object?[]> ChanErrorResponses()
    {
        foreach (string? mime in new string?[] { null, "application/octet-stream", "text/html", "application/xhtml+xml", "text/plain", "video/mp4" })
        {
            yield return [".mp4", mime, "\uFEFF \r\n<!-- proxy --> <!DOCTYPE HTML><html><title>Unavailable</title></html>"u8.ToArray()];
            yield return [".mp4", mime, Array.Empty<byte>()];
        }
        yield return [".bin", "application/octet-stream", "<html><title>Unavailable</title></html>"u8.ToArray()];
        yield return [".bin", "application/octet-stream", Array.Empty<byte>()];
        // 2ch/Dvach does not supply size or hash; the test item likewise has neither.
        yield return [".mp4", "application/octet-stream", "<div>Media unavailable</div>"u8.ToArray()];
        yield return [".mp4", "application/octet-stream", System.Text.Encoding.Unicode.GetBytes("\uFEFF<div>Media unavailable</div>")];
        foreach (string extension in new[] { ".JPG", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff",
                     ".webm", ".mp4", ".m4v", ".mov", ".mkv", ".mp3", ".ogg", ".opus", ".flac", ".wav", ".pdf", ".swf", ".zip" })
            yield return [extension, "application/octet-stream", "Media unavailable"u8.ToArray()];
    }

    [Theory]
    [MemberData(nameof(ChanErrorResponses))]
    public async Task ChanRejectsErrorBodiesBeforePublication(string extension, string? mime, byte[] bytes)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = ChanBody(bytes, mime) }));
        DownloadItem item = CreateChanItem(board, directory, extension);
        DownloadWorker worker = new(item, new BandwidthLimiter(1L << 30));

        await Assert.ThrowsAsync<InvalidDataException>(() => worker.ExecuteAsync(CancellationToken.None));

        Assert.Equal(bytes.Length, worker.ReceivedBodyBytes);
        Assert.Null(worker.CompletedResult);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.False(File.Exists(Path.Combine(directory.Path, MediaStore.ManifestFileName)));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Fact]
    public async Task ChanCountsAndChargesTheReadThatRejectsTheBody()
    {
        using TempDirectory directory = new();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("<html>" + new string('x', 1024) + "</html>");
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ChanBody(bytes, "application/octet-stream")
            }));
        DownloadItem item = CreateChanItem(board, directory, ".mp4");
        BandwidthLimiter limiter = new(1L << 30, new ManualWorkerTime());
        long reportedBytes = 0;
        DownloadWorker worker = new(item, limiter) { BytesReceived = count => reportedBytes += count };

        await Assert.ThrowsAsync<InvalidDataException>(() => worker.ExecuteAsync(CancellationToken.None));

        Assert.Equal(bytes.Length, worker.ReceivedBodyBytes);
        Assert.Equal(bytes.Length, reportedBytes);
        Assert.Equal((decimal)bytes.Length, limiter.OutstandingBytes);
        Assert.Null(worker.CompletedResult);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(20, false)]
    [InlineData(2, true)]
    [InlineData(20, true)]
    public async Task ChanResumeSniffsTheLogicalFileStart(int offset, bool html)
    {
        using TempDirectory directory = new();
        byte[] bytes = html ? "<html><title>Unavailable</title></html>"u8.ToArray() : ReadVideoFixture(Mp4Fixture);
        const string etag = "\"media\"";
        int requests = 0;
        using StubImageBoard board = StubImageBoardFactory.Create((request, _) =>
        {
            requests++;
            Assert.Equal($"bytes={offset}-", request.Headers.Range?.ToString());
            Assert.Equal(etag, request.Headers.IfRange?.ToString());
            ByteArrayContent tail = ChanBody(bytes[offset..], html ? "application/octet-stream" : "text/html");
            tail.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = tail, Headers = { ETag = new EntityTagHeaderValue(etag) }
            });
        });
        DownloadItem item = CreateChanItem(board, directory, ".mp4");
        // A previously journaled prefix, possibly produced by the worker before it sniffed bodies.
        string path = Path.Combine(directory.Path, $".meowchan-media-{Guid.NewGuid():N}.part");
        byte[] retained = bytes[..offset];
        await File.WriteAllBytesAsync(path, retained);
        var partial = new MediaDownloadPartial(path, item, MediaIntegrityValidation.Acquisition(item),
            new MediaRangeValidator(item.DownloadUri, bytes.Length, new EntityTagHeaderValue(etag), null),
            RegularProfileFile.TryGetIdentity(path)!.Value, Convert.ToHexStringLower(SHA256.HashData(retained)));
        DownloadWorker worker = new(item, new BandwidthLimiter(1L << 30))
        {
            EnableResume = true, PartialDownload = partial
        };

        if (html)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.ExecuteAsync(CancellationToken.None));
            Assert.Null(worker.CompletedResult);
            Assert.False(File.Exists(item.DestinationPath));
            Assert.False(File.Exists(Path.Combine(directory.Path, MediaStore.ManifestFileName)));
        }
        else
        {
            await worker.ExecuteAsync(CancellationToken.None);
            Assert.NotNull(worker.CompletedResult);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.False(File.Exists(path));
        }
        Assert.Equal(1, requests);
        Assert.Equal(offset, worker.InitialPartialOffset);
        Assert.Equal(bytes.Length - offset, worker.ReceivedBodyBytes);
        Assert.Equal(!html, item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    private static byte[] ReadVideoFixture(string name)
    {
        using Stream stream = typeof(DownloadWorkerTests).Assembly.GetManifestResourceStream(name)!;
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static DownloadItem CreateChanItem(StubImageBoard board, TempDirectory directory, string extension)
        => new(new Uri("https://stub.test/media/456" + extension), Path.Combine(directory.Path, "456" + extension),
            board, board.GetThread(new Uri("https://stub.test/g/thread/123")), "456");

    private static ByteArrayContent ChanBody(byte[] bytes, string? mime)
    {
        ByteArrayContent content = new(bytes);
        if (mime != null) content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return content;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BodyStallTimesOutEvenWhenTheStreamIgnoresCancellation(bool ignoreCancellation)
    {
        using TempDirectory directory = new TempDirectory();
        ManualWorkerTime clock = new ManualWorkerTime();
        using StalledBodyStream body = new StalledBodyStream(ignoreCancellation, emitPrefix: true);
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(CancellationToken.None);
        await body.Stalled.Task.WaitAsync(TestWait.Timeout);
        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.False(execution.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<TimeoutException>(() => execution).WaitAsync(TestWait.Timeout);
        Assert.True(body.WasDisposed);
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task CallerCancellationDuringAStalledReadRemainsCancellation()
    {
        using TempDirectory directory = new TempDirectory();
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ManualWorkerTime clock = new ManualWorkerTime();
        using StalledBodyStream body = new StalledBodyStream(ignoreCancellation: true);
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(cancellation.Token);
        await body.Stalled.Task.WaitAsync(TestWait.Timeout);
        cancellation.Cancel();
        Assert.False(execution.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));

        OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => execution.WaitAsync(TestWait.Timeout));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.True(body.WasDisposed);
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedBodyCreationIsBoundedAndItsLateStreamIsDisposed(bool cancelCaller)
    {
        using TempDirectory directory = new TempDirectory();
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ManualWorkerTime clock = new ManualWorkerTime();
        using DelayedBodyContent content = new DelayedBodyContent();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(cancellation.Token);
        await content.Started.Task.WaitAsync(TestWait.Timeout);
        if (cancelCaller)
        {
            cancellation.Cancel();
            Assert.False(execution.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TestWait.Timeout));
        }
        else
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<TimeoutException>(() => execution.WaitAsync(TestWait.Timeout));
        }
        using TrackingBodyStream lateBody = new TrackingBodyStream();
        content.Complete(lateBody);
        await TestWait.UntilAsync(() => lateBody.WasDisposed, "A body arriving after its deadline was not disposed.");

        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task CallerCancellationWaitsForTheNetworkReadToFinishItsCleanup()
    {
        using TempDirectory directory = new TempDirectory();
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ManualWorkerTime clock = new ManualWorkerTime();
        using DrainingBodyStream body = new DrainingBodyStream();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(cancellation.Token);
        await body.Started.Task.WaitAsync(TestWait.Timeout);
        cancellation.Cancel();
        await body.CancellationSeen.Task.WaitAsync(TestWait.Timeout);
        Assert.False(execution.IsCompleted);
        Assert.False(body.WasDisposed);
        body.AllowCleanup.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TestWait.Timeout));

        Assert.True(body.WasDisposed);
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task EachSuccessfulNetworkReadStartsAFreshIdleAllowance()
    {
        using TempDirectory directory = new TempDirectory();
        ManualWorkerTime clock = new ManualWorkerTime();
        using GatedBodyStream body = new GatedBodyStream();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(CancellationToken.None);
        await TestWait.UntilAsync(() => body.Reads == 1);
        clock.Advance(TimeSpan.FromMilliseconds(750));
        body.Supply(Payload[..3]);
        await TestWait.UntilAsync(() => body.Reads == 2);
        clock.Advance(TimeSpan.FromMilliseconds(750));
        Assert.False(execution.IsCompleted);
        body.Supply(Payload[3..]);
        body.Complete();
        await execution.WaitAsync(TestWait.Timeout);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task SlowBandwidthAdmissionDoesNotConsumeTheNetworkIdleDeadline()
    {
        using TempDirectory directory = new TempDirectory();
        ManualWorkerTime clock = new ManualWorkerTime();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) }));
        DownloadItem item = CreateItem(board, directory);
        DownloadWorker worker = new DownloadWorker(item, new BandwidthLimiter(1, clock), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);

        Task execution = worker.ExecuteAsync(CancellationToken.None);
        await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(Payload.Length));
        clock.Advance(TimeSpan.FromSeconds(Payload.Length - 1));
        Assert.False(execution.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        await execution.WaitAsync(TestWait.Timeout);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task WorkerWithoutExplicitIdleTimeoutFollowsTheProfileBodyIdleDeadline()
    {
        using TempDirectory directory = new TempDirectory();
        ManualWorkerTime clock = new ManualWorkerTime();
        using StalledBodyStream body = new StalledBodyStream(ignoreCancellation: true, emitPrefix: true);
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        DownloadItem item = CreateItem(board, directory);
        HttpDeadlineSettings previous = HttpDeadlineSettings.Current;
        DownloadWorker worker;
        try
        {
            HttpDeadlineSettings.Current = previous with { BodyIdle = TimeSpan.FromSeconds(45) };
            worker = new DownloadWorker(item, new BandwidthLimiter(1L << 30), new MediaStore(), timeProvider: clock);
        }
        finally { HttpDeadlineSettings.Current = previous; }

        Task execution = worker.ExecuteAsync(CancellationToken.None);
        await body.Stalled.Task.WaitAsync(TestWait.Timeout);
        clock.Advance(TimeSpan.FromSeconds(44));
        Assert.False(execution.IsCompleted); // would already have failed at the 30-second default
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => execution).WaitAsync(TestWait.Timeout);
        Assert.True(body.WasDisposed);
    }

    [Fact]
    public async Task BodyTimeoutReleasesTheOnlyQueueSlotForTheNextMedium()
    {
        using TempDirectory directory = new TempDirectory();
        ManualWorkerTime clock = new ManualWorkerTime();
        using StalledBodyStream stalled = new StalledBodyStream(ignoreCancellation: true);
        TaskCompletionSource nextRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using StubImageBoard board = StubImageBoardFactory.Create((request, _) =>
        {
            HttpContent content;
            if (request.RequestUri!.AbsolutePath.EndsWith("stall.bin", StringComparison.Ordinal))
                content = new StreamContent(stalled);
            else
            {
                nextRequested.TrySetResult();
                content = new ByteArrayContent(Payload);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        IThread firstThread = board.GetThread(new Uri("https://stub.test/g/thread/1"));
        IThread secondThread = board.GetThread(new Uri("https://stub.test/g/thread/2"));
        DownloadItem first = new DownloadItem(new Uri("https://stub.test/media/stall.bin"),
            Path.Combine(directory.Path, "1", "stall.bin"), board, firstThread, "stall");
        DownloadItem second = new DownloadItem(new Uri("https://stub.test/media/next.bin"),
            Path.Combine(directory.Path, "2", "next.bin"), board, secondThread, "next", Payload.Length);
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30, bodyIdleTimeout: TimeSpan.FromSeconds(1), timeProvider: clock);
        try
        {
            Assert.True(queue.TryEnqueue(first));
            Assert.True(queue.TryEnqueue(second));
            await stalled.Stalled.Task.WaitAsync(TestWait.Timeout);
            Assert.False(nextRequested.Task.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await nextRequested.Task.WaitAsync(TestWait.Timeout);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            Assert.True(stalled.WasDisposed);
            Assert.False(first.Thread.IsMediaDownloaded(first.MediaIdentifier));
            Assert.True(second.Thread.IsMediaDownloaded(second.MediaIdentifier));
            Assert.Equal(Payload, await File.ReadAllBytesAsync(second.DestinationPath));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public void TimeoutWrapperBorrowsRatherThanDisposesItsUnderlyingStream()
    {
        using TrackingBodyStream body = new TrackingBodyStream();
        using (IdleTimeoutReadStream wrapper = new IdleTimeoutReadStream(body, TimeSpan.FromSeconds(1), TimeProvider.System))
        {
            Assert.True(wrapper.CanRead);
        }

        Assert.False(body.WasDisposed);
        Assert.Equal(Payload[0], body.ReadByte());
    }

    private static DownloadItem CreateItem(StubImageBoard board, TempDirectory directory, long? expectedSize = null,
        bool provideHash = true)
    {
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        return new DownloadItem(new Uri("https://stub.test/media/456.bin"),
            Path.Combine(directory.Path, "stub", "g", "123", "456.bin"), board, thread, "456",
            expectedSize: expectedSize ?? Payload.Length,
            expectedMd5: provideHash ? Convert.ToBase64String(MD5.HashData(Payload)) : null,
            originalFileName: "same-name.bin");
    }

    private sealed class StalledBodyStream(bool ignoreCancellation, bool emitPrefix = false) : MemoryStream(Payload, writable: false)
    {
        private readonly TaskCompletionSource<int> _pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _emittedPrefix;
        public TaskCompletionSource Stalled { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasDisposed { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (emitPrefix && !_emittedPrefix)
            {
                _emittedPrefix = true;
                return base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);
            }
            Stalled.TrySetResult();
            return new ValueTask<int>(ignoreCancellation ? _pending.Task : _pending.Task.WaitAsync(cancellationToken));
        }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            _pending.TrySetCanceled();
            base.Dispose(disposing);
        }
    }

    private sealed class TrackingBodyStream() : MemoryStream(Payload, writable: false)
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class DrainingBodyStream() : MemoryStream(Payload, writable: false)
    {
        public TaskCompletionSource Started { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationSeen { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowCleanup { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasDisposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            catch (OperationCanceledException)
            {
                CancellationSeen.TrySetResult();
                await AllowCleanup.Task;
                throw;
            }
        }
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class DelayedBodyContent : HttpContent
    {
        private readonly TaskCompletionSource<Stream> _body = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete(Stream stream) => _body.TrySetResult(stream);
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return _body.Task;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = Payload.Length; return true; }
    }

    private sealed class GatedBodyStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public void Supply(byte[] chunk) => _chunks.Writer.TryWrite(chunk);
        public void Complete() => _chunks.Writer.TryComplete();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            if (!await _chunks.Reader.WaitToReadAsync(cancellationToken)) return 0;
            byte[] chunk = await _chunks.Reader.ReadAsync(cancellationToken);
            chunk.AsMemory().CopyTo(buffer);
            return chunk.Length;
        }
        protected override void Dispose(bool disposing) { Complete(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ManualWorkerTime : TimeProvider
    {
        private readonly object _sync = new object();
        private readonly List<ManualTimer> _timers = new List<ManualTimer>();
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_sync) { return _ticks; } }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(GetTimestamp());
        public int PendingTimers { get { lock (_sync) { return _timers.Count; } } }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new ManualTimer(this, callback, state);
            lock (_sync)
            {
                _timers.Add(timer);
                timer.ChangeLocked(dueTime, period);
            }
            return timer;
        }

        public void Advance(TimeSpan elapsed)
        {
            List<ManualTimer> due;
            lock (_sync)
            {
                _ticks += elapsed.Ticks;
                due = _timers.Where(timer => timer.Due <= _ticks).ToList();
                foreach (ManualTimer timer in due)
                    timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? long.MaxValue : _ticks + timer.Period.Ticks;
            }
            foreach (ManualTimer timer in due) timer.Callback(timer.State);
        }

        public Task WaitForTimerAtAsync(TimeSpan elapsed) => TestWait.UntilAsync(() =>
        {
            lock (_sync) { return _timers.Any(timer => timer.Due == elapsed.Ticks); }
        }, $"No worker timer was scheduled for {elapsed}.");

        private sealed class ManualTimer(ManualWorkerTime owner, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public TimerCallback Callback { get; } = callback;
            public object? State { get; } = state;
            public long Due { get; set; }
            public TimeSpan Period { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._sync)
                {
                    if (_disposed) return false;
                    ChangeLocked(dueTime, period);
                    return true;
                }
            }
            public void ChangeLocked(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                Period = period;
            }
            public void Dispose()
            {
                lock (owner._sync) { _disposed = true; owner._timers.Remove(this); }
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
