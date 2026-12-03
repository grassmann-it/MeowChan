using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Interop.Sidecars;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

public sealed class MediaSidecarImportTests
{
    [Fact]
    public async Task HydrusPreviewNormalizesDeduplicatesAndKeepsTagsScopedToTheChosenBinding()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "external.png.json");
        const string input = """{"metadata":{"tags":[" coast ","Coast","old-label","bad\nname","already"]}}""";
        await File.WriteAllTextAsync(path, input);
        MediaSidecarImport preview = await MediaSidecarImport.ReadAsync(path, default);
        ResourceId thread = new("source", "board", "42");
        MediaTagSubject.Bound first = Target("100", 'a');
        MediaTagSubject.Bound second = Target("101", 'b');
        Assert.NotEqual(first, second);
        var shared = new FavoriteAssetKey(thread, first.Target.MediaId, first.Target.Variant, first.Target.Sha256);
        Assert.Equal(shared, new FavoriteAssetKey(thread, second.Target.MediaId, second.Target.Variant, second.Target.Sha256));
        using ProfileLease lease = ProfileLease.Acquire(folder.Path);
        PrivateTagStore store = new(folder.Path, lease);
        TagId assigned = store.Define("already").Tag;
        store.SetMedia(assigned, first.Target, true);
        TagId canonical = store.Define("Canonical").Tag;
        store.AddAlias(canonical, "old-label");
        PrivateTagStoreSnapshot snapshot = store.ReadSnapshot();
        var firstPlan = preview.PlanTags(snapshot, first);
        var secondPlan = preview.PlanTags(snapshot, second);

        Assert.Equal(new[] { "coast", "Canonical" }, firstPlan.Tags);
        Assert.Equal(new[] { "coast", "Canonical", "already" }, secondPlan.Tags);
        Assert.Equal((1, 1, 1, 1), (firstPlan.Invalid, firstPlan.Repeated, firstPlan.Aliases, firstPlan.AlreadyAssigned));
        Assert.Equal(snapshot.Revision, store.ReadSnapshot().Revision);
        Assert.Equal(input, await File.ReadAllTextAsync(path));
        Assert.Equal(((int?)3, "blue"), preview.SelectChanges((3, "blue"), true, true));

        MediaTagSubject.Bound Target(string post, char revision)
        {
            Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(thread, post, 0,
                "att-v2:" + new string(revision, 64)), "image", "original", TransferMediaRole.Original,
                new string('c', 64), out PrivateMediaTagTarget? target, out _));
            return new(target!);
        }
    }

    [Theory]
    [InlineData(false, "media.sidecar.tagsMissing")]
    [InlineData(true, "media.sidecar.noTags")]
    public async Task FilePreviewDistinguishesOmittedAndEmptyTagsAndKeepsPickRejectionSeparate(bool emptyBag, string notice)
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "external.png.xmp");
        string subject = emptyBag ? "<dc:subject><rdf:Bag/></dc:subject>" : "";
        await File.WriteAllTextAsync(path, $$"""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description xmlns:xmp="http://ns.adobe.com/xap/1.0/"
                xmlns:k="http://www.digikam.org/ns/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/"
                xmp:Rating="4" k:PickLabel="1">{{subject}}</rdf:Description>
            </rdf:RDF>
            """);
        MediaSidecarImport preview = await MediaSidecarImport.ReadAsync(path, default);
        Assert.Empty(preview.Tags);
        Assert.Equal(emptyBag, preview.HasTags);
        Assert.Equal(notice, preview.TagNoticeKey);
        Assert.True(preview.PickRejected);
        Assert.Equal(((int?)3, "blue"), preview.SelectChanges((3, "blue"), false, false));
        Assert.Equal(((int?)4, "blue"), preview.SelectChanges((3, "blue"), true, false));
    }

    [Fact]
    public async Task HydrusEmptyListIsExplicitlyEmptyInThePreview()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "external.png.json");
        await File.WriteAllTextAsync(path, """{"metadata":{"tags":[]}}""");
        MediaSidecarImport preview = await MediaSidecarImport.ReadAsync(path, default);
        Assert.True(preview.HasTags);
        Assert.Empty(preview.Tags);
        Assert.Equal("media.sidecar.noTags", preview.TagNoticeKey);
    }

    [Fact]
    public void MissingAndUnsupportedXmpFieldsPreserveLocalValuesAndOnlySelectedZeroClears()
    {
        var existing = ((int?)3, "blue");
        var preview = new MediaSidecarImport([], true, RatingState: DigiKamXmpFieldState.Missing,
            ColorState: DigiKamXmpFieldState.Unsupported);
        Assert.Equal(existing, preview.SelectChanges(existing, true, true));

        preview = preview with { RatingState = DigiKamXmpFieldState.Clear, ColorState = DigiKamXmpFieldState.Clear };
        Assert.Equal(existing, preview.SelectChanges(existing, false, false));
        Assert.Equal(((int?)null, "blue"), preview.SelectChanges(existing, true, false));
        Assert.Equal(((int?)3, (string?)null), preview.SelectChanges(existing, false, true));
    }
}
