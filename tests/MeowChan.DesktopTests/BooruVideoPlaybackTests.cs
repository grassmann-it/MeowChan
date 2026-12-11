using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruVideoPlaybackTests
{
    private const int MiB = 1024 * 1024;

    [Fact]
    public void HoverOptionsUseTheListProfileAfterTheHostIsDetached() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);

        Assert.Equal(16L * MiB, view.HoverPlaybackOptions().AutoplayBytes);
        Assert.Equal(2_000_000L, view.HoverPlaybackOptions().HoverPixels);

        view.ApplyListProfile(new Config { ReaderHoverVideoMaxFileMiB = 3, ReaderHoverVideoMaxMegapixels = 5 });
        view.PlaybackConfig = () => new Config { ReaderHoverVideoMaxFileMiB = 7, ReaderHoverVideoMaxMegapixels = 4 };
        Assert.Equal(7L * MiB, view.HoverPlaybackOptions().AutoplayBytes);
        Assert.Equal(4_000_000L, view.HoverPlaybackOptions().HoverPixels);

        view.PlaybackConfig = null;
        Assert.Equal(3L * MiB, view.HoverPlaybackOptions().AutoplayBytes);
        Assert.Equal(5_000_000L, view.HoverPlaybackOptions().HoverPixels);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARealDanbooruSampleReachesTheExistingPlayerInDetailsAndOnStage(bool stage)
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, Rating: "e", OriginalVideo: webm, SampleVideo: webm));
        stub.Publish("cat", video.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(!stage);
            BooruInlinePlayback playback = stage ? Stage(view) : Details(view);
            TaskCompletionSource<(GalleryVideoPlayer Player, GalleryEntry Entry)> started = Started(playback);
            await Search(view);
            if (stage) Assert.True(view.OpenGallery(video.PostId));
            var (player, entry) = await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(player.IsEffectivelyVisible);
            Assert.Equal(SavedMediaKind.Video, entry.Kind);
            Assert.Equal(webm.Length, entry.Asset.Length);
            Assert.True(File.Exists(entry.Asset.Path));
            if (stage) view.RestoreMediaSidebar(true);
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            BooruMediaSidebar sidebar = view.MediaSidebarForTests;
            Grid dockHost = Assert.IsType<Grid>(sidebar.GetVisualParent()!.GetVisualParent());
            Border dockGrip = Assert.Single(sidebar.GetVisualDescendants().OfType<Border>(),
                control => control.Name == "BooruMediaSidebarDragGrip");
            int playerDetaches = 0;
            player.DetachedFromVisualTree += (_, _) => playerDetaches++;
            foreach (PanelDragEdge edge in new[] { PanelDragEdge.Bottom, PanelDragEdge.Right })
            {
                AdaptiveMediaPanelDockTests.DragDock(window, dockHost, dockGrip, edge, includeLeft: false);
                Assert.Equal(edge == PanelDragEdge.Bottom, view.IsMediaSidebarAtBottom);
                Assert.Same(player, Assert.Single(window.GetVisualDescendants().OfType<GalleryVideoPlayer>()));
                Assert.Equal(0, playerDetaches);
                Assert.True(player.IsEffectivelyVisible);
                Assert.True(File.Exists(entry.Asset.Path));
            }
            Assert.Equal(video.SampleUrl, Assert.Single(stub.Requests.Where(url => url.EndsWith(".webm", StringComparison.Ordinal))));
            Assert.Equal(0, stub.OriginalRequests);
            Assert.Empty(stub.Violations);

            window.Close();
            await playback.Slot.Cleanup;
            Assert.False(File.Exists(entry.Asset.Path));
        });
    }

    [Fact]
    public async Task GalleryEdgeZonesLeaveRoomForTheVideoTransportAndRecoverTheirHeightAfterPlayback()
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost previous = stub.Add(new(1004));
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: webm, SampleVideo: webm));
        DanbooruStubPost next = stub.Add(new(1002));
        stub.Publish("cat", previous.Id, video.Id, next.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            var started = Started(Stage(view));
            await Search(view);
            Assert.True(view.OpenGallery(video.PostId));
            var (player, _) = await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Control transport = player.TransportControl;
            VerifyZonesAboveTransport();
            double initialHeight = transport.Bounds.Height;
            transport.MinHeight = initialHeight + 20;
            VerifyZonesAboveTransport();
            Assert.True(transport.Bounds.Height > initialHeight);

            view.Gallery.Move(1);
            ContextGestures.Settle(window);
            Assert.Equal(next.PostId, view.Gallery.CurrentPostId);
            Assert.Equal(0d, view.Gallery.PreviousEdgeZone.Margin.Bottom);
            Assert.Equal(0d, view.Gallery.NextEdgeZone.Margin.Bottom);

            void VerifyZonesAboveTransport()
            {
                ContextGestures.Settle(window);
                Assert.True(transport.Bounds.Height > 0);
                Point top = Assert.IsType<Point>(transport.TranslatePoint(default, window));
                foreach (Control zone in new[] { view.Gallery.PreviousEdgeZone, view.Gallery.NextEdgeZone })
                {
                    Assert.True(zone.IsEffectivelyVisible && zone.Bounds.Height > 0);
                    Point bottom = Assert.IsType<Point>(zone.TranslatePoint(new Point(0, zone.Bounds.Height), window));
                    Assert.InRange(top.Y - bottom.Y, -1, 1);
                }
            }
        });
    }

    [Fact]
    public async Task PrivateDetailsVideoStaysRevealedWhenThePointerMovesOntoItsTransport()
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: webm, SampleVideo: webm));
        stub.Publish("cat", video.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(true);
            view.SetResultView(BooruResultView.Grid, save: false);
            view.Model.Search.PreviewContent!.SetPreviewPrivacy(true);
            var started = Started(Details(view));
            await Search(view);
            ContextGestures.Settle(window);
            var preview = Assert.Single(view.MediaSidebarForTests.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.False(preview.IsPictureExposed);
            Point center = CenterInWindow(preview);
            window.MouseMove(center);
            window.MouseMove(center + new Point(1, 0));
            var (player, _) = await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            ContextGestures.Settle(window);

            Point transport = CenterInWindow(player.TransportControl);
            Point previewCenter = CenterInWindow(preview);
            Assert.InRange(transport.Y, previewCenter.Y, previewCenter.Y + preview.Bounds.Height / 2);
            window.MouseMove(transport);
            ContextGestures.Settle(window);
            Assert.True(preview.IsPictureExposed);
            Assert.True(player.TransportControl.IsEffectivelyVisible);

            window.MouseMove(new Point(-1, -1));
            Assert.False(preview.IsPictureExposed);
            Assert.False(player.TransportControl.IsVisible);

            Point CenterInWindow(Control control)
            {
                Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
                return Assert.IsType<Point>(control.TranslatePoint(new Rect(control.Bounds.Size).Center, window));
            }
        });
    }

    [Fact]
    public async Task AnOversizeOriginalWaitsForThePlayButtonAndThenUsesItsRealClaim()
    {
        byte[] mp4 = Fixture("playback-h264-audio.mp4");
        // An ISO-BMFF free box preserves the fixture's audio/video structure and puts it one byte over the limit.
        int originalLength = mp4.Length;
        Array.Resize(ref mp4, MiB + 1);
        BinaryPrimitives.WriteInt32BigEndian(mp4.AsSpan(originalLength), mp4.Length - originalLength);
        "free"u8.CopyTo(mp4.AsSpan(originalLength + 4));
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: mp4, VideoExtension: "mp4"));
        stub.Publish("cat", video.Id);
        await WithPage(stub, async (view, _) =>
        {
            view.PlaybackConfig = () => new Config { BooruVideoAutoplayMaxMiB = 1 };
            view.RestoreMediaSidebar(false);
            BooruInlinePlayback playback = Stage(view);
            var started = Started(playback);
            await Search(view);
            Assert.True(view.OpenGallery(video.PostId));
            Button button = playback.Slot.PlayButton!;
            BooruComponentDispatcher.WaitUntil(() => button.IsEffectivelyVisible, "Booru size decision");
            Assert.Equal(Texts.T("booru.playback.playSized", (mp4.Length / (double)MiB).ToString("0.#", Texts.Culture)), button.Content);
            Assert.Equal(0, stub.OriginalRequests);
            Assert.False(started.Task.IsCompleted);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var (_, entry) = await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(mp4.Length, entry.Asset.Length);
            Assert.Equal(1, stub.OriginalRequests);
            Assert.False(button.IsVisible);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlurWithholdsTheVideoUntilVAndReleasingVRetiresIt(bool stage)
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: webm, SampleVideo: webm));
        stub.Publish("cat", video.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(!stage);
            if (!stage) view.SetResultView(BooruResultView.Grid, save: false);
            view.Model.Search.PreviewContent!.SetPreviewPrivacy(true);
            BooruInlinePlayback playback = stage ? Stage(view) : Details(view);
            var started = Started(playback);
            await Search(view);
            if (stage) Assert.True(view.OpenGallery(video.PostId));
            ContextGestures.Settle(window);
            Control keyTarget = stage ? view.Gallery.Stage : SidePanelDesignTests.ById<Border>(view, "BooruResult:" + video.PostId);
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return keyTarget.GetVisualDescendants().OfType<BooruPreviewPresentation>().Any();
            }, "the masked video result preview");
            var trigger = Assert.Single(keyTarget.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            var playbackPreview = stage ? trigger
                : Assert.Single(view.MediaSidebarForTests.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.False(playbackPreview.IsPictureExposed);
            Assert.False(started.Task.IsCompleted);
            Assert.DoesNotContain(video.SampleUrl, stub.Requests);

            Assert.True(keyTarget.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            var (player, entry) = await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(trigger.IsPictureExposed);
            Assert.True(playbackPreview.IsPictureExposed);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(trigger.IsPictureExposed);
            Assert.False(playbackPreview.IsPictureExposed);
            Assert.False(player.IsVisible);
            await playback.Slot.Cleanup;
            Assert.False(File.Exists(entry.Asset.Path));
        });
    }

    [Fact]
    public async Task ChangingPostWaitsForRetirementAndClosingTheTabReleasesTheNextFile()
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost first = stub.Add(new(1003, OriginalVideo: webm, SampleVideo: webm));
        DanbooruStubPost next = stub.Add(new(1002, OriginalVideo: webm, SampleVideo: webm));
        stub.Publish("cat", first.Id, next.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            BooruInlinePlayback playback = Stage(view);
            var firstStart = Started(playback);
            await Search(view);
            Assert.True(view.OpenGallery(first.PostId));
            var (player, entry) = await firstStart.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

            TaskCompletionSource releaseEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
            playback.BeforeVideoReleaseForTests = retiring =>
            {
                if (!ReferenceEquals(retiring, player)) return Task.CompletedTask;
                releaseEntered.TrySetResult();
                return releaseFirst.Task;
            };
            var nextStart = Started(playback);
            try
            {
                view.Gallery.Move(1);
                await releaseEntered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.False(player.IsVisible);
                Assert.True(File.Exists(entry.Asset.Path));
                Assert.DoesNotContain(next.SampleUrl, stub.Requests);
                Assert.False(nextStart.Task.IsCompleted);
            }
            finally { releaseFirst.TrySetResult(); }

            var (_, nextEntry) = await nextStart.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.False(File.Exists(entry.Asset.Path));
            Assert.True(File.Exists(nextEntry.Asset.Path));
            Assert.True(view.CloseActiveTab());
            ContextGestures.Settle(window);
            await playback.Slot.Cleanup;
            Assert.False(File.Exists(nextEntry.Asset.Path));
        });
    }

    [Fact]
    public async Task AFiniteGifUsesTheExistingDecoderAndRepeats()
    {
        using DanbooruStub stub = new();
        DanbooruStubPost gif = stub.Add(new(1003, OriginalVideo: Fixture("booru-finite-loop.gif"), VideoExtension: "gif"));
        stub.Publish("cat", gif.Id);
        await WithPage(stub, async (view, _) =>
        {
            view.RestoreMediaSidebar(false);
            await Search(view);
            Assert.True(view.OpenGallery(gif.PostId));
            BooruInlinePlayback playback = Stage(view);
            BooruComponentDispatcher.WaitUntil(() => playback.GifForTests is { CompletedPasses: >= 2, IsRunning: true },
                "the verified gallery GIF to continue looping");
            Assert.Equal(gif.OriginalUrl, Assert.Single(stub.Requests.Where(url => url.EndsWith(".gif", StringComparison.Ordinal))));
        });
    }

    [Fact]
    public async Task PopoutLoadsTheNextPostsSampleAfterPlaybackRetiresEvenWithoutAPreview()
    {
        using DanbooruStub stub = new();
        DanbooruStubPost gif = stub.Add(new(1003, OriginalVideo: Fixture("booru-finite-loop.gif"), VideoExtension: "gif"));
        DanbooruStubPost still = stub.Add(new(1002, MissingPreview: true));
        stub.Publish("cat", gif.Id, still.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            await Search(view);
            BooruResultRowView row = Assert.Single(view.Model.Search.View.Rows.Where(row => row.Post.PostId == still.PostId));
            Assert.Equal(BooruPreviewState.None, row.Preview);
            Assert.NotNull(row.Post.SampleUrl);

            var (popup, picture) = OpenPopout(view, window, gif.PostId);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await HoldGifBeforeAdoption(picture, release);
                Assert.True(picture.Focus());
                popup.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
                Assert.Equal(still.PostId, popup.CurrentPostId);
                Assert.DoesNotContain(still.SampleUrl, stub.Requests);
            }
            finally { release.TrySetResult(); }

            TextBlock caption = popup.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "BooruViewerCaption");
            await BooruTestSupport.WaitAsync(() => caption.Text?.Contains(Texts.T("booru.gallery.shown.sample"), StringComparison.Ordinal) == true,
                "the sample caption after playback retirement");
            Assert.Contains(Texts.T("booru.ui.post.title", still.PostId), caption.Text);
            Assert.IsType<Bitmap>(picture.GetVisualDescendants().OfType<Image>().Single(image => image.Name == "GalleryImage").Source);
            Assert.Single(stub.Requests.Where(url => url == still.SampleUrl));
        });
    }

    [Fact]
    public async Task PopoutClearsItsPictureWithTheHiddenReasonAfterPlaybackRetires()
    {
        using DanbooruStub stub = new();
        DanbooruStubPost gif = stub.Add(new(1003, Rating: "s", OriginalVideo: Fixture("booru-finite-loop.gif"), VideoExtension: "gif"));
        stub.Publish("cat", gif.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            await Search(view);
            var (popup, picture) = OpenPopout(view, window, gif.PostId);
            List<GalleryDiagnosticNotice> notices = [];
            picture.DiagnosticNotice += notices.Add;
            string hidden = Texts.T("booru.previewPrivacy.hidden");
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await HoldGifBeforeAdoption(picture, release);
                BooruWorkspaceContent content = view.Model.Search.PreviewContent!;
                BooruContentProfileSnapshot before = content.Snapshot;
                BooruContentSettings settings = before.Settings with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
                content.Publish(before with { Settings = settings, Filter = new(before.Revision + 1, settings) });
                Assert.False(picture.IsEffectivelyVisible);
                Assert.DoesNotContain(notices, notice => notice.Message == hidden);
            }
            finally { release.TrySetResult(); }

            await BooruTestSupport.WaitAsync(() => notices.Any(notice => notice.MediaUnavailable && notice.Message == hidden),
                "the hidden reason after playback retirement");
            Assert.True(popup.IsVisible);
            Assert.Null(picture.CurrentEntry);
            Assert.Contains(popup.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == hidden);
        });
    }

    [Fact]
    public async Task ReplacedPopoutCleanupIsAwaitedByGalleryShutdownAndDisposal()
    {
        using DanbooruStub stub = new();
        DanbooruStubPost gif = stub.Add(new(1003, OriginalVideo: Fixture("booru-finite-loop.gif"), VideoExtension: "gif"));
        DanbooruStubPost still = stub.Add(new(1002, MissingPreview: true));
        stub.Publish("cat", gif.Id, still.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            await Search(view);
            var (previous, picture) = OpenPopout(view, window, gif.PostId);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task gallery, shutdown, dispose;
            try
            {
                await HoldGifBeforeAdoption(picture, release);
                var (current, _) = OpenPopout(view, window, still.PostId);
                Assert.False(previous.IsVisible);
                Assert.False(previous.Cleanup.IsCompleted);

                gallery = view.ReleasePlaybackForGalleryAsync();
                await current.Cleanup.WaitAsync(BooruComponentDispatcher.Cancellation);
                shutdown = view.ReleasePlaybackForShutdownAsync();
                dispose = view.DisposeAsync().AsTask();
                ContextGestures.Settle(window);
                Assert.False(gallery.IsCompleted);
                Assert.False(shutdown.IsCompleted);
                Assert.False(dispose.IsCompleted);
            }
            finally { release.TrySetResult(); }

            await Task.WhenAll(gallery, shutdown, dispose).WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(previous.Cleanup.IsCompletedSuccessfully);
        });
    }

    [Fact]
    public async Task PopoutReturnsFocusToThePictureAndSpacePausesPlaybackWhenPrivacyIsDisabled()
    {
        using DanbooruStub stub = new();
        DanbooruStubPost gif = stub.Add(new(1003, OriginalVideo: Fixture("booru-finite-loop.gif"), VideoExtension: "gif"));
        stub.Publish("cat", gif.Id);
        await WithPage(stub, async (view, window) =>
        {
            view.RestoreMediaSidebar(false);
            BooruWorkspaceContent content = view.Model.Search.PreviewContent!;
            content.SetPreviewPrivacy(true);
            await Search(view);
            var (popup, picture) = OpenPopout(view, window, gif.PostId);
            var preview = Assert.Single(popup.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.True(preview.Focus(NavigationMethod.Tab));
            Assert.Same(preview, popup.FocusManager?.GetFocusedElement());

            content.SetPreviewPrivacy(false);
            Assert.False(preview.Focusable);
            Assert.Same(picture, popup.FocusManager?.GetFocusedElement());
            await BooruTestSupport.WaitAsync(() => picture.IsBooruPlaybackReady, "playback after disabling privacy");
            Assert.True(picture.GifEvidence is { UserPaused: false });

            popup.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            popup.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            await BooruTestSupport.WaitAsync(() => picture.GifEvidence is { UserPaused: true }, "Space to pause the focused picture");
        });
    }

    [Fact]
    public async Task SafeOnlyDoesNotStartAnExplicitVideo()
    {
        byte[] webm = Fixture("gallery-playback-vp8.webm");
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, Rating: "e", OriginalVideo: webm, SampleVideo: webm));
        stub.Publish("cat", video.Id);
        await WithPage(stub, async (view, _) =>
        {
            var started = Started(Stage(view));
            await Search(view);
            Assert.False(view.OpenGallery(video.PostId));
            Assert.False(started.Task.IsCompleted);
            Assert.DoesNotContain(video.SampleUrl, stub.Requests);
        }, BooruPostClaimRating.General);
    }

    private static async Task WithPage(DanbooruStub stub, Func<BooruWorkbenchView, Window, Task> test,
        BooruPostClaimRating rating = BooruPostClaimRating.Explicit)
    {
        using TempDirectory profile = new();
        BooruCompositionHostTests.SaveTestConfig(profile.Path, paused: true);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            lease.Admission.CompleteStartup();
            using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
            new BooruContentProfileStore(lease).SaveAdmitted(new(rating, "", []), 0, writer);
        }
        using DanbooruTestBinding binding = new(stub, pluginId: "meowchan.official.danbooru");
        await using DesktopSessionHost host = await BooruCompositionHostTests.StartAsync(profile.Path, stub, () => binding.Binding,
            paused: true, writeConfig: false);
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using BooruPage page = new(host.BooruServices!);
            Window window = new() { Content = page, Width = 1440, Height = 920 };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                await test(page.View, window);
            }
            finally
            {
                window.Close();
                await page.View.DisposeAsync();
            }
        });
    }

    private static async Task Search(BooruWorkbenchView view)
    {
        view.ShowQuery("cat");
        await view.Model.Search.SubmitAsync();
    }

    private static (BooruResultViewerWindow Popup, GalleryViewer Picture) OpenPopout(BooruWorkbenchView view, Window window, string postId)
    {
        Assert.True(view.OpenResultViewer(postId));
        var popup = Assert.Single(window.OwnedWindows.OfType<BooruResultViewerWindow>());
        popup.PlatformImpl!.Activated?.Invoke();
        return (popup, Assert.Single(popup.GetVisualDescendants().OfType<GalleryViewer>()));
    }

    private static Task HoldGifBeforeAdoption(GalleryViewer picture, TaskCompletionSource release)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        picture.BeforeGifAdoptionForTests = _ =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        return entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
    }

    private static TaskCompletionSource<(GalleryVideoPlayer, GalleryEntry)> Started(BooruInlinePlayback surface)
    {
        TaskCompletionSource<(GalleryVideoPlayer, GalleryEntry)> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.StartVideoForTests = (player, entry, _) =>
        {
            started.TrySetResult((player, entry));
            return Task.FromResult(true);
        };
        return started;
    }

    private static BooruInlinePlayback Stage(BooruWorkbenchView view) =>
        Assert.IsType<BooruInlinePlayback>(view.Gallery.PlaybackForTests);

    private static BooruInlinePlayback Details(BooruWorkbenchView view) =>
        Assert.IsType<BooruInlinePlayback>(view.MediaSidebarForTests.PlaybackForTests);

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}
