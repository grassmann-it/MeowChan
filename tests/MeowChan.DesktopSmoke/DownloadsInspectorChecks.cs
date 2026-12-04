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
        await using (SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [first, second],
            [SnapshotFixtures.Board(980000003, "wg")]))
        {
            DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
            threads.SelectedItem = synthetic.Threads[0];
            Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
            var tiles = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            TabControl previews = window.FindControl<TabControl>("InspectorPreviewTabs")!;
            var openingMedia = window.FindControl<InspectorMediaGrid>("InspectorOpeningMedia")!;
            var recent = window.FindControl<ListBox>("InspectorRecentList")!;
            Require(previews.SelectedIndex == 0, "The Post tab was not the default.");
            await Program.WaitUntilAsync(() => recent.ItemCount == 9 && Loaded(openingMedia), Details);
            var openingPanel = (MediaTilePanel)openingMedia.ItemsPanelRoot!;
            Require(!openingPanel.FitSquareCells && openingPanel.Columns == 1
                && openingPanel.ItemHeight == openingPanel.ColumnWidth, "The opening post stopped using its fixed preview size.");
            var workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
            var splitter = window.FindControl<GridSplitter>("WorkspaceInspectorSplitter")!;
            Require(splitter.IsEffectivelyVisible && splitter.ResizeBehavior == GridResizeBehavior.PreviousAndNext
                && workspace.ColumnDefinitions[2].MinWidth == 288 && workspace.ColumnDefinitions[2].MaxWidth == 520,
                "The docked inspector splitter did not constrain the details column.");
            Require(window.FindControl<TextBlock>("InspectorPostSubject")!.Text == "Alpine light",
                "The opening post subject was not shown.");
            Require(tiles.ItemCount == 0, "The media tab was populated before being selected.");
            Require(((InspectorRecentPost)recent.Items[0]!).Id == ShowcaseData.InspectorLongReply, "The most recent reply was not first.");

            window.Hide();
            Require(!Loaded(openingMedia), "Hiding the window retained the opening post bitmap.");
            window.Show();
            await Program.WaitUntilAsync(() => Loaded(openingMedia), Details);
            await CaptureThemesAsync(window, "post");

            ReaderBodyTextBlock body = window.FindControl<ReaderBodyTextBlock>("InspectorPostText")!;
            ReaderBodyDocument document = body.Document!;
            body.Expanded = true;
            object? posts = recent.ItemsSource;
            await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { CompletedMedia = 7 } });
            Require(body.Expanded && ReferenceEquals(document, body.Document) && ReferenceEquals(posts, recent.ItemsSource),
                "A media completion replaced or folded the post projection.");
            window.ArchivePage.ReaderView.HideMedia = true;
            Require(!openingMedia.IsVisible && openingMedia.ItemCount == 0 && !HasBitmap(recent)
                && body.Expanded && ReferenceEquals(document, body.Document),
                "Hiding reader media did not retire the post thumbnails or disturbed the captured text.");
            window.ArchivePage.ReaderView.HideMedia = false;
            await Program.WaitUntilAsync(() => Loaded(openingMedia), Details);
            body.Expanded = false;

            ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
            openingMedia.SelectedIndex = 0;
            ListBoxItem openingTile = (ListBoxItem)openingMedia.ContainerFromIndex(0)!;
            window.Activate();
            await Program.WaitUntilAsync(() => window.IsActive, Details);
            openingTile.Focus();
            ShowBorrowedPreview(openingTile);
            Press(openingTile, Key.Escape);
            Require(Overlay(openingTile) == null && window.FindControl<Border>("WorkspaceInspector")!.IsVisible
                && openingTile.IsFocused, "Escape closed the inspector or moved focus instead of dismissing the preview.");
            Press(openingTile, Key.Enter);
            await Program.WaitUntilAsync(() => gallery.IsVisible
                && gallery.Content is GalleryViewer { CurrentEntry.Post.PostId: "900000001" }, Details);
            Require(((GalleryViewer)gallery.Content!).Filmstrip.Count == 8, "The opening thumbnail did not open the full thread gallery.");
            CloseGallery((GalleryViewer)gallery.Content!);
            await Program.WaitUntilAsync(() => !gallery.IsVisible && openingTile.IsFocused && Loaded(openingMedia), Details);

            ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
            ListBox readerPosts = window.ArchivePage.FindControl<ListBox>("ArchivePosts")!;
            Control longReply = await RealizeRecentAsync(0);
            InspectorRecentPost longPost = (InspectorRecentPost)recent.Items[0]!;
            Require(!longPost.Excerpt.Contains(ShowcaseData.InspectorReplyTail, StringComparison.Ordinal) && !HasBitmap(longReply),
                "The collapsed text-only reply showed the full text or an unrelated picture.");
            longReply.Focus();
            Press(longReply, Key.Space);
            Control longDetails = Part<StackPanel>(longReply, "RecentPostDetails");
            Require(!reader.IsVisible && longReply.IsFocused && longDetails.IsVisible,
                "Space did not expand the reply in place and keep focus on its row.");
            ScrollViewer longScroll = Part<ScrollViewer>(longReply, "RecentPostTextScroll");
            if (longScroll.Content is not SelectableTextBlock longText)
                throw new InvalidOperationException("The reply's text was not assigned to its scroll viewer.");
            // Expansion reveals the viewer synchronously. Its template places the text on the next layout pass.
            await Program.WaitUntilAsync(() => longScroll.IsVisualAncestorOf(longText) && longText.IsEffectivelyVisible
                && longScroll.Viewport.Height > 0 && longScroll.Extent.Height > longScroll.Viewport.Height,
                () => $"long reply attached={longText.IsAttachedToVisualTree()}, viewport={longScroll.Viewport}, extent={longScroll.Extent}; {Details()}");
            Require(longText.Text?.Contains(ShowcaseData.InspectorReplyTail, StringComparison.Ordinal) == true
                && !Part<Grid>(longReply, "RecentPostSummary").GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsVisible && text.Text == longPost.Excerpt),
                "The expanded reply does not show the original longer text in place of its excerpt.");
            Button readLong = Part<Button>(longReply, "RecentPostRead");
            Press(longReply, Key.Tab);
            Require(longScroll.IsFocused, "Tab from the expanded reply did not reach the overflowing text.");
            Press(longScroll, Key.PageDown);
            Require(longScroll.Offset.Y > 0 && longScroll.IsFocused, "Page Down moved the list instead of the reply text.");
            Press(longScroll, Key.End);
            Require(Math.Abs(longScroll.Offset.Y - (longScroll.Extent.Height - longScroll.Viewport.Height)) < 1,
                "End did not reach the final line of the long reply.");
            Press(longScroll, Key.Home);
            Require(longScroll.Offset.Y < 1, "Home did not return to the start of the long reply.");
            Press(longScroll, Key.End);
            Press(longScroll, Key.Tab);
            Require(readLong.IsFocused, "Tab from the reply text did not reach Open in reader.");
            Press(readLong, Key.Tab, KeyModifiers.Shift);
            Require(longScroll.IsFocused, "Shift+Tab from Open in reader did not return to the reply text.");
            Press(longScroll, Key.Tab, KeyModifiers.Shift);
            Require(longReply.IsFocused, "Shift+Tab from the reply text did not return to its row.");
            Press(longReply, Key.Tab);
            Press(longScroll, Key.Enter);
            await Program.WaitUntilAsync(() => reader.IsVisible
                && readerPosts.SelectedItem is ArchivePostRow { Id: ShowcaseData.InspectorLongReply }, Details);
            Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
            await Program.WaitUntilAsync(() => !reader.IsVisible && longReply.IsFocused, Details);
            Require(longScroll.Offset.Y > 0 && longDetails.IsVisible, "Returning from the Reader lost the expanded text's place.");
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
            Image recentImage = imageSummary.GetVisualDescendants().OfType<Image>().Single();
            StackPanel imageDetails = Part<StackPanel>(imageReply, "RecentPostDetails");
            Require(!imageDetails.IsVisible, "The image reply was already expanded before its tap.");
            await Program.WaitUntilAsync(() => ReadyImageRow() && ProbeRecentHeader(imageReply).Hit
                && recentImage.Source is Bitmap && recentImage.Bounds.Width > 0,
                () => $"image reply={(imageReply.DataContext as InspectorRecentPost)?.Id}, focused={imageReply.IsFocused}, "
                    + $"visible={imageReply.IsEffectivelyVisible}, header hit={ProbeRecentHeader(imageReply).Hit}, "
                    + $"bitmap={recentImage.Source is Bitmap}, arranged={recentImage.Bounds.Width}; {Details()}");
            double collapsedWidth = recentImage.Bounds.Width;
            Tap(imageSummary);
            Require(!reader.IsVisible && recent.SelectedItem is InspectorRecentPost { Id: ShowcaseData.InspectorImageReply },
                "Tapping the image reply did not select that reply without leaving the inspector.");
            await Program.WaitUntilAsync(() => ReadyImageRow() && imageDetails.IsEffectivelyVisible && recentImage.IsEffectivelyVisible
                && recentImage.Source is Bitmap && recentImage.Bounds.Width > collapsedWidth,
                () => $"image reply={(imageReply.DataContext as InspectorRecentPost)?.Id}, expanded={imageDetails.IsVisible}, "
                    + $"configured={recentImage.Width}, arranged={recentImage.Bounds.Width}, collapsed={collapsedWidth}; {Details()}");

            bool ReadyImageRow() => imageReply.IsFocused && ReferenceEquals(recent.ContainerFromIndex(2), imageReply)
                && imageReply.DataContext is InspectorRecentPost { Id: ShowcaseData.InspectorImageReply };
            Button readImage = Part<Button>(imageReply, "RecentPostRead");
            Press(imageReply, Key.Tab);
            Require(readImage.IsFocused, "The image-only reply added a text scroll stop before Open in reader.");
            SmokeActionClick.Execute(readImage);
            await CheckImageReaderAndReturnAsync();
            Tap(Part<Grid>(await RealizeRecentAsync(2), "RecentPostSummary"), twice: true);
            await CheckImageReaderAndReturnAsync();

            Control reply = await RealizeRecentAsync(3);
            recent.SelectedIndex = 3;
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
            Require(!window.FindControl<Border>("InspectorOpeningPost")!.IsVisible && body.Document == null
                && !openingMedia.IsVisible && openingMedia.ItemCount == 0
                && recent.Items.Cast<InspectorRecentPost>().All(post => post.Id != ShowcaseData.InspectorLongReply),
                "Hiding captured posts in the Reader left their original inspector text or thumbnail accessible.");
            Require(await window.ArchivePage.UnhidePostAsync(ShowcaseData.Hero, ShowcaseData.Hero.Thread!)
                && await window.ArchivePage.UnhidePostAsync(ShowcaseData.Hero, ShowcaseData.InspectorLongReply),
                "The fixture filters could not be restored.");
            await Program.WaitUntilAsync(() => recent.ItemCount == 9 && Loaded(openingMedia), Details);

            window.ArchivePage.ReaderView.HideMedia = true;
            window.ArchivePage.ReaderView.HideMedia = false;
            threads.SelectedItem = synthetic.Threads[1];
            await Program.WaitUntilAsync(() => recent.ItemCount == 3 && recent.ContainerFromIndex(0) is Control secondReply
                && HasBitmap(secondReply), Details);
            Require(recent.Items.Cast<InspectorRecentPost>().All(post => post.Id != ShowcaseData.InspectorImageReply)
                && !Part<StackPanel>(recent.ContainerFromIndex(0)!, "RecentPostDetails").IsVisible,
                "The new thread inherited the previous reply or its expansion.");
            threads.SelectedItem = synthetic.Threads[0];
            await Program.WaitUntilAsync(() => recent.ItemCount == 9, Details);

            TabItem postTab = window.FindControl<TabItem>("InspectorPostTab")!;
            postTab.Focus();
            Press(postTab, Key.Right);
            Require(previews.SelectedIndex == 1 && window.FindControl<TabItem>("InspectorMediaTab")!.IsFocused,
                "The preview tabs did not support arrow navigation.");
            await Program.WaitUntilAsync(() => tiles.ItemCount == 8 && Loaded(tiles)
                && window.SessionHost.Config.GetLayoutProfile(window.SessionHost.Config.WorkspaceMode).InspectorShowsMedia, Details);
            Require(window.FindControl<Border>("InspectorFooter")!.IsEffectivelyVisible, "The fixed inspector footer was hidden.");
            ColumnDefinition detailsColumn = workspace.ColumnDefinitions[2];
            string profile = window.SessionHost.Config.ProfileDirectory!;
            double initialDockWidth = window.SessionHost.Config.DownloadsInspectorDockWidth;
            Require(Math.Abs(detailsColumn.ActualWidth - initialDockWidth) < 1,
                "The inspector did not apply the dock width from the profile.");
            GridLength originalWidth = detailsColumn.Width;
            double originalIncrement = splitter.KeyboardIncrement;
            splitter.Focus();
            try
            {
                splitter.KeyboardIncrement = 500;
                Press(splitter, Key.Left);
                window.UpdateLayout();
                Require(Math.Abs(detailsColumn.ActualWidth - 520) < 1, "Left arrow did not widen details to the dock maximum.");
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
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorMediaApply")!);
            await Program.WaitUntilAsync(() => !sizing.Flyout.IsOpen && tiles.ItemCount == Config.InspectorTileCountMinimum && Loaded(tiles), Details);
            Require(window.SessionHost.Config.InspectorTileSize == 88, "Changing tile size did not save the preference.");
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
            CheckSquarePreview(window, tile);
            Program.CaptureWindow(window, "smoke-downloads-inspector-media-88.png");
            ShowBorrowedPreview(tile);
            window.ArchivePage.ReaderView.HideMedia = true;
            Require(Overlay(tile) == null, "Hiding Reader media left a full inspector preview open.");
            Press(tile, Key.P);
            Require(Overlay(tile) == null, "Keyboard preview bypassed Hide Media.");
            window.ArchivePage.ReaderView.HideMedia = false;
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
            Require(viewer.Filmstrip.Count == 8, "The preview tile limit truncated the gallery sequence.");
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
            previews.SelectedIndex = 0;
            await Program.WaitUntilAsync(() => window.FindControl<TextBlock>("InspectorPostNotice")!.Text == Texts.T("detail.boardPreview")
                && recent.ItemCount == 0 && tiles.ItemCount == 0, Details);
            downloadTabs.SelectedIndex = 0;
            threads.SelectedItem = synthetic.Threads[0];
            await Program.WaitUntilAsync(() => recent.ItemCount == Config.InspectorPostLimitMinimum, Details);
            previews.SelectedIndex = 1;
            await Program.WaitUntilAsync(() => tiles.ItemCount == Config.InspectorTileCountMinimum && Loaded(tiles), Details);

            splitter.Focus();
            Press(splitter, initialDockWidth <= 404 ? Key.Left : Key.Right);
            window.UpdateLayout();
            double dockWidth = detailsColumn.Width.Value;
            Require(Math.Abs(dockWidth - initialDockWidth) > 1, "The dock width did not change before opening the overlay.");
            await WorkViewCaptures.ResizeAsync(window, 960, 710);
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && !tiles.IsEffectivelyVisible
                && !splitter.IsEffectivelyVisible && Grid.GetColumn(inspector) == 0
                && Grid.GetColumnSpan(inspector) == 3 && workspace.ColumnDefinitions[2].ActualWidth == 0
                && Math.Abs(inspector.Bounds.Width - 320) < 1,
                () => $"compact inspector: window={window.ClientSize}, visible={inspector.IsEffectivelyVisible}, "
                    + $"tiles={tiles.IsEffectivelyVisible}, splitter={splitter.IsEffectivelyVisible}, "
                    + $"column={Grid.GetColumn(inspector)}, span={Grid.GetColumnSpan(inspector)}, "
                    + $"dockWidth={workspace.ColumnDefinitions[2].ActualWidth}, inspector={inspector.Bounds}");
            Program.CaptureWindow(window, "smoke-downloads-inspector-compact.png");
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
            await Program.WaitUntilAsync(() => !inspector.IsVisible && tiles.ItemCount == 0);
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

            async Task<ListBoxItem> RealizeRecentAsync(int index)
            {
                var expected = (InspectorRecentPost)recent.Items[index]!;
                ListBoxItem? row = null;
                int currentIndex = index;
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

        await MediaRetryChecks.RunAsync(window);
        Console.WriteLine("SMOKE downloads inspector: expanded text-only, image-only and empty replies, exact reader and gallery targets, focus return, board state, cached previews, persisted dock width and compact layout.");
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

    private static KeyEventArgs Press(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        KeyEventArgs input = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = control };
        control.RaiseEvent(input);
        return input;
    }

    private static void Tap(Control target, bool twice = false)
    {
        using Pointer pointer = new(0, PointerType.Mouse, true);
        target.RaiseEvent(new TappedEventArgs(twice ? InputElement.DoubleTappedEvent : InputElement.TappedEvent,
            new PointerEventArgs(InputElement.PointerReleasedEvent, target, pointer,
                null, default, 0, PointerPointProperties.None, KeyModifiers.None)));
    }

    private static T Part<T>(Control row, string name) where T : Control =>
        row.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);

    private static void CloseGallery(GalleryViewer gallery) =>
        SmokeActionClick.Execute(gallery.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose"));

    private static Canvas? Overlay(Control anchor) => OverlayLayer.GetOverlayLayer(anchor)?.Children.OfType<Canvas>()
        .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");

    private static void CheckSquarePreview(MainWindow window, ListBoxItem tile)
    {
        var panel = tile.FindAncestorOfType<MediaTilePanel>()
            ?? throw new InvalidOperationException("The selected preview tile is detached from its layout panel.");
        Border frame = tile.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("inspector-preview-tile"));
        Image image = frame.GetVisualDescendants().OfType<Image>().Single(candidate => candidate.Source is Bitmap);
        double scale = window.RenderScaling;
        Thickness outline = tile.BorderThickness;
        Require(tile.IsSelected, "The square preview check must exercise the selected tile.");
        string dimensions = $"scale={scale}, columns={panel.Columns}, layout={panel.ItemWidth:F6}×{panel.ItemHeight:F6} DIP, "
            + $"container={tile.Bounds.Size} DIP, selection outline={outline}, frame={frame.Bounds.Size} DIP, image slot={image.Bounds.Size} DIP";
        Console.WriteLine("SMOKE inspector square preview: " + dimensions);

        // Shared pixel edges divide a remainder among columns and rows. Any arranged side may differ by one device pixel.
        const double precision = 0.000001;
        bool Square(Size size) => size.Width > 0 && size.Height > 0
            && Math.Abs(size.Width - size.Height) * scale <= 1 + precision;
        Require(Math.Abs(panel.ItemWidth - panel.ItemHeight) <= precision
            && Math.Abs(outline.Left + outline.Right - outline.Top - outline.Bottom) <= precision
            && Square(tile.Bounds.Size) && Square(frame.Bounds.Size) && Square(image.Bounds.Size),
            "The preview was not square to device-pixel precision. " + dimensions);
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
        control.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap);

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
