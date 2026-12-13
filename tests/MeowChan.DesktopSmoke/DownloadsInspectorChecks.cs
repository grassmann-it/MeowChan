using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsInspectorChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1440, 920);
        DesktopThreadEntry first = SnapshotFixtures.Thread(980000001, ShowcaseData.Hero.Thread!, "Landscape sketchbook", 8, 8, board: "wg");
        DesktopThreadEntry second = SnapshotFixtures.Thread(980000002, "900000002", "Coastal light", 3, 3, board: "wg");
        first = first with { Snapshot = first.Snapshot with { Id = ShowcaseData.Hero } };
        second = second with { Snapshot = second.Snapshot with { Id = ShowcaseData.Hero with { Thread = "900000002" } } };
        Exception? failureBeforeCleanup = null;
        try
        {
            await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [first, second],
                [SnapshotFixtures.Board(980000003, "wg")]);
            try { await CheckAsync(window, synthetic, first, second); }
            catch (Exception error)
            {
                failureBeforeCleanup = error;
                throw;
            }
        }
        catch (Exception cleanup) when (failureBeforeCleanup != null && !ReferenceEquals(cleanup, failureBeforeCleanup))
        {
            SmokeCleanup.Diagnose(() => Console.Error.WriteLine("SMOKE downloads inspector cleanup: " + cleanup));
            ExceptionDispatchInfo.Throw(failureBeforeCleanup);
        }

        await MediaRetryChecks.RunAsync(window);
        Console.WriteLine("SMOKE downloads inspector: expanded text-only, image-only and empty replies, exact reader and gallery targets, focus return, board state, cached previews, persisted dock width and compact layout.");
    }

    private static async Task CheckAsync(MainWindow window, SyntheticShellRows synthetic,
        DesktopThreadEntry first, DesktopThreadEntry second)
    {
        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        threads.SelectedItem = synthetic.Threads[0];
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        var tiles = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
        if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        var previews = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        Require(ReferenceEquals(previews.SelectedItem, window.FindControl<TabItem>("InspectorPostTab")),
            "Posts was not the default detail tab.");
        var recent = window.FindControl<InspectorRecentPostList>("InspectorRecentList")!;
        Require(ReferenceEquals(previews.SelectedItem, window.FindControl<TabItem>("InspectorPostTab"))
            && inspector.IsVisualAncestorOf(recent), "The right Details panel must show the selected Posts tab.");
        await Program.WaitUntilAsync(() => recent.ItemCount == 10 && OpeningRow() is { } row && HasBitmap(row), Details);
        Border openingMedia = CheckPostThumbnail(OpeningRow()!, window.SessionHost.Config.ReaderOpeningMediaWidth,
            window.SessionHost.Config.InspectorCompactThumbnailBelow);
        var workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
        var splitter = window.FindControl<GridSplitter>("WorkspaceInspectorSplitter")!;
        Require(splitter.IsEffectivelyVisible && splitter.ResizeBehavior == GridResizeBehavior.PreviousAndNext
            && workspace.ColumnDefinitions[2].MinWidth == 288 && workspace.ColumnDefinitions[2].MaxWidth == ThreadPreviewRules.MaximumDockWidth(workspace.Bounds.Width),
            "The docked inspector splitter did not constrain the details column.");
        Require(Part<TextBlock>(OpeningRow()!, "RecentPostSubject").Text == "Alpine light",
            "The opening post subject was not shown.");
        Require(tiles.ItemCount == 0, "The media tab was populated before being selected.");
        Require(AutomationProperties.GetLabeledBy(Part<ReaderBodyTextBlock>(OpeningRow()!, "RecentPostText")) is TextBlock,
            "The post text did not inherit the post metadata label.");
        Require(((InspectorRecentPost)recent.Items[0]!).Id == ShowcaseData.Hero.Thread
            && ((InspectorRecentPost)recent.Items[1]!).Id == ShowcaseData.InspectorLongReply,
            "The opening post and most recent reply were out of order.");

        window.Hide();
        Require(!HasBitmap(openingMedia), "Hiding the window retained the opening post bitmap.");
        window.Show();
        await Program.WaitUntilAsync(() => OpeningRow() is { } row && HasBitmap(row), Details);
        await CaptureThemesAsync(window, "post");

        ListBoxItem openingRow = OpeningRow()!;
        ReaderBodyTextBlock body = Part<ReaderBodyTextBlock>(openingRow, "RecentPostText");
        ReaderBodyDocument document = body.Document!;
        object? posts = recent.ItemsSource;
        await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { CompletedMedia = 7 } });
        Require(recent.OpenPostId == ShowcaseData.Hero.Thread && ReferenceEquals(document, body.Document)
            && ReferenceEquals(posts, recent.ItemsSource), "A media completion replaced or folded the post projection.");
        window.ArchivePage.ReaderView.HideMedia = true;
        Require(!HasBitmap(recent) && recent.OpenPostId == ShowcaseData.Hero.Thread && ReferenceEquals(document, body.Document),
            "Hiding reader media did not retire the post thumbnails or disturbed the captured text.");
        window.ArchivePage.ReaderView.HideMedia = false;
        await Program.WaitUntilAsync(() => OpeningRow() is { } row && HasBitmap(row), Details);

        ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
        window.Activate();
        await Program.WaitUntilAsync(() => window.IsActive, Details);
        Require(openingRow.Focus(), "The opening post could not take focus.");
        Press(openingRow, Key.Space);
        await Program.WaitUntilAsync(() => gallery.IsVisible
            && gallery.Content is GalleryViewer { CurrentEntry.Post.PostId: "900000001" }, Details);
        Require(((GalleryViewer)gallery.Content!).Filmstrip.Count == 8, "The opening post did not open the full thread gallery.");
        CloseGallery((GalleryViewer)gallery.Content!);
        await Program.WaitUntilAsync(() => !gallery.IsVisible && openingRow.IsFocused && HasBitmap(openingRow), Details);
        Tap(Part<Grid>(openingRow, "RecentPostSummary"));
        Require(Part<StackPanel>(openingRow, "RecentPostDetails").IsVisible && inspector.IsVisible
            && openingRow.IsFocused, "Clicking the opening post folded it or displaced focus.");

        ListBoxItem? OpeningRow() => recent.ContainerFromIndex(0) as ListBoxItem;
        ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
        ListBox readerPosts = window.ArchivePage.FindControl<ListBox>("ArchivePosts")!;
        Control longReply = await RealizeRecentAsync(0);
        InspectorRecentPost longPost = (InspectorRecentPost)longReply.DataContext!;
        Require(!longPost.Excerpt.Contains(ShowcaseData.InspectorReplyTail, StringComparison.Ordinal) && !HasBitmap(longReply),
            "The collapsed text-only reply showed the full text or an unrelated picture.");
        longReply.Focus();
        Press(longReply, Key.Space);
        Control longDetails = Part<StackPanel>(longReply, "RecentPostDetails");
        Require(!reader.IsVisible && longReply.IsFocused && longDetails.IsVisible,
            "Space did not expand the reply in place and keep focus on its row.");
        // MR-02: the text is the reader's own block and shows in full; the row does not scroll it inside itself.
        ReaderBodyTextBlock longText = Part<ReaderBodyTextBlock>(longReply, "RecentPostText");
        await Program.WaitUntilAsync(() => longText.IsEffectivelyVisible && longText.Bounds.Height > 0,
            () => $"long reply visible={longText.IsEffectivelyVisible}, bounds={longText.Bounds}; {Details()}");
        Require(longText.PlainText.Contains(ShowcaseData.InspectorReplyTail, StringComparison.Ordinal)
            && !Part<Grid>(longReply, "RecentPostSummary").GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsVisible && text.Opacity > 0 && text.Text == longPost.Excerpt),
            "The expanded reply does not show the original longer text in place of its excerpt.");
        Button readLong = Part<Button>(longReply, "RecentPostRead");
        CheckPostTabPath(longReply, longReply, readLong);
        Press(longReply, Key.Enter);
        await Program.WaitUntilAsync(() => reader.IsVisible
            && readerPosts.SelectedItem is ArchivePostRow { Id: ShowcaseData.InspectorLongReply }, Details);
        Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
        await Program.WaitUntilAsync(() => !reader.IsVisible && longReply.IsFocused, Details);
        Require(longDetails.IsVisible, "Returning from the Reader lost the expanded reply.");
        Tap(Part<Grid>(longReply, "RecentPostSummary"));
        Require(!longDetails.IsVisible && !reader.IsVisible, "A single click did not collapse in place.");

        Control emptyReply = await RealizeRecentAsync(1);
        Tap(Part<Grid>(emptyReply, "RecentPostSummary"));
        Require(Part<StackPanel>(emptyReply, "RecentPostDetails").IsVisible && !reader.IsVisible && !HasBitmap(emptyReply),
            "A reply with no text or media could not be expanded.");

        ListBoxItem imageReply = await RealizeRecentAsync(2);
        Require(imageReply.DataContext is InspectorRecentPost { Id: ShowcaseData.InspectorImageReply, Excerpt.Length: 0, ExpandedText.Length: 0 },
            "The image-only fixture row had the wrong post or contained text.");
        // A real click focuses the row before Tapped. Pin that same virtualized row while its bitmap and layout settle.
        Require(imageReply.Focus(), "The image-only reply could not take focus before its tap.");
        Grid imageSummary = Part<Grid>(imageReply, "RecentPostSummary");
        Border recentImage = Part<Border>(imageSummary, "RecentPostThumbnail");
        StackPanel imageDetails = Part<StackPanel>(imageReply, "RecentPostDetails");
        Require(!imageDetails.IsVisible, "The image reply was already expanded before its tap.");
        await Program.WaitUntilAsync(() => ReadyImageRow() && ProbeRecentHeader(imageReply).Hit
            && recentImage.Background is Avalonia.Media.ImageBrush { Source: Bitmap } && recentImage.Bounds.Width > 0,
            () => $"image reply={(imageReply.DataContext as InspectorRecentPost)?.Id}, focused={imageReply.IsFocused}, "
                + $"visible={imageReply.IsEffectivelyVisible}, header hit={ProbeRecentHeader(imageReply).Hit}, "
                + $"bitmap={recentImage.Background is Avalonia.Media.ImageBrush { Source: Bitmap }}, arranged={recentImage.Bounds.Width}; {Details()}");
        Tap(imageSummary);
        Require(!reader.IsVisible && recent.SelectedItem is InspectorRecentPost { Id: ShowcaseData.InspectorImageReply },
            "Tapping the image reply did not select that reply without leaving the inspector.");
        await Program.WaitUntilAsync(() => ReadyImageRow() && imageDetails.IsEffectivelyVisible && HasBitmap(recentImage),
            () => $"image reply={(imageReply.DataContext as InspectorRecentPost)?.Id}, expanded={imageDetails.IsVisible}, "
                + $"thumbnail={recentImage.Bounds}, row={imageReply.Bounds}; {Details()}");

        bool ReadyImageRow() => imageReply.IsFocused && ReferenceEquals(recent.ContainerFromIndex(3), imageReply)
            && imageReply.DataContext is InspectorRecentPost { Id: ShowcaseData.InspectorImageReply };
        Border picture = CheckPostThumbnail(imageReply, window.SessionHost.Config.ReaderThumbnailWidth,
            window.SessionHost.Config.InspectorCompactThumbnailBelow);
        Control pictureFrame = (Control)picture.GetVisualAncestors().First(ancestor => ancestor is Border { Focusable: true });
        ReaderBodyTextBlock imageText = Part<ReaderBodyTextBlock>(imageReply, "RecentPostText");
        Require(!imageText.IsEffectivelyVisible && !imageText.Focusable, "The image-only reply exposed an empty text block.");
        Button readImage = Part<Button>(imageReply, "RecentPostRead");
        Press(imageReply, Key.Tab);
        Require(pictureFrame.IsFocused, "Tab from the image-only reply did not reach its picture.");
        CheckPostTabPath(imageReply, pictureFrame, readImage);
        SmokeActionClick.Execute(readImage);
        await CheckImageReaderAndReturnAsync();
        Tap(Part<Grid>(await RealizeRecentAsync(2), "RecentPostSummary"), twice: true);
        await CheckImageReaderAndReturnAsync();

        Control reply = await RealizeRecentAsync(3);
        recent.SelectedIndex = 4;
        reply.Focus();
        Press(reply, Key.Enter);
        await Program.WaitUntilAsync(() => reader.IsVisible
            && readerPosts.SelectedItem is ArchivePostRow { Id: "900000007" }, Details);
        Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
        await Program.WaitUntilAsync(() => !reader.IsVisible && reply.IsFocused, Details);

        longReply = await RealizeRecentAsync(0);
        longReply.Focus();
        Press(longReply, Key.Space);
        Press(longReply, Key.Enter);
        await Program.WaitUntilAsync(() => reader.IsVisible
            && readerPosts.SelectedItem is ArchivePostRow { Id: ShowcaseData.InspectorLongReply }, Details);
        await HideReaderPostAsync(ShowcaseData.Hero.Thread!);
        await HideReaderPostAsync(ShowcaseData.InspectorLongReply);
        Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
        await Program.WaitUntilAsync(() => !reader.IsVisible && recent.ItemCount == 8
            && window.FindControl<TextBlock>("InspectorPostNotice")!.Text == Texts.T("detail.openingPostUnavailable"), Details);
        Require(recent.Items.Cast<InspectorRecentPost>().All(post => post.Id != ShowcaseData.InspectorLongReply
                && post.Id != ShowcaseData.Hero.Thread) && recent.OpenPostId == null,
            "Hiding captured posts in the Reader left their original inspector text or thumbnail accessible.");
        Require(await window.ArchivePage.UnhidePostAsync(ShowcaseData.Hero, ShowcaseData.Hero.Thread!)
            && await window.ArchivePage.UnhidePostAsync(ShowcaseData.Hero, ShowcaseData.InspectorLongReply),
            "The fixture filters could not be restored.");
        await Program.WaitUntilAsync(() => recent.ItemCount == 10 && OpeningRow() is { } row && HasBitmap(row), Details);

        window.ArchivePage.ReaderView.HideMedia = true;
        window.ArchivePage.ReaderView.HideMedia = false;
        threads.SelectedItem = synthetic.Threads[1];
        await Program.WaitUntilAsync(() => recent.ItemCount == 3 && recent.ContainerFromIndex(0) is Control secondReply
            && HasBitmap(secondReply), Details);
        string secondOpening = ((InspectorRecentPost)recent.Items[0]!).Id;
        await Program.WaitUntilAsync(() => recent.OpenPostId == secondOpening
            && (!recent.SplitMode || (recent.SelectedItem as InspectorRecentPost)?.Id == secondOpening),
            () => $"Expected new thread's opening post {secondOpening}; open {recent.OpenPostId}, selected {(recent.SelectedItem as InspectorRecentPost)?.Id}, split {recent.SplitMode}");
        Require(recent.Items.Cast<InspectorRecentPost>().All(post => post.Id != ShowcaseData.InspectorImageReply),
            "The new thread inherited the previous thread's reply.");
        threads.SelectedItem = synthetic.Threads[0];
        await Program.WaitUntilAsync(() => recent.ItemCount == 10, Details);

        Require(((TabItem)previews.SelectedItem!).Focus(), "The Posts tab could not take focus.");
        Press((Control)window.FocusManager!.GetFocusedElement()!, Key.Right);
        Require(ReferenceEquals(previews.SelectedItem, window.FindControl<TabItem>("InspectorMediaTab")), "The Details tabs did not support arrow navigation.");
        await Program.WaitUntilAsync(() => tiles.ItemCount == 8 && Loaded(tiles)
            && window.SessionHost.Config.LastInspectorTab == InspectorDetailTab.Media, Details);
        ColumnDefinition detailsColumn = workspace.ColumnDefinitions[2];
        string profile = window.SessionHost.Config.ProfileDirectory!;
        double initialDockWidth = window.SessionHost.Config.DownloadsInspectorDockWidth
            ?? ThreadPreviewRules.DefaultDockWidth(window.Bounds.Width);
        Require(Math.Abs(detailsColumn.ActualWidth - initialDockWidth) < 1,
            "The inspector did not apply the dock width from the profile.");
        GridLength originalWidth = detailsColumn.Width;
        double originalIncrement = splitter.KeyboardIncrement;
        splitter.Focus();
        try
        {
            splitter.KeyboardIncrement = 1200;
            Press(splitter, Key.Left);
            window.UpdateLayout();
            Require(Math.Abs(detailsColumn.ActualWidth - ThreadPreviewRules.MaximumDockWidth(workspace.Bounds.Width)) < 1, "Left arrow did not widen details to the dock maximum.");
            Press(splitter, Key.Right);
            window.UpdateLayout();
            Require(Math.Abs(detailsColumn.ActualWidth - 288) < 1, "Right arrow did not narrow details to the dock minimum.");
            await Program.WaitUntilAsync(() => Config.LoadConfig(profile).DownloadsInspectorDockWidth == 288, Details);
        }
        finally
        {
            splitter.KeyboardIncrement = originalIncrement;
            detailsColumn.Width = originalWidth;
            window.UpdateLayout();
        }
        await Program.WaitUntilAsync(() => Config.LoadConfig(profile).DownloadsInspectorDockWidth == initialDockWidth, Details);
        await CaptureThemesAsync(window, "media");

        Image initial = tiles.GetVisualDescendants().OfType<Image>().First(image => image.Source is Bitmap);
        var cachedPreview = initial.Source;
        await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { Downloads = new(4, 1) } });
        Require(ReferenceEquals(initial.Source, cachedPreview), "A progress-only projection discarded a visible thumbnail.");

        Button sizing = window.FindControl<Button>("InspectorMediaSettings")!;
        sizing.Flyout!.ShowAt(sizing);
        window.FindControl<SettingsNumberInput>("InspectorPostCount")!.Value = Config.InspectorPostLimitMinimum;
        window.FindControl<SettingsNumberInput>("InspectorTileCount")!.Value = Config.InspectorTileCountMinimum;
        window.FindControl<SettingsNumberInput>("InspectorTileSize")!.Value = 88;
        window.FindControl<SettingsNumberInput>("InspectorTileMinimumEdge")!.Value = 144;
        window.FindControl<SettingsNumberInput>("InspectorTileMaximumEdge")!.Value = 240;
        SmokeActionClick.Execute(window.FindControl<Button>("InspectorMediaApply")!);
        await Program.WaitUntilAsync(() => !sizing.Flyout.IsOpen && tiles.ItemCount == 8 && Loaded(tiles), Details);
        Require(window.SessionHost.Config.InspectorTileSize == 88, "Changing tile size did not save the preference.");
        Require(window.SessionHost.Config.InspectorTileMinimumEdge == 144
            && window.SessionHost.Config.InspectorTileMaximumEdge == 240,
            "Changing the media tile edge bounds did not save the preferences.");
        Require(window.SessionHost.Config.InspectorPostLimit == Config.InspectorPostLimitMinimum,
            "The recent post limit was not saved.");

        // The second tile must open its own occurrence and keep the full gallery sequence.
        tiles.SelectedIndex = 0;
        ListBoxItem firstTile = (ListBoxItem)tiles.ContainerFromIndex(0)!;
        firstTile.Focus();
        Press(firstTile, Key.End);
        await Program.WaitUntilAsync(() => tiles.ContainerFromIndex(tiles.ItemCount - 1)?.IsFocused == true, Details);
        Press((ListBoxItem)tiles.ContainerFromIndex(tiles.ItemCount - 1)!, Key.Home);
        await Program.WaitUntilAsync(() => tiles.ContainerFromIndex(0)?.IsFocused == true, Details);
        Press((ListBoxItem)tiles.ContainerFromIndex(0)!, Key.Right);
        await Program.WaitUntilAsync(() => tiles.SelectedIndex == 1 && tiles.ContainerFromIndex(1)?.IsFocused == true, Details);
        ListBoxItem tile = (ListBoxItem)tiles.ContainerFromIndex(1)!;
        var entry = (GalleryEntry)tiles.SelectedItem!;
        Require(AutomationProperties.GetName(tile)?.Contains(entry.Asset.OriginalFileName!, StringComparison.Ordinal) == true,
            "The tile lacked a file-specific accessible name.");
        tile.Focus();
        await Program.WaitUntilAsync(() => HasBitmap(tile), Details);
        window.UpdateLayout();
        CheckPreviewDimensions(window, tile);
        Program.CaptureWindow(window, "smoke-downloads-inspector-media-88.png");
        ShowBorrowedPreview(tile);
        Press(tile, Key.Escape);
        Require(Overlay(tile) == null && inspector.IsVisible && tile.IsFocused,
            "Escape closed Details or moved focus instead of dismissing the media preview.");
        ShowBorrowedPreview(tile);
        window.ArchivePage.ReaderView.HideMedia = true;
        Require(Overlay(tile) == null, "Hiding Reader media left a full inspector preview open.");
        Press(tile, Key.P);
        Require(Overlay(tile) == null, "Keyboard preview bypassed Hide Media.");
        window.ArchivePage.ReaderView.HideMedia = false;
        await Program.WaitUntilAsync(() => tiles.ContainerFromIndex(1) is ListBoxItem ready && HasBitmap(ready), Details);
        tiles.SelectedIndex = 1;
        tile = (ListBoxItem)tiles.ContainerFromIndex(1)!;
        tile.Focus();
        ShowBorrowedPreview(tile);
        Press(tile, Key.Left);
        Require(Overlay(tile) == null && tiles.SelectedIndex == 0, "Arrow navigation left a stale image preview.");
        Press((ListBoxItem)tiles.ContainerFromIndex(0)!, Key.Right);
        Require(tile.IsFocused, "Keyboard navigation did not restore the second tile as the current target.");
        ShowBorrowedPreview(tile);
        Press(tile, Key.Enter);
        await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.Content is GalleryViewer
            && gallery.GetVisualDescendants().OfType<Image>().Any(image => image.Name == "GalleryImage" && image.Source is Bitmap));
        var viewer = (GalleryViewer)gallery.Content!;
        Require(viewer.CurrentEntry?.EntryKey == entry.EntryKey, "Enter opened the gallery at the wrong occurrence.");
        Require(viewer.Filmstrip.Count == 8, "The gallery did not retain the eight media occurrences.");
        Require(!Loaded(tiles) && Overlay(tiles) == null, "Covered inspector retained a bitmap or large preview.");
        CloseGallery(viewer);
        await Program.WaitUntilAsync(() => !gallery.IsVisible && tile.IsFocused && Loaded(tiles), Details);

        threads.SelectedItem = synthetic.Threads[1];
        await Program.WaitUntilAsync(() => tiles.ItemCount == 3 && Loaded(tiles), Details);
        Require(tiles.Items.Cast<GalleryEntry>().All(value => value.Key.Thread == second.Snapshot.Id),
            "A thumbnail from the previous selection survived a new selection.");

        TabControl downloadTabs = window.FindControl<TabControl>("DownloadsTabs")!;
        downloadTabs.SelectedIndex = 1;
        window.FindControl<DataGrid>("BoardsDataGrid")!.SelectedItem = synthetic.Boards[0];
        previews.SelectedItem = window.FindControl<TabItem>("InspectorPostTab");
        await Program.WaitUntilAsync(() => window.FindControl<TextBlock>("InspectorPostNotice")!.Text == Texts.T("detail.boardPreview")
            && recent.ItemCount == 0 && tiles.ItemCount == 0, Details);
        downloadTabs.SelectedIndex = 0;
        threads.SelectedItem = synthetic.Threads[0];
        await Program.WaitUntilAsync(() => recent.ItemCount == Config.InspectorPostLimitMinimum + 1, Details);
        previews.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab");
        await Program.WaitUntilAsync(() => tiles.ItemCount == 8 && Loaded(tiles), Details);

        splitter.Focus();
        Press(splitter, initialDockWidth <= 404 ? Key.Left : Key.Right);
        window.UpdateLayout();
        double dockWidth = detailsColumn.Width.Value;
        Require(Math.Abs(dockWidth - initialDockWidth) > 1, "The dock width did not change before opening the overlay.");
        await WorkViewCaptures.ResizeAsync(window, 960, 710);
        if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && tiles.IsEffectivelyVisible
            && !splitter.IsEffectivelyVisible && Grid.GetColumn(inspector) == 0
            && Grid.GetColumnSpan(inspector) == 3 && workspace.ColumnDefinitions[2].ActualWidth == 0
            && Math.Abs(inspector.Bounds.Width - 320) < 1,
            () => $"compact inspector: window={window.ClientSize}, visible={inspector.IsEffectivelyVisible}, "
                + $"tiles={tiles.IsEffectivelyVisible}, splitter={splitter.IsEffectivelyVisible}, "
                + $"column={Grid.GetColumn(inspector)}, span={Grid.GetColumnSpan(inspector)}, "
                + $"dockWidth={workspace.ColumnDefinitions[2].ActualWidth}, inspector={inspector.Bounds}");
        Program.CaptureWindow(window, "smoke-downloads-inspector-compact.png");
        SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
        await Program.WaitUntilAsync(() => !inspector.IsVisible && !tiles.IsEffectivelyVisible && !Loaded(tiles));
        await Program.WaitUntilAsync(() =>
        {
            Config saved = Config.LoadConfig(profile);
            return saved.WindowWidth < 1120 && saved.DownloadsInspectorDockWidth == dockWidth;
        }, Details);
        await WorkViewCaptures.ResizeAsync(window, 1440, 920);
        await Program.WaitUntilAsync(() => splitter.IsEffectivelyVisible && Math.Abs(detailsColumn.ActualWidth - dockWidth) < 1,
            Details);
        detailsColumn.Width = originalWidth;
        await Program.WaitUntilAsync(() => Config.LoadConfig(profile).DownloadsInspectorDockWidth == initialDockWidth, Details);
        await CheckMediaStageLayoutsAsync(window, inspector, tiles, gallery);

        async Task<ListBoxItem> RealizeRecentAsync(int index)
        {
            int firstReply = recent.Items[0] is InspectorRecentPost post && post.Id == ShowcaseData.Hero.Thread ? 1 : 0;
            var expected = (InspectorRecentPost)recent.Items[index + firstReply]!;
            ListBoxItem? row = null;
            int currentIndex = index + firstReply;
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                currentIndex = recent.Items.OfType<InspectorRecentPost>().ToList().FindIndex(post => post.Id == expected.Id);
                row = currentIndex < 0 ? null : recent.ContainerFromIndex(currentIndex) as ListBoxItem;
                if (currentIndex < 0) return false;
                if (row is { IsEffectivelyVisible: true, DataContext: InspectorRecentPost bound }
                    && bound.Id == expected.Id && recent.IsVisualAncestorOf(row))
                {
                    var probe = ProbeRecentHeader(row);
                    if (probe.Hit) return true;
                    // The item can be taller than the viewport. Bring its header into view after the prior row's expansion settled.
                    if (probe.Header != null) probe.Header.BringIntoView();
                    else recent.ScrollIntoView(currentIndex);
                }
                else recent.ScrollIntoView(currentIndex);
                return false;
            }, () =>
            {
                var probe = ProbeRecentHeader(row);
                string? actual = (row?.DataContext as InspectorRecentPost)?.Id;
                return $"expected post={expected.Id}, bound post={actual ?? "<none>"}, index={currentIndex}, "
                    + $"same model={ReferenceEquals(row?.DataContext, expected)}, row visible={row?.IsEffectivelyVisible}, "
                    + $"header visible={probe.Header?.IsEffectivelyVisible}, header={probe.HeaderBounds}, viewport={probe.Viewport}, "
                    + $"unclipped header={probe.VisibleBounds}, viewport hit={probe.Hit}; {Details()}";
            });
            return row!;
        }

        (Grid? Header, Rect HeaderBounds, Rect Viewport, Rect VisibleBounds, bool Hit) ProbeRecentHeader(ListBoxItem? row)
        {
            Grid? header = row?.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid => grid.Name == "RecentPostSummary");
            ScrollContentPresenter? viewport = row?.FindAncestorOfType<ScrollContentPresenter>();
            if (header?.TranslatePoint(default, window) is not { } headerOrigin
                || viewport?.TranslatePoint(default, window) is not { } viewportOrigin)
                return (header, default, default, default, false);
            Rect headerBounds = new(headerOrigin, header.Bounds.Size);
            Rect viewportBounds = new(viewportOrigin, viewport.Bounds.Size);
            Rect visible = headerBounds.Intersect(viewportBounds).Intersect(new Rect(window.ClientSize));
            bool hit = visible.Width > 0 && visible.Height > 0 && header.IsEffectivelyVisible
                && window.InputHitTest(visible.Center) is Visual target
                && (ReferenceEquals(header, target) || header.IsVisualAncestorOf(target));
            return (header, headerBounds, viewportBounds, visible, hit);
        }

        async Task HideReaderPostAsync(string id)
        {
            await Program.WaitUntilAsync(() => readerPosts.Items.OfType<ArchivePostRow>().Any(post => post.Id == id && !post.IsStub), Details);
            ArchivePostRow post = readerPosts.Items.OfType<ArchivePostRow>().Single(row => row.Id == id);
            ContextMenu menu = window.ArchivePage.BuildPostMenu(post, readerPosts);
            SmokeActionClick.Execute(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "post.hide")));
            await window.ArchivePage.PostFilterTask;
            Require(window.ArchivePage.PostFilters?.IsHidden(ShowcaseData.Hero, id) == true,
                "The Reader's Hide post action did not save its filter.");
        }

        async Task CheckImageReaderAndReturnAsync()
        {
            await Program.WaitUntilAsync(() => reader.IsVisible
                && readerPosts.SelectedItem is ArchivePostRow { Id: ShowcaseData.InspectorImageReply }, Details);
            Require(!HasBitmap(recent), "The covered mini-reader retained a thumbnail lease.");
            Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
            await Program.WaitUntilAsync(() => !reader.IsVisible
                && window.FocusManager?.GetFocusedElement() is ListBoxItem { DataContext: InspectorRecentPost { Id: ShowcaseData.InspectorImageReply } } row
                && recent.IsVisualAncestorOf(row) && HasBitmap(row), Details);
        }

        string Details() => $"items={tiles.ItemCount}; visible={tiles.IsEffectivelyVisible}; inspector={inspector.Bounds}; "
            + $"grid={tiles.Bounds}; notice={window.FindControl<TextBlock>("InspectorMediaNotice")!.Text}; "
            + $"posts={recent.ItemCount}; postNotice={window.FindControl<TextBlock>("InspectorPostNotice")!.Text}";
    }

    private static async Task CheckMediaStageLayoutsAsync(MainWindow window, Border inspector, InspectorMediaGrid tiles, ContentControl gallery)
    {
        Grid stage = window.FindControl<Grid>("InspectorMediaStageHost")!;
        Control grip = window.FindControl<Control>("InspectorMediaStageGrip")!;
        ThreadPreviewPlacement originalPlacement = window.SessionHost.Config.ThreadPreviewPlacement;
        DetailsDockSize originalSize = window.SessionHost.Config.DownloadsDetailsDockSize;
        double? originalDockWidth = window.SessionHost.Config.DownloadsInspectorDockWidth;
        try
        {
            foreach (var (bottom, wide, width, height) in new[]
            {
                (false, true, 1440, 920),
                (true, true, 1480, 940),
                (false, false, 960, 520),
                (true, false, 960, 720)
            })
            {
                await window.SessionHost.SaveViewPreferencesAsync(config =>
                {
                    config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
                    config.DownloadsDetailsDockSize = wide ? DetailsDockSize.Large : DetailsDockSize.Compact;
                    config.DownloadsInspectorDockWidth = wide && !bottom ? Config.DownloadsInspectorDockWidthWide : originalDockWidth;
                });
                await WorkViewCaptures.ResizeAsync(window, width, height);
                if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
                await Program.WaitUntilAsync(() => tiles.IsEffectivelyVisible && tiles.SelectedIndex < 0
                    && tiles.ContainerFromIndex(0) is ListBoxItem { IsEffectivelyVisible: true }
                    && Grid.GetRow(inspector) == (bottom ? 2 : 0),
                    () => $"Expected {(bottom ? "bottom" : "right")} dock, window={window.ClientSize}, row={Grid.GetRow(inspector)}, "
                        + $"mediaVisible={tiles.IsEffectivelyVisible}, selected={tiles.SelectedIndex}, items={tiles.ItemCount}.");
                Require(!stage.IsEffectivelyVisible && !grip.IsEffectivelyVisible
                    && Grid.GetRow(tiles) == 0 && Grid.GetColumn(tiles) == 0,
                    "The unselected Media tab did not use the whole dock.");

                Tap((ListBoxItem)tiles.ContainerFromIndex(0)!);
                await Program.WaitUntilAsync(() => tiles.SelectedIndex == 0
                    && stage.IsEffectivelyVisible == wide && grip.IsEffectivelyVisible == wide
                    && Grid.GetRow(tiles) == (wide && !bottom ? 2 : 0)
                    && Grid.GetColumn(tiles) == 0
                    && Grid.GetColumn(stage) == (wide && bottom ? 2 : 0));
                Require(tiles.ItemsPanelRoot is MediaTilePanel panel && panel.Columns < tiles.ItemCount,
                    "The Media tab lost its virtualized, multi-row grid.");
                string layout = (bottom ? "bottom" : "right") + (wide ? "-wide" : "-narrow");
                Program.CaptureWindow(window, $"smoke-downloads-inspector-grid-stage-{layout}.png");
                if (wide)
                {
                    var bar = stage.GetVisualDescendants().OfType<MediaStageBar>().Single();
                    var dockLayout = stage.GetVisualDescendants().OfType<MediaStageLayout>().Single();
                    Require(!dockLayout.Sections.InfoVisible && bar.Bounds.Height == DockStageMetrics.BandHeight,
                        "The Media inspector should start with one action row and no open info panel.");
                    Rect beforeStep = bar.Bounds;
                    SmokeActionClick.Execute(Part<Button>(stage, "InspectorStageBarNext"));
                    await Program.WaitUntilAsync(() => tiles.SelectedIndex == 1
                        && tiles.ContainerFromIndex(1) is ListBoxItem { IsEffectivelyVisible: true });
                    Require(beforeStep == bar.Bounds, "Changing the image moved the action row.");
                }
                else
                {
                    var target = (ListBoxItem)tiles.ContainerFromIndex(0)!;
                    var entry = (GalleryEntry)tiles.SelectedItem!;
                    target.Focus();
                    Press(target, Key.Enter);
                    await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                        && viewer.CurrentEntry?.EntryKey == entry.EntryKey
                        && viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryClose"));
                    CloseGallery((GalleryViewer)gallery.Content!);
                    await Program.WaitUntilAsync(() => !gallery.IsVisible
                        && tiles.SelectedIndex >= 0
                        && tiles.ContainerFromIndex(tiles.SelectedIndex) is ListBoxItem { IsEffectivelyVisible: true });
                }
                var selected = (ListBoxItem)tiles.ContainerFromIndex(tiles.SelectedIndex)!;
                Require(selected.Focus(), $"The selected tile could not take focus in the {layout} dock.");
                Press(selected, Key.Escape);
                await Program.WaitUntilAsync(() => tiles.SelectedIndex < 0 && !stage.IsEffectivelyVisible
                    && inspector.IsEffectivelyVisible && Grid.GetRow(tiles) == 0 && Grid.GetColumn(tiles) == 0);
                Console.WriteLine($"SMOKE Downloads Media {layout}: grid, selection, and Escape passed.");
            }
        }
        finally
        {
            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.ThreadPreviewPlacement = originalPlacement;
                config.DownloadsDetailsDockSize = originalSize;
                config.DownloadsInspectorDockWidth = originalDockWidth;
            });
            await WorkViewCaptures.ResizeAsync(window, 1440, 920);
        }
    }

    private static async Task CaptureThemesAsync(MainWindow window, string tab)
    {
        string originalTheme = window.SessionHost.Config.Theme;
        foreach (string theme in new[] { "Light", "Dark" })
        {
            await WorkViewCaptures.SetThemeAsync(window, theme);
            ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant);
            await WorkViewCaptures.SettleAsync(window, "downloads");
            Program.CaptureWindow(window, $"smoke-downloads-inspector-{tab}-{theme.ToLowerInvariant()}.png");
        }
        await WorkViewCaptures.SetThemeAsync(window, originalTheme);
    }

    private static void CheckPostTabPath(Control row, Control start, Button read)
    {
        var stops = new List<Control> { start };
        while (!read.IsFocused)
        {
            Control from = stops[^1];
            Press(from, Key.Tab);
            Control? next = TopLevel.GetTopLevel(row)?.FocusManager?.GetFocusedElement() as Control;
            Require(next is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }
                && row.IsVisualAncestorOf(next) && !stops.Contains(next),
                $"Tab from {from.Name} reached {next?.Name ?? "no control"} before Open in reader.");
            stops.Add(next!);
        }
        for (int index = stops.Count - 1; index > 0; index--)
        {
            Press(stops[index], Key.Tab, KeyModifiers.Shift);
            Require(stops[index - 1].IsFocused, $"Shift+Tab from {stops[index].Name} did not return to {stops[index - 1].Name}.");
        }
    }

    private static Border CheckPostThumbnail(ListBoxItem row, int preferredWidth, int compactBelow)
    {
        Border picture = Part<Border>(row, "RecentPostThumbnail");
        ArchiveFavoriteButton favorite = Part<ArchiveFavoriteButton>(row, "RecentPostThumbnailFavorite");
        double available = Part<Grid>(row, "RecentPostSummary").Bounds.Width;
        double width = available < compactBelow ? WorkspaceMetrics.PostThumbnailEdge
            : ReaderDisplayPreferences.PostPreviewEdge(preferredWidth, available, 220);
        Point? origin = picture.TranslatePoint(default, row);
        Require(picture.IsEffectivelyVisible && HasBitmap(picture) && Math.Abs(picture.Bounds.Width - width) <= 1,
            "The post did not show a decoded thumbnail at the configured size.");
        Require(origin is { } position && position.Y >= 0 && position.Y + picture.Bounds.Height <= row.Bounds.Height + 1,
            "The post picture exceeds its row.");
        Require(favorite.IsEffectivelyVisible && ReferenceEquals(favorite.GetVisualParent(), picture.GetVisualParent())
            && !row.GetVisualDescendants().OfType<MediaStageBar>().Any(bar => bar.IsEffectivelyVisible),
            "The post thumbnail did not keep its favorite overlay without media-stage controls.");
        return picture;
    }

    private static KeyEventArgs Press(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        KeyEventArgs input = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = control };
        control.RaiseEvent(input);
        return input;
    }

    internal static void Tap(Control target, bool twice = false)
    {
        using Pointer pointer = new(0, PointerType.Mouse, true);
        target.RaiseEvent(new TappedEventArgs(twice ? InputElement.DoubleTappedEvent : InputElement.TappedEvent,
            new PointerEventArgs(InputElement.PointerReleasedEvent, target, pointer,
                null, default, 0, PointerPointProperties.None, KeyModifiers.None)));
    }

    private static T Part<T>(Control row, string name) where T : Control =>
        row.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);

    private static void CloseGallery(GalleryViewer gallery) =>
        SmokeActionClick.Execute(gallery.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose"));

    private static Canvas? Overlay(Control anchor) => OverlayLayer.GetOverlayLayer(anchor)?.Children.OfType<Canvas>()
        .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");

    private static void CheckPreviewDimensions(MainWindow window, ListBoxItem tile)
    {
        var panel = tile.FindAncestorOfType<MediaTilePanel>()
            ?? throw new InvalidOperationException("The selected preview tile is detached from its layout panel.");
        Border frame = tile.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("inspector-preview-tile"));
        Image image = frame.GetVisualDescendants().OfType<Image>().Single(candidate => candidate.Source is Bitmap);
        double scale = window.RenderScaling;
        Thickness outline = tile.BorderThickness;
        Require(tile.IsSelected, "The preview dimension check must exercise the selected tile.");
        string dimensions = $"scale={scale}, columns={panel.Columns}, layout={panel.ItemWidth:F6}×{panel.ItemHeight:F6} DIP, "
            + $"container={tile.Bounds.Size} DIP, selection outline={outline}, frame={frame.Bounds.Size} DIP, image slot={image.Bounds.Size} DIP";
        Console.WriteLine("SMOKE inspector preview dimensions: " + dimensions);

        // Shared pixel edges divide a remainder among columns and rows. Any arranged side may differ by one device pixel.
        const double precision = 0.000001;
        bool Near(double actual, double expected) => Math.Abs(actual - expected) * scale <= 1 + precision;
        bool HasEvenInsets(Size outer, Size inner) => inner.Width > 0 && inner.Height > 0
            && Near(outer.Width - inner.Width, outer.Height - inner.Height);
        Require(panel.ItemWidth >= 168 && Near(panel.ItemHeight, MediaTileMetrics.ImageHeight(panel.ItemWidth - 8) + 8)
            && Math.Abs(outline.Left + outline.Right - outline.Top - outline.Bottom) <= precision
            && Near(tile.Bounds.Width, panel.ItemWidth) && Near(tile.Bounds.Height, panel.ItemHeight)
            && HasEvenInsets(tile.Bounds.Size, frame.Bounds.Size) && HasEvenInsets(frame.Bounds.Size, image.Bounds.Size)
            && Near(frame.Bounds.Width, frame.Bounds.Height * 1.5),
            "The preview did not match the bounded cell dimensions to device-pixel precision. " + dimensions);
    }

    private static void ShowBorrowedPreview(ListBoxItem tile)
    {
        var grid = tile.FindAncestorOfType<InspectorMediaGrid>()
            ?? throw new InvalidOperationException("The selected preview tile is detached from its inspector grid.");
        Require(tile.IsFocused && ReferenceEquals(grid.ContainerFromIndex(grid.SelectedIndex), tile),
            $"P requires the focused selected item of {grid.Name}; focused={tile.IsFocused}, index={grid.SelectedIndex}.");
        Image source = tile.GetVisualDescendants().OfType<Image>().Single(image => image.Source is Bitmap);
        Bitmap borrowed = (Bitmap)source.Source!;
        KeyEventArgs key = Press(tile, Key.P);
        if (!key.Handled)
        {
            var window = (MainWindow)TopLevel.GetTopLevel(grid)!;
            var viewport = source.FindAncestorOfType<ScrollContentPresenter>();
            Point? position = viewport == null ? null : source.TranslatePoint(default, viewport);
            throw new InvalidOperationException($"The selected {grid.Name} image did not handle P; focused={tile.IsFocused}, "
                + $"active={window.IsActive}, popup={MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window)}, "
                + $"admitted={grid.AllowsLargePreview}, hiddenMedia={window.ArchivePage.ReaderView.HideMedia}, "
                + $"image={source.Bounds.Size} at {position} in viewport={viewport?.Bounds.Size}.");
        }
        Canvas? overlay = Overlay(tile);
        Require(overlay is { IsHitTestVisible: false } && tile.IsFocused, $"P did not leave a passive preview and focus on {grid.Name}.");
        Require(ReferenceEquals(borrowed, source.Source)
            && ReferenceEquals(borrowed, overlay!.GetVisualDescendants().OfType<Image>().Single().Source),
            $"The {grid.Name} preview did not borrow the focused tile's existing bitmap.");
    }

    private static bool Loaded(InspectorMediaGrid grid) => HasBitmap(grid);

    private static bool HasBitmap(Control control) =>
        control.GetVisualDescendants().Any(visual => visual is Image { Source: Bitmap }
            or Border { Name: "RecentPostThumbnail", Background: Avalonia.Media.ImageBrush { Source: Bitmap } });

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
