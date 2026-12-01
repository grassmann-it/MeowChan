using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;
using static MeowChan.DesktopSmoke.PerfBMeasurement;

namespace MeowChan.DesktopSmoke;

internal static class PerfBPreviewProbe
{
    private const int Targets = 20;

    internal static async Task RunAsync(MainWindow owner)
    {
        // Encode outside the phases. The thumbnail worker sees the same bounded input in every process.
        byte[] bytes;
        using (SKBitmap source = new(1600, 2400))
        {
            source.Erase(SKColors.SteelBlue);
            using SKImage image = SKImage.FromBitmap(source);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            bytes = encoded.ToArray();
        }

        await RunViewAsync(BooruResultView.Grid);
        await RunViewAsync(BooruResultView.Gallery);
        await PerfBMeasurement.RunAsync("preview-cancelled-codec-result", () => CheckDiscardAsync(bytes));

        async Task RunViewAsync(BooruResultView view)
        {
            BooruPostView[] posts = Enumerable.Range(8001, Targets)
                .Select(id => BooruUiFixtures.Post(id.ToString(CultureInfo.InvariantCulture))).ToArray();
            StaggeredPreviews previews = new(posts, bytes);
            BooruUiHarness harness = new(previews);
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, posts)));
            using BooruPage page = new(harness.Services);
            Window window = new() { Content = page, Width = 1400, Height = 1050 };
            window.Show(owner);
            try
            {
                await page.ActivateAsync();
                page.View.SetResultView(view, save: false);
                page.View.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await Program.WaitUntilAsync(() => page.Model.Search.View.Rows.Length == Targets);
                await SmokeDispatcher.SettleAsync();
                Require(page.Model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Loading),
                    "The initial page did not contain 20 held previews.");

                await PerfBMeasurement.RunAsync(view == BooruResultView.Grid ? "preview-grid-20" : "preview-gallery-20", async () =>
                {
                    List<long> releases = new(Targets);
                    List<(int Width, int Height)> sizes = new(Targets);
                    foreach (BooruPostView post in posts)
                    {
                        if (view == BooruResultView.Gallery)
                            Require(page.View.OpenGallery(post.PostId), "Embedded gallery could not select the next held preview.");
                        var gate = previews.For(post.PostId);
                        await gate.Started.Task.WaitAsync(Deadline);
                        releases.Add(Stopwatch.GetTimestamp());
                        gate.Release.SetResult();
                        Bitmap? attached = null;
                        await Program.WaitUntilAsync(() => (attached = AttachedBitmap(post.PostId)) != null);
                        var size = attached!.PixelSize;
                        sizes.Add((size.Width, size.Height));
                        await SmokeDispatcher.SettleAsync();
                    }
                    Require(page.Model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready)
                        && harness.Search.Requests == 1 && harness.Queue.Loads.Count == 0,
                        "The previews did not come from one offline result page.");
                    return new { releases, decodedSizes = sizes.Select(size => new { size.Width, size.Height }),
                        imageWidth = 1600, imageHeight = 2400, encodedBytes = bytes.Length };
                });
            }
            finally { window.Close(); }

            Bitmap? AttachedBitmap(string postId)
            {
                if (view == BooruResultView.Gallery)
                {
                    if (page.View.Gallery.CurrentPostId != postId || page.View.Gallery.Picture != BooruGalleryPicture.Preview)
                        return null;
                    return page.View.Gallery.GetVisualDescendants().OfType<Image>()
                        .Single(image => image.Name == BooruGalleryPanel.ImageName).Source as Bitmap;
                }
                return (page.GetVisualDescendants().OfType<Border>()
                    .FirstOrDefault(frame => frame.Name == "BooruPreviewFrame:" + postId)?.Child as Image)?.Source as Bitmap;
            }
        }
    }

    private static async Task<int> CheckDiscardAsync(byte[] bytes)
    {
        using ManualResetEventSlim releaseCodec = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int disposed = 0;
        bool published = false;
        Task work = BooruPreviewWork.RunAsync(Dispatcher.UIThread, "booru.preview.cancel-control", () =>
        {
            Require(!Dispatcher.UIThread.CheckAccess(), "The blocked codec ran on the dispatcher.");
            entered.SetResult();
            if (!releaseCodec.Wait(Deadline)) throw new TimeoutException("The dispatcher did not retire the preview.");
            return BooruGalleryPanel.DecodeBitmap(bytes, 512, 4_000_000).Bitmap
                ?? throw new InvalidOperationException("The cancelled control could not decode its fixture.");
        }, _ => published = true, bitmap =>
        {
            bitmap.Dispose();
            disposed++;
        }, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(Deadline);
            await SmokeDispatcher.SettleAsync();
            cancellation.Cancel();
        }
        finally
        {
            releaseCodec.Set();
            await work.WaitAsync(Deadline);
        }
        Require(!published && disposed == 1, "The cancelled worker result was published or not disposed exactly once.");
        return disposed;
    }

    private sealed class StaggeredPreviews(IEnumerable<BooruPostView> posts, byte[] bytes) : IBooruPreviewPort
    {
        internal sealed class Gate
        {
            internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly Dictionary<string, Gate> _gates = posts.ToDictionary(post => post.PostId, _ => new Gate(), StringComparer.Ordinal);

        internal Gate For(string postId) => _gates[postId];

        public async Task<byte[]?> LoadPreviewAsync(BooruPostView post, CancellationToken cancellationToken)
        {
            Gate gate = For(post.PostId);
            gate.Started.SetResult();
            await gate.Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return bytes;
        }
    }
}
