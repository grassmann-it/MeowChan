using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

public sealed class MediaInventorySweepTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Period = TimeSpan.FromHours(72);

    [Fact]
    public async Task PassSharesCurrentAndLegacyManifestPathsAndReloadsAfterReplacement()
    {
        using TempDirectory temp = new();
        var ct = CancellationToken.None;
        var item = await SeedAsync(temp.Path);
        var paths = new MediaInventorySweep.ManifestPaths();
        var first = await paths.ReadAsync(temp.Path, ct);
        Assert.NotNull(first.FindById(item.AssetId));
        Assert.Same(first, await paths.ReadAsync(temp.Path, ct));

        string current = Path.Combine(temp.Path, MediaStore.ManifestFileName);
        string legacyPath = Path.Combine(temp.Path, MediaStore.LegacyManifestFileName);
        File.Move(current, legacyPath);
        var legacy = await paths.ReadAsync(temp.Path, ct);
        Assert.NotSame(first, legacy);
        Assert.Same(legacy, await paths.ReadAsync(temp.Path, ct));
        Assert.NotNull(legacy.FindById(item.AssetId));

        var legacyReplacement = await SeedAsync(temp.Path, "legacy-replacement");
        File.Move(current, legacyPath, overwrite: true);
        var updatedLegacy = await paths.ReadAsync(temp.Path, ct);
        Assert.NotSame(legacy, updatedLegacy);
        Assert.Null(updatedLegacy.FindById(item.AssetId));
        Assert.NotNull(updatedLegacy.FindById(legacyReplacement.AssetId));

        var replaced = await SeedAsync(temp.Path, "replacement");
        var next = await paths.ReadAsync(temp.Path, ct);
        Assert.Null(next.FindById(item.AssetId));
        Assert.Null(next.FindById(legacyReplacement.AssetId));
        Assert.NotNull(next.FindById(replaced.AssetId));
    }

    [Fact]
    public async Task ArchiveCursorReadsThreeSlicesOnceAndRejectsAnExchangedManifest()
    {
        using TempDirectory temp = new();
        string directory = temp.Path;
        var item = await SeedAsync(directory);
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
        JsonObject entries = document["Entries"]!.AsObject();
        for (int i = 0; i < 32; i++)
        {
            string name = $"extra-{i:D2}.png";
            JsonNode entry = entries[item.Name!]!.DeepClone();
            entry["FileName"] = name;
            entries[name] = entry;
        }
        string json = document.ToJsonString();
        await File.WriteAllTextAsync(manifest, json);

        var cursor = new MediaInventorySweep.ArchiveDirectoryCursor();
        var (first, _) = await ReadAsync();
        Assert.Equal(16, first.Manifest.GetPage(0, 16).Count);
        var (second, changed) = await ReadAsync();
        Assert.False(changed);
        Assert.Same(first, second);
        Assert.Equal(16, second.Manifest.GetPage(16, 16).Count);
        var (third, _) = await ReadAsync();
        Assert.Same(first, third);
        Assert.Single(third.Manifest.GetPage(32, 16));
        Assert.Equal(1L, cursor.Reads);

        string replacement = manifest + ".replacement";
        await File.WriteAllTextAsync(replacement, json.Replace("\"123\"", "\"456\"", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(manifest));
        File.Move(replacement, manifest, overwrite: true);
        var (updated, replaced) = await ReadAsync();
        Assert.True(replaced);
        Assert.NotSame(first, updated);
        Assert.Null(updated.Manifest.FindById(item.AssetId));
        Assert.All(updated.Manifest.GetPage(), entry => Assert.Equal("456", entry.MediaIdentifier));
        Assert.Equal(2L, cursor.Reads);

        var (uncached, _) = await ReadAsync(limitKiB: 1);
        Assert.NotSame(updated, uncached);
        Assert.NotSame(uncached, (await ReadAsync(limitKiB: 1)).View);
        Assert.Equal(4L, cursor.Reads);
        var (retained, _) = await ReadAsync();
        cursor.Clear();
        Assert.NotSame(retained, (await ReadAsync()).View);

        Task<(MediaInventorySweep.ArchiveDirectoryView View, bool Changed)> ReadAsync(int limitKiB = 4096) =>
            cursor.ReadAsync(directory, ProfileDirectoryIdentity.Capture(directory), limitKiB, CancellationToken.None);
    }

    [Fact]
    public async Task ArchiveCursorStillChecksAnExchangedOriginalAgainstTheFreshManifest()
    {
        using TempDirectory temp = new();
        var item = await SeedAsync(temp.Path);
        var identity = ProfileDirectoryIdentity.Capture(temp.Path);
        var cursor = new MediaInventorySweep.ArchiveDirectoryCursor();
        var (view, _) = await cursor.ReadAsync(temp.Path, identity, 4096, CancellationToken.None);
        List<string> warnings = [];
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => warnings.Add(reason));
        Assert.False(await ObserveAsync(Now));

        string replaced = item.Path! + ".replacement";
        await File.WriteAllBytesAsync(replaced, [4, 3, 2, 1]);
        File.SetLastWriteTimeUtc(replaced, File.GetLastWriteTimeUtc(item.Path!));
        File.Move(replaced, item.Path!, overwrite: true);
        Assert.Same(view, (await cursor.ReadAsync(temp.Path, identity, 4096, CancellationToken.None)).View);
        Assert.True(await ObserveAsync(Now + Period));
        Assert.Contains("checksum", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Equal(1L, sweep.ManifestReads);
        Assert.Equal(1L, cursor.Reads);

        Task<bool> ObserveAsync(DateTimeOffset now) => sweep.ObserveAsync(item, () => true, () => false,
            true, Period, now, CancellationToken.None, view);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InventoryManifestCacheMissWaitsForBudgetButCacheHitDoesNot(bool legacy)
    {
        using TempDirectory temp = new();
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        MediaInventorySweep.Original item = await SeedAsync(temp.Path);
        string manifest = Path.Combine(temp.Path, MediaStore.ManifestFileName);
        if (legacy)
        {
            string legacyPath = Path.Combine(temp.Path, MediaStore.LegacyManifestFileName);
            File.Move(manifest, legacyPath);
            manifest = legacyPath;
        }
        await File.AppendAllTextAsync(manifest, new string(' ', 512 * 1024), stop.Token);
        long length = new FileInfo(manifest).Length;

        var clock = new BudgetWaitClock();
        var paths = new MediaInventorySweep.ManifestPaths();
        using var reads = IntegrityReadMeter.Measure(new BandwidthLimiter(1024 * 1024 / 60, clock));
        Task<MediaAssetSnapshot> pending = paths.ReadAsync(temp.Path, stop.Token);
        try
        {
            Assert.Same(clock.FirstWait.Task, await Task.WhenAny(pending, clock.FirstWait.Task).WaitAsync(stop.Token));
            Assert.False(pending.IsCompleted);
            Assert.InRange(reads.Bytes, 1, length - 1);
            while (!pending.IsCompleted)
            {
                stop.Token.ThrowIfCancellationRequested();
                clock.Advance(TimeSpan.FromMinutes(1));
                await Task.WhenAny(pending, Task.Delay(5, stop.Token));
            }

            var snapshot = await pending;
            Assert.NotNull(snapshot.FindById(item.AssetId));
            Assert.Equal(length, reads.Bytes);
            Assert.Same(snapshot, await paths.ReadAsync(temp.Path, stop.Token).WaitAsync(stop.Token));
            Assert.Equal(length, reads.Bytes);
            Assert.Equal(1L, paths.Reads);
        }
        finally
        {
            stop.Cancel();
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Fact]
    public async Task ReceiptlessLinkedOriginalBaselinesBeforeAnyByteCheckAndDetectsChangeWhileOffline()
    {
        using TempDirectory temp = new();
        var item = await SeedAsync(temp.Path);
        List<string> warnings = new();
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => warnings.Add(reason));
        var ct = CancellationToken.None;
        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now + Period - TimeSpan.FromHours(6), ct));

        byte[] changed = [4, 3, 2, 1];
        await File.WriteAllBytesAsync(item.Path!, changed, ct);
        File.SetLastWriteTimeUtc(item.Path!, Now.UtcDateTime);
        Assert.False(await sweep.ObserveAsync(item, () => false, () => false, true, Period, Now + Period, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, false, Period, Now + Period, ct));
        Assert.Empty(warnings);
        Assert.True(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now + Period, ct));
        Assert.Single(warnings);
        Assert.Equal(changed, await File.ReadAllBytesAsync(item.Path!, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now + Period, ct));
    }

    [Fact]
    public async Task ReceiptIsAlreadyABaselineAndNoDurableEvidenceIsRenewed()
    {
        using TempDirectory temp = new();
        var item = await SeedAsync(temp.Path);
        var ct = CancellationToken.None;
        string manifest = Path.Combine(item.Directory, MediaStore.ManifestFileName);
        var stamp = new VerifiedOriginalStamp(item.Path!, RegularProfileFile.TryGetIdentity(item.Path!)!.Value,
            RegularProfileFile.TryGetIdentity(manifest)!.Value, item.AssetId);
        item = item with { Path = null, Receipt = stamp };
        File.Delete(stamp.OriginalPath);
        byte[] before = await File.ReadAllBytesAsync(manifest, ct);
        List<string> warnings = new();
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => warnings.Add(reason));
        Assert.True(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now, ct));
        Assert.Contains("missing", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.False(File.Exists(stamp.OriginalPath));
        Assert.Equal(before, await File.ReadAllBytesAsync(manifest, ct));
    }

    [Fact]
    public async Task ManifestRewriteAloneDoesNotRehashAnInactiveOriginal()
    {
        using TempDirectory temp = new();
        var item = await SeedAsync(temp.Path);
        string manifest = Path.Combine(item.Directory, MediaStore.ManifestFileName);
        var stamp = new VerifiedOriginalStamp(item.Path!, RegularProfileFile.TryGetIdentity(item.Path!)!.Value,
            RegularProfileFile.TryGetIdentity(manifest)!.Value, item.AssetId);
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => Assert.Fail(reason));
        await File.AppendAllTextAsync(manifest, "\n");
        Assert.False(await sweep.ObserveAsync(item with { Receipt = stamp }, () => true, () => false,
            true, Period, Now, CancellationToken.None));
    }

    [Fact]
    public async Task PeriodicByteSlotRequiresPermissionAndCancellationIsObserved()
    {
        using TempDirectory temp = new();
        // Booru links identify the asset and its actual path, not the requested filename.
        var item = (await SeedAsync(temp.Path)) with { Name = null };
        var ct = CancellationToken.None;
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => Assert.Fail(reason));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now + Period, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now + Period, ct));
        DateTimeOffset nextSample = Now + Period + TimeSpan.FromHours(6);
        Assert.True(await sweep.ObserveAsync(item, () => true, () => true, true, Period, nextSample, ct));
        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, nextSample, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sweep.ObserveAsync(item, () => true,
            () => true, true, Period, Now, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData("ceiling")]
    [InlineData("blacklist")]
    [InlineData("pending")]
    [InlineData("none")]
    public async Task ChangedBooruOriginalRequiresCurrentContentPermissionEvenWithoutPeriodicPermission(string restriction)
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(temp.Path, lease);
        BooruContentProfileStore rules = new(lease);
        const string source = "danbooru", id = "123";
        var ct = CancellationToken.None;
        var original = await SeedAsync(temp.Path, BooruMediaKey.Original(BooruPostKey.FromLegacy(source, id)).StorageId);
        catalog.UpsertPost(new(source, id, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e", Tags: [new("blocked_tag", BooruPostClaimTagCategory.General)]), Now, ct);
        var post = catalog.LinkLocalAsset(source, id, original.AssetId, original.Path, ct);
        SetRules(BooruPostClaimRating.Explicit);
        List<string> warningPaths = new();
        var sweep = new MediaInventorySweep(temp.Path, (path, _) => warningPaths.Add(path));
        File.SetLastWriteTimeUtc(original.Path!, (Now - Period).UtcDateTime);
        Assert.False(await ObserveAsync(Now)); // Establish the sample while the post is visible.

        if (restriction == "pending") catalog.MarkContentUnconfirmed(post.Identity, BooruPostClaimPresence.Rating);
        if (restriction == "ceiling") SetRules(BooruPostClaimRating.General);
        if (restriction == "blacklist") SetRules(BooruPostClaimRating.Explicit, "blocked_tag");
        byte[] changed = [4, 3, 2, 1];
        await File.WriteAllBytesAsync(original.Path!, changed, ct);
        File.SetLastWriteTimeUtc(original.Path!, Now.UtcDateTime);
        if (restriction == "none")
        {
            Assert.True(await ObserveAsync(Now + Period));
            Assert.Equal(original.Path, Assert.Single(warningPaths));
        }
        else
        {
            Assert.False(await ObserveAsync(Now + Period));
            Assert.Empty(warningPaths);
        }

        Task<bool> ObserveAsync(DateTimeOffset now) => DesktopSessionHost.ObserveBooruInventoryOriginalAsync(
            sweep, lease, catalog, post, () => true, () => false, true, Period, now, ct);

        void SetRules(BooruPostClaimRating ceiling, string blacklist = "")
        {
            using var writer = lease.Admission.EnterOrdinaryWriter(ct);
            rules.SaveAdmitted(new(ceiling, blacklist, []), rules.Load().Revision, writer, ct);
        }
    }

    [Fact]
    public async Task BooruRuleWithdrawalDuringBudgetWaitStopsBeforeTheNextBlock()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(temp.Path, lease);
        BooruContentProfileStore rules = new(lease);
        const string source = "danbooru", id = "123";
        const int block = 128 * 1024;
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        var ct = stop.Token;
        var original = await SeedAsync(temp.Path, BooruMediaKey.Original(BooruPostKey.FromLegacy(source, id)).StorageId,
            new byte[3 * block]);
        catalog.UpsertPost(new(source, id, BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e"), Now, ct);
        var post = catalog.LinkLocalAsset(source, id, original.AssetId, original.Path, ct);
        SetCeiling(BooruPostClaimRating.Explicit);
        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => Assert.Fail(reason));
        Assert.False(await ObserveAsync(Now));

        var clock = new BudgetWaitClock();
        long manifestLength = new FileInfo(Path.Combine(original.Directory, MediaStore.ManifestFileName)).Length;
        var limiter = new BandwidthLimiter(Math.Max(block, 100 * manifestLength), clock);
        Assert.True(manifestLength <= limiter.BurstBytes && limiter.BurstBytes < block);
        // The small manifest fits in the initial burst; the first wait is for the first original block.
        using var reads = IntegrityReadMeter.Measure(limiter);
        Task<bool> pass = ObserveAsync(Now + Period);
        try
        {
            TimeSpan firstWait = await clock.FirstWait.Task.WaitAsync(ct);
            Assert.InRange<decimal>(limiter.OutstandingBytes, block, block + manifestLength);
            SetCeiling(BooruPostClaimRating.General);
            clock.Advance(firstWait);

            // A second throttle would mean a second block was already read under the revoked rules.
            Assert.Same(pass, await Task.WhenAny(pass, clock.SecondWait.Task).WaitAsync(ct));
            Assert.True(await pass);
        }
        finally
        {
            stop.Cancel();
            try { await pass; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        Task<bool> ObserveAsync(DateTimeOffset now) => DesktopSessionHost.ObserveBooruInventoryOriginalAsync(
            sweep, lease, catalog, post, () => true, () => true, true, Period, now, ct);

        void SetCeiling(BooruPostClaimRating ceiling)
        {
            using var writer = lease.Admission.EnterOrdinaryWriter(ct);
            rules.SaveAdmitted(new(ceiling, "", []), rules.Load().Revision, writer, ct);
        }
    }

    private sealed class BudgetWaitClock : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new();
        internal TaskCompletionSource<TimeSpan> FirstWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SecondWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override long TimestampFrequency => _clock.TimestampFrequency;
        public override long GetTimestamp() => _clock.GetTimestamp();
        internal void Advance(TimeSpan duration) => _clock.Advance(duration);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _clock.CreateTimer(callback, state, dueTime, period);
            if (!FirstWait.TrySetResult(dueTime)) SecondWait.TrySetResult();
            return timer;
        }
    }

    [Theory]
    [InlineData("Active", "Completed", 1, 1, true)]
    [InlineData("Checking", "PartialBudgetLimited", 1, 2, true)]
    [InlineData("Paused", "Completed", 1, 1, false)]
    [InlineData("Removed", "Completed", 1, 1, false)]
    [InlineData("Cooldown", "Completed", 1, 1, false)]
    [InlineData("Active", "SourceUnavailable", 0, 1, false)]
    [InlineData("Active", "Completed", 1, 3, false)]
    public void BooruPeriodicityNeedsRecentSuccessfulCheckOfAnActiveWatcher(string state, string result,
        int pages, int ageHours, bool expected)
    {
        DateTimeOffset finished = Now.AddHours(-ageHours);
        var last = new DanbooruWatcherCheckSummary(Enum.Parse<DanbooruWatcherCheckKind>(result), finished,
            finished, pages, 0, 0, 0, 0, 0, 0);
        Assert.Equal(expected, DanbooruWatcherScheduler.IsRecentReachableWatch(
            Enum.Parse<DanbooruWatcherState>(state), last, Now));
    }

    [Fact]
    public void SearchResultsAndOtherInstancesDoNotBorrowAnActiveWatcher()
    {
        var claim = new BooruPostClaim("danbooru", "123", BooruPostClaimPresence.None);
        var post = new BooruPostRecord("danbooru", "123", claim, Now, Now, Findings:
            [new("1", BooruFindingKind.Search, "active", "cat", Now), new("2", BooruFindingKind.Watcher, "paused", "cat", Now)]);
        static bool Reachable(string id) => id == "active";
        Assert.False(DesktopSessionHost.HasReachableOriginalWatcher(post, Reachable));
        post = post with { Findings = [new("3", BooruFindingKind.Watcher, "active", "cat", Now)] };
        Assert.True(DesktopSessionHost.HasReachableOriginalWatcher(post, Reachable));
        Assert.False(DesktopSessionHost.HasReachableOriginalWatcher(post with { InstanceId = "other" }, Reachable));
    }

    [Fact]
    public async Task ReceiptlessOriginalsInSameDirectoryShareOnePassManifestReadAndDetectManifestUpdates()
    {
        using TempDirectory temp = new();
        var ct = CancellationToken.None;
        Dictionary<string, object> entries = new(StringComparer.Ordinal);
        for (int i = 1; i <= 5; i++)
        {
            string name = $"img-{i}.png";
            byte[] bytes = [(byte)i, (byte)(i + 1), (byte)(i + 2), (byte)(i + 3)];
            await File.WriteAllBytesAsync(Path.Combine(temp.Path, name), bytes, ct);
            entries[name] = new
            {
                MediaIdentifier = $"m{i}",
                Variant = "original",
                SourceUrl = $"https://cdn.example.test/{name}",
                FileName = name,
                Length = bytes.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            };
        }
        string manifestPath = Path.Combine(temp.Path, MediaStore.ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = entries }), ct);
        var assets = (await MediaAssetReader.OpenAsync(temp.Path, ct)).GetPage();
        Assert.Equal(5, assets.Count);

        var sweep = new MediaInventorySweep(temp.Path, (_, reason) => Assert.Fail(reason));
        foreach (var asset in assets)
        {
            var receiptless = new MediaInventorySweep.Original(temp.Path, asset.RequestedFileName, asset.AssetId,
                null, asset.MediaIdentifier, asset.Variant);
            Assert.False(await sweep.ObserveAsync(receiptless, () => true, () => false, true, Period, Now, ct));
        }
        Assert.Equal(1, sweep.ManifestReads);

        // Appending a 6th entry changes the manifest file identity; the pass cache must re-read automatically.
        byte[] extraBytes = [9, 8, 7, 6];
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, "img-6.png"), extraBytes, ct);
        entries["img-6.png"] = new
        {
            MediaIdentifier = "m6",
            Variant = "original",
            SourceUrl = "https://cdn.example.test/img-6.png",
            FileName = "img-6.png",
            Length = extraBytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(extraBytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(extraBytes))
        };
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = entries }), ct);
        var extraAsset = Assert.Single((await MediaAssetReader.OpenAsync(temp.Path, ct)).GetPage(), a => a.MediaIdentifier == "m6");
        var extraOriginal = new MediaInventorySweep.Original(temp.Path, extraAsset.RequestedFileName, extraAsset.AssetId,
            null, extraAsset.MediaIdentifier, extraAsset.Variant);
        Assert.False(await sweep.ObserveAsync(extraOriginal, () => true, () => false, true, Period, Now, ct));
        Assert.Equal(2, sweep.ManifestReads);

        sweep.ClearPassCache();
        var missing = new MediaInventorySweep.Original(temp.Path, "missing.png", "asset-missing", null, "m99", "original");
        Assert.False(await sweep.ObserveAsync(missing, () => true, () => false, true, Period, Now, ct));
        Assert.Equal(3, sweep.ManifestReads);
    }

    [Fact]
    public void TryMatchKnownManifestPathRequiresMatchingAssetVariantNameAndMediaId()
    {
        var asset = new MediaAssetReference("asset-1", "123", "original", "original.png",
            "/tmp/thread/original.png", 4, "abcd", "https://cdn.example.test/original.png", null, true);
        var media = new MediaWork
        {
            ResourceUrl = "https://example.test/thread/1",
            Generation = 1,
            MediaIdentifier = "123",
            Variant = "original",
            DestinationPath = "/tmp/thread/original.png",
            DownloadUrl = "https://cdn.example.test/original.png",
            CommittedAssetId = "asset-1",
            Status = MediaWorkStatus.Succeeded
        };

        Assert.Equal(asset.Path, DesktopSessionHost.TryMatchKnownManifestPath(media, asset));
        Assert.Null(DesktopSessionHost.TryMatchKnownManifestPath(media with { CommittedAssetId = "asset-2" }, asset));
        Assert.Null(DesktopSessionHost.TryMatchKnownManifestPath(media with { Variant = "thumbnail" }, asset));
        Assert.Null(DesktopSessionHost.TryMatchKnownManifestPath(media with { DestinationPath = "/tmp/thread/other.png" }, asset));
        Assert.Null(DesktopSessionHost.TryMatchKnownManifestPath(media with { MediaIdentifier = "999" }, asset));
    }

    [Fact]
    public async Task ByteVerificationCountsReadBytesInTransferMeterAndIntegrityReadMeter()
    {
        using TempDirectory temp = new();
        CancellationToken ct = CancellationToken.None;
        byte[] payload = new byte[200_000];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 17);
        MediaInventorySweep.Original item = await SeedAsync(temp.Path, bytes: payload);
        MediaInventorySweep sweep = new(temp.Path, (_, reason) => Assert.Fail(reason));

        // Baseline without reading file bytes.
        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now, ct));

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure();

        Assert.True(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now + Period, ct));

        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
        Assert.True(scope.Bytes >= payload.Length);
    }

    private static async Task<MediaInventorySweep.Original> SeedAsync(string directory, string mediaId = "123", byte[]? bytes = null)
    {
        var ct = CancellationToken.None;
        bytes ??= [1, 2, 3, 4];
        const string name = "original.png";
        string path = Path.Combine(directory, name);
        await File.WriteAllBytesAsync(path, bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(directory, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [name] = new
                {
                    MediaIdentifier = mediaId, Variant = "original", SourceUrl = "https://cdn.example.test/original.png",
                    FileName = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                }
            }
        }), ct);
        string asset = Assert.Single((await MediaAssetReader.OpenAsync(directory, ct)).GetPage()).AssetId;
        return new(directory, name, asset, path, mediaId, "original");
    }
}
