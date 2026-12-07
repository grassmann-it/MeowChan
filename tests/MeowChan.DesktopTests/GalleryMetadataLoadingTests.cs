using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryMetadataLoadingTests
{
    [Fact]
    public void SwitchingToASlowReadKeepsThePostPanelFreeOfUnavailableNotices()
    {
        WithViewer(async (window, viewer, entries, read) =>
        {
            GalleryEntry first = entries[0], stale = entries[1], slow = entries[2];
            TaskCompletionSource staleStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource staleCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource slowStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            read.Handler = async (entry, token) =>
            {
                Assert.False(Dispatcher.UIThread.CheckAccess());
                if (entry == stale)
                {
                    staleStarted.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        staleCancelled.TrySetResult();
                        throw;
                    }
                }
                if (entry == slow)
                {
                    slowStarted.TrySetResult();
                    await Task.Delay(300, token);
                }
                return new(entry == first ? 2 : 4, null, true, [entry.Asset.AssetId], null, null, true);
            };

            await Show(first);
            await viewer.MediaDetailsTask;
            window.UpdateLayout();
            Assert.Equal(2, viewer.PostDecisionRow?.View.Rating);
            MediaPanelSections post = Assert.Single(viewer.SidePanel.GetVisualDescendants().OfType<MediaPanelSections>());
            double priorHeight = post.Bounds.Height;

            await Show(stale);
            await staleStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            AssertNoUnavailable(viewer);
            await Show(slow);
            await slowStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            await staleCancelled.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.UpdateLayout();
            Assert.Equal(priorHeight, post.Bounds.Height, 0.5);

            Task loading = viewer.MediaDetailsTask;
            do
            {
                AssertNoUnavailable(viewer);
                await Task.WhenAny(loading, Task.Delay(15, BooruComponentDispatcher.Cancellation));
            } while (!loading.IsCompleted);
            await loading;
            AssertNoUnavailable(viewer);
            Assert.Equal(4, viewer.PostDecisionRow?.View.Rating);

            async Task Show(GalleryEntry entry)
            {
                Task showing = viewer.ShowAsync(entry, BooruComponentDispatcher.Cancellation);
                AssertNoUnavailable(viewer);
                await showing;
                viewer.SetFavorite(false);
            }
        });
    }

    [Fact]
    public void AReadErrorPublishesTheNoticeAfterTheConfiguredDelay()
    {
        WithViewer(async (window, viewer, entries, read) =>
        {
            TaskCompletionSource<long> failing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            read.Handler = (_, _) =>
            {
                failing.TrySetResult(Stopwatch.GetTimestamp());
                throw new IOException("test metadata read failure");
            };

            await viewer.ShowAsync(entries[0], BooruComponentDispatcher.Cancellation);
            long failedAt = await failing.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            AssertNoUnavailable(viewer);
            await viewer.MediaDetailsTask;
            window.UpdateLayout();

            Assert.True(Stopwatch.GetElapsedTime(failedAt).TotalMilliseconds >= viewer.MediaUnavailableDelayMs);
            Assert.Contains(VisiblePanelText(viewer), text => text == Texts.T("gallery.decision.status.unavailable"));
            Assert.Contains(VisiblePanelText(viewer), text => text == Texts.T("tags.unavailable"));
        });
    }

    private static void AssertNoUnavailable(GalleryViewer viewer)
    {
        Assert.DoesNotContain(VisiblePanelText(viewer), text =>
            text == Texts.T("gallery.decision.status.unavailable") || text == Texts.T("tags.unavailable"));
    }

    private static IEnumerable<string?> VisiblePanelText(GalleryViewer viewer) =>
        viewer.SidePanel.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Opacity > 0 && text.GetVisualAncestors().All(parent => parent.Opacity > 0))
            .Select(text => text.Text);

    private sealed class MetadataReader
    {
        internal Func<GalleryEntry, CancellationToken, Task<GalleryMediaDetails>> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("The test must supply a metadata reader.");
    }

    private static void WithViewer(Func<Window, GalleryViewer, IReadOnlyList<GalleryEntry>, MetadataReader, Task> test) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            var owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            MetadataReader reader = new();
            GalleryViewer viewer = new()
            {
                DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                    (new RenderTargetBitmap(new PixelSize(64, 64)), new(64, 64, "PNG", false))),
                ReadMediaDetails = (entry, token) => reader.Handler(entry, token)
            };
            Window window = new() { Width = 1200, Height = 900, Content = viewer, Classes = { "motion-off" } };
            try
            {
                window.Show();
                viewer.SetInteractionAvailable(true);
                viewer.Configure(true, false, false, true, 0);
                await test(window, viewer, owner.Entries, reader);
            }
            finally
            {
                await viewer.StopAsync();
                window.Close();
            }
        });
}
