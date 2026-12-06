using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Interop.Sidecars;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SidecarDiskReadMeteringTests
{
    [Fact]
    public async Task SidecarImportCountsEachFileByteOnce()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "external.png.json");
        byte[] content = """{"metadata":{"tags":["coast"]}}"""u8.ToArray();
        await File.WriteAllBytesAsync(path, content);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        MediaSidecarImport preview = await MediaSidecarImport.ReadAsync(path, default);
        Assert.Equal(content.LongLength, Volatile.Read(ref local.DiskRead) - before);
        Assert.Equal(new[] { "coast" }, preview.Tags);
    }
}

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
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedFlatSidecarImportPreservesPersonAssignments(bool xmp)
    {
        using TempDirectory folder = new();
        string profile = Directory.CreateDirectory(Path.Combine(folder.Path, "profile")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(folder.Path, "media")).FullName;
        new Config
        {
            DownloadPath = media,
            DownloadsPaused = true,
            AutomaticUpdateChecks = false
        }.SaveConfig(profile);

        ResourceId thread = new("source", "board", "42");
        const string fileName = "original.png";
        const string url = "https://fixture.invalid/original.png";
        byte[] original = [2, 3, 5, 7];
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(original));
        string md5 = Convert.ToBase64String(MD5.HashData(original));
        MediaProviderMetadata provider = new("image", "original", url, fileName, original.Length, md5, sha256);
        string revision = MediaRevisionKeys.CreateAttachmentKey(thread, "42", 0, provider);
        CapturedPost post = new("42", 0, PostFieldPresence.Attachments, Attachments:
        [
            new(0, provider.MediaId, provider.Variant, url, fileName, ExpectedSize: original.Length, ExpectedMd5: md5)
            { ExpectedSha256 = sha256, AttachmentRevisionKey = revision }
        ]);

        await File.WriteAllBytesAsync(Path.Combine(media, fileName), original);
        string manifestPath = Path.Combine(media, ".meowchan-manifest.json");
        var manifestEntry = new
        {
            MediaIdentifier = provider.MediaId, provider.Variant, SourceUrl = url, FileName = fileName,
            Length = original.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = fileName
        };
        var entries = new Dictionary<string, object> { [fileName] = manifestEntry };
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(media);
        string assetId = Assert.Single(manifest.GetPage()).AssetId;
        MediaAttachmentBinding binding = new(new(thread, post.PostId, 0, revision),
            MediaRevisionKeys.CreateAcquisitionKey(thread, provider), assetId, provider,
            new(original.Length, md5, sha256), new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
        {
            Version = 3,
            Entries = entries,
            Assets = new Dictionary<string, object> { [assetId] = new { RequestedFileName = fileName, Entry = manifestEntry } },
            AttachmentBindings = new Dictionary<string, MediaAttachmentBinding> { [revision] = binding }
        }));

        Guid personId = Guid.Parse("a17fea79-e2b0-4092-8098-c7ccba326758");
        const string personName = "Existing Performer";
        const string alias = "Shared Alias";
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await catalog.CapturePreservingRevisionsAsync(new(thread, "https://fixture.invalid/thread/42", "Fixture",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, media, [post]));
            Assert.True(PrivateMediaTagTarget.TryCreate(binding.Reference, provider.MediaId, provider.Variant,
                TransferMediaRole.Original, sha256, out var bound, out _));

            MediaPersonStore people = new(profile, lease);
            using var admission = lease.Admission.EnterStoreWriter();
            Assert.Single(people.SetAdmitted(personId, new(personId, personName, "Fixture Qualifier", [alias]),
                [new MediaTagSubject.Bound(bound!)], true, 0, admission).Added);
        }

        string peoplePath = Path.Combine(profile, MediaPersonStore.FileName);
        byte[] peopleBefore = await File.ReadAllBytesAsync(peoplePath);
        string sidecarPath = Path.Combine(folder.Path, xmp ? "external.png.xmp" : "external.png.json");
        string[] flatTags = [personName, alias, "performer:External Performer", "artist:Example", "character:Example"];
        SidecarExportResult sidecar = xmp ? DigiKamXmpCodec.Serialize(flatTags, null, null)
            : PassiveSidecarCodec.SerializeChosenTags(flatTags);
        Assert.Equal(SidecarError.None, sidecar.Error);
        await File.WriteAllBytesAsync(sidecarPath, sidecar.Utf8.ToArray());

        MediaTagSubject.Bound target;
        await using (DesktopSessionHost host = new(profile, []))
        {
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(DesktopSessionState.Ready, host.State);
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(thread));
            manifest = await host.OpenMediaManifestAsync(media, default);
            GalleryEntry gallery = Assert.Single(GallerySelection.Build(archived, [manifest]).Entries);
            target = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(gallery));

            MediaSidecarImport first = await MediaSidecarImport.ReadAsync(sidecarPath, default);
            MediaSidecarTagChanges plan = first.PlanTags(host.GetPrivateTagSnapshot().Snapshot!, target);
            Assert.Equal(flatTags, plan.Tags);
            PrivateTagCommit commit = await host.ImportSidecarTagsAsync(gallery, target, plan.Tags, plan.Revision, default);
            Assert.True(commit.Changed);
            Assert.Equal(peopleBefore, await File.ReadAllBytesAsync(peoplePath));

            MediaSidecarImport repeated = await MediaSidecarImport.ReadAsync(sidecarPath, default);
            PrivateTagStoreSnapshot freeTags = Assert.IsType<PrivateTagStoreSnapshot>(host.GetPrivateTagSnapshot().Snapshot);
            MediaSidecarTagChanges repeatedPlan = repeated.PlanTags(freeTags, target);
            Assert.Empty(repeatedPlan.Tags);
            Assert.Equal(flatTags.Length, repeatedPlan.AlreadyAssigned);
            Assert.Equal(flatTags.Order(StringComparer.Ordinal),
                freeTags.TagsOf(target.Target).Select(tag => tag.Name.Display).Order(StringComparer.Ordinal));
        }

        Assert.Equal(peopleBefore, await File.ReadAllBytesAsync(peoplePath));
        using ProfileLease reopened = ProfileLease.Acquire(profile);
        MediaPersonSnapshot snapshot = new MediaPersonStore(profile, reopened).ReadSnapshot();
        Assert.Equal(personId, Assert.Single(snapshot.Persons).PersonId);
        Assert.Single(snapshot.Assignments);
        Assert.True(snapshot.Carries(personId, target));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmedImportFeedbackSurvivesAConflictInTheOtherStoreAndExpiresAtANewPair(bool tagsFirst)
    {
        using TempDirectory folder = new();
        using ProfileLease lease = ProfileLease.Acquire(folder.Path);
        PrivateTagStore tags = new(folder.Path, lease);
        MediaRatingStore ratings = new(folder.Path, lease);
        ResourceId thread = new("source", "board", "42");
        string sha256 = new('c', 64);
        FavoriteAssetKey key = new(thread, "image", "original", sha256);
        Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(thread, "100", 0,
            "att-v2:" + new string('a', 64)), key.MediaIdentifier, key.Variant, TransferMediaRole.Original,
            sha256, out PrivateMediaTagTarget? target, out _));

        TagId tag = tags.Define("coast").Tag;
        long tagRevision = tags.ReadSnapshot().Revision;
        ratings.Set(key, 3);
        string firstPath = Path.Combine(folder.Path, "first.png.xmp");
        MediaSidecarCommitStatus status = new();
        status.SelectPair(firstPath);
        if (tagsFirst)
        {
            Assert.True(tags.SetMedia(tag, target, true, tagRevision).Changed);
            status.TagsSaved = "tags saved";
            ratings.Set(key, 2);
            Assert.False(ratings.TryApplySidecar(key, (3, null), (4, null), default));
            Assert.Equal(2, Assert.Single(ratings.List()).Value);
            Assert.Equal(tag, Assert.Single(tags.ReadSnapshot().TagsOf(target!)).Id);
            Assert.Equal("tags saved", status.Summary);
        }
        else
        {
            Assert.True(ratings.TryApplySidecar(key, (3, null), (4, null), default));
            status.RatingsSaved = "rating saved";
            tags.Define("changed");
            var conflict = Assert.Throws<PrivateTagStoreException>(() => tags.SetMedia(tag, target, true, tagRevision));
            Assert.Equal(PrivateTagStoreError.StaleRevision, conflict.Error);
            Assert.Equal(4, Assert.Single(ratings.List()).Value);
            Assert.Empty(tags.ReadSnapshot().TagsOf(target!));
            Assert.Equal("rating saved", status.Summary);
        }

        string? saved = status.Summary;
        status.SelectPair(firstPath);
        Assert.Equal(saved, status.Summary);
        status.SelectPair(Path.Combine(folder.Path, "different.png.xmp"));
        Assert.Null(status.Summary);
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
