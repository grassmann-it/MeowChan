using System.Net;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PhilomenaDesktopTests
{
    private static readonly SourceDescription Source = new("derpibooru", "Derpibooru", new("https://derpibooru.org/"),
        SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia, [],
        [new("derpibooru.org", HttpHostPurpose.Metadata),
         new("derpicdn.net", HttpHostPurpose.PreviewMedia | HttpHostPurpose.OriginalMedia)], new("1", []));

    [Fact]
    public void LinksUseOfficialRoutesAndConvertOnlyTheLiteralSearchSubset()
    {
        (SourceDescription, string?)[] known = [(Source, "meowchan.official.philomena")];
        Assert.True(BooruSourceAddress.TryParse("https://derpibooru.org/images/42", known, out var image));
        Assert.Equal(("derpibooru", "42", "https://derpibooru.org/images/42"), (image!.SourceId, image.PostId, image.CanonicalText));
        Assert.Equal("42", BooruInput.Parse(BooruInputMode.Post, "https://derpibooru.org/42", Source.SourceId).PostId);
        Assert.False(BooruInput.Parse(BooruInputMode.Post, "https://derpibooru.org/", Source.SourceId).IsValid);
        Assert.False(BooruSourceAddress.TryParse("https://derpibooru.org.evil.example/images/42", known, out _));

        using BooruSearchModel search = Model();
        BooruSearchView result = search.View with { ExecutedQuery = "rainbow_dash -comic rating:safe", Page = 2 };
        string url = BooruSearchLinks.ForSearch(result)!;
        Assert.Equal("https://derpibooru.org/search?q=%22rainbow%20dash%22%2C%20-comic%2C%20safe&page=2&sf=id&sd=desc", url);
        Assert.True(BooruSourceAddress.TryParse(url, known, out var parsed));
        Assert.Equal("rainbow_dash -comic safe", parsed!.PrefilledQuery(out _));
        Assert.False(BooruSourceAddress.TryParse("https://derpibooru.org/search?q=cat%20OR%20dog", known, out _));
        Assert.Equal("DP", BooruTabTitles.Prefix("derpibooru", "default", "Derpibooru", null));
    }

    [Fact]
    public void SearchLinkWithEightTagsAndARatingCanBeImported()
    {
        const string query = "rainbow_dash -comic pony wings cloud sky cloudsdale flight rating:safe";
        (SourceDescription, string?)[] known = [(Source, "meowchan.official.philomena")];
        using BooruSearchModel search = Model();
        string url = BooruSearchLinks.ForSearch(search.View with { ExecutedQuery = query, Page = 1 })!;

        Assert.True(BooruSourceAddress.TryParse(url, known, out var parsed));
        Assert.Equal(query, parsed!.PrefilledQuery(out _));
    }

    [Theory]
    [InlineData(",")]
    [InlineData("%2C")]
    public void SearchLinkCommaStaysInTheQueryForAddAndImmediatePaste(string comma)
    {
        string url = $"https://derpibooru.org/search?q=pony{comma}%20safe&page=2";
        const string next = "https://derpibooru.org/images/42";
        (SourceDescription, string?)[] known = [(Source, DerpibooruRules.PluginId)];

        Assert.True(MainWindow.ArePastedUrls(url));
        Assert.True(MainWindow.ArePastedUrls(url + "\n" + next));
        Assert.Equal(new[] { url, next }, AddInput.Split(url + "," + next));
        Assert.Equal(new[] { url, next }, AddInput.Split(url + ", " + next));
        string queryOnly = $"https://derpibooru.org/search?q=pony{comma}%20safe";
        Assert.Equal(new[] { queryOnly, next }, AddInput.Split(queryOnly + "," + next));
        Assert.True(BooruSourceAddress.TryParse(Assert.Single(AddInput.Split(url)), known, out var parsed));
        Assert.Equal(DanbooruAddressKind.Search, parsed!.Kind);
        Assert.Equal("pony safe", parsed.PrefilledQuery(out _));
    }

    [Theory]
    [InlineData("https://derpibooru.org.evil.example/search?q=pony")]
    [InlineData("https://derpibooru.org/images/42?q=pony")]
    [InlineData("https://derpibooru.org/search?q=pony&ignored=value")]
    public void CommasOutsideAnOfficialSearchQueryStillSeparateEntries(string first) =>
        Assert.Equal(new[] { first, "safe" }, AddInput.Split(first + ",safe"));

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void GeneratedUnicodeSearchPasteExceptionStopsAtTheProviderPageLimit(int page, bool eligible)
    {
        string query = LongSearchQuery(unicode: true);
        using BooruSearchModel search = Model();
        string lastPage = Assert.IsType<string>(BooruSearchLinks.ForSearch(search.View with { ExecutedQuery = query, Page = 200 }));
        string url = lastPage.Replace("page=200", $"page={page}", StringComparison.Ordinal);
        (SourceDescription, string?)[] known = [(Source, DerpibooruRules.PluginId)];

        Assert.Equal(eligible, BooruSearchLinks.IsGeneratedDerpibooruSearch(url));
        Assert.Equal(eligible || new Uri(url).IsWellFormedOriginalString(), MainWindow.ArePastedUrls(url));
        // Manual import still creates a query-only draft, independent of the link's page.
        Assert.True(BooruSourceAddress.TryParse(Assert.Single(AddInput.Split(url)), known, out var parsed));
        Assert.Equal(query, parsed!.PrefilledQuery(out _));
    }

    [Theory]
    [InlineData("en", "Tag limit: 8. For example, enter rainbow_dash -comic rating:safe.")]
    [InlineData("cs", "Limit tagů: 8. Zadejte například rainbow_dash -comic rating:safe.")]
    [InlineData("pl", "Limit tagów: 8. Wpisz na przykład rainbow_dash -comic rating:safe.")]
    [InlineData("ru", "Лимит тегов: 8. Например, введите rainbow_dash -comic rating:safe.")]
    public void QueryFieldExplainsThePhilomenaTagLimitAndExample(string language, string expected) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name };
        BooruWorkbenchServices services = new(api, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
            { Source = Source, SupportsWatchers = false };
        using BooruPage page = new(services);
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            TextBox input = Assert.Single(page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == BooruWorkbenchView.InputName);
            Assert.Contains(expected, AutomationProperties.GetHelpText(input), StringComparison.Ordinal);
            Assert.Equal(0, api.Requests);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false, 1041, 1121)]
    [InlineData(true, 542, 3115)]
    public async Task ExecutedSearchLinkCanBePastedAndResubmittedAtTheUtf8Limit(bool unicode, int decodedLength, int escapedLength)
    {
        string query = LongSearchQuery(unicode);
        Assert.Equal(1024, Encoding.UTF8.GetByteCount(query));
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name };
        using BooruSearchModel search = Model(api);
        BooruSearchTabs tabs = new(search);

        await BooruTestSupport.SearchAsync(search, query);
        Assert.Equal((query, 1), Assert.Single(api.Searches));
        Assert.Equal(query, search.View.ExecutedQuery);
        string url = Assert.IsType<string>(BooruSearchLinks.ForSearch(search.View));
        string escaped = new Uri(url).Query.Split('&')[0]["?q=".Length..];
        Assert.Equal(escapedLength, escaped.Length);
        Assert.Equal(decodedLength, Uri.UnescapeDataString(escaped).Length);

        (SourceDescription, string?)[] known = [(Source, "meowchan.official.philomena")];
        Assert.True(MainWindow.ArePastedUrls(url));
        Assert.True(BooruSourceAddress.TryParse(Assert.Single(AddInput.Split(url)), known, out var pasted));
        Assert.Equal(DanbooruAddressKind.Search, pasted!.Kind);
        Assert.Equal(Source.SourceId, pasted.SourceId);
        Assert.True(tabs.Add(copyCurrent: false) > 0);
        search.SetInput(pasted.PrefilledQuery(out bool addedSafeRating));
        Assert.False(addedSafeRating);
        Assert.Equal(query, search.View.Input);
        Assert.Equal(query, search.View.Parsed.Canonical);
        Assert.Single(api.Searches);

        await search.SubmitAsync();
        Assert.Equal(new[] { (query, 1), (query, 1) }, api.Searches);
    }

    [Fact]
    public async Task CanonicalQueryOneByteOverLimitIsRejectedInTheFieldAndInASearchLink()
    {
        string valid = LongSearchQuery(unicode: true);
        string query = "a" + valid;
        Assert.Equal(1025, Encoding.UTF8.GetByteCount(query));
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name };
        using BooruSearchModel search = Model(api);

        await BooruTestSupport.SearchAsync(search, query);
        Assert.Equal(BooruSearchStatus.InvalidInput, search.View.Status);
        Assert.Equal(BooruInputIssue.TooLong, search.View.Parsed.Issue);
        Assert.Empty(api.Searches);
        Assert.Null(BooruSearchLinks.ForSearch(search.View));

        string wireQuery = Assert.IsType<string>(DerpibooruRules.ToWireQuery(valid)).Insert(1, "a");
        Assert.Null(DerpibooruRules.FromWireQuery(wireQuery));
        string url = "https://derpibooru.org/search?q=" + Uri.EscapeDataString(wireQuery) + "&page=1&sf=id&sd=desc";
        Assert.Equal(new Uri(url).IsWellFormedOriginalString(), MainWindow.ArePastedUrls(url));
        (SourceDescription, string?)[] known = [(Source, "meowchan.official.philomena")];
        Assert.False(BooruSourceAddress.TryParse(url, known, out _));
    }

    [Theory]
    [InlineData("https://derpibooru.org.evil.example/search?q=%22%C3%A9%20%C3%A9%22&page=1&sf=id&sd=desc")]
    [InlineData("http://derpibooru.org/search?q=%22%C3%A9%20%C3%A9%22&page=1&sf=id&sd=desc")]
    [InlineData("https://derpibooru.org/api/v1/json/search/images?q=%22%C3%A9%20%C3%A9%22&page=1&sf=id&sd=desc")]
    [InlineData("https://derpibooru.org/search?q=%22%C3%A9%20%C3%A9%22&page=01&sf=id&sd=desc")]
    [InlineData("https://derpibooru.org/search?q=%22%C3%A9%zz%C3%A9%22&page=1&sf=id&sd=desc")]
    public void PasteKeepsTheOriginalUriCheckOutsideTheGeneratedSearchFormat(string url) =>
        Assert.Equal(new Uri(url).IsWellFormedOriginalString(), MainWindow.ArePastedUrls(url));

    [Fact]
    public void SearchLinkImportBoundsDecodedQueryEscapedQueryAndWholeUrl()
    {
        const string prefix = "https://derpibooru.org/search?q=";
        string decodedTooLong = prefix + "pony," + new string('+', 1050) + "safe";
        string escapedTooLong = prefix + Uri.EscapeDataString("pony," + new string('\u3000', 350) + "safe");
        string urlTooLong = prefix + "pony&ignored=" + new string('a', 4096);
        (SourceDescription, string?)[] known = [(Source, "meowchan.official.philomena")];

        Assert.False(BooruSourceAddress.TryParse(decodedTooLong, known, out _));
        Assert.False(BooruSourceAddress.TryParse(escapedTooLong, known, out _));
        Assert.False(BooruSourceAddress.TryParse(urlTooLong, known, out _));
    }

    [Theory]
    [InlineData("explicit", "")]
    [InlineData("cartoon_violence", "")]
    [InlineData("blood", "")]
    [InlineData("blocked_tag", "blocked_tag")]
    public async Task SafeOnlyAndLocalBlacklistStopEveryMediaPathEvenWithAClaimedSafeRating(string tag, string blacklist)
    {
        using MediaFixture transport = new();
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruPreviewHttp http = new(client, Source);
        BooruContentSettings settings = new(BooruPostClaimRating.General, blacklist, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new BooruContentFilter(1, settings)));
        BooruHostPreviewPort port = new(http, Source.SourceId, content: content);
        BooruPostView blocked = Post(tag);
        Assert.False(content.Allows(blocked));
        Assert.Null(await port.LoadPreviewAsync(blocked, default));
        Assert.Null((await port.LoadSampleAsync(blocked, 128, 128, TimeSpan.FromSeconds(5), default)).Bytes);
        Assert.Equal(0, http.RequestCount);
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name,
            OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(blocked)) };
        FakeBooruQueuePort queue = new();
        using BooruSearchModel search = Model(api, content, queue);
        await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post);
        await search.LoadOriginalAsync("42");
        Assert.Empty(search.View.Rows);
        Assert.Empty(queue.Loads);

        BooruPostView allowed = Post("pony");
        Assert.True(content.Allows(allowed));
        Assert.NotNull(await port.LoadPreviewAsync(allowed, default));
        Assert.Equal(1, http.RequestCount);
    }

    [Fact]
    public async Task SavesAndRestoresSearchInputWithoutSerializingProviderMedia()
    {
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name };
        api.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Post("pony"))));
        using BooruSearchModel model = Model(api);
        BooruSearchTabs tabs = new(model);
        await BooruTestSupport.SearchAsync(model, "pony");
        Assert.Single(model.View.Rows);
        BooruSearchTabState saved = tabs.CaptureTargets(resultLimit: 5);
        var target = Assert.Single(saved.Tabs);
        Assert.NotNull(target);
        Assert.Equal("pony", target.Query);
        Assert.Equal("derpibooru", target.Source);
        Assert.Null(target.Rows);

        BooruSearchView restored = model.ViewFromTarget(target with { Rows = [new(Post("pony").Post, [1, 2, 3])] }, 5, Source);
        Assert.Empty(restored.Rows);
        Assert.True(restored.NeedsLoad);
        Assert.Single(api.Searches);
        Assert.Empty(api.PostReads);
    }

    [Fact]
    public async Task PersistsOnlyTheImageIdFromAnApiLink()
    {
        FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name,
            OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(Post("pony"))) };
        using BooruSearchModel model = Model(api);
        BooruSearchTabs tabs = new(model);
        await BooruTestSupport.SearchAsync(model, "https://derpibooru.org/api/v1/json/images/42?key=synthetic-fixture", BooruInputMode.Post);
        BooruSearchTabTarget? target = Assert.Single(tabs.CaptureTargets().Tabs);
        Assert.NotNull(target);
        Assert.Equal(new BooruTabDraft(BooruTabDraftKind.Post, PostId: "42"), target.Draft);
        Assert.Equal("42", Assert.Single(api.PostReads));
    }

    [Fact]
    public void CreditAndSourceLinkFollowTheDisplayedImage() => BooruComponentDispatcher.Run(async () =>
    {
        string previous = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("de");
        try
        {
            string? opened = null;
            BooruAttribution credit = new() { OpenSource = url => opened = url };
            credit.Present(Post("pony"));
            Assert.True(credit.IsVisible);
            Assert.Equal("Künstler: fixture artist", credit.ArtistCredit);
            Assert.Equal("https://example.com/art/42", credit.SourceUrl);
            Button source = Assert.IsType<Button>(credit.Children[1]);
            Assert.Equal(Texts.T("booru.ui.attribution.source"), source.Content);
            source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(credit.SourceUrl, opened);
            BooruPost post = Post("pony").Post;
            const string postLink = "https://derpibooru.org/images/42";
            Assert.Null(BooruAttribution.Citation(BooruPostView.From(post with { IsDeleted = true }), postLink));
            Assert.Null(BooruAttribution.Citation(BooruPostView.From(post with { IsBanned = true }), postLink));
            credit.Present(null);
            Assert.False(credit.IsVisible);
            Assert.Null(credit.SourceUrl);
        }
        finally { Texts.SetLanguage(previous); }
        await Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, true, "https://example.com/art/42", true)]
    [InlineData(true, false, "https://example.com/art/42", true)]
    [InlineData(true, true, "https://127.0.0.1/art/42", false)]
    [InlineData(false, false, null, false)]
    public void ResultMenuCopiesOnlyCurrentImageAttribution(bool grid, bool artist, string? source, bool sourceIsPublic) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("en");
            BooruPost fixture = Post("pony").Post;
            BooruPostView post = BooruPostView.From(fixture with
            {
                Tags = artist ? fixture.Tags : [new("pony", BooruTagCategory.Unknown)],
                SourceClaim = source
            });
            FakeBooruSearchPort api = new() { ProviderId = Source.SourceId, ProviderName = Source.Name };
            api.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, true, post)));
            BooruUiHarness harness = new();
            BooruWorkbenchServices services = new(api, harness.Queue, harness.Watchers, harness.Previews, harness.Clock, harness.Links.Actions)
                { Source = Source, SupportsWatchers = false };
            using BooruPage page = new(services);
            Window window = new() { Content = page, Width = 900, Height = 650 };
            try
            {
                window.Show();
                window.Activate();
                page.View.RestoreResultView(grid ? BooruResultView.Grid : BooruResultView.List, MediaTileSize.Large);
                await BooruTestSupport.SearchAsync(page.View.Model.Search, "pony");
                await BooruTestSupport.SettleAsync(page.View.Model.Search);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Border hit = Assert.Single(page.GetVisualDescendants().OfType<Border>(), card => card.Name == "BooruResult:42");
                ContextMenu menu = BooruResultActionsTests.OpenContext(window, hit);

                if (!artist && !sourceIsPublic)
                {
                    Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, BooruWorkbenchView.MenuCopyAttribution));
                    Assert.True(BooruResultActionsTests.Item(menu, BooruWorkbenchView.MenuCopyLink).IsEnabled);
                    return;
                }

                MenuItem copy = BooruResultActionsTests.Item(menu, BooruWorkbenchView.MenuCopyAttribution);
                Assert.Equal("Copy image attribution", copy.Header);
                BooruResultActionsTests.Click(copy);
                List<string> expected = [];
                if (artist) expected.Add("Artist: fixture artist");
                if (sourceIsPublic) expected.Add($"Source stated by the provider: {source}");
                expected.Add("Derpibooru post #42");
                expected.Add("https://derpibooru.org/images/42");
                Assert.Equal(string.Join(Environment.NewLine, expected), Assert.Single(harness.Links.Copied));
                Assert.Single(api.Searches);
                Assert.Empty(api.PostReads);
                Assert.Empty(harness.Links.Opened);

                await BooruTestSupport.SearchAsync(page.View.Model.Search, "rainbow_dash");
                Assert.False(copy.Command!.CanExecute(copy.CommandParameter));
                copy.Command.Execute(copy.CommandParameter);
                Assert.Single(harness.Links.Copied);
            }
            finally { window.Close(); }
        });

    private static string LongSearchQuery(bool unicode)
    {
        string[] tags = Enumerable.Range(0, 8).Select(index =>
        {
            string half = new((char)((unicode ? 'é' : 'a') + index), unicode ? 31 : 62);
            return half + "_" + half;
        }).ToArray();
        tags[0] += unicode ? "猫é" : "abcde";
        return string.Join(' ', tags) + " rating:safe";
    }

    private static BooruSearchModel Model(FakeBooruSearchPort? api = null, BooruWorkspaceContent? content = null,
        FakeBooruQueuePort? queue = null) =>
        new([new(api ?? new FakeBooruSearchPort { ProviderId = Source.SourceId, ProviderName = Source.Name },
            queue ?? new FakeBooruQueuePort(), new FakeBooruPreviewPort(), Source: Source, Content: content,
            SupportsWatchers: false)], TimeProvider.System);

    private static BooruPostView Post(string tag) => BooruPostView.From(new BooruPost(
        new("derpibooru", "42"), BooruFieldPresence.Rating | BooruFieldPresence.Tags | BooruFieldPresence.Media
            | BooruFieldPresence.SourceClaim, new("https://derpibooru.org/images/42"), Rating: BooruRating.General, RawRating: "safe",
        Tags: [new("safe", BooruTagCategory.Unknown), new(tag, BooruTagCategory.Unknown), new("artist:fixture_artist", BooruTagCategory.Artist)],
        Media: [new(BooruMediaRole.Preview, new("https://derpicdn.net/img/2024/1/2/42/thumb.png")),
            new(BooruMediaRole.Sample, new("https://derpicdn.net/img/2024/1/2/42/large.png")),
            new(BooruMediaRole.Original, new("https://derpicdn.net/img/view/2024/1/2/42.png"), ".png", 128,
                ExpectedMd5: "ASNFZ4mrze8BI0VniavN7w==")], SourceClaim: "https://example.com/art/42"));

    private sealed class MediaFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent("GIF89a"u8.ToArray())
            });
    }
}
