using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Semi.Avalonia.DataGrid;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryFilmstripInteractionTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "8200");

    [Theory]
    [InlineData("Archive toolbar")]
    [InlineData("Downloads reader toolbar")]
    [InlineData("Reader shortcut")]
    public void GalleryEntryFocusFollowsTheReaderMedium(string route) => WithShell(1440, 900, async main =>
    {
        if (route == "Archive toolbar") Click(main.FindControl<Button>("ArchiveNavigationButton")!);
        Assert.Equal(route == "Archive toolbar" ? MainWindow.WorkspacePage.Archive : MainWindow.WorkspacePage.Downloads, main.SelectedPage);
        ArchivePage page = main.ArchivePage;
        await page.OpenReaderOnThreadAsync(ThreadId, () => page.OpenReaderRequested!.Invoke(null));
        await page.MediaLoadTask;
        page.MediaTilesPreference = true;
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        tabs.SelectedItem = page.FindControl<TabItem>("ArchiveMediaTab");
        Settle(main);
        ListBox tiles = SidePanelDesignTests.ById<ListBox>(main, "ArchiveMediaTiles");
        ArchiveAssetRow second = tiles.Items.OfType<ArchiveAssetRow>().Single(row => row.Asset.OriginalFileName == "second.png");
        tiles.SelectedItem = second;
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
        await BooruTestSupport.WaitAsync(() => sidebar.HeaderLine.Contains("second.png", StringComparison.Ordinal)
            && sidebar.Shown != null && !sidebar.IsShowingStalePicture, "the second image on the reader stage");

        if (route == "Reader shortcut")
        {
            Assert.True(Assert.IsAssignableFrom<Control>(tiles.ContainerFromItem(second)).Focus(NavigationMethod.Tab));
            Press(main, Key.Enter, PhysicalKey.Enter);
        }
        else
        {
            Button open = page.FindControl<Button>("ArchiveOpenGallery")!;
            Assert.True(open.IsEffectivelyVisible && open.IsEnabled);
            ContextGestures.Click(open);
        }

        GalleryViewer viewer = await WaitForGalleryAsync(main, "second.png");
        Assert.Equal(route == "Reader shortcut", viewer.Filmstrip.IsKeyboardFocused);
        await AssertArrowsAsync(main, viewer);
    }, thirdImage: true);

    [Fact]
    public void GalleryEntryFocusFollowsTheMediaPageStage() => WithShell(1440, 900, async main =>
    {
        Click(main.FindControl<Button>("MediaNavigationButton")!);
        MediaPage page = Assert.IsType<MediaPage>(main.MediaPageForTests);
        await page.BuildTask;
        await page.UserDataTask;
        await page.PresentTask;
        if (!page.IsPanelShown) page.TogglePanelByShortcut();
        MediaLibraryTileRow[] rows = page.Grid.Items.OfType<MediaLibraryTileRow>().ToArray();
        Assert.Equal(3, rows.Length);
        page.Grid.SelectedItem = rows[1];
        // The panel mounts over several dispatcher turns after the grid is ready.
        await BooruTestSupport.WaitAsync(() => page.Panel is { } panel && page.PanelRow == rows[1]
            && panel.Shown != null && !panel.Load.Awaiting && !panel.IsShowingStalePicture
            && panel.Open.IsEffectivelyVisible && panel.Open.IsEnabled,
            "the second Media page tile on stage");
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
        Assert.Same(rows[1], page.PanelRow);
        // The stage toolbar moves when the picture replaces its loading placeholder.
        Settle(main);
        Point openPosition = sidebar.Open.TranslatePoint(new Rect(sidebar.Open.Bounds.Size).Center, main)!.Value;
        main.MouseMove(openPosition);
        Settle(main);
        ContextGestures.Click(sidebar.Open);
        GalleryViewer viewer = await WaitForGalleryAsync(main, rows[1].Entry.Name!);
        await AssertArrowsAsync(main, viewer);
    }, thirdImage: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheLatestMediaGalleryRequestCanOpen(bool olderFinishesFirst) => WithShell(1440, 900, async main =>
    {
        Click(main.FindControl<Button>("MediaNavigationButton")!);
        MediaPage page = Assert.IsType<MediaPage>(main.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        var rows = page.Grid.Items.OfType<MediaLibraryTileRow>().Take(2).ToArray();
        Assert.Equal(2, rows.Length);
        TaskCompletionSource<CancellationToken>[] entered = [new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)];
        TaskCompletionSource[] release = [new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)];
        int calls = 0;
        main.OpenMediaGalleryArchiveForTests = async token =>
        {
            int call = Interlocked.Increment(ref calls) - 1;
            entered[call].SetResult(token);
            await release[call].Task;
            return await main.SessionHost.OpenArchiveReaderAsync(CancellationToken.None);
        };

        try
        {
            page.Grid.SelectedItem = rows[0];
            Task older = page.OpenSelectedAsync();
            CancellationToken olderToken = await entered[0].Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            page.Grid.SelectedItem = rows[1];
            Task latest = page.OpenSelectedAsync();
            await entered[1].Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(olderToken.IsCancellationRequested);
            if (olderFinishesFirst)
            {
                release[0].SetResult();
                await older;
                Assert.False(main.FindControl<ContentControl>("GalleryHost")!.IsEffectivelyVisible);
            }

            release[1].SetResult();
            await latest;
            await WaitForGalleryAsync(main, rows[1].Entry.Name!);
            Press(main, Key.Escape, PhysicalKey.Escape);
            await BooruTestSupport.WaitAsync(() => !main.FindControl<ContentControl>("GalleryHost")!.IsEffectivelyVisible, "closing the latest gallery");
            release[0].TrySetResult();
            await older;
            Assert.False(main.FindControl<ContentControl>("GalleryHost")!.IsEffectivelyVisible);
            Assert.Equal(rows[1].Entry, Assert.IsType<MediaLibraryTileRow>(page.Grid.SelectedItem).Entry);
        }
        finally
        {
            foreach (TaskCompletionSource waiter in release) waiter.TrySetResult();
        }
    }, thirdImage: true);

    [Theory]
    [InlineData("archive")]
    [InlineData("reader")]
    [InlineData("media")]
    public void PlainFSwitchesFullscreenOnlyInTheActiveMediaContext(string context) => WithShell(1440, 900, async main =>
    {
        Button archive = main.FindControl<Button>("ArchiveNavigationButton")!;
        Assert.True(archive.Focus());
        Press(main, Key.F, PhysicalKey.F);
        Assert.Equal(WindowState.Normal, main.WindowState);
        Control target;
        if (context == "media")
        {
            Click(main.FindControl<Button>("MediaNavigationButton")!);
            MediaPage media = Assert.IsType<MediaPage>(main.MediaPageForTests);
            await media.BuildTask;
            await media.PresentTask;
            Settle(main);
            target = Assert.IsAssignableFrom<Control>(media.Grid.ContainerFromIndex(0));
        }
        else
        {
            Click(archive);
            ArchivePage page = main.ArchivePage;
            target = archive;
            if (context == "reader")
            {
                await page.OpenReaderOnThreadAsync(ThreadId, () => page.OpenReaderRequested!.Invoke(null));
                await page.MediaLoadTask;
                Settle(main);
                target = SidePanelDesignTests.ById<ListBox>(main, "ArchivePosts");
            }
        }
        Assert.True(target.Focus(NavigationMethod.Tab));
        var before = main.SessionHost.GetFavorites().ToArray();
        main.KeyPress(Key.F, RawInputModifiers.None, PhysicalKey.F, null);
        main.KeyPress(Key.F, RawInputModifiers.None, PhysicalKey.F, null);
        main.KeyRelease(Key.F, RawInputModifiers.None, PhysicalKey.F, null);
        Settle(main);
        Assert.Equal(WindowState.FullScreen, main.WindowState);
        Press(main, Key.F, PhysicalKey.F);
        Assert.Equal(WindowState.Normal, main.WindowState);
        Assert.Equal(before, main.SessionHost.GetFavorites().ToArray());
    });

    [Fact]
    public void PlainFSwitchesTheGalleryWindowAndEscapeLeavesTheViewerOpen() => WithShell(1440, 900, async main =>
    {
        await main.OpenGalleryAsync(ThreadId);
        GalleryViewer viewer = await WaitForGalleryAsync(main, "first.png");
        int requests = 0, writes = 0;
        viewer.FullscreenRequested += () => requests++;
        viewer.FavoriteSetRequested += (_, _) => writes++;
        viewer.FavoriteToggleRequested += _ => writes++;
        viewer.FocusGallerySurface();
        Press(main, Key.F, PhysicalKey.F);
        Assert.Equal(WindowState.FullScreen, main.WindowState);
        Press(main, Key.F, PhysicalKey.F);
        Assert.Equal(WindowState.Normal, main.WindowState);
        Press(main, Key.F, PhysicalKey.F);
        Assert.Equal(WindowState.FullScreen, main.WindowState);
        Press(main, Key.Escape, PhysicalKey.Escape);
        Assert.Equal(WindowState.Normal, main.WindowState);
        Assert.Same(viewer, await WaitForGalleryAsync(main, "first.png"));
        Assert.Equal(3, requests);
        Assert.Equal(0, writes);
        Assert.False(viewer.IsFavoriteConfirmOpen);
    });

    [Theory]
    [InlineData("Reader button")]
    [InlineData("Reader return shortcut")]
    [InlineData("Fullscreen Escape")]
    public void ReturningToGalleryFocusesTheCurrentTile(string route) => WithShell(1440, 900, async main =>
    {
        await main.OpenGalleryAsync(ThreadId);
        GalleryViewer viewer = await WaitForGalleryAsync(main, "first.png");
        Press(main, Key.Right, PhysicalKey.ArrowRight);
        await WaitForGalleryAsync(main, "second.png");
        if (route == "Fullscreen Escape")
        {
            main.ToggleFullscreen();
            Settle(main);
            Assert.Equal(WindowState.FullScreen, main.WindowState);
            Assert.True(Find<Button>(viewer, "GalleryNext").Focus(NavigationMethod.Tab));
            Press(main, Key.Escape, PhysicalKey.Escape);
            Assert.Equal(WindowState.Normal, main.WindowState);
        }
        else
        {
            Press(main, Key.T, PhysicalKey.T);
            ListBox posts = main.ArchivePage.FindControl<ListBox>("ArchivePosts")!;
            await BooruTestSupport.WaitAsync(() => main.ArchivePage.CanReturnToGallery
                && posts.SelectedItem is ArchivePostRow { Id: "8201" }, "the reader showing the current gallery post");
            Button back = main.ArchivePage.FindControl<Button>("ArchiveGalleryReturn")!;
            Assert.True(back.IsEffectivelyVisible);
            if (route == "Reader button") ContextGestures.Click(back);
            else Press(main, Key.Left, PhysicalKey.ArrowLeft,
                OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Alt);
        }

        Assert.Same(viewer, await WaitForGalleryAsync(main, "second.png"));
        await AssertArrowsAsync(main, viewer);
    }, thirdImage: true);

    [Fact]
    public void FullscreenGalleryReturnKeepsAnEditorFocusedDuringTheHandoff() => WithShell(1440, 900, async main =>
    {
        await main.OpenGalleryAsync(ThreadId);
        GalleryViewer viewer = await WaitForGalleryAsync(main, "first.png");
        Grid root = main.FindControl<Grid>("WorkspaceRoot")!;
        TextBox editor = new() { Text = "ab", CaretIndex = 0 };
        root.Children.Add(editor);
        main.ToggleFullscreen();
        Settle(main);
        Assert.True(viewer.Focus());

        main.ToggleFullscreen();
        Assert.Equal(WindowState.Normal, main.WindowState);
        Assert.True(editor.Focus());
        Settle(main);
        Press(main, Key.Right, PhysicalKey.ArrowRight);

        Assert.Same(editor, main.FocusManager!.GetFocusedElement());
        Assert.Equal(1, editor.CaretIndex);
        Assert.Equal(0, viewer.Filmstrip.CurrentIndex);
    });

    private static async Task<GalleryViewer> WaitForGalleryAsync(MainWindow main, string fileName)
    {
        ContentControl host = main.FindControl<ContentControl>("GalleryHost")!;
        await BooruTestSupport.WaitAsync(() => host.IsEffectivelyVisible && host.Content is GalleryViewer viewer
            && viewer.CurrentEntry?.Asset.OriginalFileName == fileName
            && viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryNext" && button.IsEnabled),
            "the gallery showing " + fileName);
        Settle(main);
        return Assert.IsType<GalleryViewer>(host.Content);
    }

    private static async Task AssertArrowsAsync(MainWindow main, GalleryViewer viewer)
    {
        GalleryFilmstrip strip = viewer.Filmstrip;
        int start = strip.CurrentIndex;
        Assert.True(start > 0);
        await StepAsync(Key.Right, PhysicalKey.ArrowRight, start + 1);
        await StepAsync(Key.Left, PhysicalKey.ArrowLeft, start);
        await StepAsync(Key.Up, PhysicalKey.ArrowUp, start - 1);
        await StepAsync(Key.Down, PhysicalKey.ArrowDown, start);
        CheckTile();

        async Task StepAsync(Key key, PhysicalKey physical, int target)
        {
            CheckTile();
            Press(main, key, physical);
            await BooruTestSupport.WaitAsync(() => strip.CurrentIndex == target, "the selected medium after " + key);
        }

        void CheckTile()
        {
            Control tile = Assert.IsAssignableFrom<Control>(strip.TileControl(strip.CurrentIndex));
            Assert.Same(tile, main.FocusManager!.GetFocusedElement());
            Assert.True(tile.IsEffectivelyVisible && tile.Bounds.Width > 0);
        }
    }

    [Fact]
    public void FilmstripKeepsTheSelectedMediumWhenMovedOrToggled() =>
        WithGalleryShell(1280, 800, async (main, _, viewer) =>
        {
            GalleryFilmstrip strip = viewer.Filmstrip;
            Assert.True(strip.IsEffectivelyVisible);
            Assert.True(strip.TranslatePoint(default, viewer)!.Value.Y > viewer.Bounds.Height / 2);
            Click(Find<Button>(viewer, "GalleryNext"));
            await BooruTestSupport.WaitAsync(() => strip.CurrentIndex == 1, "second medium selected");

            viewer.ChangeLayoutChoice(GalleryChromeMode.View,
                viewer.LayoutChoice(GalleryChromeMode.View) with { FilmstripDock = GalleryFilmstripDock.Top });
            Settle(main);
            Assert.True(strip.TranslatePoint(default, viewer)!.Value.Y < viewer.Bounds.Height / 2);

            viewer.FocusGallerySurface();
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.False(strip.IsEffectivelyVisible);
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.True(strip.IsEffectivelyVisible);
            Assert.Equal(1, strip.CurrentIndex);
            Assert.Same(strip, Assert.Single(viewer.GetGalleryVisualDescendants().OfType<GalleryFilmstrip>()));
            Assert.Empty(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
        });

    [Fact]
    public void FilmstripDimsItsNeighborsAndFocusStaysOnTheCurrentTile() =>
        WithGalleryShell(1280, 800, (main, _, viewer) =>
        {
            GalleryFilmstrip strip = viewer.Filmstrip;
            Panel[] neighbors = strip.GetVisualDescendants().OfType<Panel>()
                .Where(panel => panel.Classes.Contains("filmstrip-tile-dim")).ToArray();
            Assert.NotEmpty(neighbors);
            Assert.All(neighbors, panel => Assert.Equal(0.55d, panel.Opacity));

            Border Frame() => Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border =>
                border.Classes.Contains("tile-selection-ring") && border.Opacity == 1d);
            viewer.FocusGallerySurface();
            Settle(main);
            Assert.Equal(new Thickness(2), Frame().BorderThickness);
            Assert.Equal(new Thickness(1), Assert.IsType<Border>(Frame().Child).BorderThickness);
            Assert.True(strip.FocusCurrentTile(NavigationMethod.Tab));
            Settle(main);
            Assert.Contains("tile-keyboard-focus", Frame().Classes);
            Assert.Same(main.FindResource(main.ActualThemeVariant, "Workspace.FocusRing"), Frame().BorderBrush);
            Assert.Equal(Brushes.Transparent, strip.BorderBrush);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuickTagLoupeRoundTripAfterCollapsingThePanelTargetsTheNewMediumAndDisposesTheOldController(
        bool useKeyboard) => WithGalleryShell(800, 600, async (main, session, viewer) =>
    {
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry != null && viewer.TagsButton.IsEnabled,
            "first medium and its tags loaded");
        GalleryEntry first = viewer.CurrentEntry!;
        Assert.NotNull(first);

        // 1. Open the compact Tags sidebar for Medium 1.
        Click(viewer.ModeTagButton);
        await BooruTestSupport.WaitAsync(() => viewer.IsTagMode && viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "free Tag mode panel opened on first medium");
        Settle(main);

        GalleryTagPanelController oldController = viewer.TagPanelController!;
        Assert.Equal(first.EntryKey, oldController.Entry.EntryKey);
        QuickTagSurface oldSurface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.True(oldSurface.IsEffectivelyVisible && oldSurface.IsAttachedToVisualTree());
        Assert.True(viewer.Bounds.Width > 0 && viewer.Bounds.Width < GalleryViewer.CompactPostWidth);
        Assert.False(viewer.IsContextOverPicture);
        Assert.True(viewer.PanelSplitter.IsEffectivelyVisible);
        Assert.True(oldController.Session.Ready);
        CancellationToken oldWriteToken = oldController.WriteToken;
        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        if (useKeyboard)
        {
            Press(main, Key.T, PhysicalKey.T, primary | RawInputModifiers.Shift);
            Assert.True(oldSurface.Input.IsKeyboardFocusWithin);
            Button close = Find<Button>(viewer, "GalleryReturnImage");
            Assert.True(close.Focus(NavigationMethod.Tab));
            Press(main, Key.Space, PhysicalKey.Space, RawInputModifiers.None);
        }
        else
        {
            Button close = Find<Button>(viewer, "GalleryReturnImage");
            Assert.True(close.IsEffectivelyVisible && close.IsEffectivelyEnabled);
            Click(close);
        }
        Settle(main);

        Assert.False(viewer.IsTagPanelOpen);
        Assert.Null(viewer.TagPanelController);
        Assert.False(oldSurface.IsAttachedToVisualTree());
        Assert.True(oldWriteToken.IsCancellationRequested);
        Assert.False(oldController.Session.Ready);
        Assert.True(viewer.IsTagMode, "Free Tag mode must survive collapsing its panel.");
        Assert.True(viewer.CanReopenTagInput, "Way back to tag input must remain available.");

        // Switch to the next medium while the tag panel is collapsed.
        Click(Find<Button>(viewer, "GalleryNext"));
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry != null && viewer.CurrentEntry.EntryKey != first.EntryKey,
            "switched to second medium");
        Settle(main);
        GalleryEntry second = viewer.CurrentEntry!;
        Assert.Null(viewer.TagPanelController);
        Assert.True(viewer.IsTagMode);
        await BooruTestSupport.WaitAsync(() => viewer.CanOpenTagInputNow, "tag input available on second medium");
        Settle(main);

        // Reopen Tag input via the platform's media.tags.edit shortcut or the tag-input button.
        if (useKeyboard)
        {
            Press(main, Key.T, PhysicalKey.T, primary | RawInputModifiers.Shift);
        }
        else
        {
            Assert.True(viewer.TagInputButton.IsEffectivelyVisible && viewer.TagInputButton.IsEffectivelyEnabled);
            Click(viewer.TagInputButton);
        }

        await BooruTestSupport.WaitAsync(() => viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "tag input reopened on second medium");
        Settle(main);

        Assert.Empty(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
        GalleryTagPanelController newController = Assert.IsType<GalleryTagPanelController>(viewer.TagPanelController);
        Assert.NotSame(oldController, newController);
        Assert.Equal(second.EntryKey, newController.Entry.EntryKey);
        CancellationToken newWriteToken = newController.WriteToken;
        Assert.False(newWriteToken.IsCancellationRequested);
        QuickTagSurface newSurface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.True(newSurface.IsEffectivelyVisible && newSurface.IsAttachedToVisualTree());
        Assert.True(newSurface.Input.IsKeyboardFocusWithin,
            "Focus must move into the reopened tag input after placement.");

        // Writing a tag now targets ONLY Medium 2, never Medium 1, and does not advance any queue.
        await BooruTestSupport.WaitAsync(() => newSurface.Session.Ready && !newSurface.AwaitingFirstTarget
            && newSurface.CanEditTarget?.Invoke() == true,
            "the reopened tag input's target");
        string tagName = useKeyboard ? "quick_tag_key_second" : "quick_tag_mouse_second";
        newSurface.Input.Text = tagName;
        Assert.True(await newSurface.CommitTypedAsync());
        Settle(main);

        PrivateTagStoreSnapshot snapshot = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Empty(snapshot.TagsOf(MediaTagSubjects.Of(first)!));
        Assert.Equal(tagName, Assert.Single(snapshot.TagsOf(MediaTagSubjects.Of(second)!)).Name.Display);
        Assert.Equal(second.EntryKey, viewer.CurrentEntry!.EntryKey);
    });

    // A refused favorite, a failed tag stamp and the other faults the user triggers inside the gallery must show up IN the gallery:
    // the shell feedback is suppressed while it covers the workspace, so an operation missing from the fault list vanished.
    [Theory]
    [InlineData("gallery.favorite.busy")]
    [InlineData("preferences.tag-stamp")]
    [InlineData("gallery.menu")]
    [InlineData("media.sidecar")]
    [InlineData("media.trash.shared")]
    public void GalleryShowsTheFaultsItsOwnActionsRaise(string operation) => WithGalleryShell(1440, 900, async (main, _, viewer) =>
    {
        System.Reflection.MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        publish.Invoke(main, ["Title", "Message for " + operation, Avalonia.Controls.Notifications.NotificationType.Warning, null, operation]);
        Settle(main);
        WorkspaceBanner banner = await WaitForBannerAsync(viewer);
        FeedbackToastContent content = Assert.IsType<FeedbackToastContent>(banner.Child);
        Assert.True(banner.IsEffectivelyVisible);
        Assert.Contains(content.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Message for " + operation, StringComparison.Ordinal) == true);
        await Task.CompletedTask;
    });

    private static async Task<WorkspaceBanner> WaitForBannerAsync(GalleryViewer viewer)
    {
        WorkspaceBanner? found = null;
        await BooruTestSupport.WaitAsync(() => (found = viewer.GetGalleryVisualDescendants().OfType<WorkspaceBanner>()
            .FirstOrDefault(banner => banner.Name == "GalleryActionFeedback")) != null, "the gallery action feedback");
        return found!;
    }

    // V12: a volume set in the gallery is written to the profile and must reach the reader's players, which start the next video from their options.
    [Fact]
    public void AGalleryVolumeChangeReachesTheReadersVideoOptions() => WithShell(1440, 900, async main =>
    {
        Click(main.FindControl<Button>("ArchiveNavigationButton")!);
        ArchivePage page = main.ArchivePage;
        System.Reflection.FieldInfo configField = typeof(MainWindow).GetField("_config",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Config config = (Config)configField.GetValue(main)!;
        int quieter = config.VideoVolume > 30 ? config.VideoVolume - 25 : config.VideoVolume + 25;
        Assert.NotEqual(quieter, page.InlineVideo.Options.Volume);
        config.VideoVolume = quieter;
        await (Task)typeof(MainWindow).GetMethod("ObserveGalleryPreferenceWriteAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(main, [Task.CompletedTask])!;
        Assert.Equal(quieter, page.InlineVideo.Options.Volume);
    });

    // Neon S3: the toolbar star ignores a click while the favorite write is pending (the shown state is its target; a second click would undo it).
    [Fact]
    public void TheToolbarStarIgnoresAClickWhileTheFavoriteWriteIsPending() => WithGalleryShell(1280, 800, (main, _, viewer) =>
    {
        int requests = 0;
        viewer.FavoriteToggleRequested += _ => requests++;
        ToggleButton star = Find<ToggleButton>(viewer, "GalleryFavorite");
        viewer.SetFavorite(true, pending: true);
        Settle(main);
        star.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent));
        Settle(main);
        Assert.Equal(0, requests);
        Assert.True(star.IsChecked);

        viewer.SetFavorite(true, pending: false);
        Settle(main);
        star.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent));
        Settle(main);
        Assert.Equal(1, requests);
        return Task.CompletedTask;
    });

    // Neon S1: after "Show in thread" (T) the gallery rests behind the large reader; "Show board in Media" leaves that reader instead of doing nothing.
    [Fact]
    public void ShowBoardInMediaLeavesTheReaderAGalleryRestsBehind() => WithGalleryShell(1280, 800, (main, _, viewer) =>
    {
        const System.Reflection.BindingFlags nonPublic = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(MainWindow).GetMethod("OpenGalleryReader", nonPublic)!.Invoke(main, null);
        Assert.True((bool)typeof(MainWindow).GetField("_largeReaderOpen", nonPublic)!.GetValue(main)!);
        typeof(MainWindow).GetMethod("SuspendGallery", nonPublic)!.Invoke(main, null);
        Assert.True((bool)typeof(MainWindow).GetField("_gallerySuspended", nonPublic)!.GetValue(main)!);
        main.ShowBoardInMedia(new ResourceId("4chan", "g"));
        Settle(main);
        Assert.Equal(MainWindow.WorkspacePage.Media, main.SelectedPage);
        Assert.False((bool)typeof(MainWindow).GetField("_largeReaderOpen", nonPublic)!.GetValue(main)!);
        return Task.CompletedTask;
    });

    private static void WithGalleryShell(int width, int height,
        Func<MainWindow, DesktopSessionHost, GalleryViewer, Task> exercise) =>
        WithShell(width, height, async (main, session) =>
        {
            await main.OpenGalleryAsync(ThreadId);
            GalleryViewer viewer = await WaitForGalleryAsync(main, "first.png");
            await exercise(main, session, viewer);
        });

    private static void WithShell(int width, int height, Func<MainWindow, Task> exercise, bool thirdImage = false) =>
        WithShell(width, height, (main, _) => exercise(main), thirdImage);

    private static void WithShell(int width, int height,
        Func<MainWindow, DesktopSessionHost, Task> exercise, bool thirdImage = false) => BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            TransientPopupPolicy.Install();
            WorkspaceFocusInput.Install();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"),
                FirstRunSetupVersion = 1,
                Language = "en",
                WorkspaceMode = "Advanced",
                WindowWidth = width,
                WindowHeight = height,
                ReaderMediaSidebar = true,
                DownloadsPaused = true,
                SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);

            await SeedThreadAsync(profile.Path, thirdImage);

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow main = new(session)
            {
                Width = width,
                Height = height,
                Classes = { MotionPolicy.OffClass }
            };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask;
            Settle(main);

            await exercise(main, session);
        });

    private static async Task SeedThreadAsync(string profile, bool thirdImage)
    {
        string media = Path.Combine(profile, "GalleryFilmstripInteractionFixture");
        Directory.CreateDirectory(media);

        byte[] firstPng = CreatePng(640, 360, SKColors.CornflowerBlue);
        byte[] secondPng = CreatePng(640, 360, SKColors.DarkOrange);
        await File.WriteAllBytesAsync(Path.Combine(media, "first.png"), firstPng);
        await File.WriteAllBytesAsync(Path.Combine(media, "second.png"), secondPng);

        Dictionary<string, object> entries = new();
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();

        CapturedAttachment Attach(string postId, string id, string name, byte[] bytes)
        {
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string md5 = Convert.ToBase64String(MD5.HashData(bytes));
            MediaProviderMetadata provider = new(id, "original", "https://offline.invalid/" + name,
                name, bytes.Length, md5, sha256);
            MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
            string revision = MediaRevisionKeys.CreateAttachmentKey(ThreadId, postId, 0, provider);
            string assetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new[] { name, id, name, sha256 })))).ToLowerInvariant();
            object entry = new
            {
                MediaIdentifier = id, Variant = provider.Variant, SourceUrl = provider.Url,
                FileName = name, Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = name
            };
            entries[name] = entry;
            assets[assetId] = new { RequestedFileName = name, Entry = entry };
            bindings[revision] = new(new(ThreadId, postId, 0, revision),
                MediaRevisionKeys.CreateAcquisitionKey(ThreadId, provider), assetId, provider, actual,
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
            return new(0, id, provider.Variant, provider.Url, name, ExpectedSize: bytes.Length, ExpectedMd5: md5)
            {
                ExpectedSha256 = sha256, AttachmentRevisionKey = revision
            };
        }

        CapturedAttachment a1 = Attach("8200", "m1", "first.png", firstPng);
        CapturedAttachment a2 = Attach("8201", "m2", "second.png", secondPng);
        CapturedAttachment[] thirdAttachments = [];
        if (thirdImage)
        {
            byte[] thirdPng = CreatePng(640, 360, SKColors.MediumSeaGreen);
            await File.WriteAllBytesAsync(Path.Combine(media, "third.png"), thirdPng);
            thirdAttachments = [Attach("8202", "m3", "third.png", thirdPng)];
        }
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        List<CapturedPost> posts =
        [
            new CapturedPost("8200", 0, PostFieldPresence.All, Author: "Anonymous", Subject: "Interaction Thread",
                Html: "<p>First interaction post.</p>", Attachments: [a1]),
            new CapturedPost("8201", 1, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Second interaction post.</p>", Attachments: [a2]),
            new CapturedPost("8202", 2, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Third interaction post.</p>", Attachments: thirdAttachments),
            new CapturedPost("8203", 3, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fourth interaction post.</p>"),
            new CapturedPost("8204", 4, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fifth interaction post.</p>")
        ];

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, "https://boards.4chan.org/g/thread/8200",
            "Interaction Thread", ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
