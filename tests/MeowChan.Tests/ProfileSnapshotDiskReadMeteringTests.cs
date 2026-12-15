using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

[CollectionDefinition("Profile disk read totals", DisableParallelization = true)]
public sealed class ProfileDiskReadTotalsCollection { }

[Collection("Profile disk read totals")]
public sealed class ProfileSnapshotDiskReadMeteringTests
{
    [Fact]
    public async Task ProfileCopyChargesExactlyOneSourceReadAndOneReadBackToTheBudget()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Path, "source.bin");
        string destination = Path.Combine(temp.Path, "copy.bin");
        byte[] payload = new byte[64 * 1024 + 3];
        new Random(102).NextBytes(payload);
        await File.WriteAllBytesAsync(source, payload);

        using CancellationTokenSource stop = new(TestWait.Timeout);
        BudgetTime clock = new();
        using var scope = IntegrityReadMeter.Measure(new BandwidthLimiter(1024 * 1024, clock));
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        ProfileCopyOperation operation = new(null, null, stop.Token);
        Task<string> copy = Task.Run(() => operation.Copy(source, destination, payload.LongLength), stop.Token);

        int waits = 0;
        while (!copy.IsCompleted)
        {
            await TestWait.UntilAsync(() => clock.TimerCount > waits || copy.IsCompleted);
            if (copy.IsCompleted) break;
            waits = clock.TimerCount;
            Assert.False(copy.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), await copy);
        Assert.True(waits >= 2); // Both the copy and the destination read-back must wait on the budget.
        Assert.Equal(2 * payload.LongLength, Volatile.Read(ref local.DiskRead) - before);
        Assert.Equal(2 * payload.LongLength, scope.Bytes);
    }

    [Fact]
    public void BomProbeCountsOnlyTheBytesActuallyReadBeforeRewinding()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "profile.json");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']);
        using FileStream file = RegularProfileFile.OpenRead(path);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);

        Assert.True(ProfileManifest.HasUtf8Bom(file));

        Assert.Equal(0L, file.Position);
        Assert.Equal(3L, Volatile.Read(ref local.DiskRead) - before);
    }

    [Fact]
    public void ProfileSnapshotCaptureReadVerifyAndRestoreCountDiskReads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string backup = Path.Combine(temp.Path, "backups", "snap1");
        string downloads = Path.Combine(temp.Path, "downloads");
        string restored = Path.Combine(temp.Path, "restored");
        Directory.CreateDirectory(profile);
        byte[] payload = new byte[256 * 1024];
        new Random(101).NextBytes(payload);
        File.WriteAllBytes(Path.Combine(profile, "blob.dat"), payload);

        using ProfileLease lease = ProfileLease.Acquire(profile);
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        long beforeCapture = Volatile.Read(ref local.DiskRead);
        ProfileSnapshot snapshot;
        using (IntegrityReadMeter.Scope captureScope = IntegrityReadMeter.Measure())
        {
            snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, downloads, _ => long.MaxValue, default);
            // Copy read + destination read-back hash + source verification read.
            Assert.True(captureScope.Bytes >= payload.Length * 3L);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeCapture >= payload.Length * 3L);

        snapshot.Write(backup);
        long snapshotFileBytes = new FileInfo(Path.Combine(backup, ProfileSnapshot.FileName)).Length;
        long beforeRead = Volatile.Read(ref local.DiskRead);
        ProfileSnapshot loaded = ProfileSnapshot.Read(backup);
        Assert.Equal(snapshot.Version, loaded.Version);
        Assert.Equal(snapshotFileBytes, Volatile.Read(ref local.DiskRead) - beforeRead);

        long beforeVerify = Volatile.Read(ref local.DiskRead);
        using (IntegrityReadMeter.Scope verifyScope = IntegrityReadMeter.Measure())
        {
            loaded.VerifyData(backup);
            Assert.True(verifyScope.Bytes >= payload.Length);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeVerify >= payload.Length);

        long beforeRestore = Volatile.Read(ref local.DiskRead);
        loaded.Restore(backup, restored, availableBytes: _ => long.MaxValue);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeRestore >= payload.Length * 2L);
    }

    [Fact]
    public async Task ProfileManifestAndArchivePersistenceStoresCountDiskReads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        Directory.CreateDirectory(profile);
        string padding = new(' ', 16 * 1024);

        string searchesJson = "{\"schemaVersion\":1,\"revision\":1,\"searches\":[]" + padding + "}";
        string filtersJson = "{\"schemaVersion\":1,\"revision\":1,\"hiddenPostsAction\":\"stub\",\"rules\":[],\"hiddenPosts\":[]" + padding + "}";
        string groupsJson = "{\"schemaVersion\":1,\"revision\":1,\"groups\":[]" + padding + "}";
        string bookmarksJson = "{\"schemaVersion\":1,\"revision\":1,\"bookmarks\":[]" + padding + "}";
        string registryJson = "{\"schemaVersion\":1,\"profiles\":[]" + padding + "}";
        string booruJson = "{\"schemaVersion\":1,\"posts\":[],\"watchers\":[]" + padding + "}";

        File.WriteAllText(Path.Combine(profile, "archive-searches.json"), searchesJson);
        File.WriteAllText(Path.Combine(profile, "post-filters.json"), filtersJson);
        File.WriteAllText(Path.Combine(profile, "reader-groups.json"), groupsJson);
        File.WriteAllText(Path.Combine(profile, "post-bookmarks.json"), bookmarksJson);
        File.WriteAllText(Path.Combine(profile, "booru-catalog.json"), booruJson);
        string registryPath = Path.Combine(temp.Path, "profiles.json");
        File.WriteAllText(registryPath, registryJson);

        using ProfileLease lease = ProfileLease.Acquire(profile);
        ProfileManifest created = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        created.Write(profile);
        long manifestBytes = new FileInfo(Path.Combine(profile, ProfileManifest.FileName)).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        long before = Volatile.Read(ref local.DiskRead);
        Assert.NotNull(ProfileManifest.Read(profile));
        Assert.Equal(manifestBytes, Volatile.Read(ref local.DiskRead) - before);

        before = Volatile.Read(ref local.DiskRead);
        Dictionary<string, ProfilePartFormat> parts = ProfileManifest.Inspect(profile);
        Assert.Contains("booru-catalog.json", parts.Keys);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= booruJson.Length + searchesJson.Length);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Equal(SavedSearchStoreState.Ready, new SavedArchiveSearchStore(profile, lease).Load().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= searchesJson.Length);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Equal(PostFilterStoreState.Ready, new PostFilterStore(profile, lease).Load().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= filtersJson.Length);

        before = Volatile.Read(ref local.DiskRead);
        ReaderGroupsLoadResult groups = await new ReaderGroupStore(profile, lease).LoadAsync();
        Assert.Equal(ReaderGroupsLoadState.Ready, groups.State);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= groupsJson.Length);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Equal(1L, new PostBookmarkStore(profile, lease).Read().Revision);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= bookmarksJson.Length);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Equal(ProfileRegistryState.Valid, new ProfileRegistry(registryPath).Read().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= registryJson.Length);

        ProfileInstanceIdentity createdIdentity = ProfileInstanceIdentity.ReadOrCreate(lease);
        long identityBytes = new FileInfo(Path.Combine(profile, ProfileInstanceIdentity.FileName)).Length;
        before = Volatile.Read(ref local.DiskRead);
        Assert.Equal(createdIdentity.Id, ProfileInstanceIdentity.TryRead(profile)?.Id);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= identityBytes);
    }
}
