using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruHiddenBitmapReleaseTests
{
    [Fact]
    public void WorkbenchReleasesResultAndSidebarBitmapsWhenHiddenAndRestoresLocallyWithoutNetworkRequests() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 3);
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            Window window = new() { Content = view, Width = 1200, Height = 800 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                view.RestoreMediaSidebar(open: true);
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.WaitUntil(
                    () => view.DecodedBitmapCountForTests == 3
                        && view.MediaSidebarForTests.HasDecodedPictureForTests
                        && PreviewImages(view).Count == 3
                        && PreviewImages(view).All(image => image.Source is Bitmap),
                    "the Booru result and sidebar previews to decode");

                int previewRequests = harness.Previews.Requests;
                int providerRequests = harness.ProviderRequests;

                view.ReleaseHiddenBitmaps();

                Assert.True(view.BitmapsHiddenForTests);
                Assert.Equal(0, view.DecodedBitmapCountForTests);
                Assert.False(view.MediaSidebarForTests.HasDecodedPictureForTests);
                Assert.Empty(PreviewImages(view));
                Assert.Equal(3, model.Search.View.Rows.Length);

                view.RestoreVisibleBitmaps();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.WaitUntil(
                    () => view.DecodedBitmapCountForTests == 3
                        && view.MediaSidebarForTests.HasDecodedPictureForTests
                        && PreviewImages(view).Count == 3
                        && PreviewImages(view).All(image => image.Source is Bitmap),
                    "the Booru result and sidebar previews to re-decode locally");

                Assert.False(view.BitmapsHiddenForTests);
                Assert.Equal(previewRequests, harness.Previews.Requests);
                Assert.Equal(providerRequests, harness.ProviderRequests);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    // booru-design-final, Perf 2/4/5: in the gallery only the stage holds a picture; the Details panel lets go of its own and
    // decodes it again locally (no request) when the grid is back.
    [Fact]
    public void SwitchingFromTheGridToTheGalleryReleasesTheDetailsPanelPicture() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 3);
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            Window window = new() { Content = view, Width = 1200, Height = 800 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                view.RestoreMediaSidebar(open: true);
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                view.SetResultView(BooruResultView.Grid, save: false);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                BooruComponentDispatcher.WaitUntil(() => view.MediaSidebarForTests.HasDecodedPictureForTests,
                    "the Details panel preview to decode in the grid");
                int previewRequests = harness.Previews.Requests;

                view.SetResultView(BooruResultView.Gallery, save: false);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.True(view.MediaSidebarForTests.IsEffectivelyVisible);
                Assert.False(view.MediaSidebarForTests.ShowPreview);
                Assert.False(view.MediaSidebarForTests.HasDecodedPictureForTests);

                view.SetResultView(BooruResultView.Grid, save: false);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                BooruComponentDispatcher.WaitUntil(() => view.MediaSidebarForTests.HasDecodedPictureForTests,
                    "the Details panel preview to decode again locally");
                Assert.Equal(previewRequests, harness.Previews.Requests);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void InlineGalleryReleasesDecodedPictureWhenHiddenAndRestoresLocally() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 2);
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            Window window = new() { Content = view, Width = 1200, Height = 800 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                Assert.True(view.OpenGallery("101"));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.WaitUntil(
                    () => view.Gallery.HasDecodedPictureForTests && view.Gallery.Picture != BooruGalleryPicture.None,
                    "the Booru inline gallery preview to decode");

                int previewRequests = harness.Previews.Requests;

                view.ReleaseHiddenBitmaps();

                Assert.False(view.Gallery.HasDecodedPictureForTests);
                Assert.Equal(BooruGalleryPicture.None, view.Gallery.Picture);
                Assert.Equal("101", view.Gallery.CurrentPostId);

                view.RestoreVisibleBitmaps();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.WaitUntil(
                    () => view.Gallery.HasDecodedPictureForTests && view.Gallery.Picture != BooruGalleryPicture.None,
                    "the Booru inline gallery preview to restore locally");

                Assert.Equal("101", view.Gallery.CurrentPostId);
                Assert.Equal(previewRequests, harness.Previews.Requests);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ReleaseHiddenBitmapsDoesNotPreventReleasingSidebarTargetWhenSidebarHides() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 2);
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            Window window = new() { Content = view, Width = 1200, Height = 800 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                view.RestoreMediaSidebar(open: true);
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.WaitUntil(
                    () => view.MediaSidebarForTests.HasTarget && view.MediaSidebarForTests.HasDecodedPictureForTests,
                    "the Booru media sidebar target and preview");

                view.ReleaseHiddenBitmaps();
                Assert.True(view.MediaSidebarForTests.HasTarget);
                Assert.False(view.MediaSidebarForTests.HasDecodedPictureForTests);

                // Hiding the sidebar while bitmaps are hidden must still release the target and tag menus.
                view.RestoreMediaSidebar(open: false);
                Assert.False(view.MediaSidebarForTests.HasTarget);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void SampleLoaderResetsToDeferredWhenAllowsMediaBecomesFalseMidLoad() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            FakeBooruPreviewPort previews = new();
            bool allowed = true;
            int changes = 0;
            BooruGallerySampleLoader loader = new() { AllowsMedia = _ => allowed };
            loader.Reset(offered: true);

            BooruPostView post = BooruUiFixtures.Post("41");
            Task? first = loader.Start(previews, post, null, TimeSpan.Zero,
                (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels),
                _ => true, () => changes++,
                (_, _) =>
                {
                    allowed = false;
                    return Task.CompletedTask;
                });
            Assert.NotNull(first);
            BooruComponentDispatcher.Wait(first!);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(BooruGallerySampleState.Deferred, loader.State);
            Assert.Equal(1, changes);
            Assert.Empty(previews.SampleRequests);

            // Once media is allowed again, the loader is not stuck in Loading and can start normally.
            allowed = true;
            Task? second = loader.Start(previews, post, null, TimeSpan.Zero,
                (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels),
                _ => true, () => changes++, (_, _) => Task.CompletedTask);
            Assert.NotNull(second);
            BooruComponentDispatcher.Wait(second!);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(previews.SampleRequests);
        });

    private static List<Image> PreviewImages(Control root) =>
        root.GetVisualDescendants().OfType<Image>()
            .Where(image => AutomationProperties.GetAutomationId(image)?.StartsWith("BooruPreview:", StringComparison.Ordinal) == true)
            .ToList();
}
