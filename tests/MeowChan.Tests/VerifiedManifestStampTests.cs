using System.Reflection;
using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class VerifiedManifestStampTests
{
    [Fact]
    public void EarlyReceiptWithoutJournalEvidenceCannotAttestUnchangedFiles()
    {
        using TempDirectory directory = new();
        string original = Path.Combine(directory.Path, "original.bin");
        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        File.WriteAllText(original, "original");
        File.WriteAllText(manifest, "{}");
        var file = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(original));
        var revision = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(manifest));
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        // fb654829d persisted this stamp before published-revision tracking added AssetId.
        string json = JsonSerializer.Serialize(new
        {
            stamp = new { originalPath = original, file = Identity(file), manifest = Identity(revision) },
            volume = "fixture-volume", verifiedAt = "2026-01-02T03:04:05Z"
        }, web);
        var receipt = Assert.IsType<VerifiedMediaReceipt>(JsonSerializer.Deserialize<VerifiedMediaReceipt>(json, web));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), receipt.VerifiedAt);
        Assert.Equal("fixture-volume", receipt.Volume);
        Assert.Null(receipt.Stamp.AssetId);
        Assert.False(receipt.Stamp.Matches());

        static object Identity(RegularProfileFileIdentity id) => new
        {
            id.Device, id.Inode, id.Size, id.ModifiedSeconds, id.ModifiedNanoseconds,
            id.ChangedSeconds, id.ChangedNanoseconds, id.InodeHigh
        };
    }

    [Fact]
    public async Task AVerifiedCompletionReplacesThePersistedReceiptAtTheCurrentTime()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        using StubImageBoard board = new((_, _) => throw new InvalidOperationException("Unexpected request."));
        ProbeThread thread = new(board.Board, new Uri("https://stub.test/g/thread/123"));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = thread.Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        const string volume = "fixture-volume";
        string asset = new('a', 64);
        string path = Path.Combine(directory.Path, "original.bin");
        DownloadItem item = new(new Uri("https://stub.test/original.bin"), path, board, thread, "media");
        item = item.WithWorkAuthority(owner.Url, owner.Generation).WithTargetVolume(volume);
        // Model evidence already measured by MediaStore, without simulating USN support or bypassing any live file check.
        RegularProfileFileIdentity original = new(1, 1, 3, 0, 0, 0, 0, ChangeSequence: 10, ChangeJournal: 1);
        RegularProfileFileIdentity manifest = new(1, 2, 42, 0, 0, 0, 0, ChangeSequence: 11, ChangeJournal: 1);
        VerifiedOriginalStamp stamp = new(path, original, manifest, asset);
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(3);
        VerifiedMediaReceipt oldReceipt = new(stamp, volume, DateTimeOffset.UnixEpoch);
        Assert.True(store.CommitMedia(new()
        {
            ResourceUrl = owner.Url, Generation = owner.Generation, MediaIdentifier = item.MediaIdentifier,
            DestinationPath = path, DownloadUrl = item.DownloadUri.AbsoluteUri, TargetVolume = volume,
            Status = MediaWorkStatus.Succeeded, CommittedAssetId = asset, VerificationReceipt = oldReceipt
        }));
        lease.Admission.CompleteStartup();
        await using DownloadQueue queue = new(1, 1024, timeProvider: new FixedClock(now));
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        Assert.Equal(oldReceipt, Assert.Single(store.LoadMedia(owner.Url, owner.Generation)).VerificationReceipt);

        // Exercise the queue's actual completion write; the separate startup test exercises real hashing.
        var committed = new MediaCommitResult(path, 3, new string('b', 64), Reused: true)
        {
            AssetId = asset, Verification = stamp
        };
        MethodInfo record = typeof(DownloadQueue).GetMethod("RecordDurableResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsType<MediaWork>(record.Invoke(queue, [item, null, committed, null, null]));

        WorkStateStore reopened = new(directory.Path, lease);
        MediaWork saved = Assert.Single(reopened.LoadMedia(owner.Url, owner.Generation));
        Assert.Equal(MediaWorkStatus.Succeeded, saved.Status);
        Assert.Equal(asset, saved.CommittedAssetId);
        Assert.Equal(new VerifiedMediaReceipt(stamp, volume, now), saved.VerificationReceipt);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void ExhaustingHistoryStopsCrossRevisionProofsEvenWhenAnIdentityRepeats()
    {
        static RegularProfileFileIdentity Revision(long inode) => new(1, inode, 100, 0, 0, 0, 0);
        var first = Revision(1);
        var second = Revision(2);
        var third = Revision(3);
        var stamp = new VerifiedManifestStamp(first);

        stamp.Advance(second, "changed", historyLimit: 3);
        Assert.True(stamp.Vouches(first, second, "unchanged"));
        Assert.False(stamp.Vouches(first, second, "changed"));
        stamp.Advance(third, null, historyLimit: 3);
        Assert.True(stamp.Vouches(second, third, "changed"));

        stamp.Advance(first, null, historyLimit: 3);
        Assert.True(stamp.IsCurrent(first));
        stamp.Advance(second, null, historyLimit: 3);
        Assert.True(stamp.IsCurrent(second));
        Assert.False(stamp.Vouches(first, second, "changed"));
        Assert.False(stamp.Vouches(third, second, "unchanged"));
    }
}
