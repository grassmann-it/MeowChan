using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class VerifiedManifestStampTests
{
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
