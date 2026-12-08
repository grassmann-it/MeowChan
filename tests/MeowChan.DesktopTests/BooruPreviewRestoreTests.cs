using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
