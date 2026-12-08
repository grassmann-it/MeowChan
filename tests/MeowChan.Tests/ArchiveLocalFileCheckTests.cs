using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ArchiveLocalFileCheckTests
{
    private static readonly byte[] Bytes = [25, 50, 75];
    private static readonly ResourceId Selected = new("stub", "g", "123");
    private const string Volume = "recorded-volume";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOfflineOrRedirectedManifestOrOriginalIsUnverifiable(bool manifest)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile"), directory = Path.Combine(temp.Path, "media");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var saved = await SaveAsync(catalog, provider, Selected, directory, "original");
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        string path = Path.Combine(directory, manifest ? MediaStore.ManifestFileName : "original.png");
        byte[] content = await File.ReadAllBytesAsync(path);
        var attributes = File.GetAttributes(path);
        string displaced = Path.Combine(temp.Path, "displaced");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, attributes | FileAttributes.Offline);
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Offline));
        }
        else
        {
            File.Move(path, displaced);
            File.CreateSymbolicLink(path, displaced);
        }

        var report = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [saved], null, default, readVolume: _ => Volume);
        Assert.Equal((0L, 0L, 0L, 1L), (report.Verified, report.Missing, report.Damaged, report.Unverifiable));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Offline));
            File.SetAttributes(path, attributes);
        }
        else Assert.Equal(displaced, File.ResolveLinkTarget(path, returnFinalTarget: false)?.FullName);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothManifestPassesWaitForTheVerificationBudget(bool legacy)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var saved = await SaveAsync(catalog, provider, Selected, directory, "original");
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        if (legacy)
        {
            string legacyPath = Path.Combine(directory, MediaStore.LegacyManifestFileName);
            File.Move(manifest, legacyPath);
            manifest = legacyPath;
        }
        long length = new FileInfo(manifest).Length;
        File.Delete(Path.Combine(directory, "original.png")); // Only the two manifest reads can spend this scope's budget.
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        BudgetTime clock = new();
        using var timeout = new CancellationTokenSource(TestWait.Timeout);
        using var reads = IntegrityReadMeter.Measure(new BandwidthLimiter(1, clock));
        Task<ArchiveLocalFileCheckResult> check = ArchiveLocalFileCheck.RunAsync(reader, Selected, [saved], null, timeout.Token,
            readVolume: _ => Volume);
        try
        {
            for (int pass = 1; pass <= 2; pass++)
            {
                await TestWait.UntilAsync(() => clock.TimerCount >= pass || check.IsCompleted);
                Assert.False(check.IsCompleted);
                Assert.Equal(pass * length, reads.Bytes);
                clock.Advance(TimeSpan.FromSeconds(length + 1));
            }
            Assert.Equal(1, (await check.WaitAsync(timeout.Token)).Missing);
        }
        finally
        {
            timeout.Cancel();
            try { await check.WaitAsync(TestWait.Timeout); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    [Fact]
    public async Task OfflineCheckReadsALocalLegacyManifestWithoutMigratingIt()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        string directory = Path.Combine(temp.Path, "legacy-media");
        var saved = await SaveAsync(catalog, provider, Selected, directory, "first");
        string primary = Path.Combine(directory, MediaStore.ManifestFileName);
        string legacy = Path.Combine(directory, MediaStore.LegacyManifestFileName);
        File.Move(primary, legacy);
        byte[] manifest = await File.ReadAllBytesAsync(legacy);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        var present = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [saved], null, default, readVolume: _ => Volume);
        Assert.Equal(1, present.Verified);
        File.Delete(Path.Combine(directory, "first.png"));
        var absent = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [saved], null, default, readVolume: _ => Volume);
        Assert.Equal(1, absent.Missing);
        Assert.False(File.Exists(primary));
        Assert.Equal(manifest, await File.ReadAllBytesAsync(legacy));
    }

    [Fact]
    public async Task BoardUsesExactSourceAndBoardAndReportsOnlyProvedOriginalsIncludingTrash()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        string directory = Path.Combine(temp.Path, "requested");
        var old = await SaveAsync(catalog, provider, Selected, directory, "verified", "missing", "damaged", "parked", "purged");
        File.Delete(Path.Combine(directory, "missing.png"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "damaged.png"), [11, 22, 33]); // Same length.
        foreach (var (name, phase) in new[] { ("parked", LegacyTrashPhase.Parked), ("purged", LegacyTrashPhase.Purged) })
        {
            string path = Path.Combine(directory, name + ".png");
            LegacyTrashMediaAccessTests.Reserve(owner, path, Bytes, phase);
            File.Move(path, Path.Combine(temp.Path, "held-" + name));
            await File.WriteAllBytesAsync(path, Bytes); // An equal-digest replacement does not release the reserved original.
        }
        string second = Path.Combine(temp.Path, "same-board");
        var another = await SaveAsync(catalog, provider, Selected with { Thread = "456" }, second, "second");
        string wrongSource = Directory.CreateDirectory(Path.Combine(temp.Path, "wrong-source")).FullName;
        await catalog.RegisterThreadAsync(new(Selected with { Source = "other" }, "https://other.invalid/g/123",
            "Wrong source", wrongSource, CaptureEnabled: true));
        await SaveAsync(catalog, provider, Selected with { Board = "other" }, Path.Combine(temp.Path, "wrong-board"), "wrong");
        // Even a manifest asset in a selected thread's shared directory needs its own thread claim.
        await SaveAsync(catalog, provider, Selected with { Thread = "890", Board = "other" }, directory, "foreign-binding");

        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        byte[] manifestBefore = await File.ReadAllBytesAsync(manifest);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        List<int> progress = new();
        var board = await ArchiveLocalFileCheck.RunAsync(reader, Selected with { Thread = null }, [old, another],
            new ReportProgress(progress.Add), default, readVolume: path =>
            {
                Assert.Contains(Path.GetFileName(path), new[] { "requested", "same-board" });
                return Volume;
            });
        Assert.Equal(2, board.Threads);
        Assert.Equal(new[] { 1, 2 }, progress);
        Assert.Equal((2L, 1L, 1L, 0L, 2L), (board.Verified, board.Missing, board.Damaged, board.Unverifiable, board.InTrash));
        Assert.All(board.Issues, issue =>
        {
            Assert.Equal(Selected, issue.Thread);
            Assert.True(issue.Name != null && !Path.IsPathFullyQualified(issue.Name));
        });
        Assert.DoesNotContain(board.Issues, issue => issue.Name == "foreign-binding.png");
        Assert.Equal(manifestBefore, await File.ReadAllBytesAsync(manifest));
        Assert.False(File.Exists(Path.Combine(directory, "missing.png")));
        Assert.Equal(new byte[] { 11, 22, 33 }, await File.ReadAllBytesAsync(Path.Combine(directory, "damaged.png")));
    }

    [Theory]
    [InlineData(true, "replacement-volume", (int)ArchiveLocalFileState.DriveUnavailable)]
    [InlineData(false, "replacement-volume", (int)ArchiveLocalFileState.DriveUnavailable)]
    [InlineData(true, Volume, (int)ArchiveLocalFileState.Unverifiable)]
    public async Task MissingOriginalAndUnavailableDriveHaveSeparateVerdicts(bool removeDirectory, string observedVolume,
        int expectedState)
    {
        var expectedLocationState = (ArchiveLocalFileState)expectedState;
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        string mounted = Path.Combine(temp.Path, "mounted");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var work = await SaveAsync(catalog, provider, Selected, directory, "original");
        ResourceId mountedThread = Selected with { Thread = "456" };
        var mountedWork = await SaveAsync(catalog, provider, mountedThread, mounted, "original");
        string missingFile = Path.Combine(mounted, "original.png");
        File.Delete(missingFile);
        if (removeDirectory) Directory.Move(directory, Path.Combine(temp.Path, "detached"));
        else await File.WriteAllBytesAsync(Path.Combine(directory, "original.png"), [99]);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var result = await ArchiveLocalFileCheck.RunAsync(reader, Selected with { Thread = null }, [work, mountedWork], null, default,
            readVolume: path => path == mounted ? Volume : observedVolume);

        Assert.Equal((0L, 1L, 0L), (result.Verified, result.Missing, result.Damaged));
        Assert.Equal(expectedLocationState == ArchiveLocalFileState.DriveUnavailable ? 1L : 0L, result.UnavailableLocations);
        Assert.Equal(expectedLocationState == ArchiveLocalFileState.Unverifiable ? 1L : 0L, result.Unverifiable);
        Assert.Equal(2, result.Issues.Count);
        Assert.Contains(new ArchiveLocalFileIssue(Selected, null, expectedLocationState), result.Issues);
        Assert.Contains(new ArchiveLocalFileIssue(mountedThread, "original.png", ArchiveLocalFileState.Missing), result.Issues);
        Assert.False(File.Exists(missingFile));
        if (removeDirectory) Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task AReplacementDirectoryInstalledDuringTheCheckCannotProduceAFileVerdict()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "original");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var work = await SaveAsync(catalog, provider, Selected, directory, "original");
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        bool replaced = false;
        var result = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [work], null, default,
            readVolume: _ =>
            {
                if (!replaced)
                {
                    replaced = true;
                    Directory.Move(directory, directory + "-old");
                    Directory.CreateDirectory(directory);
                    File.Copy(Path.Combine(directory + "-old", MediaStore.ManifestFileName), Path.Combine(directory, MediaStore.ManifestFileName));
                    File.Copy(Path.Combine(directory + "-old", "original.png"), Path.Combine(directory, "original.png"));
                }
                return Volume;
            });
        Assert.True(replaced);
        Assert.Equal((0L, 0L, 0L, 1L), (result.Verified, result.Missing, result.Damaged, result.Unverifiable));
    }

    [Fact]
    public async Task AStableDirectoryAliasDoesNotHideTheRealVolumeOrItsTrashReservation()
    {
        // Creating symlinks on Windows depends on Developer Mode privileges the test host may lack.
        // The native acceptance separately exercises same-volume junctions and changed destinations.
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string physical = Directory.CreateDirectory(Path.Combine(temp.Path, "physical")).FullName;
        string alias = Path.Combine(temp.Path, "alias");
        Directory.CreateSymbolicLink(alias, physical);
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var work = await SaveAsync(catalog, provider, Selected, alias, "original", "held");
        string path = Path.Combine(physical, "held.png");
        LegacyTrashMediaAccessTests.Reserve(owner, path, Bytes, LegacyTrashPhase.Parked);
        File.Move(path, Path.Combine(temp.Path, "staged"));
        await File.WriteAllBytesAsync(path, Bytes);

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var result = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [work], null, default,
            readVolume: opened => Path.GetFileName(opened) == "physical" ? Volume : null);
        Assert.Equal((1L, 0L, 0L, 0L, 1L),
            (result.Verified, result.Missing, result.Damaged, result.Unverifiable, result.InTrash));
        Assert.Equal("held.png", Assert.Single(result.Issues).Name);
    }

    [Fact]
    public async Task CancellationStopsTheBoardBeforeOpeningAnotherThreadAndDoesNotAffectOtherProfiles()
    {
        using TempDirectory temp = new();
        string first = Path.Combine(temp.Path, "first");
        string other = Path.Combine(temp.Path, "other");
        using ProfileLease current = ProfileLease.Acquire(first);
        using ProfileLease independent = ProfileLease.Acquire(other);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog currentArchive = await ArchiveCatalog.OpenAsync(first, current);
        var a = await SaveAsync(currentArchive, provider, Selected, Path.Combine(first, "one"), "one");
        var b = await SaveAsync(currentArchive, provider, Selected with { Thread = "456" }, Path.Combine(first, "two"), "two");
        await using ArchiveCatalog otherArchive = await ArchiveCatalog.OpenAsync(other, independent);
        var separate = await SaveAsync(otherArchive, provider, Selected, Path.Combine(other, "one"), "separate");
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(first);
        using CancellationTokenSource stop = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveLocalFileCheck.RunAsync(reader, Selected with { Thread = null },
            [a, b], new ReportProgress(_ => stop.Cancel()), stop.Token, readVolume: path =>
            {
                Assert.Equal("one", Path.GetFileName(path));
                return Volume;
            }));

        await using ArchiveReader reopened = await ArchiveReader.OpenAsync(other);
        var result = await ArchiveLocalFileCheck.RunAsync(reopened, Selected, [separate], null, default,
            readVolume: path => Path.GetFileName(Path.GetDirectoryName(path)) == "other" ? Volume : null);
        Assert.Equal(1, result.Verified);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task AManifestCannotClaimTheSelectedThreadByItselfOrBorrowAnotherOriginalsVolumeProof()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var recorded = await SaveAsync(catalog, provider, Selected, directory, "known", "offline-proof");
        await CommitFilesAsync(catalog, provider, Selected, directory, capture: false, "replacement");
        File.Delete(Path.Combine(directory, "offline-proof.png"));
        var onlyKnownReceipt = recorded with { Media = [recorded.Media[0]] };

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var result = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [onlyKnownReceipt], null, default, readVolume: _ => Volume);
        Assert.Equal((1L, 0L, 0L, 2L), (result.Verified, result.Missing, result.Damaged, result.Unverifiable));
        Assert.Contains(result.Issues, issue => issue.Name == "offline-proof.png" && issue.State == ArchiveLocalFileState.Unverifiable);
        Assert.DoesNotContain(result.Issues, issue => issue.Name == "replacement.png");
    }

    [Fact]
    public async Task AReplacementDirectoryAlreadyPresentOnTheSameVolumeCannotReuseTheArchiveRegistration()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "recorded");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        // Pre-existing media receives a physical directory witness when it is first catalogued.
        var recorded = await CommitFilesAsync(catalog, provider, Selected, directory, capture: false, "recorded");
        await catalog.RegisterThreadAsync(new(Selected, recorded.Url, "Fixture", directory, CaptureEnabled: true));
        Directory.Move(directory, directory + "-old");
        Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(directory + "-old", MediaStore.ManifestFileName), Path.Combine(directory, MediaStore.ManifestFileName));
        File.Copy(Path.Combine(directory + "-old", "recorded.png"), Path.Combine(directory, "recorded.png"));

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var report = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [recorded], null, default, readVolume: _ => Volume);
        Assert.Equal((0L, 0L, 0L, 1L), (report.Verified, report.Missing, report.Damaged, report.Unverifiable));
        Assert.Null(Assert.Single(report.Issues).Name);
    }

    [Fact]
    public async Task ABoardReportKeepsEveryMissingOrDamagedNameAcrossDirectories()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        string first = Path.Combine(temp.Path, "first"), second = Path.Combine(temp.Path, "second");
        string[] names = Enumerable.Range(1, 51).Select(i => "missing-" + i).ToArray();
        var missing = await SaveAsync(catalog, provider, Selected, first, names);
        foreach (string name in names) File.Delete(Path.Combine(first, name + ".png"));
        var damaged = await SaveAsync(catalog, provider, Selected with { Thread = "456" }, second, "damaged");
        await File.WriteAllBytesAsync(Path.Combine(second, "damaged.png"), [99]);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var report = await ArchiveLocalFileCheck.RunAsync(reader, Selected with { Thread = null }, [missing, damaged],
            null, default, readVolume: _ => Volume);

        Assert.Equal(51L, report.Missing);
        Assert.Equal(1L, report.Damaged);
        Assert.Equal(52, report.Issues.Count);
        Assert.Equal(names.Select(name => name + ".png").Order(StringComparer.Ordinal),
            report.Issues.Where(issue => issue.State == ArchiveLocalFileState.Missing).Select(issue => issue.Name)
                .Order(StringComparer.Ordinal));
        Assert.Equal("damaged.png", report.Issues[^1].Name);
    }

    [Fact]
    public async Task RecheckingAOneByteChangeDetectsDamageWithoutCreatingOrUpdatingStores()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        string empty = Directory.CreateDirectory(Path.Combine(temp.Path, "unused-media")).FullName;
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var recorded = await SaveAsync(catalog, provider, Selected, directory, "original");
        await catalog.RegisterThreadAsync(new(Selected, recorded.Url, "Fixture", empty, CaptureEnabled: true));
        WorkStateStore journal = new(profile, owner);
        journal.CommitIntent(new()
        {
            Url = recorded.Url, OutputRoot = temp.Path, Generation = 1, Intent = WorkIntent.Completed, IsThread = true
        });
        Assert.True(journal.CommitMedia(Assert.Single(recorded.Media)));
        var work = recorded with { Media = journal.LoadMedia(recorded.Url, 1) };

        string file = Path.Combine(directory, "original.png");
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        string workDatabase = Path.Combine(profile, "work-state.sqlite");
        File.Delete(Path.Combine(directory, ".meowchan-store.lock"));
        string[] Entries(string folder) => Directory.GetFileSystemEntries(folder).Order(StringComparer.Ordinal).ToArray();
        string[] profileBefore = Entries(profile), mediaBefore = Entries(directory);
        byte[] manifestBefore = await File.ReadAllBytesAsync(manifest);
        byte[] journalBefore = await TestFileSnapshot.ReadAsync(workDatabase);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        Task<ArchiveLocalFileCheckResult> Check() =>
            ArchiveLocalFileCheck.RunAsync(reader, Selected, [work], null, default, readVolume: _ => Volume);

        var first = await Check();
        Assert.Equal(1L, first.Verified);
        Assert.Equal(0L, first.Damaged);
        DateTime before = File.GetLastWriteTimeUtc(file);
        await File.WriteAllBytesAsync(file, [25, 51, 75]);
        File.SetLastWriteTimeUtc(file, before);

        var second = await Check();
        Assert.Equal(0L, second.Verified);
        Assert.Equal(1L, second.Damaged);
        Assert.Contains(second.Issues, issue => issue.Name == "original.png" && issue.State == ArchiveLocalFileState.Damaged);
        Assert.Empty(Entries(empty));
        Assert.Equal(profileBefore, Entries(profile));
        Assert.Equal(mediaBefore, Entries(directory));
        Assert.Equal(manifestBefore, await File.ReadAllBytesAsync(manifest));
        Assert.Equal(journalBefore, await TestFileSnapshot.ReadAsync(workDatabase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedManifestCannotSilentlyDiscardACompletedOriginal(bool foreignManifest)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var recorded = await SaveAsync(catalog, provider, Selected, directory, "original");
        var receipt = Assert.Single(recorded.Media);
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        string file = Path.Combine(directory, "original.png");
        byte[] replacement;
        if (foreignManifest)
        {
            string elsewhere = Path.Combine(temp.Path, "foreign");
            var foreign = await CommitFilesAsync(catalog, provider, Selected with { Thread = "456" }, elsewhere,
                capture: false, "original", "unrelated-private");
            Assert.Equal(receipt.CommittedAssetId, foreign.Media[0].CommittedAssetId);
            replacement = await File.ReadAllBytesAsync(Path.Combine(elsewhere, MediaStore.ManifestFileName));
        }
        else replacement = """{"Version":4,"Entries":{},"Assets":{},"AttachmentBindings":{}}"""u8.ToArray();
        await File.WriteAllBytesAsync(manifest, replacement);
        await File.WriteAllBytesAsync(file, [19, 50, 75]);
        File.Delete(Path.Combine(directory, ".meowchan-store.lock"));

        var snapshot = await MediaAssetReader.OpenAsync(directory);
        Assert.Equal(MediaManifestStatus.Available, snapshot.Status);
        Assert.Equal(foreignManifest ? 2 : 0, snapshot.Count);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var duplicatedReceipt = recorded with { Media = [receipt, receipt] };
        var report = await ArchiveLocalFileCheck.RunAsync(reader, Selected, [duplicatedReceipt], null, default, readVolume: _ => Volume);

        Assert.Equal((0L, 0L, 0L, 1L), (report.Verified, report.Missing, report.Damaged, report.Unverifiable));
        Assert.Equal(new ArchiveLocalFileIssue(Selected, "original.png", ArchiveLocalFileState.Unverifiable), Assert.Single(report.Issues));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(manifest));
        Assert.Equal(new byte[] { 19, 50, 75 }, await File.ReadAllBytesAsync(file));
        Assert.False(File.Exists(Path.Combine(directory, ".meowchan-store.lock")));
    }

    [Fact]
    public async Task RemovedWatchKeepsItsArchivedFileCheckableUntilTheHistoricalReceiptIsPruned()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = OfflineProvider();
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        var recorded = await SaveAsync(catalog, provider, Selected, directory, "original");
        WorkStateStore journal = new(profile, owner);
        var watch = journal.CommitIntent(new()
        {
            Url = recorded.Url, OutputRoot = temp.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        Assert.True(journal.CommitMedia(Assert.Single(recorded.Media)));
        var removed = journal.CommitIntent(watch with { Generation = 2, Intent = WorkIntent.Suppressed });
        Assert.Empty(journal.LoadMedia(watch.Url, removed.Generation));
        await File.WriteAllBytesAsync(Path.Combine(directory, "original.png"), [99]);
        string database = Path.Combine(profile, "work-state.sqlite");
        byte[] before = await TestFileSnapshot.ReadAsync(database);

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        Task<ArchiveLocalFileCheckResult> Check() =>
            ArchiveLocalFileCheck.RunAsync(reader, Selected, [], null, default, readVolume: _ => Volume,
                readReceipts: journal.ReadCompletedArchiveReceipts);

        var historical = await Check();
        Assert.Equal(1L, historical.Damaged);
        Assert.Equal(0L, historical.Unverifiable);
        Assert.Equal(before, await TestFileSnapshot.ReadAsync(database));
        Assert.Equal(removed, Assert.Single(journal.LoadResources()));
        Assert.Empty(journal.LoadMedia(watch.Url, removed.Generation));
        Assert.Empty(journal.ReadCompletedArchiveReceipts("https://stub.test/other", default));

        Assert.Equal(1L, journal.PruneSupersededMedia(admission: null).Removed);
        var pruned = await Check();
        Assert.Equal(0L, pruned.Damaged);
        Assert.Equal(1L, pruned.Unverifiable);
        Assert.Equal("original.png", Assert.Single(pruned.Issues).Name);
        Assert.Equal(removed, Assert.Single(journal.LoadResources()));
    }

    private sealed class ScopedBoard(StubImageBoard provider, string code) : ProbeBoard(provider)
    {
        public override string BoardCode => code;
    }

    private sealed class ReportProgress(Action<int> callback) : IProgress<int>
    {
        public void Report(int value) => callback(value);
    }

    private static StubImageBoard OfflineProvider() => StubImageBoardFactory.Create((_, _) =>
        throw new InvalidOperationException("The local check must not contact a provider."));

    private static Task<ThreadWorkSnapshot> SaveAsync(ArchiveCatalog catalog, StubImageBoard board, ResourceId id,
        string directory, params string[] media) => CommitFilesAsync(catalog, board, id, directory, capture: true, media);

    private static async Task<ThreadWorkSnapshot> CommitFilesAsync(ArchiveCatalog catalog, StubImageBoard board, ResourceId id,
        string directory, bool capture, params string[] media)
    {
        string url = $"https://stub.test/{id.Source}/{id.Board}/{id.Thread}";
        var posts = new List<CapturedPost>();
        var work = new List<MediaWork>();
        var thread = new ProbeThread(new ScopedBoard(board, id.Board),
            new Uri($"https://stub.test/{id.Board}/thread/{id.Thread}"));
        if (capture) await catalog.RegisterThreadAsync(new(id, url, "Local fixture", directory, CaptureEnabled: true));
        for (int i = 0; i < media.Length; i++)
        {
            string name = media[i], post = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var provider = new MediaProviderMetadata(name, "original", $"https://stub.test/assets/{name}.png",
                name + ".png", Bytes.Length, null, Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant());
            string key = MediaRevisionKeys.CreateAttachmentKey(id, post, 0, provider);
            string destination = Path.Combine(directory, name + ".png");
            var item = new DownloadItem(new Uri(provider.Url), destination, board, thread, name,
                provider.ExpectedSize, provider.ExpectedMd5, provider.OriginalFileName)
            {
                ExpectedSha256 = provider.ExpectedSha256,
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(id, provider),
                AttachmentReferences = [new(id, post, 0, key)]
            };
            using MemoryStream data = new(Bytes);
            var committed = await new MediaStore().CommitAsync(item, data, default);
            work.Add(new()
            {
                ResourceUrl = url, Generation = 1, MediaIdentifier = name, DestinationPath = destination,
                DownloadUrl = provider.Url, TargetVolume = Volume, Status = MediaWorkStatus.Succeeded,
                CommittedAssetId = committed.AssetId, AttachmentReferences = item.AttachmentReferences,
                OriginalFileName = item.OriginalFileName, ExpectedSize = item.ExpectedSize,
                ExpectedSha256 = item.ExpectedSha256, AcquisitionRevisionKey = item.AcquisitionRevisionKey
            });
            posts.Add(new(post, i, PostFieldPresence.Attachments, Attachments:
                [new CapturedAttachment(0, name, Url: provider.Url, OriginalFileName: provider.OriginalFileName,
                    PlannedPath: destination, ExpectedSize: Bytes.Length) { ExpectedSha256 = provider.ExpectedSha256 }]));
        }

        if (capture)
            await catalog.CaptureAsync(new(id, url, "Local fixture", ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, posts));
        return new(url, WorkIntent.Completed, ThreadSourceStateValue.Archived, null, false, work);
    }
}
