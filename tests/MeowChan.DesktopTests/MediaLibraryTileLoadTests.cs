using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

/// <summary>
/// Off-UI thumbnail gate wait, early cancellation retirement, pending-load lifetime and bitmap release invariants for
/// <see cref="MediaLibraryTileView"/>.
/// </summary>
[Collection("Avalonia global state")]
public sealed class MediaLibraryTileLoadTests
{
    [Fact]
    public void CancelledThumbnailLoadRetiresOffUiWithoutPostingAndReleasesLateBitmapOnce() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        TaskCompletionSource<bool> cancelledOnUi = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> enteredCancelable = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> enteredLate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Bitmap?> lateResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int releases = 0;

        MediaLibraryTileView view = new()
        {
            Width = 180,
            Height = 200,
            ThumbnailLoader = async (_, token) =>
            {
                token.Register(() => cancelledOnUi.TrySetResult(Dispatcher.UIThread.CheckAccess()));
                enteredCancelable.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            },
            ThumbnailRelease = bitmap =>
            {
                Interlocked.Increment(ref releases);
                bitmap.Dispose();
            },
            DataContext = CreateRow(1)
        };
        ContentControl host = new() { Content = view };
        Window window = new() { Width = 400, Height = 320, Content = host, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return enteredCancelable.Task.IsCompleted;
            }, "cancelable thumbnail decode to start");
            Assert.Equal(pendingBefore + 1, MediaLibraryTileView.PendingThumbnailLoads);

            long cancelledBefore = MediaLibraryTileView.CancelledThumbnailLoads;
            long completedBefore = MediaLibraryTileView.CompletedThumbnailLoads;
            long cancelledPostsBefore = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts;
            long completedPostsBefore = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts;

            host.IsVisible = false;
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "cancelled thumbnail load to retire off the UI thread");
            Assert.False(BooruComponentDispatcher.Wait(cancelledOnUi.Task));

            Assert.Equal(cancelledBefore + 1, MediaLibraryTileView.CancelledThumbnailLoads);
            Assert.Equal(completedBefore, MediaLibraryTileView.CompletedThumbnailLoads);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);
            Assert.Equal(completedPostsBefore, MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts);
            Assert.False(view.HasThumbnail);
            Assert.False(view.LoadingSkeleton.IsLoading);

            // Second case: decoder ignores cancellation and resolves with a bitmap after Reset() already cancelled the request.
            view.ThumbnailLoader = async (_, _) =>
            {
                enteredLate.TrySetResult(true);
                return await lateResult.Task;
            };
            view.DataContext = CreateRow(2);
            host.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return enteredLate.Task.IsCompleted;
            }, "late thumbnail decode to enter loader");

            cancelledBefore = MediaLibraryTileView.CancelledThumbnailLoads;
            completedBefore = MediaLibraryTileView.CompletedThumbnailLoads;
            cancelledPostsBefore = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts;
            completedPostsBefore = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts;

            host.IsVisible = false;
            Assert.Equal(pendingBefore + 1, MediaLibraryTileView.PendingThumbnailLoads);
            lateResult.SetResult(MakeBitmap(32, 32));
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "late cancelled thumbnail load to retire off the UI thread");

            Assert.Equal(1, Volatile.Read(ref releases));
            Assert.Equal(cancelledBefore + 1, MediaLibraryTileView.CancelledThumbnailLoads);
            Assert.Equal(completedBefore, MediaLibraryTileView.CompletedThumbnailLoads);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);
            Assert.Equal(completedPostsBefore, MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts);
            Assert.False(view.HasThumbnail);
        }
        finally
        {
            lateResult.TrySetResult(null);
            window.Close();
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "cancelled thumbnail load test cleanup");
        }
    });

    private static TextBlock PreviewStatus(MediaLibraryTileView view) =>
        view.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "MediaTilePreviewStatus");

    [Fact]
    public void PendingThumbnailLoadsStaysPositiveUntilUiDeliveryCompletesAndCountsSuccessSeparately() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Bitmap?> decode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int releases = 0;

        MediaLibraryTileView view = new()
        {
            Width = 180,
            Height = 200,
            ThumbnailLoader = async (_, _) =>
            {
                entered.TrySetResult(true);
                return await decode.Task;
            },
            ThumbnailRelease = bitmap =>
            {
                Interlocked.Increment(ref releases);
                bitmap.Dispose();
            },
            DataContext = CreateRow(10)
        };
        Window window = new() { Width = 400, Height = 320, Content = view, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return entered.Task.IsCompleted;
            }, "thumbnail decode to enter loader");

            long cancelledBefore = MediaLibraryTileView.CancelledThumbnailLoads;
            long completedBefore = MediaLibraryTileView.CompletedThumbnailLoads;
            long cancelledPostsBefore = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts;
            long completedPostsBefore = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts;

            decode.SetResult(MakeBitmap(32, 32));

            // Wait for the background worker to finish and post to Dispatcher.UIThread WITHOUT pumping UI jobs yet.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts == completedPostsBefore)
            {
                Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for completed thumbnail load to post to UI.");
                Thread.Sleep(2);
            }

            // Before the UI handoff executes, PendingThumbnailLoads must remain positive (MediaPage.Audio waits on it).
            Assert.Equal(pendingBefore + 1, MediaLibraryTileView.PendingThumbnailLoads);
            Assert.False(view.HasThumbnail);
            Assert.Equal(completedBefore + 1, MediaLibraryTileView.CompletedThumbnailLoads);
            Assert.Equal(completedPostsBefore + 1, MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts);
            Assert.Equal(cancelledBefore, MediaLibraryTileView.CancelledThumbnailLoads);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);

            BooruComponentDispatcher.WaitUntil(() => view.HasThumbnail, "decoded thumbnail to be presented on UI thread");
            Assert.Equal(pendingBefore, MediaLibraryTileView.PendingThumbnailLoads);
            Assert.False(view.LoadingSkeleton.IsLoading);
            Assert.Equal(0, Volatile.Read(ref releases));
            Assert.False(PreviewStatus(view).IsVisible);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);
        }
        finally
        {
            decode.TrySetResult(null);
            window.Close();
            Dispatcher.UIThread.RunJobs();
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "pending loads cleanup");
        }
        Assert.Equal(1, Volatile.Read(ref releases));
    });

    [Fact]
    public void BudgetRejectedThumbnailIsReleasedExactlyOnce() => BooruComponentDispatcher.Run(() =>
    {
        string savedLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config.MediaDecoderOptions savedLimits = Config.MediaDecoderOptions.Current;
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        int releases = 0;
        WriteableBitmap? filler = null;
        bool fillerShown = false;
        Window? window = null;
        try
        {
            Config.MediaDecoderOptions.Configure(savedLimits with { ActivePreviewMiB = Config.ActivePreviewMiBMinimum });
            long budgetBytes = Config.ActivePreviewMiBMinimum * 1048576L;
            long remainingBytes = budgetBytes - PreviewPixelBudget.Shared.PreviewBytes;
            // Reserve almost the entire active preview budget so a 64x64 (16 KiB) decoded thumbnail is rejected by TryShow.
            if (remainingBytes > 8192)
            {
                int fillerHeight = (int)Math.Max(1, (remainingBytes - 4096) / (1024L * 4L));
                filler = MakeBitmap(1024, fillerHeight);
                fillerShown = PreviewPixelBudget.Shared.TryShow(filler, PreviewOwner.BooruGrid);
                Assert.True(fillerShown);
            }

            MediaLibraryTileView view = new()
            {
                Width = 180,
                Height = 200,
                ThumbnailLoader = (_, _) => Task.FromResult<Bitmap?>(MakeBitmap(64, 64)),
                ThumbnailRelease = bitmap =>
                {
                    Interlocked.Increment(ref releases);
                    bitmap.Dispose();
                },
                DataContext = CreateRow(20)
            };
            window = new Window { Width = 400, Height = 320, Content = view, ShowInTaskbar = false };
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return Volatile.Read(ref releases) > 0 && MediaLibraryTileView.PendingThumbnailLoads == pendingBefore;
            }, "budget-rejected thumbnail to release and settle");

            Assert.Equal(1, Volatile.Read(ref releases));
            Assert.False(view.HasThumbnail);
            Assert.False(view.LoadingSkeleton.IsLoading);
            Assert.True(PreviewStatus(view).IsEffectivelyVisible);
            Assert.Equal(Texts.T("archive.previewUnavailable"), PreviewStatus(view).Text);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.MediaGrid).Leases);
        }
        finally
        {
            window?.Close();
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "budget-rejected test cleanup");
            if (fillerShown && filler != null) PreviewPixelBudget.Shared.Withdraw(filler, PreviewOwner.BooruGrid);
            filler?.Dispose();
            Config.MediaDecoderOptions.Configure(savedLimits);
            Texts.SetLanguage(savedLanguage);
        }
    });

    [Fact]
    public void SharedThumbnailGateLimitsConcurrentDecodesToFourAcrossWindows() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        long cancelledBefore = MediaLibraryTileView.CancelledThumbnailLoads;
        long completedBefore = MediaLibraryTileView.CompletedThumbnailLoads;
        long cancelledPostsBefore = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts;
        long completedPostsBefore = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts;

        int active = 0, peak = 0, entered = 0;
        ConcurrentDictionary<string, byte> started = new(StringComparer.Ordinal);
        TaskCompletionSource<bool> releaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<Bitmap?> ControlledLoader(MediaLibraryTile tile, CancellationToken token)
        {
            started.TryAdd(tile.Entry.AssetId!, 0);
            int current = Interlocked.Increment(ref active);
            Interlocked.Increment(ref entered);
            int seen;
            while (current > (seen = Volatile.Read(ref peak))
                && Interlocked.CompareExchange(ref peak, current, seen) != seen) { }
            try
            {
                await releaseGate.Task.WaitAsync(token);
                return null;
            }
            finally { Interlocked.Decrement(ref active); }
        }

        MediaLibraryTileView[] tiles = Enumerable.Range(0, 6).Select(index => new MediaLibraryTileView
        {
            Width = 140,
            Height = 160,
            ThumbnailLoader = ControlledLoader,
            DataContext = CreateRow(100 + index)
        }).ToArray();

        Window windowA = new()
        {
            Width = 600,
            Height = 300,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { tiles[0], tiles[1], tiles[2] } },
            ShowInTaskbar = false
        };
        Window windowB = new()
        {
            Width = 600,
            Height = 300,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { tiles[3], tiles[4], tiles[5] } },
            ShowInTaskbar = false
        };
        try
        {
            windowA.Show();
            windowB.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                windowA.UpdateLayout();
                windowB.UpdateLayout();
                return Volatile.Read(ref entered) == 4 && MediaLibraryTileView.PendingThumbnailLoads == pendingBefore + 6;
            }, "four concurrent decodes across two windows with two queued on the shared gate");

            // Give the thread pool a moment to confirm the fifth and sixth loads stay blocked behind the 4-slot gate.
            DateTime settle = DateTime.UtcNow + TimeSpan.FromMilliseconds(60);
            while (DateTime.UtcNow < settle)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert.Equal(4, Volatile.Read(ref active));
            Assert.Equal(4, Volatile.Read(ref peak));
            Assert.Equal(4, Volatile.Read(ref entered));

            // Cancel one queued tile while all four slots remain held: it must retire off-UI with zero UI posts.
            MediaLibraryTileView queued = tiles.First(tile => !started.ContainsKey(((MediaLibraryTileRow)tile.DataContext!).Entry.AssetId!));
            queued.DataContext = null;
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore + 5,
                "queued tile to cancel while waiting on the shared gate");
            Assert.Equal(cancelledBefore + 1, MediaLibraryTileView.CancelledThumbnailLoads);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);
            Assert.Equal(4, Volatile.Read(ref active));
            Assert.Equal(4, Volatile.Read(ref peak));

            // Release the four running slots so the remaining five loads complete normally.
            releaseGate.SetResult(true);
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "remaining five loads to finish across both windows");

            Assert.Equal(5, Volatile.Read(ref entered));
            Assert.Equal(4, Volatile.Read(ref peak));
            Assert.Equal(0, Volatile.Read(ref active));
            Assert.Equal(completedBefore + 5, MediaLibraryTileView.CompletedThumbnailLoads);
            Assert.Equal(completedPostsBefore + 5, MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts);
            Assert.Equal(cancelledBefore + 1, MediaLibraryTileView.CancelledThumbnailLoads);
            Assert.Equal(cancelledPostsBefore, MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts);
        }
        finally
        {
            releaseGate.TrySetResult(true);
            windowA.Close();
            windowB.Close();
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads == pendingBefore,
                "shared gate test cleanup");
        }
    });

    private static MediaLibraryTileRow CreateRow(int index)
    {
        string id = index.ToString(CultureInfo.InvariantCulture);
        MediaLibraryEntry entry = new(new ResourceId("offline", "media", "100"), "Load fixture", 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "100", 0, null, index, null,
            null, id, null, 1024, id, "original", $"media-{id}.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false);
        return new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), index);
    }

    private static WriteableBitmap MakeBitmap(int width, int height) =>
        new(new PixelSize(width, height), new Vector(96, 96));
}
