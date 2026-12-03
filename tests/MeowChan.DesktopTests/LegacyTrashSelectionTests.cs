using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class LegacyTrashSelectionTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public async Task LegacyDownloadRequiresExactPlannedPathAndPositiveRevision(bool missingPath, bool wrongPath, bool staleRevision)
    {
        using TempDirectory temp = new();
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "earlier-download-root", "b", "123")).FullName;
        string original = Path.Combine(directory, "photo.png");
        string digest = new('a', 64);
        ResourceId thread = new("provider", "b", "123");
        MediaAssetReference asset = new(digest, "17", "original", "photo.png", original, 17, digest, "https://example.invalid/photo.png", "photo.png", true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, new string('b', 64), [asset]);
        ArchiveThreadSummary summary = new(thread, "https://example.invalid/b/123", "test", directory, ThreadSourceState.Archived,
            false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 7);
        CapturedAttachment attachment = new(0, "17", Url: asset.SourceUrl, OriginalFileName: "photo.png", PlannedPath: original, ExpectedSize: 17);
        CapturedPost post = new("456", 456, PostFieldPresence.Attachments, Attachments: [attachment]);
        ArchivedThreadView previous = new(summary, [post], [directory]);
        GalleryEntry view = Assert.Single(GallerySelection.Build(previous, [manifest], true, true).Entries);
        MediaLibraryEntry indexed = MediaLibraryIndexBuilder.EntryOf(summary, view);
        string? recorded = missingPath ? null : wrongPath ? Path.Combine(temp.Path, "somewhere", "photo.png") : original;
        ArchivedThreadView current = new(summary with { Revision = staleRevision ? 8 : 7 },
            [post with { Attachments = [attachment with { PlannedPath = recorded }] }], [directory]);
        RelocationReferences registry = new([new(thread, summary.Url, directory)], [], [], [], [], []);
        Task<LegacyTrashSelection> Resolve(RelocationReferences source, string? returnPath = null) => LegacyTrashSelection.ResolveAsync(indexed,
            source, ManualImportCatalogSnapshot.Empty, Path.Combine(temp.Path, "profile"), (_, _) => Task.FromResult<ArchivedThreadView?>(current),
            (_, _) => Task.FromResult(manifest), default, returnPath);
        if (missingPath || wrongPath || staleRevision)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Resolve(registry));
            return;
        }

        LegacyTrashSelection allowed = await Resolve(registry);
        Assert.Equal(original, allowed.Path);
        Assert.Equal(Path.GetDirectoryName(directory), allowed.Root);
        Assert.False(allowed.IsShared);
        Assert.Contains(allowed.References, item => item.Contains("#456", StringComparison.Ordinal));
        var other = new RelocationArchiveOwner(new("provider", "b", "999"), "https://example.invalid/b/999", directory);
        Assert.True((await Resolve(registry with { Archives = [.. registry.Archives, other] })).IsShared);
        await Assert.ThrowsAsync<InvalidDataException>(() => Resolve(registry with { ExternalRoots = [directory] }));
        Assert.False(File.Exists(original));
        await Assert.ThrowsAsync<InvalidDataException>(() => Resolve(registry, original));
        Assert.False((await Resolve(registry, Path.Combine(directory, "user-recovered.png"))).IsShared);
        Assert.False(LegacyTrashSelection.CanOffer(indexed with { ThreadRevision = 0 }));
        Assert.False(LegacyTrashSelection.CanOffer(indexed with { FolderItemId = Guid.NewGuid().ToString("N") }));
    }

    [Fact]
    public async Task ExistingImportIsParkedAndRestoredAtItsOwnPathAcrossSessionRestart()
    {
        using TempDirectory temp = new();
        string root = MeowChan.Persistence.ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string source = Path.Combine(root, "selected.png");
        byte[] bytes = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2];
        await File.WriteAllBytesAsync(source, bytes);
        new Config { DownloadPath = Path.Combine(root, "old-download-location"), DownloadsPaused = true }.SaveConfig(profile);
        string original;
        Guid id;
        await using (DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>()))
        {
            await host.StartAsync();
            host.ManualImportFreeSpaceForTests = _ => null;
            var plan = await host.PlanManualImportAsync(new ManualImportRequest([source]), _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
            await host.RunManualImportAsync(plan, new("Earlier import", []), null, default);
            var (entries, _) = await ManualImportMediaProjection.EntriesAsync(host.ReadManualImportCatalog()!, MediaAssetReader.OpenAsync);
            var indexed = Assert.Single(entries);
            var approval = await host.PrepareLegacyTrashAsync(indexed);
            original = approval.Snapshot.OriginalPath;
            Assert.NotEqual(source, original);
            Assert.Contains(approval.Selection.References, value => value.Contains(indexed.ImportItemId!, StringComparison.Ordinal));
            // The identical bytes under a replacement filename cannot reuse an approval for the earlier object.
            string kept = original + ".kept";
            File.Move(original, kept);
            await File.WriteAllBytesAsync(original, bytes);
            var refused = await Record.ExceptionAsync(() => host.ParkLegacyTrashAsync(approval));
            Assert.True(refused is IOException or InvalidDataException, refused?.ToString());
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            Assert.Empty(await host.ReadLegacyTrashAsync());
            File.Delete(original);
            File.Move(kept, original);
            approval = await host.PrepareLegacyTrashAsync(indexed);
            await host.ParkLegacyTrashAsync(approval);
            Assert.False(File.Exists(original));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
            var parked = Assert.Single(await host.ReadLegacyTrashAsync());
            id = parked.Id;
            Assert.Equal(original, parked.OriginalPath);
        }
        await using DesktopSessionHost reopened = new(profile, Array.Empty<IImageBoard>());
        await reopened.StartAsync();
        var entry = Assert.Single(await reopened.ReadLegacyTrashAsync());
        Assert.Equal(id, entry.Id);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.RestoreLegacyTrashAsync(entry with { OwnerRevision = "stale" }));
        Assert.False(File.Exists(original));
        await reopened.RestoreLegacyTrashAsync(entry);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
        Assert.Empty(await reopened.ReadLegacyTrashAsync());
    }
}
