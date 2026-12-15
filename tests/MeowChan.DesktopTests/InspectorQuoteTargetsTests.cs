using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

/// <summary>MR-05: where a quote in an opened details post leads, who answers a post, the compact quoted post, and the two limits.</summary>
public sealed class InspectorQuoteTargetsTests
{
    private static string Quote(string target, string? path = null) =>
        "<a href=\"" + (path ?? "") + "#p" + target + "\" class=\"quotelink\">&gt;&gt;" + target + "</a> ";

    private static ArchivedThreadView View(params (string Id, string Html)[] posts) =>
        ViewOf(posts.Select((post, index) => new CapturedPost(post.Id, index, PostFieldPresence.All, Html: post.Html)).ToArray());

    private static ArchivedThreadView ViewOf(CapturedPost[] posts) => new(
        new ArchiveThreadSummary(new ResourceId("4chan", "g", "100"), "https://boards.4chan.org/g/thread/100", "", "",
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, posts.Length, 3),
        posts, decimalPostOrder: true);

    private static ArchiveQuoteRow QuoteOf(ArchivedThreadView view, string reply, string target) =>
        InspectorPostProjection.Build(view, null, 50, ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None)
            .Recent.Single(post => post.Id == reply).Body!.Value.Segments
            .Select(segment => segment.Quote).Single(quote => quote?.Quote.Target?.PostId == target)!;

    [Fact]
    public void AQuoteInTheThreadOpensInlineAnAbsentOneIsDeadAndAnotherThreadFallsBackToTheReader()
    {
        ArchivedThreadView view = View(("100", "opening"), ("101", Quote("100") + Quote("999") + Quote("201", "/g/thread/200")));
        InspectorPostProjection projection = InspectorPostProjection.Build(view, null, 50, ReaderDateStyle.System, ReaderSpoilerMode.Hide,
            CancellationToken.None);
        ArchiveQuoteRow[] quotes = projection.Recent.Single().Body!.Value.Segments.Select(segment => segment.Quote)
            .Where(quote => quote != null).Select(quote => quote!).ToArray();

        Assert.Equal(3, quotes.Length);
        Assert.Equal(InspectorQuoteRoute.Inline, InspectorQuoteTargets.Route(quotes.Single(quote => quote.Quote.Target?.PostId == "100")));
        Assert.Equal(InspectorQuoteRoute.Dead, InspectorQuoteTargets.Route(quotes.Single(quote => quote.Quote.Target?.PostId == "999")));
        Assert.Equal(InspectorQuoteRoute.Reader, InspectorQuoteTargets.Route(quotes.Single(quote => quote.Quote.Target?.PostId == "201")));
        // A quote without a target at all (an external address) is dead for this purpose, never a route.
        Assert.Equal(InspectorQuoteRoute.Dead, InspectorQuoteTargets.Route(
            new ArchiveQuoteRow(new ArchiveQuote(quotes[0].Quote.Origin, null, ">>x", null))));
    }

    [Fact]
    public void AQuoteOutsideThePointReadStaysNavigableUntilTheFullReadDecides()
    {
        ArchivedThreadView excerpt = View(("100", "opening"), ("103", Quote("102")));
        InspectorPostProjection partial = InspectorPostProjection.Build(excerpt, null, 1, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None, complete: false);
        ArchiveQuoteRow pending = partial.Recent.Single().Body!.Value.Segments.Select(segment => segment.Quote)
            .Single(quote => quote != null)!;
        Assert.Equal(InspectorQuoteRoute.Inline, InspectorQuoteTargets.Route(pending));

        ArchivedThreadView thread = View(("100", "opening"), ("102", "older reply"), ("103", Quote("102")));
        Assert.Equal("102", InspectorPostProjection.BuildNested(thread, null, pending.Quote.Target!.PostId, ReaderDateStyle.System)?.Id);
        Assert.Equal(InspectorQuoteRoute.Dead, InspectorQuoteTargets.Route(QuoteOf(excerpt, "103", "102")));
    }

    [Fact]
    public void ACitedPostHiddenByAFilterIsADeadQuote()
    {
        ArchivedThreadView view = View(("100", "opening"), ("101", "hidden"), ("102", Quote("101")));
        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[view.PostCount];
        verdicts[1] = new(ReaderPostVisibility.Hidden, ReaderPostMarks.None, null);
        InspectorPostProjection projection = InspectorPostProjection.Build(view, verdicts, 50, ReaderDateStyle.System, ReaderSpoilerMode.Hide,
            CancellationToken.None);
        ArchiveQuoteRow quote = projection.Recent.Single().Body!.Value.Segments.Select(segment => segment.Quote).Single(row => row != null)!;

        Assert.Equal(InspectorQuoteRoute.Dead, InspectorQuoteTargets.Route(quote));
        Assert.Null(InspectorPostProjection.BuildNested(view, verdicts, "101", ReaderDateStyle.System));
    }

