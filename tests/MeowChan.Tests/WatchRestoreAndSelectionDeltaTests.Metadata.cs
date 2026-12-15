using System.Collections;
using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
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

        string destination = Path.Combine(Path.GetTempPath(), "media", "m.png");
        CandidateMetadata metadata = new(new CandidateKey(BindThread, "m"), new Uri("https://stub.test/m.png"), destination)
            { AttachmentReferences = set };
        Assert.Same(set, metadata.AttachmentReferences);
    }

    [Fact]
    public async Task CatalogDecisionsShareTheirThreadAfterReadingAndRejectForeignStoredReferences()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ThreadContentRuntime runtime = new(temp.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Catalog.CaptureAsync(BindingSnapshot(temp.Path));
        MediaProviderMetadata raw = new("m1", "original", "https://stub.test/m1.png", "m1.png", 4, null, null);
        var candidate = new CandidateMetadata(new(BindThread, "m1"), new(raw.Url), Path.Combine(temp.Path, "m1.png"), 4, null, "m1.png")
        {
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(BindThread, raw),
            AttachmentReferences = new[] { "123", "124" }.Select(id => new AttachmentRevisionReference(BindThread, id, 0,
                MediaRevisionKeys.CreateAttachmentKey(BindThread, id, 0, raw))).ToArray()
        };
        var created = await runtime.Catalog.GetOrCreateDecisionAsync(candidate, runtime.Rules);
        Assert.Same(candidate.AttachmentReferences, created.Metadata.AttachmentReferences);
        var loaded = Assert.Single(await runtime.Catalog.GetDecisionsAsync(BindThread));
        Assert.Equal(2, loaded.Metadata.AttachmentReferences.Count);
        Assert.All(loaded.Metadata.AttachmentReferences, r => Assert.Same(BindThread, r.Resource));

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = runtime.Catalog.DatabasePath, Pooling = false }.ToString());
        db.Open();
        using var corrupt = db.CreateCommand();
        corrupt.CommandText = "UPDATE media_decisions SET attachment_references_json=json_set(attachment_references_json, '$[0].Resource.Thread', 'other')";
        Assert.Equal(1, corrupt.ExecuteNonQuery());
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.Catalog.GetDecisionsAsync(BindThread));
    }

    [Fact]
    public void SelectionReusesOnlyTheKeyOfTheSameResourceAndExactProviderFields()
    {
        var hint = new MediaProviderSizeHint("1.0", "MiB");
        var raw = new MediaProviderMetadata("m", "original", "https://stub.test/m#one", null, 4, null, null)
            { ProviderSizeHint = hint };
        string key = MediaRevisionKeys.CreateAcquisitionKey(BindThread, raw);
        var known = new CandidateMetadata(new(BindThread, "m"), new(raw.Url), Path.GetFullPath("m.png"), raw.ExpectedSize)
            { AcquisitionRevisionKey = key, ProviderSizeHint = hint };

        Assert.Same(key, ThreadContentContext.SelectionAcquisitionKey(BindThread, raw, known));
        foreach (var changed in new[] { raw with { Url = "https://stub.test/m#two" }, raw with { MediaId = "n" },
            raw with { Variant = "thumb" }, raw with { OriginalFileName = "" }, raw with { ExpectedSize = null },
            raw with { ExpectedMd5 = "M" }, raw with { ExpectedSha256 = "S" }, raw with { ExpectedSha1 = "H" },
            raw with { ProviderSizeHint = hint with { RawValue = "1" } } })
        {
            string derived = ThreadContentContext.SelectionAcquisitionKey(BindThread, changed, known);
            Assert.NotEqual(key, derived);
            Assert.Equal(MediaRevisionKeys.CreateAcquisitionKey(BindThread, changed), derived);
        }
        var other = BindThread with { Thread = "456" };
        Assert.Equal(MediaRevisionKeys.CreateAcquisitionKey(other, raw), ThreadContentContext.SelectionAcquisitionKey(other, raw, known));
        Assert.Equal(key, ThreadContentContext.SelectionAcquisitionKey(BindThread, raw, known with { AcquisitionRevisionKey = null }));
    }

    private sealed class MetadataThread(IBoard board) : BaseThread
    {
        public override IBoard Board => board;
        public override string ThreadId => "123";
        public override string NiceName => Title;
        public override Uri ThreadUri => new("https://stub.test/g/thread/123");
    }
}
