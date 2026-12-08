using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruPreviewRestoreTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShowingARestoredTabRequestsItsMissingPreviewWithoutRepeatingTheSearch(bool savedSession)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruPage page = new(harness.Services);
        page.View.SetResultView(BooruResultView.Grid, save: false);
        Window window = new() { Content = page, Width = 1100, Height = 750 };
        try
        {
            if (savedSession)
            {
                var target = new BooruSearchTabTarget(null, null, null, "cat",
                    Rows: [new(BooruUiFixtures.Post("101").Post, null)]);
                page.View.RestoreSearchTabs(new BooruSearchTabState(0, [target]), tabLimit: 2, resultLimit: 20);
                BooruResultRowView row = Assert.Single(page.Model.Search.View.Rows);
                Assert.Equal(BooruPreviewState.Pending, row.Preview);
                Assert.Null(row.PreviewBytes);
                Assert.Equal(0, harness.Previews.Requests);
            }
            else
            {
                window.Show();
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
                BooruComponentDispatcher.Wait(BooruTestSupport.SettleAsync(page.Model.Search));
                Assert.Equal(1, harness.Previews.Requests);
                int first = Assert.IsType<int>(page.View.SearchTabs.ActiveId);
                page.View.SearchTabs.Add(copyCurrent: false);
                page.ReleaseHiddenBitmaps();
                Assert.Equal(0, page.Model.Search.PreviewBodyUsage().Cached);
                Assert.True(page.View.SearchTabs.Select(first));
                ContextGestures.Settle(window);
                Assert.Equal(BooruPreviewState.Pending, Assert.Single(page.Model.Search.View.Rows).Preview);
                Assert.Equal(1, harness.Previews.Requests);
            }

            page.View.RestoreMediaSidebar(open: true);
            if (savedSession) window.Show();
            else page.RestoreVisibleBitmaps();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return HasPicture("BooruPreview:101") && HasPicture("BooruMediaPreview");
            }, "the restored tile and sidebar pictures");

            Assert.Equal(BooruPreviewState.Ready, Assert.Single(page.Model.Search.View.Rows).Preview);
            Assert.Equal(savedSession ? 1 : 2, harness.Previews.Requests);
            Assert.Equal(savedSession ? 0 : 1, harness.Search.Requests);
        }
        finally { window.Close(); }

        bool HasPicture(string id) => page.GetVisualDescendants().OfType<Image>()
            .Any(image => (image.Name == id || AutomationProperties.GetAutomationId(image) == id) && image.Source is not null);
    });

    [Theory]
    [InlineData(true, BooruPreviewTreatment.Show)]
    [InlineData(false, BooruPreviewTreatment.Blur)]
    public void AnAllowedPanelRequestsItsRestoredPreviewAtTheSameRevision(bool gallery, BooruPreviewTreatment visible)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruContentSettings rules = new(BooruPostClaimRating.Explicit, string.Empty, [])
            { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        using BooruPage page = new(new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers,
            harness.Previews, harness.Clock) { Content = content });
        const string postId = "120";
        BooruSearchTabRow[] rows = Enumerable.Range(101, 19)
            .Select(id => new BooruSearchTabRow(BooruUiFixtures.Post(id.ToString(), preview: false).Post, null))
            .Append(new(BooruUiFixtures.Post(postId, rating: BooruRating.Questionable).Post, null)).ToArray();
        var target = new BooruSearchTabTarget(null, null, null, "cat", Rows: rows);
        page.View.RestoreSearchTabs(new BooruSearchTabState(0, [target]), tabLimit: 2, resultLimit: 20);
        page.View.SetResultView(BooruResultView.List, save: false);
        Window window = new() { Content = page, Width = 1280, Height = 750 };
        try
        {
            window.Show();
            if (gallery) Assert.True(page.View.OpenGallery(postId));
            else
            {
                page.View.SetCursor(postId);
                page.View.RestoreMediaSidebar(open: true);
            }
            ContextGestures.Settle(window);
            BooruResultRevision revision = page.Model.Search.View.ResultRevision;
            Assert.Equal(BooruPreviewState.Pending, page.Model.Search.View.Rows[^1].Preview);
            Assert.Equal(0, harness.Previews.Requests);

            var allowed = rules with { SensitivePreviewTreatment = visible };
            content.Publish(new(BooruContentProfileState.Ready, allowed, new BooruContentFilter(2, allowed)));
            BooruComponentDispatcher.WaitUntil(() => gallery ? page.View.Gallery.HasDecodedPictureForTests
                : page.GetVisualDescendants().OfType<Image>()
                    .Any(image => image.Name == "BooruMediaPreview" && image.Source is not null),
                "the revealed panel preview");
            Assert.Equal(revision, page.Model.Search.View.ResultRevision);
            Assert.Equal(BooruPreviewState.Ready, page.Model.Search.View.Rows[^1].Preview);
            Assert.Equal(1, harness.Previews.Requests);
            Assert.Equal(0, harness.Search.Requests);
            Assert.Empty(harness.Previews.SampleRequests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RebuildingTheVisibleListWhenMarkingResultsDoesNotRetryFailedPreviews()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 2);
        TaskCompletionSource<byte[]?> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Previews.OnPreviewAsync = (_, token) => response.Task.WaitAsync(token);
        using BooruPage page = new(harness.Services);
        page.View.SetResultView(BooruResultView.List, save: false);
        Window window = new() { Content = page, Width = 1280, Height = 900 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            ContextGestures.Settle(window);
            response.SetResult(null);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows is
                [{ Preview: BooruPreviewState.Unavailable }, { Preview: BooruPreviewState.Unavailable }],
                "both list previews failed");
            ContextGestures.Settle(window);
            Assert.Equal(2, harness.Previews.Requests);

            for (int i = 0; i < 4; i++)
            {
                CheckBox select = SidePanelDesignTests.ById<CheckBox>(page, "BooruSelect:101");
                select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(i % 2 == 0, SidePanelDesignTests.ById<CheckBox>(page, "BooruSelect:101").IsChecked);
                Assert.All(page.Model.Search.View.Rows, row => Assert.Equal(BooruPreviewState.Unavailable, row.Preview));
                Assert.Equal(2, harness.Previews.Requests);
            }

            harness.Previews.OnPreviewAsync = null;
            page.IsVisible = false;
            ContextGestures.Settle(window);
            page.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows is
                [{ Preview: BooruPreviewState.Ready }, { Preview: BooruPreviewState.Ready }], "one retry per visible hit");
            Assert.Equal(4, harness.Previews.Requests);
            Assert.Single(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedPreviewRetriesWhenTheTileBecomesVisibleAgain(bool corruptBytes)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        TaskCompletionSource<byte[]?> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Previews.OnPreviewAsync = (_, token) => response.Task.WaitAsync(token);
        using BooruPage page = new(harness.Services);
        page.View.SetResultView(BooruResultView.Grid, save: false);
        Window window = new() { Content = page, Width = 1100, Height = 750 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            ContextGestures.Settle(window);
            response.SetResult(corruptBytes ? [1, 2, 3] : null);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows is [{ Preview: BooruPreviewState.Unavailable }],
                "the failed preview");
            ContextGestures.Settle(window);
            Assert.Equal(1, harness.Previews.Requests);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.Text == Texts.T("booru.ui.post.previewUnavailable"));

            harness.Previews.OnPreviewAsync = null;
            harness.Previews.OnPreview = _ => BooruUiFixtures.Png(101);
            page.IsVisible = false;
            page.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows is [{ Preview: BooruPreviewState.Ready }],
                "the retried preview");
            Assert.Equal(2, harness.Previews.Requests);
            Assert.Single(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RefreshButtonAndF5RepeatTheExecutedPageAndReloadItsPreviews() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 1);
        SourceDescription source = new("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.Previews, [], [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));
        using PreviewTransport transport = new();
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruPreviewHttp previews = new(client, source);
        var services = new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers,
            new BooruHostPreviewPort(previews, source.SourceId), harness.Clock);
        using BooruPage page = new(services);
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            window.Activate();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            BooruComponentDispatcher.Wait(BooruTestSupport.SettleAsync(page.Model.Search));
            BooruComponentDispatcher.Wait(page.Model.Search.GoToPageAsync(2));
            BooruComponentDispatcher.Wait(BooruTestSupport.SettleAsync(page.Model.Search));
            ContextGestures.Settle(window);

            Button refresh = SidePanelDesignTests.ById<Button>(page, "BooruRefresh");
            TextBox input = SidePanelDesignTests.ById<TextBox>(page, BooruWorkbenchView.InputName);
            Assert.True(refresh.IsEffectivelyVisible && refresh.IsEnabled);
            Assert.Equal(Texts.T("booru.ui.search.refresh"), ToolTip.GetTip(refresh));
            input.Text = "dog";
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForRefresh(3);

            Assert.True(input.Focus());
            var f5 = new KeyEventArgs { Key = Key.F5, RoutedEvent = InputElement.KeyDownEvent };
            input.RaiseEvent(f5);
            Assert.True(f5.Handled);
            WaitForRefresh(4);
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 2), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("dog", input.Text);
        }
        finally { window.Close(); }

        void WaitForRefresh(int requests) => BooruComponentDispatcher.WaitUntil(() =>
            transport.Requests == requests && page.Model.Search.View.Rows is [{ Preview: BooruPreviewState.Ready }],
            "a fresh preview on the same results page");
    });

    [Theory]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void PrimaryRAndF5AreAvailableInBooru(ShortcutPlatform platform, KeyModifiers primary)
    {
        const string refresh = BooruWorkbenchView.RefreshSearchCommand;
        var bindings = EffectiveShortcutBindings.Build(new ShortcutBindingsSection(), platform);
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.R, KeyModifiers = primary }, refresh, "booru"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.F5 }, refresh, CommandCatalog.BooruInlineGallery));
        Assert.False(EffectiveShortcutBindings.ContextsOverlap(refresh, "rules.edit-scope"));
        Assert.False(EffectiveShortcutBindings.ContextsOverlap(refresh, "watch.check"));
    }

    private sealed class PreviewTransport : HttpMessageHandler
    {
        private int _requests;
        internal int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requestNumber = Interlocked.Increment(ref _requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(BooruUiFixtures.Png(requestNumber))
            });
        }
    }
}
