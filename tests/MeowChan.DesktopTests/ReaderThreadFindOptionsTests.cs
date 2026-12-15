using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>In-thread find v2: text options, structured post filters, regex safety and the spoiler invariant.</summary>
public sealed class ReaderThreadFindOptionsTests
{
    private static ArchivedThreadView View(params CapturedPost[] posts) => new(
        new ArchiveThreadSummary(new ResourceId("synthetic", "b", "404"), "", "", "",
            ThreadSourceState.NotFound, true, DateTimeOffset.UnixEpoch, null, posts.Length, 7),
        posts, decimalPostOrder: false);

    private static CapturedPost Post(string id, string body, string? subject = null, string? author = null,
        CapturedAttachment[]? attachments = null) =>
        new(id, long.Parse(id), PostFieldPresence.All, Subject: subject, Author: author, Html: body,
            Attachments: attachments);

    private static CapturedAttachment[] A(params CapturedAttachment[] attachments) => attachments;

    private static CapturedAttachment File(int position, bool deleted = false) =>
        new(position, "m" + position, OriginalFileName: "f" + position + ".png", IsDeleted: deleted);

    private static string[] Offsets(ReaderThreadFindIndex result) =>
        result.Hits.Select(hit => result.Texts[hit.TextIndex].PostId + ":" + hit.Offset + "+" + hit.Length).ToArray();

    [Fact]
    public void DefaultsKeepTheCaseInsensitiveLiteralSearch()
    {
        var view = View(Post("1", "Needle needle NEEDLE"));
        Assert.Equal(3, ReaderThreadFindIndex.Create(view, "needle").Hits.Count);
        Assert.Equal(3, ReaderThreadFindIndex.Create(view, "needle", options: new()).Hits.Count);
        Assert.True(new ReaderFindOptions().IsDefault);
    }

    [Fact]
    public void MatchCaseSwitchesToOrdinalComparison()
    {
        var view = View(Post("1", "Needle needle NEEDLE"));
        var result = ReaderThreadFindIndex.Create(view, "needle", options: new(MatchCase: true));
        Assert.Equal(new[] { "1:7+6" }, Offsets(result));
    }

    [Fact]
    public void WholeWordRequiresWordBoundariesOnBothSides()
    {
        var view = View(Post("1", "cat concat cat_ cat, (cat) cats Cat"));
        var result = ReaderThreadFindIndex.Create(view, "cat", options: new(WholeWord: true));
        Assert.Equal(new[] { "1:0+3", "1:16+3", "1:22+3", "1:32+3" }, Offsets(result));
        Assert.Equal(new[] { "1:0+3", "1:16+3", "1:22+3" },
            Offsets(ReaderThreadFindIndex.Create(view, "cat", options: new(WholeWord: true, MatchCase: true))));
    }

    [Theory]
    [InlineData("a", 0, true)]
    [InlineData("_", 0, true)]
    [InlineData("é", 0, true)]
    [InlineData("1", 0, true)]
    [InlineData("-", 0, false)]
    [InlineData("a", 5, false)]
    [InlineData("a", -1, false)]
    public void WordCharactersAreLettersDigitsAndUnderscore(string text, int index, bool expected) =>
        Assert.Equal(expected, ReaderThreadFindIndex.IsWordChar(text, index));

    [Fact]
    public void RegexMatchesWithFlagsAndCombinesWithWholeWord()
    {
        var view = View(Post("1", "abc123 abc 456"));
        Assert.Equal(new[] { "1:0+6", "1:7+3" }, Offsets(ReaderThreadFindIndex.Create(view, "[a-z]+\\d*", options: new(UseRegex: true))));
        Assert.Empty(ReaderThreadFindIndex.Create(view, "ABC", options: new(UseRegex: true, MatchCase: true)).Hits);
        Assert.Equal(new[] { "1:7+3" }, Offsets(ReaderThreadFindIndex.Create(view, "abc", options: new(UseRegex: true, WholeWord: true))));
        // Alternation stays grouped inside the word-boundary wrapper.
        Assert.Equal(new[] { "1:7+3" }, Offsets(ReaderThreadFindIndex.Create(view, "abc|xyz", options: new(UseRegex: true, WholeWord: true))));
    }

    [Fact]
    public void ZeroLengthRegexMatchesAreNotHits()
    {
        var result = ReaderThreadFindIndex.Create(View(Post("1", "abc")), "x*", options: new(UseRegex: true));
        Assert.Empty(result.Hits);
        Assert.Equal(ReaderFindError.None, result.Error);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("[a-")]
    [InlineData("*abc")]
    [InlineData("a{2,1}")]
    public void InvalidRegexIsACleanErrorStateNeverAnException(string pattern)
    {
        foreach (bool whole in new[] { false, true })
        {
            var result = ReaderThreadFindIndex.Create(View(Post("1", "abc")), pattern, options: new(UseRegex: true, WholeWord: whole));
            Assert.Equal(ReaderFindError.RegexInvalid, result.Error);
            Assert.Empty(result.Hits);
            Assert.Empty(result.Texts);
        }
    }

