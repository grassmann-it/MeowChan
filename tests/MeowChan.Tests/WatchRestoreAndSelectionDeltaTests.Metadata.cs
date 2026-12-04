using System.Collections;
using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

// P-089: single verified destinations are held without sets; identical reference sets are shared, not copied.
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    [Fact]
    public void SixThousandSingleDestinationMediaAllocateNoDestinationSets()
    {
        using StubImageBoard source = OfflineStub();
        MetadataThread thread = new(source.Board);
        for (int index = 0; index < 6_241; index++)
            thread.MarkMediaAsDownloaded("m" + index, $"/media/m{index}.png");
        IDictionary verified = (IDictionary)typeof(BaseThread)
            .GetField("_verifiedDestinations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(thread)!;
        Assert.Equal(6_241, verified.Count);
        Assert.All(verified.Values.Cast<object>(), value => Assert.IsType<string>(value));
        Assert.Equal(6_241, thread.DownloadedMediaCount);
    }

    [Fact]
    public void SecondDestinationKeepsSetSemanticsAndCollapsesBackToSingleValue()
    {
        using StubImageBoard source = OfflineStub();
        MetadataThread thread = new(source.Board);
        thread.MarkMediaAsDownloaded("m", "/a/m.png");
        thread.MarkMediaAsDownloaded("m", "/a/m.png");
        Assert.True(thread.IsMediaDownloaded("m", "original", "/a/m.png"));
        Assert.False(thread.IsMediaDownloaded("m", "original", "/b/m.png"));

        thread.MarkMediaAsDownloaded("m", "/b/m.png");
        thread.MarkMediaPending("m", "/a/m.png");
        Assert.True(thread.IsMediaDownloaded("m")); // the other verified destination is still intact
        Assert.False(thread.IsMediaDownloaded("m", "original", "/a/m.png"));
        Assert.True(thread.IsMediaDownloaded("m", "original", "/b/m.png"));

        thread.MarkMediaPending("m", "/b/m.png");
        Assert.False(thread.IsMediaDownloaded("m"));

        // A legacy marker without destination cannot prove another destination intact.
        thread.DownloadedMedia = new HashSet<string>(["legacy"]);
        thread.MarkMediaAsDownloaded("legacy", "/c/legacy.png");
        thread.MarkMediaPending("legacy", "/c/legacy.png");
        Assert.False(thread.IsMediaDownloaded("legacy"));
    }

    [Fact]
    public void IdenticalReferenceSetsAreSharedInsteadOfCopied()
    {
        MediaProviderMetadata provider = new("m", "original", "https://stub.test/m.png", "m.png", 4, null, null);
        AttachmentRevisionReference first = new(BindThread, "123", 0, MediaRevisionKeys.CreateAttachmentKey(BindThread, "123", 0, provider));
        AttachmentRevisionReference second = new(BindThread, "124", 0, MediaRevisionKeys.CreateAttachmentKey(BindThread, "124", 0, provider));
        IReadOnlyList<AttachmentRevisionReference> set = MediaAttachmentReferences.CopyOf([second, first]);
        Assert.Same(set, MediaAttachmentReferences.CopyOf(set));
        Assert.Equal([first, second], set.OrderBy(reference => reference.PostId));

        Assert.Same(set, ThreadContentContext.MergeReferences(set, null));
        Assert.Same(set, ThreadContentContext.MergeReferences(set, [first]));
        IReadOnlyList<AttachmentRevisionReference> grown = ThreadContentContext.MergeReferences(
            MediaAttachmentReferences.CopyOf([first]), [second, first]);
        Assert.Equal(new[] { first, second }, grown);

        CandidateMetadata metadata = new(new CandidateKey(BindThread, "m"), new Uri("https://stub.test/m.png"), "/media/m.png")
            { AttachmentReferences = set };
        Assert.Same(set, metadata.AttachmentReferences);
    }

    private sealed class MetadataThread(IBoard board) : BaseThread
    {
        public override IBoard Board => board;
        public override string ThreadId => "123";
        public override string NiceName => Title;
        public override Uri ThreadUri => new("https://stub.test/g/thread/123");
    }
}
