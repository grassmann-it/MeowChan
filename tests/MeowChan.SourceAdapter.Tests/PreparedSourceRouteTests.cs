using System.Reflection;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.SourceAdapter.Tests;

// The preparation counters are process-wide, so nothing else may route while they are compared.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PreparedSourceRouteCollection
{
    public const string Name = "Prepared source routes";
}

/// <summary>
/// Route templates and the declared booru profile are prepared once per unchanged description, while the result is
/// still decided by the current description: build, alias order, port, escaping and canonical identity.
/// </summary>
[Collection(PreparedSourceRouteCollection.Name)]
public sealed class PreparedSourceRouteTests
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly SettingsSchema EmptySchema = new("1", Array.Empty<SettingDefinition>());

    private static SourceDescription Source(string baseUri, params UrlRoute[] routes) => new("synthetic", "Synthetic source",
        new Uri(baseUri), SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog, routes,
        [new HttpHostDeclaration("source.test", HttpHostPurpose.Metadata)], EmptySchema);

    private static UrlRoute Board(string template, bool canonical = true) => new(SourceResourceKind.Board, "source.test", template, canonical);
    private static UrlRoute Thread(string template, bool canonical = true, bool title = false, bool slash = true, bool lower = false)
        => new(SourceResourceKind.Thread, "source.test", template, canonical, slash, title, lower);

    private static long TemplatePreparations
        => (long)typeof(PluginSourceRouter).GetField("s_templatePreparations", Hidden)!.GetValue(null)!;

    // ---- Preparation -----------------------------------------------------------------------------------------

    [Fact]
    public void AThousandResolutionsPrepareEachRouteTemplateOnce()
    {
        SourceDescription source = Source("https://source.test/", Board("/{board}/"), Thread("/{board}/thread/{thread}"),
            Thread("/{board}/res/{thread}.html", canonical: false, title: true));
        long before = TemplatePreparations;

        for (int index = 0; index < 1000; index++)
        {
            // A new router per URL, as the metadata probe creates it.
            PluginSourceRouter router = new(source);
            Assert.True(router.TryResolve(new Uri("https://source.test/b/res/" + index + ".html/some-title"), out SourceResourceKind kind,
                out string board, out string? thread, out Uri? canonical));
            Assert.Equal((SourceResourceKind.Thread, "b", index.ToString()), (kind, board, thread));
            Assert.Equal("https://source.test/b/thread/" + index, canonical!.AbsoluteUri);
            Assert.True(router.TryResolve(new Uri("https://source.test/board" + index), out kind, out board, out thread, out canonical));
            Assert.Equal((SourceResourceKind.Board, "board" + index, (string?)null), (kind, board, thread));
            Assert.Equal(canonical, router.Canonical(SourceResourceKind.Board, board));
        }

        Assert.Equal(3, TemplatePreparations - before);
    }

    [Fact]
    public void AChangedDescriptionWithTheSameSourceIdDecidesWithItsOwnRoutes()
    {
        SourceDescription first = Source("https://source.test/", Board("/{board}/"), Thread("/{board}/thread/{thread}"));
        Uri old = new("https://source.test/b/thread/7"), moved = new("https://source.test/b/res/7.html");
        Assert.True(new PluginSourceRouter(first).TryResolve(old, out _, out _, out _, out _));
        Assert.False(new PluginSourceRouter(first).TryResolve(moved, out _, out _, out _, out _));
        long before = TemplatePreparations;

        // A new build of the same source: same identity, other routes.
        SourceDescription second = Source("https://source.test/", Board("/{board}/"), Thread("/{board}/res/{thread}.html"));
        Assert.Equal(first.SourceId, second.SourceId);
        Assert.False(new PluginSourceRouter(second).TryResolve(old, out _, out _, out _, out _));
        Assert.True(new PluginSourceRouter(second).TryResolve(moved, out _, out _, out string? thread, out Uri? canonical));
        Assert.Equal("7", thread);
        Assert.Equal(moved, canonical);
        // Both templates of the new description, each once.
        Assert.Equal(2, TemplatePreparations - before);

        // The first description still answers from its own routes.
        Assert.True(new PluginSourceRouter(first).TryResolve(old, out _, out _, out _, out _));
        Assert.False(new PluginSourceRouter(first).TryResolve(moved, out _, out _, out _, out _));

        // The same routes under another origin and in another order: nothing is prepared again, and port, scheme
        // and order come from the description that is asked.
        before = TemplatePreparations;
        SourceDescription other = second with { BaseUri = new Uri("http://source.test:8080/"), Routes = second.Routes.Reverse().ToArray() };
        Assert.False(new PluginSourceRouter(other).TryResolve(moved, out _, out _, out _, out _));
        Assert.True(new PluginSourceRouter(other).TryResolve(new Uri("https://source.test:8080/b/res/7.html"), out _, out _, out _, out canonical));
        Assert.Equal("http://source.test:8080/b/res/7.html", canonical!.AbsoluteUri);
        Assert.True(new PluginSourceRouter(other).TryResolve(new Uri("http://source.test:8080/b/"), out SourceResourceKind kind, out _, out _, out _));
        Assert.Equal(SourceResourceKind.Board, kind);
        Assert.Equal(0, TemplatePreparations - before);
    }

    // ---- Alias order, escaping, canonical identity -----------------------------------------------------------

    [Fact]
    public void TheFirstMatchingRouteInDeclarationOrderWins()
    {
        UrlRoute index = Board("/{board}/index", canonical: false), thread = Thread("/{board}/{thread}"), board = Board("/{board}/");
        Uri uri = new("https://source.test/b/index");

        Assert.True(new PluginSourceRouter(Source("https://source.test/", index, thread, board))
            .TryResolve(uri, out SourceResourceKind kind, out _, out string? threadId, out Uri? canonical));
        Assert.Equal((SourceResourceKind.Board, (string?)null, "https://source.test/b/"), (kind, threadId, canonical!.AbsoluteUri));

        Assert.True(new PluginSourceRouter(Source("https://source.test/", thread, index, board))
            .TryResolve(uri, out kind, out _, out threadId, out canonical));
        Assert.Equal((SourceResourceKind.Thread, "index", "https://source.test/b/index"), (kind, threadId, canonical!.AbsoluteUri));
    }

    [Fact]
    public void AnAliasResolvesToTheIdentityAndUrlOfTheCanonicalRoute()
    {
        SourceDescription source = Source("https://source.test/", Board("/{board}/"),
            Thread("/{board}/res/{thread}.html", canonical: false, title: true),
            Thread("/{board}/%74hread/t{thread}", lower: true));
        PluginSourceRouter router = new(source);

        Assert.True(router.TryResolve(new Uri("https://source.test/Tech/res/42.html/a-title/?page=2#p9"), out SourceResourceKind kind,
            out string board, out string? thread, out Uri? canonical));
        Assert.Equal((SourceResourceKind.Thread, "tech", "42"), (kind, board, thread));
        Assert.Equal("https://source.test/tech/thread/t42", canonical!.AbsoluteUri);
        Assert.Equal(canonical, router.Canonical(SourceResourceKind.Thread, "Tech", "42"));

        // The escaped literal of the canonical template and its plain form are the same route.
        Assert.True(router.TryResolve(new Uri("https://source.test/tech/thread/t42"), out _, out _, out thread, out _));
        Assert.Equal("42", thread);
        Assert.True(router.TryResolve(new Uri("https://source.test/tech/%74hread/t42"), out _, out _, out thread, out _));
        Assert.Equal("42", thread);
        Assert.False(router.TryResolve(new Uri("https://source.test/tech/thread/42"), out _, out _, out _, out _));
    }

    [Fact]
    public void AnIdentityIsUnescapedExactlyOnceAndEscapedAgainInTheCanonicalUrl()
    {
        PluginSourceRouter router = new(Source("https://source.test/", Board("/{board}/"), Thread("/{board}/thread/{thread}")));

        Assert.True(router.TryResolve(new Uri("https://source.test/b%2562/thread/1%252F2%2F3"), out _, out string board, out string? thread, out Uri? canonical));
        Assert.Equal(("b%62", "1%2F2/3"), (board, thread));
        Assert.Equal("https://source.test/b%2562/thread/1%252F2%2F3", canonical!.AbsoluteUri);
        Assert.Equal(canonical, router.Canonical(SourceResourceKind.Thread, board, thread));

        // A dot segment that only appears after unescaping never identifies a resource.
        Assert.False(router.TryResolve(new Uri("https://source.test/%2E%2E/thread/1"), out _, out _, out _, out _));
        Assert.Throws<ArgumentException>(() => router.Canonical(SourceResourceKind.Thread, "..", "1"));
    }

    [Fact]
    public void EveryCombinationDecidesLikeTheUnpreparedRouter()
    {
        UrlRoute decimalThread = new(SourceResourceKind.Thread, "source.test", "/v/{board}/res/{thread}.html", true, false)
            { ThreadIdentifierKind = RouteIdentifierKind.Decimal, NormalizeDecimalThreadId = true, BoardIdentifierKind = RouteIdentifierKind.AsciiWord };
        SourceDescription[] descriptions =
        [
            Source("https://source.test/", Board("/{board}/"), Thread("/{board}/thread/{thread}"), Thread("/{board}/res/{thread}.html", false, title: true)),
            Source("https://source.test/", Thread("/{board}/res/{thread}.html", false, title: true), Board("/{board}/"), Thread("/{board}/%74hread/{thread}/", slash: false, lower: true)),
            Source("http://source.test:8080/", Board("/a%20b/{board}", true), Thread("/a b/b-{board}-x/t{thread}.html")),
            Source("https://source.test/", Board("/{board}/catalog"), decimalThread, Board("/x~y/{board}/", false)),
            Source("https://source.test/", Thread("/{board}/{thread}"), Board("/{board}/index", false), Board("/{board}/")),
            // Never validated: no canonical board route, a placeholder without its end, an unknown placeholder.
            Source("https://source.test/", Thread("/{board}/thread/{thread}"), Board("/{board}/index", false)),
            Source("https://source.test/", Board("/{board}/"), Thread("/{board}/x{thread")),
            Source("https://source.test/", Board("/{board}/"), Thread("/{board}/{other}")),
            Source("https://source.test/", Board("/{board}/"), Thread("/{board}/{thread}"), Thread("/{board}/{thread}"))
        ];
        string[] authorities = ["https://source.test", "http://source.test", "http://source.test:8080", "https://SOURCE.test", "https://other.test", "https://user@source.test"];
        string[] paths =
        [
            "/b/", "/b", "/B/", "/b//", "//b/", "/b/catalog", "/b/index", "/b/thread/1", "/b/thread/1/", "/b/%74hread/1/", "/B/thread/01/",
            "/b/res/1.html", "/b/res/1.html/", "/b/res/1.html/title", "/b/res/1.html/title/", "/b/res/1.html/title/more", "/b/res/.html",
            "/b%2562/thread/1%252F2", "/b%20c/thread/%2E%2E", "/%2E%2E/thread/1", "/%2e/", "/b/thread/%00", "/b/thread/ü", "/b/thread/%C3%BC",
            "/a%20b/b", "/a b/b", "/a%20b/b-b-x/t1.html", "/a b/b-%62-x/t%31.html", "/a%20b/b--x/t1.html", "/a%20b/b-b-x/t.html",
            "/v/b/res/001.html", "/v/b/res/000.html", "/v/b-c/res/1.html", "/v/b/res/1x.html", "/v/b/res/%31.html", "/v/b/res/1.html/",
            "/x~y/b/", "/x%7Ey/b", "/b/x1", "/b/x{thread", "/b/x%7Bthread", "/b/1?q=1#f", "/", ""
        ];

        int compared = 0;
        foreach (SourceDescription description in descriptions)
        {
            PluginSourceRouter router = new(description);
            foreach (string authority in authorities)
                foreach (string path in paths)
                {
                    Uri uri = new(authority + path);
                    // Twice: the first call prepares, the second uses the prepared template.
                    for (int round = 0; round < 2; round++)
                    {
                        Assert.Equal(Outcome(() => Unprepared.Resolve(description, uri)), Outcome(() => Resolve(router, uri)));
                        compared++;
                    }
                }
            foreach (SourceResourceKind kind in Enum.GetValues<SourceResourceKind>())
                foreach (string board in new[] { "b", "B", "a b", "..", ".", "x/y", "%41", "ü", "", " b" })
                    foreach (string? thread in new[] { null, "1", "001", "000", "a/b", "..", "%2F", "x" })
                    {
                        for (int round = 0; round < 2; round++)
                            Assert.Equal(Outcome(() => Unprepared.Canonical(description, kind, board, thread)?.AbsoluteUri),
                                Outcome(() => router.Canonical(kind, board, thread)?.AbsoluteUri));
                        compared++;
                    }
        }
        Assert.True(compared > 5000);
    }

    private static string Resolve(PluginSourceRouter router, Uri uri)
        => router.TryResolve(uri, out SourceResourceKind kind, out string board, out string? thread, out Uri? canonical)
            ? $"{kind}|{board}|{thread ?? "<null>"}|{canonical!.AbsoluteUri}" : "<no route>";

    private static string Outcome(Func<string?> action)
    {
        try { return action() ?? "<null>"; }
        catch (Exception exception) { return "<" + exception.GetType().Name + ">"; }
    }

    /// <summary>The router as it decided before templates were prepared: every template is read again for every URL.</summary>
    private static class Unprepared
    {
        internal static string Resolve(SourceDescription description, Uri uri)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0
                || (description.BaseUri.IsDefaultPort ? !uri.IsDefaultPort : uri.Port != description.BaseUri.Port)) return "<no route>";
            foreach (UrlRoute route in description.Routes)
            {
                if (!string.Equals(uri.IdnHost, route.Host, StringComparison.OrdinalIgnoreCase)) continue;
                string path = uri.AbsolutePath;
                if (!route.AllowTrailingSlash && path.EndsWith('/') != route.PathTemplate.EndsWith('/')) continue;
                if (path.EndsWith("//", StringComparison.Ordinal)) continue;
                string[] actual = path.Trim('/').Split('/');
                string[] expected = route.PathTemplate.Trim('/').Split('/');
                if (actual.Length != expected.Length && !(route.AllowTitleSegment && actual.Length == expected.Length + 1)) continue;
                string? candidateBoard = null, candidateThread = null;
                bool match = true;
                for (int index = 0; index < expected.Length; index++)
                {
                    string template = expected[index];
                    string value = actual[index];
                    int start = template.IndexOf('{');
                    if (start < 0) { if (value != NormalizeLiteral(template)) match = false; continue; }
                    int end = template.IndexOf('}', start);
                    string prefix = NormalizeLiteral(template[..start]), suffix = NormalizeLiteral(template[(end + 1)..]);
                    if (!value.StartsWith(prefix, StringComparison.Ordinal) || !value.EndsWith(suffix, StringComparison.Ordinal)
                        || value.Length <= prefix.Length + suffix.Length) { match = false; break; }
                    string identity = Uri.UnescapeDataString(value.Substring(prefix.Length, value.Length - prefix.Length - suffix.Length));
                    bool boardSegment = template[start..(end + 1)] == "{board}";
                    if (!ValidIdentity(identity, boardSegment ? route.BoardIdentifierKind : route.ThreadIdentifierKind)) { match = false; break; }
                    if (boardSegment) candidateBoard = route.LowercaseBoardId ? identity.ToLowerInvariant() : identity;
                    else candidateThread = identity;
                }
                if (!match || candidateBoard == null || route.Kind == SourceResourceKind.Thread && candidateThread == null) continue;
                UrlRoute primary = description.Routes.Single(value => value.IsCanonical && value.Kind == route.Kind);
                string board = primary.LowercaseBoardId ? candidateBoard.ToLowerInvariant() : candidateBoard;
                Uri canonical;
                try { canonical = Canonical(description, route.Kind, board, candidateThread)!; }
                catch (ArgumentException) { continue; }
                return $"{route.Kind}|{board}|{NormalizeThreadId(primary, candidateThread) ?? "<null>"}|{canonical.AbsoluteUri}";
            }
            return "<no route>";
        }

        internal static Uri? Canonical(SourceDescription description, SourceResourceKind kind, string board, string? thread)
        {
            UrlRoute route = description.Routes.Single(value => value.IsCanonical && value.Kind == kind);
            if (!ValidIdentity(board, route.BoardIdentifierKind) || thread != null && !ValidIdentity(thread, route.ThreadIdentifierKind))
                throw new ArgumentException("Invalid source resource identity.");
            thread = NormalizeThreadId(route, thread);
            string template = string.Join('/', route.PathTemplate.Split('/').Select(segment =>
            {
                int start = segment.IndexOf('{'), end = segment.IndexOf('}');
                return start < 0 ? NormalizeLiteral(segment) : NormalizeLiteral(segment[..start]) + segment[start..(end + 1)] + NormalizeLiteral(segment[(end + 1)..]);
            }));
            string path = template.Replace("{board}", Uri.EscapeDataString(route.LowercaseBoardId ? board.ToLowerInvariant() : board), StringComparison.Ordinal)
                .Replace("{thread}", Uri.EscapeDataString(thread ?? string.Empty), StringComparison.Ordinal);
            if (path.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or "..")) throw new ArgumentException("Dot segments cannot identify a source resource.");
            string authority = description.BaseUri.Scheme + "://" + route.Host + (description.BaseUri.IsDefaultPort ? "" : ":" + description.BaseUri.Port);
            return new Uri(authority + path);
        }

        private static string? NormalizeThreadId(UrlRoute route, string? thread)
        {
            if (thread is null || !route.NormalizeDecimalThreadId
                || route.Kind != SourceResourceKind.Thread || route.ThreadIdentifierKind != RouteIdentifierKind.Decimal)
                return thread;
            int first = 0;
            while (first < thread.Length - 1 && thread[first] == '0') first++;
            return thread[first..];
        }

        private static string NormalizeLiteral(string value) => new Uri("https://route.invalid/_" + value + "_").AbsolutePath[2..^1];
        private static bool ValidIdentity(string value, RouteIdentifierKind kind) => value.Length is > 0 and <= SdkLimits.MaximumIdentifierLength
            && value == value.Trim() && !value.Any(char.IsControl) && kind switch
            {
                RouteIdentifierKind.Decimal => value.All(character => character is >= '0' and <= '9'),
                RouteIdentifierKind.AsciiWord => value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'),
                _ => true
            };
    }

    // ---- Declared booru endpoint profile ---------------------------------------------------------------------

    private static readonly Type Policy = typeof(PluginSourceRouter).Assembly
        .GetType("MeowChan.PluginHost.Sources.Booru.BooruEndpointPolicy", throwOnError: true)!;

    private static long ProfileValidations => (long)Policy.GetField("s_profileValidations", Hidden)!.GetValue(null)!;

    private static BooruSourceProfile? ResolveProfile(SourceDescription source)
        => (BooruSourceProfile?)Policy.GetMethod("Resolve", Hidden)!.Invoke(null, [source]);

    private static bool IsAllowed(string url, SourceDescription source)
        => (bool)Policy.GetMethod("IsAllowed", Hidden)!.Invoke(null, [new Uri(url), source, ResolveProfile(source)])!;

    private static BooruSourceProfile Profile(IReadOnlyList<BooruEndpoint>? endpoints = null, int maximumPage = 100) => new(
        endpoints ??
        [
            new BooruEndpoint(BooruEndpointKind.Search, "/posts.json",
                [new("tags", BooruParameterKind.TagQuery), new("page", BooruParameterKind.PageNumber), new("limit", BooruParameterKind.Limit)]),
            new BooruEndpoint(BooruEndpointKind.Post, "/posts/{post}.json", [])
        ],
        new BooruQueryRules(2, ["s", "q"]), [BooruTagCategory.General], [BooruRating.General], maximumPage, 50);

    private static SourceDescription Booru(BooruSourceProfile? profile) => new("synthbooru", "Synthetic booru", new Uri("https://booru.test/"),
        SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, [],
        [new HttpHostDeclaration("booru.test", HttpHostPurpose.Metadata), new HttpHostDeclaration("cdn.test", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)],
        EmptySchema) { BooruProfile = profile };

    private const string SearchUrl = "https://booru.test/posts.json?tags=blue_sky&page=2&limit=10";
    private const string PostUrl = "https://booru.test/posts/123.json";

    [Fact]
    public void ADeclaredProfileIsValidatedOncePerDescriptionAndKeepsItsEndpointChecks()
    {
        SourceDescription source = Booru(Profile());
        long before = ProfileValidations;

        for (int index = 0; index < 1000; index++) Assert.Same(source.BooruProfile, ResolveProfile(source));
        Assert.Equal(1, ProfileValidations - before);

        Assert.True(IsAllowed(SearchUrl, source));
        Assert.True(IsAllowed(PostUrl, source));
        Assert.False(IsAllowed("https://booru.test/posts/0123.json", source));
        Assert.False(IsAllowed("https://booru.test/posts/12a.json", source));
        Assert.False(IsAllowed("https://booru.test/posts/.json", source));
        Assert.False(IsAllowed("https://booru.test/posts/1234567890123456789.json", source));
        Assert.False(IsAllowed("https://booru.test/posts/123.json.html", source));
        Assert.False(IsAllowed("https://booru.test/posts.json?tags=blue_sky&page=101&limit=10", source));
        Assert.False(IsAllowed("https://booru.test/posts.json?tags=blue_sky&limit=10&admin=1", source));
        Assert.False(IsAllowed("https://cdn.test/posts.json?tags=blue_sky&limit=10#fragment", source));
        Assert.Equal(1, ProfileValidations - before);
    }

    [Fact]
    public void ABlockedProfileOfTheSameSourceIdHasNoEndpoint()
    {
        SourceDescription open = Booru(Profile());
        Assert.True(IsAllowed(SearchUrl, open));

        // Same source id, but this declaration does not pass validation: every request is refused.
        SourceDescription invalid = Booru(Profile(maximumPage: 5000));
        long before = ProfileValidations;
        for (int index = 0; index < 100; index++) Assert.Null(ResolveProfile(invalid));
        Assert.Equal(1, ProfileValidations - before);
        Assert.False(IsAllowed(SearchUrl, invalid));
        Assert.False(IsAllowed(PostUrl, invalid));

        // Neither does an authentication mode the host does not know, nor a missing profile.
        Assert.Null(ResolveProfile(Booru(Profile() with { Authentication = (BooruAuthentication)1 })));
        Assert.False(IsAllowed(SearchUrl, Booru(Profile() with { Authentication = (BooruAuthentication)1 })));
        Assert.Null(ResolveProfile(Booru(null)));
        Assert.False(IsAllowed(PostUrl, Booru(null)));

        // The verdicts belong to their descriptions: the open one stays open, the blocked one blocked.
        Assert.True(IsAllowed(SearchUrl, open));
        Assert.True(IsAllowed(PostUrl, open));
        Assert.Null(ResolveProfile(invalid));
    }

    [Fact]
    public void AProfileWhoseEntriesChangedIsValidatedAgain()
    {
        BooruSourceProfile complete = Profile();
        List<BooruEndpoint> endpoints = [.. complete.Endpoints];
        List<BooruQueryParameter> parameters = [.. endpoints[0].Parameters];
        endpoints[0] = endpoints[0] with { Parameters = parameters };
        SourceDescription source = Booru(Profile(endpoints));
        Assert.True(IsAllowed(SearchUrl, source));

        BooruEndpoint post = endpoints[1];
        endpoints.RemoveAt(1);
        Assert.Null(ResolveProfile(source));
        Assert.False(IsAllowed(SearchUrl, source));

        endpoints.Add(post);
        Assert.True(IsAllowed(SearchUrl, source));

        // A search endpoint without its limit parameter is no valid endpoint either.
        parameters.RemoveAt(2);
        Assert.Null(ResolveProfile(source));
        Assert.False(IsAllowed(PostUrl, source));
    }
}
