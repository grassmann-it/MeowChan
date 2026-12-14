using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class TileHoverPreviewNativeChecks
{
    internal static async Task RunAsync(MainWindow owner)
    {
        await CheckMediaAsync(owner);
        await CheckBooruAsync(owner);
        Console.WriteLine("SMOKE tile hover: default on, Settings opt-out, native X11 pointer, visible Media and Booru enlargement, privacy revocation, no additional Booru media requests.");
    }

    private static async Task CheckMediaAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("meowchan-media-hover-native-");
        try
        {
            string downloads = Path.Combine(profile, "downloads");
            new Config
            {
                WorkspaceMode = "Advanced", Language = "en", DownloadsPaused = true, DownloadPath = downloads,
                FirstRunSetupPending = false, FirstRunSetupVersion = 1, WorkViewNoticePending = false,
                CloseToTray = false, MinimizeToTray = false, AutomaticUpdateChecks = false, Animations = "Off"
            }.SaveConfig(profile);
            Directory.CreateDirectory(downloads);
            await MediaPageChecks.SeedAsync(profile);
            await using DesktopSessionHost session = new(profile, Array.Empty<IImageBoard>());
            await using MainWindow shell = new(session) { Width = 1240, Height = 820 };
            shell.Show(owner);
            await shell.StartupTimingRestoreTask;
            await Program.WaitUntilAsync(() => session.State == DesktopSessionState.Ready && shell.IsActive);
            using MediaNativeInput native = new(shell);
            Button media = shell.FindControl<Button>("MediaNavigationButton")!;
            Button settings = shell.FindControl<Button>("SettingsNavigationButton")!;
            await native.ClickButtonAsync(media);
            Control picture = await MediaPictureAsync(shell, native);
            Require(session.Config.TileHoverPreview, "Media hover was not enabled by default in a new profile.");
            await native.MoveAsync(picture);
            await Program.WaitUntilAsync(() => Overlay(picture) is { IsArrangeValid: true, IsEffectivelyVisible: true });
            CheckBorrowedPicture(picture);
            Program.CaptureWindow(shell, "smoke-media-hover-visible.png");
            await native.KeyAsync(MediaNativeInput.Escape);
            await Program.WaitUntilAsync(() => Overlay(picture) == null);

            await native.ClickButtonAsync(settings);
            await Program.WaitUntilAsync(() => shell.GetVisualDescendants().OfType<SettingsEditor>().Any(editor => editor.IsEffectivelyVisible));
            SettingsEditor editor = shell.GetVisualDescendants().OfType<SettingsEditor>().Single(candidate => candidate.IsEffectivelyVisible);
            ToggleSwitch toggle = await PlaceHoverSwitchAsync(shell, editor);
            await native.ClickAsync(toggle);
            await Program.WaitUntilAsync(() => toggle.IsChecked == false);
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            await Program.WaitUntilAsync(() => save.IsEffectivelyEnabled && save.IsEffectivelyVisible);
            await native.ClickButtonAsync(save);
            await Program.WaitUntilAsync(() => !session.Config.TileHoverPreview);
            Require(!Config.LoadConfig(profile).TileHoverPreview, "Saving the native Settings control did not persist disabling tile hover.");

            await native.ClickButtonAsync(media);
            picture = await MediaPictureAsync(shell, native);
            await native.MoveAsync(picture);
            Require(picture.IsPointerOver, "The native pointer did not reach the loaded Media tile with hover disabled.");
            await Task.Delay(TileHoverPreview.DelayMilliseconds + 100);
            Require(Overlay(picture) == null, "Media hover still opened after disabling it in Settings.");
        }
        finally { Directory.Delete(profile, recursive: true); }
    }

    private static async Task<ToggleSwitch> PlaceHoverSwitchAsync(Window shell, SettingsEditor editor)
    {
        await SettingsSectionChecks.OpenAsync(editor, "settings.reading-media");
        ToggleSwitch toggle = editor.FindControl<ToggleSwitch>("TileHoverPreviewInput")!;
        ScrollViewer scroll = editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
        await Program.WaitUntilAsync(() => toggle.IsEffectivelyVisible && toggle.IsChecked == true && toggle.IsArrangeValid
            && toggle.Bounds.Width > 0 && toggle.Bounds.Height > 0 && scroll.Viewport.Height > 0);
        var viewport = toggle.GetVisualAncestors().OfType<ScrollContentPresenter>().First();
        Point Center() => new Rect(toggle.Bounds.Size).Center;

        // The form arranges rows even when clipped by the scroll viewport. Position the
        // actual switch after the category jump settles, then verify its native hit point.
        Point initial = toggle.TranslatePoint(Center(), viewport)
            ?? throw new InvalidOperationException("The hover switch is outside the settings scroll presentation.");
        double maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = new Vector(scroll.Offset.X,
            Math.Clamp(scroll.Offset.Y + initial.Y - scroll.Viewport.Height / 2, 0, maximum));

        await Program.WaitUntilAsync(() => shell.IsActive && MediaInteractionSmokeHelpers.IsPointerTargetReady(toggle)
            && toggle.TranslatePoint(Center(), viewport) is { } inViewport && new Rect(viewport.Viewport).Contains(inViewport)
            && shell.Screens.ScreenFromWindow(shell)?.WorkingArea.Contains(toggle.PointToScreen(Center())) == true,
            () => $"Hover switch not reachable: scroll={scroll.Offset}, viewport={viewport.Viewport}, "
                + $"position={toggle.TranslatePoint(Center(), viewport)}, scale={shell.RenderScaling}, "
                + $"work area={shell.Screens.ScreenFromWindow(shell)?.WorkingArea}.");
        return toggle;
    }

    private static async Task CheckBooruAsync(MainWindow owner)
    {
        BooruPostView first = BooruUiFixtures.Post("101", sample: true);
        BooruPostView second = BooruUiFixtures.Post("102");
        SourceDescription source = new(BooruUiFixtures.Source, "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch | SourceCapabilities.Previews, [],
            [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));
        using BooruSidebarMediaTransport handler = new(new Dictionary<Uri, byte[]>
        {
            [first.PreviewUrl!] = BooruUiFixtures.Png(101),
            [second.PreviewUrl!] = BooruUiFixtures.Png(102),
            [first.SampleUrl!] = BooruUiFixtures.Png(103)
        });
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp media = new(transport, source);
        int mediaRequests = 0;
        // Count preview and sample calls before the host's HTTP cache can serve them.
        BooruHostPreviewPort previews = new(media, source.SourceId, currentHttp: () =>
        {
            Interlocked.Increment(ref mediaRequests);
            return media;
        });
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, first, second)));
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent privacy = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, previews, harness.Clock)
        { Content = privacy };
        using BooruPage page = new(services);
        page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        page.View.ConfigureTileHoverPreview(true);
        Window window = new() { Content = page, Width = 1000, Height = 750 };
        try
        {
            window.Show(owner);
            await Program.WaitUntilAsync(() => window.IsActive);
            await page.ActivateAsync();
            TextBox query = page.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == BooruWorkbenchView.InputName);
            query.Text = "cat";
            await page.View.SubmitSearchAsync();
            await Program.WaitUntilAsync(() => NamedFrame(first.PostId) is not null && NamedFrame(second.PostId) is not null);
            Border picture = NamedFrame(first.PostId)!;
            using MediaNativeInput native = new(window);
            await native.MoveAsync(picture);
            await Program.WaitUntilAsync(() => Overlay(picture) is { IsArrangeValid: true, IsEffectivelyVisible: true });
            Image borrowed = CheckBorrowedPicture(picture);
            Program.CaptureWindow(window, "smoke-booru-hover-visible.png");
            privacy.SetPreviewPrivacy(true);
            Require(Overlay(picture) == null && borrowed.Source == null, "Privacy left the already visible Booru hover on screen.");
            await native.MoveAsync(picture, new Point(picture.Bounds.Width * .55, picture.Bounds.Height * .5));
            await Task.Delay(TileHoverPreview.DelayMilliseconds + 100);
            Require(Overlay(picture) == null, "A privacy-protected thumbnail opened an unprotected hover.");
            Require(Volatile.Read(ref mediaRequests) == 2 && media.RequestCount == 2 && harness.Queue.Loads.Count == 0,
                "Hover issued an additional preview, sample or original request.");
            Program.CaptureWindow(window, "smoke-booru-hover-privacy.png");
        }
        finally { window.Close(); }

        Border? NamedFrame(string postId) => page.GetVisualDescendants().OfType<Border>().FirstOrDefault(frame =>
            frame.Name == "BooruPreviewFrame:" + postId && frame.IsEffectivelyVisible && frame.IsArrangeValid
            && frame.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap));
    }

    private static async Task<Control> MediaPictureAsync(MainWindow shell, MediaNativeInput native)
    {
        MediaPage? page = null;
        Control? picture = null;
        await Program.WaitUntilAsync(() =>
        {
            if (!native.OwnerHasInputFocus() || shell.SelectedPage != MainWindow.WorkspacePage.Media) return false;
            page = shell.MediaPageForTests;
            // The archive fixture also contains a missing attachment, indexed but not shown as a tile.
            if (page?.Snapshot is not { Complete: true, Entries.Count: 4 } || page.Grid.ItemCount != 3) return false;
            picture = page.Grid.GetRealizedContainers().OfType<ListBoxItem>()
                .Where(item => item.IsEffectivelyVisible && item.DataContext is MediaLibraryTileRow)
                .SelectMany(item => item.GetVisualDescendants().OfType<MediaLibraryTileView>())
                .Where(tile => tile.HasThumbnail && tile.IsEffectivelyVisible)
                .Select(tile => tile.Content).OfType<MediaTileView>().Select(tile => tile.PictureSlot)
                .FirstOrDefault(slot => TopLevel.GetTopLevel(slot) == shell
                    && slot.GetVisualDescendants().OfType<Image>().Any(image =>
                        image.IsEffectivelyVisible && image.IsArrangeValid && TileBitmap(image) != null)
                    && MediaInteractionSmokeHelpers.IsPointerTargetReady(slot));
            return picture != null;
        }, () => $"Media tile: page={shell.SelectedPage}; active={native.OwnerHasInputFocus()}; entries={page?.Snapshot?.Entries.Count}; "
            + $"items={page?.Grid.ItemCount}; realized={page?.Grid.GetRealizedContainers().Count()}; "
            + $"loaded={page?.Grid.GetVisualDescendants().OfType<MediaLibraryTileView>().Count(tile => tile.HasThumbnail)}; "
            + $"pending={MediaLibraryTileView.PendingThumbnailLoads}");
        return picture!;
    }

    private static Bitmap? TileBitmap(Image image) => image is SlotImage slot ? slot.Bitmap : image.Source as Bitmap;

    private static Canvas? Overlay(Control anchor) => OverlayLayer.GetOverlayLayer(anchor)?.Children.OfType<Canvas>()
        .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");

    private static Image CheckBorrowedPicture(Control picture)
    {
        Canvas overlay = Overlay(picture) ?? throw new InvalidOperationException("The tile preview overlay is absent.");
        Image enlarged = overlay.GetVisualDescendants().OfType<Image>().Single();
        Require(!overlay.IsHitTestVisible && enlarged.Source is Bitmap bitmap
            && picture.GetVisualDescendants().OfType<Image>().Any(image => ReferenceEquals(TileBitmap(image), bitmap))
            && Math.Max(enlarged.Bounds.Width, enlarged.Bounds.Height) > Math.Max(picture.Bounds.Width, picture.Bounds.Height),
            "The native overlay did not enlarge the existing tile bitmap passively.");
        return enlarged;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
