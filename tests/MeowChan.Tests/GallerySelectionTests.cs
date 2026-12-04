using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class GallerySelectionTests
{
    [Fact]
    public async Task SearchSelectionCrossesThreadPagesAndFreezesOrderWhileThreadSequenceCrossesPostPages()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        ResourceId first = new("4chan", "g", "1000");
        // More than both the 50-post UI page and the 500-post public reader page.
        CapturedPost[] posts = Enumerable.Range(0, 502).Select(index => new CapturedPost(
            (1000 + index).ToString(), index, PostFieldPresence.All, Html: index == 0 ? "needle" : "other post",
            Attachments: new[] { Attachment(0), Attachment(1) })).ToArray();
        for (int index = 0; index < 52; index++)
        {
            ResourceId id = new("4chan", "g", (1000 + index).ToString());
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, $"https://boards.4chan.org/g/thread/{id.Thread}",
                "Same title", ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
                index == 0 ? posts : new[] { new CapturedPost(id.Thread!, 0, PostFieldPresence.All, Html: "needle") }));
        }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveThreadQuery query = new("needle", Sort: ArchiveThreadSort.Title);
        IReadOnlyList<ResourceId> frozen = await reader.SelectThreadIdsAsync(query);
        Assert.Equal(52, frozen.Count);
        Assert.Equal(frozen, await reader.SelectThreadIdsAsync(query));
        Assert.Equal(52, frozen.Distinct().Count());
        await catalog.CaptureAsync(new CapturedThreadSnapshot(new ResourceId("4chan", "g", "9999"),
            "https://boards.4chan.org/g/thread/9999", "Same title", ThreadSourceState.Archived,
            DateTimeOffset.UtcNow, directory.Path, new[] { new CapturedPost("9999", 0, PostFieldPresence.All, Html: "needle") }));
        Assert.Equal(52, frozen.Count);
        Assert.Equal(53, (await reader.SelectThreadIdsAsync(query)).Count);
        MediaAssetSnapshot manifest = await CreateManifestAsync(directory.Path);
        ArchivedThreadView thread = (await reader.ReadThreadAsync(first))!;
        manifest = await CommittedMediaTestFixture.BindAsync(directory.Path, first, posts);
        GalleryThreadResult sequence = GallerySelection.Build(thread, new[] { manifest });
        Assert.Equal(1004, sequence.Entries.Count);
        Assert.Equal("1050", sequence.Entries[100].Post!.PostId);
        Assert.Equal("1501", sequence.Entries[^1].Post!.PostId);
        Assert.Equal(1, sequence.Entries[^1].Attachment!.Position);
        Assert.Equal(1004, sequence.Entries.Select(entry => entry.EntryKey).Distinct().Count());
        Assert.Single(sequence.Entries.Select(entry => entry.Key).Distinct());
        // A second thread with the same asset filename and ID remains a different identity.
        ArchivedThreadView other = (await reader.ReadThreadAsync(frozen.First(id => id != first)))!;
        GalleryEntry otherEntry = Assert.Single(GallerySelection.Build(other, new[] { manifest }).Entries);
        Assert.NotEqual(sequence.Entries[0].Key, otherEntry.Key);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(first, thread.Summary.Url, "Same title",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            new[] { new CapturedPost("2000", 502, PostFieldPresence.All, Attachments: new[] { Attachment(0) }) }));
        Assert.Equal(1004, sequence.Entries.Count);
        ArchivedThreadView updated = (await reader.ReadThreadAsync(first))!;
        manifest = await CommittedMediaTestFixture.BindAsync(directory.Path, first, updated.GetPosts(500, 500));
        Assert.Equal(1005, GallerySelection.Build(updated, new[] { manifest }).Entries.Count);
    }

    [Fact]
    public async Task VideoMediaRetainsCapturedPostAssociationWithoutChangingImageOnlyDefault()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        ResourceId id = new("4chan", "g", "42");
        await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/42", "Video",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            new[] { new CapturedPost("43", 0, PostFieldPresence.All,
                Attachments: new[] { Attachment(0) with { OriginalFileName = "shared.webm" } }) }));
        MediaAssetSnapshot manifest = await CreateManifestAsync(directory.Path, "shared.webm");
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchivedThreadView thread = (await reader.ReadThreadAsync(id))!;
        manifest = await CommittedMediaTestFixture.BindAsync(directory.Path, id, thread.GetPosts());
        Assert.Empty(GallerySelection.Build(thread, new[] { manifest }).Entries);
        GalleryEntry entry = Assert.Single(GallerySelection.Build(thread, new[] { manifest }, includeOtherMedia: true).Entries);
        Assert.Equal(SavedMediaKind.Video, entry.Kind);
        Assert.Equal("43", entry.Post!.PostId);
        Assert.Equal(0, entry.Attachment!.Position);
        Assert.False(entry.LocalTagEligible);
    }

    [Fact]
    public async Task ThousandLegacyAttachmentsResolveInPostOrderAcrossManifestRoots()
    {
        using TempDirectory directory = new();
        const int count = 1000;
        const int split = count * 3 / 4;
        byte[] bytes = [1, 2, 3];
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        CapturedPost[] posts = new CapturedPost[count];
        Dictionary<string, object> first = new();
        Dictionary<string, object> second = new();

        for (int index = 0; index < count; index++)
        {
            string mediaId = index.ToString("D4");
            string name = mediaId + ".png";
            string url = "https://offline.invalid/" + name;
            (index < split ? first : second).Add(name, new
            {
                MediaIdentifier = mediaId, SourceUrl = url, FileName = name,
                Length = bytes.Length, Sha256 = sha256, Md5 = md5
            });
            posts[index] = new CapturedPost((count - index).ToString(), index, PostFieldPresence.All,
                Attachments: [new(0, mediaId, Url: url, ExpectedSize: bytes.Length, ExpectedMd5: md5)]);
        }

        MediaAssetSnapshot firstRoot = await OpenLegacyRoot("a", first, version: 2);
        MediaAssetSnapshot secondRoot = await OpenLegacyRoot("z", second, version: 4);
        ArchivedThreadView thread = LegacyThread(directory.Path, posts);
        GalleryThreadResult result = GallerySelection.Build(thread, [secondRoot, firstRoot]);

        Assert.Equal(count, result.Entries.Count);
        Assert.Equal(1, result.LegacyIndexBuilds);
        Assert.Equal(count, result.LegacyCandidatesExamined);
        Assert.Empty(result.Warnings);
        for (int index = 0; index < count; index++)
        {
            GalleryEntry entry = result.Entries[index];
            Assert.Equal(posts[index].PostId, entry.Post!.PostId);
            Assert.Equal(posts[index].Attachments![0].MediaId, entry.Asset.MediaIdentifier);
            Assert.Same(index < split ? firstRoot : secondRoot, entry.Manifest);
            Assert.True(entry.AttachmentResolution!.IsLegacy);
            Assert.False(entry.Unassigned);
            Assert.True(entry.LocalTagEligible);
        }

        async Task<MediaAssetSnapshot> OpenLegacyRoot(string name, Dictionary<string, object> entries, int version)
        {
            string root = Path.Combine(directory.Path, name);
            Directory.CreateDirectory(root);
            string json = version == 2 ? JsonSerializer.Serialize(new { Version = version, Entries = entries })
                : JsonSerializer.Serialize(new { Version = version, Entries = entries,
                    AttachmentBindings = new Dictionary<string, MediaAttachmentBinding>() });
            await File.WriteAllTextAsync(Path.Combine(root, ".meowchan-manifest.json"), json);
            MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(root);
            Assert.Equal(MediaManifestStatus.Available, snapshot.Status);
            Assert.Equal(version, snapshot.ManifestVersion);
            return snapshot;
        }
    }

    [Fact]
    public async Task LegacyCandidatesIncludeFilteredMediaAndCorruptRootsDisableLocalTags()
    {
        using TempDirectory directory = new();
        string imageDirectory = Directory.CreateDirectory(Path.Combine(directory.Path, "a")).FullName;
        string videoDirectory = Directory.CreateDirectory(Path.Combine(directory.Path, "z")).FullName;
        MediaAssetSnapshot image = await CreateManifestAsync(imageDirectory);
        MediaAssetSnapshot video = await CreateManifestAsync(videoDirectory, "shared.webm");
        ArchivedThreadView thread = LegacyThread(directory.Path,
            [new("post", 0, PostFieldPresence.All, Attachments: [Attachment(0)])]);

        GalleryEntry legacy = Assert.Single(GallerySelection.Build(thread, [image]).Entries);
        Assert.True(legacy.AttachmentResolution!.IsLegacy);
        Assert.True(legacy.LocalTagEligible);
        GalleryEntry ambiguous = Assert.Single(GallerySelection.Build(thread, [video, image]).Entries);
        Assert.True(ambiguous.Unassigned);
        Assert.True(ambiguous.LocalTagEligible);
        Assert.All(GallerySelection.Build(thread, [video, image], includeOtherMedia: true).Entries,
            entry => Assert.True(entry.Unassigned));

        MediaAssetReference rejectedImage = Assert.Single(image.GetPage()) with { Md5 = "" };
        MediaAssetSnapshot differentBytes = new(imageDirectory, MediaManifestStatus.Available, 2, "other", [rejectedImage]);
        GalleryEntry matchedVideo = Assert.Single(GallerySelection.Build(thread, [video, differentBytes], includeOtherMedia: true)
            .Entries.Where(entry => !entry.Unassigned));
        Assert.Same(video, matchedVideo.Manifest);
        Assert.True(matchedVideo.AttachmentResolution!.IsLegacy);

        await File.WriteAllTextAsync(Path.Combine(videoDirectory, ".meowchan-manifest.json"), "{truncated");
        MediaAssetSnapshot corrupt = await MediaAssetReader.OpenAsync(videoDirectory);
        GalleryThreadResult damaged = GallerySelection.Build(thread, [image, corrupt]);
        Assert.Equal(MediaManifestStatus.Corrupt, corrupt.Status);
        Assert.Equal(videoDirectory + ": " + corrupt.Warning, Assert.Single(damaged.Warnings));
        GalleryEntry loose = Assert.Single(damaged.Entries);
        Assert.True(loose.Unassigned);
        Assert.False(loose.LocalTagEligible);
    }

    private static ArchivedThreadView LegacyThread(string directory, CapturedPost[] posts)
        => new(new(new ResourceId("4chan", "g", "42"), "https://boards.4chan.org/g/thread/42",
            "Legacy", directory, ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, null, posts.Length, 0),
            posts, decimalPostOrder: false);

    private static CapturedAttachment Attachment(int position) => new(position, "shared", Url: "https://offline.invalid/shared.png",
        ExpectedSize: 3, ExpectedMd5: Convert.ToBase64String(MD5.HashData(new byte[] { 1, 2, 3 })));

    private static async Task<MediaAssetSnapshot> CreateManifestAsync(string directory, string fileName = "shared.png")
    {
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [fileName] = new { MediaIdentifier = "shared", SourceUrl = "https://offline.invalid/shared.png",
                    FileName = fileName, Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes)) }
            }
        }));
        return await MediaAssetReader.OpenAsync(directory);
    }
}
