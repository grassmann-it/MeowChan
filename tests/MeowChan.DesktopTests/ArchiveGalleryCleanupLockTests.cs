using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveGalleryCleanupLockTests
{
    [Fact]
    public async Task RetryExcludesReimportBetweenAbsenceCheckAndMetadataRemoval()
    {
        using TempDirectory temp = new();
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        ResourceId id = new("4chan", "g", "997");
        var entry = ArchiveDeletionCancellationTests.GalleryFile(temp.Path, id, Path.Combine(temp.Path, "media"), "image.png");
        await host.GalleryFileMetadata.SetRotationAsync(entry, 90, CancellationToken.None);
        TaskCompletionSource checkedPresence = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        host.BeforeGalleryMetadataCleanupForTests = () =>
        {
            // Maintenance on this thread would throw LockRecursionException if the catalog
            // reader were still pinned. Other writers must still be excluded by the lease.
            using var drain = host.ProfileLeaseForTests.DatabaseGate.Drain();
            checkedPresence.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        };
        Task<int> cleanup = host.RetryGalleryMetadataCleanupAsync([id]);
        try
        {
            await checkedPresence.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(host.ProfileLeaseForTests.TryRunExclusive(() => true, out _));
        }
        finally { release.Set(); }
        Assert.Equal(0, await cleanup.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, await host.GalleryFileMetadata.ReadRotationAsync(entry, CancellationToken.None));
    }
}
