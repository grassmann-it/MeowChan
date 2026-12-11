using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using SkiaSharp;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsInspectorScaleChecks
{
    private const int PostCount = 1000;
    private const int MediaCount = 3 * PostCount;
    private const string ThreadId = "980022000";
    private const string SecondThreadId = "980032000";

    internal static async Task SeedAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease);
        await SeedThreadAsync(archive, profile, ThreadId, 166);
        await SeedThreadAsync(archive, profile, SecondThreadId, 117);
    }

    private static async Task SeedThreadAsync(ArchiveCatalog archive, string profile, string threadId, byte color)
    {
        ResourceId thread = new("4chan", "g", threadId);
        int first = int.Parse(threadId, CultureInfo.InvariantCulture);
        string directory = Path.Combine(profile, "Downloads", "4chan", "g", threadId);
        Directory.CreateDirectory(directory);
        var entries = new Dictionary<string, object>(MediaCount, StringComparer.Ordinal);
        var posts = new CapturedPost[PostCount];
        using var bitmap = new SKBitmap(640, 480);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        for (int index = 0; index < posts.Length; index++)
        {
            CapturedAttachment[] attachments = new CapturedAttachment[3];
            for (int position = 0; position < attachments.Length; position++)
            {
                int sequence = index * attachments.Length + position;
                string media = sequence.ToString("D5", CultureInfo.InvariantCulture);
                string name = media + ".png";
                string source = "https://fixture.invalid/" + threadId + "/" + name;
                string path = Path.Combine(directory, name);
                canvas.Clear(new SKColor((byte)sequence, (byte)(sequence / 256), color));
                paint.Color = new SKColor(246, 209, 94);
                canvas.DrawCircle(80 + sequence % 480, 200 + position * 40, 130, paint);
                using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                byte[] bytes = encoded.ToArray();
                await File.WriteAllBytesAsync(path, bytes);
                entries.Add(name, new
                {
                    MediaIdentifier = media, Variant = "original", SourceUrl = source, FileName = name,
                    OriginalFileName = name, Length = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                });
                attachments[position] = new CapturedAttachment(position, media, Url: source, OriginalFileName: name)
                    { Width = 640, Height = 480 };
            }
            string postId = (first + index).ToString(CultureInfo.InvariantCulture);
            posts[index] = new CapturedPost(postId, index, PostFieldPresence.All,
                Html: "Locally captured post " + postId, Attachments: attachments);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        await archive.CapturePreservingRevisionsAsync(new(thread, "https://boards.4chan.org/g/thread/" + threadId, "Downloads Details scale",
            ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, posts));
    }

    internal static async Task RunAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1280, 720);
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
        var tabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        var dockRows = window.FindControl<Grid>("WorkspaceContentGrid")!.RowDefinitions;
        Require(dockRows[1].Height.Value == 0 && dockRows[2].Height.Value == 0,
            "Details reserved extra space while closed.");

        DesktopThreadEntry entry = SnapshotFixtures.Thread(980022000, ThreadId, "Downloads Details scale", MediaCount, MediaCount);
        DesktopThreadEntry second = SnapshotFixtures.Thread(980032000, SecondThreadId, "Downloads Details media scale", MediaCount, MediaCount);
        await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window, [entry, second], []);
        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        threads.SelectedItem = rows.Threads[0];
        await Program.WaitUntilAsync(() => window.SelectedThreadsForTests().Length == 1);

        var posts = window.FindControl<ListBox>("InspectorRecentList")!;
        var media = window.FindControl<ListBox>("InspectorMediaGrid")!;
        var reads = window.InspectorReads;
        long before = reads.FullReads + reads.ExcerptReads + reads.ManifestReads;
        await NextFrameAsync(window);
        Require(reads.FullReads + reads.ExcerptReads + reads.ManifestReads == before, "Downloads read the archive with Details closed.");

        (double postsOpen, double postsFrame) = await MeasureTabAsync(window, inspector, tabs, window.FindControl<TabItem>("InspectorPostTab")!, posts);
        SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
        threads.SelectedItem = rows.Threads[1];
        long excerpts = reads.ExcerptReads;
        (double mediaOpen, double mediaFrame) = await MeasureTabAsync(window, inspector, tabs, window.FindControl<TabItem>("InspectorMediaTab")!, media);
        Require(reads.ExcerptReads == excerpts, "Opening Details on Media read a post excerpt.");
        Console.WriteLine(FormattableString.Invariant(
            $"Downloads Details 1000/3000: posts first={postsOpen:F1} ms, frames={postsFrame:F1} ms; media first={mediaOpen:F1} ms, frames={mediaFrame:F1} ms."));
        await CheckMediaStageAsync(window, tabs, (InspectorMediaGrid)media, inspector);
        await CheckLayoutMatrixAsync(window, tabs, posts, inspector);
        await CheckArchiveRecyclingAsync(window);
        Require(postsOpen <= 100 && mediaOpen <= 100, "Cold first-image latency exceeded 100 ms.");
        Require(postsFrame <= 50 && mediaFrame <= 50, "A scrolling frame gap exceeded 50 ms.");
    }

    private static async Task CheckMediaStageAsync(MainWindow window, TabControl tabs, InspectorMediaGrid media, Border inspector)
    {
        Config config = window.SessionHost.Config;
        ThreadPreviewPlacement originalPlacement = config.ThreadPreviewPlacement;
        DetailsDockSize originalSize = config.DownloadsDetailsDockSize;
        string originalTheme = config.Theme, originalLanguage = Texts.Language;
        Grid workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
        ColumnDefinition column = workspace.ColumnDefinitions[2];
        GridLength originalWidth = column.Width;
        TabItem tab = window.FindControl<TabItem>("InspectorMediaTab")!;
        TrimTipTextBlock label = window.FindControl<TrimTipTextBlock>("InspectorMediaTabLabel")!;
        Button settings = window.FindControl<Button>("InspectorMediaSettings")!;
        Border header = window.FindControl<Border>("InspectorPreviewHeader")!;
        Grid stageHost = window.FindControl<Grid>("InspectorMediaStageHost")!;
        PanelResizeGrip stageGrip = window.FindControl<PanelResizeGrip>("InspectorMediaStageGrip")!;
        try
        {
            await window.SessionHost.SaveViewPreferencesAsync(current => current.ThreadPreviewPlacement = ThreadPreviewPlacement.Right);
            await WorkViewCaptures.ResizeAsync(window, 1280, 920);
            column.Width = new GridLength(Config.DownloadsInspectorDockWidthMinimum);
            tabs.SelectedItem = tab;
            await Program.WaitUntilAsync(() => Math.Abs(inspector.Bounds.Width - Config.DownloadsInspectorDockWidthMinimum) <= 1
                && media.ItemCount == MediaCount);
            Require(!stageHost.IsEffectivelyVisible && !stageGrip.IsEffectivelyVisible && media.SelectedIndex < 0,
                "The Media tab did not start unselected in the full grid.");
            media.SelectAndReveal(0);
            await Program.WaitUntilAsync(() => window.InspectorMediaStage?.Shown != null);

            foreach (bool bottom in new[] { false, true })
            {
                if (bottom)
                {
                    await window.SessionHost.SaveViewPreferencesAsync(current =>
                    {
                        current.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                        current.DownloadsDetailsDockSize = DetailsDockSize.Large;
                    });
                    await WorkViewCaptures.ResizeAsync(window, 1280, 960);
                }
                await Program.WaitUntilAsync(() => window.InspectorMediaStage?.IsEffectivelyVisible == true
                    && stageGrip.IsEffectivelyVisible
                    && Grid.GetColumn(media) == 0 && Grid.GetRow(media) == (bottom ? 0 : 2)
                    && Grid.GetColumn(stageHost) == (bottom ? 2 : 0));
                Require(media.ItemCount == MediaCount, "The media grid dropped saved media.");
                Require(!media.GetVisualDescendants().OfType<VirtualizingStackPanel>().Any(),
                    "Stage media switched back to a single-row filmstrip.");
                MediaTilePanel panel = media.GetVisualDescendants().OfType<MediaTilePanel>().Single();
                Require(panel.Columns >= 1 && media.Bounds.Height >= Config.InspectorStageMinimumPaneHeight - 1,
                    "The media grid beside or below the stage did not fill its pane.");
                media.SelectAndReveal(MediaCount - 1);
                await Program.WaitUntilAsync(() => media.ContainerFromIndex(MediaCount - 1) is ListBoxItem);
                Require(media.GetRealizedContainers().Count() < 100, "The media grid realized offscreen tiles.");
                Require(media.SelectedIndex == MediaCount - 1, "The last saved media could not be selected.");
                foreach (string theme in new[] { "Dark", "Light" })
                {
                    await WorkViewCaptures.SetThemeAsync(window, theme);
                    foreach (string language in new[] { "de", "en", "ru", "ko" })
                    {
                        Texts.SetLanguage(language);
                        await NextFrameAsync(window);
                        string fullLabel = Texts.T("detail.mediaCount", MediaCount.ToString("N0", Texts.Culture));
                        double available = tab.Bounds.Width - tab.Padding.Left - tab.Padding.Right;
                        var typeface = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
                        using TextLayout fullText = new(fullLabel, typeface, label.FontSize, foreground: null,
                            flowDirection: label.FlowDirection, letterSpacing: label.LetterSpacing, fontFeatures: label.FontFeatures);
                        string expected = Math.Ceiling(fullText.Width) <= available ? fullLabel : Texts.T("detail.mediaTab");
                        Require(label.Text == expected && label.TextLayout.TextLines.Count == 1
                            && !label.IsTrimmed && TextFits(label) && Within(label, tab),
                            $"The Media label was clipped or did not match the available width in {language}/{theme}.");
                        Require(Equals(ToolTip.GetTip(tab), fullLabel) && AutomationProperties.GetName(tab) == fullLabel,
                            $"The Media tooltip or accessible name lost the count in {language}/{theme}.");
                        Require(Within(settings, header) && BoundsIn(tab, header).Right <= BoundsIn(settings, header).Left + 1,
                            "Settings overlapped the Media tab.");
                        Require(Within(stageHost, inspector) && Within(stageGrip, inspector) && Within(media, inspector),
                            "The stage, divider or grid overflowed the dock.");
                        Rect stageBounds = BoundsIn(stageHost, inspector);
                        Rect gripBounds = BoundsIn(stageGrip, inspector);
                        Rect gridBounds = BoundsIn(media, inspector);
                        Require(bottom
                                ? stageBounds.Right <= gripBounds.Left + 1 && gripBounds.Right <= gridBounds.Left + 1
                                : stageBounds.Bottom <= gripBounds.Top + 1 && gripBounds.Bottom <= gridBounds.Top + 1,
                            "The stage, divider and grid overlap.");
                        // r87: the one shared stage bar: 40 DIP, inset 4, ‹ position › · ★ ♡ · … ⤢ (Reader and Queue only in "…").
                        MediaStageBar bar = stageHost.GetVisualDescendants().OfType<MediaStageBar>().Single();
                        Require(bar.Name == "InspectorStageBar" && Within(bar, stageHost)
                            && Math.Abs(bar.Bounds.Height - MediaStageBar.Height40) <= 1,
                            "The stage bar is outside the stage or not one 40 DIP band.");
                        Require(!bar.GetVisualDescendants().OfType<Control>().Any(control => control.Name is "InspectorStageRead" or "InspectorStageQueue"),
                            $"The stage bar still shows Reader or Queue buttons in {language}/{theme}.");
                        Control[] navigation = bar.VisibleControls().Where(control => control.IsHitTestVisible && control.Opacity > 0).ToArray();
                        Require(navigation.Contains(bar.More!) && navigation.Contains(bar.Gallery!)
                            && navigation.All(control => control.IsEffectivelyVisible && Within(control, bar)),
                            $"The stage navigation controls overflowed the stage in {language}/{theme} (bottom={bottom}).");
                        Rect[] bounds = navigation.Select(control => BoundsIn(control, bar)).ToArray();
                        Require(Math.Abs(bounds[0].Left - MediaStageBar.Inset) <= 1
                            && Math.Abs(bounds[^1].Right - (bar.Bounds.Width - MediaStageBar.Inset)) <= 1
                            && bounds.Zip(bounds.Skip(1), (left, right) => left.Right <= right.Left + 1).All(fits => fits),
                            $"The stage navigation controls overlapped in {language}/{theme} (bottom={bottom}).");
                        Require(bar.Position.Text is { Length: > 0 } positionText && !positionText.StartsWith("No.", StringComparison.Ordinal)
                            && bar.Position.Bounds.Width + 1 >= bar.Position.DesiredSize.Width,
                            $"The stage position is empty or cut in {language}/{theme} (bottom={bottom}).");
                        if (language == "en")
                            Program.CaptureWindow(window, $"downloads-inspector-stage-{(bottom ? "bottom" : "right")}-{theme.ToLowerInvariant()}.png");
                    }
                }
            }

            window.CloseInspectorMediaStage();
            await Program.WaitUntilAsync(() => !stageHost.IsEffectivelyVisible && !stageGrip.IsEffectivelyVisible && media.SelectedIndex < 0);
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            await window.SessionHost.SaveViewPreferencesAsync(current =>
            {
                current.ThreadPreviewPlacement = originalPlacement;
                current.DownloadsDetailsDockSize = originalSize;
            });
            await WorkViewCaptures.ResizeAsync(window, 1280, 720);
            column.Width = originalWidth;
            await WorkViewCaptures.SetThemeAsync(window, originalTheme);
        }
    }

    private static bool Within(Control child, Control parent) =>
        child.Bounds.Width > 0 && child.Bounds.Height > 0 && new Rect(parent.Bounds.Size).Inflate(1).Contains(BoundsIn(child, parent));

    private static bool TextFits(TextBlock text) =>
        text.TextLayout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 1 && text.TextLayout.Height <= text.Bounds.Height + 1;

    private static async Task CheckLayoutMatrixAsync(MainWindow window, TabControl tabs, ListBox posts, Border inspector)
    {
        if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        string originalTheme = window.SessionHost.Config.Theme;
        Grid workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
        ColumnDefinition column = workspace.ColumnDefinitions[2];
        GridLength originalWidth = column.Width;
        try
        {
            foreach (string theme in new[] { "Dark", "Light" })
            {
                await WorkViewCaptures.SetThemeAsync(window, theme);
                ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
                foreach (int width in new[] { 288, 480 })
                {
                    column.Width = new GridLength(width);
                    tabs.SelectedItem = window.FindControl<TabItem>("InspectorPostTab");
                    await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant
                        && Math.Abs(inspector.Bounds.Width - width) < 1 && posts.IsEffectivelyVisible && posts.ItemCount > 4);
                    posts.ScrollIntoView(0);
                    await NextFrameAsync(window);
                    ScrollContentPresenter viewport = posts.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
                    int fullyVisible = posts.GetRealizedContainers().OfType<ListBoxItem>().Count(row =>
                        row.TranslatePoint(default, viewport) is { } location && location.Y >= -1
                        && location.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
                    Require(fullyVisible >= 4, $"{theme}, {width} DIP: only {fullyVisible} fully visible posts at 1280 × 720.");
                    Program.CaptureWindow(window, $"downloads-inspector-1280x720-{width}-{theme.ToLowerInvariant()}.png");
                }
            }

            ReaderMediaSidebar pane = window.InspectorSplitMedia;
            var grip = window.FindControl<PanelResizeGrip>("InspectorSplitGrip")!;
            foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720) })
            {
                await WorkViewCaptures.ResizeAsync(window, width, height);
                column.Width = new GridLength(Config.DownloadsInspectorDockWidthReading);
                await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && window.InspectorSplitMediaCount == 3 && grip.IsEffectivelyVisible);
                await NextFrameAsync(window);
                Require(Math.Abs(inspector.Bounds.Width - Math.Min(Config.DownloadsInspectorDockWidthReading,
                    ThreadPreviewRules.MaximumDockWidth(workspace.Bounds.Width))) <= 1, "Reading width did not fit the window.");
                Require(workspace.ColumnDefinitions[0].ActualWidth >= ThreadPreviewRules.ListMinimumWidth,
                    $"The Downloads table is narrower than 480 DIP at {width} × {height}.");
                Rect listBounds = BoundsIn(posts, workspace);
                Rect gripBounds = BoundsIn(grip, workspace);
                Rect mediaBounds = BoundsIn(pane, workspace);
                Require(listBounds.Right <= gripBounds.Left + 1 && gripBounds.Right <= mediaBounds.Left + 1
                    && mediaBounds.Right <= workspace.Bounds.Width + 1 && mediaBounds.Bottom <= workspace.Bounds.Height + 1,
                    $"The post list and media overlap or overflow at {width} × {height}.");
                // r87: Downloads › Posts shows the shared stage bar (attachment i / n) under a stage without filmstrip.
                MediaStageBar splitBar = window.FindControl<Grid>("InspectorSplitPane")!.GetVisualDescendants().OfType<MediaStageBar>().Single();
                Rect splitBarBounds = BoundsIn(splitBar, workspace);
                Require(splitBar.Name == "InspectorSplitBar" && splitBar.IsEffectivelyVisible
                    && Math.Abs(splitBarBounds.Height - MediaStageBar.Height40) <= 1
                    && splitBarBounds.Top >= mediaBounds.Bottom - 1 && splitBarBounds.Bottom <= workspace.Bounds.Height + 1
                    && splitBar.Position.Text == $"{window.InspectorSplitPosition} / 3",
                    $"The Posts stage bar is missing, misplaced or miscounted at {width} × {height}.");
                Require(!pane.StripVisible, $"The Posts stage still shows a filmstrip at {width} × {height}.");
                Program.CaptureWindow(window, $"downloads-inspector-{width}x{height}-reading.png");
            }
        }
        finally
        {
            await WorkViewCaptures.ResizeAsync(window, 1280, 720);
            column.Width = originalWidth;
            await WorkViewCaptures.SetThemeAsync(window, originalTheme);
        }
    }

    private static Rect BoundsIn(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static async Task CheckArchiveRecyclingAsync(MainWindow window)
    {
        await WorkViewCaptures.OpenArchiveAsync(window);
        ArchivePage page = window.ArchivePage;
        ResourceId thread = new("4chan", "g", ThreadId);
        await page.LoadThreadAsync(thread);
        const int filteredIndex = 42;
        string filtered = (int.Parse(ThreadId, CultureInfo.InvariantCulture) + filteredIndex).ToString(CultureInfo.InvariantCulture);
        await Program.WaitUntilAsync(() => page.PostFilters?.Current?.CanWrite == true);
        await page.PostFilters!.SetHiddenPostsActionAsync(HiddenPostsAction.Stub);
        Require(await page.HidePostAsync(thread, filtered, replies: false), "The Archive post filter could not be saved.");
        await Program.WaitUntilAsync(() => page.VisibleThreadProjection?.IsConcealed(filtered) == true);
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        Require(!page.GetVisualDescendants().OfType<BottomDockHost>().Any(), "The Archive reader has a bottom dock.");
        foreach (int index in new[] { 4, 20, filteredIndex })
        {
            posts.ScrollIntoView(index);
            var expected = (ArchivePostRow)posts.Items[index]!;
            await Program.WaitUntilAsync(() => posts.ContainerFromIndex(index) is ListBoxItem);
            var container = (ListBoxItem)posts.ContainerFromIndex(index)!;
            Require(Equals(container.DataContext, expected), "A recycled Reader row described a different post.");
            if (index != filteredIndex) continue;
            Require(expected.Id == filtered && expected.IsStub && expected.Body.Length == 0 && !expected.HasAttachments,
                "The Reader row exposed filtered post content.");
            Require(container.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Text == expected.StubText), "The Reader did not render the filtered post placeholder.");
        }
    }

    private static async Task<(double Open, double Frame)> MeasureTabAsync(MainWindow window, Border inspector,
        TabControl tabs, TabItem tab, ListBox list)
    {
        tabs.SelectedItem = tab;
        await NextFrameAsync(window);
        long opened = Stopwatch.GetTimestamp();
        SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        Require(inspector.IsVisualAncestorOf(list), "The preview is outside the right Details panel.");
        long painted;
        do
        {
            painted = await NextFrameAsync(window);
            Require(Stopwatch.GetElapsedTime(opened, painted) < TimeSpan.FromSeconds(5), "No Downloads Details thumbnail became visible.");
        }
        while (!list.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible && image.Source is Bitmap
            && image.Bounds.Width > 0 && image.Bounds.Height > 0));

        ScrollViewer scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        double maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        Require(maximum > 0, "The Downloads list has no scrollable extent.");
        long previous = await NextFrameAsync(window);
        double worst = 0;
        for (int step = 1; step <= 40; step++)
        {
            scroll.Offset = new Vector(scroll.Offset.X, maximum * step / 40);
            long timestamp = await NextFrameAsync(window);
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(previous, timestamp).TotalMilliseconds);
            previous = timestamp;
        }
        return (Stopwatch.GetElapsedTime(opened, painted).TotalMilliseconds, worst);
    }

    private static Task<long> NextFrameAsync(Window window)
    {
        var frame = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(
            () => frame.TrySetResult(Stopwatch.GetTimestamp()), DispatcherPriority.Render));
        return frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
