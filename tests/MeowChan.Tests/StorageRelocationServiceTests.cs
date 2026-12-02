using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

[Collection(StorageRelocationRootCollection.Name)]
public sealed class StorageRelocationServiceTests
{
    private static readonly ResourceId First = new("stub", "g", "123");
    private static readonly ResourceId Second = new("stub", "g", "456");
    private static readonly byte[] Bytes = [21, 33, 89, 144];

    [Fact]
    public async Task SelectedArchiveAndCompletedWorkSwitchBeforeSeparateSourceRelease()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string first = await f.SeedAsync(First);
        string second = await f.SeedAsync(Second);
        string foreign = Path.Combine(Path.GetDirectoryName(first)!, "notes.txt");
        File.WriteAllText(foreign, "keep");
        f.PutWork(First, first, MediaWorkStatus.Succeeded);
        StorageRelocationRequest request = f.Select(First);
        StorageRelocationPreview preview = await f.Service.PreviewAsync(request);
        Assert.True(preview.CanStart);
        Assert.Equal(First, Assert.Single(Assert.Single(preview.Candidates).Threads));
        Assert.Contains(preview.Findings, issue => issue.Code == StorageRelocationIssueCode.UnmanagedEntries);
        Assert.Empty(Directory.GetFileSystemEntries(f.Target));
        Assert.False(File.Exists(Path.Combine(f.Profile, StorageRelocationJournal.FileName)));

        f.CurrentRoot = f.Target;
        StorageRelocationStatus copied = await f.Service.StartAsync(request);
        Assert.Equal(StorageRelocationState.Completed, copied.State);
        Assert.True(copied.CopiedBytes > Bytes.Length);
        Assert.Equal(copied.CopiedBytes, copied.SwitchedBytes);
        Assert.Equal(copied.SwitchedBytes, copied.ProtectedBytes);
        Assert.Equal(0, copied.ReleasedBytes);
        Assert.True(File.Exists(first));
        Assert.Equal(Path.GetDirectoryName(second), await f.DirectoryOfAsync(Second));

