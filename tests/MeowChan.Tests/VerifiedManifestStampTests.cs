using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class VerifiedManifestStampTests
{
    [Fact]
    public void EarlyReceiptWithoutAssetIdOnlyVouchesForItsExactManifestAfterRestart()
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
        Assert.True(receipt.Stamp.Matches());
        var publications = new VerifiedManifestStamp(revision);
        File.WriteAllText(manifest, "{ }");
        publications.Advance(Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(manifest)), null, 10);
        Assert.False(receipt.Stamp.ManifestMatches(publications));

        static object Identity(RegularProfileFileIdentity id) => new
        {
            id.Device, id.Inode, id.Size, id.ModifiedSeconds, id.ModifiedNanoseconds,
            id.ChangedSeconds, id.ChangedNanoseconds, id.InodeHigh
        };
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
