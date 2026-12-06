using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class ReaderThreadInfoTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");
    private static readonly DateTimeOffset Day = new(new DateTime(2026, 12, 3, 10, 0, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 3)));

    [Fact]
    public void UsesTheVisibleProjectionOrderAndKeepsUnknownDates()
    {
        ArchivedThreadView view = View(
            new("100", 100, PostFieldPresence.All, Day, Html: "https://example.org/stub", Attachments: [new(0, "stub.jpg")]),
            new("101", 101, PostFieldPresence.All, Day, Html: "https://example.org/hidden", Attachments: [new(0, "hidden.jpg")]),
            new("102", 102, PostFieldPresence.All, Day, Attachments: [new(0, "shown.webp")]),
            new("103", 103, PostFieldPresence.All, Day, Attachments: [new(0, "shown.webm")]),
            new("104", 104, PostFieldPresence.All, Attachments: [new(0, "shown.pdf")]));
        ReaderQuoteGraph graph = ReaderQuoteGraph.Build(view, CancellationToken.None);
        ReaderPostProjection projection = ReaderPostProjection.Build(view, graph,
            [new ConcealedFirstTwo()], new ReverseOrder(), new HashSet<string>(), CancellationToken.None);

        ReaderThreadInfo info = Create(projection);

        Assert.Collection(info.Days,
            day => Assert.Equal(new ReaderThreadDay(new DateOnly(2026, 12, 3), 2, "103"), day),
            day => Assert.Equal(new ReaderThreadDay(null, 1, "104"), day));
        Assert.Equal(new[] { SavedMediaKind.Other, SavedMediaKind.Video, SavedMediaKind.Image }, info.Media.Select(item => item.Kind));
        Assert.Empty(info.Links);
        Assert.Empty(Create(projection, hideMedia: true).Media);
    }

    [Fact]
    public void SeparatesUtcTimestampsAtLocalMidnight()
    {
        DateTime midnight = new(2026, 12, 4);
        DateTimeOffset before = Stamp(midnight.AddMinutes(-1));
        DateTimeOffset after = Stamp(midnight.AddMinutes(1));
        ReaderPostProjection projection = ReaderPostProjection.Identity(View(
            new("100", 100, PostFieldPresence.All, before),
            new("101", 101, PostFieldPresence.All, after)));

        ReaderThreadInfo info = Create(projection);

        Assert.Collection(info.Days,
            day => Assert.Equal(new ReaderThreadDay(new DateOnly(2026, 12, 3), 1, "100"), day),
            day => Assert.Equal(new ReaderThreadDay(new DateOnly(2026, 12, 4), 1, "101"), day));

        static DateTimeOffset Stamp(DateTime local) =>
            new(TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.Local));
    }

    [Fact]
    public void GroupsReaderLinksByUrlAndDoesNotExposeHiddenSpoilers()
    {
        ReaderPostProjection projection = ReaderPostProjection.Identity(View(
            new("100", 100, PostFieldPresence.All, Html:
                "https://z.example/pub https://a.example/common https://a.example/common " +
                "<s>https://a.example/masked</s> https://a.example/<s>partial</s> " +
                "<a href='https://a.example/hidden'>unlinked label</a>"),
            new("101", 101, PostFieldPresence.All, Html: "https://a.example/common")));

        ReaderThreadInfo hidden = Create(projection);
        Assert.Equal(new[] { "https://a.example/common", "https://z.example/pub" },
            hidden.Links.Select(item => item.Address.AbsoluteUri));
        Assert.Equal(new[] { "100", "101" }, hidden.Links[0].PostIds);
        Assert.Equal(4, Create(projection, ReaderSpoilerMode.Always).Links.Count);
        Assert.Equal(4, Create(projection, ReaderSpoilerMode.Hide, revealed: ["100"]).Links.Count);
        Assert.Equal(2, Create(projection, ReaderSpoilerMode.Hover).Links.Count);
    }

    [Fact]
    public void OverviewCountsIdentityPeriodAuthorsAndStoredMedia()
    {
        DateTimeOffset later = Day.AddDays(2);
        ReaderPostProjection projection = ReaderPostProjection.Identity(View(
            new("100", 100, PostFieldPresence.All, Day, Author: "Anonymous", Html: "https://a.example/x https://b.example/y"),
            new("101", 101, PostFieldPresence.All, later, Author: "Anonymous", Html: "https://a.example/z"),
            new("102", 102, PostFieldPresence.All, later, Author: "Someone")));
        ReaderThreadInfo info = Create(projection);
        ReaderThreadStoredFile[] files = [new(SavedMediaKind.Image, 100), new(SavedMediaKind.Image, 50), new(SavedMediaKind.Video, 1000)];
        ReaderThreadStatus status = new(Watched: true, Favorite: false, OwnTags: ["tag"]);

        ReaderThreadOverview overview = ReaderThreadOverview.Create(projection, info, files, status, CancellationToken.None);

        Assert.Equal(Thread, overview.Id);
        Assert.Equal(ThreadSourceState.Archived, overview.SourceState);
        Assert.True(overview.CaptureEnabled);
        Assert.Equal((true, false), (overview.Watched, overview.Favorite));
        Assert.Equal((Day, later), (overview.FirstPostAt, overview.LastPostAt));
        Assert.Equal(2, overview.ActiveDays);
        Assert.Equal((3, 3, 0, 0), (overview.TotalPosts, overview.ShownPosts, overview.HiddenPosts, overview.StubPosts));
        Assert.Equal((3, 2, 1, 1150L), (overview.MediaCount, overview.ImageCount, overview.VideoCount, overview.MediaBytes));
        Assert.Equal((3, 2), (overview.LinkCount, overview.DomainCount));
        Assert.Equal(2, overview.AuthorCount);
        Assert.Equal(new[] { "tag" }, overview.OwnTags);
        Assert.Equal(7, overview.Revision);
    }

    [Fact]
    public void OverviewFallsBackToCapturedAttachmentsWithoutAnInventoryAndKnowsNoAuthorsWithoutTheField()
    {
        ReaderPostProjection projection = ReaderPostProjection.Identity(View(
            new CapturedPost("100", 100, PostFieldPresence.PostedAt | PostFieldPresence.Attachments, Day, Attachments: [new(0, "a.png"), new(1, "b.mp4")])));

        ReaderThreadOverview overview = ReaderThreadOverview.Create(projection, Create(projection), null, ReaderThreadStatus.Unknown,
            CancellationToken.None);

        Assert.Equal((2, 1, 1), (overview.MediaCount, overview.ImageCount, overview.VideoCount));
        Assert.Null(overview.MediaBytes);
        Assert.Null(overview.AuthorCount);
        Assert.Null(overview.Watched);
    }

    [Fact]
    public void OverviewCountsOnlyTheShownPostsAndNamesTheHiddenOnes()
    {
        ArchivedThreadView view = View(
            new("100", 100, PostFieldPresence.All, Day),
            new("101", 101, PostFieldPresence.All, Day),
            new("102", 102, PostFieldPresence.All, Day));
        ReaderQuoteGraph graph = ReaderQuoteGraph.Build(view, CancellationToken.None);
        ReaderPostProjection projection = ReaderPostProjection.Build(view, graph,
            [new ConcealedFirstTwo()], null, new HashSet<string>(), CancellationToken.None);

        ReaderThreadOverview overview = ReaderThreadOverview.Create(projection, Create(projection), null, ReaderThreadStatus.Unknown,
            CancellationToken.None);

        Assert.Equal(3, overview.TotalPosts);
        Assert.Equal(1, overview.HiddenPosts);
        Assert.Equal(1, overview.StubPosts);
        Assert.Equal(projection.Count, overview.ShownPosts);
    }

    private static ReaderThreadInfo Create(ReaderPostProjection projection, ReaderSpoilerMode spoilers = ReaderSpoilerMode.Hide,
        bool hideMedia = false, string[]? revealed = null) =>
        ReaderThreadInfo.Create(projection, hideMedia, spoilers, new HashSet<string>(revealed ?? [], StringComparer.Ordinal),
            CancellationToken.None);

    private static ArchivedThreadView View(params CapturedPost[] posts) =>
        new(new ArchiveThreadSummary(Thread, "https://boards.4chan.org/g/thread/100", "", "",
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, posts.Length, 7), posts, decimalPostOrder: true);

    private sealed class ConcealedFirstTwo : IReaderPostClassifier
    {
        public long Revision => 1;
        public bool UsesQuoteGraph => false;
        public bool IsActive(ResourceId thread) => true;
        public void Classify(ArchivedThreadView thread, ReaderQuoteGraph? graph, ReaderPostVerdict[] verdicts, CancellationToken token)
        {
            verdicts[0] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
            verdicts[1] = new(ReaderPostVisibility.Hidden, ReaderPostMarks.None, null);
        }
    }

    private sealed class ReverseOrder : IReaderPostOrdering
    {
        public long Revision => 1;
        public bool IsActive(ResourceId thread) => true;
        public ReaderOrderEntry[] Order(ArchivedThreadView thread, ReaderQuoteGraph graph, CancellationToken token) =>
            Enumerable.Range(0, thread.PostCount).Reverse().Select(index => new ReaderOrderEntry(index, 0, -1)).ToArray();
    }
}
