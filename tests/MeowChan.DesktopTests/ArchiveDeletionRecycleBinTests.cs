using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class ArchiveDeletionRecycleBinTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BothDeletionCommandsPreserveParkedArchiveAndReplacementAfterConfirmation(bool replace, bool identical)
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
        ResourceId id = new("source", "board", "123");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, id);
        string original = Path.Combine(directory, "photo.png");
        byte[] bytes = [21, 22, 23], replacement = identical ? bytes : [31, 32, 33];
        ArchiveCleanupFixtures.Config(profile, downloads);
        await ArchiveCleanupFixtures.AssetsAsync(directory, new ArchiveCleanupFixtures.Asset("17", "original", "photo.png", "photo.png", bytes));
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            CapturedPost post = new("456", 456, PostFieldPresence.Attachments, Attachments:
                [new(0, "17", Url: "https://offline.invalid/photo.png", PlannedPath: original, ExpectedSize: bytes.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/123", "Old download",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, [post]));
        }
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        var library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        var occurrence = Assert.Single(library.Entries, entry => entry.PostId == "456");
        var permanent = await host.PrepareArchiveDeletionAsync([id]);
        Assert.False(permanent.Files.HasBlockers);
        var cleanup = await host.PrepareArchiveCleanupExecutionAsync(await host.PrepareArchiveCleanupAsync(), [id]);
        Assert.True(cleanup.CanExecute, string.Join("; ", cleanup.Reasons));
        var approved = await host.PrepareLegacyTrashAsync(occurrence);
        var writeTime = File.GetLastWriteTimeUtc(original);
        await host.ParkLegacyTrashAsync(approved);
        var entry = Assert.Single(await host.ReadLegacyTrashAsync());
        if (replace)
        {
            await File.WriteAllBytesAsync(original, replacement);
            File.SetLastWriteTimeUtc(original, writeTime);
        }
        var replacementIdentity = RegularProfileFile.TryGetIdentity(original);

        var freshDelete = await host.PrepareArchiveDeletionAsync([id]);
        Assert.True(freshDelete.Files.HasBlockers);
        var freshCleanup = Assert.Single((await host.PrepareArchiveCleanupAsync()).Rows, row => row.Id == id);
        Assert.Equal(ArchiveCleanupEligibility.Protected, freshCleanup.Eligibility);
        Assert.Contains(ArchiveCleanupReason.RecycleReservation, freshCleanup.Reasons);
        var rejected = await host.DeleteArchivePermanentlyAsync(permanent);
        Assert.Empty(rejected.DeletedThreads);
        Assert.NotEmpty(rejected.Errors);
        var rejectedCleanup = await host.ExecuteArchiveCleanupAsync(cleanup);
        Assert.Empty(rejectedCleanup.DeletedThreads);
        Assert.NotEmpty(rejectedCleanup.Errors);
        Assert.Equal(0, rejectedCleanup.DeletedFileCount);
        Assert.Equal(replace, File.Exists(original));
        Assert.True(File.Exists(Path.Combine(directory, ".meowchan-manifest.json")));
        await using (var reader = await host.OpenArchiveReaderAsync())
            Assert.NotNull(await reader.ReadThreadAsync(id));
        if (replace)
        {
            Assert.Equal(replacementIdentity, RegularProfileFile.TryGetIdentity(original));
            Assert.Equal(replacement, await File.ReadAllBytesAsync(original));
            await Assert.ThrowsAsync<LegacyTrashNameConflictException>(() => host.RestoreLegacyTrashAsync(entry));
            File.Move(original, Path.Combine(root, "retained-replacement.png"));
        }
        await host.RestoreLegacyTrashAsync(entry);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
        Assert.Equal(approved.Snapshot.Evidence.Identity, (await host.PrepareLegacyTrashAsync(occurrence)).Snapshot.Evidence.Identity);
    }
}
