using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static class ArchiveMediaCommandChecks
{
    internal static async Task RunAsync(ArchivePage page, ArchiveAttachmentView inline)
    {
        var oldMarked = page.IsArchiveFavorite;
        var oldToggle = page.ToggleArchiveFavoriteAsync;
        var oldGallery = page.OpenMediaGallery;
        bool marked = false;
        GalleryEntryKey? opened = null;
        IReadOnlyList<GalleryEntry>? openedEntries = null;
        try
        {
            page.IsArchiveFavorite = _ => marked;
            page.ToggleArchiveFavoriteAsync = _ => { marked = !marked; return Task.CompletedTask; };
            page.OpenMediaGallery = (entries, key, _) => { openedEntries = entries; opened = key; return Task.CompletedTask; };
            inline.RefreshFavorite();
            Button star = inline.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ArchiveMediaFavorite");
            Require(star.IsEnabled, "Saved inline media has no enabled favorite control.");
            star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(marked && star is Avalonia.Controls.Primitives.ToggleButton { IsChecked: true } && AutomationProperties.GetName(star) == Texts.T("viewer.favorite.remove"), "Inline favorite did not update its accessible state.");
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            await Program.WaitUntilAsync(() => posts.GetVisualDescendants().OfType<ArchiveAttachmentView>()
                .Any(view => view.DataContext is ArchiveAttachmentRow));
            ArchiveAttachmentView current = posts.GetVisualDescendants().OfType<ArchiveAttachmentView>()
                .First(view => view.DataContext is ArchiveAttachmentRow);
            Require(current.DataContext is ArchiveAttachmentRow, "Current inline media has no attachment context.");
            ArchiveAttachmentRow attachment = (ArchiveAttachmentRow)current.DataContext!;
            GalleryEntry? saved = attachment.ResolveEntry is { } resolve ? await resolve(CancellationToken.None) : null;
            string? query = BooruMd5Lookup.Query(MediaSourceMenu.Md5(saved?.Asset, attachment.Attachment));
            string[] md5Sources = query != null && MainWindow.Md5LookupFor(current) is { } lookup
                ? lookup.Sources(query).Select(source => $"{MediaSourceMenu.Md5Id}.{source.Search.ProviderId}.{source.Search.InstanceId}").ToArray()
                : [];
            Grid readerPane = page.FindControl<Grid>("ArchiveReaderPane")!;
            Require(current.GetVisualAncestors().Contains(readerPane), "Current inline media is not in the reader pane.");
            // Native context input originates on the attachment. The detached reader pane is
            // now in that route; raising at the pane itself would replace Source with Grid.
            current.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            ContextMenu menu = page.ArchiveMediaMenu!;
            Require(menu.IsOpen, "Inline keyboard context request did not open a media menu.");
            MenuItem[] items = menu.Items.OfType<MenuItem>().ToArray();
            static string? Id(MenuItem item) => item.Tag as string
                ?? (AutomationProperties.GetAutomationId(item) is { Length: > 0 } id ? id : CommandBindings.ActionId(item));
            Console.WriteLine("SMOKE archive media menu: " + JsonSerializer.Serialize(items
                .Select(item => new { id = Id(item), header = item.Header?.ToString(), item.IsEnabled,
                    canExecute = item.Command?.CanExecute(item.CommandParameter) })));
            const string bookmarkId = "post-bookmarks.edit-post";
            string[] playbackIds = current.InlineVideoForKeys() is { IsOffered: true, IsLive: var live, IsPlaying: var playing } slot
                ? ReaderPlaybackMenu.Entries(live, playing, slot.Player?.Muted == true, slot.Player?.LoopEnabled == true)
                    .Select(entry => entry.CommandId).ToArray()
                : [];
            // An offered video adds playback ahead of the common commands. The source and post actions follow the shared commands.
            // Copy and search commands sit in their own groups; every action is available, so there is no summary entry.
            const string copyGroupId = "media.menu.group.copy";
            const string searchGroupId = "media.menu.group.search";
            string[] expectedCommands =
            [
                .. playbackIds,
                "gallery.open", "favorites.toggle", "media.rating.edit", "media.queue.add", "media.export-original",
                "media.show-in-folder", "media.open-external", "media.details",
                "gallery.show-in-thread", "booru.media.openPost", bookmarkId, copyGroupId, searchGroupId
            ];
            string?[] actualCommands = items.Select(Id).ToArray();
            Require(actualCommands.SequenceEqual(expectedCommands),
                "Unexpected inline media commands or order. Expected " + string.Join(", ", expectedCommands)
                + ". Actual " + string.Join(", ", actualCommands));
            string?[] GroupIds(string group) => items.Single(item => Id(item) == group).Items.OfType<MenuItem>().Select(Id).ToArray();
            string[] expectedCopy =
            [
                "media.copy-file", "media.copy-path", "media.copy-file-name", "booru.media.copyPost", MediaSourceMenu.CopyId,
                .. (query != null ? new[] { MediaSourceMenu.CopyMd5Id } : Array.Empty<string>())
            ];
            string?[] actualCopy = GroupIds(copyGroupId);
            Require(actualCopy.SequenceEqual(expectedCopy),
                "Unexpected inline copy group. Expected " + string.Join(", ", expectedCopy) + ". Actual " + string.Join(", ", actualCopy));
            string[] expectedSearch =
            [
                PhotoSimilarityMenu.CommandId, MediaSourceMenu.SearchId, MediaSourceMenu.SearchId + ".saucenao",
                MediaSourceMenu.SearchId + ".iqdb", MediaSourceMenu.SearchId + ".lens",
                .. (md5Sources.Length > 0 ? md5Sources.Prepend(MediaSourceMenu.Md5Id) : Array.Empty<string>())
            ];
            string?[] actualSearch = GroupIds(searchGroupId);
            Require(actualSearch.SequenceEqual(expectedSearch),
                "Unexpected inline search group. Expected " + string.Join(", ", expectedSearch) + ". Actual " + string.Join(", ", actualSearch));
            foreach (string source in md5Sources)
            {
                MenuItem lookupItem = items.Single(item => Id(item) == searchGroupId).Items.OfType<MenuItem>()
                    .Single(item => Id(item) == source);
                Require(lookupItem.IsVisible && lookupItem.IsEnabled, "Unavailable MD5 source: " + source);
            }
            MenuItem bookmark = items.Single(item => Id(item) == bookmarkId);
            var editBookmark = page.EditPostBookmark;
            Require(editBookmark != null && Equals(bookmark.Header, CommandCatalog.Label(bookmarkId))
                && bookmark.IsEffectivelyEnabled && bookmark.Command?.CanExecute(bookmark.CommandParameter) == true,
                "The captured inline post has no available trailing bookmark action.");
            MenuItem showInThread = items.Single(item => AutomationProperties.GetAutomationId(item) == "gallery.show-in-thread");
            Require(showInThread.IsEffectivelyEnabled && showInThread.Command?.CanExecute(showInThread.CommandParameter) == true,
                "The menu cannot show the captured attachment in its thread.");

            var expectedBookmark = new PostBookmarkKey(page.CurrentThread!.Summary.Id,
                ((ArchivePostRow)current.FindAncestorOfType<ListBoxItem>()!.DataContext!).Id);
            PostBookmarkKey? invokedBookmark = null;
            page.EditPostBookmark = (key, _) => { invokedBookmark = key; return Task.FromResult(false); };
            try { bookmark.Command!.Execute(bookmark.CommandParameter); }
            finally { page.EditPostBookmark = editBookmark; }
            Require(invokedBookmark == expectedBookmark, "The inline bookmark did not target the clicked attachment's post.");
            MenuItem rating = items.Single(item => Id(item) == "media.rating.edit");
            Require(rating.IsEnabled && rating.Command?.CanExecute(rating.CommandParameter) == true,
                "Saved inline media has no available shared rating action.");
            // Review 15.11.: "Rate and tag…" is one entry (no rating submenu, no second tag entry); it opens the quick tag popover with the stars on top.
            Require(rating.ItemsSource == null || !rating.ItemsSource.Cast<object>().Any(), "The inline media menu's rate-and-tag entry must not have a submenu.");
            Require(Equals(rating.Header, CommandCatalog.Label("media.rating.edit")) && page.TagPopoverAsync != null,
                "The inline media menu's rate-and-tag entry is not the one popover action.");
            items.Single(item => Id(item) == "gallery.open").Command!.Execute(null);
            Require(opened?.PostId == page.CurrentThread!.GetPosts(0, 1).Single().PostId,
                "Inline context gallery lost the clicked attachment's post association.");
            ArchiveAssetRow[] visible = page.FindControl<ListBox>("ArchiveMediaTiles")!.ItemsSource!.Cast<ArchiveAssetRow>().ToArray();
            Require(openedEntries?.Select(entry => (entry.Manifest.Directory, entry.Asset.AssetId))
                .SequenceEqual(visible.Select(row => (row.Manifest.Directory, row.Asset.AssetId))) == true,
                "Inline context gallery did not use the visible media sequence.");
            items.Single(item => Id(item) == "favorites.toggle").Command!.Execute(null);
            Require(!marked, "Inline context favorite did not use the same favorite action as its visible star.");
            menu.Close();
            // The fully wired menu above has no unavailable action. Keep the toggle wired
            // but make its saved state unknown to exercise the explanation in the reader.
            var readFavorite = page.IsArchiveFavorite;
            try
            {
                page.IsArchiveFavorite = null;
                current.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                ContextMenu limited = page.ArchiveMediaMenu!;
                MenuItem favorite = limited.Items.OfType<MenuItem>().Single(item => Id(item) == "favorites.toggle");
                MenuItem help = limited.Items.OfType<MenuItem>().Single(item => Id(item) == "media.menu.unavailable");
                string? explanation = AutomationProperties.GetHelpText(help);
                Require(limited.IsOpen && !favorite.IsEnabled && help.IsEffectivelyEnabled
                    && explanation?.Contains(CommandCatalog.Label("favorites.toggle")) == true,
                    "The unavailable favorite command must have a readable explanation.");
                help.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(page.FindControl<TextBlock>("ArchiveMessage") is { IsEffectivelyVisible: true } message && message.Text == explanation,
                    "The unavailable actions help did not show its explanation in the reader.");
                limited.Close();
            }
            finally { page.IsArchiveFavorite = readFavorite; }
            // An already opened menu retains its visible scope even when the favorites
            // filter changes. A newly opened menu cannot navigate to the hidden row.
            current.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            ContextMenu frozenMenu = page.ArchiveMediaMenu!;
            ToggleButton favorites = page.FindControl<ToggleButton>("ArchiveFavoritesFilter")!;
            CommandBindings.InvokeAction(favorites);
            Require(!page.FindControl<ListBox>("ArchiveMediaTiles")!.ItemsSource!.Cast<ArchiveAssetRow>().Any(),
                "Favorites filter did not hide the unmarked archive asset.");
            opened = null; openedEntries = null;
            frozenMenu.Items.OfType<MenuItem>().Single(item => (string?)item.Tag == "gallery.open").Command!.Execute(null);
            Require(openedEntries?.Count == visible.Length && opened?.Asset.AssetId == visible[0].Asset.AssetId,
                "An open media menu lost its frozen visible gallery scope.");
            frozenMenu.Close();
            current.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            MenuItem hiddenGallery = page.ArchiveMediaMenu!.Items.OfType<MenuItem>()
                .Single(item => (string?)item.Tag == "gallery.open");
            Require(hiddenGallery.IsEnabled, "A hidden inline asset lost its thread-gallery fallback.");
            page.ArchiveMediaMenu.Close();
            CommandBindings.InvokeAction(favorites);

            // The post menu copies text, number and (where the address scheme is known) the link; clipboard faked, local only.
            List<string> copied = new();
            page.CopyTextForTests = text => { copied.Add(text); return Task.CompletedTask; };
            ArchivePostRow post = posts.ItemsSource!.Cast<ArchivePostRow>().First();
            ContextMenu postMenu = page.BuildPostMenu(post, posts);
            MenuItem[] postItems = postMenu.Items.OfType<MenuItem>().ToArray();
            string link = PostMenuText.Link(page.CurrentThread!.Summary.Id, page.CurrentThread.Summary.Url, post.Id) ?? "";
            string[] copyIds = link.Length > 0
                ? ["post.copy-text", "post.copy-number", "post.copy-link"]
                : ["post.copy-text", "post.copy-number"];
            // Direct post actions lead, then the copies and the reply draft.
            Require(post.ShowsMedia && post.HasActivatableMedia, "The fixture post lost its activatable attachment.");
            (string Id, string Label)[] expectedItems =
            [
                .. (post.HasBacklinks && !post.SuppressReplyToggle
                    ? new[] { ("reader.show-replies", post.RepliesExpanded ? Texts.T("reader.hideReplies") : CommandCatalog.Label("reader.show-replies")) }
                    : []),
                ("reader.media.activate", CommandCatalog.Label("reader.media.activate")),
                .. (link.Length > 0 ? new[] { ("post.open-source", CommandCatalog.Label("post.open-source")) } : []),
                .. copyIds.Select(id => (id, CommandCatalog.Label(id))),
                ("post.quote-in-draft", Texts.T("reader.replyDraft.quote")),
                ("post.open-reply-draft", Texts.T("reader.replyDraft.open")),
                ("post.pin-reference", Texts.T("reader.reference.pin")),
                ("post-bookmarks.edit-post", CommandCatalog.Label("post-bookmarks.edit-post")),
                ("post.hide", CommandCatalog.Label("post.hide")),
                ("post.hide-replies", Texts.T("postFilter.hideWithReplies"))
            ];
            Require(postItems.Select(item => (item.Tag as string ?? string.Empty, item.Header as string ?? string.Empty)).SequenceEqual(expectedItems),
                "The post menu items are wrong: " + string.Join(" | ", postItems.Select(item => $"{item.Tag}: {item.Header}")));
            MenuItem[] postCopies = copyIds.Select(id => postItems.Single(item => Equals(item.Tag, id))).ToArray();
            foreach (MenuItem item in postCopies)
                Require(item.IsEnabled && item.Command!.CanExecute(null), "A post copy action is disabled: " + item.Header);
            foreach (MenuItem item in postCopies) item.Command!.Execute(null);
            string[] expectedCopies = new[] { PostMenuText.Text(post), PostMenuText.Number(post.Id) }.Concat(link.Length > 0 ? new[] { link } : Array.Empty<string>()).ToArray();
            Require(copied.SequenceEqual(expectedCopies), "The post menu copied: " + string.Join(" | ", copied));
        }
        finally
        {
            page.CopyTextForTests = null;
            page.ArchiveMediaMenu?.Close();
            page.IsArchiveFavorite = oldMarked; page.ToggleArchiveFavoriteAsync = oldToggle; page.OpenMediaGallery = oldGallery;
            page.RefreshArchiveFavoriteControls();
        }
        Console.WriteLine("SMOKE archive media commands: inline star, accessible favorite state, keyboard menu, shared media actions and post association passed.");
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
