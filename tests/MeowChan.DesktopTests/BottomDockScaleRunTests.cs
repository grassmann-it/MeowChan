using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-07 host fixture for lazy, virtualized and cancellable tab content. The synthetic timing assertions
/// guard host overhead. The native Downloads scale smoke measures the product path and rendered frames.
/// </summary>
[Collection("Localization")]
public sealed class BottomDockScaleRunTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const int PostCount = 1_000;
    private const int MediaPerPost = 3;
    private const int MediaCount = PostCount * MediaPerPost;
    private const int RealizationCeiling = 100;

    [Fact]
    public void SyntheticHostFirstImageWithin100MsAndScrollLayoutWithin50Ms()
    {
        Stopwatch cold = Stopwatch.StartNew();
        Show((window, host, run) =>
        {
            output.WriteLine($"Cold window {cold.Elapsed.TotalMilliseconds:F1} ms");
            run.SetOpenPost("post-0000");
            Stopwatch first = Stopwatch.StartNew();
            host.Open();
            PumpUntil(() => run.Shown > 0, TimeSpan.FromSeconds(5), "the first dock thumbnail");
            double firstImageMs = first.Elapsed.TotalMilliseconds;
            Assert.True(firstImageMs <= 100, $"Messlatte erstes Bild: {firstImageMs:0.0} ms > 100 ms.");

            double worstMs = MeasureScrollRun(window, run.PostsList!, PostCount);
            host.SelectTab("media");
            Settle(window);
            worstMs = Math.Max(worstMs, MeasureScrollRun(window, run.MediaList!, MediaCount));
            output.WriteLine($"First image {firstImageMs:F1} ms, worst scroll {worstMs:F1} ms");
        });
    }

    [Fact]
    public void LargeThreadTabsStayLazyVirtualizedAndOuterScrollFree()
    {
        Show((window, host, run) =>
        {
            Assert.False(host.IsTabRealized("posts"));
            Assert.False(host.IsTabRealized("media"));
            Assert.Empty(run.Loads);

            host.Open();
            SettleViewport(window);
            Assert.True(host.IsTabRealized("posts"));
            Assert.False(host.IsTabRealized("media"));
            ListBox posts = Assert.IsType<ListBox>(run.PostsList);
            AssertRealizationBounded(posts, PostCount);
            AssertNoLoadStorm(run);

            posts.ScrollIntoView(PostCount - 1);
            SettleViewport(window);
            Assert.IsType<ListBoxItem>(posts.ContainerFromIndex(PostCount - 1));
            AssertRealizationBounded(posts, PostCount);
            AssertNoLoadStorm(run);

            host.SelectTab("media");
            SettleViewport(window);
            Assert.True(host.IsTabRealized("media"));
            ListBox media = Assert.IsType<ListBox>(run.MediaList);
            AssertRealizationBounded(media, MediaCount);
            media.ScrollIntoView(MediaCount - 1);
            SettleViewport(window);
            Assert.IsType<ListBoxItem>(media.ContainerFromIndex(MediaCount - 1));
            AssertRealizationBounded(media, MediaCount);
            AssertNoLoadStorm(run);

            Border body = Find<Border>(host, "BottomDockBody");
            Assert.DoesNotContain(body.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, host)),
                ancestor => ancestor is ScrollViewer);
        });
    }

    [Fact]
    public void SwitchingTabsCancelsInFlightLoadsAndLateResultsNeverPublish()
    {
        Show((window, host, run) =>
        {
            run.HoldNewDecodes();
            host.Open();
            Settle(window);
            PumpUntil(() => run.Loads.Count > 0, TimeSpan.FromSeconds(5), "the first dock loads");
            Assert.Equal(0, run.Shown);

            host.SelectTab("media");
            Settle(window);
            Assert.All(run.Loads.Where(load => load.Group == "posts"),
                load => Assert.True(load.Token.IsCancellationRequested,
                    $"BD-07 Abbruch: {load.Key} startete nach dem Tab-Wechsel noch eine Abfrage."));

            run.ReleaseDecodes();
            PumpUntil(() => run.Shown > 0, TimeSpan.FromSeconds(5), "the media thumbnails after the switch");
            Assert.Equal(0, run.ShownPosts);
            Assert.True(run.ShownMedia > 0);
        });
    }

    [Fact]
    public void OnlyTheOpenPostIsDecodedLarge()
    {
        Show((window, host, run) =>
        {
            run.SetOpenPost("post-0000");
            host.Open();
            Settle(window);
            PumpUntil(() => run.ShownPosts > 0, TimeSpan.FromSeconds(5), "the open post thumbnail");
            host.SelectTab("media");
            Settle(window);
            PumpUntil(() => run.ShownMedia > 0, TimeSpan.FromSeconds(5), "the media strip thumbnails");

            string[] large = run.Decodes.Where(decode => decode.Large).Select(decode => decode.Key).Distinct().ToArray();
            Assert.Equal(new[] { "post-0000" }, large);
            Assert.NotEmpty(run.Decodes.Where(decode => !decode.Large));
        });
    }

    private static void AssertRealizationBounded(ListBox list, int items)
    {
        int realized = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
        Assert.True(realized > 0 && realized < RealizationCeiling,
            $"BD-07 Virtualisierung: {list.Name} ({list.Bounds}) realized {realized} containers for {items} items.");
    }

    private static void AssertNoLoadStorm(ScaleRun run)
    {
        int loads = run.Loads.Count;
        Assert.True(loads > 0 && loads < RealizationCeiling * 2,
            $"BD-07 Lazy: {loads} loads started; only realized rows and tiles may start one.");
        Assert.True(run.Decodes.Count <= loads);
    }

    private static double MeasureScrollRun(Window window, ListBox list, int items)
    {
        double worstMs = 0;
        for (int step = 0; step <= 20; step++)
        {
            int index = step * (items - 1) / 20;
            Stopwatch watch = Stopwatch.StartNew();
            list.ScrollIntoView(index);
            Settle(window);
            double elapsed = watch.Elapsed.TotalMilliseconds;
            Assert.True(elapsed <= 50, $"{list.Name}: Scrollen zu Element {index} dauerte {elapsed:0.0} ms > 50 ms.");
            worstMs = Math.Max(worstMs, elapsed);
        }
        return worstMs;
    }

    private static T Find<T>(BottomDockHost host, string name) where T : Control =>
        Assert.Single(host.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void SettleViewport(Window window)
    {
        Settle(window);
        // Drain headless render and layout work before counting realized containers.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Settle(window);
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout, string what)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            if (watch.Elapsed > timeout)
                throw new TimeoutException("BD-07 Messlauf: " + what + " was not reached within " + timeout + ".");
            Thread.Sleep(1);
        }
    }

    private static void Show(Action<Window, BottomDockHost, ScaleRun> exercise) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ScaleRun run = ScaleRun.Create();
            BottomDockHost host = new();
            host.MainContent = new Border
            {
                Name = "MainArea",
                Child = new Button { Name = "MainButton", Content = "Main", Focusable = true }
            };
            host.SetTabs(new[]
            {
                new BottomDockTab("posts", () => run.BuildList("posts", Orientation.Vertical), title: "Posts"),
                new BottomDockTab("media", () => run.BuildList("media", Orientation.Horizontal), title: "Media"),
            }, "posts");
            Window window = new() { Content = host, Width = 1440, Height = 720 };
            try
            {
                window.Show();
                Settle(window);
                exercise(window, host, run);
            }
            finally { window.Close(); }
        });

    private sealed record ScaleItem(string Key, string Group);

    private sealed record LoadRecord(string Key, string Group, CancellationToken Token);

    private sealed record DecodeRecord(string Key, bool Large);

    private sealed class ScaleRun
    {
        private readonly object _gate = new();
        private readonly List<LoadRecord> _loads = new();
        private readonly List<DecodeRecord> _decodes = new();
        private readonly byte[] _png;
        private TaskCompletionSource? _decodeHold;
        private string? _openPostKey;
        private int _shownPosts, _shownMedia;

        private ScaleRun(byte[] png)
        {
            _png = png;
            Cache = new(MediaTileThumbnails.BitmapBytes, 1024, MediaThumbnailCache.DefaultBudgetBytes);
            Inflight = new(Cache);
            Gate = new(ThumbnailDecodeGate.ArchiveSlots);
            List<ScaleItem> posts = new(PostCount), media = new(MediaCount);
            for (int post = 0; post < PostCount; post++)
            {
                string key = "post-" + post.ToString("D4", CultureInfo.InvariantCulture);
                posts.Add(new(key, "posts"));
                for (int index = 0; index < MediaPerPost; index++)
                    media.Add(new(key + "-m" + index, "media"));
            }
            Posts = posts;
            Media = media;
        }

        internal static ScaleRun Create() => new(TinyPng());

        internal MediaThumbnailCache<Bitmap> Cache { get; }
        internal ThumbnailInflight<Bitmap> Inflight { get; }
        internal ThumbnailDecodeGate Gate { get; }
        internal IReadOnlyList<ScaleItem> Posts { get; }
        internal IReadOnlyList<ScaleItem> Media { get; }
        internal ListBox? PostsList { get; private set; }
        internal ListBox? MediaList { get; private set; }
        internal int Shown { get { lock (_gate) return _shownPosts + _shownMedia; } }
        internal int ShownPosts { get { lock (_gate) return _shownPosts; } }
        internal int ShownMedia { get { lock (_gate) return _shownMedia; } }
        internal IReadOnlyList<LoadRecord> Loads { get { lock (_gate) return [.. _loads]; } }
        internal IReadOnlyList<DecodeRecord> Decodes { get { lock (_gate) return [.. _decodes]; } }

        internal void SetOpenPost(string key) => _openPostKey = key;

        internal bool IsOpenPost(ScaleItem item) =>
            item.Group == "posts" && string.Equals(item.Key, _openPostKey, StringComparison.Ordinal);

        internal void HoldNewDecodes() => _decodeHold = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void ReleaseDecodes()
        {
            TaskCompletionSource? hold = _decodeHold;
            _decodeHold = null;
            hold?.TrySetResult();
        }

        internal void RecordLoad(ScaleItem item, CancellationToken token)
        {
            lock (_gate) _loads.Add(new(item.Key, item.Group, token));
        }

        internal void MarkShown(ScaleItem item)
        {
            lock (_gate) { if (item.Group == "posts") _shownPosts++; else _shownMedia++; }
        }

        internal Task<Bitmap?> DecodeAsync(ScaleItem item, bool large, CancellationToken token)
        {
            lock (_gate) _decodes.Add(new(item.Key, large));
            Task? hold = _decodeHold?.Task;
            return Task.Run<Bitmap?>(async () =>
            {
                if (hold != null) await hold.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                using MemoryStream stream = new(_png);
                return new Bitmap(stream);
            }, token);
        }

        internal Control BuildList(string group, Orientation orientation)
        {
            ListBox list = new()
            {
                Name = group == "posts" ? "ScalePostsList" : "ScaleMediaList",
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = orientation }),
                ItemTemplate = new FuncDataTemplate<ScaleItem>((_, _) => new ScaleRow(this), supportsRecycling: true),
                ItemsSource = group == "posts" ? Posts : Media
            };
            bool horizontal = orientation == Orientation.Horizontal;
            ScrollViewer.SetHorizontalScrollBarVisibility(list, horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Visible);
            if (group == "posts") PostsList = list;
            else MediaList = list;
            return list;
        }

        private static byte[] TinyPng()
        {
            using SKBitmap bitmap = new(64, 48);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(new SKColor(90, 110, 190));
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
            return data.ToArray();
        }
    }

    [SuppressMessage("Design", "CA1001", Justification = "Recycle, detach and replacement cancel the row's decode source and give the preview lease back; a cancelled source holds no resource.")]
    private sealed class ScaleRow : Border
    {
        private readonly ScaleRun _run;
        private readonly Image _image;
        private readonly TextBlock _title;
        private CancellationTokenSource? _load;
        private Bitmap? _leased;

        internal ScaleRow(ScaleRun run)
        {
            _run = run;
            _image = new Image { Width = 32, Height = 24, Stretch = Stretch.Uniform };
            _title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = WorkspaceMetrics.Space8,
                Children = { _image, _title }
            };
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            Restart();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            CancelLoad();
            base.OnDetachedFromVisualTree(e);
        }

        private void Restart()
        {
            CancelLoad();
            if (DataContext is not ScaleItem item) return;
            _title.Text = item.Key;
            CancellationTokenSource cts = _load = new();
            _run.RecordLoad(item, cts.Token);
            _ = LoadAsync(item, cts);
        }

        private async Task LoadAsync(ScaleItem item, CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            Bitmap? bitmap;
            try
            {
                bitmap = await BottomDockThumbnails.LoadAsync(_run.Cache, _run.Inflight, _run.Gate,
                    visible: true, isOpenPost: _run.IsOpenPost(item), item.Key,
                    (large, decodeToken) => _run.DecodeAsync(item, large, decodeToken), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || !ReferenceEquals(_load, cts))
                {
                    if (bitmap != null) _run.Cache.Release(bitmap);
                    return;
                }
                _leased = bitmap;
                _image.Source = bitmap;
                _run.MarkShown(item);
            });
        }

        private void CancelLoad()
        {
            CancellationTokenSource? cts = _load;
            _load = null;
            cts?.Cancel();
            Bitmap? leased = _leased;
            _leased = null;
            if (leased != null)
            {
                _image.Source = null;
                _run.Cache.Release(leased);
            }
        }
    }
}
