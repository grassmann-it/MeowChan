using MeowChan.Archive;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>The one-shot a pasted Danbooru post address starts. Fake ports only; no network.</summary>
[Collection("Localization")]
public sealed class BooruAddUrlTests : IDisposable
{
    private readonly BooruUiHarness _h = new();

    public BooruAddUrlTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [BooruSharedFact]
    public async Task AvailableOriginalIsQueuedOnceAsAOneShotWithoutQueryOrWatcher()
    {
        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(_h.Services, "123", CancellationToken.None);

        Assert.Equal(MeowChan.AdmissionStatus.Added, outcome.Status);
        Assert.Contains("#123", outcome.Text);
        Assert.Equal(new[] { "123" }, _h.Search.PostReads);
        Assert.Empty(_h.Search.Searches);
        (string postId, BooruLoadOrigin origin) = Assert.Single(_h.Queue.Loads);
        Assert.Equal("123", postId);
        Assert.Equal(BooruLoadOrigin.OneShot, origin);
        Assert.Null(Assert.Single(_h.Queue.LoadQueries));
        Assert.Empty(_h.Watchers.Calls);
    }

    [BooruSharedTheory]
    [InlineData("AlreadyQueued")]
    [InlineData("AlreadyLoaded")]
    public async Task PostAlreadyInTheQueueOrLibraryIsReportedAsPresent(string name)
    {
        BooruLoadStatus status = Enum.Parse<BooruLoadStatus>(name);
        _h.Queue.OnLoad = (_, _) => Task.FromResult(new BooruLoadResult(status));
        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(_h.Services, "5", CancellationToken.None);
        Assert.Equal(MeowChan.AdmissionStatus.AlreadyPresent, outcome.Status);
    }

    [BooruSharedFact]
    public async Task BlockedPostIsReportedAsContentBlockedAndNeverReachesTheQueue()
    {
        _h.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(
            BooruUiFixtures.Post(id, BooruOriginalAccess.Available, BooruRating.Explicit)));
        BooruWorkbenchServices services = WithContent(MeowChan.Booru.BooruContentProfileState.Ready,
            BooruPostClaimRating.General);

        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(services, "8", CancellationToken.None);

