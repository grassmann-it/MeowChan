using System.Collections;
using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ArchivePreviewRetirementTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string OriginalUrl = "https://stub.test/m1.bin";
    private const string PreviewUrl = "https://stub.test/m1s.jpg";

    [Fact]
    public async Task SuccessfulOriginalRetiresNormalizedScheduledArchivePreviewWork()
    {
        using TempDirectory downloads = new();
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";
        string originalPath = Path.Combine(downloads.Path, "m1.bin");
        // Unnormalized path exercises Prepare(...) normalization identically on Unix and Windows.
        string unnormalizedPreviewPath = Path.Combine(downloads.Path, "sub", "..", "m1~preview.jpg");

        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = downloads.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching
        });
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", Variant = "original",
            DestinationPath = originalPath, TargetVolume = volume, DownloadUrl = OriginalUrl,
            ThumbnailUrl = PreviewUrl, ExpectedSize = 3, Status = MediaWorkStatus.Ready
        }));
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", Variant = ArchivePreviewMedia.Variant,
            PreviewOnly = true, DestinationPath = unnormalizedPreviewPath, TargetVolume = volume,
            DownloadUrl = PreviewUrl, Status = MediaWorkStatus.Waiting, DueAt = DateTimeOffset.UtcNow.AddHours(1)
        }));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        FieldInfo scheduledField = typeof(DownloadQueue).GetField("_scheduled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object stateLock = typeof(DownloadQueue).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(queue)!;
        MethodInfo prepare = typeof(DownloadQueue).GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: [typeof(IThread), typeof(string), typeof(string), typeof(string)], modifiers: null)!;
        object prepared = prepare.Invoke(null, [thread, "m1", ArchivePreviewMedia.Variant, unnormalizedPreviewPath])!;
        object previewJob = prepared.GetType().GetProperty("Job")!.GetValue(prepared)!;
        bool IsPreviewScheduled()
        {
            lock (stateLock) return ((IDictionary)scheduledField.GetValue(queue)!).Contains(previewJob);
        }

        Assert.True(IsPreviewScheduled());

        await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() =>
            store.LoadMedia(Url, 1).Single(row => row.Variant == "original").Status == MediaWorkStatus.Succeeded);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork retired = Assert.Single(store.LoadMedia(Url, 1), row => row.Variant == ArchivePreviewMedia.Variant);
        Assert.Equal(MediaWorkStatus.Excluded, retired.Status);
        Assert.False(IsPreviewScheduled());
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(originalPath));
    }
}
