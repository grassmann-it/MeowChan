using MeowChan.Desktop.Feedback;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPageContentBoundaryTests
{
    [Fact]
    public void CopyOriginalRechecksTheContentRuleBeforeClipboardHandoff() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        session.Config.LibraryToastLevel = ToastLevel.IncludeSuccesses;
        GalleryEntry entry = entries[1];
        Assert.True(session.AllowsLocalMediaThread(entry.Key.Thread));
        string clipboard = "unchanged";
        window.CopyFileForTests = path => { clipboard = path; return Task.CompletedTask; };
        TaskCompletionSource verified = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.BeforeCopyFileForTests = () => { verified.SetResult(); return resume.Task; };
        Task copy = window.ArchivePage.CopyOriginalFileAsync!(entry);
        try
        {
            await verified.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            ProfileLease lease = session.ProfileLeaseForTests;
            SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General);
            Assert.False(session.AllowsLocalMediaThread(entry.Key.Thread));
        }
        finally { resume.TrySetResult(); }
        await copy;
        Assert.Equal("unchanged", clipboard);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<FeedbackToastContent>(),
            toast => toast.Title == Texts.T("media.copyFile.done"));

        window.BeforeCopyFileForTests = null;
        await window.ArchivePage.CopyOriginalFileAsync!(entries[0]);
        Assert.Equal(entries[0].Asset.Path, clipboard);
    });

    [Fact]
    public void InspectorWorkerChecksCurrentRulesEvenWhenTheCatalogIsWarm() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        ResourceId thread = entries[1].Key.Thread;
        BooruContentProfileSnapshot published = session.LocalMediaContent.Snapshot;
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;

        Assert.Equal(BooruPreviewTreatment.Show, await Read());
        Assert.Equal(BooruPreviewTreatment.Show, await Read());
        long written = session.InspectorProfileGeneration;
        await Task.Run(() => SetCeiling(new BooruContentProfileStore(session.ProfileLeaseForTests),
            session.ProfileLeaseForTests, BooruPostClaimRating.General));
        Assert.NotEqual(written, session.InspectorProfileGeneration);
        // Keep the published rules deliberately old, as they can be between the atomic write and notification.
        Assert.Same(published, session.LocalMediaContent.Snapshot);
        Assert.Equal(BooruPreviewTreatment.Hide, await Read());

        Task<BooruPreviewTreatment> Read() => Task.Run(() => session.ReadInspectorBooruTreatment(
            thread, published, privacy: false, deadline));
    });

    [Fact]
    public void LocalBooruPrivacyDismissesVisibleAndPendingMediaHoverBeforeMasking() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path, tileHoverPreview: true);
        await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await BooruTestSupport.WaitAsync(() => FindTarget()?.HasThumbnail == true, "the saved Booru thumbnail");
        MediaLibraryTileView target = Assert.IsType<MediaLibraryTileView>(FindTarget());
        OverlayLayer layer = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(target));
        Assert.Equal(BooruPreviewTreatment.Show, target.CurrentThumbnailTreatment);

        await MoveAsync(0);
        await BooruTestSupport.WaitAsync(() => Overlay() != null, "the admitted Media hover");
        Image borrowed = Assert.Single(Overlay()!.GetVisualDescendants().OfType<Image>());
        Assert.NotNull(borrowed.Source);

        session.LocalMediaContent.SetPreviewPrivacy(true);
        Assert.Equal(BooruPreviewTreatment.Blur, target.CurrentThumbnailTreatment);
        Assert.Null(Overlay());
        Assert.Null(borrowed.Source);

        session.LocalMediaContent.SetPreviewPrivacy(false);
        await BooruTestSupport.WaitAsync(() => target.CurrentThumbnailTreatment == BooruPreviewTreatment.Show && target.HasThumbnail,
            "the unmasked thumbnail before the second hover");
        await MoveAsync(2);
        Assert.Null(Overlay());
        BooruContentProfileSnapshot before = session.LocalMediaContent.Snapshot;
        BooruContentSettings hidden = before.Settings with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        session.LocalMediaContent.Publish(before with { Settings = hidden, Filter = new(before.Revision + 1, hidden) });
        Assert.Equal(BooruPreviewTreatment.Hide, target.CurrentThumbnailTreatment);
        Assert.False(target.HasThumbnail);
        await Task.Delay(TileHoverPreview.DelayMilliseconds + 100, BooruComponentDispatcher.Cancellation);
        Assert.Null(Overlay());
        Assert.Null(borrowed.Source);

        session.LocalMediaContent.Publish(before with { Filter = new(before.Revision + 2, before.Settings) });
        await BooruTestSupport.WaitAsync(() => FindTarget() is { CurrentThumbnailTreatment: BooruPreviewTreatment.Show, HasThumbnail: true },
            "the admitted thumbnail after restoring its policy");
        target = Assert.IsType<MediaLibraryTileView>(FindTarget());
        await MoveAsync(4);
        await BooruTestSupport.WaitAsync(() => Overlay() != null, "the admitted hover before page navigation");
        Image beforeNavigation = Assert.Single(Overlay()!.GetVisualDescendants().OfType<Image>());
        Assert.IsType<MeowChan.Desktop.Controls.WorkspaceNavigationTab>(window.FindControl<Button>("DownloadsNavigationButton")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.IsEffectivelyVisible);
        Assert.Null(Overlay());
        Assert.Null(beforeNavigation.Source);

        Canvas? Overlay() => layer.Children.OfType<Canvas>()
            .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");

        MediaLibraryTileView? FindTarget() => page.GetVisualDescendants().OfType<MediaLibraryTileView>()
            .SingleOrDefault(tile => tile.DataContext is MediaLibraryTileRow { Entry.BooruPostId: "102" });

        async Task MoveAsync(int offset)
        {
            var tileContent = ById<MeowChan.Desktop.Controls.MediaTileView>(target, "MediaLibraryTileContent");
            Control picture = tileContent.PictureSlot;
            Point position = default;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Point center = tileContent.PictureBounds.Center;
                if (picture.TranslatePoint(new Point(center.X + offset, center.Y), window) is not { } point
                    || window.InputHitTest(point) is not Visual hit || !hit.GetSelfAndVisualAncestors().Contains(picture)) return false;
                position = point;
                return true;
            }, "the arranged thumbnail to receive pointer input");
            window.MouseMove(position);
        }
    });

    [Fact]
    public async Task RatingCorrectionRetiresTheGridWhileItsThumbnailIsDecoding()
    {
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Sensitive, BooruPostClaimRating.General);
        BooruComponentDispatcher.Run(ExerciseAsync);

        async Task ExerciseAsync()
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            await using DesktopSessionHost session = CreateSession(temporary.Path);
            await using MainWindow window = await ShowWindowAsync(session);
            MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
            TaskCompletionSource<CancellationToken> decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource discarded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int correctedDecodes = 0;
            page.TileThumbnailDecoder = (tile, token) =>
            {
                if (tile.Entry.BooruPostId != "102") return Task.FromResult<Bitmap?>(null);
                Interlocked.Increment(ref correctedDecodes);
                decoding.TrySetResult(token);
                return release.Task;
            };
            try
            {
                ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await page.BuildTask;
                await page.PresentTask;
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                ListBox grid = ById<ListBox>(page, "MediaGrid");
                Assert.Equal(2, grid.ItemCount);
                CancellationToken decodingToken = await decoding.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                BooruContentProfileStore profile = new(session.ProfileLeaseForTests);
                long revision = profile.Load().Revision;

                CorrectRating(session, "102");
                // The shell posts the catalog notification at Send priority. Let it start the new presentation.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
                await page.PresentTask;
                window.UpdateLayout();

                Assert.True(decodingToken.IsCancellationRequested);
                Assert.Equal("101", Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items)).Entry.BooruPostId);
                Assert.Equal(revision, profile.Load().Revision);
                release.SetResult(new ObservedThumbnail(entries[1].Asset.Path, discarded));
                await discarded.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal(1, Volatile.Read(ref correctedDecodes));
            }
            finally { release.TrySetResult(null); }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThumbnailPublicationWaitsOffDispatcherAndRechecksTheContentBoundary(bool tightenCeiling) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        TaskCompletionSource decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Bitmap?> completeDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource discarded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        page.TileThumbnailDecoder = (tile, _) =>
        {
            if (tile.Entry.BooruPostId != "102") return Task.FromResult<Bitmap?>(null);
            decoding.TrySetResult();
            return completeDecode.Task;
        };
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        await decoding.Task.WaitAsync(deadline);
        MediaLibraryTileView target = Assert.Single(page.GetVisualDescendants().OfType<MediaLibraryTileView>(),
            tile => tile.DataContext is MediaLibraryTileRow { Entry.BooruPostId: "102" });
        var permission = Assert.IsType<Func<MediaLibraryTile, bool, bool?>>(target.ThumbnailAllowed);
        TaskCompletionSource busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.ThumbnailAllowed = (tile, waitForProfile) =>
        {
            bool? allowed = permission(tile, waitForProfile);
            if (!waitForProfile && !allowed.HasValue) busy.TrySetResult();
            return allowed;
        };
        ProfileLease lease = session.ProfileLeaseForTests;
        TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource publication = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var tileContent = Assert.IsType<MeowChan.Desktop.Controls.MediaTileView>(target.Content);
        Action? onAssigned = tileContent.ThumbnailAssigned;
        tileContent.ThumbnailAssigned = () =>
        {
            onAssigned?.Invoke();
            publication.TrySetResult();
        };
        using ManualResetEventSlim unlock = new();
        Task writer = Task.Run(() => lease.RunExclusive(() =>
        {
            acquired.SetResult();
            Assert.True(unlock.Wait(TimeSpan.FromSeconds(10), deadline), "The thumbnail blocked the dispatcher behind the profile lease.");
            if (tightenCeiling) SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General);
            return true;
        }));
        try
        {
            await acquired.Task.WaitAsync(deadline);
            completeDecode.SetResult(new ObservedThumbnail(entries[1].Asset.Path, discarded));
            await busy.Task.WaitAsync(deadline);
            Assert.False(target.HasThumbnail);
            Assert.False(writer.IsCompleted);
        }
        finally
        {
            completeDecode.TrySetResult(null);
            unlock.Set();
            await writer;
        }
        if (tightenCeiling)
        {
            await discarded.Task.WaitAsync(deadline);
            Assert.False(target.HasThumbnail);
            Assert.False(publication.Task.IsCompleted);
        }
        else
        {
            await publication.Task.WaitAsync(deadline);
            Assert.True(target.HasThumbnail);
            Assert.Equal("102", Assert.IsType<MediaLibraryTileRow>(target.DataContext).Entry.BooruPostId);
            Assert.False(discarded.Task.IsCompleted);
        }
    });

    [Fact]
    public void PanelDecodeRechecksTheSavedRatingCeilingBeforeAViewRefresh() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryTileRow general = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.BooruPostId == "101");
        MediaLibraryTileRow explicitRow = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.BooruPostId == "102");
        page.Grid.SelectedItem = general;
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        await BooruTestSupport.WaitAsync(() => page.Panel?.Shown != null, "the panel to show the general picture");

        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
        TaskCompletionSource decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        sidebar.BeforePreviewDecodeForTests = (path, token) =>
        {
            if (path != entries[1].Asset.Path) return Task.CompletedTask;
            decoding.TrySetResult();
            return resume.Task.WaitAsync(token);
        };
        try
        {
            page.Grid.SelectedItem = explicitRow;
            await decoding.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Task pending = page.PanelTask;
            ProfileLease lease = session.ProfileLeaseForTests;
            // Save without publishing the shell event: exercise completion before its later view refresh.
            SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General);
            resume.SetResult();
            await pending.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Same(explicitRow, page.PanelRow);
            Assert.Null(sidebar.Picture.Source);
            Assert.Equal(Texts.T("reader.sidebar.unavailable"), sidebar.StatusText);
        }
        finally { resume.TrySetResult(); }
    });

    [Theory]
    [InlineData("tab")]
    [InlineData("minimized")]
    [InlineData("tray")]
    public void HidingMediaRetiresAnInFlightPanelDecodeAndDefersRefresh(string transition) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ClickNavigation(window, "Media");
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        MediaLibraryTileRow Row(string post) => Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.BooruPostId == post);
        page.Grid.SelectedItem = Row("101");
        await BooruTestSupport.WaitAsync(() => page.Panel?.Shown != null, "the initial Media panel picture");

        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
        TaskCompletionSource<CancellationToken> decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        sidebar.BeforePreviewDecodeForTests = (path, token) =>
        {
            if (path != entries[1].Asset.Path) return Task.CompletedTask;
            decoding.TrySetResult(token);
            return finish.Task; // Simulate a decoder that returns late despite cancellation.
        };
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        try
        {
            page.Grid.SelectedItem = Row("102");
            CancellationToken token = await decoding.Task.WaitAsync(deadline);
            Task pending = page.PanelTask;
            Assert.False(pending.IsCompleted);

            HideMedia(window, transition);
            Assert.True(token.IsCancellationRequested);
            Assert.False(sidebar.Load.Awaiting);
            page.RefreshContentBoundary(localRatingsChanged: true);
            await page.PresentTask.WaitAsync(deadline);
            Assert.Same(pending, page.PanelTask);
            finish.SetResult();
            await pending.WaitAsync(deadline);
            Assert.Null(sidebar.Shown);
            Assert.Null(sidebar.Picture.Source);

            sidebar.BeforePreviewDecodeForTests = null;
            switch (transition)
            {
                case "tab": ClickNavigation(window, "Media"); break;
                case "minimized": window.WindowState = WindowState.Normal; break;
                case "tray": window.Show(); break;
            }
            await page.BuildTask.WaitAsync(deadline);
            await page.PresentTask.WaitAsync(deadline);
            if (transition != "tab") page.Grid.SelectedItem = Row("102"); // Window hiding also drops the grid.
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Entry.BooruPostId == "102" && sidebar.Shown != null,
                "the selected Media picture after returning");
            Assert.NotSame(pending, page.PanelTask);
        }
        finally
        {
            finish.TrySetResult();
            sidebar.BeforePreviewDecodeForTests = null;
        }
    });

    [Theory]
    [InlineData("tab")]
    [InlineData("minimized")]
    [InlineData("tray")]
    public void HidingMediaWithdrawsTheOfferAndCancelsInFlightPanelAutoplay(string transition) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.General, secondIsVideo: true);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        string posters = Path.Combine(temporary.Path, "test-posters");
        Directory.CreateDirectory(posters);
        File.Copy(entries[0].Asset.Path, Path.Combine(posters, entries[1].Asset.Sha256 + ".png"));
        page.PosterCacheDirectory = posters;
        ClickNavigation(window, "Media");
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
        ReaderInlineVideoOptions options = ReaderInlineVideoOptions.Default with { SidebarAutoplay = true };
        page.ConfigurePanel(options, new());
        MediaLibraryTileRow row = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry.BooruPostId == "102");
        page.Grid.SelectedItem = row;
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);

        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.PanelVideo);
        Assert.True(slot.IsOffered);
        TaskCompletionSource<CancellationToken> resolving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<GalleryEntry?> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        // Keep the real offer key and timer, but hold file resolution before any native player is created.
        slot.Offer(page.PanelVideoController, MediaPage.PanelVideoKey(row.Entry), token =>
        {
            resolving.TrySetResult(token);
            return finish.Task;
        }, row.Name);
        try
        {
            CancellationToken token = await resolving.Task.WaitAsync(deadline);
            Task activation = slot.ActivationTask;
            Assert.False(activation.IsCompleted);
            HideMedia(window, transition);
            Assert.True(token.IsCancellationRequested);
            Assert.False(slot.IsOffered);

            page.ConfigurePanel(options, new GalleryFitPreferences(Limit: true));
            Assert.False(slot.IsOffered);
            finish.SetResult(entries[1]);
            await activation.WaitAsync(deadline);
            Assert.Equal(0, page.PanelVideoController.Created);
            Assert.Same(activation, slot.ActivationTask);
            Assert.False(slot.IsLive);
        }
        finally { finish.TrySetResult(null); }
    });

    private static void ClickNavigation(MainWindow window, string name) =>
        Assert.IsType<MeowChan.Desktop.Controls.WorkspaceNavigationTab>(window.FindControl<Button>(name + "NavigationButton"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static void HideMedia(MainWindow window, string transition)
    {
        switch (transition)
        {
            case "tab": ClickNavigation(window, "Downloads"); break;
            case "minimized": window.WindowState = WindowState.Minimized; break;
            case "tray": window.Hide(); break;
        }
    }

    [Fact]
    public void HostQueueChangesRefreshRealizedTilesAndReapplyTheQueueFilter() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Sensitive, BooruPostClaimRating.General);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        await session.LoadTagQueueAsync();
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        await BooruTestSupport.WaitAsync(() => page.QueueChangesApplied > 0, "the initial queue projection");
        await page.PresentTask;
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        ListBox grid = ById<ListBox>(page, "MediaGrid");
        Assert.Equal(2, grid.ItemCount);
        MediaLibraryTileView[] realized = grid.GetVisualDescendants().OfType<MediaLibraryTileView>().ToArray();
        MediaLibraryTileView tile = Assert.Single(realized,
            view => view.DataContext is MediaLibraryTileRow { Entry.BooruPostId: "101" });
        MediaLibraryTileRow row = Assert.IsType<MediaLibraryTileRow>(tile.DataContext);
        TagQueueItem item = Assert.IsType<TagQueueItem>(TagQueueItem.From(entries[0], DateTimeOffset.UnixEpoch));
        MediaLibrarySnapshot snapshot = Assert.IsType<MediaLibrarySnapshot>(page.Snapshot);
        int presentations = page.PresentCount;
        Assert.False(tile.Badges.State.Queued);

        await session.EnqueueTagQueueAsync([item]);
        await BooruTestSupport.WaitAsync(() => tile.Badges.State.Queued, "the host queue change to reach the realized tile");
        Assert.Contains(Texts.T("media.badge.queued"), AutomationProperties.GetName(tile));
        Assert.Equal(realized.Length, page.QueueBadgeRefreshes);
        Assert.Equal(presentations, page.PresentCount);
        Assert.Same(snapshot, page.Snapshot);

        Assert.Null(page.AddFilterTerm(MediaFilterTerm.InQueue()));
        await page.PresentTask;
        Assert.Same(row.Entry, Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items)).Entry);
        await session.RemoveFromTagQueueAsync([item.Key]);
        await BooruTestSupport.WaitAsync(() => grid.ItemCount == 0, "the queue filter to reflect the removal");
        Assert.Same(snapshot, page.Snapshot);
    });

    private sealed class ObservedThumbnail(string path, TaskCompletionSource discarded) : Bitmap(path)
    {
        public override void Dispose()
        {
            base.Dispose();
            discarded.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenOccurrencesAreRevokedWhenTheirPostBecomesHidden(bool unconfirmed) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit,
            unconfirmed ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryTileRow row = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry.BooruPostId == "102");
        page.ShowOccurrences(row.Tile);
        MediaOccurrencesWindow occurrences = Assert.IsType<MediaOccurrencesWindow>(page.OccurrencesWindow);
        occurrences.UpdateLayout();
        StackPanel occurrence = Assert.Single(occurrences.GetVisualDescendants().OfType<StackPanel>(), item => item.Name == "MediaOccurrence");
        Assert.Contains("102", AutomationProperties.GetName(occurrence));
        Assert.Contains("fixture.png", AutomationProperties.GetName(occurrence));
        Assert.Contains(occurrences, window.OwnedWindows);

        ProfileLease lease = session.ProfileLeaseForTests;
        if (unconfirmed)
            new BooruCatalogStore(session.ProfileDirectory, lease).MarkContentUnconfirmed(row.Entry.BooruIdentity!.Value, BooruPostClaimPresence.Rating);
        else
            session.LocalMediaContent.Publish(SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General));

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
        await page.PresentTask;
        Assert.Null(page.OccurrencesWindow);
        Assert.False(occurrences.IsVisible);
        Assert.DoesNotContain(occurrences, window.OwnedWindows);
        Assert.DoesNotContain(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry.BooruPostId == "102");

        page.ShowOccurrences(row.Tile);
        Assert.Null(page.OccurrencesWindow);
    });

    [Fact]
    public void BurstCatalogContentUpdatesCoalesceIntoOneBoundaryRefreshWhilePreservingRatingChanges() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        await SeedPostsAsync(temporary.Path, BooruPostClaimRating.General, BooruPostClaimRating.General);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        Assert.Contains(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry.BooruPostId == "102");

        int runsBefore = window.LocalMediaBoundaryRefreshRunsForTests;
        BooruCatalogStore catalog = new(session.ProfileDirectory, session.ProfileLeaseForTests);
        BooruPostRecord existing = Assert.IsType<BooruPostRecord>(catalog.TryGetPost("danbooru", "102"));
        // Queue a non-rating content publish first, followed by a burst of score/tag updates and a rating escalation.
        session.LocalMediaContent.Publish(session.LocalMediaContent.Snapshot);
        for (int score = 1; score <= 10; score++)
            catalog.UpsertPost(existing.Post with
            {
                Fields = existing.Post.Fields | BooruPostClaimPresence.Score,
                Score = score
            }, DateTimeOffset.UtcNow);
        catalog.UpsertPost(existing.Post with
        {
            Rating = BooruPostClaimRating.Explicit,
            RawRating = "e"
        }, DateTimeOffset.UtcNow);

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
        await page.PresentTask;
        Assert.Equal(runsBefore + 1, window.LocalMediaBoundaryRefreshRunsForTests);
        Assert.DoesNotContain(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry.BooruPostId == "102");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RatingCorrectionAndTheFirstChoiceRetireAnOpeningGallery(bool firstChoice) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, firstChoice ? null : BooruPostClaimRating.Sensitive,
            firstChoice ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        ContentControl host = ById<ContentControl>(window, "GalleryHost");
        TaskCompletionSource<CancellationToken> decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PropertyChanged += (_, change) =>
        {
            if (change.Property != ContentControl.ContentProperty || host.Content is not GalleryViewer viewer) return;
            viewer.DecodeImageAsync = async (entry, fit, token) =>
            {
                decoding.TrySetResult(token);
                await release.Task;
                return await GalleryImageCache.DecodeAsync(entry, fit, CancellationToken.None);
            };
        };
        BooruContentProfileStore profile = new(session.ProfileLeaseForTests);
        if (firstChoice)
        {
            // Without a confirmed content choice, local Booru gallery handoffs fail closed before opening or decoding.
            await window.ArchivePage.OpenFavoritesGallery!(entries, entries[1].EntryKey, () => { });
            Assert.False(host.IsEffectivelyVisible);
            Assert.False(decoding.Task.IsCompleted);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            content.Publish(SetCeiling(profile, session.ProfileLeaseForTests, BooruPostClaimRating.Explicit));
        }
        Task opening = window.ArchivePage.OpenFavoritesGallery!(entries, entries[1].EntryKey, () => { });
        try
        {
            await BooruTestSupport.WaitAsync(() => decoding.Task.IsCompleted, "the first gallery decode to start");
            CancellationToken decodingToken = await decoding.Task;
            Assert.True(host.IsEffectivelyVisible);
            if (firstChoice)
            {
                BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
                BooruContentProfileSnapshot confirmed = SetCeiling(profile, session.ProfileLeaseForTests, BooruPostClaimRating.Sensitive);
                content.Publish(confirmed);
            }
            else
            {
                long revision = profile.Load().Revision;
                CorrectRating(session, "102");
                Assert.Equal(revision, profile.Load().Revision);
            }

            await BooruTestSupport.WaitAsync(() => !host.IsEffectivelyVisible && decodingToken.IsCancellationRequested,
                "the opening gallery to be closed while its decode is still held");
        }
        finally
        {
            release.TrySetResult();
            await opening;
        }
        await window.ArchivePage.OpenFavoritesGallery!(entries, entries[0].EntryKey, () => { });
        GalleryViewer allowed = Assert.IsType<GalleryViewer>(host.Content);
        Assert.Equal(1, allowed.Filmstrip.Count);
        Assert.Equal(entries[0].EntryKey, allowed.Filmstrip.EntryAt(0)!.EntryKey);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedTaggingEntriesUseTheSameGalleryBoundary(bool walk) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        TagQueueItem[] queued = entries.Select(entry => Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch))).ToArray();
        await session.EnqueueTagQueueAsync(walk ? queued.Reverse().ToArray() : queued);
        await session.SaveBooruContentAsync(new(await session.ReadBooruContentForEditAsync(), BooruPostClaimRating.Sensitive, ""));
        ContentControl host = ById<ContentControl>(window, "GalleryHost");

        if (walk) await window.OpenTagQueueGalleryAsync();
        else
        {
            Assert.True(window.ShowTaggingPage());
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            await page.OpenGallery!(queued, 1);
            Assert.False(host.IsEffectivelyVisible);
            await page.OpenGallery!(queued, 0);
        }

        Assert.True(host.IsEffectivelyVisible);
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        Assert.Equal(1, viewer.Filmstrip.Count);
        Assert.Equal(entries[0].EntryKey, viewer.Filmstrip.EntryAt(0)!.EntryKey);
        if (walk) Assert.Equal(queued[0].Key, Assert.Single(Assert.IsType<TaggingWalk>(window.GalleryTagging).Items).Key);
        Assert.Equal(2, session.GetTagQueue()!.Items.Count);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MediaQueueOfferStartsOnlyFromItsOriginalVisit(bool revisit, bool queueBooru) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        string downloads = Path.Combine(temporary.Path, "downloads");
        ResourceId thread = new("4chan", "g", "42");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset("media-a", "original", "a.png", "a.png", BooruUiFixtures.Png(41)),
            new ArchiveCleanupFixtures.Asset("media-b", "original", "b.png", "b.png", BooruUiFixtures.Png(42)));
        await ArchiveCleanupFixtures.RegisterAsync(temporary.Path, downloads, thread);
        if (queueBooru)
            await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        session.Config.LibraryToastLevel = ToastLevel.IncludeSuccesses;
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        Button media = ById<Button>(window, "MediaNavigationButton");
        media.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;

        string group = Assert.Single((await session.CreateTagQueueGroupAsync("Media queue")).Groups).Id;
        MediaLibraryEntry outside = Assert.Single(page.ShownEntries, entry => entry.Thread == thread && entry.Name == "b.png");
        TagQueueItem outsideGroup = Assert.IsType<TagQueueItem>(TagQueueItem.From(outside, DateTimeOffset.UnixEpoch));
        await session.EnqueueTagQueueAsync([outsideGroup]);
        MediaLibraryEntry selected = queueBooru
            ? Assert.Single(page.ShownEntries, entry => entry.BooruPostId == "102")
            : Assert.Single(page.ShownEntries, entry => entry.Thread == thread && entry.Name == "a.png");
        Assert.Equal(MediaLibraryPresence.Present, selected.Presence);
        if (queueBooru) Assert.Equal("fixture.png", selected.LocalSlot);

        string walkLabel = Texts.T("media.queue.walkNow");
        IEnumerable<FeedbackToastContent> Offers() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .Where(toast => toast.ActionButton is { } action && AutomationProperties.GetName(action) == walkLabel);

        TagQueueItem expected = Assert.IsType<TagQueueItem>(TagQueueItem.From(selected, DateTimeOffset.UnixEpoch));
        await page.AddEntriesToQueueInGroupAsync([selected], group);
        TagQueueItem added = Assert.Single(session.GetTagQueue()!.Items, item => item.GroupId == group);
        Assert.Equal(expected.Key, added.Key);
        await BooruTestSupport.WaitAsync(() => Offers().Any(), "the media queue walk offer");
        FeedbackToastContent offer = Assert.Single(Offers());

        // Reopening Media keeps the same page instance, but starts a different visit.
        if (revisit)
        {
            Assert.IsType<MeowChan.Desktop.Controls.WorkspaceNavigationTab>(window.FindControl<Button>("DownloadsNavigationButton"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            media.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            Assert.Same(page, window.MediaPageForTests);
        }

        await offer.RunActionAsync();
        ContentControl gallery = ById<ContentControl>(window, "GalleryHost");
        Assert.Equal(!revisit, gallery.IsEffectivelyVisible);
        if (revisit) Assert.Null(window.GalleryTagging);
        else
        {
            TaggingWalk walk = Assert.IsType<TaggingWalk>(window.GalleryTagging);
            TaggingWalkItem item = Assert.Single(walk.Items);
            Assert.Equal(added.Key, item.Key);
            if (queueBooru)
            {
                GalleryViewer viewer = Assert.IsType<GalleryViewer>(gallery.Content);
                GalleryEntry resolved = Assert.IsType<GalleryEntry>(viewer.Filmstrip.EntryAt(0));
                Assert.Equal(item.Entry, resolved.EntryKey);
                Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(resolved));
            }
        }
        Assert.Equal(2, session.GetTagQueue()!.Count);
    });

    [Theory]
    [InlineData("allowed")]
    [InlineData("ceiling")]
    [InlineData("relinked")]
    public void HeldQueueAddRechecksItsFrozenOccurrenceAfterTheProfileWrite(string change) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        GalleryEntry[] entries = await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ClickNavigation(window, "Media");
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryTileRow other = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.BooruPostId == "101");
        MediaLibraryTileRow selected = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.BooruPostId == "102");
        Assert.Equal(other.Entry.Name, selected.Entry.Name);
        page.Grid.SelectedItem = selected;
        TagQueueItem expected = Assert.IsType<TagQueueItem>(TagQueueItem.From(selected.Entry, DateTimeOffset.UnixEpoch));
        TagQueueSnapshot before = await session.LoadTagQueueAsync();

        ProfileLease lease = session.ProfileLeaseForTests;
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim unlock = new();
        Task writer = Task.Run(() => lease.RunExclusive(() =>
        {
            acquired.SetResult();
            Assert.True(unlock.Wait(TimeSpan.FromSeconds(10), deadline));
            if (change == "ceiling") SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General);
            if (change == "relinked")
                new BooruCatalogStore(session.ProfileDirectory, lease).LinkLocalAsset("danbooru", "102", entries[1].Asset.AssetId, entries[0].Asset.Path);
            return true;
        }));
        Task? add = null;
        try
        {
            await acquired.Task.WaitAsync(deadline);
            add = page.AddSelectionToQueueAsync();
            Assert.False(add.IsCompleted);
            page.Grid.SelectedItem = other;
            Assert.Same(other, page.Grid.SelectedItem);
            Assert.Empty(session.GetTagQueue()!.Items);
        }
        finally
        {
            unlock.Set();
            await writer;
            if (add != null) await add.WaitAsync(deadline);
        }

        var stored = new TagQueueStore(session.ProfileDirectory, lease).Read();
        if (change == "allowed")
            Assert.Equal(expected.Key, Assert.Single(stored.Items).Key);
        else
        {
            Assert.Equal(before.Revision, stored.Revision);
            Assert.Empty(stored.Items);
        }
    });

    [Fact]
    public void FavoritesAndTheirGalleryUseTheConfirmedCeiling() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        new Config
        {
            FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(temporary.Path, "downloads"),
            Language = "en", SaveUrlsOnExit = false, GalleryFilmstripHeight = 96, GallerySlideshowSeconds = 1
        }.SaveConfig(temporary.Path);

        GalleryEntry first;
        GalleryEntry blocked;
        GalleryEntry last;
        using (ProfileLease lease = ProfileLease.Acquire(temporary.Path))
        {
            BooruCatalogStore catalog = new(temporary.Path, lease);
            FavoriteStore favorites = new(temporary.Path, lease);
            first = await SeedFavoriteAsync(temporary.Path, catalog, favorites, "101", BooruPostClaimRating.General, "g");
            blocked = await SeedFavoriteAsync(temporary.Path, catalog, favorites, "102", BooruPostClaimRating.Explicit, "e");
            last = await SeedFavoriteAsync(temporary.Path, catalog, favorites, "103", BooruPostClaimRating.Sensitive, "s");
        }

        await using DesktopSessionHost session = new(temporary.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Width = 1200, Height = 800 };
        window.Show();
        await window.StartupTimingRestoreTask;
        window.PlatformImpl!.Activated?.Invoke();

        // Before a content ceiling is confirmed, local Booru favorites fail closed while the stored records remain intact.
        Assert.Empty(window.ArchivePage.GetFavorites!());
        Assert.Equal(3, session.GetFavorites().Count);
        ProfileLease sessionLease = session.ProfileLeaseForTests;
        SetCeiling(new BooruContentProfileStore(sessionLease), sessionLease, BooruPostClaimRating.Sensitive);
        Assert.Equal(new[] { first.Key.Thread, last.Key.Thread }, window.ArchivePage.GetFavorites!().Select(entry => entry.Key.Thread));
        Assert.Equal(3, session.GetFavorites().Count);

        GalleryEntry[] frozen = [first, blocked, last];
        bool returnedToFavorites = false;
        await window.ArchivePage.OpenFavoritesGallery!(frozen, first.EntryKey, () => returnedToFavorites = true);
        Assert.False(returnedToFavorites);
        window.UpdateLayout();
        ContentControl host = ById<ContentControl>(window, "GalleryHost");
        Assert.True(host.IsEffectivelyVisible);
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        Assert.Equal(2, viewer.Filmstrip.Count);
        Assert.Equal(first.EntryKey, viewer.Filmstrip.EntryAt(0)!.EntryKey);
        Assert.Equal(last.EntryKey, viewer.Filmstrip.EntryAt(1)!.EntryKey);
        viewer.RouteKeyForTests(new KeyEventArgs { Key = Key.Right });
        await BooruTestSupport.WaitAsync(() => viewer.CaptureState().Key == last.Key, "the next visible favorite");
        viewer.RouteKeyForTests(new KeyEventArgs { Key = Key.Left });
        await BooruTestSupport.WaitAsync(() => viewer.CaptureState().Key == first.Key
            && viewer.CanExecutePlaybackAction("gallery.slideshow-toggle"), "the first favorite to be ready for slideshow");
        await viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle");
        await BooruTestSupport.WaitAsync(() => viewer.CaptureState().Key == last.Key, "the slideshow to advance to the next visible favorite");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheActiveBoundaryRunsBeforeThumbnailLoadingAndRaisingItRestoresOnlyKnownMedia(bool unknown) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temporary = new();
            using ProfileLease lease = ProfileLease.Acquire(temporary.Path);
            lease.Admission.CompleteStartup();
            Texts.SetLanguage("de");

            BooruContentProfileStore profile = new(lease);
            SetCeiling(profile, lease, BooruPostClaimRating.Sensitive);
            string path = Path.Combine(temporary.Path, "poster.png");
            byte[] bytes = [7, 1, 5, 2, 6];
            File.WriteAllBytes(path, bytes);
            string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            BooruPostClaim post = new("danbooru", "123", unknown ? BooruPostClaimPresence.None : BooruPostClaimPresence.Rating,
                Rating: unknown ? BooruPostClaimRating.Unknown : BooruPostClaimRating.Explicit, RawRating: unknown ? null : "e");
            MediaAssetReference asset = new(hash, BooruMediaIdentity.MediaIdentifier("123"), "original", "poster.png", path, bytes.Length, hash,
                "https://offline.invalid/poster.png", OriginalFileName: "poster.png", IsCurrent: true);
            BooruCatalogSnapshot catalog = new(1, [new("danbooru", "123", post, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, asset.AssetId, path)], []);
            MediaAssetSnapshot manifest = new(temporary.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
            FavoriteAssetKey key = FavoriteAssetKey.From(BooruMediaIdentity.Thread("123"), asset);
            FavoriteStore favorites = new(temporary.Path, lease);
            MediaRatingStore ratings = new(temporary.Path, lease);
            PrivateTagStore tags = new(temporary.Path, lease);
            FavoriteEntry favorite = new(key, bytes.Length, asset.OriginalFileName);
            favorites.SetFavorite(favorite, true);
            ratings.Set(key, 4);

            int decodes = 0;
            MediaPage page = new(_ => throw new FileNotFoundException("This profile has no archived threads."), (_, _) => Task.FromResult(manifest))
            {
                ReadContentProfile = profile.Load,
                ReadBooruCatalog = () => catalog,
                ReadUserData = () => new MediaLibraryUserData(tags.ReadSnapshot(), favorites.List(), ratings.List()),
                TileThumbnailDecoder = (_, _) =>
                {
                    Interlocked.Increment(ref decodes);
                    return Task.FromResult<Bitmap?>(null);
                }
            };
            Window window = new() { Width = 1200, Height = 800, Content = page };
            try
            {
                window.Show();
                await page.ActivateAsync();
                await page.PresentTask;
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                ListBox grid = ById<ListBox>(page, "MediaGrid");
                Assert.Empty(grid.Items);
                await page.SelectExactEntryAsync(_ => true, "Target hidden by the content boundary", () => true);
                TextBlock navigationNote = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                    note => note.Name == "MediaSelectionNote");
                Assert.True(navigationNote.IsEffectivelyVisible);
                Assert.Equal("Target hidden by the content boundary", navigationNote.Text);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(navigationNote));
                Assert.Equal(0, Volatile.Read(ref decodes));
                TextBlock empty = ById<TextBlock>(page, "MediaEmpty");
                Assert.True(empty.IsEffectivelyVisible);
                Assert.Equal("1 über deiner Inhaltsgrenze", empty.Text);

                MediaLibraryEntry indexed = Assert.Single(page.Snapshot!.Entries);
                MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(indexed));
                tags.DefineAndSetMediaSubjects("keep", [subject]);
                page.RefreshUserData();
                Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
                Assert.Empty(grid.Items);

                SetCeiling(profile, lease, BooruPostClaimRating.Explicit);
                page.RefreshContentBoundary();
                await page.PresentTask;
                window.UpdateLayout();
                if (unknown)
                {
                    Assert.Empty(grid.Items);
                    Assert.Equal(0, Volatile.Read(ref decodes));
                    Assert.Contains("1 über deiner Inhaltsgrenze", ById<TextBlock>(page, "MediaStatus").Text);
                }
                else
                {
                    MediaLibraryTileRow row = Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items));
                    Assert.Same(indexed, row.Entry);
                    MediaLibraryEntryState state = Assert.IsType<MediaLibraryEntryState>(row.State);
                    Assert.Equal(MediaLibraryFlag.Yes, state.Favorite);
                    Assert.Equal(4, state.UserRating);
                    Assert.Equal("keep", Assert.Single(state.MediaTags));
                    await BooruTestSupport.WaitAsync(() => Volatile.Read(ref decodes) > 0, "the visible tile to request its thumbnail");
                    page.ShowSizeOverview();
                    MediaSizeOverviewWindow overview = Assert.IsType<MediaSizeOverviewWindow>(page.SizeOverviewWindow);
                    await BooruTestSupport.WaitAsync(() => overview.Overview?.Totals.Occurrences == 1, "the admitted medium in the overview");
                    Assert.Equal((decimal)bytes.Length, overview.Overview!.Totals.LogicalBytes);
                    ListBox largest = ById<ListBox>(overview, "MediaSizeLargest");
                    Assert.Contains("poster.png", Assert.IsType<string>(Assert.Single(largest.Items)));
                    largest.SelectedIndex = 0;
                    SelectableTextBlock details = ById<SelectableTextBlock>(overview, "MediaSizeDetails");
                    TextBlock totals = ById<TextBlock>(overview, "MediaSizeTotals");
                    Assert.Contains("poster.png", details.Text);

                    SetCeiling(profile, lease, BooruPostClaimRating.Sensitive);
                    page.RefreshContentBoundary();
                    Assert.Null(overview.Overview);
                    Assert.Empty(largest.Items);
                    Assert.Null(details.Text);
                    Assert.Null(totals.Text);
                    await page.PresentTask;
                    await BooruTestSupport.WaitAsync(() => overview.Overview?.Totals.Occurrences == 0, "the restricted overview");
                    Assert.Equal(0m, overview.Overview!.Totals.LogicalBytes);
                    Assert.Empty(largest.Items);
                    page.EndLifetime();
                    Assert.False(overview.IsVisible);
                    Assert.Null(page.SizeOverviewWindow);

                }
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Assert.Equal(favorite, Assert.Single(favorites.List()));
                Assert.Equal(4, Assert.Single(ratings.List()).Value);
                Assert.Equal("keep", Assert.Single(tags.ReadSnapshot().TagsOf(subject)).Name.Display);
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        });

    [Fact]
    public void AlbumOrderSurvivesAnUnrelatedCollectionFilterAndHonorsTheCurrentContentCeiling() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        Assert.Contains("media.toolbar.albums", page.HeaderMoreIds);
        page.Grid.Selection.Select(0);
        window.UpdateLayout();
        Button? AlbumAction() => page.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.Name == "MediaSelectionAddToAlbum");
        await BooruTestSupport.WaitAsync(() => AlbumAction() is { } action
            && (action.IsEffectivelyVisible || page.SelectionMoreIds.Contains("media.selection.album-add")),
            "the album action to be placed in the selection toolbar");
        Button addToAlbum = Assert.IsType<Button>(AlbumAction());
        Assert.True(addToAlbum.IsEffectivelyVisible ^ page.SelectionMoreIds.Contains("media.selection.album-add"));
        MediaLibraryEntry[] ordered = page.ShownEntries.OrderByDescending(entry => entry.BooruPostId, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, ordered.Length);
        SavedMediaAlbum album = new(Guid.NewGuid(), "Fixed", ordered.Select(entry => MediaAlbumMemberKey.Of(entry)!.Value).ToArray());

        MediaCollectionDefinition unrelated = MediaCollectionDefinition.Capture([MediaFilterTerm.Name("no matching png")], ArchiveTagMatch.All);
        page.ApplyCollection(unrelated);
        await page.PresentTask;
        Assert.Empty(page.ShownEntries);
        IReadOnlyList<MediaAlbumResolvedMember> available = await page.ResolveAlbumAsync(album, BooruComponentDispatcher.Cancellation);
        Assert.Equal(new[] { "102", "101" }, available.Select(item => item.Tile?.Entry.BooruPostId));

        ProfileLease lease = session.ProfileLeaseForTests;
        SetCeiling(new BooruContentProfileStore(lease), lease, BooruPostClaimRating.General);
        IReadOnlyList<MediaAlbumResolvedMember> protectedAlbum = await page.ResolveAlbumAsync(album, BooruComponentDispatcher.Cancellation);
        Assert.Equal(album.Members, protectedAlbum.Select(item => item.Key));
        Assert.Null(protectedAlbum[0].Tile);
        Assert.Equal("101", protectedAlbum[1].Tile?.Entry.BooruPostId);
        Assert.Equal("no matching png", page.CurrentFilter().NameContains);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContentBoundaryKeepsOnlyAProvenLocalAlbumDraft(bool mixed) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        await SeedPostsAsync(temporary.Path, BooruPostClaimRating.Explicit, BooruPostClaimRating.Explicit);
        ResourceId thread = new("4chan", "g", "42");
        string downloads = Path.Combine(temporary.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset("local", "original", "local.png", "local.png", BooruUiFixtures.Png(41)));
        await ArchiveCleanupFixtures.RegisterAsync(temporary.Path, downloads, thread);
        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryEntry local = Assert.Single(page.ShownEntries, entry => entry.Name == "local.png");
        MediaLibraryEntry booru = Assert.Single(page.ShownEntries, entry => entry.BooruPostId == "102");
        MediaAlbumMemberKey[] members = mixed
            ? [MediaAlbumMemberKey.Of(local)!.Value, MediaAlbumMemberKey.Of(booru)!.Value]
            : [MediaAlbumMemberKey.Of(local)!.Value];
        MediaAlbumStore store = new(session.ProfileLeaseForTests);
        await store.CreateAsync(await store.ReadAsync(), "Draft", members);

        Button open = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaAlbumsOverflow");
        open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<MediaAlbumsDialog>().Any(dialog => dialog.IsVisible),
            "the album draft");
        MediaAlbumsDialog dialog = window.OwnedWindows.OfType<MediaAlbumsDialog>().Single(item => item.IsVisible);
        ListBox albumMembers = ById<ListBox>(dialog, "MediaAlbumsMembers");
        await BooruTestSupport.WaitAsync(() => albumMembers.ItemCount == members.Length && dialog.HasOnlyLocalDraft == !mixed,
            "the resolved album draft");

        await session.SaveBooruContentAsync(new(await session.ReadBooruContentForEditAsync(), BooruPostClaimRating.Sensitive, ""));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
        if (mixed) await BooruTestSupport.WaitAsync(() => !dialog.IsVisible, "the mixed draft to close");
        else Assert.True(dialog.IsVisible);
    });

    [Fact]
    public void TighteningContentBoundaryKeepsSupersededAudioResultsOutOfTheCache() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        ConfigureWindow(temporary.Path);
        string audioCachePath = Path.Combine(temporary.Path, "cache", MediaAudioCache.FileName);
        string staleKey = MediaAudioMap.KeyOf(new string('a', 64), 1);
        Assert.True(MediaAudioCache.Save(audioCachePath, MediaAudioMap.Empty.With([new(staleKey, MediaAudio.Silent)])));
        string videoPath;
        byte[] videoBytes = [1, 2, 3, 4];
        using (ProfileLease seedLease = ProfileLease.Acquire(temporary.Path))
        {
            seedLease.Admission.CompleteStartup();
            SetCeiling(new BooruContentProfileStore(seedLease), seedLease, BooruPostClaimRating.Explicit);
            BooruCatalogStore catalog = new(temporary.Path, seedLease);
            string directory = Path.Combine(temporary.Path, "downloads", "105");
            Directory.CreateDirectory(directory);
            const string name = "clip.mp4";
            videoPath = Path.Combine(directory, name);
            await File.WriteAllBytesAsync(videoPath, videoBytes);
            var item = new
            {
                MediaIdentifier = BooruMediaIdentity.MediaIdentifier("105"), Variant = "original", SourceUrl = "https://offline.invalid/105",
                FileName = name, OriginalFileName = name, Length = videoBytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(videoBytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(videoBytes))
            };
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
                JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
            MediaAssetReference asset = Assert.Single(manifest.GetPage());
            catalog.UpsertPost(new BooruPostClaim("danbooru", "105", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"), DateTimeOffset.UnixEpoch);
            catalog.LinkLocalAsset("danbooru", "105", asset.AssetId, videoPath);
        }

        await using DesktopSessionHost session = CreateSession(temporary.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        TaskCompletionSource<MediaAudioMap> probed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan deadline = TimeSpan.FromSeconds(10);
        page.AudioScanProgressForTests = (map, progress) =>
        {
            if (progress.Done > 0 && probed.TrySetResult(map))
                release.Task.WaitAsync(deadline).GetAwaiter().GetResult();
        };
        Task? firstScan = null;
        try
        {
            ById<Button>(window, "MediaNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.BuildTask;
            firstScan = page.AudioScanTask;
            MediaAudioMap oldResult = await probed.Task.WaitAsync(deadline);
            MediaLibrarySnapshot snapshot = Assert.IsType<MediaLibrarySnapshot>(page.Snapshot);
            Assert.True(snapshot.Complete);
            MediaLibraryEntry video = Assert.Single(snapshot.Entries, entry => entry.BooruPostId == "105");
            string videoKey = Assert.IsType<string>(MediaAudioMap.KeyOf(video));
            Assert.True(oldResult.WasProbed(videoKey));
            Assert.False(firstScan.IsCompleted);
            Assert.True(Assert.IsType<MediaAudioMap>(MediaAudioCache.Load(audioCachePath)).WasProbed(staleKey));

            // The old worker already has a result. Let the replacement persist its cleanup before the old worker resumes.
            await session.SaveBooruContentAsync(new(await session.ReadBooruContentForEditAsync(), BooruPostClaimRating.General, ""));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
            page.RefreshContentBoundary();
            Task replacementScan = page.AudioScanTask;
            Assert.NotSame(firstScan, replacementScan);
            await replacementScan.WaitAsync(deadline);
            Assert.Empty(Assert.IsType<MediaAudioMap>(MediaAudioCache.Load(audioCachePath)).Entries);
            release.TrySetResult();

            await firstScan.WaitAsync(deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(page.AudioResults.WasProbed(videoKey));
            Assert.Empty(Assert.IsType<MediaAudioMap>(MediaAudioCache.Load(audioCachePath)).Entries);

            // Re-admitting Explicit media restarts probing and records the now-allowed video.
            await session.SaveBooruContentAsync(new(await session.ReadBooruContentForEditAsync(), BooruPostClaimRating.Explicit, ""));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Normal);
            page.RefreshContentBoundary();
            await page.AudioScanTask.WaitAsync(deadline);
            await BooruTestSupport.WaitAsync(() => page.AudioResults.WasProbed(videoKey), "re-admitted Booru video audio probe");
            Assert.True(Assert.IsType<MediaAudioMap>(MediaAudioCache.Load(audioCachePath)).WasProbed(videoKey));
        }
        finally
        {
            release.TrySetResult();
            page.AudioScanProgressForTests = null;
            if (firstScan != null) await firstScan.WaitAsync(deadline);
        }
    });

    [Fact]
    public void RenderSourceOptionsEvaluatesContentBoundaryOnceForSourcesAndBoards() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory temporary = new();
        using ProfileLease lease = ProfileLease.Acquire(temporary.Path);
        lease.Admission.CompleteStartup();
        BooruContentProfileStore profile = new(lease);
        SetCeiling(profile, lease, BooruPostClaimRating.General);

        string allowedDir = Path.Combine(temporary.Path, "allowed");
        string withheldDir = Path.Combine(temporary.Path, "withheld");
        Directory.CreateDirectory(allowedDir);
        Directory.CreateDirectory(withheldDir);
        string allowedPath = Path.Combine(allowedDir, "allowed.png");
        string withheldPath = Path.Combine(withheldDir, "withheld.png");
        byte[] allowedBytes = [1, 2, 3, 4];
        byte[] withheldBytes = [5, 6, 7, 8];
        await File.WriteAllBytesAsync(allowedPath, allowedBytes);
        await File.WriteAllBytesAsync(withheldPath, withheldBytes);
        string allowedHash = Convert.ToHexStringLower(SHA256.HashData(allowedBytes));
        string withheldHash = Convert.ToHexStringLower(SHA256.HashData(withheldBytes));

        BooruPostKey allowedKey = BooruPostKey.FromLegacy("danbooru", "101");
        BooruPostKey withheldKey = BooruPostKey.FromLegacy("gelbooru", "102");
        MediaAssetReference allowedAsset = new(allowedHash, BooruMediaKey.Original(allowedKey).StorageId, "original",
            "allowed.png", allowedPath, allowedBytes.Length, allowedHash, "https://offline.invalid/101.png",
            OriginalFileName: "allowed.png", IsCurrent: true);
        MediaAssetReference withheldAsset = new(withheldHash, BooruMediaKey.Original(withheldKey).StorageId, "original",
            "withheld.png", withheldPath, withheldBytes.Length, withheldHash, "https://offline.invalid/102.png",
            OriginalFileName: "withheld.png", IsCurrent: true);
        MediaAssetSnapshot allowedManifest = new(allowedDir, MediaManifestStatus.Available, 1, "fixture-allowed", [allowedAsset]);
        MediaAssetSnapshot withheldManifest = new(withheldDir, MediaManifestStatus.Available, 1, "fixture-withheld", [withheldAsset]);

        BooruCatalogSnapshot catalog = new(1,
        [
            new("danbooru", "101", new BooruPostClaim("danbooru", "101", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.General, RawRating: "g"),
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, allowedAsset.AssetId, allowedPath),
            new("gelbooru", "102", new BooruPostClaim("gelbooru", "102", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, withheldAsset.AssetId, withheldPath)
        ], []);

        int uiThreadId = Environment.CurrentManagedThreadId;
        bool measuring = false;
        int uiCatalogReads = 0;
        MediaPage page = new(
            _ => throw new FileNotFoundException("This profile has no archived threads."),
            (directory, _) => Task.FromResult(
                string.Equals(Path.GetFullPath(directory), Path.GetFullPath(allowedDir), StringComparison.OrdinalIgnoreCase)
                    ? allowedManifest : withheldManifest))
        {
            ReadContentProfile = profile.Load,
            ReadBooruCatalog = () =>
            {
                if (measuring && Environment.CurrentManagedThreadId == uiThreadId) uiCatalogReads++;
                return catalog;
            },
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        Window window = new() { Width = 1200, Height = 800, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync();
            await page.PresentTask;
            window.UpdateLayout();

            Assert.Equal(2, page.Snapshot!.Entries.Count);
            ComboBox sourceFilter = Assert.IsType<ComboBox>(typeof(MediaPage).GetField("_sourceFilter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            ComboBox boardFilter = Assert.IsType<ComboBox>(typeof(MediaPage).GetField("_boardFilter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            MethodInfo renderSources = typeof(MediaPage).GetMethod("RenderSourceOptions", BindingFlags.Instance | BindingFlags.NonPublic)!;

            uiCatalogReads = 0;
            measuring = true;
            try { renderSources.Invoke(page, null); }
            finally { measuring = false; }
            Assert.Equal(0, uiCatalogReads);
            Assert.Equal(5, sourceFilter.ItemCount);
            Assert.Equal(2, boardFilter.ItemCount);
            Assert.DoesNotContain(sourceFilter.Items.Cast<object>().Select(item => item.ToString()), label => label == "gelbooru");

            SetCeiling(profile, lease, BooruPostClaimRating.Explicit);
            page.RefreshContentBoundary();
            await page.PresentTask;
            window.UpdateLayout();

            uiCatalogReads = 0;
            measuring = true;
            try { renderSources.Invoke(page, null); }
            finally { measuring = false; }
            Assert.Equal(0, uiCatalogReads);
            Assert.Equal(6, sourceFilter.ItemCount);
            Assert.Equal(3, boardFilter.ItemCount);
            Assert.Contains(sourceFilter.Items.Cast<object>().Select(item => item.ToString()), label => label == "gelbooru");
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    private static T ById<T>(Visual view, string id) where T : Control =>
        Assert.Single(view.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void ConfigureWindow(string path, bool tileHoverPreview = false) => new Config
    {
        FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(path, "downloads"),
        Language = "en", SaveUrlsOnExit = false, GalleryFilmstripHeight = 96, Animations = "Off", TileHoverPreview = tileHoverPreview
    }.SaveConfig(path);

    private static DesktopSessionHost CreateSession(string path) => new(path, [],
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));

    private static async Task<MainWindow> ShowWindowAsync(DesktopSessionHost session)
    {
        MainWindow window = new(session) { Width = 1200, Height = 800 };
        window.Show();
        await window.StartupTimingRestoreTask;
        window.PlatformImpl!.Activated?.Invoke();
        return window;
    }

    private static async Task<GalleryEntry[]> SeedPostsAsync(string path, BooruPostClaimRating? ceiling, BooruPostClaimRating secondRating, bool secondIsVideo = false)
    {
        using ProfileLease lease = ProfileLease.Acquire(path);
        lease.Admission.CompleteStartup();
        if (ceiling is { } maximum) SetCeiling(new BooruContentProfileStore(lease), lease, maximum);
        BooruCatalogStore catalog = new(path, lease);
        FavoriteStore favorites = new(path, lease);
        GalleryEntry first = await SeedFavoriteAsync(path, catalog, favorites, "101", BooruPostClaimRating.General, "g");
        GalleryEntry second = await SeedFavoriteAsync(path, catalog, favorites, "102", secondRating,
            secondRating == BooruPostClaimRating.General ? "g" : "e", secondIsVideo);
        return [first, second];
    }

    private static void CorrectRating(DesktopSessionHost session, string id) =>
        new BooruCatalogStore(session.ProfileDirectory, session.ProfileLeaseForTests).UpsertPost(
            new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
            DateTimeOffset.UnixEpoch.AddDays(1));

    private static async Task<GalleryEntry> SeedFavoriteAsync(string profile, BooruCatalogStore catalog, FavoriteStore favorites,
        string id, BooruPostClaimRating rating, string raw, bool video = false)
    {
        string directory = Path.Combine(profile, "downloads", id);
        Directory.CreateDirectory(directory);
        string name = video ? "fixture.mp4" : "fixture.png";
        string path = Path.Combine(directory, name);
        byte[] bytes = video ? [] : Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
        // A previous profile's thumbnail must not bypass this fixture's held decoder.
        bytes = [.. bytes, .. Guid.NewGuid().ToByteArray()];
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = "https://offline.invalid/" + id,
            FileName = name, OriginalFileName = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw), DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        ResourceId thread = BooruMediaIdentity.Thread(id);
        favorites.SetFavorite(new FavoriteEntry(FavoriteAssetKey.From(thread, asset), bytes.Length, name), true);
        return new GalleryEntry(new GalleryAssetKey(thread, directory, asset.AssetId), manifest, asset, null, null, false, true);
    }

    private static BooruContentProfileSnapshot SetCeiling(BooruContentProfileStore store, ProfileLease lease, BooruPostClaimRating ceiling)
    {
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        return store.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), store.Load().Revision, writer);
    }
}
