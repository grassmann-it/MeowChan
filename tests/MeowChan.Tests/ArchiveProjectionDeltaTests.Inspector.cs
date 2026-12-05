using System.Globalization;
using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// P-056: the inspector reads the opening post and the latest posts as a point projection, identical to a full read's posts.
public partial class ArchiveProjectionDeltaTests
{
    private static readonly ResourceId InspectorThread = new("4chan", "g", "56000");
    private const string InspectorUrl = "https://boards.4chan.org/g/thread/56000";

    [Fact]
    public async Task InspectorExcerptOfFiveThousandPostsEqualsTheFullReadThroughEditAndDeletion()
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media");
        CapturedPost[] posts = Enumerable.Range(0, 5000).Select(InspectorPost).ToArray();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
        // Stored out of order: the projection must use the archive order, not the insert order.
        await catalog.CaptureAsync(InspectorSnapshot(media, posts.Reverse().ToArray()));

        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path))
        {
            ArchivedThreadExcerpt excerpt = await InspectorAssertExcerptAsync(reader, InspectorThread, 24);
            Assert.Equal(5000, excerpt.PostCount);
            Assert.Equal("56000", excerpt.OpeningPostId);
            Assert.Equal(25, excerpt.Posts.Count);
            Assert.Equal(0, excerpt.Indexes[0]);
            Assert.Equal(4999, excerpt.Indexes[^1]);
            Assert.Equal(new[] { media }, excerpt.MediaDirectories);
            // No recent posts: only the opening post. More than the thread holds: every post.
            Assert.Equal("56000", Assert.Single((await InspectorAssertExcerptAsync(reader, InspectorThread, 0)).Posts).PostId);
        }

        // An edit of the latest post, a deleted reply and a deleted attachment come through the projection unchanged.
        CapturedPost edited = InspectorPost(4999) with { Html = "<p>edited latest</p>", Subject = "Edited" };
        CapturedPost deleted = InspectorPost(4990) with
        {
            IsDeleted = true,
            Attachments = [new CapturedAttachment(0, null, IsDeleted: true)]
        };
        await catalog.CaptureAsync(InspectorSnapshot(media, [edited, deleted]) with { CapturedAt = DateTimeOffset.UtcNow.AddMinutes(1) });
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path))
        {
            ArchivedThreadExcerpt excerpt = await InspectorAssertExcerptAsync(reader, InspectorThread, 24);
            CapturedPost latest = excerpt.Posts[^1];
            Assert.Equal("<p>edited latest</p>", latest.Html);
            CapturedPost reply = excerpt.Posts.Single(post => post.PostId == "60990");
            Assert.True(reply.IsDeleted);
            Assert.True(Assert.Single(reply.Attachments!).IsDeleted);
            Assert.NotNull(Assert.Single(reply.Attachments!).MediaId);
        }
    }

    [Fact]
    public async Task InspectorExcerptKeepsOrdinalOrderForOpaqueAndMixedIdentities()
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media");
        ResourceId opaque = new("opaque-source", "b", "root");
        // Equal ordinals tie-break by post identity; numeric-looking identities do not sort numerically here.
        CapturedPost[] opaquePosts =
        [
            new("root", 5, PostFieldPresence.Html, Html: "opening"), new("10", 7, PostFieldPresence.Html, Html: "a"),
            new("9", 7, PostFieldPresence.Html, Html: "b"), new("early", 1, PostFieldPresence.Html, Html: "first by ordinal"),
            new("z", 9, PostFieldPresence.Html, Html: "latest")
        ];
        // A 4chan thread with one non-decimal identity falls back to ordinal order for the whole thread.
        ResourceId mixed = new("4chan", "g", "300");
        CapturedPost[] mixedPosts =
        [
            new("300", 2, PostFieldPresence.Html, Html: "opening"), new("1000", 0, PostFieldPresence.Html, Html: "low ordinal"),
            new("x9", 3, PostFieldPresence.Html, Html: "opaque"), new("301", 4, PostFieldPresence.Html, Html: "reply"),
            new("299", 5, PostFieldPresence.Html, Html: "latest")
        ];
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(opaque, "https://opaque.test/b/root", "Opaque",
                ThreadSourceState.Active, DateTimeOffset.UtcNow, media, opaquePosts));
            await catalog.CaptureAsync(new CapturedThreadSnapshot(mixed, "https://boards.4chan.org/g/thread/300", "Mixed",
                ThreadSourceState.Active, DateTimeOffset.UtcNow, media, mixedPosts));
        }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        for (int recent = 0; recent <= 5; recent++)
        {
            ArchivedThreadExcerpt first = await InspectorAssertExcerptAsync(reader, opaque, recent);
            Assert.Equal("early", first.OpeningPostId); // The first post in archive order opens an opaque thread.
            Assert.False(first.UsesDecimalOrder);
            ArchivedThreadExcerpt second = await InspectorAssertExcerptAsync(reader, mixed, recent);
            Assert.Equal("300", second.OpeningPostId);
            Assert.False(second.UsesDecimalOrder);
        }
        Assert.Null(await reader.ReadThreadExcerptAsync(opaque with { Thread = "missing" }, 3));
    }

    // Asserts that every excerpt post equals the full read's post at its position and that the excerpt holds exactly the
    // opening post and the latest posts a full-read projection would take.
    private static async Task<ArchivedThreadExcerpt> InspectorAssertExcerptAsync(ArchiveReader reader, ResourceId id, int recent)
    {
        ArchivedThreadView full = (await reader.ReadThreadAsync(id))!;
        ArchivedThreadExcerpt excerpt = (await reader.ReadThreadExcerptAsync(id, recent))!;
        Assert.Equal(full.PostCount, excerpt.PostCount);
        Assert.Equal(full.Summary, excerpt.Summary);
        Assert.Equal(full.MediaDirectories, excerpt.MediaDirectories);
        Assert.Equal(full.DecimalPostOrder, excerpt.DecimalPostOrder);
        string? opening = ArchivePostOrder.OpeningPostId(full);
        Assert.Equal(opening, excerpt.OpeningPostId);
        int openingIndex = opening == null ? -1 : full.FindPostIndex(opening);
        List<int> expected = new();
        for (int index = full.PostCount - 1; index >= 0 && expected.Count < recent; index--)
            if (index != openingIndex) expected.Add(index);
        if (openingIndex >= 0) expected.Add(openingIndex);
        expected.Sort();
        Assert.Equal(expected, excerpt.Indexes);
        for (int position = 0; position < excerpt.Posts.Count; position++)
            InspectorAssertSamePost(full.Posts[excerpt.Indexes[position]], excerpt.Posts[position]);
        // The view of the excerpt keeps the full read's relative order and opening post.
        ArchivedThreadView view = excerpt.ToView();
        Assert.Equal(excerpt.Posts.Select(post => post.PostId), view.Posts.Select(post => post.PostId));
        Assert.Equal(opening, ArchivePostOrder.OpeningPostId(view));
        return excerpt;
    }

    private static void InspectorAssertSamePost(CapturedPost expected, CapturedPost actual)
    {
        Assert.Equal(expected with { Attachments = null }, actual with { Attachments = null });
        if (expected.Attachments == null) Assert.Null(actual.Attachments);
        else Assert.Equal(expected.Attachments, actual.Attachments!);
    }

    private static CapturedThreadSnapshot InspectorSnapshot(string media, CapturedPost[] posts) => new(InspectorThread, InspectorUrl,
        "Inspector projection", ThreadSourceState.Active, DateTimeOffset.UtcNow, media, posts);

    private static CapturedPost InspectorPost(int index)
    {
        string id = (56000 + index).ToString(CultureInfo.InvariantCulture);
        // Every tenth post has an attachment with dimensions and integrity metadata; every seventh none at all.
        IReadOnlyList<CapturedAttachment>? attachments = Array.Empty<CapturedAttachment>();
        if (index % 10 == 0)
            attachments = new[] { new CapturedAttachment(0, "m" + id, Url: "https://i.4cdn.org/g/" + id + ".png", OriginalFileName: id + ".png",
                ExpectedSize: 1000 + index) { Width = 100 + index % 50, Height = 80, ExpectedSha256 = new string('a', 64) } };
        else if (index % 7 == 0) attachments = null;
        return new CapturedPost(id, index, PostFieldPresence.All, DateTimeOffset.UnixEpoch.AddSeconds(index),
            index == 0 ? "Opening" : null, "Anonymous", "<p>post " + id + "</p>", false, attachments);
    }
}