    [Fact]
    public void ARunawayRegexStopsAtTheTimeoutWithoutHitsOrAnException()
    {
        var view = View(Post("1", new string('a', 48) + "!"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = ReaderThreadFindIndex.Create(view, "(a+)+$", options: new(UseRegex: true));
        watch.Stop();
        Assert.Equal(ReaderFindError.RegexTimedOut, result.Error);
        Assert.Empty(result.Hits);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "The 200 ms match timeout did not stop the search.");
        Assert.Equal(TimeSpan.FromMilliseconds(200), ReaderFindOptions.RegexTimeout);
    }

    [Fact]
    public void HiddenSpoilersNeverLeakThroughLiteralOrRegexSearch()
    {
        var view = View(Post("1", "<s>SECRET code</s> visible code"));
        string[] leaks = { "SECRET", "SECRET code", "secret", "S.CRET", "SEC[A-Z]+", "\\w+ code", ".+", "[^v]+" };
        foreach (string query in leaks)
        {
            foreach (bool regex in new[] { false, true })
            {
                var result = ReaderThreadFindIndex.Create(view, query, hideSpoilers: true, options: new(UseRegex: regex));
                foreach (var hit in result.Hits)
                {
                    string text = result.Texts[hit.TextIndex].Text;
                    Assert.DoesNotContain("SECRET", text);
                    Assert.DoesNotContain("SECRET", text.Substring(hit.Offset, hit.Length));
                    string plain = ArchiveText.PlainText("<s>SECRET code</s> visible code");
                    int spoilerEnd = plain.IndexOf(" visible", StringComparison.Ordinal);
                    Assert.True(hit.Offset >= spoilerEnd, $"{query} (regex {regex}) hit inside the spoiler at {hit.Offset}.");
                }
            }
        }
        // Shown spoilers search normally.
        Assert.NotEmpty(ReaderThreadFindIndex.Create(view, "SECRET", hideSpoilers: true,
            revealedSpoilers: new HashSet<string> { "1" }).Hits);
        Assert.NotEmpty(ReaderThreadFindIndex.Create(view, "SEC[A-Z]+", options: new(UseRegex: true)).Hits);
    }

    [Fact]
    public void RegexWordBoundaryCannotProbeTheMaskedSpoilerNeighbour()
    {
        var view = View(Post("1", "x<s>SECRET</s>y"));
        var result = ReaderThreadFindIndex.Create(view, "x", hideSpoilers: true, options: new(WholeWord: true));
        Assert.Single(result.Hits); // the mask is not a word character, so "x" is a whole word without revealing what follows
    }

    [Fact]
    public void HasMediaCountsOnlyPostsWithAtLeastOneLiveAttachment()
    {
        var view = View(Post("1", "a"), Post("2", "b", attachments: A(File(0))), Post("3", "c", attachments: A(File(0, deleted: true))),
            Post("4", "d", attachments: A(File(0, deleted: true), File(1))));
        var result = ReaderThreadFindIndex.Create(view, "", options: new(HasMedia: true));
        Assert.Equal(new[] { "2", "4" }, result.Hits.Select(hit => result.Texts[hit.TextIndex].PostId));
        Assert.All(result.Hits, hit => Assert.Equal(ReaderFindHitKind.Filter, hit.Kind));
        Assert.All(result.Hits, hit => Assert.Equal(0, hit.Length));
    }

    [Fact]
    public void HasRepliesMeansQuotedByAnotherVisiblePost()
    {
        var view = View(Post("100", "op"), Post("101", "<a class=\"quotelink\" href=\"#p100\">&gt;&gt;100</a> hi"),
            Post("102", "&gt;&gt;102 only itself"), Post("103", "&gt;&gt;&gt;/g/100 other thread"));
        var result = ReaderThreadFindIndex.Create(view, "", options: new(HasReplies: true));
        Assert.Equal(new[] { "100" }, result.Hits.Select(hit => result.Texts[hit.TextIndex].PostId));
    }

    [Fact]
    public void HasRepliesIgnoresQuotesFromPostsThatAreNotVisible()
    {
        var view = View(Post("100", "op"), Post("101", "&gt;&gt;100"));
        var result = ReaderThreadFindIndex.Create(view, "", new(MaxPosts: 1), options: new(HasReplies: true));
        Assert.Empty(result.Hits);
        Assert.True(result.Truncation.HasFlag(ReaderFindTruncation.Posts));
    }

    [Theory]
    [InlineData("anon", "1,3")]
    [InlineData("  ANON ", "1,3")]
    [InlineData("!trip", "2")]
    [InlineData("id: q9", "3")]
    [InlineData("#2", "2")]
    [InlineData("3", "2,3")]
    [InlineData("nobody", "")]
    public void AuthorOrIdMatchesNameTripcodePosterIdAndPostNumber(string filter, string expected)
    {
        var view = View(Post("1", "a", author: "Anonymous"), Post("2", "b", author: "Bob !trip123"),
            Post("3", "c", author: "Anon ID: q9Zx"));
        var result = ReaderThreadFindIndex.Create(view, "", options: new(AuthorOrIdQuery: filter));
        Assert.Equal(expected, string.Join(",", result.Hits.Select(hit => result.Texts[hit.TextIndex].PostId)));
    }

    [Fact]
    public void OwnTagsOnlyAsksTheMatcherAboutLiveAttachmentsOnly()
    {
        var wanted = new TagId(Guid.NewGuid());
        var view = View(Post("1", "a", attachments: A(File(0))), Post("2", "b", attachments: A(File(1))),
            Post("3", "c", attachments: A(File(2, deleted: true))), Post("4", "d"));
        var asked = new List<string>();
        var context = new ReaderFindPostContext((post, attachment, tag) =>
        {
            asked.Add(post + "/" + attachment.Position + "/" + (tag == wanted));
            return attachment.Position == 1;
        });
        var any = ReaderThreadFindIndex.Create(view, "", options: new(OwnTagsOnly: true), context: context);
        Assert.Equal(new[] { "2" }, any.Hits.Select(hit => any.Texts[hit.TextIndex].PostId));
        Assert.Equal(new[] { "1/0/False", "2/1/False" }, asked);
        asked.Clear();
        ReaderThreadFindIndex.Create(view, "", options: new(OwnTagsOnly: true, OwnTagId: wanted), context: context);
        Assert.Equal(new[] { "1/0/True", "2/1/True" }, asked);
        // Without tag knowledge nothing can match.
        Assert.Empty(ReaderThreadFindIndex.Create(view, "", options: new(OwnTagsOnly: true)).Hits);
    }

    [Fact]
    public void FiltersCombineWithTextAndEachOther()
    {
        var view = View(Post("1", "needle", author: "Anon", attachments: A(File(0))), Post("2", "needle", author: "Anon"),
            Post("3", "needle", author: "Bob", attachments: A(File(0))), Post("4", "other", author: "Anon", attachments: A(File(0))));
        var result = ReaderThreadFindIndex.Create(view, "needle", options: new(HasMedia: true, AuthorOrIdQuery: "anon"));
        Assert.Equal(new[] { "1" }, result.Hits.Select(hit => result.Texts[hit.TextIndex].PostId));
        Assert.All(result.Hits, hit => Assert.Equal(ReaderFindHitKind.Text, hit.Kind));
        var onlyFilters = ReaderThreadFindIndex.Create(view, "", options: new(HasMedia: true, AuthorOrIdQuery: "anon"));
        Assert.Equal(new[] { "1", "4" }, onlyFilters.Hits.Select(hit => onlyFilters.Texts[hit.TextIndex].PostId));
    }

    [Fact]
    public void FilterOnlyHitsCountEachPostOnceAndStillRespectTheLimits()
    {
        var posts = Enumerable.Range(1, 30).Select(i => Post(i.ToString(), "body", attachments: A(File(0)))).ToArray();
        var result = ReaderThreadFindIndex.Create(View(posts), "", new(MaxHits: 10), options: new(HasMedia: true));
        Assert.Equal(10, result.Hits.Count);
        Assert.True(result.Truncation.HasFlag(ReaderFindTruncation.Hits));
        Assert.Equal(10, result.Hits.Select(hit => hit.TextIndex).Distinct().Count());
    }

    [Fact]
    public void EmptyQueryWithoutFiltersStaysAnExplicitNoSearch()
    {
        var result = ReaderThreadFindIndex.Create(View(Post("1", "a", attachments: A(File(0)))), "", options: new(MatchCase: true, WholeWord: true));
        Assert.Empty(result.Hits);
        Assert.Empty(result.Texts);
        Assert.Equal(0, result.PostsExamined);
    }

    [Fact]
    public void ExistingLimitsAndTheQueryLengthStillApply()
    {
        var view = View(Post("1", "aaaa"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReaderThreadFindIndex.Create(view, new string('a', 513), options: new(UseRegex: true)));
        Assert.Equal(2, ReaderThreadFindIndex.Create(view, "a", new(MaxHits: 2)).Hits.Count);
        var bytes = ReaderThreadFindIndex.Create(view, "a", new(MaxTextBytes: 4));
        Assert.True(bytes.Truncation.HasFlag(ReaderFindTruncation.TextBytes));
    }
}
