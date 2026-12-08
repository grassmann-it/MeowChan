using System.Runtime.CompilerServices;

namespace MeowChan.DesktopTests;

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
    [InlineData("Inspector split filmstrip", "Shell/MainWindow.InspectorSplit.cs", "ContextMenuHost.InstallForMedia(sidebar.Strip", "Shell/MainWindow.InspectorSplit.cs", "InspectorSplitMedia.StripActivated")]
    [InlineData("Inline video", "Controls/PostMediaView.cs", "acceptSource: IsPictureSource", "ReaderInlineVideoSlot.cs", "area.DoubleTapped")]
    [InlineData("Booru grid and list", "Views/Booru/BooruWorkbenchView.Hits.cs", "ContextMenuHost.InstallForMedia(card, () => BuildResultMediaMenu", "Views/Booru/BooruWorkbenchView.Hits.cs", "CanOpenResultMedia(result) && OpenGallery(postId)")]
    [InlineData("Booru sidebar", "Views/Booru/BooruWorkbenchView.MediaSidebar.cs", "return BuildResultMediaMenu(result, Current", "Views/Booru/BooruWorkbenchView.MediaSidebar.cs", "picture.DoubleTapped += (_, e) => e.Handled = OpenSidebarGallery()")]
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
    public void AdaptersUseTheSharedCommandFactoryAndForwardToTheExactSource()
    {
        string adapter = Source("MediaActions/MediaSurfaceMenu.cs");
        Assert.Contains("MediaMenuComposition.Compose(facts)", adapter);
        Assert.Contains("MediaMenuBuilder.Build(session, model, handlers, run", adapter);
        string inspector = Source("Controls/InspectorPreviewActions.cs");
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
