using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Diagnostics;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;
using static MeowChan.DesktopSmoke.PerfBMeasurement;

namespace MeowChan.DesktopSmoke;

internal static class PerfBPreviewProbe
{
    private const int Targets = 20;
    private const string CancelPhase = "preview-cancelled-codec-result", CancelMetric = "booru.preview.cancel-control";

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
        await PerfBMeasurement.RunAsync(CancelPhase, () => CheckDiscardAsync(bytes), validate: (events, _) =>
        {
            RequireEventCount(CancelPhase, events, CancelMetric, "end", 1);
            RequireEventCount(CancelPhase, events, CancelMetric, "discarded", 1);
            RequireEventCount(CancelPhase, events, CancelMetric, "cancelled", 1);
            RequireEventCount(CancelPhase, events, CancelMetric, "published", 0);
        });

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

                bool gallery = view == BooruResultView.Gallery;
                string phase = gallery ? "preview-gallery-20" : "preview-grid-20";
                string metric = gallery ? "booru.preview.gallery" : "booru.preview.tiles";
                const string framePrefix = "BooruPreviewFrame:";
                Image? galleryImage = gallery ? page.View.Gallery.GetVisualDescendants().OfType<Image>()
                    .Single(image => image.Name == BooruGalleryPanel.ImageName) : null;
                Dictionary<string, Border> frames = gallery ? new() : page.GetVisualDescendants().OfType<Border>()
                    .Where(frame => frame.Name?.StartsWith(framePrefix, StringComparison.Ordinal) == true)
                    .ToDictionary(frame => frame.Name![framePrefix.Length..], StringComparer.Ordinal);
                Require(gallery || posts.All(post => frames.ContainsKey(post.PostId)), "The held previews did not have 20 tile frames.");

                List<(string PostId, long Timestamp)> releases = new(Targets);
                await PerfBMeasurement.RunAsync(phase, async () =>
                {
                    List<(int Width, int Height)> sizes = new(Targets);
                    foreach (BooruPostView post in posts)
                    {
                        string id = post.PostId;
                        if (gallery)
                            Require(page.View.OpenGallery(id) && page.View.Gallery.CurrentPostId == id,
                                $"Embedded gallery could not select held preview {id}.");
                        var gate = previews.For(id);
                        await gate.Started.Task.WaitAsync(Deadline);
                        Control? visual = galleryImage;
                        if (visual is null)
                            visual = frames[id].IsAttachedToVisualTree() ? frames[id] : FindFrame(id);
                        Require(visual is not null && ReadBitmap(visual, id) is null, $"Preview {id} was missing or already set before release.");
                        Bitmap attached = await ObserveAttachmentAsync(visual!, id, () =>
                        {
                            releases.Add((id, Stopwatch.GetTimestamp()));
                            gate.Release.SetResult();
                        });
                        var size = attached.PixelSize;
                        sizes.Add((size.Width, size.Height));
                        await SmokeDispatcher.SettleAsync();
                    }
                    Require(page.Model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready)
                        && harness.Search.Requests == 1 && harness.Queue.Loads.Count == 0,
                        "The previews did not come from one offline result page.");
                    return new { releases = releases.Select(item => new { item.PostId, item.Timestamp }),
                        decodedSizes = sizes.Select(size => new { size.Width, size.Height }),
                        imageWidth = 1600, imageHeight = 2400, encodedBytes = bytes.Length };
                }, validate: (events, uiThread) =>
                {
                    PerformanceEvent[] decodes = events.Where(item => item.Phase == metric && item.Outcome == "end").ToArray();
                    PerformanceEvent[] publications = events.Where(item => item.Phase == metric && item.Outcome == "published").ToArray();
                    Require(decodes.Length == Targets && publications.Length == Targets,
                        $"{phase}: found {decodes.Length} decodes and {publications.Length} publications, expected {Targets} each.");
                    for (int index = 0; index < Targets; index++)
                    {
                        PerformanceEvent decode = decodes[index];
                        PerformanceEvent publication = publications[index];
                        Require(decode.Thread != uiThread && publication.Thread == uiThread
                            && releases[index].Timestamp <= decode.Timestamp && decode.Timestamp <= publication.Timestamp
                            && (index == Targets - 1 || publication.Timestamp < releases[index + 1].Timestamp),
                            $"{phase}: decode or publication for {releases[index].PostId} used the wrong thread or fell outside its release window.");
                    }
                });

                Border? FindFrame(string id) => page.GetVisualDescendants().OfType<Border>()
                    .SingleOrDefault(frame => frame.Name == framePrefix + id);

                Bitmap? ReadBitmap(Control visual, string id)
                {
                    if (visual is Image image && page.View.Gallery.CurrentPostId == id)
                        return image.Source as Bitmap;
                    return ((visual as Border)?.Child as Image)?.Source as Bitmap;
                }

                async Task<Bitmap> ObserveAttachmentAsync(Control visual, string id, Action release)
                {
                    TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    visual.PropertyChanged += OnChanged;
                    visual.DetachedFromVisualTree += OnDetached;
                    try
                    {
                        release();
                        await changed.Task.WaitAsync(Deadline);
                    }
                    finally
                    {
                        visual.PropertyChanged -= OnChanged;
                        visual.DetachedFromVisualTree -= OnDetached;
                    }

                    if (visual.IsAttachedToVisualTree() && ReadBitmap(visual, id) is { } bitmap)
                    {
                        Require(!gallery || page.View.Gallery.Picture == BooruGalleryPicture.Preview,
                            $"Gallery post {id} received a different picture kind.");
                        return bitmap;
                    }

                    // A tile rebuild may replace the observed frame. After detachment, resolve its replacement by post id.
                    Bitmap? replacement = null;
                    await Program.WaitUntilAsync(() => FindFrame(id) is { } frame && (replacement = ReadBitmap(frame, id)) is not null,
                        () => $"waiting for the replacement preview of {id}");
                    return replacement!;

                    void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
                    {
                        if ((args.Property == Image.SourceProperty || args.Property == Border.ChildProperty) && ReadBitmap(visual, id) is not null)
                            changed.TrySetResult();
                    }

                    void OnDetached(object? sender, VisualTreeAttachmentEventArgs args) => changed.TrySetResult();
                }
            }
            finally { window.Close(); }
        }
    }

    private static async Task<int> CheckDiscardAsync(byte[] bytes)
    {
        using ManualResetEventSlim releaseCodec = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int disposed = 0;
        bool published = false;
        Task work = BooruPreviewWork.RunAsync(Dispatcher.UIThread, CancelMetric, () =>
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