        string moved = Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(first));
        Assert.Equal(Bytes, File.ReadAllBytes(moved));
        Assert.Equal(moved, Assert.Single(f.Work.LoadMedia(Url(First), 1)).DestinationPath);
        Assert.Equal(moved, await f.PlannedPathOfAsync(First));
        // A watch restored with its original directory must not resurrect the old archive reference.
        await f.RegisterAsync(First, Path.GetDirectoryName(first)!);
        Assert.Equal(Path.GetDirectoryName(moved), await f.DirectoryOfAsync(First));

        StorageRelocationStatus released = await f.Service.ReleaseSourcesAsync();
        Assert.True(released.ReleaseRequested);
        Assert.Equal(copied.SwitchedBytes, released.ReleasedBytes);
        Assert.Equal(0, released.ProtectedBytes);
        Assert.False(File.Exists(first));
        Assert.Equal(Bytes, File.ReadAllBytes(moved));
        Assert.Equal(Bytes, File.ReadAllBytes(second));
        Assert.Equal("keep", File.ReadAllText(foreign));
    }

    [Fact]
    public async Task SharedDirectoryKeepsUnselectedArchiveReadableAndProtectsSource()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        await f.RegisterAsync(Second, Path.GetDirectoryName(source)!);
        f.CurrentRoot = f.Target;
        StorageRelocationStatus copied = await f.Service.StartAsync(f.Select(First));
        Assert.Equal(StorageRelocationState.Completed, copied.State);
        Assert.Contains(copied.Findings, issue => issue.Code == StorageRelocationIssueCode.SharedDirectory);
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(Second));
        Assert.NotEqual(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));

        StorageRelocationStatus result = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, result.ReleasedBytes);
        Assert.Equal(result.SwitchedBytes, result.ProtectedBytes);
        Assert.Contains(result.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource);
        Assert.Equal(Bytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task LinkedSourceCannotBeCopiedAndLinkedUnselectedOwnerProtectsPhysicalSource()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        string alias = Path.Combine(temp.Path, "linked-owner");
        try { Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(source)!); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }
        await f.RegisterAsync(Second, alias);

        StorageRelocationPreview linked = await f.Service.PreviewAsync(f.Select(Second));
        Assert.False(linked.CanStart);
        Assert.Contains(linked.Findings, issue => issue.Code == StorageRelocationIssueCode.UnsafePath);
        Assert.Empty(Directory.GetFileSystemEntries(f.Target));

        f.CurrentRoot = f.Target;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.StartAsync(f.Select(First))).State);
        var release = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, release.ReleasedBytes);
        Assert.Contains(release.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource);
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(alias, Path.GetFileName(source))));
    }

    [Fact]
    public async Task FullRelocationSwitchesInactiveArchivesAndExplicitBooruLinks()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string archive = await f.SeedAsync(First);
        var original = await f.CommitAsync(Second, "original.bin");
        f.Booru.UpsertPost(new("danbooru", "456", BooruPostClaimPresence.None), DateTimeOffset.UtcNow);
        f.Booru.LinkLocalAsset("danbooru", "456", original.AssetId!, original.Path);
        f.CurrentRoot = f.Target;

        StorageRelocationStatus result = await f.Service.StartAsync(new(f.Target, StorageRelocationScope.AllManaged,
            IncludeBooru: true, PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Completed, result.State);
        Assert.True(result.SwitchedBytes > 0);
        Assert.NotEqual(Path.GetDirectoryName(archive), await f.DirectoryOfAsync(First));
        BooruPostRecord linked = Assert.Single(f.Booru.Read().Posts);
        Assert.Equal(original.AssetId, linked.LocalAssetId);
        Assert.NotEqual(original.Path, linked.LocalPath);
        Assert.Equal(Bytes, File.ReadAllBytes(linked.LocalPath!));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(linked.LocalPath!)!);
        Assert.Equal(linked.LocalPath, manifest.FindById(linked.LocalAssetId!)!.Path);

        var released = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(result.SwitchedBytes, released.ReleasedBytes);
        Assert.False(File.Exists(archive));
        Assert.False(File.Exists(original.Path));
    }

    [Fact]
    public async Task FullRelocationSwitchesManualImportAndKeepsItsRecoveryCopy()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        Guid batchId = Guid.NewGuid(), itemId = Guid.NewGuid();
        string source = ManualImportIdentity.BatchDirectory(f.Source, batchId);
        string name = ManualImportIdentity.RequestedFileName(itemId, ".pdf");
        MediaCommitResult asset = await f.CommitAtAsync(First, Path.Combine(source, name), ManualImportIdentity.MediaIdentifier(itemId));
        f.PutImport(new(batchId, "Fixture import", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            ManualImportBatchState.Completed, source, null, true, false, [], true, [
                new(itemId, ManualImportItemState.Committed, asset.Sha256.ToLowerInvariant(), asset.Length,
                    "fixture.pdf", SavedMediaKind.Other, ".pdf", asset.AssetId)
            ]));

        f.CurrentRoot = f.Target;
        StorageRelocationStatus result = await f.Service.StartAsync(new(f.Target, StorageRelocationScope.AllManaged,
            PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Completed, result.State);
        ManualImportBatch batch = Assert.Single(f.Imports.Read().Batches);
        Assert.NotEqual(source, batch.Directory);
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(batch.Directory, name)));
        StorageRelocationStatus release = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, release.ReleasedBytes);
        Assert.Contains(release.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource);
        Assert.True(File.Exists(asset.Path));
    }

    [Fact]
    public async Task PendingRetryKeepsOriginalBindingThenJoinsConfirmedMoveAfterRestart()
    {
        using TempDirectory temp = new();
        string first;
        string originalDirectory;
        long firstSwitched;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            _ = await f.SeedAsync(First);
            first = await f.SeedAsync(Second);
            originalDirectory = Path.GetDirectoryName(first)!;
            f.PutWork(Second, first, MediaWorkStatus.Waiting);
            f.CurrentRoot = f.Target;
            StorageRelocationStatus result = await f.Service.StartAsync(f.Select(First, Second));
            Assert.Equal(StorageRelocationState.WaitingForTransfers, result.State);
            firstSwitched = result.SwitchedBytes;
            Assert.True(firstSwitched > 0);
            Assert.Equal(originalDirectory, await f.DirectoryOfAsync(Second));
            Assert.Equal(first, Assert.Single(f.Work.LoadMedia(Url(Second), 1)).DestinationPath);
            Assert.Equal(StorageRelocationState.Paused, (await f.Service.PauseAsync()).State);
        }

        await using (Fixture f = await Fixture.OpenAsync(temp.Path, configuredTarget: true))
        {
            Assert.Equal(StorageRelocationState.Paused, (await f.Service.GetStatusAsync())!.State);
            Assert.Equal(originalDirectory, await f.DirectoryOfAsync(Second));
            MediaCommitResult late = await f.CommitAsync(Second, "late.bin", "42");
            MediaWork retry = Assert.Single(f.Work.LoadMedia(Url(Second), 1));
            Assert.True(f.Work.CommitMedia(retry with { Status = MediaWorkStatus.Succeeded, DueAt = null }));
            StorageRelocationStatus result = await f.Service.ResumeAsync();
            Assert.Equal(StorageRelocationState.Completed, result.State);
            Assert.True(result.SwitchedBytes > firstSwitched);
            string directory = await f.DirectoryOfAsync(Second);
            Assert.NotEqual(originalDirectory, directory);
            Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(directory, Path.GetFileName(late.Path))));
            Assert.True(File.Exists(first));
        }
    }

    [Fact]
    public async Task ForeignTargetCollisionAndPreSwitchCancellationNeverChangeArchiveLinks()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        string? blocked = null;
        f.Service.BeforePublishForTests = path =>
        {
            blocked = Directory.CreateDirectory(path).FullName;
            File.WriteAllText(Path.Combine(path, "foreign"), "untouched");
        };
        StorageRelocationStatus collision = await f.Service.StartAsync(f.Select(First));
        Assert.Equal(StorageRelocationState.Blocked, collision.State);
        Assert.Contains(collision.Findings, issue => issue.Code == StorageRelocationIssueCode.Collision);
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(blocked!, "foreign")));
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.True(File.Exists(source));
        Directory.Move(blocked!, Path.Combine(temp.Path, "foreign-preserved"));

        using CancellationTokenSource cancellation = new();
        f.Service.BeforePublishForTests = _ => cancellation.Cancel();
        StorageRelocationStatus paused = await f.Service.ResumeAsync(cancellation.Token);
        Assert.Equal(StorageRelocationState.Paused, paused.State);
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.Equal(0, paused.SwitchedBytes);
        f.Service.BeforePublishForTests = null;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.ResumeAsync()).State);
    }

    [Fact]
    public async Task RestartFinishesDurableSwitchAndNeverImplicitlyReleases()
    {
        using TempDirectory temp = new();
        string source;
        Guid operation;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            source = await f.SeedAsync(First);
            f.CurrentRoot = f.Target;
            f.Service.AfterSwitchMarkerForTests = () => throw new IOException("fixture interruption after switch marker");
            StorageRelocationStatus status = await f.Service.StartAsync(f.Select(First));
            operation = status.OperationId;
            Assert.Equal(StorageRelocationState.Blocked, status.State);
            Assert.True(status.CopiedBytes > 0);
            Assert.Equal(0, status.SwitchedBytes);
            Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        }

        await using (Fixture f = await Fixture.OpenAsync(temp.Path, configuredTarget: true))
        {
            Assert.NotEqual(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
            StorageRelocationStatus resumed = await f.Service.ResumeAsync();
            Assert.Equal(operation, resumed.OperationId);
            Assert.Equal(StorageRelocationState.Completed, resumed.State);
            Assert.Equal(resumed.CopiedBytes, resumed.SwitchedBytes);
            Assert.False(resumed.ReleaseRequested);
            Assert.True(File.Exists(source));
            Assert.Single(Directory.GetDirectories(f.Target));
        }
    }

    [Fact]
    public async Task ChangedDeviceAndSameLengthDamagedTargetProtectOriginal()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        await f.Service.StartAsync(f.Select(First));
        string detached = Path.Combine(temp.Path, "detached");
        Directory.Move(f.Target, detached);
        Directory.CreateDirectory(f.Target);
        StorageRelocationStatus changedDevice = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, changedDevice.ReleasedBytes);
        Assert.True(File.Exists(source));
        Directory.Delete(f.Target);
        Directory.Move(detached, f.Target);

        string target = Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(source));
        File.WriteAllBytes(target, [144, 89, 33, 21]);
        StorageRelocationStatus changedBytes = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, changedBytes.ReleasedBytes);
        Assert.Contains(changedBytes.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource);
        Assert.Equal(Bytes, File.ReadAllBytes(source));

        File.WriteAllBytes(target, Bytes);
        Assert.True((await f.Service.ReleaseSourcesAsync()).ReleasedBytes > 0);
        Assert.False(File.Exists(source));
    }

    [Fact]
    public async Task UnsafeOverlapAndInsufficientSpaceBlockBeforeAnyPublication()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        string nested = Directory.CreateDirectory(Path.Combine(f.Source, "nested")).FullName;
        StorageRelocationPreview overlap = await f.Service.PreviewAsync(f.Select(First) with { DestinationRoot = nested });
        Assert.False(overlap.CanStart);
        Assert.Contains(overlap.Findings, issue => issue.Code == StorageRelocationIssueCode.UnsafePath);
        Assert.Empty(Directory.GetFileSystemEntries(nested));

        f.FreeBytes = 2;
        StorageRelocationPreview space = await f.Service.PreviewAsync(f.Select(First));
        Assert.False(space.CanStart);
        Assert.Contains(space.Findings, issue => issue.Code == StorageRelocationIssueCode.InsufficientSpace);
        f.CurrentRoot = f.Target;
        StorageRelocationStatus blocked = await f.Service.StartAsync(f.Select(First));
        Assert.Equal(StorageRelocationState.Blocked, blocked.State);
        Assert.Empty(Directory.GetFileSystemEntries(f.Target));
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
    }

    private static string Url(ResourceId id) => $"https://stub.test/{id.Board}/thread/{id.Thread}";

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ProfileLease _lease;
        private readonly ArchiveCatalog _archive;
        private readonly StubImageBoard _provider = new();
        private readonly DownloadQueue _queue = new(1, 0);
        internal WorkStateStore Work { get; }
        internal BooruCatalogStore Booru { get; }
        internal ManualImportCatalogStore Imports { get; }
        internal StorageRelocationService Service { get; }
        internal string Profile => _lease.ProfileDirectory;
        internal string Source { get; }
        internal string Target { get; }
        internal string CurrentRoot { get; set; }
        internal long FreeBytes { get; set; } = 1L << 30;

        private Fixture(ProfileLease lease, ArchiveCatalog archive, string root, bool configuredTarget)
        {
            _lease = lease;
            _archive = archive;
            Source = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
            Target = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            CurrentRoot = configuredTarget ? Target : Source;
            Work = new(lease.ProfileDirectory, lease);
            Booru = new(lease.ProfileDirectory, lease);
            Imports = new(lease.ProfileDirectory, lease);
            Service = new(lease, archive, Work, Booru, Imports, _queue, () => CurrentRoot, () => 0, _ => FreeBytes);
        }

        internal static async Task<Fixture> OpenAsync(string root, bool configuredTarget = false)
        {
            string profile = Path.Combine(root, "profile");
            ProfileLease lease = ProfileLease.Acquire(profile);
            ArchiveCatalog? archive = null;
            Fixture? fixture = null;
            try
            {
                archive = await ArchiveCatalog.OpenAsync(profile, lease);
                fixture = new Fixture(lease, archive, root, configuredTarget);
                using (ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter())
                    await fixture.Service.RecoverAtStartupAsync(startup, CancellationToken.None);
                lease.Admission.CompleteStartup();
                return fixture;
            }
            catch
            {
                if (fixture != null) await fixture.DisposeAsync();
                else
                {
                    if (archive != null) await archive.DisposeAsync();
                    lease.Dispose();
                }
                throw;
            }
        }

        internal StorageRelocationRequest Select(params ResourceId[] threads) =>
            new(Target, StorageRelocationScope.SelectedThreads, threads, PreviousRoot: Source);

        internal async Task<string> SeedAsync(ResourceId id)
        {
            MediaCommitResult media = await CommitAsync(id, "image.bin");
            string directory = Path.GetDirectoryName(media.Path)!;
            await _archive.CaptureAsync(new(id, Url(id), id.Thread!, ThreadSourceState.Archived, DateTimeOffset.UtcNow,
                directory, [new CapturedPost(id.Thread!, 0, PostFieldPresence.Attachments,
                    Attachments: [new CapturedAttachment(0, "41", Url: "https://stub.test/image.bin", PlannedPath: media.Path)])]));
            return media.Path;
        }

        internal Task<MediaCommitResult> CommitAsync(ResourceId id, string name, string mediaId = "41") =>
            CommitAtAsync(id, Path.Combine(StorageLayout.GetThreadDirectory(Source, id.Source, id.Board, id.Thread!), name), mediaId);

        internal async Task<MediaCommitResult> CommitAtAsync(ResourceId id, string path, string mediaId)
        {
            IThread thread = _provider.GetThread(new Uri(Url(id)));
            DownloadItem item = new(new Uri("https://stub.test/image.bin"), path, _provider, thread, mediaId,
                expectedSize: Bytes.Length);
            using MemoryStream payload = new(Bytes, writable: false);
            return await new MediaStore().CommitAsync(item, payload, CancellationToken.None);
        }

        internal void PutImport(ManualImportBatch batch)
        {
            using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
            Imports.PutBatchAdmitted(batch, Imports.Read().Revision, admission);
        }

        internal void PutWork(ResourceId id, string path, MediaWorkStatus status)
        {
            string url = Url(id);
            Work.CommitIntent(new() { Url = url, OutputRoot = Source, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
            Assert.True(Work.CommitMedia(new()
            {
                ResourceUrl = url, Generation = 1, DestinationPath = path, MediaIdentifier = "41", Status = status,
                DueAt = status == MediaWorkStatus.Waiting ? DateTimeOffset.UtcNow.AddMinutes(1) : null,
                DownloadUrl = "https://stub.test/image.bin"
            }));
        }

        internal Task RegisterAsync(ResourceId id, string directory) =>
            _archive.RegisterThreadAsync(new(id, Url(id), id.Thread!, directory, true));

        internal async Task<string> DirectoryOfAsync(ResourceId thread)
        {
            await using ArchiveReader reader = await ArchiveReader.OpenAsync(Profile);
            return Assert.Single(await reader.GetMediaDirectoriesAsync(thread));
        }

        internal async Task<string?> PlannedPathOfAsync(ResourceId thread)
        {
            await using ArchiveReader reader = await ArchiveReader.OpenAsync(Profile);
            ArchivedThreadView? view = await reader.ReadThreadAsync(thread);
            return Assert.Single(Assert.Single(view!.Posts).Attachments!).PlannedPath;
        }

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            await _queue.StopAllAsync();
            _provider.Dispose();
            await _archive.DisposeAsync();
            _lease.Dispose();
        }
    }
}
