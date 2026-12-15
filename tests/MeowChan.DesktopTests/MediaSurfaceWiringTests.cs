using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaSurfaceWiringTests
{
    [Theory]
    [InlineData("Media grid and list", "Views/Media/MediaPage.cs", "OnSharedContextRequested", "Views/Media/MediaPage.Interaction.cs", "OpenActions.Start(() => OpenTileAsync(row)")]
    [InlineData("Media sidebar", "Views/Media/MediaPage.Panel.cs", "OpenSharedMediaMenu(row, panel.Frame", "Views/Media/MediaPage.Panel.cs", "panel.GalleryRequested += (_, _) => StartOpenPanelMedia()")]
    [InlineData("Archive saved-media table and tiles", "Views/Archive/ArchivePage.MediaCommands.cs", "BuildArchiveMediaMenu(asset, attachment, origin", "Views/Archive/ArchivePage.Gallery.cs", "OpenAssetGalleryAsync(row, e.Source as Control)")]
    [InlineData("Archive reader cards", "Views/Archive/ArchivePage.MediaCommands.cs", "ArchiveAttachmentRow? attachment = attachmentView?.DataContext", "ArchiveAttachmentView.cs", "_button.DoubleTapped")]
    [InlineData("Archive sidebar", "Views/Archive/ArchivePage.MediaCommands.cs", "SidebarMediaContext(ancestors, keyboard)", "Views/Archive/ArchivePage.MediaSidebar.cs", "sidebar.GalleryRequested")]
    [InlineData("Archive saved-media sidebar", "Views/Archive/ArchivePage.MediaCommands.cs", "ActionableSavedMediaSidebarRow is { } saved", "Views/Archive/ArchivePage.MediaSidebar.cs", "OpenAssetGalleryAsync(saved, _mediaSidebar?.FrameArea)")]
    [InlineData("Archive thread-list thumbnail", "Views/Archive/ArchivePage.MediaCommands.cs", "ShowThreadListMediumMenu(attachmentView, attachment", "ArchiveAttachmentView.cs", "if (row.OpenListPreview is { } openList) openList(this)")]
    [InlineData("Inspector mini-reader cards", "Controls/PostMediaView.cs", "ContextMenuHost.ForMedia(this, () => _owner.BuildContextMenu", "Controls/PostMediaView.cs", "OnMediaDoubleTapped")]
    [InlineData("Inspector mini-reader filmstrip", "Controls/PostMediaView.cs", "ContextMenuHost.InstallForMedia(_filmstrip, BuildFilmstripContextMenu)", "Controls/PostMediaView.cs", "_filmstrip.ItemDoubleClicked += (_, index) => OpenEntryAt(index);")]
    [InlineData("Inspector collapsed post thumbnail", "Controls/InspectorRecentPostList.cs", "ContextMenuHost.InstallForMedia(_thumbnailFrame", "Controls/InspectorRecentPostList.cs", "OpenThumbnail(entry);")]
    [InlineData("Inspector media tiles", "Controls/InspectorMediaGrid.cs", "ContextMenuHost.ForMedia(this, BuildTileMenu", "Controls/InspectorMediaGrid.cs", "OnTileDoubleTapped")]
    [InlineData("Inspector split media", "Shell/MainWindow.InspectorSplit.cs", "ContextMenuHost.InstallForMedia(sidebar,", "Shell/MainWindow.InspectorSplit.cs", "InspectorSplitMedia.GalleryRequested")]
    // r87: the Downloads › Posts stage has no filmstrip any more (see InspectorSplitStageShowsNoFilmstrip); its "…" in the shared stage
    // bar opens the media menu and a click on the picture opens the gallery.
    [InlineData("Inspector split stage bar", "Shell/MainWindow.InspectorPreviewActions.cs", "MediaStageBar.MoreButton(\"InspectorSplitMore\"", "Shell/MainWindow.InspectorSplit.cs", "InspectorSplitMedia.PictureActivated += (_, _) => OpenCurrentInspectorSplitGallery()")]
    [InlineData("Inspector media stage bar", "Shell/MainWindow.InspectorMediaStage.cs", "MediaStageBar.MoreButton(\"InspectorStageMore\"", "Shell/MainWindow.InspectorMediaStage.cs", "InvokeInspectorStageAction(InspectorPreviewAction.Gallery, origin)")]
    [InlineData("Inline video", "Controls/PostMediaView.cs", "acceptSource: IsPictureSource", "ReaderInlineVideoSlot.cs", "area.DoubleTapped")]
    [InlineData("Booru sidebar", "Views/Booru/BooruWorkbenchView.MediaSidebar.cs", "return BuildResultMediaMenu(result, picture, Current", "Views/Booru/BooruWorkbenchView.MediaSidebar.cs", "picture.DoubleTapped += (_, e) => e.Handled = OpenSidebarGallery()")]
    [InlineData("Booru gallery panel", "Views/Booru/BooruWorkbenchView.Gallery.cs", "ContextMenuHost.InstallForMedia(stage", "Views/Booru/BooruWorkbenchView.Gallery.cs", "e.Handled = OpenStageMedia()")]
    [InlineData("Booru watcher", "Views/Booru/BooruWorkbenchView.cs", "ContextMenuHost.InstallForMedia(latestFinding", "Views/Booru/BooruWorkbenchView.cs", "latestFinding.DoubleTapped")]
    [InlineData("Downloads Booru watcher findings", "Shell/MainWindow.DownloadsWatcherFindings.cs", "MediaSurfaceMenu.Build(MediaMenuSurface.Watcher", "Controls/InspectorMediaGrid.cs", "KeyedOpenRequested?.Invoke(item.Key, origin)")]
    [InlineData("Tagging list", "Views/Tagging/TaggingPage.Commands.cs", "ContextMenuHost.ForMedia(_list, ComposeFocusedRowMenu", "Views/Tagging/TaggingPage.Commands.cs", "_list.DoubleTapped += OnRowGalleryDoubleTapped")]
    [InlineData("Tagging grid", "Views/Tagging/TaggingPage.Grid.cs", "ContextMenuHost.ForMedia(_grid, ComposeFocusedRowMenu", "Views/Tagging/TaggingPage.Grid.cs", "_grid.DoubleTapped += OnRowGalleryDoubleTapped")]
    [InlineData("Tagging sidebar", "Views/Tagging/TaggingPage.Panel.cs", "return BuildRowMediaMenu(row, panel)", "Views/Tagging/TaggingPage.Panel.cs", "panel.GalleryRequested += (_, _) => OpenPanelGallery()")]
    [InlineData("Gallery filmstrip", "GalleryViewer.Filmstrip.cs", "ShowMediaMenu(entry, _filmstrip, keyboard, stripIndex: index)", "Controls/GalleryFilmstrip.cs", "_strip.DoubleTapped += OnTileDoubleTapped")]
    [InlineData("Reader hover preview", "ReaderHoverEnlarge.cs", "_input = new MediaHoverInput(frame,", "MediaActions/MediaHoverInput.cs", "target.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent")]
    [InlineData("Tile hover preview", "TileHoverPreview.cs", "_input = new MediaHoverInput(_frame,", "MediaActions/MediaHoverInput.cs", "target.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent")]
    [InlineData("Quote hover preview", "QuotePreviewMedia.cs", "ContextMenuHost.InstallForMedia(_frame, BuildMediaMenu)", "QuotePreviewMedia.cs", "_frame.DoubleTapped")]
    public void MediaSurfacesHaveContextAndActivationRoutes(string surface, string menuFile, string menuRoute,
        string activationFile, string activationRoute)
    {
        Assert.True(Source(menuFile).Contains(menuRoute, StringComparison.Ordinal), $"{surface} has lost its media context route.");
        Assert.True(Source(activationFile).Contains(activationRoute, StringComparison.Ordinal), $"{surface} has lost its gallery activation route.");
    }

    [Fact]
    public void InspectorSplitStageShowsNoFilmstrip()
    {
        string split = Source("Shell/MainWindow.InspectorSplit.cs");
        Assert.DoesNotContain("ContextMenuHost.InstallForMedia(sidebar.Strip", split, StringComparison.Ordinal);
        Assert.DoesNotContain("StripActivated", split, StringComparison.Ordinal);
        Assert.DoesNotContain("StripSelected", split, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowStrip(", split, StringComparison.Ordinal);
        Assert.Contains("InspectorSplitMedia.ClearStrip()", split, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMediaSidebarsKeepThePostDisclosureAndComposeVideoInTheMediaMenu()
    {
        string dock = Source("Views/Media/MediaPage.PostDock.cs");
        Assert.DoesNotContain("bar.Attach(MediaStageSlot.Post", dock, StringComparison.Ordinal);
        Assert.Contains("dock.Disclosure.IsChecked = !dock.IsExpanded", dock, StringComparison.Ordinal);
        Assert.Contains("_panel.ToggleInfoPanel()", dock, StringComparison.Ordinal);
        string section = Source("Controls/MediaStagePostSection.cs");
        Assert.Contains("_post = sidebar.CreatePostSection()", section, StringComparison.Ordinal);
        Assert.Contains("_post.Header.Name = \"MediaPostDisclosure\"", section, StringComparison.Ordinal);
        Assert.Contains("ReaderPlaybackMenu.AddStageVideoMenu(leading, playback", Source("Views/Media/MediaPage.cs"));
        Assert.Contains("ReaderPlaybackMenu.AddStageVideoMenu(leading, playback", Source("Views/Archive/ArchivePage.MediaCommands.cs"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BooruResultsRouteRightClickAndEnterToTheirOwnGalleryPost(bool grid) => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruResultView resultView = grid ? BooruResultView.Grid : BooruResultView.List;
        view.SetResultView(resultView, save: false);
        Settle(window);

        Border card = Hit(view, "102");
        Border preview = Assert.Single(card.GetVisualDescendants().OfType<Border>(), element => element.Name == "BooruPreviewFrame:102");
        Point hit = Assert.IsType<Point>(preview.TranslatePoint(new Rect(preview.Bounds.Size).Center, card));
        ContextGestures.RightClick(card, hit);
        ContextMenu menu = Assert.IsType<ContextMenu>(card.ContextMenu);
        Assert.True(menu.IsOpen);
        PopupContentAssertions.Rendered(menu, "Booru result menu");
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), AutomationProperties.GetName(menu));
        BooruResultActionsTests.Click(BooruResultActionsTests.Item(menu, "gallery.open"));
        Settle(window);
        Assert.Equal(BooruResultView.Gallery, view.ResultView);
        Assert.Equal("102", view.Gallery.CurrentPostId);

        view.SetResultView(resultView, save: false);
        Settle(window);
        ContextGestures.KeyStroke(Hit(view, "101"), Key.Enter, PhysicalKey.Enter);
        Assert.Equal(BooruResultView.Gallery, view.ResultView);
        Assert.Equal("101", view.Gallery.CurrentPostId);
        Assert.Empty(harness.Queue.Loads);
    });

    [Fact]
    public void AdaptersUseTheSharedCommandFactoryAndForwardToTheExactSource()
    {
        string adapter = Source("MediaActions/MediaSurfaceMenu.cs");
        Assert.Contains("MediaMenuComposition.Compose(facts)", adapter);
        Assert.Contains("MediaMenuBuilder.Build(session, model, handlers, run", adapter);
        string inspector = Source("Shell/MainWindow.InspectorPreviewActions.cs");
        Assert.Contains("MediaSurfaceMenu.Build(MediaMenuSurface.Inspector", inspector);
        string booru = Source("Views/Booru/BooruWorkbenchView.CardMenus.cs");
        Assert.Contains("MediaSurfaceMenu.Build(MediaMenuSurface.Booru, target, Current", booru);
        string tagging = Source("Views/Tagging/TaggingPage.Commands.cs");
        Assert.Contains("MediaSurfaceMenu.Build(MediaMenuSurface.Tagging", tagging);
        Assert.Contains("RowsAllowed([row])", tagging);
        Assert.Contains("OpenGalleryAsync([row], row)", tagging);
        string hover = Source("MediaActions/MediaHoverInput.cs");
        Assert.Contains("target.RaiseEvent(new ContextRequestedEventArgs(e)", hover);
        Assert.Contains("target.RaiseEvent(new TappedEventArgs", hover);
    }

    private static string Source(string file, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../Desktop", file)));
}
