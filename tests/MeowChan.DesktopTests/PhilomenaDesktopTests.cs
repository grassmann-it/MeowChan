using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Booru;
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
            credit.Present(null);
            Assert.False(credit.IsVisible);
            Assert.Null(credit.SourceUrl);
        }
        finally { Texts.SetLanguage(previous); }
        await Task.CompletedTask;
    });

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
