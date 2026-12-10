using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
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
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            string alias = Path.Combine(temp.Path, "alias");
            Directory.CreateSymbolicLink(alias, directory);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                LegacyTrashSelection.ResolveAsync(indexed with { Directory = alias },
                    registry with { Archives = [new(thread, summary.Url, alias)] }, ManualImportCatalogSnapshot.Empty,
                    Path.Combine(temp.Path, "profile"),
                    (_, _) => throw new Xunit.Sdk.XunitException("The selected directory alias must be refused before resolving its owner."),
                    (_, _) => throw new Xunit.Sdk.XunitException("The selected directory alias must not supply a manifest."), default));
        }
    }

    [Fact]
    public async Task ArchivedDownloadParksItsPublishedConflictNameOutsideTheCurrentDownloadRoot()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string oldRoot = Path.Combine(root, "former-output");
        ResourceId id = new("source", "board", "123");
        string directory = ArchiveCleanupFixtures.DirectoryFor(oldRoot, id);
        byte[] bytes = [11, 12, 13];
        string published = Path.Combine(directory, "photo-conflict.png");
        string requested = Path.Combine(directory, "photo.png");
        ArchiveCleanupFixtures.Config(profile, Path.Combine(root, "new-output"));
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset("17", "original", "photo.png", "photo-conflict.png", bytes));
        await File.WriteAllBytesAsync(requested, [99]);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            CapturedPost post = new("456", 456, PostFieldPresence.Attachments, Attachments:
                [new(0, "17", Url: "https://offline.invalid/photo-conflict.png", PlannedPath: requested, ExpectedSize: bytes.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/123", "Saved thread",
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, [post]));
        }
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        var library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        var indexed = Assert.Single(library.Entries, entry => entry.PostId == "456");
        var preview = await host.PrepareLegacyTrashAsync(indexed);
        Assert.Equal(published, preview.Snapshot.OriginalPath);
        Assert.Contains(preview.Selection.References, value => value.Contains("#456", StringComparison.Ordinal));
        await host.ParkLegacyTrashAsync(preview);
        Assert.False(File.Exists(published));
        Assert.Equal(new byte[] { 99 }, await File.ReadAllBytesAsync(requested));
        await host.RestoreLegacyTrashAsync(Assert.Single(await host.ReadLegacyTrashAsync()));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(published));
        Assert.Equal(new byte[] { 99 }, await File.ReadAllBytesAsync(requested));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(99)]
    public async Task SelectiveRelocationLeavesParkedOriginalAndItsRestorePathUntouched(int replacementFirstByte)
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string oldRoot = Path.Combine(root, "former-output");
        string destination = Directory.CreateDirectory(Path.Combine(root, "new-output")).FullName;
        new Config { DownloadPath = destination, MinimumFreeSpaceGiB = 0, DownloadsPaused = true,
            SaveUrlsOnExit = false, AutomaticUpdateChecks = false }.SaveConfig(profile);
        ResourceId first = new("source", "board", "123"), other = new("source", "board", "789");
        string firstDirectory = ArchiveCleanupFixtures.DirectoryFor(oldRoot, first);
        string otherDirectory = ArchiveCleanupFixtures.DirectoryFor(oldRoot, other);
        const string name = "photo.png";
        string original = Path.Combine(firstDirectory, name);
        byte[] bytes = [11, 12, 13];
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            foreach (var (id, directory) in new[] { (first, firstDirectory), (other, otherDirectory) })
            {
                string path = Path.Combine(directory, name);
                await ArchiveCleanupFixtures.AssetsAsync(directory, new ArchiveCleanupFixtures.Asset("17", "original", name, name, bytes));
                CapturedPost post = new(id.Thread!, 1, PostFieldPresence.Attachments, Attachments:
                    [new(0, "17", Url: "https://offline.invalid/photo.png", PlannedPath: path, ExpectedSize: bytes.Length)]);
                await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/" + id.Thread, "Saved thread",
                    ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, [post]));
            }
        }

        WorkStateStore? work = null;
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>(),
            workStoreFactory: (path, lease) => work = new WorkStateStore(path, lease));
        await host.StartAsync();
        WorkStateStore store = Assert.IsType<WorkStateStore>(work);
        string transferUrl = "https://offline.invalid/" + other.Thread;
        store.CommitIntent(new() { Url = transferUrl, OutputRoot = oldRoot, Generation = 1, Intent = WorkIntent.Completed, IsThread = true });
        MediaWork transfer = new()
        {
            ResourceUrl = transferUrl, Generation = 1, MediaIdentifier = "17", DestinationPath = Path.Combine(otherDirectory, name),
            DownloadUrl = "https://offline.invalid/photo.png", Status = MediaWorkStatus.Waiting, DueAt = DateTimeOffset.UtcNow.AddMinutes(1)
        };
        Assert.True(store.CommitMedia(transfer));
        var library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        var indexed = Assert.Single(library.Entries, entry => entry.Thread == first);
        await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(indexed));
        LegacyTrashEntry parked = Assert.Single(await host.ReadLegacyTrashAsync());
        Assert.False(File.Exists(original));
        byte[] replacement = [(byte)replacementFirstByte, 12, 13];
        if (replacementFirstByte != 0) await File.WriteAllBytesAsync(original, replacement);

        StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
        StorageRelocationRequest request = new(destination, StorageRelocationScope.SelectedThreads, [first, other], PreviousRoot: oldRoot);
        StorageRelocationPreview preview = await service.PreviewAsync(request);
        Assert.True(preview.CanStart);
        StorageRelocationCandidate waiting = Assert.Single(preview.Candidates);
        Assert.Equal(otherDirectory, waiting.Directory);
        Assert.True(waiting.WaitingForTransfers);
        Assert.Contains(preview.Findings, finding => finding.Code == StorageRelocationIssueCode.LegacyTrashReservation
            && finding.Path == firstDirectory && !finding.BlocksStart);

        StorageRelocationStatus result = await service.StartAsync(request, expectedTargetIdentity: preview.TargetIdentity,
            expectedSourceFingerprint: preview.SourceFingerprint);
        Assert.Equal(StorageRelocationState.WaitingForTransfers, result.State);
        Assert.Contains(result.Findings, finding => finding.Code == StorageRelocationIssueCode.LegacyTrashReservation && finding.Path == firstDirectory);
        Assert.Empty(Directory.GetDirectories(destination));
        Assert.Equal(parked.Id, Assert.Single(await host.ReadLegacyTrashAsync()).Id);

        if (replacementFirstByte != 0)
        {
            await Assert.ThrowsAsync<LegacyTrashNameConflictException>(() => host.RestoreLegacyTrashAsync(parked));
            Assert.Equal(replacement, await File.ReadAllBytesAsync(original));
            File.Move(original, Path.Combine(root, "kept-replacement"));
        }
        else Assert.False(File.Exists(original));
        await host.RestoreLegacyTrashAsync(parked);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
        Assert.Empty(await host.ReadLegacyTrashAsync());

        Assert.True(store.CommitMedia(transfer with { Status = MediaWorkStatus.Succeeded, DueAt = null }));
        await BooruCompositionHostTests.WaitAsync(async () =>
            (await service.GetStatusAsync())?.State == StorageRelocationState.Completed, "automatic storage relocation follow-up");
        StorageRelocationStatus completed = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
        Assert.Equal(result.OperationId, completed.OperationId);
        Assert.Contains(completed.Findings, finding => finding.Code == StorageRelocationIssueCode.LegacyTrashReservation && finding.Path == firstDirectory);
        string moved = Assert.Single(Directory.GetDirectories(destination));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(moved, name)));
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        Assert.Equal(firstDirectory, Assert.Single(await reader.GetMediaDirectoriesAsync(first)));
        Assert.Equal(moved, Assert.Single(await reader.GetMediaDirectoriesAsync(other)));
        ArchivedThreadView thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(first));
        Assert.Equal(original, Assert.Single(Assert.Single(thread.Posts).Attachments!).PlannedPath);
        Assert.Equal(firstDirectory, Assert.Single((await service.PreviewAsync(request)).Candidates).Directory);
    }

    [Fact]
    public async Task RelocatedBoundImportCanBeParkedAndRestoredOnItsVerifiedDestinationVolume()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string source = Directory.CreateDirectory(Path.Combine(root, "source-volume")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(root, "destination-volume")).FullName;
        string destinationVolume = Assert.IsType<string>(DownloadVolumeIdentity.Read(destination, requireExistingDirectory: true));
        const string previousVolume = "fixture:previous-volume";
        Assert.NotEqual(previousVolume, destinationVolume);
        ArchiveCleanupFixtures.Config(profile, destination);
        Guid batchId = Guid.NewGuid(), itemId = Guid.NewGuid();
        string directory = ManualImportIdentity.BatchDirectory(source, batchId);
        string name = ManualImportIdentity.RequestedFileName(itemId, ".png");
        byte[] content = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset(ManualImportIdentity.MediaIdentifier(itemId), "original", name, name, content));
        MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(directory)).GetPage());
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter())
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ManualImportBatch batch = new(batchId, "Bound import", now, now, ManualImportBatchState.Completed,
                directory, null, false, false, [], true, [
                    new(itemId, ManualImportItemState.Committed, asset.Sha256.ToLowerInvariant(), asset.Length,
                        name, SavedMediaKind.Image, ".png", asset.AssetId)
                ]) { TargetVolume = previousVolume };
            new ManualImportCatalogStore(profile, lease).PutBatchAdmitted(batch, 0, admission);
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
        var request = new StorageRelocationRequest(destination, StorageRelocationScope.AllManaged, PreviousRoot: source);
        StorageRelocationStatus moved = await service.StartAsync(request);
        Assert.Equal(StorageRelocationState.Completed, moved.State);
        ManualImportCatalogSnapshot catalog = Assert.IsType<ManualImportCatalogSnapshot>(host.ReadManualImportCatalog());
        ManualImportBatch current = Assert.Single(catalog.Batches);
        Assert.Equal(destination, Path.GetDirectoryName(current.Directory));
        Assert.Equal(destinationVolume, current.TargetVolume);
        string relocated = Path.Combine(current.Directory, name);
        Assert.Equal(content, await File.ReadAllBytesAsync(relocated));

        var (entries, _) = await ManualImportMediaProjection.EntriesAsync(catalog, MediaAssetReader.OpenAsync);
        await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(Assert.Single(entries)));
        Assert.False(File.Exists(relocated));
        Assert.Equal(content, await File.ReadAllBytesAsync(asset.Path));
        LegacyTrashEntry parked = Assert.Single(await host.ReadLegacyTrashAsync());
        Assert.Equal(relocated, parked.OriginalPath);
        await host.RestoreLegacyTrashAsync(parked);
        Assert.Equal(content, await File.ReadAllBytesAsync(relocated));
        Assert.Empty(await host.ReadLegacyTrashAsync());
    }

    [Fact]
    public async Task ExistingImportIsParkedAndRestoredAtItsOwnPathAcrossSessionRestart()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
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