        Assert.Null(outcome.Status);
        Assert.Empty(_h.Queue.Loads);
        Assert.Contains("content", outcome.Text, StringComparison.OrdinalIgnoreCase);
    }

    [BooruSharedFact]
    public async Task MissingContentChoiceRefusesThePostBeforeTheQueue()
    {
        BooruWorkbenchServices services = WithContent(MeowChan.Booru.BooruContentProfileState.Missing, null);

        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(services, "8", CancellationToken.None);

        Assert.Null(outcome.Status);
        Assert.Equal(0, _h.Search.Requests);
        Assert.Empty(_h.Queue.Loads);
        Assert.Contains("#8", outcome.Text);
    }

    [BooruSharedFact]
    public async Task LocallyBlockedPostReportsContentBlockedBeforeOriginalAvailability()
    {
        _h.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(
            BooruUiFixtures.Post(id, BooruOriginalAccess.Restricted, BooruRating.General)));
        _h.Queue.OnResolveContent = _ => null;
        BooruWorkbenchServices services = WithContent(MeowChan.Booru.BooruContentProfileState.Ready,
            BooruPostClaimRating.Sensitive);

        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(services, "8", CancellationToken.None);

        Assert.Null(outcome.Status);
        Assert.Empty(_h.Queue.Loads);
        Assert.Contains(BooruText.CodeText(BooruCodes.ContentBlocked), outcome.Text);
    }

    [BooruSharedTheory]
    [InlineData("NotOffered")]
    [InlineData("Restricted")]
    public async Task PostWithoutAUsableOriginalNeverReachesTheQueue(string name)
    {
        BooruOriginalAccess access = Enum.Parse<BooruOriginalAccess>(name);
        _h.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post(id, access)));
        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(_h.Services, "8", CancellationToken.None);
        Assert.Null(outcome.Status);
        Assert.Empty(_h.Queue.Loads);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Text));
    }

    [BooruSharedTheory]
    [InlineData("NotFound")]
    [InlineData("Offline")]
    [InlineData("Denied")]
    [InlineData("Unavailable")]
    [InlineData("Failed")]
    public async Task ReadFailureIsAFeedbackLineAndQueuesNothing(string name)
    {
        BooruCallStatus status = Enum.Parse<BooruCallStatus>(name);
        _h.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Of(status, "x"));
        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(_h.Services, "9", CancellationToken.None);
        Assert.Null(outcome.Status);
        Assert.Contains("#9", outcome.Text);
        Assert.Empty(_h.Queue.Loads);
    }

    [BooruSharedFact]
    public async Task AnswerForAnotherPostIsRefused()
    {
        _h.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post("999")));
        BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(_h.Services, "10", CancellationToken.None);
        Assert.Null(outcome.Status);
        Assert.Empty(_h.Queue.Loads);
    }

    [BooruSharedFact]
    public async Task QueueFailureAndExceptionsBecomeSentencesNotThrows()
    {
        _h.Queue.OnLoad = (_, _) => Task.FromResult(new BooruLoadResult(BooruLoadStatus.Offline));
        Assert.Null((await BooruAddUrl.LoadPostAsync(_h.Services, "11", CancellationToken.None)).Status);

        _h.Queue.OnLoad = (_, _) => throw new InvalidOperationException("boom");
        Assert.Null((await BooruAddUrl.LoadPostAsync(_h.Services, "12", CancellationToken.None)).Status);
    }

    [BooruSharedFact]
    public async Task CallerCancellationPropagatesAndAForeignOneFailsOnlyThePost()
    {
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        _h.Search.OnPost = (_, token) => Task.FromCanceled<BooruCallResult<BooruPostView>>(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BooruAddUrl.LoadPostAsync(_h.Services, "13", cancel.Token));

        _h.Search.OnPost = (_, _) => Task.FromCanceled<BooruCallResult<BooruPostView>>(new CancellationToken(true));
        Assert.Null((await BooruAddUrl.LoadPostAsync(_h.Services, "14", CancellationToken.None)).Status);
    }

    [BooruSharedFact]
    public void SafebooruPostLinkIsAcceptedByTheWindowInputAsTheSamePost()
    {
        BooruParsedInput parsed = BooruInput.Parse(BooruInputMode.Post, "https://safebooru.donmai.us/posts/321");
        Assert.Equal(BooruInputKind.Post, parsed.Kind);
        Assert.Equal("321", parsed.PostId);
        // A query on a post link stays refused there, as before.
        Assert.Equal(BooruInputKind.Invalid, BooruInput.Parse(BooruInputMode.Post, "https://safebooru.donmai.us/posts/321?q=cat").Kind);
    }

    [BooruSharedFact]
    public void PostInputAcceptsBrowserUrlsFromGelbooruSafebooruKonachanAndYandereAndGelbooruSearchLinkOmitsPid()
    {
        Assert.Equal("12345", MeowChan.Booru.BooruPostInput.ReadId("gelbooru", "https://gelbooru.com/index.php?page=post&s=view&id=12345&tags=cat"));
        Assert.Equal("9876", MeowChan.Booru.BooruPostInput.ReadId("safebooruorg", "https://safebooru.org/index.php?id=9876&page=post&s=view&tags=sky"));
        Assert.Null(MeowChan.Booru.BooruPostInput.ReadId("gelbooru", "https://gelbooru.com/index.php?page=post&s=list&tags=cat"));
        Assert.Equal("54321", MeowChan.Booru.BooruPostInput.ReadId("konachan", "https://konachan.com/post/show/54321/blue_hair-cat"));
        Assert.Equal("54321", MeowChan.Booru.BooruPostInput.ReadId("konachan", "https://konachan.net/post/show/54321/cat"));
        Assert.Equal("67890", MeowChan.Booru.BooruPostInput.ReadId("yandere", "https://yande.re/post/show/67890/scenery"));

        BooruSearchView gelbooruPage2 = new("gelbooru", "Gelbooru", BooruInputMode.Tags, "cat",
            BooruInput.Parse(BooruInputMode.Tags, "cat", "gelbooru"), BooruSearchStatus.Results,
            "cat", null, 2, false, [], null, null, null);
        Assert.Equal("https://gelbooru.com/index.php?page=post&s=list&tags=cat", BooruSearchLinks.ForSearch(gelbooruPage2));
    }

    private BooruWorkbenchServices WithContent(MeowChan.Booru.BooruContentProfileState state,
        BooruPostClaimRating? maximumRating)
    {
        MeowChan.Booru.BooruContentSettings settings = new(maximumRating, string.Empty, []);
        BooruWorkspaceContent content = new(new MeowChan.Booru.BooruContentProfileSnapshot(
            state, settings, new MeowChan.Booru.BooruContentFilter(1, settings)));
        return new BooruWorkbenchServices(_h.Search, _h.Queue, _h.Watchers, _h.Previews, _h.Clock, _h.Links.Actions)
        { Content = content };
    }
}
