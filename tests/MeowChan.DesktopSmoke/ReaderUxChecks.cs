using System.Security.Cryptography;
using System.ComponentModel;
using System.Reflection;
using Pointer = Avalonia.Input.Pointer;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Texts = MeowChan.Desktop.Localization.Texts;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

internal static class ReaderUxChecks
{
    private static readonly ResourceId Hero = new("4chan", "g", "1000");
    internal static async Task SeedAsync(string profile, bool deletionFixture = false)
    {
        string media = Path.Combine(profile, "Reader media");
        Directory.CreateDirectory(media);
        using SKBitmap bitmap = new(1800, 1000);
        using (SKCanvas canvas = new(bitmap))
        {
            canvas.Clear(SKColors.LightSteelBlue);
            using SKPaint paint = new() { Color = SKColors.MidnightBlue, IsAntialias = true };
            using SKFont font = new(SKTypeface.Default, 64);
            canvas.DrawText("Readable saved media · 1800 × 1000", 70, 150, SKTextAlign.Left, font, paint);
            paint.StrokeWidth = 2;
            for (int x = 0; x < 1800; x += 20) canvas.DrawLine(x, 260, x, 900, paint);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = data.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(media, "reader.png"), bytes);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1, Entries = new Dictionary<string, object> { ["reader.png"] = new {
                MediaIdentifier = "shared", SourceUrl = "https://offline.invalid/reader.png", FileName = "reader.png",
                Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes)) } }
        }));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        for (int thread = 1000; thread < 1052; thread++)
        {
            ResourceId id = Hero with { Thread = thread.ToString() };
            CapturedPost[] posts = Enumerable.Range(thread, 55).Select((post, ordinal) => new CapturedPost(post.ToString(), ordinal,
                PostFieldPresence.All, Html: "<p>Reader UX post " + post + ". Saved text remains readable beside its media.</p>",
                Attachments: new[] { new CapturedAttachment(0, "shared", OriginalFileName: "reader.png") })).ToArray();
            string threadMedia = media;
            if (deletionFixture)
            {
                threadMedia = Path.Combine(profile, "Delete media " + thread);
                Directory.CreateDirectory(threadMedia);
                File.Copy(Path.Combine(media, "reader.png"), Path.Combine(threadMedia, "reader.png"));
                File.Copy(Path.Combine(media, ".meowchan-manifest.json"), Path.Combine(threadMedia, ".meowchan-manifest.json"));
                await File.WriteAllTextAsync(Path.Combine(threadMedia, "unrelated.txt"), "keep me");
            }
            posts = await StrictMediaFixture.BindAsync(threadMedia, id, posts);
            // The selection smoke re-registers 1000–1004 as watches. Keep those
            // archive directories out of the final page's permanent-deletion batch.
            DateTimeOffset captured = deletionFixture && thread is 1050 or 1051
                ? DateTimeOffset.UnixEpoch.AddDays(thread) : DateTimeOffset.UtcNow;
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/" + thread,
                "Reader UX " + thread, ThreadSourceState.Archived, captured, threadMedia, posts));
        }
        if (!deletionFixture) await ReaderStabilityChecks.SeedAsync(catalog, media);
        if (!deletionFixture) await ReaderPostWidthChecks.SeedAsync(catalog, media);
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_MEDIA_SIDEBAR_ONLY") == "1")
            await ReaderSidebarShortcutChecks.SeedAsync(catalog, media);
    }

    internal static async Task RunAsync(MainWindow window)
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_ARCHIVE_FILTER_SURFACE_ONLY") == "1")
        {
            await ArchiveFilterSurfaceChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_CONTINUOUS_ONLY") == "1")
        {
            await ReaderViewChecks.CheckLongThreadAsync(window);
            await ReaderViewChecks.CheckContinuousAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_TRANSITION_REVIEW") is "observe" or "1")
        {
            await GalleryTransitionReviewChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_SHORTCUT_CONTEXTS_ONLY") == "1")
        {
            await ReaderShortcutContextChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_HELP_REVIEW") is "observe" or "1")
        {
            await GalleryHelpReviewChecks.RunAsync(window);
            return;
        }
        // URSA-12 targeted real-window path, run only by the serialized validation worker.
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_GROUPS_ONLY") == "1")
        {
            await ReaderGroupChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_IDEAS_ONLY") == "1")
        {
            await ReaderIdeaChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_REPLIES_ONLY") == "1")
        {
            await ReaderRepliesChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_POST_FILTER_ONLY") == "1")
        {
            await ReaderPostFilterChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_RETURNS_ONLY") == "1")
        {
            await ReaderReturnChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_POST_WIDTH_ONLY") == "1")
        {
            await ReaderPostWidthChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_TYPOGRAPHY_ONLY") == "1")
        {
            await ReaderPostWidthChecks.RunTypographyAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_STABILITY_ONLY") == "1")
        {
            await ReaderStabilityChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_CONVERSATION_ONLY") == "1")
        {
            await ReaderConversationChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_DISPLAY_ONLY") == "1")
        {
            await ReaderDisplayChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_MEDIA_SIDEBAR_ONLY") == "1")
        {
            List<Exception> failures = new();
            foreach (Func<Task> scene in new Func<Task>[] {
                () => ReaderGalleryShortcutParityChecks.RunAsync(window),
                () => ReaderSidebarShortcutChecks.RunAsync(window),
                () => ReaderMediaSidebarChecks.RunAsync(window) })
            {
                try { await scene(); }
                catch (Exception error) { failures.Add(error); Console.WriteLine("SMOKE reader sidebar independent scene failed: " + error); }
            }
            if (failures.Count > 0) throw new AggregateException("Reader sidebar scenes completed with failures", failures);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_INLINE_VIDEO_ONLY") == "1")
        {
            await ReaderInlineVideoChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_VIEW_ONLY") == "1")
        {
            await ReaderViewChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_QUICK_SETTINGS_ONLY") == "1")
        {
            await ReaderQuickSettingsChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_THREAD_MENU_ONLY") == "1")
        {
            await ReaderThreadMenuChecks.RunAsync(window);
            return;
        }
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_TOOLBAR_ONLY") == "1")
        {
            await ReaderToolbarChecks.RunAsync(window);
            await ReaderToolbarChecks.CheckContinueFromHiddenListAsync(window, Hero);
            return;
        }
        window.Width = 1520; window.Height = 920;
        // Exercise the hidden ArchivePage before it has ever been navigated to.
        await CheckDownloadOriginAsync(window);
        // The export subfixture switches modes and restores its observed native
        // geometry, which may have been fitted to a small runner desktop. Set
        // this independent wide reader-layout scene after that fixture returns.
        window.Width = 1520; window.Height = 920;
        try
        {
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 1520, 920));
        }
        finally
        {
            Console.WriteLine($"SMOKE wide reader geometry: target=1520x920, requested={window.Width}x{window.Height}, client={window.Bounds.Size}, frame={window.FrameSize}, minimum={window.MinWidth}x{window.MinHeight}, scale={window.RenderScaling}, screen={window.Screens.ScreenFromWindow(window)?.WorkingArea}.");
        }
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.FindControl<ListBox>("ArchiveThreads")!.ItemCount > 0);
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Reader UX";
        page.FindControl<ComboBox>("ArchiveSort")!.SelectedIndex = 2;
        await page.ApplySearchAsync();
        await CheckArchiveThreadFavoritesAsync(window, page);
        page.FindControl<ListBox>("ArchiveThreads")!.SelectedIndex = 0;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id == Hero);
        await CheckEmbeddedArchiveFooterAsync(window, page);
        await ReaderPointerChecks.RunAsync(window, page, large: false);
        await ArchiveFilterSurfaceChecks.RunAsync(window);
        await ArchiveListWidthChecks.RunAsync(window);
        await ArchiveSavedMediaPosterChecks.RunAsync(window);
        Click(page.FindControl<Button>("ArchiveReadPosts")!);
        ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
        await Program.WaitUntilAsync(() => reader.IsVisible && !page.IsBusy && SelectedPost(page) == "1000");
        await page.MediaLoadTask;
        await CheckDetachedReaderIconsAsync(window, page, reader);
        await CheckReaderThreadFavoritesAsync(window, page);
        await ReaderInteractionChecks.RunAsync(window, page);
        await ReaderPointerChecks.RunAsync(window, page, large: true);
        await ReaderIdeaChecks.RunAsync(window);
        await ReaderNavigationOverlayChecks.RunAsync(window, page);
        if (Environment.GetEnvironmentVariable("MEOWCHAN_READER_NAVIGATION_ONLY") == "1")
        {
            Console.WriteLine("SMOKE scoped reader navigation overlay: completed real reader setup and responsive overlay/last-post matrix; remaining reader-ux groups not run.");
            return;
        }
        await ReaderViewChecks.CheckContinuousAsync(window);
        await CheckOwnedNavigationAsync(window, page, reader);
        await RunFreshGalleryRoundtripAsync(window, page, reader);
        await CheckListGalleryReturnAsync(window, page, reader);
        await ReaderReturnChecks.RunAsync(window);
        await ReaderStabilityChecks.RunAsync(window);
        await ReaderGroupChecks.RunAsync(window);
        Console.WriteLine("SMOKE reader UX: full-window ownership, readable media, real arrow routing, continuous post list, frozen thread navigation, A→D return, zoom, Tab and list-origin restore passed.");
    }

    internal static WindowStartupFit SetFittedReaderWindow(MainWindow window, Size desired)
    {
        Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
            ?? throw new InvalidOperationException("Reader journey fixture has no native screen.");
        Size client = window.ClientSize;
        Size frame = window.FrameSize ?? client;
        WindowStartupFit target = WindowStartupGeometry.Fit(
            desired,
            new Size(desired.Width + Math.Max(0, frame.Width - client.Width),
                desired.Height + Math.Max(0, frame.Height - client.Height)),
            new Size(window.MinWidth, window.MinHeight), screen.WorkingArea, window.RenderScaling,
            window.Position, WindowStartupGeometry.NormalFrameInsetPixels);
        window.Width = target.Client.Width;
        window.Height = target.Client.Height;
        window.Position = target.Position;
        return target;
    }

    internal static async Task RunJourneyAsync(MainWindow window, string id)
    {
        // Each scoped journey starts from its own real archive query and opened reader.
        WindowStartupFit target = SetFittedReaderWindow(window, new Size(1520, 920));
        try
        {
            await Program.WaitUntilAsync(() =>
            {
                // Native window resizes can update Bounds one dispatcher turn after
                // the request. Re-measure after layout so macOS does not report a
                // stale client size during the transition.
                window.UpdateLayout();
                return PresentationChecks.MatchesRequestedSize(
                    window, target.Client.Width, target.Client.Height);
            });
        }
        finally
        {
            Console.WriteLine($"SMOKE reader journey geometry: target={target.Client.Width}x{target.Client.Height}; "
                + $"requested={window.Width}x{window.Height}; client={window.Bounds.Size}; frame={window.FrameSize}; "
                + $"minimum={window.MinWidth}x{window.MinHeight}; scale={window.RenderScaling}; "
                + $"screen={window.Screens.ScreenFromWindow(window)?.WorkingArea}.");
        }
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.FindControl<ListBox>("ArchiveThreads")!.ItemCount > 0);
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Reader UX";
        page.FindControl<ComboBox>("ArchiveSort")!.SelectedIndex = 2;
        await page.ApplySearchAsync();
        page.FindControl<ListBox>("ArchiveThreads")!.SelectedIndex = 0;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id == Hero);
        Click(page.FindControl<Button>("ArchiveReadPosts")!);
        ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
        await Program.WaitUntilAsync(() => reader.IsVisible && !page.IsBusy && SelectedPost(page) == "1000");
        await page.MediaLoadTask;
        switch (id)
        {
            case "reader-owned-navigation": await CheckOwnedNavigationAsync(window, page, reader); break;
            case "reader-gallery-roundtrip": await RunFreshGalleryRoundtripAsync(window, page, reader); break;
            case "reader-list-gallery-return":
                Click(page.FindControl<Button>("ArchiveCloseReader")!);
                await Program.WaitUntilAsync(() => !reader.IsVisible);
                await CheckListGalleryReturnAsync(window, page, reader);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown reader journey.");
        }
    }

    internal static Control FocusSelectedPost(Window window)
    {
        var posts = window.GetVisualDescendants().OfType<ListBox>().Single(list =>
            list.IsEffectivelyVisible && AutomationProperties.GetAutomationId(list) == "ArchivePosts");
        window.UpdateLayout();
        if (posts.SelectedItem is not ArchivePostRow post || posts.ContainerFromItem(post) is not Control card)
            throw new InvalidOperationException("The selected reader post has no visible card.");
        Require(card.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), card),
            "The selected post did not receive keyboard focus: " + post.Id);
        return card;
    }

    private static async Task PressPostArrowAsync(Window window, ArchivePage page, Key key)
    {
        PressKey(FocusSelectedPost(window), key);
        await page.ReaderNavigationTask;
    }

    private static async Task CheckOwnedNavigationAsync(MainWindow window, ArchivePage page, ContentControl reader)
    {
        await Program.WaitUntilAsync(() => reader.GetVisualDescendants().OfType<ArchiveAttachmentView>()
            .Any(view => view.Thumbnail.Source is Bitmap bitmap && bitmap.PixelSize.Width > 240));
        await CheckOverlayChromeAsync(window, reader);
        Require(HostsLargeReader(reader, page), "Reader pane has the wrong owner.");
        Program.CaptureWindow(window, "smoke-reader-initial.png");
        Click(page.FindControl<Button>("ExportArchiveButton")!);
        await Program.WaitUntilAsync(() => page.FindControl<Border>("ArchiveExportDialog")!.IsVisible);
        Require(page.FindControl<Border>("ArchiveExportDialog")!.GetVisualAncestors().Contains(reader), "Export dialog was hidden behind the reader.");
        Click(page.FindControl<Button>("ArchiveExportClose")!);
        object? postRows = page.FindControl<ListBox>("ArchivePosts")!.ItemsSource;
        await page.FocusPostAsync("1049");
        await PressPostArrowAsync(window, page, Key.Down);
        await Program.WaitUntilAsync(() => SelectedPost(page) == "1050");
        Require(ReferenceEquals(postRows, page.FindControl<ListBox>("ArchivePosts")!.ItemsSource),
            "Reader Down replaced the continuous list at the former page break.");
        await PressPostArrowAsync(window, page, Key.Up);
        await Program.WaitUntilAsync(() => SelectedPost(page) == "1049");
        await Program.WaitUntilAsync(() => page.FindControl<Button>("ReaderNextThread")!.IsEnabled);
        await PressPostArrowAsync(window, page, Key.Right);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1001");
        await PressPostArrowAsync(window, page, Key.Left);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id == Hero);
        await page.LoadThreadAsync(Hero with { Thread = "1049" });
        await page.FocusPostAsync("1049");
        await PressPostArrowAsync(window, page, Key.Right);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1050");
        await PressPostArrowAsync(window, page, Key.Right);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1051");
        await PressPostArrowAsync(window, page, Key.Right);
        Require(page.CurrentThread?.Summary.Id.Thread == "1051" && !page.FindControl<Button>("ReaderNextThread")!.IsEnabled,
            "Reader wrapped beyond the frozen query's final thread.");
        await page.LoadThreadAsync(Hero);
        await page.FocusPostAsync("1000");
        await page.MediaLoadTask;
    }

    private static async Task CheckGalleryRoundtripAsync(MainWindow window, ArchivePage page, ContentControl reader)
    {
        ArchiveAttachmentView inline = reader.GetVisualDescendants().OfType<ArchiveAttachmentView>()
            .First(view => view.DataContext is ArchiveAttachmentRow);
        Click(inline.PreviewButton);
        ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
        await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.GetVisualDescendants().OfType<Image>()
            .Any(image => image.Source is Bitmap));
        GalleryViewer viewer = (GalleryViewer)gallery.Content!;
        await GalleryCaptionChecks.RunAsync(window, viewer, video: false);
        await CheckOverlayChromeAsync(window, gallery);
        await WindowChromeChecks.RunAsync(window);
        await CheckSmallOverlayChromeAsync(window, gallery);
        for (int step = 0; step < 3; step++) PressKey(GalleryButton(viewer, "GalleryNext"), Key.Right);
        await Program.WaitUntilAsync(() => viewer.CaptureState().PostId == "1003");
        await Program.WaitUntilAsync(() => GalleryButton(viewer, "GalleryActual").IsEnabled);
        await CheckZoomAsync(window, viewer);
        Click(GalleryButton(viewer, "GalleryPlus"));
        GalleryViewerState zoom = viewer.CaptureState();
        Click(GalleryButton(viewer, "GalleryToggleContext"));
        await Program.WaitUntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryReadPost"));
        // Playback settings also contain ComboBoxes; this key-ownership check targets
        // the post association selector, not the playback-mode choice.
        ComboBox association = viewer.GetGalleryVisualDescendants().OfType<ComboBox>()
            .Single(control => control.Name == "GalleryPostAssociation");
        PressKey(association, Key.Right);
        Require(viewer.CaptureState().PostId == "1003", "Gallery shortcut captured the association selector's key.");
        Click(GalleryButton(viewer, "GalleryReadPost"));
        await Program.WaitUntilAsync(() => !gallery.IsVisible && SelectedPost(page) == "1003");
        Click(page.FindControl<Button>("ArchiveGalleryReturn")!);
        Require(ReferenceEquals(viewer, gallery.Content) && viewer.CaptureState().PostId == "1003", "Reader return lost the media session.");
        Require(Math.Abs(viewer.CaptureState().PhysicalZoom - zoom.PhysicalZoom) < 1e-8, "Reader return lost image zoom.");
        Click(GalleryButton(viewer, "GalleryClose"));
        await Program.WaitUntilAsync(() => !gallery.IsVisible && SelectedPost(page) == "1003");
        Require(reader.IsVisible, "Reader-origin gallery close left the large reader.");
        ListBox postList = reader.GetVisualDescendants().OfType<ListBox>()
            .Single(list => AutomationProperties.GetAutomationId(list) == "ArchivePosts");
        await Program.WaitUntilAsync(() => window.FocusManager!.GetFocusedElement() is Visual focused && postList.IsVisualAncestorOf(focused));
        await Program.WaitUntilAsync(() => reader.GetVisualDescendants().OfType<ArchiveAttachmentView>().Any(view =>
            view.Thumbnail.Source is Bitmap loaded && loaded.PixelSize.Width > 240
            && view.GetVisualAncestors().OfType<ListBoxItem>().Any(item => item.DataContext is ArchivePostRow post && post.Id == "1003")));
        window.UpdateLayout();
        ListBoxItem targetPost = postList.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.DataContext is ArchivePostRow post && post.Id == "1003");
        double targetTop = targetPost.TranslatePoint(default, postList)!.Value.Y;
        Require(targetTop >= -40 && targetTop < postList.Bounds.Height / 2,
            "Loading large previews scrolled the returned post out of view.");
        Program.CaptureWindow(window, "smoke-reader-current-post.png");
        RawKeyboardInput.Press(window, Key.Down);
        await page.ReaderNavigationTask;
        Require(reader.IsVisible && SelectedPost(page) == "1004",
            "Down did not move to the next post after returning to the reader.");
        Console.WriteLine("SMOKE reader-origin gallery return: Down moved to the next post in the large reader.");
        ArchiveAssetRow savedAsset = page.FindControl<DataGrid>("ArchiveMediaGrid")!.ItemsSource.Cast<ArchiveAssetRow>().First();
        GalleryEntry unassigned = new(new GalleryAssetKey(Hero, savedAsset.Manifest.Directory, savedAsset.Asset.AssetId),
            savedAsset.Manifest, savedAsset.Asset, null, null, false, true);
        string? retainedAnchor = TopPost(page);
        string? retainedSelection = SelectedPost(page);
        await window.OpenMediaGalleryLaidOutAsync(new[] { unassigned }, unassigned.EntryKey);
        viewer = (GalleryViewer)gallery.Content!;
        Require(viewer.CaptureState().PostId == null, "Unassigned medium acquired an invented post association.");
        Click(GalleryButton(viewer, "GalleryClose"));
        await Program.WaitUntilAsync(() => reader.IsVisible && TopPost(page) == retainedAnchor && SelectedPost(page) == retainedSelection
            && window.FocusManager!.GetFocusedElement() is Visual anchorFocus
            && postList.IsVisualAncestorOf(anchorFocus));
        page.FindControl<Button>("ArchiveCloseReader")!.Focus();
        for (int i = 0; i < 24; i++)
        {
            window.FocusManager.TryMoveFocus(NavigationDirection.Next);
            Require(window.FocusManager.GetFocusedElement() is Visual focus && focus.GetVisualAncestors().Contains(reader),
                "Tab escaped the full-window reader.");
        }
        Click(page.FindControl<Button>("ArchiveCloseReader")!);
        Require(!page.FindControl<WrapPanel>("ReaderNavigation")!.IsVisible
            && page.FindControl<ListBox>("ArchivePosts")!.Margin == default
            && page.FindControl<TabControl>("ArchiveContentTabs")!.Margin == default,
            "Embedded archive retained the reader overlay or its reserved content band.");
        Require(!reader.IsVisible && page.FindControl<Grid>("ArchiveReaderPane")!.Parent == page.FindControl<Grid>("ArchiveSplit"),
            "Closing reader did not return control ownership.");
    }

    private static async Task RunFreshGalleryRoundtripAsync(MainWindow window, ArchivePage page, ContentControl reader)
    {
        // A fresh profile clicks media into the sidebar by default. This
        // journey tests the gallery route, not that separate sidebar choice.
        // Pin the input preference explicitly (as ReaderInteractionChecks
        // does), never the gallery/post/zoom outcome; restore it even on failure.
        ReaderMediaPreferences mediaBefore = page.ReaderMedia;
        bool overlayBefore = window.SessionHost.Config.GalleryOverlayControls;
        bool autoHideBefore = window.SessionHost.Config.GalleryAutoHideControls;
        Exception? failureBeforeCleanup = null;
        try
        {
            // GalleryCaptionChecks is the docked scene: it requires tools
            // below the viewport and still visible after 4.2 seconds idle.
            // Overlay/autohide has its own journeys; choose the docked input
            // through the real settings owner before creating this gallery.
            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.GalleryOverlayControls = false;
                config.GalleryAutoHideControls = false;
            });
            ReaderSmokeSetup.Choose(page, ReaderMediaClickMode.Gallery);
            // MediaLoadTask completes the manifest scan, not the realized
            // attachment's decode/layout. The old prefix had already waited
            // for a large preview before arriving at this real button click.
            await Program.WaitUntilAsync(() => reader.GetVisualDescendants().OfType<ArchiveAttachmentView>()
                .FirstOrDefault(view => view.DataContext is ArchiveAttachmentRow) is { } first
                && first.Thumbnail.Source is Bitmap bitmap && bitmap.PixelSize.Width > 240
                && first.PreviewButton.IsEffectivelyVisible && first.PreviewButton.IsEffectivelyEnabled
                && first.PreviewButton.Bounds.Width > 0 && first.PreviewButton.Bounds.Height > 0);
            Console.WriteLine($"SMOKE scoped gallery-roundtrip setup: click mode {mediaBefore.Video.Mode} → {page.ReaderMedia.Video.Mode}; "
                + $"controls overlay {overlayBefore} → {window.SessionHost.Config.GalleryOverlayControls}; "
                + "first actual preview has a large decoded bitmap and a visible enabled button; single-click gallery journey follows.");
            await CheckGalleryRoundtripAsync(window, page, reader);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                try
                {
                    await window.SessionHost.SaveViewPreferencesAsync(config =>
                    {
                        config.GalleryOverlayControls = overlayBefore;
                        config.GalleryAutoHideControls = autoHideBefore;
                    });
                }
                finally { ReaderSmokeSetup.Restore(page, mediaBefore); }
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in scoped gallery roundtrip: " + exception));
        }
    }

    private static async Task CheckListGalleryReturnAsync(MainWindow window, ArchivePage page, ContentControl reader)
    {
        ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
        ListBox results = page.GetVisualDescendants().OfType<ListBox>()
            .Single(list => AutomationProperties.GetAutomationId(list) == "ArchiveThreads");
        TextBox search = page.GetVisualDescendants().OfType<TextBox>()
            .Single(input => AutomationProperties.GetAutomationId(input) == "ArchiveSearchText");
        ActionToolBar resultActions = page.GetVisualDescendants().OfType<ActionToolBar>()
            .Single(bar => AutomationProperties.GetAutomationId(bar) == "ArchiveResultActions");
        Button resultsGallery = resultActions.Items.OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "ArchiveResultsGallery");
        Click(page.FindControl<Button>("NextThreadsButton")!);
        await Program.WaitUntilAsync(() => !page.IsBusy && results.ItemCount == 2);
        Ursa.Controls.Pagination pager = page.FindControl<Ursa.Controls.Pagination>("ArchiveResultsPagination")!;
        int? listPage = pager.CurrentPage;
        double? originalSplit = page.ArchiveSplitPreference;
        ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
        try
        {
            foreach (var (width, fromMenu) in new[] { (1000d, true), (270d, true), (1000d, false) })
            {
                page.ArchiveSplitPreference = width;
                if (!fromMenu)
                {
                    ToolbarLayout layout = new(ToolbarLabels.Text, [], [new("archive.results.gallery", ToolbarPlacement.Bar, true)]);
                    ToolbarCustomization.Load(originalLayouts.With("ArchiveResultActions", layout).Format());
                    page.ApplyToolbarLayouts();
                }
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

                var selected = (ArchiveThreadRow)results.Items[0]!;
                results.SelectedItem = selected;
                await Program.WaitUntilAsync(() => !page.IsBusy);
                await page.MediaLoadTask;
                ScrollViewer scroll = results.Scroll as ScrollViewer
                    ?? throw new InvalidOperationException("The archive results have no scroll viewer.");
                double listOffset = scroll.Offset.Y;
                ItemsControl? menu = null;
                GalleryViewer viewer;
                if (fromMenu)
                {
                    Require(ActionToolBar.IsOmitted(resultsGallery) && resultActions.OverflowHost?.Children.Contains(resultsGallery) != true,
                        $"The {width}-DIP results pane duplicated the gallery action outside the Archive menu.");
                    ItemsControl archiveMenu = SmokeActionClick.OpenArchiveMenu(page);
                    menu = archiveMenu;
                    await Program.WaitUntilAsync(() => SmokeActionClick.IsOpen(archiveMenu));
                    MenuItem action = archiveMenu.Items.OfType<MenuItem>()
                        .Single(item => AutomationProperties.GetAutomationId(item) == "gallery.open-results");
                    await Program.WaitUntilAsync(() => GalleryActionIsReachable(action),
                        () => $"Gallery entry at {width} DIP: bounds={action.Bounds}, root={TopLevel.GetTopLevel(action)}");
                    viewer = await EnterListGalleryAsync(window, gallery, archiveMenu, action, width);
                }
                else
                {
                    await Program.WaitUntilAsync(() => !resultActions.IsInOverflow(resultsGallery)
                        && resultActions.IsVisualAncestorOf(resultsGallery) && GalleryActionIsReachable(resultsGallery),
                        () => $"Pinned results gallery at {width} DIP: bounds={resultsGallery.Bounds}, visible={resultsGallery.IsEffectivelyVisible}.");
                    Require(resultsGallery.Focus(NavigationMethod.Tab) && resultsGallery.IsFocused,
                        "The pinned results gallery button could not receive focus.");
                    SmokeActionClick.Execute(resultsGallery);
                    await Program.WaitUntilAsync(() => gallery is { IsVisible: true, Content: GalleryViewer }
                        && gallery.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap));
                    viewer = (GalleryViewer)gallery.Content!;
                }
                if (!viewer.CaptureState().ContextOpen) Click(GalleryButton(viewer, "GalleryToggleContext"));
                await Program.WaitUntilAsync(() => viewer.CaptureState().ContextOpen
                    && viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryReadPost"
                        && button.IsEffectivelyVisible && button.IsEffectivelyEnabled));
                Click(GalleryButton(viewer, "GalleryReadPost"));
                await Program.WaitUntilAsync(() => reader.IsVisible && !gallery.IsVisible && !page.IsBusy);
                Click(page.FindControl<Button>("ArchiveGalleryReturn")!);
                Require(gallery.IsVisible && ReferenceEquals(gallery.Content, viewer),
                    "Reader return did not bring back the same list-origin gallery.");
                Click(GalleryButton(viewer, "GalleryClose"));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

                // Release plan §1 P2: result actions return to the selected row or the results list.
                Require(!reader.IsVisible && !gallery.IsVisible && pager.CurrentPage == listPage && search.Text == "Reader UX",
                    "List-origin gallery close lost the search or page.");
                Require(results.SelectedItems!.OfType<ArchiveThreadRow>().Select(row => row.Summary.Id).SequenceEqual([selected.Summary.Id]),
                    "List-origin gallery close changed the selected result.");
                Require(Math.Abs(scroll.Offset.Y - listOffset) <= 1,
                    $"List-origin gallery close changed the results scroll position at {width} DIP: {listOffset} → {scroll.Offset.Y}.");
                Require(menu == null || !SmokeActionClick.IsOpen(menu), "Returning from the list-origin gallery reopened the Archive menu.");
                Control? focus = window.FocusManager?.GetFocusedElement() as Control;
                string focusState = $"type={focus?.GetType().Name}; id={focus?.Name}; bounds={focus?.Bounds}; "
                    + $"visible={focus?.IsEffectivelyVisible}; focusable={focus?.Focusable}; inResults={focus != null && results.IsVisualAncestorOf(focus)}";
                Require(focus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }
                    && ReferenceEquals(TopLevel.GetTopLevel(focus), window) && focus.Bounds.Width > 0 && focus.Bounds.Height > 0
                    && (ReferenceEquals(focus, results) || focus is ListBoxItem row && results.IsVisualAncestorOf(row)
                        && row.DataContext is ArchiveThreadRow focused && focused.Summary.Id == selected.Summary.Id),
                    $"List-origin focus did not return to the selected row or results list at {width} DIP. {focusState}.");
                ResourceId next = ((ArchiveThreadRow)results.Items[1]!).Summary.Id;
                RawKeyboardInput.Press(window, Key.Down);
                await Program.WaitUntilAsync(() => results.SelectedItem is ArchiveThreadRow row && row.Summary.Id == next,
                    () => $"Down did not move the restored results selection at {width} DIP.");
                Console.WriteLine($"SMOKE list-origin round trip: width={width}, origin={(fromMenu ? "Archive menu" : "results toolbar")}, "
                    + $"focus={focus?.GetType().Name}, preserved search/page/selection and moved to the next result.");
            }
        }
        finally
        {
            page.ArchiveSplitPreference = originalSplit;
            ToolbarCustomization.Load(originalLayouts.Format());
            page.ApplyToolbarLayouts();
        }
    }

    private static async Task<GalleryViewer> EnterListGalleryAsync(Window window, ContentControl gallery,
        ItemsControl menu, MenuItem action, double width)
    {
        Require(action.Command?.CanExecute(action.CommandParameter) == true,
            "The list-origin gallery entry has no executable command.");
        Require(action.Focus(NavigationMethod.Tab) && action.IsFocused,
            "The list-origin gallery entry could not receive focus.");

        int commandActivations = 0, galleryMounts = 0;
        void ObserveActivation(object? sender, RoutedEventArgs args)
        {
            // MenuItem.OnClick handles this event after executing its bound command.
            if (args.Handled && ReferenceEquals(args.Source, action)) commandActivations++;
        }
        void ObserveGallery(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == ContentControl.ContentProperty && gallery.Content is GalleryViewer) galleryMounts++;
        }

        action.AddHandler(MenuItem.ClickEvent, ObserveActivation, RoutingStrategies.Bubble, handledEventsToo: true);
        gallery.PropertyChanged += ObserveGallery;
        try
        {
            RawKeyboardInput.Press(TopLevel.GetTopLevel(action)!, Key.Enter);
            await Program.WaitUntilAsync(() => !SmokeActionClick.IsOpen(menu),
                () => $"Enter did not dismiss the Archive menu at {width} DIP. Command activations: {commandActivations}.");
            Require(commandActivations == 1,
                $"One Enter at {width} DIP executed the list-origin gallery command {commandActivations} times.");
            await Program.WaitUntilAsync(() => gallery is { IsVisible: true, Content: GalleryViewer }
                && gallery.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap),
                () => $"The gallery opened by Enter at {width} DIP did not show an image. Gallery mounts: {galleryMounts}.");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(commandActivations == 1 && galleryMounts == 1,
                $"One Enter at {width} DIP must execute one command and mount one gallery, got {commandActivations} and {galleryMounts}.");
            return (GalleryViewer)gallery.Content!;
        }
        finally
        {
            gallery.PropertyChanged -= ObserveGallery;
            action.RemoveHandler(MenuItem.ClickEvent, ObserveActivation);
        }
    }

    private static bool GalleryActionIsReachable(Control action)
    {
        if (!action.IsEffectivelyVisible || !action.IsEffectivelyEnabled
            || TopLevel.GetTopLevel(action) is not { IsVisible: true } root) return false;
        Point? center = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), root);
        return center.HasValue && root.InputHitTest(center.Value) is Visual hit
            && hit.GetSelfAndVisualAncestors().Contains(action);
    }

    internal static async Task CheckOverlayChromeAsync(MainWindow window, ContentControl overlay)
    {
        object? evidence = null;
        bool Check()
        {
            window.UpdateLayout();
            Control header = window.FindControl<Grid>("WorkspaceTitleBar")!;
            // The title grid is the header's content, excluding its bottom border.
            // At 150%, that 1 DIP border rounds to 2 physical pixels (1 1/3 DIP).
            // Overlay row 1 starts after the complete header, not after its content.
            Border headerFrame = header.Parent as Border
                ?? throw new InvalidOperationException("Workspace title bar no longer belongs to its header border.");
            Point? top = overlay.TranslatePoint(default, window);
            Point? headerTop = header.TranslatePoint(default, window);
            Point? headerBottom = headerFrame.TranslatePoint(new Point(0, headerFrame.Bounds.Height), window);
            double? yDelta = top?.Y - headerBottom?.Y;
            double widthDelta = overlay.Bounds.Width - window.ClientSize.Width;
            double? bottomDelta = top?.Y + overlay.Bounds.Height - window.ClientSize.Height;
            bool visible = overlay.IsEffectivelyVisible;
            bool translated = top.HasValue && headerBottom.HasValue;
            bool aligned = yDelta is double y && Math.Abs(y) <= 1;
            bool fullWidth = Math.Abs(widthDelta) <= 1;
            bool fullHeight = bottomDelta is double bottom && Math.Abs(bottom) <= 1;
            evidence = new { overlay.Name, visible, translated, aligned, fullWidth, fullHeight,
                origin = top?.ToString(), bounds = overlay.Bounds.ToString(), headerOrigin = headerTop?.ToString(),
                headerBounds = header.Bounds.ToString(), client = window.ClientSize.ToString(),
                headerFrameBounds = headerFrame.Bounds.ToString(), headerBottom = headerBottom?.ToString(),
                windowBounds = window.Bounds.ToString(), window.RenderScaling,
                physicalClient = PixelSize.FromSize(window.ClientSize, window.RenderScaling).ToString(),
                yDelta, widthDelta, bottomDelta, toleranceDip = 1 };
            return visible && translated && aligned && fullWidth && fullHeight;
        }
        try { await Program.WaitUntilAsync(Check); }
        catch
        {
            Console.Error.WriteLine("SMOKE overlay FAIL: " + JsonSerializer.Serialize(evidence));
            Program.CaptureWindow(window, "smoke-overlay-failure-" + overlay.Name + ".png");
            throw;
        }
        Console.WriteLine("SMOKE overlay PASS: " + JsonSerializer.Serialize(evidence));
        await WindowChromeChecks.CheckReachableAsync(window);
    }

    private static async Task CheckArchiveThreadFavoritesAsync(MainWindow window, ArchivePage page)
    {
        string originalLayout = page.ArchiveLayoutPreference;
        Exception? failureBeforeCleanup = null;
        try
        {
            foreach (string layout in new[] { "List", "Table" })
            {
                SmokeActionClick.SetArchiveView(page, layout);
                await Program.WaitUntilAsync(() => page.ArchiveLayoutPreference == layout);
                DataGrid table = page.FindControl<DataGrid>("ArchiveThreadTable")!;
                ListBox cards = page.FindControl<ListBox>("ArchiveThreads")!;
                ArchiveThreadRow[] rows = table.ItemsSource.Cast<ArchiveThreadRow>().Take(2).ToArray();
                Require(rows.Length == 2 && rows.All(row => !window.SessionHost.GetThreadFavorites().Contains(row.Summary.Id)),
                    "Thread-favorite fixture must start with two unmarked threads.");
                Control surface = layout == "Table" ? table : cards;
                void Select(ArchiveThreadRow row)
                {
                    if (layout == "Table") { table.SelectedItems.Clear(); table.SelectedItem = row; }
                    else { cards.SelectedItems!.Clear(); cards.SelectedItem = row; }
                }
                Select(rows[0]);
                await Program.WaitUntilAsync(() => !page.IsBusy);
                void TraceVisibility(string stage)
                {
                    object Describe(Control control) => new { type = control.GetType().Name, control.Name,
                        control.IsVisible, control.IsEffectivelyVisible, bounds = control.Bounds.ToString() };
                    Console.WriteLine("SMOKE thread-favorite visibility: " + JsonSerializer.Serialize(new
                    {
                        stage, layout, preference = page.ArchiveLayoutPreference,
                        requestedWidth = window.Width, requestedHeight = window.Height,
                        client = window.ClientSize.ToString(), page = window.SelectedPage.ToString(),
                        listPane = Describe(page.FindControl<Grid>("ArchiveListPane")!),
                        readerPane = Describe(page.FindControl<Grid>("ArchiveReaderPane")!),
                        activeSurface = Describe(surface), cards = Describe(cards), table = Describe(table),
                        cardItems = cards.ItemCount, tableItems = table.ItemsSource.Cast<object>().Count(),
                        expectedId = rows[0].Summary.Id,
                        realizedStars = window.GetVisualDescendants().OfType<ArchiveThreadFavoriteButton>().Select(button => new
                        {
                            rowId = (button.DataContext as ArchiveThreadRow)?.Summary.Id,
                            contextType = button.DataContext?.GetType().Name, control = Describe(button),
                            ancestors = button.GetVisualAncestors().OfType<Control>().Select(Describe).ToArray()
                        }).ToArray()
                    }));
                }
                TraceVisibility("before-wait");
                try
                {
                    await Program.WaitUntilAsync(() => surface.GetVisualDescendants().OfType<ArchiveThreadFavoriteButton>()
                        .Any(button => button.IsEffectivelyVisible && button.DataContext is ArchiveThreadRow row && row.Summary.Id == rows[0].Summary.Id));
                }
                catch
                {
                    TraceVisibility("failed-wait");
                    Program.CaptureWindow(window, "smoke-thread-favorite-visibility-" + layout.ToLowerInvariant() + "-failure.png");
                    throw;
                }
                surface.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
                ContextMenu? menu = null;
                await Program.WaitUntilAsync(() => (menu = layout == "Table" ? table.ContextMenu : cards.GetVisualDescendants()
                    .OfType<Control>().Select(control => control.ContextMenu).FirstOrDefault(candidate => candidate?.IsOpen == true))?.IsOpen == true);
                MenuItem star = menu!.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "thread.favorite-toggle"));
                string frozenLabel = star.Header!.ToString()!;
                Select(rows[1]);
                await Program.WaitUntilAsync(() => !page.IsBusy);
                // The label names no thread (AR-02: the right-clicked row is the target); the frozen lead shows in what the command then does.
                Require(Equals(star.Header, frozenLabel) && !frozenLabel.Contains(rows[0].Summary.Id.Thread!, StringComparison.Ordinal),
                    layout + " thread-favorite menu lost its frozen lead label or repeats the target.");
                Require(star.Command?.CanExecute(null) == true, layout + " thread-favorite menu is unexpectedly disabled.");
                star.Command!.Execute(null);
                await Program.WaitUntilAsync(() => window.SessionHost.GetThreadFavorites().Contains(rows[0].Summary.Id));
                // The store is visible before the command's capture and UI continuation finish.
                // Wait for the active surface to display the mark and leave its pending state.
                await Program.WaitUntilAsync(() => surface.GetVisualDescendants().OfType<ArchiveThreadFavoriteButton>().Any(button =>
                    button.IsEffectivelyVisible && button.IsEnabled
                    && button.DataContext is ArchiveThreadRow row && row.Summary.Id == rows[0].Summary.Id
                    && MeowChan.Desktop.Controls.FavoriteStar.MarkOf(button.Content) == true));
                Require(!window.SessionHost.GetThreadFavorites().Contains(rows[1].Summary.Id),
                    layout + " thread-favorite menu targeted the changed selection instead of its frozen lead.");
                Require(surface.GetVisualDescendants().OfType<ArchiveThreadFavoriteButton>().Any(button =>
                    button.DataContext is ArchiveThreadRow row && row.Summary.Id == rows[0].Summary.Id
                    && MeowChan.Desktop.Controls.FavoriteStar.MarkOf(button.Content) == true), layout + " row did not display the committed star.");
                menu.Close();
                await window.SessionHost.SetThreadFavoriteAsync(rows[0].Summary.Id, false);
                await page.ActivateAsync();
            }
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                SmokeActionClick.SetArchiveView(page, originalLayout);
                await Program.WaitUntilAsync(() => page.ArchiveLayoutPreference == originalLayout);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderUxChecks: " + exception));
        }
        Console.WriteLine("SMOKE thread favorites: list/table stars and captured context lead passed.");
    }

    private static async Task CheckReaderThreadFavoritesAsync(MainWindow window, ArchivePage page)
    {
        string originalLanguage = Texts.Language;
        Config original = window.SessionHost.Config.Clone();
        var mediaBefore = window.SessionHost.GetFavorites().ToArray();
        var bookmarksBefore = await window.SessionHost.ReadPostBookmarksAsync();
        ResourceId id = page.CurrentThread!.Summary.Id;
        const string favoriteCommand = "thread.favorite-toggle";
        Button threadMenu = page.FindControl<Button>("ReaderThreadOpen")!;
        ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
        bool Marked() => window.SessionHost.GetThreadFavorites().Contains(id);
        Require(!Marked(), "Thread-favorite reader fixture must start unmarked.");
        Exception? failureBeforeCleanup = null;
        try
        {
            foreach (string language in new[] { "de", "en" })
            {
                Texts.SetLanguage(language);
                await page.ReaderLocalizationTask;
                await ToggleFromMenuAsync("archive.threadFavorite.add");
                await Program.WaitUntilAsync(Marked);
                await ToggleFromMenuAsync("archive.threadFavorite.remove");
                await Program.WaitUntilAsync(() => !Marked());
            }
            Config customized = original.Clone();
            customized.ShortcutBindings = customized.ShortcutBindings.Set(favoriteCommand, [ShortcutGesture.Parse("Primary+Shift+F9")]);
            long revision = ShortcutService.Revision;
            await window.SessionHost.ApplySettingsAsync(customized);
            await Program.WaitUntilAsync(() => ShortcutService.Revision > revision);
            Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
            Button openGallery = page.FindControl<Button>("ArchiveOpenGallery")!;
            Control? ToolbarAnchor() => bar.IsInOverflow(openGallery) ? bar.More : openGallery;
            RawInputModifiers modifiers = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift;
            KeyEventArgs? delivery = null;
            void ObserveKeyDown(object? sender, KeyEventArgs args) { if (args.Key == Key.F9) delivery = args; }
            pane.AddHandler(InputElement.KeyDownEvent, ObserveKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await Program.WaitUntilAsync(() => ToolbarAnchor() is { Focusable: true } anchor
                        && pane.IsVisualAncestorOf(anchor) && GalleryActionIsReachable(anchor)
                        && CommandRouter.IsRoutingContextActive(pane, anchor),
                        () => $"Thread favorite toolbar: anchor={ToolbarAnchor()?.Name}, bounds={ToolbarAnchor()?.Bounds}, "
                            + $"visible={ToolbarAnchor()?.IsEffectivelyVisible}, overflow={bar.IsInOverflow(openGallery)}, active={window.IsActive}, "
                            + $"popup={CommandRouter.HasOpenPopup(window)}.");
                    Control toolbarOrigin = ToolbarAnchor()!;
                    Require(toolbarOrigin.Focus(NavigationMethod.Tab) && ReferenceEquals(window.FocusManager?.GetFocusedElement(), toolbarOrigin),
                        $"The thread favorite shortcut anchor {toolbarOrigin.Name} did not receive focus.");
                    delivery = null;
                    RawKeyboardInput.Press(window, Key.F9, modifiers);
                    string state = $"anchor={toolbarOrigin.Name}, bounds={toolbarOrigin.Bounds}, deliveredTo={(delivery?.Source as Control)?.Name}, "
                        + $"modifiers={delivery?.KeyModifiers}, handled={delivery?.Handled}, binding={ShortcutService.Current.Display(favoriteCommand)}";
                    Require(delivery != null && ReferenceEquals(delivery.Source, toolbarOrigin) && delivery.Handled,
                        "The reader did not handle the remapped favorite key from its focused toolbar anchor. " + state);
                    bool expected = attempt == 0;
                    await Program.WaitUntilAsync(() => Marked() == expected,
                        () => $"Thread {id}: expected marked={expected}, actual={Marked()}. {state}.");
                    Console.WriteLine($"SMOKE thread favorite shortcut: thread={id}, marked={Marked()}, {state}.");
                }
            }
            finally { pane.RemoveHandler(InputElement.KeyDownEvent, ObserveKeyDown); }
            var bookmarksAfter = await window.SessionHost.ReadPostBookmarksAsync();
            Require(mediaBefore.SequenceEqual(window.SessionHost.GetFavorites()) && bookmarksBefore.Revision == bookmarksAfter.Revision
                && bookmarksBefore.Bookmarks.SequenceEqual(bookmarksAfter.Bookmarks),
                "Thread starring changed media favorites or post bookmarks.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                long restoreRevision = ShortcutService.Revision;
                await window.SessionHost.ApplySettingsAsync(original);
                await Program.WaitUntilAsync(() => ShortcutService.Revision > restoreRevision);
                Texts.SetLanguage(originalLanguage);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderUxChecks: " + exception));
        }
        Console.WriteLine("SMOKE thread favorites: reader commit/unmark, EN/DE, toolbar custom shortcut and independent media/bookmarks passed.");

        async Task ToggleFromMenuAsync(string labelKey)
        {
            var favorite = page.FindControl<ArchiveThreadFavoriteButton>("ArchiveCurrentThreadFavorite")!;
            bool marked = labelKey == "archive.threadFavorite.remove";
            await Program.WaitUntilAsync(() => favorite.DataContext is ArchiveThreadRow row
                && row.ThreadFavorite == marked && row.CanToggleThreadFavorite,
                () => $"Thread favorite state has not settled to {marked} for {id}");
            ItemsControl menu;
            if (bar.IsInOverflow(threadMenu)) menu = SmokeActionClick.OpenToolbarSubmenu(bar, threadMenu);
            else
            {
                await Program.WaitUntilAsync(() => GalleryActionIsReachable(threadMenu));
                SmokeActionClick.Execute(threadMenu);
                menu = threadMenu.ContextMenu!;
            }
            await Program.WaitUntilAsync(() => SmokeActionClick.IsOpen(menu));
            MenuItem entry = menu.Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == favoriteCommand);
            string label = Texts.T(labelKey);
            Require(Equals(entry.Header, label) && AutomationProperties.GetName(entry) == label && entry.IsEffectivelyEnabled,
                $"The Thread menu favorite entry must offer '{label}' in {Texts.Language}.");
            SmokeActionClick.Execute(entry);
            SmokeActionClick.Close(menu);
        }
    }

    private static async Task CheckEmbeddedArchiveFooterAsync(MainWindow window, ArchivePage page)
    {
        string language = Texts.Language;
        string originalLayout = page.ArchiveLayoutPreference;
        ResourceId expectedThread = page.CurrentThread?.Summary.Id
            ?? throw new InvalidOperationException("Embedded archive footer fixture requires its selected thread to be loaded.");
        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)
            ?? throw new InvalidOperationException(control.Name + " is detached."), control.Bounds.Size);
        bool Contains(Rect outer, Rect inner) => inner.Left >= outer.Left - 1 && inner.Top >= outer.Top - 1
            && inner.Right <= outer.Right + 1 && inner.Bottom <= outer.Bottom + 1;
        try
        {
            Require(window.ClientSize.Width >= 1400 && !window.FindControl<ContentControl>("ReaderHost")!.IsVisible,
                "Embedded archive footer fixture requires the existing wide split view.");
            foreach (string layout in new[] { "List", "Table" })
            foreach (string code in new[] { "en", "de" })
            {
                if (page.ArchiveLayoutPreference != layout)
                    SmokeActionClick.SetArchiveView(page, layout);
                await Program.WaitUntilAsync(() => page.ArchiveLayoutPreference == layout && !page.IsBusy);
                Texts.SetLanguage(code);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Border results = page.FindControl<Border>("ArchiveResultsSurface")!;
                Border reader = page.FindControl<Border>("ArchiveReaderContent")!;
                StackPanel footer = page.FindControl<StackPanel>("ArchiveResultsFooter")!;
                Control pagination = page.FindControl<Control>("ArchiveResultsPagination")!;
                void TraceNext(string stage)
                {
                    Ursa.Controls.PaginationButton? button = pagination.GetVisualDescendants().OfType<Ursa.Controls.PaginationButton>()
                        .SingleOrDefault(candidate => candidate.Name == Ursa.Controls.Pagination.PART_NextButton);
                    Console.WriteLine("SMOKE embedded archive next state: " + JsonSerializer.Serialize(new
                    {
                        stage, layout, language = Texts.Language, page.IsBusy, expectedThread,
                        currentThread = page.CurrentThread?.Summary.Id,
                        pagination.IsEffectivelyVisible, pagination.IsEffectivelyEnabled,
                        nextVisible = button?.IsEffectivelyVisible, nextEnabled = button?.IsEffectivelyEnabled,
                        nextFocusable = button?.Focusable, nextBounds = button == null ? null : Bounds(button).ToString(),
                        footer = Bounds(footer).ToString()
                    }));
                }
                TraceNext("after-fixture");
                try
                {
                    // Table selection can finish during layout after changing the layout or translated rows.
                    await Program.WaitUntilAsync(() =>
                    {
                        window.UpdateLayout();
                        return !page.IsBusy && page.CurrentThread?.Summary.Id == expectedThread
                            && pagination.IsEffectivelyEnabled;
                    });
                }
                catch
                {
                    TraceNext("readiness-timeout");
                    throw;
                }
                Grid listPane = page.FindControl<Grid>("ArchiveListPane")!;
                Grid readerPane = page.FindControl<Grid>("ArchiveReaderPane")!;
                Control activeList = layout == "Table" ? page.FindControl<DataGrid>("ArchiveThreadTable")!
                    : page.FindControl<ListBox>("ArchiveThreads")!;
                Rect left = Bounds(results), right = Bounds(reader), footerBox = Bounds(footer);
                Rect pageBox = Bounds(pagination), listBox = Bounds(activeList);
                Grid root = page.FindControl<Grid>("ArchiveRoot")!;
                StackPanel statusStrip = page.FindControl<StackPanel>("ArchiveStatusStrip")!;
                double statusStripHeight = root.RowDefinitions[Grid.GetRow(statusStrip)].ActualHeight;
                Console.WriteLine("SMOKE embedded archive footer: " + JsonSerializer.Serialize(new
                {
                    layout, language = Texts.Language, theme = window.ActualThemeVariant.ToString(), scale = window.RenderScaling,
                    client = window.ClientSize.ToString(), results = left.ToString(), reader = right.ToString(),
                    footer = footerBox.ToString(), pagination = pageBox.ToString(), list = listBox.ToString(),
                    listRows = listPane.RowDefinitions.Count, readerRows = readerPane.RowDefinitions.Count,
                    statusStripHeight,
                    blankBelowFooter = Bounds(page).Bottom - footerBox.Bottom,
                    blankBelowResults = Bounds(page).Bottom - left.Bottom,
                    blankBelowReader = Bounds(page).Bottom - right.Bottom
                }));
                Require(results.IsEffectivelyVisible && reader.IsEffectivelyVisible
                    && Math.Abs(left.Bottom - right.Bottom) <= 1,
                    "Embedded archive result and reader borders do not share their lower edge.");
                // ARCH-DENSE-01 slice 2: the pager is a docked bar inside the result border,
                // below the list and never over it; neither pane keeps a footer row below its border.
                Border bar = page.FindControl<Border>("ArchiveResultsBar")!;
                Rect barBox = Bounds(bar);
                Require(ReferenceEquals(footer.Parent, bar) && bar.Parent is Grid resultRows
                    && Grid.GetRow(bar) == resultRows.RowDefinitions.Count - 1
                    && Grid.GetRow(activeList) < Grid.GetRow(bar) && bar.GetVisualAncestors().Contains(results)
                    && listPane.RowDefinitions.Count == 2 && readerPane.RowDefinitions.Count == 2,
                    "Archive pagination is not docked in its result border, or a pane keeps a footer row.");
                Require(footer.IsEffectivelyVisible && pagination.IsEffectivelyVisible
                    && page.FindControl<TextBlock>("ArchiveThreadPage") == null
                    && Contains(footerBox, pageBox) && Math.Abs(footerBox.Width - pageBox.Width) <= 1
                    && Contains(left, barBox) && Contains(new Rect(default(Point), window.ClientSize), footerBox)
                    && listBox.Bottom <= barBox.Top + 1 && barBox.Top - listBox.Bottom <= 3
                    && left.Bottom - barBox.Bottom <= 3,
                    "Archive pagination does not fill the results footer or the footer covers the list.");
                // ARCH-DENSE-01: transient status messages use an overlay. Without an error,
                // the status row reserves nothing and both boxes end
                // at the page margin. Showing a message must not move list, pager or reader.
                double rootMargin = root.Margin.Bottom;
                Require(page.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ArchiveErrorBanner")!.IsVisible
                    // The split spans the empty status row, so measure the visible edges, not the row.
                    || (Bounds(page).Bottom - left.Bottom <= rootMargin + 1
                        && Bounds(page).Bottom - right.Bottom <= rootMargin + 1),
                    "Archive status row still reserves idle height below the result and reader boxes: "
                    + $"statusRow={statusStripHeight}, belowResults={Bounds(page).Bottom - left.Bottom}, belowReader={Bounds(page).Bottom - right.Bottom}, margin={rootMargin}.");
                MethodInfo operationMessage = typeof(ArchivePage).GetMethod("OperationMessage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                MethodInfo expireMessage = typeof(ArchivePage).GetMethod("ExpireStatusMessage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                static bool Same(Rect a, Rect b) => Math.Abs(a.X - b.X) <= 0.5 && Math.Abs(a.Y - b.Y) <= 0.5
                    && Math.Abs(a.Width - b.Width) <= 0.5 && Math.Abs(a.Height - b.Height) <= 0.5;
                Border overlay = page.FindControl<Border>("ArchiveStatusOverlay")!;
                TextBlock message = page.FindControl<TextBlock>("ArchiveMessage")!;
                static string DescribeHit(Visual? hit) => hit == null ? "none"
                    : string.Join(" < ", hit.GetSelfAndVisualAncestors().Take(8).Select(v => v.GetType().Name + (v is Control { Name: { } n } ? "#" + n : "")));
                bool HitsOverlay(Point point) => window.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(overlay);
                bool HitsReader(Point point) => window.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(reader);
                // Hit testing follows the rendered scene, so pointer facts settle after the next frame.
                async Task RequireHitAsync(Func<bool> condition, Point point, string failure)
                {
                    try { await Program.WaitUntilAsync(() => { window.UpdateLayout(); return condition(); }); }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        throw new InvalidOperationException(failure + $" overlayVisible={overlay.IsVisible}, overlay={Bounds(overlay)}, point={point}, "
                            + $"channels={string.Join("|", overlay.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Name + "=" + t.Text))}, "
                            + $"hit={DescribeHit(window.InputHitTest(point) as Visual)}.", error);
                    }
                }
                string previousMessage = message.Text ?? string.Empty;
                // Empty: the overlay is not shown and the content beneath takes the pointer.
                operationMessage.Invoke(page, new object?[] { "action", string.Empty, false });
                await Program.WaitUntilAsync(() => { window.UpdateLayout(); return !overlay.IsVisible; });
                Point probe = new(right.Left + 24, right.Bottom - 20);
                await RequireHitAsync(() => !overlay.IsVisible && HitsReader(probe), probe,
                    "The empty archive status overlay is shown or takes the pointer from the reader beneath it.");
                string shown = Texts.T("archive.loading");
                operationMessage.Invoke(page, new object?[] { "action", shown, false });
                window.UpdateLayout();
                Rect overlayBox = Bounds(overlay);
                Control? readerFooter = new Control[] { page.FindControl<StackPanel>("ArchiveMediaFooter")!,
                    page.FindControl<Grid>("ArchiveReferencesNavigation")! }.FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0);
                Avalonia.Automation.Peers.AutomationPeer messagePeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(message);
                Console.WriteLine("SMOKE embedded archive status overlay: " + JsonSerializer.Serialize(new
                {
                    layout, language = Texts.Language, theme = window.ActualThemeVariant.ToString(), overlay = overlayBox.ToString(),
                    pager = Bounds(bar).ToString(), reader = right.ToString(), readerFooter = readerFooter == null ? null : Bounds(readerFooter).ToString(),
                    tip = ToolTip.GetTip(overlay), live = Avalonia.Automation.AutomationProperties.GetLiveSetting(message).ToString(),
                    peerName = messagePeer.GetName(), offscreen = messagePeer.IsOffscreen(),
                    duration = ArchivePage.StatusMessageDuration(shown).TotalSeconds
                }));
                Require(message.IsEffectivelyVisible && overlay.IsEffectivelyVisible && message.Text == shown && !overlay.Focusable
                    && Same(Bounds(results), left) && Same(Bounds(reader), right) && Same(Bounds(bar), barBox)
                    && Contains(right, overlayBox) && !overlayBox.Intersects(barBox)
                    && (readerFooter == null || overlayBox.Bottom <= Bounds(readerFooter).Top + 1),
                    "A short archive status message moved the boxes or pager, was not shown over the reader, or covers a docked footer: "
                    + $"overlay={overlayBox}, reader={right}, pager={barBox}, readerFooter={(readerFooter == null ? "none" : Bounds(readerFooter).ToString())}.");
                Require(Avalonia.Automation.AutomationProperties.GetLiveSetting(message) == Avalonia.Automation.AutomationLiveSetting.Polite
                    && messagePeer.GetName() == shown && !messagePeer.IsOffscreen() && Equals(ToolTip.GetTip(overlay), shown),
                    "The archive status overlay message is not announced as a live region or lacks its full-text tooltip.");
                // Shown, the box takes the pointer only over itself (for its tooltip).
                Point beside = new(overlayBox.Right + 4, overlayBox.Center.Y);
                await RequireHitAsync(() => HitsOverlay(overlayBox.Center), overlayBox.Center,
                    "The visible archive status overlay is not hit-testable for its tooltip.");
                await RequireHitAsync(() => !HitsOverlay(beside) && HitsReader(beside), beside,
                    "The visible archive status overlay takes the pointer outside its own box.");
                TimeSpan duration = ArchivePage.StatusMessageDuration(shown);
                Require(duration >= TimeSpan.FromSeconds(5) && duration <= TimeSpan.FromSeconds(15)
                    && ArchivePage.StatusMessageDuration(new string('x', 400)) == TimeSpan.FromSeconds(15),
                    "Archive status messages do not stay between five and fifteen seconds.");
                Program.CaptureWindow(window, $"smoke-archive-status-overlay-{(layout == "List" ? "list" : "table")}-{code}-{window.ActualThemeVariant.ToString().ToLowerInvariant()}.png");
                // Expired: the text stays readable for automation, but the overlay is gone and passes the pointer on.
                expireMessage.Invoke(page, Array.Empty<object?>());
                window.UpdateLayout();
                Require(message.Text == shown && !message.IsVisible && !overlay.IsVisible
                    && Same(Bounds(results), left) && Same(Bounds(reader), right),
                    "An expired archive status message is still shown, lost its text, or moved the boxes.");
                await RequireHitAsync(() => !HitsOverlay(overlayBox.Center) && HitsReader(overlayBox.Center), overlayBox.Center,
                    "An expired archive status message still takes the pointer from the reader beneath it.");
                if (layout == "List" && code == "en")
                    Program.CaptureWindow(window, $"smoke-archive-status-overlay-hidden-{code}-{window.ActualThemeVariant.ToString().ToLowerInvariant()}.png");
                operationMessage.Invoke(page, new object?[] { "action", previousMessage, false });
                window.UpdateLayout();
                Require(message.IsVisible == !string.IsNullOrWhiteSpace(previousMessage)
                    && Same(Bounds(results), left) && Same(Bounds(reader), right),
                    "Restoring the archive status message left a blank status item or moved the boxes.");
                Require(page.FindControl<DockPanel>("ReaderStatusLine")!.IsEffectivelyVisible,
                    "Embedded archive lost its reader status line.");
                Ursa.Controls.PaginationButton next = pagination.GetVisualDescendants().OfType<Ursa.Controls.PaginationButton>()
                    .Single(button => button.Name == Ursa.Controls.Pagination.PART_NextButton);
                TraceNext("before-reachability");
                Require(next.IsEffectivelyVisible && next.IsEffectivelyEnabled && next.Focusable && Contains(footerBox, Bounds(next)),
                    "Archive next-page action is not reachable in the result footer.");
                await Program.WaitUntilAsync(() => window.InputHitTest(Bounds(next).Center) is Visual hit
                    && hit.GetSelfAndVisualAncestors().Contains(next));
                string layoutSuffix = layout == "List" ? "" : "-table";
                Program.CaptureWindow(window, $"smoke-archive-embedded-footer-1520{layoutSuffix}-{code}-{window.ActualThemeVariant.ToString().ToLowerInvariant()}.png");
            }
        }
        finally
        {
            if (page.ArchiveLayoutPreference != originalLayout)
                SmokeActionClick.SetArchiveView(page, originalLayout);
            Texts.SetLanguage(language);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
    }

    private static async Task CheckDetachedReaderIconsAsync(MainWindow window, ArchivePage page, ContentControl reader)
    {
        string originalLanguage = Texts.Language;
        string[] names =
        {
            "ArchiveCloseReader", "ArchiveOpenGallery", "ArchiveReadPosts",
            "ArchiveReaderFullscreen", "ExportArchiveButton", "ArchiveHistoryBack",
            "ReaderPreviousThread", "ReaderPreviousPost", "ReaderNextPost", "ReaderNextThread"
        };
        string[] labeled = { "ArchiveCloseReader", "ArchiveOpenGallery", "ExportArchiveButton", "ArchiveHistoryBack" };
        try
        {
            foreach (string language in new[] { "de", "en" })
            {
                Texts.SetLanguage(language);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                Require(HostsLargeReader(reader, page), "Language change reattached the large reader.");
                foreach (string name in names)
                {
                    Button button = page.FindControl<Button>(name)!;
                    if (button.Content is not Control icon)
                        throw new InvalidOperationException(name + " lost its compact icon after language change.");

                    if (name == "ArchiveReaderFullscreen")
                        Require(icon is Border { OpacityMask: Avalonia.Media.ImageBrush }
                            && Avalonia.Automation.AutomationProperties.GetName(button) == MeowChan.Desktop.Commands.CommandCatalog.Label("window.fullscreen"),
                            "Full screen lost its icon or localized accessible name.");
                    // A detached control keeps a stale IsEffectivelyVisible; a work view's omitted item is parked outside the bar.
                    if (Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(button)
                        .OfType<ActionToolBar>().Any(bar => bar.OmittedHost.Children.Contains(button))) continue;
                    // R2 (Thread ▾) made the bar fuller: an action the bar moved into "More" is checked where the user finds it,
                    // in the opened overflow popup (as HtmlExportButtonLabelChecks does for Export).
                    ActionToolBar? overflow = Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(button).OfType<ActionToolBar>()
                        .FirstOrDefault(bar => bar.OverflowHost?.Children.Contains(button) == true);
                    if (overflow != null)
                    {
                        Require(overflow.More?.IsEffectivelyVisible == true, name + " moved into More, but the bar shows no More toggle.");
                        overflow.More!.IsChecked = true;
                        await Program.WaitUntilAsync(() => { window.UpdateLayout(); return button.IsAttachedToVisualTree()
                            && button.IsEffectivelyVisible && button.Bounds.Width > 0; },
                            () => name + " is not shown in the opened More popup.");
                    }
                    else if (!button.IsEffectivelyVisible) continue;
                    if (labeled.Contains(name))
                    {
                        Require(icon is IconLabel { Label: { IsEffectivelyVisible: true, Bounds.Width: > 0 }, Text.Length: > 0 },
                            name + " lost its visible action label.");
                        if (name == "ArchiveHistoryBack")
                        {
                            string label = MeowChan.Desktop.Commands.CommandCatalog.Label("reader.history-back");
                            Require(((IconLabel)icon).Text == label && Avalonia.Automation.AutomationProperties.GetName(button) == label,
                                "Reader history lost its localized visible label or accessible command name.");
                        }
                    }
                    Point? position = icon.TranslatePoint(default, button);
                    Require(button.Bounds.Width > 0 && (labeled.Contains(name) || button.Bounds.Width <= 40)
                        && icon.Bounds.Width > 0 && icon.Bounds.Width <= button.Bounds.Width
                        && position is Point p && p.X >= -1 && p.Y >= -1
                        && p.X + icon.Bounds.Width <= button.Bounds.Width + 1
                        && p.Y + icon.Bounds.Height <= button.Bounds.Height + 1,
                        name + " icon overflows its compact reader button: button " + button.Bounds + ", icon " + icon.Bounds + " at " + position
                            + ", in overflow " + (overflow != null) + ", language " + language);
                    if (overflow != null)
                    {
                        overflow.More!.IsChecked = false;
                        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    }
                }
            }
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }
    }

    private static async Task CheckSmallOverlayChromeAsync(MainWindow window, ContentControl overlay)
    {
        double width = window.Width, height = window.Height;
        string mode = window.SessionHost.Config.WorkspaceMode;
        Exception? failureBeforeCleanup = null;
        try
        {
            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            window.Width = 640; window.Height = 480;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 640, 480));
            await CheckOverlayChromeAsync(window, overlay);
            Program.CaptureWindow(window, "smoke-gallery-caption-small.png");
            await WindowChromeChecks.RunAsync(window);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                await PresentationChecks.SwitchModeAsync(window, mode);
                window.Width = width; window.Height = height;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderUxChecks: " + exception));
        }
        await CheckOverlayChromeAsync(window, overlay);
    }

    private static async Task CheckDownloadOriginAsync(MainWindow window)
    {
        Click(window.FindControl<Button>("DownloadsNavigationButton")!);
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window,
            Enumerable.Range(1000, 3).Select(id =>
                SnapshotFixtures.Thread(990000 + id, id.ToString(), "Reader scope " + id)));
        ThreadRow[] rows = synthetic.Threads;
        try
        {
            await Program.WaitUntilAsync(() => rows.All(row => window.VisibleThreads.Contains(row)
                && grid.CollectionView.Cast<ThreadRow>().Contains(row)));
            grid.CollectionView.SortDescriptions.Clear();
            DataGridColumn order = grid.Columns.Single(column => column.SortMemberPath == nameof(ThreadRow.ThreadNumber));
            order.Sort(ListSortDirection.Descending);
            await Program.WaitUntilAsync(() => grid.CollectionView.Cast<ThreadRow>().First().ThreadId == "1002");
            grid.SelectedItem = rows[1];
            PressKey(grid, Key.Enter);
            ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
            ArchivePage page = window.ArchivePage;
            await Program.WaitUntilAsync(() => reader.IsVisible && !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1001");
            Require(page.FindControl<WrapPanel>("ReaderNavigation")!.IsVisible
                && page.FindControl<Button>("ReaderPreviousThread")!.IsEnabled
                && page.FindControl<Button>("ReaderNextThread")!.IsEnabled, "Downloads-first reader did not initialize its navigation.");
            await ExportReaderSizingChecks.RunAsync(window, page);
            await PressPostArrowAsync(window, page, Key.Right);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1000");
            // The underlying list may later change order; the open reader retains its snapshot.
            order.Sort(ListSortDirection.Ascending);
            await PressPostArrowAsync(window, page, Key.Right);
            Require(page.CurrentThread?.Summary.Id.Thread == "1000", "Download reader wrapped past its frozen end.");
            await PressPostArrowAsync(window, page, Key.Left);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1001");
            await PressPostArrowAsync(window, page, Key.Left);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "1002");
            Require(!page.FindControl<Button>("ReaderPreviousThread")!.IsEnabled, "Download reader escaped its originating list scope.");
            Click(page.FindControl<Button>("ArchiveCloseReader")!);
            Require(!reader.IsVisible && window.SelectedPage == MainWindow.WorkspacePage.Downloads, "Download reader did not return to Downloads.");
            Console.WriteLine("SMOKE download reader: Enter freezes actual descending download order independently of archive query, retains scope after resort and does not wrap.");
        }
        finally
        {
            grid.CollectionView.SortDescriptions.Clear();
            await synthetic.DisposeAsync();
        }
    }

    private static async Task CheckZoomAsync(MainWindow window, GalleryViewer viewer)
    {
        Grid viewport = viewer.GetGalleryVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "GalleryViewport");
        Size originalSize = window.ClientSize;
        PixelPoint originalPosition = window.Position;
        // Fit keeps a 16 DIP frame around the picture on every side.
        double ExpectedFit() => Math.Min(Math.Max(0, viewport.Bounds.Width - 2 * WorkspaceMetrics.Space16) * window.RenderScaling / 1800,
            Math.Max(0, viewport.Bounds.Height - 2 * WorkspaceMetrics.Space16) * window.RenderScaling / 1000);
        bool MatchesFit() => viewport.Bounds.Width > 0 && viewport.Bounds.Height > 0
            && Math.Abs(viewer.CaptureState().PhysicalZoom - ExpectedFit()) < 1e-8;
        void TraceZoom(string stage) => Console.WriteLine($"SMOKE gallery zoom {stage}: requested={window.Width}x{window.Height}; "
            + $"client={window.ClientSize}; frame={window.FrameSize}; viewport={viewport.Bounds.Size}; scale={window.RenderScaling}; "
            + $"expected-fit={ExpectedFit()}; actual={viewer.CaptureState().PhysicalZoom}; context={viewer.CaptureState().ContextOpen}.");
        async Task ResizeGalleryAsync(Size desired, string stage)
        {
            Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
                ?? throw new InvalidOperationException("Gallery zoom fixture has no native screen.");
            Size client = window.ClientSize;
            Size frame = window.FrameSize ?? client;
            WindowStartupFit target = WindowStartupGeometry.Fit(desired,
                new Size(desired.Width + Math.Max(0, frame.Width - client.Width),
                    desired.Height + Math.Max(0, frame.Height - client.Height)),
                new Size(window.MinWidth, window.MinHeight), screen.WorkingArea, window.RenderScaling,
                window.Position, WindowStartupGeometry.NormalFrameInsetPixels);
            window.Width = target.Client.Width; window.Height = target.Client.Height;
            window.Position = target.Position;
            try
            {
                // A clamped request can retain the current native size. Still
                // drain the pending context layout before checking its Fit.
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window,
                    target.Client.Width, target.Client.Height) && MatchesFit());
            }
            finally { TraceZoom(stage); }
        }
        if (viewer.CaptureState().ContextOpen) Click(GalleryButton(viewer, "GalleryToggleContext"));
        Click(GalleryButton(viewer, "GalleryFit"));
        await ResizeGalleryAsync(new Size(850, 530), "baseline");
        await CheckGalleryDragAsync(window, viewer, viewport);
        GalleryViewerState fit = viewer.CaptureState();
        for (int i = 0; i < 40; i++) Click(GalleryButton(viewer, "GalleryMinus"));
        Require(viewer.CaptureState().PhysicalZoom == fit.PhysicalZoom, "Minus shrank below Fit.");
        for (int i = 0; i < 40; i++) PressKey(GalleryButton(viewer, "GalleryPlus"), Key.OemMinus);
        Require(viewer.CaptureState().PhysicalZoom == fit.PhysicalZoom, "Keyboard minus shrank below Fit.");
        Wheel(window, viewport, 0.1);
        double fractional = viewer.CaptureState().PhysicalZoom / fit.PhysicalZoom;
        Require(fractional > 1 && fractional < 1.02, "Fractional wheel delta zoomed too strongly.");
        Click(GalleryButton(viewer, "GalleryFit"));
        Wheel(window, viewport, 1);
        Require(Math.Abs(viewer.CaptureState().PhysicalZoom / fit.PhysicalZoom - 1.1) < 1e-8,
            "Normal wheel tick did not use the expected fine increment.");
        Wheel(window, viewport, 100000);
        Require(viewer.CaptureState().PhysicalZoom < fit.PhysicalZoom * 2, "Huge wheel impulse was not bounded.");
        // An off-center zoom creates pan; returning to the floor must discard it.
        Click(GalleryButton(viewer, "GalleryActual"));
        Wheel(window, viewport, 2);
        for (int i = 0; i < 80; i++) Wheel(window, viewport, -1);
        GalleryViewerState floor = viewer.CaptureState();
        Require(!floor.ManualZoom && floor.PhysicalZoom == fit.PhysicalZoom && floor.PanX == 0 && floor.PanY == 0,
            "Wheel Fit floor did not center and reset pan.");
        Size baselineViewport = viewport.Bounds.Size;
        await ResizeGalleryAsync(new Size(1600, 1100), "bounded growth");
        GalleryViewerState resized = viewer.CaptureState();
        Size resizedViewport = viewport.Bounds.Size;
        Require(resizedViewport.Width > baselineViewport.Width || resizedViewport.Height > baselineViewport.Height,
            "The bounded gallery resize did not enlarge the actual viewport.");
        Require(resized.PhysicalZoom >= fit.PhysicalZoom
            && (fit.PhysicalZoom == 1 || resized.PhysicalZoom > fit.PhysicalZoom),
            "Fit did not increase when the actual gallery viewport grew.");
        Click(GalleryButton(viewer, "GalleryToggleContext"));
        try
        {
            await Program.WaitUntilAsync(() => viewer.CaptureState().ContextOpen
                && viewport.Bounds.Width < resizedViewport.Width - 1 && MatchesFit());
        }
        finally { TraceZoom("context narrowed viewport"); }
        GalleryViewerState contextFit = viewer.CaptureState();
        Require(contextFit.PhysicalZoom <= resized.PhysicalZoom,
            "Opening context increased Fit despite narrowing the viewport.");
        await Program.WaitUntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<SelectableTextBlock>().Any());
        viewer.GetGalleryVisualDescendants().OfType<SelectableTextBlock>().First().Focus();
        Wheel(window, viewport, -100000);
        Require(viewer.CaptureState().PhysicalZoom == contextFit.PhysicalZoom, "Context resize lost the Fit minimum.");
        Require(ReferenceEquals(window.FocusManager!.GetFocusedElement(), viewer), "Image wheel did not return keyboard focus to the gallery.");
        viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.OemPlus, KeyModifiers = KeyModifiers.Shift });
        Require(viewer.CaptureState().PhysicalZoom > contextFit.PhysicalZoom, "Shift plus failed to zoom from gallery focus.");
        GalleryViewerState savedContext = viewer.CaptureState();
        Click(GalleryButton(viewer, "GalleryToggleContext"));
        viewer.UpdateLayout();
        viewer.RestoreState(savedContext);
        viewer.UpdateLayout();
        Require(Math.Abs(viewer.CaptureState().PhysicalZoom - savedContext.PhysicalZoom) < 1e-8
            && viewer.CaptureState().ContextOpen, "Restoring context used the stale full-width Fit and lost manual zoom.");
        Click(GalleryButton(viewer, "GalleryToggleContext"));
        Click(GalleryButton(viewer, "GalleryFit"));
        await ResizeGalleryAsync(new Size(2200, 1500), "bounded maximum fit");
        Require(MatchesFit(), "Fit did not follow the enlarged viewport.");
        Button actual = GalleryButton(viewer, "GalleryActual");
        IEnumerable<Bitmap> GalleryBitmaps() => viewer.GetGalleryVisualDescendants().OfType<Image>()
            .Where(image => image.Name == "GalleryImage").Select(image => image.Source).OfType<Bitmap>();
        string ActualSizeState() => $"post={viewer.CaptureState().PostId}, physicalZoom={viewer.CaptureState().PhysicalZoom}, "
            + $"renderScaling={TopLevel.GetTopLevel(viewer)?.RenderScaling}, bitmapPixels=[{string.Join(", ", GalleryBitmaps().Select(bitmap => bitmap.PixelSize))}], "
            + $"viewport={viewport.Bounds.Size}, actualVisible={actual.IsEffectivelyVisible}, actualEnabled={actual.IsEffectivelyEnabled}.";
        Console.WriteLine("SMOKE gallery zoom before Original size: " + ActualSizeState());
        Click(actual);
        try
        {
            await Program.WaitUntilAsync(() => viewer.CaptureState().PhysicalZoom == 1
                && GalleryBitmaps().Any(bitmap => bitmap.PixelSize.Width == 1800), ActualSizeState);
        }
        finally { Console.WriteLine("SMOKE gallery zoom after Original size: " + ActualSizeState()); }
        Click(GalleryButton(viewer, "GalleryFit"));
        await ResizeGalleryAsync(originalSize, "original viewport restored");
        window.Position = originalPosition;
        Program.CaptureWindow(window, "smoke-gallery-fit-floor.png");
    }
    private static async Task CheckGalleryDragAsync(MainWindow window, GalleryViewer viewer, Grid viewport)
    {
        Image image = viewer.GetGalleryVisualDescendants().OfType<Image>().Single(value => value.Name == "GalleryImage");
        Click(GalleryButton(viewer, "GalleryActual"));
        for (int i = 0; i < 5; i++) Click(GalleryButton(viewer, "GalleryPlus"));
        await Program.WaitUntilAsync(() => image.Source is Bitmap bitmap && bitmap.PixelSize.Width == 1800);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        // The image's transform is a group (quarter-turn rotation, then the pan); the pan translation is one stable instance.
        static TranslateTransform? PanOf(Image picture) => picture.RenderTransform as TranslateTransform
            ?? (picture.RenderTransform as TransformGroup)?.Children.OfType<TranslateTransform>().SingleOrDefault();
        Require(PanOf(image) != null, "Gallery image has no translation transform.");
        var transform = PanOf(image)!;
        object? imageTransform = image.RenderTransform;
        double width = image.Width, height = image.Height;
        TextBlock[] captions = viewer.GetGalleryVisualDescendants().OfType<Border>()
            .Single(value => value.Name == "GalleryOverlayInfo").GetVisualDescendants().OfType<TextBlock>().ToArray();
        string?[] captionText = captions.Select(value => value.Text).ToArray();
        // The picture area is the viewport without its inset on each side, the same area Fit uses.
        double limitX = Math.Max(0, (width - (viewport.Bounds.Width - 2 * WorkspaceMetrics.Space16)) / 2);
        double limitY = Math.Max(0, (height - (viewport.Bounds.Height - 2 * WorkspaceMetrics.Space16)) / 2);
        Require(limitX > 20 && limitY > 20, "Drag fixture does not exceed the viewport on both axes.");
        Point start = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), window)!.Value;
        using MouseDevice mouse = new();
        void Input(RawPointerEventType type, Point point, RawInputModifiers modifiers = RawInputModifiers.None)
            => AvaloniaLocator.Current.GetRequiredService<IInputManager>().ProcessInput(new RawPointerEventArgs(mouse,
                (ulong)Environment.TickCount64,
                typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) as IInputRoot
                    ?? throw new InvalidOperationException("No gallery input root."), type, point, modifiers));
        void CheckUnchanged()
        {
            Require(ReferenceEquals(transform, PanOf(image)) && ReferenceEquals(imageTransform, image.RenderTransform), "Dragging replaced the image transform.");
            Require(image.Width == width && image.Height == height, "Dragging resized the image.");
            Require(captions.Select(value => value.Text).SequenceEqual(captionText), "Dragging changed gallery quality/caption text.");
        }
        try
        {
            Input(RawPointerEventType.Move, start);
            Input(RawPointerEventType.LeftButtonDown, start, RawInputModifiers.LeftMouseButton);
            Input(RawPointerEventType.Move, start + new Vector(20, 15), RawInputModifiers.LeftMouseButton);
            GalleryViewerState moved = viewer.CaptureState();
            Require(Math.Abs(moved.PanX - 20) < 0.01 && Math.Abs(moved.PanY - 15) < 0.01,
                "A captured pointer drag did not move the gallery image.");
            CheckUnchanged();
            Input(RawPointerEventType.Move, start + new Vector(100000, 100000), RawInputModifiers.LeftMouseButton);
            Require(Math.Abs(transform.X - limitX) < 0.01 && Math.Abs(transform.Y - limitY) < 0.01,
                "Dragging escaped the positive pan bounds.");
            CheckUnchanged();
            Input(RawPointerEventType.Move, start - new Vector(100000, 100000), RawInputModifiers.LeftMouseButton);
            Require(Math.Abs(transform.X + limitX) < 0.01 && Math.Abs(transform.Y + limitY) < 0.01,
                "Dragging escaped the negative pan bounds.");
            CheckUnchanged();
        }
        finally { Input(RawPointerEventType.LeftButtonUp, start); }
        Click(GalleryButton(viewer, "GalleryFit"));
        GalleryViewerState fit = viewer.CaptureState();
        Require(!fit.ManualZoom && fit.PanX == 0 && fit.PanY == 0 && transform.X == 0 && transform.Y == 0,
            "Fit did not reset the dragged image and its translation.");
        Require(ReferenceEquals(transform, PanOf(image)) && ReferenceEquals(imageTransform, image.RenderTransform), "Fit replaced the reusable image transform.");
        Console.WriteLine("SMOKE gallery drag: raw captured pointer movement, stable transform/size/captions, both pan bounds and Fit reset.");
    }

    private static void Wheel(MainWindow window, Control viewport, double delta)
    {
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        Point point = viewport.TranslatePoint(new Point(5, 5), window)!.Value;
        viewport.RaiseEvent(new PointerWheelEventArgs(viewport, pointer, window, point, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, delta)));
    }

    private static string? TopPost(ArchivePage page)
    {
        ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
        return list.GetVisualDescendants().OfType<ListBoxItem>().Select(item =>
            (Item: item, Top: item.TranslatePoint(default, list)?.Y ?? double.NaN))
            .Where(value => value.Item.DataContext is ArchivePostRow && value.Top < list.Bounds.Height && value.Top + value.Item.Bounds.Height > 0)
            .OrderBy(value => value.Top).Select(value => ((ArchivePostRow)value.Item.DataContext!).Id).FirstOrDefault();
    }
    private static string? SelectedPost(ArchivePage page) => (page.FindControl<ListBox>("ArchivePosts")!.SelectedItem as ArchivePostRow)?.Id;
    private static Button GalleryButton(GalleryViewer viewer, string name) => viewer.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == name);
    private static void PressKey(Control control, Key key) { control.Focus(); control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key }); }
    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
    // The large reader layout owns the frame with the pane and media sidebar. It hosts the thread list beside it only while
    // the large-reader list is switched on (off until requested).
    internal static bool HostsLargeReader(ContentControl reader, ArchivePage page) =>
        page.FindControl<Grid>("ArchiveReaderPane")!.Parent is Grid { Name: "ReaderLargeFrame", Parent: Grid { Name: "ReaderLargeLayout" } layout }
        && ReferenceEquals(reader.Content, layout)
        && ReferenceEquals(page.FindControl<Grid>("ArchiveListPane")!.Parent, layout) == page.ReaderLargeThreadListShownPreference;

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
