using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.OfficialSources.FourChan;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class LocalOriginalCopyTests
{
    private static readonly byte[] Bytes = ChanImageFixture.Jpeg;
    private static readonly byte[] Changed = ChanImageFixture.AlternateJpeg();

    [Fact]
    public async Task StrongExpectationCopiesAnotherThreadsMeasuredOriginalAndCommitsOnlyTargetBinding()
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        var target = fixture.Item(1002, Bytes, strong: true);
        fixture.Bind(original);
        fixture.Bind(target);
        await fixture.DownloadAsync(original);
        string directory = Path.GetDirectoryName(original.DestinationPath)!;
        byte[] sourceManifest = await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName));

        await fixture.DownloadAsync(target);

        Assert.Equal(1, fixture.Requests);
        Assert.Equal(Bytes.Length, fixture.Queue.ReceivedMediaBytes);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));
        var targetManifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(target.DestinationPath)!);
        Assert.NotNull(targetManifest.FindAttachmentBinding(Assert.Single(target.AttachmentReferences).RevisionKey));
        Assert.Null(targetManifest.FindAttachmentBinding(Assert.Single(original.AttachmentReferences).RevisionKey));
        Assert.Equal(sourceManifest, await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName)));
        await File.WriteAllBytesAsync(target.DestinationPath, Changed);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));
    }

    [Fact]
    public async Task ALocallyBoundFourChanRevisionRepairsMissingBytesButChangedMetadataStillDownloads()
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        var target = fixture.Item(1002, Bytes, strong: false);
        fixture.Bind(original);
        fixture.Bind(target);
        await fixture.DownloadAsync(original);
        await fixture.DownloadAsync(target);
        Assert.Equal(2, fixture.Requests); // Distinct 4chan upload timestamps and MD5 alone do not prove a new revision.

        File.Delete(target.DestinationPath);
        MediaWork succeeded = Assert.Single(fixture.Work.LoadMedia(target.Thread.Url, 1));
        using (ProfileAdmissionToken ordinary = fixture.Lease.Admission.EnterOrdinaryWriter())
            Assert.True(fixture.Work.TryCommitMediaAdmitted(succeeded with { Status = MediaWorkStatus.Ready }, succeeded, ordinary));
        await fixture.DownloadAsync(target);
        Assert.Equal(2, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));

        fixture.Responses[target.DownloadUri] = Changed;
        var replacement = fixture.Describe(target.Thread, Changed, strong: false);
        await fixture.DownloadAsync(replacement);
        Assert.Equal(3, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));
        var manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(target.DestinationPath)!);
        string updatedAsset = manifest.FindAttachmentBinding(Assert.Single(replacement.AttachmentReferences).RevisionKey)!.AssetId;
        Assert.Equal(Changed, await File.ReadAllBytesAsync(manifest.FindById(updatedAsset)!.Path));
    }

    [Theory]
    [InlineData("parked")]
    [InlineData("replaced")]
    [InlineData("volume")]
    [InlineData("moving")]
    public async Task ASourceWithoutCurrentPhysicalAuthorityFallsBackToOneRequest(string kind)
    {
        string? unreachable = null;
        MediaStore media = new(File.Move, readTargetVolume: path =>
            path == unreachable ? "different-volume" : DownloadVolumeIdentity.Read(path));
        await using Fixture fixture = new(media);
        var original = fixture.Item(1001, Bytes, strong: false);
        var target = fixture.Item(1002, Bytes, strong: true);
        fixture.Bind(original);
        fixture.Bind(target);
        await fixture.DownloadAsync(original);
        string source = original.DestinationPath;
        string directory = Path.GetDirectoryName(source)!;

        if (kind == "parked") LegacyTrashMediaAccessTests.Reserve(fixture.Lease, source, Bytes, LegacyTrashPhase.Parked);
        if (kind is "parked" or "replaced")
        {
            File.Move(source, Path.Combine(fixture.Root, "retained-original"));
            await File.WriteAllBytesAsync(source, Bytes); // Equal SHA, different file object.
        }
        if (kind == "volume") unreachable = directory;
        using IDisposable? moving = kind == "moving"
            ? LegacyTrashStore.ReserveDirectories(fixture.Lease, [directory]) : null;

        await fixture.DownloadAsync(target);
        Assert.Equal(2, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));
    }

    [Fact]
    public async Task AReplacementAtThePublicationBoundaryIsRecheckedBeforeUsingAlreadyCopiedBytes()
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        var target = fixture.Item(1002, Bytes, strong: true);
        string? volume = DownloadVolumeIdentity.Read(Path.GetDirectoryName(target.DestinationPath)!);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        int fences = 0;
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            LocalOriginalWorkStore = fixture.Work,
            AcquirePublicationFence = _ =>
            {
                if (Interlocked.Increment(ref fences) == 1)
                {
                    Assert.Equal(1, fixture.Requests);
                    File.Move(original.DestinationPath, Path.Combine(fixture.Root, "retained-original"));
                    File.WriteAllBytes(original.DestinationPath, Bytes);
                }
                return ValueTask.FromResult<IDisposable>(new EmptyFence());
            }
        };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.NotNull(worker.CompletedResult);
        Assert.Equal(2, fences); // The first fence invalidated the local attempt; the second committed HTTP bytes.
        Assert.Equal(2, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target.DestinationPath)!, "*.part"));
    }

    [Theory]
    [InlineData("replace-stage")]
    [InlineData("rewrite-stage")]
    [InlineData("rewrite-reuse")]
    public async Task PublicationFenceChangesCannotBindUnverifiedTargetBytes(string change)
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        var target = fixture.Item(1002, Bytes, strong: true);
        string directory = Directory.CreateDirectory(Path.GetDirectoryName(target.DestinationPath)!).FullName;
        string? volume = DownloadVolumeIdentity.Read(directory);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        bool reused = change == "rewrite-reuse";
        if (reused) await File.WriteAllBytesAsync(target.DestinationPath, Bytes);

        string? changedPath = null;
        int fences = 0;
        fixture.BeforeRequest = uri =>
        {
            if (uri != target.DownloadUri) return;
            Assert.NotNull(changedPath);
            Assert.Equal(Changed, File.ReadAllBytes(changedPath!));
            Assert.False(File.Exists(Path.Combine(directory, MediaStore.ManifestFileName)));
        };
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            LocalOriginalWorkStore = fixture.Work,
            AcquirePublicationFence = _ =>
            {
                if (Interlocked.Increment(ref fences) == 1)
                {
                    Assert.Equal(1, fixture.Requests);
                    changedPath = reused ? target.DestinationPath : Assert.Single(Directory.GetFiles(directory, ".meowchan-media-*.part"));
                    DateTime previousWriteTime = File.GetLastWriteTimeUtc(changedPath);
                    if (change == "replace-stage") File.Move(changedPath, Path.Combine(fixture.Root, "retained-own-stage"));
                    File.WriteAllBytes(changedPath, Changed);
                    File.SetLastWriteTimeUtc(changedPath, previousWriteTime);
                }
                return ValueTask.FromResult<IDisposable>(new EmptyFence());
            }
        };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);

        Assert.Equal(2, fences);
        Assert.Equal(2, fixture.Requests);
        var saved = Assert.IsType<MediaCommitResult>(worker.CompletedResult);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(saved.Path));
        Assert.NotEqual(changedPath, saved.Path);
        Assert.Equal(Changed, await File.ReadAllBytesAsync(changedPath!));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));
        var manifest = await MediaAssetReader.OpenAsync(directory);
        Assert.Equal(saved.AssetId, manifest.FindAttachmentBinding(Assert.Single(target.AttachmentReferences).RevisionKey)!.AssetId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATargetAliasUsesTheRegularDownloadEvenWhenItStillNamesTheOriginalDirectory(bool redirectAtPublication)
    {
        if (OperatingSystem.IsWindows()) return; // Windows redirect setup requires Developer Mode or symlink rights.
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        var target = fixture.Item(1002, Bytes, strong: true);
        string directory = Directory.CreateDirectory(Path.GetDirectoryName(target.DestinationPath)!).FullName;
        string renamed = Path.Combine(fixture.Root, "renamed-target");
        string? volume = DownloadVolumeIdentity.Read(directory);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        fixture.BeforeRequest = uri =>
        {
            if (uri != target.DownloadUri) return;
            Assert.False(File.Exists(target.DestinationPath));
            Assert.Empty(Directory.GetFiles(renamed, "*.part"));
        };
        if (!redirectAtPublication) MoveAndRedirect();
        int fences = 0;
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            LocalOriginalWorkStore = fixture.Work,
            AcquirePublicationFence = _ =>
            {
                if (Interlocked.Increment(ref fences) == 1 && redirectAtPublication) MoveAndRedirect();
                return ValueTask.FromResult<IDisposable>(new EmptyFence());
            }
        };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.Equal(redirectAtPublication ? 2 : 1, fences);
        Assert.Equal(2, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Path.Combine(renamed, Path.GetFileName(target.DestinationPath))));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));

        void MoveAndRedirect()
        {
            Directory.Move(directory, renamed);
            Directory.CreateSymbolicLink(directory, renamed);
        }
    }

    [Fact]
    public async Task CurrentOriginalAuthorizationIsCheckedAgainAtLocalPublication()
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        var target = fixture.Item(1002, Bytes, strong: true);
        string? volume = DownloadVolumeIdentity.Read(Path.GetDirectoryName(target.DestinationPath)!);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        int fences = 0;
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            LocalOriginalWorkStore = fixture.Work,
            AcquirePublicationFence = _ =>
            {
                if (Interlocked.Increment(ref fences) == 1) fixture.CanUseOriginal = false;
                return ValueTask.FromResult<IDisposable>(new EmptyFence());
            }
        };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.NotNull(worker.CompletedResult);
        Assert.Equal(2, fences);
        Assert.Equal(2, fixture.Requests);
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("destination")]
    [InlineData("conflict")]
    public async Task LocalTargetProbesRefuseAnOfflineOrRedirectedEntry(string entry)
    {
        await using Fixture fixture = new();
        DownloadItem original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        DownloadItem target = fixture.Item(1002, Bytes, strong: true);
        string destination = target.DestinationPath;
        string directory = Directory.CreateDirectory(Path.GetDirectoryName(destination)!).FullName;
        string? volume = DownloadVolumeIdentity.Read(directory);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        string outside = Path.Combine(fixture.Root, "external-content");
        byte[] content = entry == "manifest"
            ? await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(original.DestinationPath)!, MediaStore.ManifestFileName))
            : Bytes;
        await File.WriteAllBytesAsync(outside, content);
        string candidate = entry switch
        {
            "manifest" => Path.Combine(directory, MediaStore.ManifestFileName),
            "destination" => destination,
            _ => Path.Combine(directory, Path.GetFileNameWithoutExtension(destination) + "." + target.ExpectedSha256 + Path.GetExtension(destination)),
        };
        if (entry == "conflict") await File.WriteAllBytesAsync(destination, Changed);

        bool installed = false;
        fixture.BeforeRequest = uri =>
        {
            if (uri != target.DownloadUri) return;
            Assert.True(installed);
            if (OperatingSystem.IsWindows())
            {
                var attributes = File.GetAttributes(candidate);
                Assert.True(attributes.HasFlag(FileAttributes.Offline));
                File.SetAttributes(candidate, attributes & ~FileAttributes.Offline);
            }
            else Assert.NotNull(File.ResolveLinkTarget(candidate, returnFinalTarget: false));
            File.Delete(candidate);
            Assert.False(File.Exists(Path.Combine(directory, MediaStore.ManifestFileName)));
        };
        MediaStore media = new(File.Move, readTargetVolume: path =>
        {
            if (!installed && path == directory && Directory.GetFiles(directory, ".meowchan-media-*.part").Length > 0)
            {
                if (OperatingSystem.IsWindows())
                {
                    File.Copy(outside, candidate);
                    File.SetAttributes(candidate, File.GetAttributes(candidate) | FileAttributes.Offline);
                    Assert.True(File.GetAttributes(candidate).HasFlag(FileAttributes.Offline));
                }
                else File.CreateSymbolicLink(candidate, outside);
                installed = true;
            }
            return DownloadVolumeIdentity.Read(path);
        });
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), media) { LocalOriginalWorkStore = fixture.Work };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);

        Assert.Equal(2, fixture.Requests);
        MediaCommitResult saved = Assert.IsType<MediaCommitResult>(worker.CompletedResult);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(saved.Path));
        Assert.Equal(content, await File.ReadAllBytesAsync(outside));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));
        if (entry == "conflict") Assert.Equal(Changed, await File.ReadAllBytesAsync(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingLocalAuthorityBeforeTheManifestSwapRequiresHttp(bool suppressDonor)
    {
        await using Fixture fixture = new();
        DownloadItem original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        DownloadItem target = fixture.Item(1002, Bytes, strong: true);
        string directory = Directory.CreateDirectory(Path.GetDirectoryName(target.DestinationPath)!).FullName;
        string? volume = DownloadVolumeIdentity.Read(directory);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        bool revoked = false;
        fixture.BeforeRequest = uri =>
        {
            if (uri != target.DownloadUri) return;
            Assert.True(revoked);
            Assert.False(File.Exists(manifest));
        };
        MediaStore media = new(File.Move, readTargetVolume: path =>
        {
            if (!revoked && path == directory && Directory.GetFiles(directory, ".meowchan-manifest-*.part").Length > 0)
            {
                Assert.True(File.Exists(target.DestinationPath));
                revoked = true;
                if (suppressDonor) fixture.Work.CommitIntent(new WorkResource
                {
                    Url = original.Thread.Url, Generation = 2, OutputRoot = fixture.Root, Intent = WorkIntent.Suppressed, IsThread = true
                });
                else fixture.CanUseOriginal = false;
            }
            return DownloadVolumeIdentity.Read(path);
        });
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), media) { LocalOriginalWorkStore = fixture.Work };
        await worker.ExecuteAsync(CancellationToken.None).WaitAsync(TestWait.Timeout);

        Assert.True(revoked);
        Assert.Equal(2, fixture.Requests);
        MediaCommitResult saved = Assert.IsType<MediaCommitResult>(worker.CompletedResult);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(saved.Path));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));
        MediaAssetSnapshot assets = await MediaAssetReader.OpenAsync(directory);
        Assert.Equal(saved.AssetId, assets.FindAttachmentBinding(Assert.Single(target.AttachmentReferences).RevisionKey)!.AssetId);
    }

    [Fact]
    public async Task ACancelledLocalAttemptCannotStartHttpOrPublish()
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        var target = fixture.Item(1002, Bytes, strong: true);
        string? volume = DownloadVolumeIdentity.Read(Path.GetDirectoryName(target.DestinationPath)!);
        Assert.NotNull(volume);
        target = target.WithTargetVolume(volume).WithWorkAuthority(target.Thread.Url, 1);
        using CancellationTokenSource cancellation = new();
        DownloadWorker worker = new(target, new BandwidthLimiter(1L << 30), new MediaStore())
        {
            LocalOriginalWorkStore = fixture.Work,
            AcquirePublicationFence = _ =>
            {
                cancellation.Cancel();
                return ValueTask.FromResult<IDisposable>(new EmptyFence());
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ExecuteAsync(cancellation.Token).WaitAsync(TestWait.Timeout));
        Assert.Null(worker.CompletedResult);
        Assert.Equal(1, fixture.Requests);
        Assert.False(File.Exists(target.DestinationPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target.DestinationPath)!, "*.part"));
    }

    [Fact]
    public async Task ABoundRestoreOfTheSameAssetKeepsItsReceiptAndLocator()
    {
        await using Fixture fixture = new();
        var source = fixture.Item(1001, Bytes, strong: true);
        fixture.Bind(source);
        await fixture.DownloadAsync(source);
        MediaWork succeeded = Assert.Single(fixture.Work.LoadMedia(source.Thread.Url, 1));
        LocalOriginalReceipt receipt = Assert.IsType<LocalOriginalReceipt>(succeeded.LocalOriginal);

        // A pending recheck of saved bytes retires the locator; the bound restore must reinstate the same receipt.
        using (ProfileAdmissionToken ordinary = fixture.Lease.Admission.EnterOrdinaryWriter())
            Assert.True(fixture.Work.TryCommitMediaAdmitted(succeeded with { Status = MediaWorkStatus.Ready }, succeeded, ordinary));
        Assert.Empty(fixture.Work.FindLocalOriginals(source.ExpectedSha256!, "https://boards.4chan.org/g/thread/1002", default));
        await fixture.DownloadAsync(source);

        Assert.Equal(1, fixture.Requests);
        MediaWork restored = Assert.Single(fixture.Work.LoadMedia(source.Thread.Url, 1));
        Assert.Equal(succeeded.CommittedAssetId, restored.CommittedAssetId);
        Assert.Equal(receipt, restored.LocalOriginal);
        Assert.Single(fixture.Work.FindLocalOriginals(source.ExpectedSha256!, "https://boards.4chan.org/g/thread/1002", default));

        var target = fixture.Item(1002, Bytes, strong: true);
        fixture.Bind(target);
        await fixture.DownloadAsync(target);
        Assert.Equal(1, fixture.Requests);
    }

    [Fact]
    public async Task ABoundRestoreDropsAReceiptThatNoLongerNamesTheVerifiedFile()
    {
        await using Fixture fixture = new();
        var source = fixture.Item(1001, Bytes, strong: true);
        fixture.Bind(source);
        await fixture.DownloadAsync(source);
        MediaWork succeeded = Assert.Single(fixture.Work.LoadMedia(source.Thread.Url, 1));
        LocalOriginalReceipt receipt = Assert.IsType<LocalOriginalReceipt>(succeeded.LocalOriginal);
        MediaWork stale = succeeded with { Status = MediaWorkStatus.Ready,
            LocalOriginal = receipt with { FileIdentity = receipt.FileIdentity with { Inode = receipt.FileIdentity.Inode + 1 } } };
        using (ProfileAdmissionToken ordinary = fixture.Lease.Admission.EnterOrdinaryWriter())
            Assert.True(fixture.Work.TryCommitMediaAdmitted(stale, succeeded, ordinary));

        Assert.True(await fixture.Queue.EnqueueAsync(source).WaitAsync(TestWait.Timeout));
        await fixture.Queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork restored = Assert.Single(fixture.Work.LoadMedia(source.Thread.Url, 1));
        Assert.Equal(MediaWorkStatus.Succeeded, restored.Status);
        Assert.Equal(1, fixture.Requests);
        Assert.Null(restored.LocalOriginal);
        Assert.Empty(fixture.Work.FindLocalOriginals(source.ExpectedSha256!, "https://boards.4chan.org/g/thread/1002", default));
    }

    [Fact]
    public async Task SuppressingAResourceRetiresItsLocatorWithoutRemovingItsOriginal()
    {
        await using Fixture fixture = new();
        var source = fixture.Item(1001, Bytes, strong: true);
        fixture.Bind(source);
        await fixture.DownloadAsync(source);
        Assert.Single(fixture.Work.FindLocalOriginals(source.ExpectedSha256!, "https://boards.4chan.org/g/thread/1002", default));
        fixture.Work.CommitIntent(new WorkResource
        {
            Url = source.Thread.Url, Generation = 2, OutputRoot = fixture.Root, Intent = WorkIntent.Suppressed, IsThread = true
        });
        Assert.Empty(fixture.Work.FindLocalOriginals(source.ExpectedSha256!, "https://boards.4chan.org/g/thread/1002", default));
        Assert.NotNull(Assert.Single(fixture.Work.LoadMedia(source.Thread.Url, 1)).LocalOriginal);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(source.DestinationPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovingThePublishedPathRetiresItsReceiptAndMovingOnlyLegacyPathRetainsIt(bool moveOriginal)
    {
        await using Fixture fixture = new();
        var original = fixture.Item(1001, Bytes, strong: false);
        string directory = Path.GetDirectoryName(original.DestinationPath)!;
        string legacyPath = Path.Combine(directory, "old-name.jpg");
        original = original.WithObservedPaths(original.DestinationPath, legacyPath);
        fixture.Bind(original);
        await fixture.DownloadAsync(original);

        string relocated = Directory.CreateDirectory(Path.Combine(fixture.Root, "relocated")).FullName;
        string old = moveOriginal ? original.DestinationPath : legacyPath;
        string name = Path.GetFileName(old);
        string newPath = Path.Combine(relocated, name);
        if (moveOriginal) File.Copy(old, newPath);
        using (ProfileAdmissionToken ordinary = fixture.Lease.Admission.EnterOrdinaryWriter())
            fixture.Work.SwitchCompletedStoragePaths(ordinary, new HashSet<string> { original.Thread.Url }, directory, relocated,
                new HashSet<string> { name });

        MediaWork changed = Assert.Single(fixture.Work.LoadMedia(original.Thread.Url, 1));
        Assert.Equal(moveOriginal ? newPath : original.DestinationPath, changed.DestinationPath);
        Assert.Equal(moveOriginal ? legacyPath : newPath, changed.LegacyPath);
        Assert.Equal(!moveOriginal, changed.LocalOriginal != null);
        string digest = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
        Assert.Equal(moveOriginal ? 0 : 1, fixture.Work.FindLocalOriginals(digest, "https://boards.4chan.org/g/thread/1002", default).Count);

        var target = fixture.Item(1002, Bytes, strong: true);
        fixture.Bind(target);
        await fixture.DownloadAsync(target);
        Assert.Equal(moveOriginal ? 2 : 1, fixture.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(original.DestinationPath));
    }

    [Fact]
    public async Task ARestoredProfileReadsOldReceiptsButOnlyBorrowsFromItsOwnProfileIdentity()
    {
        await using Fixture first = new();
        using TempDirectory restoreRoot = new();
        var previousProfile = Enumerable.Range(1001, 4).Select(id => first.Item(id, Bytes, strong: false)).ToArray();
        foreach (var source in previousProfile)
        {
            first.Bind(source);
            await first.DownloadAsync(source);
        }

        string backup = Directory.CreateDirectory(Path.Combine(first.Root, "backup")).FullName;
        string restored = Path.Combine(restoreRoot.Path, "restored-profile");
        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready,
            ProfileManifest.Inspect(first.Lease.ProfileDirectory), []);
        var snapshot = ProfileSnapshot.CaptureManual(first.Lease, backup, manifest, first.Root, _ => long.MaxValue, default);
        Assert.Contains(snapshot.Files, file => file.Name == "work-state.sqlite");
        snapshot.Restore(backup, restored, availableBytes: _ => long.MaxValue);
        await using Fixture copy = new(profile: restored);
        Assert.All(previousProfile, source =>
            Assert.NotNull(Assert.Single(copy.Work.LoadMedia(source.Thread.Url, 1)).LocalOriginal));

        var target = copy.Item(1005, Bytes, strong: true);
        copy.Bind(target);
        await copy.DownloadAsync(target);
        Assert.Equal(1, copy.Requests);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(target.DestinationPath));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(previousProfile[0].DestinationPath));

        var next = copy.Item(1006, Bytes, strong: true);
        copy.Bind(next);
        await copy.DownloadAsync(next);
        Assert.Equal(1, copy.Requests); // Old, foreign receipts cannot consume the current owner's lookup budget.
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(next.DestinationPath));
    }

    private sealed class EmptyFence : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class FourChanLocalPolicy(HttpClient client) : FourChanImageBoard(client)
    {
        internal bool AllowLocal { get; set; } = true;
        internal override bool AllowsLocalOriginal(Uri uri) => AllowLocal && base.AllowsLocalOriginal(uri);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly HttpClient _client;
        private readonly DelegateHandler _transport;
        private readonly FourChanLocalPolicy _board;
        internal bool CanUseOriginal { set => _board.AllowLocal = value; }
        internal string Root => _temp.Path;
        internal readonly ProfileLease Lease;
        internal readonly WorkStateStore Work;
        internal readonly DownloadQueue Queue;
        internal readonly Dictionary<Uri, byte[]> Responses = new();
        internal Action<Uri>? BeforeRequest;
        internal int Requests;

        internal Fixture(MediaStore? media = null, string? profile = null)
        {
            Lease = ProfileLease.Acquire(profile ?? Path.Combine(Root, "profile"));
            Work = new(Lease.ProfileDirectory, Lease);
            Lease.Admission.CompleteStartup();
            _transport = new DelegateHandler((request, _) =>
            {
                Interlocked.Increment(ref Requests);
                Uri uri = request.RequestUri!;
                BeforeRequest?.Invoke(uri);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent(Responses[uri]) });
            });
            _client = new HttpClient(_transport, disposeHandler: false);
            _board = new(_client);
            Queue = new(1, 1L << 30, media);
            Queue.ConfigureWorkState(Work);
            Queue.BindProfileLease(Lease);
        }

        internal DownloadItem Item(long id, byte[] bytes, bool strong) =>
            Describe(_board.GetThread(new Uri($"https://boards.4chan.org/g/thread/{id}")), bytes, strong);

        internal DownloadItem Describe(IThread thread, byte[] bytes, bool strong)
        {
            long postId = long.Parse(thread.ThreadId, System.Globalization.CultureInfo.InvariantCulture);
            string metadata = JsonSerializer.Serialize(new
            {
                posts = new[] { new { no = postId, tim = 1700000000000L + postId, ext = ".jpg", filename = "sample",
                    fsize = bytes.Length, md5 = Convert.ToBase64String(MD5.HashData(bytes)) } }
            });
            var post = Assert.Single(FourChanParser.ParseThread(metadata, "g", thread.ThreadId, default).Posts);
            var file = Assert.Single(post.Attachments);
            string? sha = strong ? Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() : null;
            var provider = new MediaProviderMetadata(file.Id!, "original", file.Url!.AbsoluteUri, file.FileName, file.Size, file.Md5, sha);
            var resource = new ResourceId("4chan", "g", thread.ThreadId);
            Responses.TryAdd(file.Url!, bytes);
            return new DownloadItem(file.Url!, StorageLayout.GetMediaPath(Root, resource.Source, resource.Board, thread.ThreadId,
                file.Id!, file.Extension!), _board, thread, file.Id!, file.Size, file.Md5, file.FileName)
            {
                ContentProfileLease = Lease,
                ExpectedSha256 = sha,
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
                AttachmentReferences = [new(resource, post.Id, file.Position,
                    MediaRevisionKeys.CreateAttachmentKey(resource, post.Id, file.Position, provider))]
            };
        }

        internal void Bind(DownloadItem item) => Queue.BindWork(item.Thread, Work.CommitIntent(new WorkResource
        {
            Url = item.Thread.Url, Generation = 1, OutputRoot = Root, Intent = WorkIntent.Watching, IsThread = true
        }));

        internal async Task DownloadAsync(DownloadItem item)
        {
            Assert.True(await Queue.EnqueueAsync(item).WaitAsync(TestWait.Timeout));
            await Queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            MediaWork result = Assert.Single(Work.LoadMedia(item.Thread.Url, 1));
            Assert.Equal(MediaWorkStatus.Succeeded, result.Status);
            Assert.NotNull(result.LocalOriginal);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Queue.DisposeAsync().AsTask().WaitAsync(TestWait.Timeout); }
            finally
            {
                _client.Dispose();
                _transport.Dispose();
                Lease.Dispose();
                _temp.Dispose();
            }
        }
    }
}