    [Fact]
    public void TheQuotedPostBecomesACompactCardWithTheReadersBody()
    {
        ArchivedThreadView view = ViewOf([
            new("100", 0, PostFieldPresence.All, Html: "opening"),
            new("4245", 1, PostFieldPresence.All, Html: "Quoted text<br><span class='quote'>&gt;green</span>")
            {
                Author = "Anon", Attachments = [new CapturedAttachment(0, "file"), new CapturedAttachment(1, "file")]
            },
            new("4246", 2, PostFieldPresence.All, Html: Quote("4245") + "answer")]);

        ArchiveQuoteRow quote = QuoteOf(view, "4246", "4245");
        Assert.Equal(InspectorQuoteRoute.Inline, InspectorQuoteTargets.Route(quote));
        InspectorNestedPost nested = Assert.IsType<InspectorNestedPost>(InspectorPostProjection.BuildNested(view, null, quote.Quote.Target!.PostId,
            ReaderDateStyle.System));

        Assert.Equal("4245", nested.Id);
        Assert.Contains("4245", nested.Metadata);
        Assert.Contains("Anon", nested.Metadata);
        Assert.Contains("Quoted text", nested.Body.Text);
        Assert.Contains(nested.Body.Segments, segment => segment.Kind == ReaderBodySegmentKind.Greentext);
        Assert.NotEmpty(nested.MediaCount);
        Assert.Null(InspectorPostProjection.BuildNested(view, null, "9999", ReaderDateStyle.System));
        Assert.Null(InspectorPostProjection.BuildNested(view, null, "", ReaderDateStyle.System));
    }

    [Fact]
    public void RepliesAreOldestFirstLimitedCountedAndSkipHiddenPosts()
    {
        ArchivedThreadView view = View(("100", "opening"), ("101", Quote("100")), ("102", Quote("100")), ("103", Quote("100")),
            ("104", Quote("100")), ("105", Quote("101")));
        ReaderQuoteGraph graph = ReaderQuoteGraph.Build(view, CancellationToken.None);

        InspectorReplyList all = InspectorQuoteTargets.Replies(view, graph, null, "100", 10);
        Assert.Equal(new[] { "101", "102", "103", "104" }, all.Shown.Select(reply => reply.Id));
        Assert.Equal(new[] { ">>101", ">>102", ">>103", ">>104" }, all.Shown.Select(reply => reply.Label));
        Assert.Equal(0, all.More);

        InspectorReplyList limited = InspectorQuoteTargets.Replies(view, graph, null, "100", 2);
        Assert.Equal(new[] { "101", "102" }, limited.Shown.Select(reply => reply.Id));
        Assert.Equal(2, limited.More);

        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[view.PostCount];
        verdicts[2] = new(ReaderPostVisibility.Hidden, ReaderPostMarks.None, null);
        InspectorReplyList filtered = InspectorQuoteTargets.Replies(view, graph, verdicts, "100", 10);
        Assert.Equal(new[] { "101", "103", "104" }, filtered.Shown.Select(reply => reply.Id));

        Assert.Same(InspectorReplyList.Empty, InspectorQuoteTargets.Replies(view, graph, null, "105", 10));
        Assert.Same(InspectorReplyList.Empty, InspectorQuoteTargets.Replies(view, graph, null, "nope", 10));
        // A graph of another read of the thread is never trusted.
        Assert.Same(InspectorReplyList.Empty, InspectorQuoteTargets.Replies(View(("100", "x")), graph, null, "100", 10));
    }

    [Fact]
    public void TheLimitsHaveDefaultMinimumAndMaximumAndSurviveACopy()
    {
        Assert.True(Config.InspectorQuoteLinesMinimum < Config.InspectorQuoteLinesDefault
            && Config.InspectorQuoteLinesDefault < Config.InspectorQuoteLinesMaximum);
        Assert.True(Config.InspectorReplyRefsMinimum < Config.InspectorReplyRefsDefault
            && Config.InspectorReplyRefsDefault < Config.InspectorReplyRefsMaximum);
        Config config = new();
        Assert.Equal(Config.InspectorQuoteLinesDefault, config.InspectorQuoteLines);
        Assert.Equal(Config.InspectorReplyRefsDefault, config.InspectorReplyRefs);
        config.InspectorQuoteLines = 0;
        config.InspectorReplyRefs = 0;
        Assert.Equal(Config.InspectorQuoteLinesMinimum, config.InspectorQuoteLines);
        Assert.Equal(Config.InspectorReplyRefsMinimum, config.InspectorReplyRefs);
        config.InspectorQuoteLines = 999;
        config.InspectorReplyRefs = 999;
        Assert.Equal(Config.InspectorQuoteLinesMaximum, config.InspectorQuoteLines);
        Assert.Equal(Config.InspectorReplyRefsMaximum, config.InspectorReplyRefs);
        Config copy = config.Clone();
        Assert.Equal(config.InspectorQuoteLines, copy.InspectorQuoteLines);
        Assert.Equal(config.InspectorReplyRefs, copy.InspectorReplyRefs);
    }
}
