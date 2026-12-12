using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class ArchivePreviewTests
{
    private static readonly ResourceId Id = new("custom", "b", "42");

    [Fact]
    public async Task ReadsFirstCapturedPostAndAttachmentWithoutOpeningMedia()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string absentMediaPath = Path.Combine(directory.Path, "absent", "image.jpg");
        await catalog.CaptureAsync(new CapturedThreadSnapshot(Id, "https://example.test/b/thread/42", "title",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            [
                new CapturedPost("later", 2, PostFieldPresence.Html, Html: "second"),
                new CapturedPost("first", 1, PostFieldPresence.Html | PostFieldPresence.Attachments,
                    Html: "<b>First &amp; text</b> " + new string('x', 600),
                    Attachments: [new CapturedAttachment(0, "image", PlannedPath: absentMediaPath)])
            ]));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        IReadOnlyDictionary<ResourceId, ArchiveThreadPreview> previews = await reader.ReadThreadPreviewsAsync([Id, Id]);

        ArchiveThreadPreview preview = Assert.Single(previews).Value;
        Assert.Equal("first", preview.FirstPostId);
        Assert.StartsWith("First & text", preview.FirstCapturedText);
        Assert.Equal(400, preview.FirstCapturedText.Length);
        Assert.Equal("image", preview.FirstAttachment?.MediaId);
        Assert.Equal(absentMediaPath, preview.FirstAttachment?.PlannedPath);
        Assert.False(Directory.Exists(Path.GetDirectoryName(absentMediaPath)));
    }

    [Theory]
    [InlineData("custom", "op text")]
    [InlineData("4chan", "")]
    public async Task ProviderOpeningTitleUsesOrdinalOnlyForOpaqueIdentifiers(string source, string expected)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        ResourceId thread = new(source, "b", "42");
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://example.test/b/thread/42", "",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            [new CapturedPost("43", 0, PostFieldPresence.Html, Html: "op text")]));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        var title = await reader.ReadThreadTitleAsync(thread, false, default);
        Assert.Equal(expected, title!.Value.OpeningText);
        var preview = Assert.Single(await reader.ReadThreadPreviewsAsync([thread], new HashSet<ResourceId> { thread }, false, default)).Value;
        Assert.Equal(expected, preview.VisibleOpeningTitle);
    }

    [Fact]
    public async Task PartialArchiveWithoutOpeningPostKeepsPreviewTextButNoOpeningText()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(Id, "https://example.test/b/thread/42", "",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            [new CapturedPost("43", 1, PostFieldPresence.Html, Html: "a reply")]));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveThreadPreview preview = Assert.Single(await reader.ReadThreadPreviewsAsync([Id])).Value;

        Assert.Equal("a reply", preview.FirstCapturedText);
        Assert.Equal("", preview.OpeningText);
        // The list title agrees with the reader even if only a reply was captured.
        Assert.Equal("No. 42", ThreadTitleText.Display(Id, "", preview.OpeningText));
        var title = await reader.ReadThreadTitleAsync(Id, showSpoilers: false, default);
        Assert.Equal(string.Empty, title!.Value.OpeningText);
    }

    [Fact]
    public async Task OpeningTextIsSetWhenTheFirstPostIsTheOpeningPost()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(Id, "https://example.test/b/thread/42", "",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            [new CapturedPost("42", 0, PostFieldPresence.Html, Html: "op text"),
             new CapturedPost("43", 1, PostFieldPresence.Html, Html: "reply")]));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        Assert.Equal("op text", Assert.Single(await reader.ReadThreadPreviewsAsync([Id])).Value.OpeningText);
    }

    [Fact]
    public async Task TwoChOpeningPostSuppliesTheListPreviewWhenAReplySortsFirstByStoredOrdinalAndTextId()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        ResourceId id = new("2ch", "gg", "649638");
        DateTimeOffset captured = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://example.test/gg/res/649638.html", "",
            ThreadSourceState.Archived, captured, directory.Path,
            [
                new CapturedPost("649638", 0, PostFieldPresence.PostedAt | PostFieldPresence.Html | PostFieldPresence.Attachments,
                    PostedAt: new DateTimeOffset(2017, 1, 1, 0, 0, 0, TimeSpan.Zero), Html: "opening post",
                    Attachments: [new CapturedAttachment(0, "op-image", OriginalFileName: "189223244.jpg")]),
                new CapturedPost("2380017", 0, PostFieldPresence.Html, Html: "&gt;&gt;2380017"),
                new CapturedPost("2380018", 0, PostFieldPresence.Attachments,
                    Attachments: [new CapturedAttachment(0, "reply-image", OriginalFileName: "reply.jpg")])
            ]) { DecimalPostOrder = true });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveThreadPreview preview = Assert.Single(await reader.ReadThreadPreviewsAsync([id])).Value;

        var title = await reader.ReadThreadTitleAsync(id, false, default);
        Assert.Equal("opening post", title!.Value.OpeningText);
        Assert.Equal("649638", preview.FirstPostId);
        Assert.Equal("opening post", preview.FirstCapturedText);
        Assert.Equal("opening post", preview.OpeningText);
        CapturedAttachment image = Assert.Single(preview.Attachments);
        Assert.Equal("189223244.jpg", image.OriginalFileName);
        Assert.Equal(image, preview.FirstAttachment);
    }

    [Fact]
    public async Task MissingThreadsAndEmptyRegistrationsAreHandledWithoutFullThreadRead()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Id, "https://example.test/b/thread/42",
            "title", directory.Path, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        IReadOnlyDictionary<ResourceId, ArchiveThreadPreview> previews = await reader.ReadThreadPreviewsAsync(
            [Id, Id with { Thread = "missing" }]);

        ArchiveThreadPreview preview = Assert.Single(previews).Value;
        Assert.Null(preview.FirstPostId);
        Assert.Equal("", preview.FirstCapturedText);
        Assert.Null(preview.FirstAttachment);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ReadThreadPreviewsAsync(
            Enumerable.Repeat(Id, 101).ToArray()));
    }

    private static async Task<ArchiveThreadPreview> PreviewOfAsync(string directory, params CapturedAttachment[] attachments)
    {
        using ProfileLease lease = ProfileLease.Acquire(directory);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(Id, "https://example.test/b/thread/42", "title",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory,
            [
                new CapturedPost("reply", 2, PostFieldPresence.Html | PostFieldPresence.Attachments, Html: "reply",
                    Attachments: [new CapturedAttachment(0, "reply-image")]),
                new CapturedPost("op", 1, PostFieldPresence.Html | PostFieldPresence.Attachments, Html: "opening",
                    Attachments: attachments)
            ]));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory);
        return (await reader.ReadThreadPreviewsAsync([Id]))[Id];
    }

    [Fact]
    public async Task AnOpeningPostWithSeveralMediaListsThemByPositionAndTheFirstIsThePreview()
    {
        using TempDirectory directory = new();
        // Stored out of order on purpose: the preview order is the attachment position, not insertion order.
        ArchiveThreadPreview preview = await PreviewOfAsync(directory.Path,
            new CapturedAttachment(2, "m-2", OriginalFileName: "IMG_4332.jpeg"),
            new CapturedAttachment(0, "m-0", OriginalFileName: "IMG_4328.jpeg"),
            new CapturedAttachment(1, "m-1", OriginalFileName: "IMG_4327.jpeg"));

        Assert.Equal("op", preview.FirstPostId);
        Assert.Equal(new[] { 0, 1, 2 }, preview.Attachments.Select(item => item.Position));
        Assert.Equal(new[] { "IMG_4328.jpeg", "IMG_4327.jpeg", "IMG_4332.jpeg" }, preview.Attachments.Select(item => item.OriginalFileName));
        Assert.Equal(preview.Attachments[0], preview.FirstAttachment);
        Assert.Equal("m-0", preview.FirstAttachment?.MediaId);
    }

    [Fact]
    public async Task AnOpeningPostWithOneMediumKeepsExactlyThatMedium()
    {
        using TempDirectory directory = new();
        ArchiveThreadPreview preview = await PreviewOfAsync(directory.Path, new CapturedAttachment(0, "only", OriginalFileName: "one.png"));

        CapturedAttachment only = Assert.Single(preview.Attachments);
        Assert.Equal("only", only.MediaId);
        Assert.Equal(only, preview.FirstAttachment);
    }

    [Fact]
    public async Task AnOpeningPostWithoutMediaHasNoPreviewMediaEvenWhenAReplyHasSome()
    {
        using TempDirectory directory = new();
        ArchiveThreadPreview preview = await PreviewOfAsync(directory.Path);

        Assert.Equal("op", preview.FirstPostId);
        Assert.Null(preview.FirstAttachment);
        Assert.Empty(preview.Attachments);
    }

    [Fact]
    public async Task PreviewAttachmentsAreBoundedPerThread()
    {
        using TempDirectory directory = new();
        ArchiveThreadPreview preview = await PreviewOfAsync(directory.Path,
            Enumerable.Range(0, 40).Select(index => new CapturedAttachment(index, "m-" + index)).ToArray());

        Assert.Equal(32, preview.Attachments.Count);
        Assert.Equal(Enumerable.Range(0, 32), preview.Attachments.Select(item => item.Position));
    }
}
