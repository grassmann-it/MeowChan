using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.MediaActions;

namespace MeowChan;

public partial class ArchivePage
{
    // I1b: the page's tool buttons that were text alone get a catalog icon before their text, like their neighbours (Gallery, Favorites,
    // the reader toolbar). The text stays the content (set again with every language), so the tooltip, the accessible name and everything
    // that reads the label are unchanged; the content template draws the icon. Called once from InitializeReaderToolbarIcons.
    internal static readonly (string Name, string Icon)[] ToolButtonIcons =
    [
        ("ArchiveLayoutList", "list"), ("ArchiveLayoutTable", "columns"),
        ("ArchiveMediaLayoutTiles", "grid"), ("ArchiveMediaLayoutTable", "columns"),
        ("ArchiveAddSource", "plus"), ("ArchiveAddBoard", "plus"),
        ("ArchiveTagManage", "sliders"), ("ReaderTagManage", "tag"),
        ("ArchiveUseDeviceZone", "check"),
        ("ArchiveRetrySearch", "refresh-cw"), ("ArchiveRetrySuggestions", "refresh-cw"),
        ("ArchiveFilterApply", "check"),
        ("ArchiveResetFilters", CommandCatalog.Get("media.filter.reset-all").Icon),
        ("ArchiveEmptySearchInMedia", CommandCatalog.Get("archive.open-results-in-media").Icon),
        ("ArchiveMediaSelectionTag", CommandCatalog.Get("tagging.tag-together").Icon),
        ("ArchiveMediaSelectionQueue", CommandCatalog.Get("media.queue.add").Icon),
        ("ArchiveMediaSelectionGallery", CommandCatalog.Get("gallery.open").Icon),
        ("ArchiveMediaSelectionExport", CommandCatalog.Get("media.export-original").Icon),
        ("ArchiveMediaSelectionClear", "x"),
        ("ArchiveMediaSelectionStamp", CommandCatalog.Get("tags.quick.stamp-apply").Icon),
        ("ArchiveMediaSelectionSimilar", CommandCatalog.Get(PhotoSimilarityMenu.CommandId).Icon),
        ("ArchiveMediaStampUndo", CommandCatalog.Get("tags.queue.back").Icon),
        ("ArchiveFavoritesFilter", CommandCatalog.Get("favorites.filter").Icon),
        ("ArchiveThreadMediaMenuButton", CommandCatalog.Get("thread.tag-media").Icon),
        ("ArchiveEditRatingButton", CommandCatalog.Get("media.rating.edit").Icon),
        ("ArchiveManageRatingsButton", CommandCatalog.Get("media.rating.manage").Icon),
        ("PreviewArchiveMediaButton", CommandCatalog.Get("gallery.open").Icon),
        ("ReaderThreadInfoOpen", CommandCatalog.Get("reader.thread-info").Icon),
        ("ReaderThreadDayOpen", CommandCatalog.Get("reader.jump-to-day").Icon),
        ("ReaderFindListToggle", "list"),
        ("ReaderFindFilterMedia", "image"), ("ReaderFindFilterReplies", "message-square"), ("ReaderFindFilterOwnTags", "tag"),
        ("ReaderShowNewPosts", CommandCatalog.Get("reader.show-new-posts").Icon),
        ("ReaderReferenceToggle", "columns"),
        ("ReaderReferenceClose", "x"),
        ("ReaderReplyDraftCopy", "copy"),
        ("ReaderReplyDraftHide", "eye-off"),
        ("ReaderFindSearch", CommandCatalog.Get("reader.find").Icon), ("ReaderFindRetry", "refresh-cw"),
        ("ReaderTagAdd", "plus")
    ];

    private void InitializeToolButtonIcons()
    {
        foreach ((string name, string icon) in ToolButtonIcons)
            CommandBindings.EnsureIconBeforeText(Control<Button>(name), icon);
        InitializeReaderFindOptions();
        ReaderToolbar.SizeChanged += (_, _) => RefreshReaderToolbarLabels();
        ReaderFindOpen.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContentControl.ContentProperty) return;
            string label = CommandCatalog.Label("reader.find");
            if (!Equals(ReaderFindOpen.Content, label)) ReaderFindOpen.Content = label;
        };
        ReaderFindOpen.Content = CommandCatalog.Label("reader.find");
    }
}
