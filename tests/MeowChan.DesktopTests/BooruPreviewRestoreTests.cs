using System.Net;
using Avalonia;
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
using SkiaSharp;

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
    [InlineData(true)]
    [InlineData(false)]
    public void AnAllowedPanelRequestsItsRestoredPreviewAtTheSameRevision(bool gallery)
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
            if (!gallery)
            {
                ScrollViewer scroll = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
                Border hit = FindByName<Border>(page, "BooruResult:" + postId);
                Assert.True(hit.TranslatePoint(default, scroll)!.Value.Y >= scroll.Viewport.Height);
            }
            BooruResultRevision revision = page.Model.Search.View.ResultRevision;
            Assert.Equal(BooruPreviewState.Pending, page.Model.Search.View.Rows[^1].Preview);
            Assert.Equal(0, harness.Previews.Requests);

            var allowed = rules with { SensitivePreviewTreatment = gallery ? BooruPreviewTreatment.Show : BooruPreviewTreatment.Blur };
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
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Enumerable.Range(101, 12)
                .Select(id => BooruUiFixtures.Post(id.ToString(), preview: id == 101)).ToArray())));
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
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows[0].Preview == BooruPreviewState.Unavailable,
                "the failed list preview");
            ContextGestures.Settle(window);
            Assert.Equal(1, harness.Previews.Requests);

            for (int i = 0; i < 4; i++)
            {
                CheckBox select = SidePanelDesignTests.ById<CheckBox>(page, "BooruSelect:101");
                select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(i % 2 == 0, SidePanelDesignTests.ById<CheckBox>(page, "BooruSelect:101").IsChecked);
                Assert.Equal(BooruPreviewState.Unavailable, page.Model.Search.View.Rows[0].Preview);
                Assert.Equal(1, harness.Previews.Requests);
            }

            harness.Previews.OnPreviewAsync = null;
            ScrollViewer scroll = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            Assert.True(scroll.ScrollBarMaximum.Y > scroll.Viewport.Height);
            scroll.Offset = new Vector(0, scroll.ScrollBarMaximum.Y);
            ContextGestures.Settle(window);
            Assert.True(scroll.Offset.Y > scroll.Viewport.Height);
            Assert.Equal(1, harness.Previews.Requests);
            harness.Clock.Advance(TimeSpan.FromSeconds(Config.BooruPreviewBackoffSecondsDefault));
            scroll.Offset = default;
            ContextGestures.Settle(window);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows[0].Preview == BooruPreviewState.Ready,
                "one retry after the failed hit reenters the viewport");
            Assert.Equal(2, harness.Previews.Requests);
            Assert.Single(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedPreviewRetriesOnVisibilityOnlyForATemporaryFailure(bool corruptBytes)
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
            harness.Clock.Advance(TimeSpan.FromSeconds(Config.BooruPreviewBackoffSecondsDefault));
            page.IsVisible = false;
            ContextGestures.Settle(window);
            page.IsVisible = true;
            ContextGestures.Settle(window);
            if (corruptBytes)
            {
                Assert.Equal(BooruPreviewState.Unavailable, Assert.Single(page.Model.Search.View.Rows).Preview);
                Assert.Equal(1, harness.Previews.Requests);
                Assert.Single(harness.Search.Searches);
                BooruComponentDispatcher.Wait(page.Model.Search.RefreshAsync());
            }
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows is [{ Preview: BooruPreviewState.Ready }],
                "the retried preview");
            Assert.Equal(2, harness.Previews.Requests);
            Assert.Equal(corruptBytes ? 2 : 1, harness.Search.Searches.Count);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void APreviewOverThePixelLimitReportsItAndRedecodesWhenTheLimitIncreases()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        byte[] bytes = PreviewPng(1024, 1024);
        harness.Previews.OnPreview = _ => bytes;
        using BooruPage page = new(harness.Services);
        int maximumPixels = 1_000_000;
        page.View.GalleryMaximumPixels = () => maximumPixels;
        page.View.SetResultView(BooruResultView.List, save: false);
        page.View.RestoreMediaSidebar(open: true);
        Window window = new() { Content = page, Width = 1280, Height = 750 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            string message = Texts.T("booru.ui.post.previewPixelLimit");
            BooruMediaSidebar sidebar = SidePanelDesignTests.ById<BooruMediaSidebar>(page, "BooruMediaSidebar");
            BooruComponentDispatcher.WaitUntil(() => HasPlaceholder(sidebar), "the sidebar pixel limit");
            Assert.False(sidebar.HasDecodedPictureForTests);
            Assert.True(page.View.OpenGallery("101"));
            BooruComponentDispatcher.WaitUntil(() => HasPlaceholder(page.View.Gallery), "the gallery pixel limit");
            Assert.Equal(BooruPreviewState.Ready, Assert.Single(page.Model.Search.View.Rows).Preview);
            Assert.Same(bytes, Assert.Single(page.Model.Search.View.Rows).PreviewBytes);

            Assert.True(page.View.OpenResultViewer("101"));
            BooruResultViewerWindow popup = Assert.Single(window.OwnedWindows.OfType<BooruResultViewerWindow>());
            TextBlock caption = FindByName<TextBlock>(popup, "BooruViewerCaption");
            BooruComponentDispatcher.WaitUntil(() => caption.Text?.Contains(message, StringComparison.Ordinal) == true,
                "the result viewer pixel limit");
            Assert.Equal(BooruPreviewState.Ready, Assert.Single(page.Model.Search.View.Rows).Preview);
            Assert.Null(FindByName<Image>(popup, "GalleryImage").Source);

            maximumPixels = 2_000_000;
            page.View.RefreshTabTitles();
            BooruComponentDispatcher.WaitUntil(() => FindByName<Image>(popup, "GalleryImage").Source is not null,
                "the resized result viewer preview");
            BooruComponentDispatcher.WaitUntil(() => page.View.Gallery.HasDecodedPictureForTests, "the resized gallery preview");
            popup.Close();
            page.View.SetResultView(BooruResultView.List, save: false);
            BooruComponentDispatcher.WaitUntil(() => sidebar.HasDecodedPictureForTests, "the resized sidebar preview");
            Assert.Equal(1, harness.Previews.Requests);

            bool HasPlaceholder(Control control) => control.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text == message);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APreviewOverTheHttpByteLimitHasATerminalPlaceholder(bool declaredLength)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        byte[] bytes = PreviewPng(768, 768, noisy: true);
        Assert.True(bytes.Length > BooruPreviewHttp.MaximumPreviewBytes);
        Assert.True(BooruPreviewHttp.LooksLikeImage(bytes));
        using PreviewTransport transport = new(_ => declaredLength ? new ByteArrayContent(bytes) : new UnboundedLengthContent(bytes));
        using HttpClient client = new(transport, disposeHandler: false);
        SourceDescription source = PreviewSource();
        using BooruPreviewHttp previews = new(client, source);
        using BooruPage page = new(new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers,
            new BooruHostPreviewPort(previews, source.SourceId), harness.Clock));
        page.View.SetResultView(BooruResultView.Gallery, save: false);
        Window window = new() { Content = page, Width = 1280, Height = 750 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            TextBlock placeholder = FindByName<TextBlock>(page.View.Gallery, "BooruGalleryPlaceholder");
            BooruComponentDispatcher.WaitUntil(() => placeholder.IsEffectivelyVisible
                && placeholder.Text == Texts.T("booru.ui.post.previewByteLimit"), "the HTTP byte limit in the gallery");
            Assert.Equal(BooruPreviewState.ByteLimit, Assert.Single(page.Model.Search.View.Rows).Preview);
            Assert.Null(Assert.Single(page.Model.Search.View.Rows).PreviewBytes);
            page.IsVisible = false;
            ContextGestures.Settle(window);
            page.IsVisible = true;
            ContextGestures.Settle(window);
            Assert.Equal(BooruPreviewState.ByteLimit, Assert.Single(page.Model.Search.View.Rows).Preview);
            Assert.Equal(1, transport.Requests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheResultViewerKeepsItsOwnFailedDecodeUnavailableWhenReturningToThePost()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        byte[] repaired = BooruUiFixtures.Png(102);
        harness.Previews.OnPreview = post =>
        {
            Assert.Equal("102", post.PostId);
            return harness.Previews.Requests == 1 ? [1, 2, 3] : repaired;
        };
        using BooruPage page = new(harness.Services);
        var target = new BooruSearchTabTarget(null, null, null, "cat", Rows:
            [new(BooruUiFixtures.Post("101").Post, BooruUiFixtures.Png(101)), new(BooruUiFixtures.Post("102").Post, null)]);
        page.View.RestoreSearchTabs(new BooruSearchTabState(0, [target]), tabLimit: 2, resultLimit: 20);
        page.View.SetResultView(BooruResultView.Gallery, save: false);
        Window owner = new() { Content = page, Width = 1280, Height = 750 };
        try
        {
            owner.Show();
            ContextGestures.Settle(owner);
            Assert.True(page.View.OpenResultViewer("101"));
            BooruResultViewerWindow popup = Assert.Single(owner.OwnedWindows.OfType<BooruResultViewerWindow>());
            TextBlock caption = FindByName<TextBlock>(popup, "BooruViewerCaption");
            Image picture = FindByName<Image>(popup, "GalleryImage");
            BooruComponentDispatcher.WaitUntil(() => picture.Source is not null, "the first viewer picture");
            Assert.Equal(0, harness.Previews.Requests);
            Navigate("Next");
            Assert.Equal("102", popup.CurrentPostId);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Rows[1].Preview == BooruPreviewState.Unavailable
                && caption.Text?.Contains(Texts.T("booru.ui.post.previewUnavailable"), StringComparison.Ordinal) == true,
                "the viewer's decode failure in the search result and caption");
            Assert.Equal("101", page.View.Gallery.CurrentPostId);
            Assert.Null(page.Model.Search.View.Rows[1].PreviewBytes);
            Assert.Null(picture.Source);
            Assert.DoesNotContain(Texts.T("booru.gallery.shown.preview"), caption.Text);
            Assert.Equal(1, harness.Previews.Requests);

            Navigate("Previous");
            Assert.Equal("101", popup.CurrentPostId);
            harness.Clock.Advance(TimeSpan.FromMinutes(1));
            Navigate("Next");
            ContextGestures.Settle(popup);
            Assert.Equal("102", popup.CurrentPostId);
            Assert.Equal(BooruPreviewState.Unavailable, page.Model.Search.View.Rows[1].Preview);
            Assert.Null(page.Model.Search.View.Rows[1].PreviewBytes);
            Assert.Null(picture.Source);
            Assert.Contains(Texts.T("booru.ui.post.previewUnavailable"), caption.Text);
            Assert.Equal(1, harness.Previews.Requests);
            Assert.Equal(0, harness.Search.Requests);

            void Navigate(string direction) => FindByName<Button>(popup, "BooruViewer" + direction)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { owner.Close(); }
    });

    [Fact]
    public async Task RefreshStartsAFreshGetWhileAnEarlierConsumerStillWaits()
    {
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource refreshStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseRefresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] firstBytes = BooruUiFixtures.Png(1);
        byte[] refreshedBytes = BooruUiFixtures.Png(2);
        using PreviewTransport transport = new(request => new ByteArrayContent(request == 1 ? firstBytes : refreshedBytes),
            async (request, token) =>
            {
                if (request == 1)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(token);
                }
                else
                {
                    refreshStarted.TrySetResult();
                    await releaseRefresh.Task.WaitAsync(token);
                }
            });
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruPreviewHttp previews = new(client, PreviewSource());
        Uri url = new("https://cdn.donmai.us/180x180/101.jpg");
        TimeSpan timeout = TimeSpan.FromSeconds(5);
        try
        {
            Task<byte[]?> first = previews.LoadAsync(url);
            await firstStarted.Task.WaitAsync(timeout);
            BooruPreviewRefresh batch = new();
            Task<BooruPreviewResult> refresh = previews.LoadPreviewResultAsync(url, batch, CancellationToken.None);
            await refreshStarted.Task.WaitAsync(timeout);
            Task<BooruPreviewResult> sameRefresh = previews.LoadPreviewResultAsync(url, batch, CancellationToken.None);
            Task<byte[]?> joined = previews.LoadAsync(url);
            Assert.False(first.IsCompleted);
            Assert.False(joined.IsCompleted);
            Assert.False(sameRefresh.IsCompleted);

            releaseFirst.SetResult();
            Assert.Null(await first.WaitAsync(timeout));
            Assert.Null(previews.ReadCachedPreview(url));
            Assert.False(refresh.IsCompleted);
            Assert.False(joined.IsCompleted);

            releaseRefresh.SetResult();
            var result = await refresh.WaitAsync(timeout);
            Assert.Equal(refreshedBytes, result.Bytes);
            Assert.Same(result.Bytes, await joined.WaitAsync(timeout));
            Assert.Same(result.Bytes, (await sameRefresh.WaitAsync(timeout)).Bytes);
            Assert.Same(result.Bytes, await previews.LoadAsync(url).WaitAsync(timeout));
            Assert.Equal(2, transport.Requests);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseRefresh.TrySetResult();
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task PermanentHttpFailuresSurviveCacheReleaseAndRequireExplicitRefresh(HttpStatusCode status)
    {
        using PreviewTransport transport = new(status: count => count == 1 ? status : HttpStatusCode.OK);
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruPreviewHttp previews = new(client, PreviewSource());
        Uri url = new("https://cdn.donmai.us/180x180/101.jpg");

        Assert.Equal(BooruPreviewFailure.Permanent, (await previews.LoadPreviewResultAsync(url, null, default)).Failure);
        Assert.Equal(0, previews.ReleaseCachedBytes());
        Assert.Null(await previews.LoadAsync(url));
        Assert.Equal(1, transport.Requests);

        BooruPreviewResult result = await previews.LoadPreviewResultAsync(url, new BooruPreviewRefresh(), default);
        Assert.Equal(BooruPreviewFailure.None, result.Failure);
        Assert.NotNull(result.Bytes);
        Assert.Equal(2, transport.Requests);
    }

    [Fact]
    public void RefreshButtonAndF5RepeatTheExecutedPageAndReloadItsPreviews() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 1);
        SourceDescription source = PreviewSource();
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
            Assert.Equal(Texts.T("booru.ui.search.refresh"), AutomationProperties.GetName(refresh));
            string shortcut = Assert.IsType<string>(AutomationProperties.GetAcceleratorKey(refresh));
            Assert.Contains(ShortcutGesture.Parse("F5").Display(EffectiveShortcutBindings.CurrentPlatform), shortcut);
            string tip = Assert.IsType<string>(ToolTip.GetTip(refresh));
            Assert.Contains(Texts.T("booru.ui.search.refresh"), tip);
            Assert.Contains(shortcut, tip);
            Assert.Equal(tip, AutomationProperties.GetHelpText(refresh));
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

    private static SourceDescription PreviewSource() => new("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
        SourceCapabilities.Previews, [], [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));

    private static T FindByName<T>(Control parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), child => child.Name == name);

    private static byte[] PreviewPng(int width, int height, bool noisy = false)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        if (noisy)
        {
            Random random = new(1729);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    bitmap.SetPixel(x, y, new SKColor(0xFF000000U | (uint)random.Next(1 << 24)));
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private sealed class UnboundedLengthContent(byte[] bytes) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes.AsMemory()).AsTask();
        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }

    private sealed class PreviewTransport(Func<int, HttpContent>? content = null,
        Func<int, CancellationToken, Task>? waitForReply = null, Func<int, HttpStatusCode>? status = null) : HttpMessageHandler
    {
        private int _requests;
        internal int Requests => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requestNumber = Interlocked.Increment(ref _requests);
            if (waitForReply is not null) await waitForReply(requestNumber, cancellationToken);
            HttpStatusCode statusCode = status?.Invoke(requestNumber) ?? HttpStatusCode.OK;
            if (content is null)
                return new HttpResponseMessage(statusCode)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(BooruUiFixtures.Png(requestNumber))
                };
            return new HttpResponseMessage(statusCode)
            {
                RequestMessage = request,
                Content = content(requestNumber)
            };
        }
    }
}
