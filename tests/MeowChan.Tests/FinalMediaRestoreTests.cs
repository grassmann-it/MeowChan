using System.Collections;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class FinalMediaRestoreTests
{
    [Fact]
    public void RestoreScansPostsTwiceAndGroupsOnlyExactProviderEvidence()
    {
        using HttpClient client = new();
        FourChanBoard board = new(new FourChanImageBoard(client), new Uri("https://boards.4chan.org/g/"));
        FourChanThread thread = new(board, new Uri("https://boards.4chan.org/g/thread/123"));
        string path = Path.Combine(Path.GetTempPath(), "example.jpg");
        CapturedAttachment first = new(0, "a", Url: "https://example.test/a.jpg", PlannedPath: path)
            { AttachmentRevisionKey = "ref-1" };
        CapturedPost Post(string id, CapturedAttachment attachment) =>
            new(id, 1, PostFieldPresence.Attachments, Attachments: [attachment]);
        CountedPosts posts = new([
            Post("1", first),
            Post("2", first with { PlannedPath = null, AttachmentRevisionKey = "ref-2" }),
            Post("3", first with { ProviderSizeHint = new MediaProviderSizeHint("1", "KiB"), AttachmentRevisionKey = "ref-3" }),
            Post("4", first with { Variant = "preview", AttachmentRevisionKey = "ref-4" }),
            Post("5", first with { MediaId = "legacy", AttachmentRevisionKey = null })
        ]);
        CapturedThreadSnapshot snapshot = new(new("4chan", "g", "123"), thread.Url, "", ThreadSourceState.Archived,
            DateTimeOffset.UtcNow, Path.GetDirectoryName(path)!, posts);
        Dictionary<string, DownloadItem> media = new();
        thread.RestoreFinalMedia(snapshot, media, tupleKeys: false, CancellationToken.None);

        Assert.Equal(2, posts.Passes);
        Assert.Equal(3, media.Count);
        Assert.Equal(new[] { "ref-1", "ref-2" }, media["a"].AttachmentReferences.Select(r => r.RevisionKey));
        Assert.Equal("ref-4", Assert.Single(media.Values.Single(m => m.Variant == "preview").AttachmentReferences).RevisionKey);
        Assert.Empty(media["legacy"].AttachmentReferences);
    }

    private sealed class CountedPosts(CapturedPost[] posts) : IReadOnlyList<CapturedPost>
    {
        internal int Passes { get; private set; }
        public int Count => posts.Length;
        public CapturedPost this[int index] => posts[index];
        public IEnumerator<CapturedPost> GetEnumerator()
        {
            Passes++;
            return ((IEnumerable<CapturedPost>)posts).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
