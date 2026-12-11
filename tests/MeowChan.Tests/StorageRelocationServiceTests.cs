using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Tags;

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
        Assert.Equal(0, released.ReleasedBytes);
        Assert.Equal(copied.SwitchedBytes, released.ProtectedBytes);
        Assert.Equal(Bytes, File.ReadAllBytes(first));
        Assert.Equal(Bytes, File.ReadAllBytes(moved));
        Assert.Equal(Bytes, File.ReadAllBytes(second));
        Assert.Equal("keep", File.ReadAllText(foreign));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedRelocationRebindsLegacyDigestWithoutAnAssetIdButDoesNotTrustADifferentDigest(bool sameVolume)
    {
        const string oldVolume = "fixture:old-volume";
        string newVolume = sameVolume ? oldVolume : "fixture:new-volume";
        using TempDirectory temp = new();
        string destinationDisk = Path.Combine(temp.Path, "B");
        await using Fixture f = await Fixture.OpenAsync(temp.Path, readTargetVolume: path =>
            Path.GetDirectoryName(path) == destinationDisk ? newVolume : null);
        string source = StorageLayout.GetThreadDirectory(f.Source, First.Source, First.Board, First.Thread!);
        await f.RegisterAsync(First, source);
        string original = await f.SeedAsync(First);
        var other = await f.CommitAtAsync(First, Path.Combine(source, "unproved.bin"), "42");
        var manifest = await MediaAssetReader.OpenAsync(source);
        var saved = Assert.Single(manifest.GetPage().Where(asset => asset.Path == original));
        f.PutWork(First, original, MediaWorkStatus.Succeeded);
        var row = Assert.Single(f.Work.LoadMedia(Url(First), 1));
        string differentSha = new('0', 64);
        Assert.True(f.Work.CommitMedia(row with
        {
            CommittedAssetId = null, TargetVolume = oldVolume,
            LegacyTarget = new(RegularProfileFile.TryGetIdentity(original), saved.Sha256, DateTimeOffset.UtcNow)
        }));
        Assert.True(f.Work.CommitMedia(row with
        {
            DestinationPath = other.Path, MediaIdentifier = "42",
            CommittedAssetId = null, TargetVolume = oldVolume,
            LegacyTarget = new(RegularProfileFile.TryGetIdentity(other.Path), differentSha, DateTimeOffset.UtcNow)
        }));

        f.CurrentRoot = f.Target;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.StartAsync(f.Select(First))).State);
        string moved = await f.DirectoryOfAsync(First);
        var rows = f.Work.LoadMedia(Url(First), 1);
        var matched = Assert.Single(rows, item => item.MediaIdentifier == "41");
        Assert.Equal(Path.Combine(moved, Path.GetFileName(original)), matched.DestinationPath);
        Assert.Equal(newVolume, matched.TargetVolume);
        Assert.False(matched.RequiresTargetConfirmation);
        Assert.Null(matched.CommittedAssetId);
        Assert.Equal(new LegacyCompletionTarget(null, saved.Sha256, null), matched.LegacyTarget);
        Assert.Equal(Bytes, File.ReadAllBytes(matched.DestinationPath));

        var unmatched = Assert.Single(rows, item => item.MediaIdentifier == "42");
        Assert.Equal(Path.Combine(moved, "unproved.bin"), unmatched.DestinationPath);
        Assert.Null(unmatched.TargetVolume);
        Assert.True(unmatched.RequiresTargetConfirmation);
        Assert.Equal(new LegacyCompletionTarget(null, differentSha, null), unmatched.LegacyTarget);

        ThreadWorkSnapshot snapshot = new(Url(First), WorkIntent.Completed, ThreadSourceStateValue.Active, null, false, rows);
        Assert.Equal(1, snapshot.SavedMedia);
        Assert.Equal(1, snapshot.UnconfirmedTargets);
        Assert.True(snapshot.HasStorageCandidates);
    }

    [Fact]
    public async Task VerifiedRelocationMovesOnlyTheMatchingCompletedReceiptsVolumeProof()
    {
        const string oldVolume = "fixture:old-volume", newVolume = "fixture:new-volume";
        using TempDirectory temp = new();
        string destinationDisk = Path.Combine(temp.Path, "B");
        await using Fixture f = await Fixture.OpenAsync(temp.Path, readTargetVolume: path =>
            Path.GetDirectoryName(path) == destinationDisk ? newVolume : null);
        string source = StorageLayout.GetThreadDirectory(f.Source, First.Source, First.Board, First.Thread!);
        // A live watch registers its future media directory before its first download.
        await f.RegisterAsync(First, source);
        string original = await f.SeedAsync(First);
        var other = await f.CommitAtAsync(First, Path.Combine(source, "unproved.bin"), "42");
        var manifest = await MediaAssetReader.OpenAsync(source);
        var saved = Assert.Single(manifest.GetPage().Where(asset => asset.Path == original));
        f.PutWork(First, original, MediaWorkStatus.Succeeded);
        var work = Assert.Single(f.Work.LoadMedia(Url(First), 1));
        Assert.True(f.Work.CommitMedia(work with { CommittedAssetId = saved.AssetId, TargetVolume = oldVolume }));
        Assert.True(f.Work.CommitMedia(work with
        {
            DestinationPath = other.Path, MediaIdentifier = "42",
            CommittedAssetId = new string('a', 64), TargetVolume = oldVolume
        }));

        f.CurrentRoot = f.Target;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.StartAsync(f.Select(First))).State);
        string moved = await f.DirectoryOfAsync(First);
        var completed = f.Work.ReadCompletedArchiveReceipts(Url(First), default);
        Assert.Equal(2, completed.Count);
        var matched = Assert.Single(completed.Where(item => item.MediaIdentifier == "41"));
        Assert.Equal(Path.Combine(moved, "image.bin"), matched.DestinationPath);
        Assert.Equal(newVolume, matched.TargetVolume);
        var unmatched = Assert.Single(completed.Where(item => item.MediaIdentifier == "42"));
        Assert.Equal(Path.Combine(moved, "unproved.bin"), unmatched.DestinationPath);
        Assert.Equal(oldVolume, unmatched.TargetVolume);

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(f.Profile);
        Task<ArchiveLocalFileCheckResult> Check(string observed) => ArchiveLocalFileCheck.RunAsync(reader, First, [], null,
            default, readVolume: _ => observed, readReceipts: f.Work.ReadCompletedArchiveReceipts);
        var checkedCopy = await Check(newVolume);
        Assert.Equal(1L, checkedCopy.Verified);
        Assert.Equal(0L, checkedCopy.Missing + checkedCopy.Damaged);

        File.WriteAllBytes(Path.Combine(moved, "image.bin"), [99]);
        var replacedVolume = await Check("fixture:replacement-volume");
        Assert.Equal((0L, 0L, 0L, 0L, 1L), (replacedVolume.Verified, replacedVolume.Missing,
            replacedVolume.Damaged, replacedVolume.Unverifiable, replacedVolume.UnavailableLocations));
        Assert.Equal(new ArchiveLocalFileIssue(First, null, ArchiveLocalFileState.DriveUnavailable),
            Assert.Single(replacedVolume.Issues));
        var stillConfirmed = await Check(newVolume);
        Assert.Equal(1L, stillConfirmed.Damaged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostlessExportsKeepOnlyTheRegisteredManifestAcrossVerifiedRelocation(bool manifestChanged)
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = StorageLayout.GetThreadDirectory(f.Source, First.Source, First.Board, First.Thread!);
        const string name = "gallery.png";
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(source, (name, "41", Bytes));
        await f.RegisterAsync(First, source);
        await AssertExportsAsync("before", expectedFiles: 1);

        if (manifestChanged)
            await File.AppendAllTextAsync(Path.Combine(source, MediaStore.ManifestFileName), "\n");
        f.CurrentRoot = f.Target;
        StorageRelocationStatus moved = await f.Service.StartAsync(f.Select(First));
        Assert.Equal(StorageRelocationState.Completed, moved.State);
        string target = await f.DirectoryOfAsync(First);
        Assert.NotEqual(source, target);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Path.Combine(target, name)));

        await AssertExportsAsync("after", expectedFiles: manifestChanged ? 0 : 1);

        async Task AssertExportsAsync(string phase, int expectedFiles)
        {
            await using ArchiveReader reader = await ArchiveReader.OpenAsync(f.Profile);
            string singlePath = Path.Combine(temp.Path, "single-" + phase);
            string collectionPath = Path.Combine(temp.Path, "collection-" + phase);
            var single = await ArchiveHtmlExporter.ExportAsync(reader, First, singlePath);
            var collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First], collectionPath);
            Assert.Equal(0, single.PostCount);
            Assert.Equal(0, collection.PostCount);
            Assert.Equal(expectedFiles, single.FileCount);
            Assert.Equal(expectedFiles, collection.FileCount);
            if (expectedFiles != 0)
                foreach (string path in new[] { singlePath, collectionPath })
                    Assert.Equal(Bytes, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(path, "media")))));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrivatePublishedCopyCanReleaseOnLaterMoveAndReplaysInterruptedDeletion(bool allManaged)
    {
        using TempDirectory temp = new();
        string source, initial, targetRoot, foreign, manifest;
        long switchedBytes;
        Guid operation;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            (initial, source) = await SeedPrivateCopyAsync(f);
            string directory = Path.GetDirectoryName(source)!;
            foreign = Path.Combine(directory, "notes.txt");
            manifest = Path.Combine(directory, MediaStore.ManifestFileName);
            File.WriteAllText(foreign, "keep");
            targetRoot = f.CurrentRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
            StorageRelocationRequest request = new(targetRoot,
                allManaged ? StorageRelocationScope.AllManaged : StorageRelocationScope.SelectedThreads,
                allManaged ? null : [First], PreviousRoot: f.Target);
            Assert.Equal(OperatingSystem.IsWindows(), Assert.Single((await f.Service.PreviewAsync(request)).Candidates).MayRelease);
            StorageRelocationStatus copied = await f.Service.StartAsync(request);
            operation = copied.OperationId;
            switchedBytes = copied.SwitchedBytes;
            Assert.Equal(OperatingSystem.IsWindows(), copied.CanReleaseSources);
            Assert.Equal(0, copied.ReleasedBytes);
            Assert.Equal(Bytes, File.ReadAllBytes(source));
            string target = Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(source));

            File.WriteAllBytes(target, [144, 89, 33, 21]);
            Assert.Equal(0, (await f.Service.ReleaseSourcesAsync()).ReleasedBytes);
            Assert.Equal(Bytes, File.ReadAllBytes(source));
            File.WriteAllBytes(target, Bytes);

            f.Service.AfterFirstSourceRemovalForTests = () => throw new IOException("fixture interrupted release");
            StorageRelocationStatus interrupted = await f.Service.ReleaseSourcesAsync();
            Assert.True(interrupted.ReleaseRequested);
            if (!OperatingSystem.IsWindows())
            {
                Assert.False(interrupted.CanReleaseSources);
                Assert.Equal(0, interrupted.ReleasedBytes);
                Assert.Contains(interrupted.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
                    && issue.Detail.Contains("by file identity", StringComparison.Ordinal));
                Assert.Equal(Bytes, File.ReadAllBytes(source));
                Assert.True(File.Exists(manifest));
                Assert.Equal(Bytes, File.ReadAllBytes(target));
                return;
            }
            Assert.True(interrupted.CanReleaseSources);
            Assert.False(File.Exists(source));
            Assert.True(File.Exists(manifest));
        }

        await using Fixture reopened = await Fixture.OpenAsync(temp.Path);
        reopened.CurrentRoot = targetRoot;
        StorageRelocationStatus result = await reopened.Service.ResumeAsync();
        Assert.Equal(operation, result.OperationId);
        Assert.Equal(switchedBytes, result.ReleasedBytes);
        Assert.Equal(0, result.ProtectedBytes);
        Assert.False(result.CanReleaseSources);
        Assert.False(File.Exists(source));
        Assert.False(File.Exists(manifest));
        Assert.Equal("keep", File.ReadAllText(foreign));
        Assert.Equal(Bytes, File.ReadAllBytes(initial));
        string newDirectory = await reopened.DirectoryOfAsync(First);
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(newDirectory, Path.GetFileName(source))));
        Assert.Single((await MediaAssetReader.OpenAsync(newDirectory)).GetPage());
    }

    [WindowsRelocationReleaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacingSecondSourceOrTargetAfterFirstRemovalKeepsTheRemainingSource(bool replaceTarget)
    {
        using TempDirectory temp = new();
        string targetRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        string secondSource, secondTarget;
        byte[] replacement = [9, 8, 7, 6];
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            MediaCommitResult second = await f.CommitAsync(First, "second.bin", "42");
            var (_, firstSource) = await SeedPrivateCopyAsync(f);
            secondSource = Path.Combine(Path.GetDirectoryName(firstSource)!, Path.GetFileName(second.Path));
            f.CurrentRoot = targetRoot;
            StorageRelocationStatus copied = await f.Service.StartAsync(new(targetRoot, StorageRelocationScope.AllManaged, PreviousRoot: f.Target));
            Assert.True(copied.CanReleaseSources);
            secondTarget = Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(secondSource));
            string replacedPath = replaceTarget ? secondTarget : secondSource;
            bool replaced = false;
            f.Service.AfterFirstSourceRemovalForTests = () =>
            {
                Assert.False(File.Exists(firstSource));
                string incoming = replacedPath + ".incoming";
                File.WriteAllBytes(incoming, replacement);
                File.Move(incoming, replacedPath, overwrite: true);
                replaced = true;
            };

            StorageRelocationStatus result = await f.Service.ReleaseSourcesAsync();
            Assert.True(replaced);
            Assert.Contains(result.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
                && issue.Detail.Contains(replacedPath, StringComparison.Ordinal));
            Assert.Equal(replaceTarget ? Bytes : replacement, File.ReadAllBytes(secondSource));
            Assert.Equal(replaceTarget ? replacement : Bytes, File.ReadAllBytes(secondTarget));
        }

        await using Fixture reopened = await Fixture.OpenAsync(temp.Path);
        reopened.CurrentRoot = targetRoot;
        StorageRelocationStatus resumed = await reopened.Service.ResumeAsync();
        Assert.Equal(0, resumed.ReleasedBytes);
        Assert.Equal(replaceTarget ? Bytes : replacement, File.ReadAllBytes(secondSource));
        Assert.Equal(replaceTarget ? replacement : Bytes, File.ReadAllBytes(secondTarget));
    }

    private sealed class WindowsRelocationReleaseTheoryAttribute : TheoryAttribute
    {
        public WindowsRelocationReleaseTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Verified source deletion requires an NTFS or ReFS file handle.";
        }
    }

    [Fact]
    public async Task PrivatePublishedCopyStillProtectsAnUnselectedOwner()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        var (_, source) = await SeedPrivateCopyAsync(f);
        string directory = Path.GetDirectoryName(source)!;
        await f.RegisterAsync(Second, directory);
        f.CurrentRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        StorageRelocationRequest request = new(f.CurrentRoot, StorageRelocationScope.SelectedThreads, [First], PreviousRoot: f.Target);
        Assert.False(Assert.Single((await f.Service.PreviewAsync(request)).Candidates).MayRelease);
        StorageRelocationStatus result = await f.Service.StartAsync(request, releaseSources: true);
        Assert.Equal(StorageRelocationState.Completed, result.State);
        Assert.Equal(0, result.ReleasedBytes);
        Assert.Equal(result.SwitchedBytes, result.ProtectedBytes);
        Assert.Contains(result.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
            && issue.Detail.Contains("live archive", StringComparison.Ordinal));
        Assert.Equal(directory, await f.DirectoryOfAsync(Second));
        Assert.NotEqual(directory, await f.DirectoryOfAsync(First));
        Assert.Equal(Bytes, File.ReadAllBytes(source));
        Assert.Single((await MediaAssetReader.OpenAsync(directory)).GetPage());
    }

    [Fact]
    public async Task MetadataOnlySnapshotRevokesPrivateAssignmentsBeforeExportingReferences()
    {
        using TempDirectory temp = new();
        string source;
        string targetRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            (_, source) = await SeedPrivateCopyAsync(f);
            string backup = Directory.CreateDirectory(Path.Combine(temp.Path, "backup")).FullName;
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(f.Lease, backup,
                ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []),
                f.Target, _ => 1L << 30, new(null, null, CancellationToken.None));
            Assert.DoesNotContain(snapshot.Files, file => StorageRelocationOwnership.IsLocalMetadata(file.Name));
            await using ArchiveReader saved = await ArchiveReader.OpenAsync(Path.Combine(backup, ProfileSnapshot.DataName));
            Assert.Equal(Path.GetDirectoryName(source), Assert.Single(await saved.GetMediaDirectoriesAsync(First)));
        }
        await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
        var request = new StorageRelocationRequest(targetRoot, StorageRelocationScope.AllManaged, PreviousRoot: reopened.Target);
        Assert.False(Assert.Single((await reopened.Service.PreviewAsync(request)).Candidates).MayRelease);
        reopened.CurrentRoot = targetRoot;
        StorageRelocationStatus result = await reopened.Service.StartAsync(request, releaseSources: true);
        Assert.Equal(StorageRelocationState.Completed, result.State);
        Assert.Equal(0, result.ReleasedBytes);
        Assert.Contains(result.Findings, issue => issue.Code == StorageRelocationIssueCode.UnownedSource);
        Assert.Equal(Bytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task UnboundV1EpochKeepsEvenAMatchingPrivateReceiptProtected()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        var (_, source) = await SeedPrivateCopyAsync(f);
        string receipt = Path.Combine(Path.GetDirectoryName(source)!, StorageRelocationOwnership.ReceiptName);
        string text = File.ReadAllText(receipt);
        File.Delete(Path.Combine(f.Profile, StorageRelocationOwnership.EpochName));
        string v1 = Path.Combine(f.Profile, ".meowchan-relocation-owner-v1");
        File.WriteAllText(v1, text[..32]);

        f.CurrentRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        var request = new StorageRelocationRequest(f.CurrentRoot, StorageRelocationScope.AllManaged, PreviousRoot: f.Target);
        Assert.False(Assert.Single((await f.Service.PreviewAsync(request)).Candidates).MayRelease);
        StorageRelocationStatus result = await f.Service.StartAsync(request, releaseSources: true);
        Assert.Equal(StorageRelocationState.Completed, result.State);
        Assert.Equal(0, result.ReleasedBytes);
        Assert.Equal(result.SwitchedBytes, result.ProtectedBytes);
        Assert.Equal(Bytes, File.ReadAllBytes(source));
        Assert.Equal(text, File.ReadAllText(receipt));
        Assert.Equal(text[..32], File.ReadAllText(v1));
    }

    private static async Task<(string Initial, string Private)> SeedPrivateCopyAsync(Fixture f)
    {
        string initial = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        StorageRelocationStatus copy = await f.Service.StartAsync(f.Select(First) with { PrivateDestination = true });
        Assert.Equal(StorageRelocationState.Completed, copy.State);
        Assert.Contains(copy.Findings, issue => issue.Code == StorageRelocationIssueCode.UnownedSource);
        return (initial, Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(initial)));
    }

    [Fact]
    public async Task NewJournalCannotReleaseAnOfflineProfilesHistoricalDownloadDirectory()
    {
        using TempDirectory temp = new();
        string source;
        await using (Fixture first = await Fixture.OpenAsync(temp.Path))
        {
            source = await first.SeedAsync(First);
            first.CurrentRoot = first.Target; // Only future downloads use B; the archive stays in A.
            Assert.Equal(Path.GetDirectoryName(source), await first.DirectoryOfAsync(First));
        }

        string directory = Path.GetDirectoryName(source)!;
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        byte[] manifestBefore = File.ReadAllBytes(manifest);
        await using (Fixture second = await Fixture.OpenAsync(Path.Combine(temp.Path, "second-profile")))
        {
            // A different profile registers the same thread against the historical root A.
            await second.RegisterAsync(First, directory);
            second.CurrentRoot = second.Target;
            StorageRelocationStatus moved = await second.Service.StartAsync(second.Select(First) with
                { PreviousRoot = Path.Combine(temp.Path, "A") });
            Assert.Equal(StorageRelocationState.Completed, moved.State);
            string target = await second.DirectoryOfAsync(First);
            Assert.NotEqual(directory, target);
            Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(target, Path.GetFileName(source))));

            StorageRelocationStatus release = await second.Service.ReleaseSourcesAsync();
            Assert.Equal(moved.OperationId, release.OperationId);
            Assert.Equal(0, release.ReleasedBytes);
            Assert.Equal(moved.SwitchedBytes, release.ProtectedBytes);
            Assert.Contains(release.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
                && issue.Path == directory);
        }

        await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
        Assert.Equal(directory, await reopened.DirectoryOfAsync(First));
        Assert.Equal(Bytes, File.ReadAllBytes(source));
        Assert.Equal(manifestBefore, File.ReadAllBytes(manifest));
        Assert.Single((await MediaAssetReader.OpenAsync(directory)).GetPage());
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
        Assert.Equal(0, released.ReleasedBytes);
        Assert.Equal(result.SwitchedBytes, released.ProtectedBytes);
        Assert.Equal(Bytes, File.ReadAllBytes(archive));
        Assert.Equal(Bytes, File.ReadAllBytes(original.Path));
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
    public async Task ImportPublishedBetweenLastPreviewAndStartRequiresNewConfirmation()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string archived = await f.SeedAsync(First);
        var request = new StorageRelocationRequest(f.Target, StorageRelocationScope.AllManaged, PreviousRoot: f.Source);
        StorageRelocationPreview approved = await f.Service.PreviewAsync(request);
        f.CurrentRoot = f.Target;
        StorageRelocationPreview confirmed = await f.Service.PreviewAsync(request, expectedTargetIdentity: approved.TargetIdentity);
        Assert.True(confirmed.CanStart);
        Assert.Equal(approved.SourceFingerprint, confirmed.SourceFingerprint);

        Guid batchId = Guid.NewGuid(), itemId = Guid.NewGuid();
        string source = ManualImportIdentity.BatchDirectory(f.Source, batchId);
        string name = ManualImportIdentity.RequestedFileName(itemId, ".pdf");
        MediaCommitResult asset = await f.CommitAtAsync(First, Path.Combine(source, name), ManualImportIdentity.MediaIdentifier(itemId));
        f.PutImport(new(batchId, "New import", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            ManualImportBatchState.Completed, source, null, true, false, [], true, [
                new(itemId, ManualImportItemState.Committed, asset.Sha256.ToLowerInvariant(), asset.Length,
                    "fixture.pdf", SavedMediaKind.Other, ".pdf", asset.AssetId)
            ]));

        var error = await Assert.ThrowsAsync<StorageRelocationFileException>(() => f.Service.StartAsync(request, releaseSources: true,
            expectedTargetIdentity: confirmed.TargetIdentity, expectedSourceFingerprint: confirmed.SourceFingerprint));
        Assert.Equal(StorageRelocationIssueCode.InventoryChanged, error.Issue.Code);
        Assert.Null(await f.Service.GetStatusAsync());
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Target));
        Assert.Equal(Path.GetDirectoryName(archived), await f.DirectoryOfAsync(First));
        Assert.Equal(source, f.Imports.Read().Find(batchId)!.Directory);
        Assert.Equal(Bytes, File.ReadAllBytes(asset.Path));

        StorageRelocationPreview updated = await f.Service.PreviewAsync(request);
        Assert.True(updated.CanStart);
        Assert.NotEqual(confirmed.SourceFingerprint, updated.SourceFingerprint);
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.StartAsync(request, expectedTargetIdentity: updated.TargetIdentity,
            expectedSourceFingerprint: updated.SourceFingerprint)).State);
        Assert.NotEqual(source, f.Imports.Read().Find(batchId)!.Directory);
    }

    [Fact]
    public async Task ReplacingAConfirmedFileWithEqualBytesRequiresNewConfirmation()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        var request = f.Select(First);
        StorageRelocationPreview approved = await f.Service.PreviewAsync(request);
        Assert.True(approved.CanStart);
        f.CurrentRoot = f.Target;
        string replacement = Path.Combine(temp.Path, "replacement");
        File.Copy(source, replacement);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(source));
        File.Move(replacement, source, overwrite: true);

        var error = await Assert.ThrowsAsync<StorageRelocationFileException>(() => f.Service.StartAsync(request,
            expectedTargetIdentity: approved.TargetIdentity, expectedSourceFingerprint: approved.SourceFingerprint));
        Assert.Equal(StorageRelocationIssueCode.InventoryChanged, error.Issue.Code);
        Assert.Null(await f.Service.GetStatusAsync());
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticTransferReportsFailureAndCanResume(bool changedRoot)
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.PutWork(First, source, MediaWorkStatus.Waiting);
        f.CurrentRoot = f.Target;
        Assert.Equal(StorageRelocationState.WaitingForTransfers, (await f.Service.StartAsync(f.Select(First))).State);
        var retry = Assert.Single(f.Work.LoadMedia(Url(First), 1));
        Assert.True(f.Work.CommitMedia(retry with { Status = MediaWorkStatus.Succeeded, DueAt = null }));
        if (changedRoot) f.CurrentRoot = f.Source;
        else f.Service.BeforePublishForTests = _ => throw new InvalidOperationException("Injected failure");

        await f.Service.FollowUpOnceAsync();
        var blocked = new StorageRelocationJournal(f.Lease).Read()!;
        Assert.Equal(StorageRelocationState.Blocked, blocked.State);
        Assert.Contains(blocked.Findings, issue => issue.Code == (changedRoot
            ? StorageRelocationIssueCode.DeviceChanged : StorageRelocationIssueCode.IoFailure));
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));

        f.CurrentRoot = f.Target;
        f.Service.BeforePublishForTests = null;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.ResumeAsync()).State);
    }

    [Fact]
    public async Task PauseInterruptsBackgroundCopyBeforePublicationAndResumeFinishesIt()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.PutWork(First, source, MediaWorkStatus.Waiting);
        f.CurrentRoot = f.Target;
        Assert.Equal(StorageRelocationState.WaitingForTransfers, (await f.Service.StartAsync(f.Select(First))).State);
        var retry = Assert.Single(f.Work.LoadMedia(Url(First), 1));
        Assert.True(f.Work.CommitMedia(retry with { Status = MediaWorkStatus.Succeeded, DueAt = null }));

        Task<StorageRelocationStatus>? pause = null;
        f.Service.BeforePublishForTests = _ => pause = f.Service.PauseAsync();
        await f.Service.FollowUpOnceAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(pause);
        Assert.Equal(StorageRelocationState.Paused, (await pause).State);
        await f.Service.FollowUpOnceAsync();
        Assert.Equal(StorageRelocationState.Paused, (await f.Service.GetStatusAsync())!.State);
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.Empty(Directory.GetDirectories(f.Target, "meowchan-relocated-*"));

        f.Service.BeforePublishForTests = null;
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.ResumeAsync()).State);
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(await f.DirectoryOfAsync(First), "image.bin")));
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
    public async Task EndingUnswitchedStageKeepsReplacementAndReportsItsPath()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        using CancellationTokenSource cancellation = new();
        f.Service.BeforePublishForTests = _ => cancellation.Cancel();
        StorageRelocationStatus paused = await f.Service.StartAsync(f.Select(First), cancellation.Token);
        Assert.Equal(StorageRelocationState.Paused, paused.State);
        string stage = Assert.Single(Directory.GetDirectories(f.Target));
        string stagedFile = Path.Combine(stage, Path.GetFileName(source));
        Assert.Equal(Bytes, File.ReadAllBytes(stagedFile));

        byte[] replacement = [9, 8, 7, 6];
        string displaced = Path.Combine(temp.Path, "displaced");
        if (OperatingSystem.IsWindows())
        {
            f.Service.BeforeAbandonVerifiedFileForTests = path =>
            {
                if (path != stagedFile) return;
                File.Move(path, displaced);
                using FileStream incoming = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                incoming.Write(replacement);
            };
        }
        else File.WriteAllBytes(stagedFile, replacement);

        StorageRelocationStatus ended = await f.Service.EndAsync();
        Assert.Equal(StorageRelocationState.Completed, ended.State);
        Assert.Equal(0, ended.SwitchedBytes);
        Assert.Contains(ended.Findings, issue => issue.Code == StorageRelocationIssueCode.UnpublishedCopyRetained
            && issue.Path == (OperatingSystem.IsWindows() ? stagedFile : stage));
        Assert.Equal(replacement, File.ReadAllBytes(stagedFile));
        if (OperatingSystem.IsWindows()) Assert.Equal(Bytes, File.ReadAllBytes(displaced));
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.Equal(Bytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task RestartDoesNotPublishAnInterruptedCopyFragment()
    {
        using TempDirectory temp = new();
        string source;
        string fragment;
        byte[] partial = Bytes[..2];
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            source = await f.SeedAsync(First);
            f.CurrentRoot = f.Target;
            using CancellationTokenSource cancellation = new();
            f.Service.BeforePublishForTests = _ => cancellation.Cancel();
            Assert.Equal(StorageRelocationState.Paused, (await f.Service.StartAsync(f.Select(First), cancellation.Token)).State);
            string stage = Assert.Single(Directory.GetDirectories(f.Target));
            // Recreate the on-disk state left by a process exit during the copy.
            string copied = Path.Combine(stage, Path.GetFileName(source));
            File.Delete(copied);
            fragment = Path.Combine(stage, ".copy-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(fragment, partial);
        }

        await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
        StorageRelocationStatus blocked = await reopened.Service.ResumeAsync();
        Assert.Equal(StorageRelocationState.Blocked, blocked.State);
        Assert.Equal(0, blocked.SwitchedBytes);
        Assert.Contains(blocked.Findings, issue => issue.Code == StorageRelocationIssueCode.Collision && issue.Path == fragment);
        Assert.Equal(Path.GetDirectoryName(source), await reopened.DirectoryOfAsync(First));
        Assert.Equal(Path.GetDirectoryName(fragment), Assert.Single(Directory.GetDirectories(reopened.Target)));
        Assert.Equal(partial, File.ReadAllBytes(fragment));
        Assert.Equal(Bytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task ArchiveReadersWaitAcrossTheDurableRelocationSwitch()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(f.Profile);
        var deadline = TimeSpan.FromSeconds(10);
        TaskCompletionSource marked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim finish = new();
        f.Service.AfterSwitchMarkerForTests = () =>
        {
            marked.SetResult();
            Assert.True(finish.Wait(deadline));
        };
        Task<StorageRelocationStatus> switchTask = Task.Run(() => f.Service.StartAsync(f.Select(First)));
        Task<ArchiveThreadPage>? read = null;
        try
        {
            await marked.Task.WaitAsync(deadline);
            read = reader.ListThreadsAsync();
            Assert.True(SpinWait.SpinUntil(() => f.Lease.DatabaseGate.WaitingReaders > 0, deadline));
            Assert.False(read.IsCompleted);
        }
        finally { finish.Set(); }
        StorageRelocationStatus status = await switchTask.WaitAsync(deadline);
        Assert.Equal(StorageRelocationState.Completed, status.State);
        Assert.True(status.SwitchedBytes > 0);
        Assert.Single((await read!.WaitAsync(deadline)).Items);
        Assert.NotEqual(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.True(File.Exists(source));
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

    [Theory]
    [InlineData("contents")]
    [InlineData("parent")]
    [InlineData("journal")]
    public async Task DirectoryFlushFailureStopsBeforeTheFirstCatalogSwitch(string interrupt)
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        bool interrupted = false;
        f.Service.BeforeDirectoryFlushForTests = path =>
        {
            string boundary = path == f.Target ? "parent" : path != f.Profile ? "contents"
                : new StorageRelocationJournal(f.Lease).Read()?.Current?.Switching == true ? "journal" : "checkpoint";
            if (!interrupted && boundary == interrupt)
            {
                interrupted = true;
                throw new IOException("Directory fsync interrupted");
            }
        };
        Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
        Assert.True(interrupted);
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.ResumeAsync()).State);
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine((await f.DirectoryOfAsync(First))!, Path.GetFileName(source))));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EarlyCheckpointAcquiresVolumeEvidenceOnlyForTheExactRecordedDirectory(bool wrongDevice, bool atCurrentName)
    {
        using TempDirectory temp = new();
        string profile = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(temp.Path, "B")).FullName;
        string profileId = ProfileDirectoryIdentity.Capture(profile).RelocationToken;
        string targetId = ProfileDirectoryIdentity.Capture(target).RelocationToken;
        if (wrongDevice) targetId = (targetId[0] == '0' ? "1" : "0") + targetId[1..];
        // Compact d92abd94b envelope at the original name. No volume IDs or confirmed directory list existed.
        string json = $$"""
            {"version":1,"id":"ec01eb65-5dc8-4721-9eb3-55ea0e105656","request":{"destinationRoot":{{System.Text.Json.JsonSerializer.Serialize(target)}},"scope":1,"threads":null,"includeBooru":false,"previousRoot":null},"profileIdentity":"{{profileId}}","targetIdentity":"{{targetId}}","sourceIdentities":{},"selection":{"threads":[],"workUrls":[],"booru":[],"imports":[]},"completed":[],"current":null,"state":3,"releaseRequested":false,"findings":[]}
            """;
        string old = Path.Combine(profile, StorageRelocationJournal.LegacyFileName);
        string current = Path.Combine(profile, StorageRelocationJournal.FileName);
        File.WriteAllText(atCurrentName ? current : old, json);
        byte[]? migrated = null;
        for (int start = 0; start < 2; start++)
        {
            await using Fixture f = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
            var checkpoint = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(f.Lease).Read());
            Assert.Equal(StorageRelocationState.Paused, checkpoint.State);
            Assert.Null(checkpoint.Selection.Directories);
            if (!atCurrentName) Assert.Equal(json, File.ReadAllText(old));
            if (wrongDevice)
            {
                Assert.Null(checkpoint.ProfileVolume);
                Assert.Null(checkpoint.TargetVolume);
                Assert.Equal(atCurrentName, File.Exists(current));
                if (atCurrentName) Assert.Equal(json, File.ReadAllText(current));
                Assert.Empty(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
            }
            else
            {
                Assert.NotNull(checkpoint.TargetVolume);
                Assert.Equal(DownloadVolumeIdentity.Read(target, true), checkpoint.TargetVolume);
                Assert.Equal(DownloadVolumeIdentity.Read(profile, true), checkpoint.ProfileVolume);
                if (atCurrentName)
                {
                    string backup = Assert.Single(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
                    Assert.Equal(json, File.ReadAllText(backup));
                    using FileStream stream = File.OpenRead(backup);
                    Assert.True(StorageRelocationJournal.IsLocalMetadata(Path.GetFileName(backup), stream));
                }
                migrated ??= File.ReadAllBytes(current);
                Assert.Equal(migrated, File.ReadAllBytes(current));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreVolumeCopyingStageMigratesVolumesOnceAndRefusesMismatchedStageDirectory(bool mismatchedStage)
    {
        using TempDirectory temp = new();
        string journalPath;
        byte[] before;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            string source = await f.SeedAsync(First);
            f.PutWork(First, source, MediaWorkStatus.Succeeded);
            f.CurrentRoot = f.Target;
            f.Service.BeforePublishForTests = _ => throw new IOException("Interrupted before target publish");
            Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
            var store = new StorageRelocationJournal(f.Lease);
            var journal = Assert.IsType<RelocationJournal>(store.Read());
            var stage = Assert.IsType<RelocationStage>(journal.Current);
            string stageIdentity = mismatchedStage
                ? (stage.TargetIdentity[0] == '0' ? "1" : "0") + stage.TargetIdentity[1..]
                : stage.TargetIdentity;
            using var writer = f.Lease.Admission.EnterStoreWriter();
            store.Write(journal with
            {
                ProfileVolume = null,
                TargetVolume = null,
                State = mismatchedStage ? StorageRelocationState.Paused : StorageRelocationState.Copying,
                Current = stage with { TargetIdentity = stageIdentity }
            }, writer);
            journalPath = Path.Combine(f.Profile, StorageRelocationJournal.FileName);
            before = File.ReadAllBytes(journalPath);
        }

        byte[]? migrated = null;
        for (int start = 0; start < 2; start++)
        {
            await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
            var checkpoint = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(reopened.Lease).Read());
            Assert.Equal(StorageRelocationState.Paused, checkpoint.State);
            if (mismatchedStage)
            {
                Assert.Null(checkpoint.ProfileVolume);
                Assert.Null(checkpoint.TargetVolume);
                Assert.Equal(before, File.ReadAllBytes(journalPath));
                Assert.Empty(Directory.GetFiles(reopened.Profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
            }
            else
            {
                Assert.Equal(DownloadVolumeIdentity.Read(reopened.Profile, true), checkpoint.ProfileVolume);
                Assert.Equal(DownloadVolumeIdentity.Read(reopened.Target, true), checkpoint.TargetVolume);
                string backup = Assert.Single(Directory.GetFiles(reopened.Profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
                Assert.Equal(before, File.ReadAllBytes(backup));
                migrated ??= File.ReadAllBytes(journalPath);
                Assert.Equal(migrated, File.ReadAllBytes(journalPath));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchingAfterDeviceRenumberingRequiresTheRecordedVolume(bool sameVolume)
    {
        if (!ProfileDirectoryIdentity.UsesBootLocalDeviceNumber) return;
        using TempDirectory temp = new();
        string source;
        string target;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            source = await f.SeedAsync(First);
            f.PutWork(First, source, MediaWorkStatus.Succeeded);
            f.CurrentRoot = f.Target;
            f.Service.AfterSwitchMarkerForTests = () => throw new IOException("Interrupted after Switching");
            Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
            var store = new StorageRelocationJournal(f.Lease);
            var journal = Assert.IsType<RelocationJournal>(store.Read());
            var stage = Assert.IsType<RelocationStage>(journal.Current);
            target = stage.Target(f.Target);
            Assert.Equal(DownloadVolumeIdentity.Read(f.Target, true), journal.TargetVolume);
            Assert.NotNull(journal.TargetVolume);
            using var writer = f.Lease.Admission.EnterStoreWriter();
            store.Write(journal with {
                TargetIdentity = OldDevice(journal.TargetIdentity),
                Current = stage with { TargetIdentity = OldDevice(stage.TargetIdentity) },
                TargetVolume = sameVolume ? journal.TargetVolume : "fixture:other"
            }, writer);
        }

        if (sameVolume)
        {
            await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
            Assert.Equal(target, await reopened.DirectoryOfAsync(First));
            Assert.Equal(StorageRelocationState.Completed, (await reopened.Service.ResumeAsync()).State);
        }
        else await Assert.ThrowsAsync<StorageRelocationTargetRecoveryException>(() => Fixture.OpenAsync(temp.Path, configuredTarget: true));
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(target, Path.GetFileName(source))));
        Assert.Equal(Bytes, File.ReadAllBytes(source));

        static string OldDevice(string token) => "ffffffffffffffff" + token[16..];
    }

    [Fact]
    public async Task LegacyJournalMigratesVolumesBeforeRemountAndStillRefusesUnverifiedLegacyRemount()
    {
        if (!ProfileDirectoryIdentity.UsesBootLocalDeviceNumber) return;
        using TempDirectory temp = new();
        string source;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            source = await f.SeedAsync(First);
            f.PutWork(First, source, MediaWorkStatus.Succeeded);
            f.CurrentRoot = f.Target;
            f.Service.BeforePublishForTests = _ => throw new IOException("Interrupted before target publish");
            Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
            var store = new StorageRelocationJournal(f.Lease);
            var journal = Assert.IsType<RelocationJournal>(store.Read());
            using var writer = f.Lease.Admission.EnterStoreWriter();
            // Simulate a pre-volume journal created by an older build.
            store.Write(journal with { TargetVolume = null, ProfileVolume = null }, writer);
        }

        // Startup on the original mount verifies strict identity and records the durable volume IDs once.
        await using (Fixture migrated = await Fixture.OpenAsync(temp.Path, configuredTarget: true))
        {
            var store = new StorageRelocationJournal(migrated.Lease);
            var journal = Assert.IsType<RelocationJournal>(store.Read());
            var stage = Assert.IsType<RelocationStage>(journal.Current);
            Assert.Equal(DownloadVolumeIdentity.Read(migrated.Profile, true), journal.ProfileVolume);
            Assert.Equal(DownloadVolumeIdentity.Read(migrated.Target, true), journal.TargetVolume);
            Assert.NotNull(journal.ProfileVolume);
            Assert.NotNull(journal.TargetVolume);

            // Simulate a subsequent Linux remount that renumbers both profile and target devices.
            using var writer = migrated.Lease.Admission.EnterStoreWriter();
            store.Write(journal with
            {
                ProfileIdentity = OldDevice(journal.ProfileIdentity),
                TargetIdentity = OldDevice(journal.TargetIdentity),
                Current = stage with { TargetIdentity = OldDevice(stage.TargetIdentity) }
            }, writer);
        }

        await using (Fixture remounted = await Fixture.OpenAsync(temp.Path, configuredTarget: true))
        {
            StorageRelocationStatus? status = await remounted.Service.GetStatusAsync();
            Assert.NotNull(status);
            Assert.Equal(StorageRelocationState.Completed, (await remounted.Service.ResumeAsync()).State);
            Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine((await remounted.DirectoryOfAsync(First))!, Path.GetFileName(source))));
        }

        // Without prior migration, a legacy journal whose device already changed must remain rejected.
        using TempDirectory unmigrated = new();
        await using (Fixture f = await Fixture.OpenAsync(unmigrated.Path))
        {
            string unmigratedSource = await f.SeedAsync(First);
            f.PutWork(First, unmigratedSource, MediaWorkStatus.Succeeded);
            f.CurrentRoot = f.Target;
            f.Service.AfterSwitchMarkerForTests = () => throw new IOException("Interrupted after Switching");
            Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
            var store = new StorageRelocationJournal(f.Lease);
            var journal = Assert.IsType<RelocationJournal>(store.Read());
            var stage = Assert.IsType<RelocationStage>(journal.Current);
            using var writer = f.Lease.Admission.EnterStoreWriter();
            store.Write(journal with
            {
                TargetVolume = null,
                TargetIdentity = OldDevice(journal.TargetIdentity),
                Current = stage with { TargetIdentity = OldDevice(stage.TargetIdentity) }
            }, writer);
        }
        await Assert.ThrowsAsync<StorageRelocationTargetRecoveryException>(() => Fixture.OpenAsync(unmigrated.Path, configuredTarget: true));

        static string OldDevice(string token) => "ffffffffffffffff" + token[16..];
    }

    [Fact]
    public async Task SwitchingLegacyJournalWithRenumberedProfileExplainsRecoveryWithoutChangingTheCheckpoint()
    {
        if (!ProfileDirectoryIdentity.UsesBootLocalDeviceNumber) return;
        using TempDirectory temp = new();
        string checkpoint;
        string source;
        string target;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            source = await f.SeedAsync(First);
            f.PutWork(First, source, MediaWorkStatus.Succeeded);
            f.CurrentRoot = f.Target;
            f.Service.AfterSwitchMarkerForTests = () => throw new IOException("Interrupted after Switching");
            Assert.Equal(StorageRelocationState.Blocked, (await f.Service.StartAsync(f.Select(First))).State);
            var journal = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(f.Lease).Read());
            var stage = Assert.IsType<RelocationStage>(journal.Current);
            Assert.True(stage.Switching);
            target = Path.Combine(stage.Target(f.Target), Path.GetFileName(source));
            checkpoint = Path.Combine(f.Profile, StorageRelocationJournal.FileName);
        }

        // Simulate the old writer's journal and a changed device number without weakening the current writer's ownership guard.
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(checkpoint))!.AsObject();
        string profileIdentity = json["profileIdentity"]!.GetValue<string>();
        json.Remove("profileVolume");
        json.Remove("targetVolume");
        json["profileIdentity"] = (profileIdentity[0] == '0' ? "1" : "0") + profileIdentity[1..];
        File.WriteAllText(checkpoint, json.ToJsonString());
        byte[] before = File.ReadAllBytes(checkpoint);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Fixture.OpenAsync(temp.Path, configuredTarget: true));
        Assert.Contains(OperatingSystem.IsMacOS() ? "macOS remount" : "Linux remount", error.Message, StringComparison.Ordinal);
        Assert.Contains("verified pre-transfer backup", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(checkpoint));
        Assert.Equal(Bytes, File.ReadAllBytes(source));
        Assert.Equal(Bytes, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task CurrentAndFreshlySelectedDestinationPreviewsRequireTheVerifiedVolume()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        await f.SeedAsync(First);
        StorageRelocationRequest request = f.Select(First);
        DownloadRootBinding verified = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(f.Target));
        DownloadRootBinding unavailable = verified with { Volume = "fixture:other-volume" };

        f.ConfirmedRoot = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(f.Source));
        StorageRelocationPreview proposed = await f.Service.PreviewAsync(request, verifiedRoot: verified);
        Assert.True(proposed.CanStart);
        Assert.Single(proposed.Candidates);
        Assert.NotNull(proposed.TargetIdentity);
        AssertDeviceChanged(await f.Service.PreviewAsync(request, verifiedRoot: unavailable));

        f.CurrentRoot = f.Target;
        f.ConfirmedRoot = unavailable;
        AssertDeviceChanged(await f.Service.PreviewAsync(request));
        var rejected = await Assert.ThrowsAsync<StorageRelocationFileException>(() => f.Service.StartAsync(request));
        Assert.Equal(StorageRelocationIssueCode.DeviceChanged, rejected.Issue.Code);
        Assert.Null(await f.Service.GetStatusAsync());
        Assert.Empty(Directory.GetFileSystemEntries(f.Target));

        f.ConfirmedRoot = verified;
        Assert.Equal(proposed.TargetIdentity, (await f.Service.PreviewAsync(request)).TargetIdentity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedDestinationBetweenPreviewsOrBeforeStartRemainsUntouched(bool secondPreviewBeforeReplacement)
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);
        f.CurrentRoot = f.Target;
        f.ConfirmedRoot = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(f.Target));
        StorageRelocationRequest request = f.Select(First);
        StorageRelocationPreview preview = await f.Service.PreviewAsync(request);
        Assert.True(preview.CanStart);
        Assert.NotNull(preview.TargetIdentity);
        if (secondPreviewBeforeReplacement)
        {
            StorageRelocationPreview current = await f.Service.PreviewAsync(request, expectedTargetIdentity: preview.TargetIdentity);
            Assert.True(current.CanStart);
            Assert.Equal(preview.TargetIdentity, current.TargetIdentity);
        }

        string detached = Path.Combine(temp.Path, "detached");
        Directory.Move(f.Target, detached);
        Directory.CreateDirectory(f.Target);
        // A different directory on the same volume keeps the saved binding and capacity valid.
        StorageRelocationPreview replacement = await f.Service.PreviewAsync(request);
        Assert.True(replacement.CanStart);
        Assert.Equal(preview.Bytes, replacement.Bytes);
        Assert.Equal(preview.AvailableBytes, replacement.AvailableBytes);
        Assert.Equal(preview.Findings.ToArray(), replacement.Findings.ToArray());
        Assert.NotEqual(preview.TargetIdentity, replacement.TargetIdentity);
        if (!secondPreviewBeforeReplacement)
            AssertDeviceChanged(await f.Service.PreviewAsync(request, expectedTargetIdentity: preview.TargetIdentity));

        var rejected = await Assert.ThrowsAsync<StorageRelocationFileException>(() => f.Service.StartAsync(request,
            releaseSources: true, expectedTargetIdentity: preview.TargetIdentity));
        Assert.Equal(StorageRelocationIssueCode.DeviceChanged, rejected.Issue.Code);
        Assert.Null(await f.Service.GetStatusAsync());
        Assert.Empty(Directory.GetFileSystemEntries(f.Target));
        Assert.Empty(Directory.GetFileSystemEntries(detached));
        Assert.Equal(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
        Assert.Equal(Bytes, File.ReadAllBytes(source));

        Directory.Delete(f.Target);
        Directory.Move(detached, f.Target);
        StorageRelocationStatus moved = await f.Service.StartAsync(request, expectedTargetIdentity: preview.TargetIdentity);
        Assert.Equal(StorageRelocationState.Completed, moved.State);
        Assert.True(moved.SwitchedBytes > 0);
    }

    private static void AssertDeviceChanged(StorageRelocationPreview preview)
    {
        Assert.False(preview.CanStart);
        Assert.Contains(preview.Findings, issue => issue.Code == StorageRelocationIssueCode.DeviceChanged && issue.BlocksStart);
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
        Assert.Contains(changedDevice.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
            && issue.Detail.Contains("unavailable or changed", StringComparison.Ordinal));
        Assert.True(File.Exists(source));
        Directory.Delete(f.Target);
        Directory.Move(detached, f.Target);

        string target = Path.Combine(await f.DirectoryOfAsync(First), Path.GetFileName(source));
        File.WriteAllBytes(target, [144, 89, 33, 21]);
        StorageRelocationStatus changedBytes = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, changedBytes.ReleasedBytes);
        Assert.Contains(changedBytes.Findings, issue => issue.Code == StorageRelocationIssueCode.ProtectedSource
            && issue.Detail.Contains("checksum failed", StringComparison.Ordinal));
        Assert.Equal(Bytes, File.ReadAllBytes(source));

        File.WriteAllBytes(target, Bytes);
        StorageRelocationStatus verified = await f.Service.ReleaseSourcesAsync();
        Assert.Equal(0, verified.ReleasedBytes);
        Assert.Equal(Bytes, File.ReadAllBytes(source));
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

    [Fact]
    public async Task PreviousRootEqualToDestinationAndAbsentPreviousRootAllowStagedRelocation()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string source = await f.SeedAsync(First);

        // B1a: After saving the new default root B, managing storage with PreviousRoot == DestinationRoot (or null) must preview and start cleanly.
        f.CurrentRoot = f.Target;
        StorageRelocationRequest samePrevious = new(f.Target, StorageRelocationScope.SelectedThreads, [First], PreviousRoot: f.Target);
        StorageRelocationPreview previewSame = await f.Service.PreviewAsync(samePrevious);
        Assert.True(previewSame.CanStart, string.Join(" | ", previewSame.Findings));
        Assert.DoesNotContain(previewSame.Findings, issue => issue.Code == StorageRelocationIssueCode.UnsafePath);
        Assert.Single(previewSame.Candidates);

        StorageRelocationPreview previewNull = await f.Service.PreviewAsync(samePrevious with { PreviousRoot = null });
        Assert.True(previewNull.CanStart, string.Join(" | ", previewNull.Findings));

        // B1b: An absent non-overlapping PreviousRoot must not block migrating candidates from another valid root.
        string absentUnrelated = Path.Combine(temp.Path, "detached-old-root");
        StorageRelocationPreview previewAbsent = await f.Service.PreviewAsync(samePrevious with { PreviousRoot = absentUnrelated });
        Assert.True(previewAbsent.CanStart, string.Join(" | ", previewAbsent.Findings));
        Assert.DoesNotContain(previewAbsent.Findings, issue => issue.Code == StorageRelocationIssueCode.DeviceChanged);

        // An absent overlapping PreviousRoot must still fail closed with UnsafePath.
        string absentNested = Path.Combine(f.Target, "nested-missing");
        StorageRelocationPreview previewNested = await f.Service.PreviewAsync(samePrevious with { PreviousRoot = absentNested });
        Assert.False(previewNested.CanStart);
        Assert.Contains(previewNested.Findings, issue => issue.Code == StorageRelocationIssueCode.UnsafePath && issue.BlocksStart);

        StorageRelocationStatus moved = await f.Service.StartAsync(samePrevious with { PreviousRoot = null });
        Assert.Equal(StorageRelocationState.Completed, moved.State);
        Assert.NotEqual(Path.GetDirectoryName(source), await f.DirectoryOfAsync(First));
    }

    [Fact]
    public async Task SwitchUpdatesPrivateTagLocalOccurrencesAndTagQueueDirectories()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);

        // 1. Loose file in an archived thread (no matching attachment row -> loose local tag target).
        MediaCommitResult loose = await f.CommitAsync(First, "loose.bin", "901");
        string threadDir = Path.GetDirectoryName(loose.Path)!;
        await f.RegisterAsync(First, threadDir);

        // 2. Manual import batch.
        Guid batchId = Guid.NewGuid(), itemId = Guid.NewGuid();
        string importDir = ManualImportIdentity.BatchDirectory(f.Source, batchId);
        string importFile = ManualImportIdentity.RequestedFileName(itemId, ".pdf");
        MediaCommitResult imported = await f.CommitAtAsync(Second, Path.Combine(importDir, importFile),
            ManualImportIdentity.MediaIdentifier(itemId));
        f.PutImport(new(batchId, "Tagged import", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            ManualImportBatchState.Completed, importDir, null, true, false, [], true, [
                new(itemId, ManualImportItemState.Committed, imported.Sha256.ToLowerInvariant(), imported.Length,
                    "tagged.pdf", SavedMediaKind.Other, ".pdf", imported.AssetId)
            ]));

        // 3. Linked Booru original.
        BooruPostKey booruKey = BooruPostKey.FromLegacy("danbooru", "777");
        string booruDir = Path.Combine(f.Source, "danbooru", "777");
        MediaCommitResult booruMedia = await f.CommitAtAsync(Second, Path.Combine(booruDir, "777.png"),
            BooruMediaIdentity.MediaIdentifier("777"));
        f.Booru.UpsertPost(new("danbooru", "777", BooruPostClaimPresence.None), DateTimeOffset.UtcNow);
        f.Booru.LinkLocalAsset("danbooru", "777", booruMedia.AssetId!, booruMedia.Path);

        // Tag all three in private-tags.json and enqueue all three in tag-queue.json.
        PrivateTagStore tagStore = new(f.Profile, f.Lease);
        TagQueueStore queueStore = new(f.Profile, f.Lease);
        ResourceId importThread = ManualImportIdentity.Thread(batchId);
        ResourceId booruThread = BooruMediaIdentity.Thread(booruKey);
        Assert.True(LocalMediaObservation.TryCreate(First, threadDir, Path.GetFileName(loose.Path),
            loose.AssetId, loose.Length, loose.Sha256, out LocalMediaObservation? obsThread));
        Assert.True(LocalMediaObservation.TryCreate(importThread, importDir, importFile,
            imported.AssetId, imported.Length, imported.Sha256, out LocalMediaObservation? obsImport));
        Assert.True(LocalMediaObservation.TryCreate(booruThread, booruDir, "777.png",
            booruMedia.AssetId, booruMedia.Length, booruMedia.Sha256, out LocalMediaObservation? obsBooru));

        PrivateTagCommit tag = tagStore.Define("relocated-tag");
        tagStore.SetMediaSubjects(tag.Tag, [
            new MediaTagSubject.Local(obsThread!, null),
            new MediaTagSubject.Local(obsImport!, null),
            new MediaTagSubject.Local(obsBooru!, null)
        ], assigned: true);
        queueStore.Add([
            new TagQueueItem(First, threadDir, loose.AssetId!, loose.Sha256.ToLowerInvariant(), loose.Length,
                "901", "original", null, null, null, null, false, Path.GetFileName(loose.Path), "loose.bin",
                SavedMediaKind.Other, TagQueueState.Open, DateTimeOffset.UtcNow),
            new TagQueueItem(importThread, importDir, imported.AssetId!, imported.Sha256.ToLowerInvariant(), imported.Length,
                ManualImportIdentity.MediaIdentifier(itemId), ManualImportIdentity.Variant, null, null,
                ManualImportIdentity.Format(itemId), null, false, importFile, "tagged.pdf",
                SavedMediaKind.Other, TagQueueState.Open, DateTimeOffset.UtcNow),
            new TagQueueItem(booruThread, booruDir, booruMedia.AssetId!, booruMedia.Sha256.ToLowerInvariant(), booruMedia.Length,
                BooruMediaIdentity.MediaIdentifier("777"), BooruOriginalDownloadPlan.Variant, null, null,
                null, "777", false, "777.png", "777.png",
                SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UtcNow)
        ]);

        f.CurrentRoot = f.Target;
        StorageRelocationStatus status = await f.Service.StartAsync(new(f.Target, StorageRelocationScope.AllManaged,
            IncludeBooru: true, PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Completed, status.State);

        string newThreadDir = await f.DirectoryOfAsync(First);
        string newImportDir = Assert.Single(f.Imports.Read().Batches).Directory;
        string newBooruDir = Path.GetDirectoryName(Assert.Single(f.Booru.Read().Posts).LocalPath!)!;
        Assert.NotEqual(threadDir, newThreadDir);
        Assert.NotEqual(importDir, newImportDir);
        Assert.NotEqual(booruDir, newBooruDir);

        PrivateTagStoreSnapshot tagsAfter = tagStore.ReadSnapshot();
        Assert.Equal(3, tagsAfter.LocalRegistry.Occurrences.Count);
        Assert.Equal(newThreadDir, tagsAfter.LocalRegistry.Occurrences.Single(o => o.Locator.Thread == First).Locator.Directory);
        Assert.Equal(newImportDir, tagsAfter.LocalRegistry.Occurrences.Single(o => o.Locator.Thread == importThread).Locator.Directory);
        Assert.Equal(newBooruDir, tagsAfter.LocalRegistry.Occurrences.Single(o => o.Locator.Thread == booruThread).Locator.Directory);

        LocalMediaTagInspection inspection = await LocalMediaTagRevalidation.InspectAsync(
            tagsAfter,
            token => ArchiveReader.OpenAsync(f.Profile, token),
            (dir, token) => MediaAssetReader.OpenAsync(dir, token),
            CancellationToken.None,
            () => f.Imports.Read(),
            () => f.Booru.Read());
        Assert.Empty(inspection.Orphans);
        Assert.Equal(0, inspection.UncheckedFiles);

        TagQueueSnapshot queueAfter = queueStore.Read();
        Assert.Equal(newThreadDir, queueAfter.Items.Single(i => i.Thread == First).Directory);
        Assert.Equal(newImportDir, queueAfter.Items.Single(i => i.Thread == importThread).Directory);
        Assert.Equal(newBooruDir, queueAfter.Items.Single(i => i.Thread == booruThread).Directory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TagQueueDomainRefusalPrecedesSwitchMarkerAndAllReferenceWrites(bool newerBackup)
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        MediaCommitResult media = await f.CommitAsync(First, "loose.bin");
        string source = Path.GetDirectoryName(media.Path)!;
        await f.RegisterAsync(First, source);
        string name = Path.GetFileName(media.Path);
        Assert.True(LocalMediaObservation.TryCreate(First, source, name, media.AssetId, media.Length, media.Sha256,
            out LocalMediaObservation? observation));
        PrivateTagStore tags = new(f.Profile, f.Lease);
        tags.SetMediaSubjects(tags.Define("local").Tag, [new MediaTagSubject.Local(observation!, null)], assigned: true);
        TagQueueStore queue = new(f.Profile, f.Lease);
        Assert.Equal(1, queue.Add([new(First, source, media.AssetId!, media.Sha256.ToLowerInvariant(), media.Length,
            "41", "original", null, null, null, null, false, name, name, SavedMediaKind.Other,
            TagQueueState.Open, DateTimeOffset.UtcNow)]).Added);
        string tagFile = Path.Combine(f.Profile, PrivateTagStore.FileName);
        string queueFile = Path.Combine(f.Profile, TagQueueStore.FileName);
        byte[] tagBytes = File.ReadAllBytes(tagFile), queueBytes = File.ReadAllBytes(queueFile);
        string incompatibleFile = newerBackup ? queueFile + ".bak" : queueFile;
        File.WriteAllText(incompatibleFile, """{"Version":99}""");
        byte[] incompatibleBytes = File.ReadAllBytes(incompatibleFile);

        f.CurrentRoot = f.Target;
        StorageRelocationStatus blocked = await f.Service.StartAsync(f.Select(First));
        Assert.Equal(StorageRelocationState.Blocked, blocked.State);
        Assert.Equal(0, blocked.SwitchedBytes);
        RelocationJournal journal = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(f.Lease).Read());
        Assert.True(journal.Current is { Copied: true, Switching: false });
        Assert.Equal(source, await f.DirectoryOfAsync(First));
        Assert.Equal(tagBytes, File.ReadAllBytes(tagFile));
        Assert.Equal(incompatibleBytes, File.ReadAllBytes(incompatibleFile));
        if (newerBackup) Assert.Equal(queueBytes, File.ReadAllBytes(queueFile));
        Assert.Equal(Bytes, File.ReadAllBytes(media.Path));

        if (newerBackup) File.Delete(incompatibleFile);
        else File.WriteAllBytes(queueFile, queueBytes);
        Assert.Equal(StorageRelocationState.Completed, (await f.Service.ResumeAsync()).State);
        string target = await f.DirectoryOfAsync(First);
        Assert.NotEqual(source, target);
        Assert.Equal(target, Assert.Single(tags.ReadSnapshot().LocalRegistry.Occurrences).Locator.Directory);
        Assert.Equal(target, Assert.Single(queue.Read().Items).Directory);
        Assert.Equal(Bytes, File.ReadAllBytes(media.Path));
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(target, name)));
    }

    [Fact]
    public async Task NonBlockingFindingsCompleteVisiblyAndEndAsyncUnblocksStoppedOperation()
    {
        using TempDirectory temp = new();
        await using Fixture f = await Fixture.OpenAsync(temp.Path);
        string live = await f.SeedAsync(First);
        string missingDir = Path.Combine(f.Source, "stub", "g", "999");
        await f.RegisterAsync(new("stub", "g", "999"), missingDir);
        string looseOnlyDir = Directory.CreateDirectory(Path.Combine(f.Source, "stub", "g", "998")).FullName;
        File.WriteAllText(Path.Combine(looseOnlyDir, "stray.txt"), "no manifest");
        await f.RegisterAsync(new("stub", "g", "998"), looseOnlyDir);

        f.CurrentRoot = f.Target;
        StorageRelocationStatus completed = await f.Service.StartAsync(new(f.Target, StorageRelocationScope.AllManaged, PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Completed, completed.State);
        Assert.Contains(completed.Findings, issue => issue.Code == StorageRelocationIssueCode.MissingMedia);
        Assert.Contains(completed.Findings, issue => issue.Code == StorageRelocationIssueCode.UnresolvedReference);
        Assert.NotEqual(Path.GetDirectoryName(live), await f.DirectoryOfAsync(First));

        // Now verify EndAsync unblocks a Blocked operation and allows starting a new relocation to C.
        string second = await f.SeedAsync(Second);
        string thirdRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        f.CurrentRoot = thirdRoot;
        string? blocker = null;
        f.Service.BeforePublishForTests = path =>
        {
            blocker = Directory.CreateDirectory(path).FullName;
            File.WriteAllText(Path.Combine(path, "occupied"), "keep");
        };
        StorageRelocationStatus blocked = await f.Service.StartAsync(new(thirdRoot, StorageRelocationScope.SelectedThreads, [Second], PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Blocked, blocked.State);

        StorageRelocationStatus ended = await f.Service.EndAsync();
        Assert.Equal(StorageRelocationState.Completed, ended.State);
        Assert.Contains(ended.Findings, issue => issue.Code == StorageRelocationIssueCode.StoppedByUser);
        Assert.Equal(Path.GetDirectoryName(second), await f.DirectoryOfAsync(Second));

        f.Service.BeforePublishForTests = null;
        string fourthRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "D")).FullName;
        f.CurrentRoot = fourthRoot;
        StorageRelocationStatus next = await f.Service.StartAsync(new(fourthRoot, StorageRelocationScope.SelectedThreads, [Second], PreviousRoot: f.Source));
        Assert.Equal(StorageRelocationState.Completed, next.State);
        Assert.NotEqual(Path.GetDirectoryName(second), await f.DirectoryOfAsync(Second));
        Assert.True(File.Exists(Path.Combine(blocker!, "occupied")));
    }

    [Fact]
    public async Task CopiedProfileWithCompletedJournalStartsCleanlyAndAllowsNextRelocation()
    {
        using TempDirectory temp = new();
        string secondMedia;
        await using (Fixture f = await Fixture.OpenAsync(temp.Path))
        {
            _ = await f.SeedAsync(First);
            secondMedia = await f.SeedAsync(Second);
            f.CurrentRoot = f.Target;
            Assert.Equal(StorageRelocationState.Completed, (await f.Service.StartAsync(f.Select(First))).State);
        }

        // Copy the profile directory to a brand-new inode (different ProfileDirectoryIdentity).
        string copiedRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "copied-root")).FullName;
        string copiedProfile = Directory.CreateDirectory(Path.Combine(copiedRoot, "profile")).FullName;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(temp.Path, "profile")))
            File.Copy(file, Path.Combine(copiedProfile, Path.GetFileName(file)));
        string nextTarget = Directory.CreateDirectory(Path.Combine(copiedRoot, "B")).FullName;

        await using Fixture reopened = await Fixture.OpenAsync(copiedRoot, configuredTarget: true);
        StorageRelocationStatus? recovered = await reopened.Service.GetStatusAsync();
        Assert.NotNull(recovered);
        Assert.Equal(StorageRelocationState.Completed, recovered!.State);

        StorageRelocationStatus next = await reopened.Service.StartAsync(new(nextTarget, StorageRelocationScope.SelectedThreads, [Second]));
        Assert.Equal(StorageRelocationState.Completed, next.State);
        Assert.NotEqual(Path.GetDirectoryName(secondMedia), await reopened.DirectoryOfAsync(Second));
    }

    [Fact]
    public async Task LegacyReleaseMarkerDoesNotAuthorizeDeletionEvenInTheOwningProfile()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string journalPath = Path.Combine(profile, StorageRelocationJournal.FileName);
        string targetRoot;
        RelocationStage stage;
        Guid operationId;
        await using (Fixture owner = await Fixture.OpenAsync(temp.Path))
        {
            string source = await owner.SeedAsync(First);
            targetRoot = owner.CurrentRoot = owner.Target;
            StorageRelocationStatus completed = await owner.Service.StartAsync(owner.Select(First));
            Assert.Equal(StorageRelocationState.Completed, completed.State);
            operationId = completed.OperationId;

            // Persist the checkpoint left by interruption after the release
            // marker and before the first deletion. Keep real A/B files and references.
            StorageRelocationJournal store = new(owner.Lease);
            RelocationJournal journal = Assert.IsType<RelocationJournal>(store.Read());
            Assert.Null(journal.Current);
            stage = Assert.Single(journal.Completed) with { Releasing = true };
            Assert.False(stage.Released);
            Assert.Contains(stage.Files, file => Path.Combine(stage.Source, file.Name) == source);
            using ProfileAdmissionToken admission = owner.Lease.Admission.EnterStoreWriter();
            store.Write(journal with { ReleaseRequested = true, Completed = [stage] }, admission);
        }

        var files = stage.Files.Select(file =>
        {
            string source = Path.Combine(stage.Source, file.Name);
            return (Source: source, Target: Path.Combine(stage.Target(targetRoot), file.Name), Content: File.ReadAllBytes(source));
        }).ToArray();
        byte[] checkpoint = File.ReadAllBytes(journalPath);
        string copiedRoot = Path.Combine(temp.Path, "copied-root");
        string copiedProfile = Directory.CreateDirectory(Path.Combine(copiedRoot, "profile")).FullName;
        foreach (string file in Directory.EnumerateFiles(profile))
            File.Copy(file, Path.Combine(copiedProfile, Path.GetFileName(file)));

        await using (Fixture copy = await Fixture.OpenAsync(copiedRoot))
        {
            copy.CurrentRoot = targetRoot; // Pass the destination check against the actual B.
            StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await copy.Service.GetStatusAsync());
            Assert.Equal(operationId, status.OperationId);
            Assert.Equal(StorageRelocationState.Completed, status.State);
            Assert.True(status.ReleaseRequested);
            Assert.True(status.ProtectedBytes > 0);
            await Assert.ThrowsAsync<InvalidDataException>(() => copy.Service.ResumeAsync());
            Assert.Equal(checkpoint, File.ReadAllBytes(journalPath));
            Assert.Equal(checkpoint, File.ReadAllBytes(Path.Combine(copiedProfile, StorageRelocationJournal.FileName)));
            foreach (var file in files)
            {
                Assert.Equal(file.Content, File.ReadAllBytes(file.Source));
                Assert.Equal(file.Content, File.ReadAllBytes(file.Target));
            }
        }

        await using Fixture reopened = await Fixture.OpenAsync(temp.Path, configuredTarget: true);
        StorageRelocationStatus protectedSource = await reopened.Service.ResumeAsync();
        Assert.Equal(operationId, protectedSource.OperationId);
        Assert.Equal(StorageRelocationState.Completed, protectedSource.State);
        Assert.Equal(0, protectedSource.ReleasedBytes);
        Assert.Equal(stage.Bytes, protectedSource.ProtectedBytes);
        foreach (var file in files)
        {
            Assert.Equal(file.Content, File.ReadAllBytes(file.Source));
            Assert.Equal(file.Content, File.ReadAllBytes(file.Target));
        }
    }

    private static string Url(ResourceId id) => $"https://stub.test/{id.Board}/thread/{id.Thread}";

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ProfileLease _lease;
        private readonly ArchiveCatalog _archive;
        private readonly StubImageBoard _provider = new();
        private readonly DownloadQueue _queue = new(1, 1L << 30);
        internal ProfileLease Lease => _lease;
        internal WorkStateStore Work { get; }
        internal BooruCatalogStore Booru { get; }
        internal ManualImportCatalogStore Imports { get; }
        internal StorageRelocationService Service { get; }
        internal string Profile => _lease.ProfileDirectory;
        internal string Source { get; }
        internal string Target { get; }
        internal string CurrentRoot { get; set; }
        internal DownloadRootBinding? ConfirmedRoot { get; set; }
        internal long FreeBytes { get; set; } = 1L << 30;

        private Fixture(ProfileLease lease, ArchiveCatalog archive, string root, bool configuredTarget,
            Func<string, string?>? readTargetVolume)
        {
            _lease = lease;
            _archive = archive;
            Source = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
            Target = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            CurrentRoot = configuredTarget ? Target : Source;
            Work = new(lease.ProfileDirectory, lease);
            Booru = new(lease.ProfileDirectory, lease);
            Imports = new(lease.ProfileDirectory, lease);
            Service = new(lease, archive, Work, Booru, Imports, _queue, () => CurrentRoot, () => 0, _ => FreeBytes,
                confirmedRoot: () => ConfirmedRoot, readTargetVolume: readTargetVolume);
        }

        internal static async Task<Fixture> OpenAsync(string root, bool configuredTarget = false,
            Func<string, string?>? readTargetVolume = null)
        {
            string profile = Path.Combine(root, "profile");
            ProfileLease lease = ProfileLease.Acquire(profile);
            ArchiveCatalog? archive = null;
            Fixture? fixture = null;
            try
            {
                archive = await ArchiveCatalog.OpenAsync(profile, lease);
                fixture = new Fixture(lease, archive, root, configuredTarget, readTargetVolume);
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
            await _queue.DisposeAsync();
            _provider.Dispose();
            await _archive.DisposeAsync();
            _lease.Dispose();
        }
    }
}
