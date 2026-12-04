using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V8 / P-044: commit-time hand-over index.</summary>
public sealed partial class MediaPublicationRecoveryAndTagsTests
{
    private static readonly ResourceId IndexThread = new("source", "board", "44");
    private const string IndexSha = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private static MediaAttachmentBinding IndexBinding(string key, string post = "100", int position = 0, string asset = "asset-1",
        string sha = IndexSha, string url = "https://example.test/f.png")
        => new(new AttachmentRevisionReference(IndexThread, post, position, "att-v2:" + key), "acq-" + key, asset,
            new MediaProviderMetadata("m1", "original", url, "f.png", null, null, null),
            new MediaActualIntegrity(5, "00", sha),
            new MediaAcceptanceRecord(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));

    [Fact]
    public void HandoverIndexMatchesTheFullScanForEveryCommit()
    {
        Dictionary<string, MediaAttachmentBinding> bindings = new(StringComparer.Ordinal);
        MediaTagHandoverIndex index = MediaTagHandoverIndex.Build(bindings);
        MediaAttachmentBinding[] sequence =
        [
            IndexBinding("a"), IndexBinding("b"), IndexBinding("c", sha: IndexSha.ToUpperInvariant()),
            IndexBinding("d", sha: new string('d', 64)), IndexBinding("e", position: 1), IndexBinding("f", asset: "asset-2"),
            IndexBinding("g", url: "https://example.test/g.png"), IndexBinding("h", post: "101"), IndexBinding("i"),
        ];
        foreach (MediaAttachmentBinding binding in sequence)
        {
            bindings.Add(binding.Reference.RevisionKey, binding);
            var expected = MediaTagKeyCarryOver.Handovers(bindings, [binding.Reference]);
            var actual = index.Handovers(bindings, [binding.Reference]);
            Assert.Equal(expected.Select(h => (h.FromRevisionKey, h.To, h.Sha256, h.MediaId, h.Variant)).Order(),
                actual.Select(h => (h.FromRevisionKey, h.To, h.Sha256, h.MediaId, h.Variant)).Order());
        }
        // a, b, c, i form one chain (SHA case does not matter): i receives a, b and c.
        Assert.Equal(3, index.Handovers(bindings, [sequence[^1].Reference]).Count);
    }

    [Fact]
    public void HandoverIndexReVerifiesCandidatesAgainstTheCurrentBindings()
    {
        Dictionary<string, MediaAttachmentBinding> bindings = new(StringComparer.Ordinal);
        foreach (var binding in new[] { IndexBinding("a"), IndexBinding("b") }) bindings.Add(binding.Reference.RevisionKey, binding);
        MediaTagHandoverIndex index = MediaTagHandoverIndex.Build(bindings);

        // The indexed earlier key now names other bytes (e.g. a replaced manifest object reused by mistake).
        bindings["att-v2:a"] = IndexBinding("a", sha: new string('e', 64));
        Assert.Empty(index.Handovers(bindings, [bindings["att-v2:b"].Reference]));
        bindings.Remove("att-v2:a");
        Assert.Empty(index.Handovers(bindings, [bindings["att-v2:b"].Reference]));
        // A reference that is not bound as given hands nothing over.
        Assert.Empty(index.Handovers(bindings, [bindings["att-v2:b"].Reference with { PostId = "999" }]));
    }

    [Fact]
    public void ThousandDistinctBindingsCostOneLookupEach()
    {
        Dictionary<string, MediaAttachmentBinding> bindings = new(StringComparer.Ordinal);
        MediaTagHandoverIndex.BuildsOnThread = 0;
        MediaTagHandoverIndex.LookupsOnThread = 0;
        MediaTagHandoverIndex index = MediaTagHandoverIndex.Build(bindings);
        for (int i = 0; i < 1000; i++)
        {
            var binding = IndexBinding(i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), position: i);
            bindings.Add(binding.Reference.RevisionKey, binding);
            Assert.Empty(index.Handovers(bindings, [binding.Reference]));
        }
        Assert.Equal(1, MediaTagHandoverIndex.BuildsOnThread);
        Assert.Equal(1000, MediaTagHandoverIndex.LookupsOnThread);
    }
}
