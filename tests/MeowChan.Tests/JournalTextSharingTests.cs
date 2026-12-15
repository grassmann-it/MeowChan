using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

// Journal media rows repeat the watch URL, variant, volume, identities, original path and asset hash. A parsed row
// shares these instances; its value, equality and stored payload stay exactly the same.
public sealed class JournalTextSharingTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private static readonly string Asset = new('a', 64);

    [Fact]
    public void ParsedRowsOfOneThreadShareTheirRepeatedText()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = profile.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        for (int index = 0; index < 3; index++) Assert.True(work.CommitMedia(Row(profile.Path, index)));

        WorkResource owner = Assert.Single(work.LoadResources());
        IReadOnlyList<MediaWork> rows = work.LoadMedia(owner.Url, 1);
        Assert.Equal(3, rows.Count);
        MediaWork first = rows[0];
        foreach (MediaWork row in rows)
        {
            // Once per thread instead of once per row.
            Assert.Same(owner.Url, row.ResourceUrl);
            Assert.Same(first.ResourceUrl, row.ResourceUrl);
            Assert.Same("original", row.Variant);
            Assert.Same(first.TargetVolume, row.TargetVolume);
            Assert.Same(first.TargetVolume, row.VerificationReceipt!.Volume);
            Assert.Same(first.LocalOriginal!.ProfileIdentity, row.LocalOriginal!.ProfileIdentity);
            Assert.Same(first.LocalOriginal.DirectoryIdentity, row.LocalOriginal.DirectoryIdentity);
            Assert.Same(first.AttachmentReferences[0].Resource, Assert.Single(row.AttachmentReferences).Resource);
            // Once per row instead of two to four times.
            Assert.Same(row.DestinationPath, row.VerificationReceipt.Stamp.OriginalPath);
            Assert.Same(row.CommittedAssetId, row.VerificationReceipt.Stamp.AssetId);
            Assert.Same(row.CommittedAssetId, row.LocalOriginal.Sha256);
            Assert.Same(row.CommittedAssetId, row.ExpectedSha256);
        }
    }

    [Fact]
    public void NonstandardVariantsRemainOrdinalAndTheArchivedReceiptsUseTheirCheckedOwner()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = profile.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        foreach (var (index, variant) in new[] { (0, "Original"), (1, "Original"), (2, "original") })
            Assert.True(work.CommitMedia(Row(profile.Path, index) with
            { Variant = variant, AcquisitionRevisionKey = null, AttachmentReferences = [] }));

        WorkResource owner = Assert.Single(work.LoadResources());
        IReadOnlyList<MediaWork> rows = work.ReadCompletedArchiveReceipts(owner.Url, CancellationToken.None);
        Assert.Equal(new[] { "Original", "Original", "original" }, rows.Select(row => row.Variant));
        Assert.Same(rows[0].Variant, rows[1].Variant);
        Assert.Same("original", rows[2].Variant);
        Assert.All(rows, row => Assert.Same(owner.Url, row.ResourceUrl));
    }

    [Fact]
    public void SharingKeepsTheRowValueAndItsConditionalWrites()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = profile.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        MediaWork committed = Row(profile.Path, 0);
        Assert.True(work.CommitMedia(committed));

        MediaWork loaded = Assert.Single(work.LoadMedia(Url, 1));
        Assert.Equal(committed, loaded);
        Assert.Equal(committed.AttachmentReferences, loaded.AttachmentReferences);
        // A row that already shares everything is returned as it is.
        Assert.Same(loaded, JournalText.Share(loaded));
        // The unshared original still matches the stored row in a conditional write, and the shared row does too.
        IConditionalWorkStateStore conditional = work;
        Assert.True(conditional.TryCommitMedia(committed with { Attempts = 1 }, committed));
        Assert.True(conditional.TryCommitMedia(loaded with { Attempts = 2 }, loaded with { Attempts = 1 }));
        Assert.Equal(committed with { Attempts = 2 }, Assert.Single(work.LoadMedia(Url, 1)));
    }

    [Fact]
    public void DifferentValuesAreNeverMerged()
    {
        string root = Path.GetTempPath();
        MediaWork row = Row(root, 0);
        MediaWork other = row with
        {
            ExpectedSha256 = new string('b', 64),
            VerificationReceipt = row.VerificationReceipt! with
            {
                Volume = "other-volume",
                Stamp = row.VerificationReceipt.Stamp with { OriginalPath = Path.Combine(root, "elsewhere.png"), AssetId = new string('c', 64) }
            },
            LocalOriginal = row.LocalOriginal! with { Sha256 = new string('d', 64) }
        };

        MediaWork shared = JournalText.Share(other);

        Assert.Equal(other, shared);
        Assert.Equal(new string('b', 64), shared.ExpectedSha256);
        Assert.Equal("other-volume", shared.VerificationReceipt!.Volume);
        Assert.Equal(Path.Combine(root, "elsewhere.png"), shared.VerificationReceipt.Stamp.OriginalPath);
        Assert.Equal(new string('c', 64), shared.VerificationReceipt.Stamp.AssetId);
        Assert.Equal(new string('d', 64), shared.LocalOriginal!.Sha256);
    }

    private static MediaWork Row(string root, int index)
    {
        string id = "m" + index, download = $"https://stub.test/{id}.png", path = Path.Combine(root, "media", id + ".png");
        ResourceId resource = new("stub", "g", "123");
        MediaProviderMetadata provider = new(id, "original", download, null, null, null, Asset);
        return new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = path, DownloadUrl = download,
            TargetVolume = "volume-1", ExpectedSha256 = Asset, CommittedAssetId = Asset, Status = MediaWorkStatus.Succeeded,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
            AttachmentReferences = [new AttachmentRevisionReference(resource, "p" + index, 0,
                MediaRevisionKeys.CreateAttachmentKey(resource, "p" + index, 0, provider))],
            VerificationReceipt = new VerifiedMediaReceipt(new VerifiedOriginalStamp(path, default, default, Asset),
                "volume-1", DateTimeOffset.UnixEpoch),
            LocalOriginal = new LocalOriginalReceipt(Asset, id + ".png", "profile-identity", "directory-identity", default)
        };
    }
}
