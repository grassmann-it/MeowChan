using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class DownloadWaveMemoryRetentionTests
{
    private static readonly byte[] Payload = Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray();
    private static readonly string PayloadMd5 = Convert.ToBase64String(MD5.HashData(Payload));
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ReleaseWriterManifestsPrunesExpiredVerificationEntriesWhileKeepingFreshEntries()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        ManualClock clock = new();
        MediaStore store = new(timeProvider: clock);

        DownloadItem[] initial = Enumerable.Range(0, 3)
            .Select(i => UnboundItem(board, directory.Path, $"m{i}"))
            .ToArray();
        foreach (DownloadItem item in initial)
        {
            using MemoryStream stream = new(Payload, writable: false);
            await store.CommitAsync(item, stream, default);
            Assert.NotNull(await store.TryRestoreAsync(item, default));
        }

        Assert.Equal(3, store.VerifiedFileCacheCount);

        // Within the 10-minute lifetime, ReleaseWriterManifests drops manifests without losing fresh verification entries.
        clock.Advance(TimeSpan.FromMinutes(5));
        store.ReleaseWriterManifests();
        Assert.Equal(3, store.VerifiedFileCacheCount);

        // Once the initial entries expire past 10 minutes, adding one fresh entry and releasing prunes only the expired ones.
        clock.Advance(TimeSpan.FromMinutes(6));
        DownloadItem fresh = UnboundItem(board, directory.Path, "m-fresh");
        using (MemoryStream stream = new(Payload, writable: false))
            await store.CommitAsync(fresh, stream, default);
        Assert.NotNull(await store.TryRestoreAsync(fresh, default));
        Assert.Equal(4, store.VerifiedFileCacheCount);

        store.ReleaseWriterManifests();
        Assert.Equal(1, store.VerifiedFileCacheCount);
    }

    [Fact]
    public async Task CancelThreadAndStopAllReleaseTagReconciledThreadEntries()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) }));
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ProfileProducerEpoch epoch = new(admission);
        await using DownloadQueue queue = new(2, long.MaxValue);
        queue.BindProfileLease(lease);
        queue.InstallProfileEpoch(epoch);
        try
        {
            IThread firstThread = board.GetThread(new Uri("https://stub.test/g/thread/101"));
            IThread secondThread = board.GetThread(new Uri("https://stub.test/g/thread/102"));
            DownloadItem firstItem = BoundItem(board, firstThread, Path.Combine(root.Path, "t101"), "m1", "p1");
            DownloadItem secondItem = BoundItem(board, secondThread, Path.Combine(root.Path, "t102"), "m2", "p2");

            using (ProfileProducerEpoch.Use _ = epoch.Enter())
            {
                Assert.True(queue.TryEnqueue(firstItem));
                Assert.True(queue.TryEnqueue(secondItem));
            }
            await queue.WaitForIdleAsync().WaitAsync(TestTimeout);
            Assert.Equal(2, queue.TagReconciledThreadCount);

            await queue.CancelDownloadsForThreadAsync(firstThread).WaitAsync(TestTimeout);
            Assert.Equal(1, queue.TagReconciledThreadCount);

            await queue.StopAllAsync().WaitAsync(TestTimeout);
            Assert.Equal(0, queue.TagReconciledThreadCount);
            queue.DetachProfileEpoch(epoch);
        }
        finally
        {
            await queue.StopAllAsync();
            await epoch.Close();
            epoch.Dispose();
        }
    }

    [Fact]
    public async Task TrimIdleMemoryPreservesLivePendingJobsAndCompletesSubsequentWork()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) }));
        await using DownloadQueue queue = new(4, long.MaxValue);

        // Run a wave of downloads to expand internal wave structures, then trim on drain.
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/200"));
        for (int index = 0; index < 20; index++)
            Assert.True(await queue.EnqueueAsync(UnboundItem(board, directory.Path, $"w{index}", thread)));
        await queue.WaitForIdleAsync().WaitAsync(TestTimeout);
        queue.TrimIdleMemory();

        // Trimming while a paused job is still queued must preserve the queued item intact.
        await queue.SetPausedAsync(true);
        DownloadItem pending = UnboundItem(board, directory.Path, "after-trim", thread);
        Assert.True(queue.TryEnqueue(pending));
        queue.TrimIdleMemory();

        await queue.SetPausedAsync(false);
        await queue.WaitForIdleAsync().WaitAsync(TestTimeout);
        Assert.True(File.Exists(pending.DestinationPath));
    }

    [Fact]
    public void SameReferencesMatchesOrderInsensitiveKeysAndRejectsMismatchedDuplicates()
    {
        ResourceId resource = new("stub", "g", "300");
        AttachmentRevisionReference a = new(resource, "1", 0, "rev-a");
        AttachmentRevisionReference b = new(resource, "2", 0, "rev-b");
        AttachmentRevisionReference c = new(resource, "3", 0, "rev-c");

        Assert.True(DownloadQueue.SameReferences(Array.Empty<AttachmentRevisionReference>(), Array.Empty<AttachmentRevisionReference>()));
        Assert.True(DownloadQueue.SameReferences([a], [a]));
        Assert.False(DownloadQueue.SameReferences([a], [b]));
        Assert.True(DownloadQueue.SameReferences([a, b, c], [a, b, c]));
        Assert.True(DownloadQueue.SameReferences([a, b, c], [c, a, b]));
        Assert.False(DownloadQueue.SameReferences([a, a, b], [a, b, b]));
        Assert.False(DownloadQueue.SameReferences([a, b], [a]));

        Assert.True(DownloadQueue.SameReferences(Array.Empty<string>(), Array.Empty<AttachmentRevisionReference>()));
        Assert.True(DownloadQueue.SameReferences(["rev-a"], [a]));
        Assert.False(DownloadQueue.SameReferences(["rev-a"], [b]));
        Assert.True(DownloadQueue.SameReferences(["rev-a", "rev-b", "rev-c"], [a, b, c]));
        Assert.True(DownloadQueue.SameReferences(["rev-c", "rev-a", "rev-b"], [a, b, c]));
        Assert.False(DownloadQueue.SameReferences(["rev-a", "rev-a", "rev-b"], [a, b, b]));
    }

    private static DownloadItem UnboundItem(StubImageBoard board, string directory, string mediaId, IThread? thread = null)
    {
        thread ??= board.GetThread(new Uri("https://stub.test/g/thread/123"));
        return new DownloadItem(
            new Uri($"https://stub.test/media/{mediaId}.bin"),
            Path.Combine(directory, mediaId + ".bin"),
            board,
            thread,
            mediaId,
            expectedSize: Payload.Length,
            expectedMd5: PayloadMd5);
    }

    private static DownloadItem BoundItem(StubImageBoard board, IThread thread, string directory, string mediaId, string postId)
    {
        Uri url = new($"https://stub.test/media/{mediaId}.bin");
        string path = Path.Combine(directory, mediaId + ".bin");
        MediaProviderMetadata provider = new(mediaId, "original", url.AbsoluteUri, null, Payload.Length, PayloadMd5, null);
        ResourceId resource = new(board.Name, thread.Board.BoardCode, thread.ThreadId);
        AttachmentRevisionReference reference = new(resource, postId, 0, MediaRevisionKeys.CreateAttachmentKey(resource, postId, 0, provider));
        return new DownloadItem(url, path, board, thread, mediaId, expectedSize: Payload.Length, expectedMd5: PayloadMd5)
        {
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
            AttachmentReferences = [reference]
        };
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan elapsed)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
            _timestamp += elapsed.Ticks;
            _utcNow += elapsed;
        }
    }
}
