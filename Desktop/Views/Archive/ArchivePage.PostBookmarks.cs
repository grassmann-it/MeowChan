using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Persistence;

namespace MeowChan;

public partial class ArchivePage
{
    internal Control BookmarkCommandOwner => ArchiveReaderPane;
    internal Func<PostBookmarkKey, Control?, Task>? EditPostBookmark { get; set; }
    internal Action? OpenPostBookmarks { get; set; }
    internal PostBookmarkKey? FocusedBookmarkPost => _thread != null && ReaderShowsPosts
        && ArchivePosts.SelectedItem is ArchivePostRow row
        && _thread.FindPostIndex(row.Id) >= 0 ? new(_thread.Summary.Id, row.Id) : null;

    private void InitializePostBookmarks()
    {
        Button manager = CommandBindings.CreateButton("post-bookmarks.open-manager", () => { if (!IsFilenameSearchOpen) OpenPostBookmarks?.Invoke(); },
            () => !_ended && !IsFilenameSearchOpen && _available && OpenPostBookmarks != null, iconWithLabel: true);
        manager.Name = "ArchivePostBookmarks";
        WorkViewElement.SetId(manager, "archive.results.bookmarks");
        ActionToolBar.SetGroup(manager, 2); // the "take away or open" group, after Reader groups (toolbar UX review 15.11.)
        // Keep dynamically installed actions before the trailing presentation controls.
        ArchiveResultActions.Items.Insert(ArchiveResultActions.Items.IndexOf(ArchiveThreadColumnsButton), manager);
        // Installed on the pane itself: the same handler survives reader detach/reattach.
        ArchiveReaderPane.AddHandler(ContextRequestedEvent, OnPostBookmarkContext,
            RoutingStrategies.Bubble);
        ArchivePosts.AddHandler(KeyDownEvent, OnPostContextKeyDown, RoutingStrategies.Tunnel);
        // The posts list belongs to the pane and moves with it. Bubble, after the text has taken its own press (it handles one): see OnPostCardPressed.
        ArchivePosts.AddHandler(PointerPressedEvent, OnPostCardPressed, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The post menu that was opened last by a context request on a post (test seam: the menu is otherwise only held by its popup).</summary>
    internal ContextMenu? PostMenu { get; private set; }

    private void OnPostBookmarkContext(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _ended || IsReaderDialogOpen || !_available || _thread == null
            || e.Source is not Control source || IsReplyDraftSource(source)) return;
        Control[] ancestors = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (ancestors.OfType<ArchiveAttachmentView>().Any()) return; // Existing media menu carries the same action.
        ArchivePostRow? row = ancestors.Select(node => node.DataContext).OfType<ArchivePostRow>().FirstOrDefault();
        if (row == null && !e.TryGetPosition(this, out _)) row = ArchivePosts.SelectedItem as ArchivePostRow;
        if (row == null || _thread.FindPostIndex(row.Id) < 0) return;
        // A selection in the post's own text is frozen now: opening the menu takes the focus, which clears it.
        ContextMenu menu = BuildPostMenu(row, source, SelectedBodyText(row));
        PostMenu = menu;
        e.Handled = true; menu.Open(source);
    }

    private void OnPostContextKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ContextClick.IsKey(e) || e.Source is not Control source) return;
        ContextRequestedEventArgs request = new() { RoutedEvent = ContextRequestedEvent };
        source.RaiseEvent(request);
        if (!request.Handled) return;
        e.Handled = true;
        ContextClick.ConsumeOpeningKeyRelease(PostMenu, e.Key);
    }

    /// <summary>
    /// A press anywhere in a post card selects that post (PT-02), so H, Primary+Shift+C, R, F and the post menu act on the post the person is
    /// pointing at. The text of a body takes its press itself (a selection by drag, a click on a link or a quote), so the card never saw it;
    /// this runs after the text, selects the post and leaves the focus, the text selection and the press untouched. Buttons keep their own click
    /// (selecting could move them between press and release), a medium keeps its own press, and the native toggle with Ctrl or Command stays native.
    /// </summary>
    private void OnPostCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_ended || _thread == null || IsFilenameSearchOpen || e.Source is not Avalonia.Visual source) return;
        PointerPointProperties pressed = e.GetCurrentPoint(ArchivePosts).Properties;
        if (!pressed.IsLeftButtonPressed && !pressed.IsRightButtonPressed) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) return;
        Avalonia.Visual[] path = source.GetSelfAndVisualAncestors().ToArray();
        if (path.Any(node => node is Button or ArchiveAttachmentView)) return;
        if (path.OfType<ReaderPostItem>().FirstOrDefault() is not { DataContext: ArchivePostRow row } card) return;
        ListBox posts = ArchivePosts;
        if (ReferenceEquals(posts.SelectedItem, row) || !ReferenceEquals(posts.ContainerFromItem(row), card) || _thread.FindPostIndex(row.Id) < 0) return;
        posts.SelectedItem = row;
    }

    // The text selected in the body of a post's card (a body keeps its selection only while it has the focus), null without one.
    private string? SelectedBodyText(ArchivePostRow row)
    {
        if (ArchivePosts.ContainerFromItem(row) is not Control card) return null;
        foreach (ReaderBodyTextBlock body in card.GetVisualDescendants().OfType<ReaderBodyTextBlock>())
            if (body.SelectedPlainText is { Length: > 0 } text) return text;
        return null;
    }

    private bool CanUsePostBody(ResourceId thread, ArchivePostRow row) =>
        !_ended && !_busy && !IsReaderDialogOpen && !row.IsStub
        && _thread is { } current && current.Summary.Id == thread
        && ArchivePosts.ItemsSource is ReaderPostRows rows && rows.IndexOf(row) >= 0
        // A rules change can invalidate the filter verdict before the new rows are published.
        && (!_postFilter.IsActive(thread) || _revealedPosts.Contains(row.Id)
            || _postFilter.VerdictOf(current, row.Id) is { Visibility: ReaderPostVisibility.Shown });

    /// <summary>
    /// The post menu offers copying, drafting a reply and bookmarking. When <paramref name="selectedText"/> is available,
    /// its own Copy entry comes first and the draft quote uses that selection. The menu captures the thread and post it opened on.
    /// </summary>
    internal ContextMenu BuildPostMenu(ArchivePostRow row, Control origin, string? selectedText = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        ResourceId thread = _thread!.Summary.Id;
        string? link = PostMenuText.Link(thread, _thread.Summary.Url, row.Id);
        ContextMenuBuilder builder = new ContextMenuBuilder();
        Func<bool> CanCopy = () => !_ended;
        if (!row.IsStub)
        {
            bool CanCopyBody() => CanUsePostBody(thread, row);
            // With text selected in the post, "Copy" leads and the post menu follows after a separator.
            if (!string.IsNullOrEmpty(selectedText))
                builder.Item("post.copy-selection", Texts.T("post.copy.selection"), () => _ = CopyPostTextAsync(selectedText, "post.copy.selectionDone"),
                    available: CanCopyBody(), availableWhen: CanCopyBody, icon: "copy").Section();
            builder.Command("post.copy-text", () => _ = CopyPostTextAsync(PostMenuText.Text(row), "post.copy.textDone"),
                available: CanCopyBody(), availableWhen: CanCopyBody);
        }
        builder.Command("post.copy-number", () => _ = CopyPostTextAsync(PostMenuText.Number(row.Id), "post.copy.numberDone"),
            available: CanCopy(), availableWhen: CanCopy);
        if (link != null)
            builder.Command("post.copy-link", () => _ = CopyPostTextAsync(link, "post.copy.linkDone"),
                available: CanCopy(), availableWhen: CanCopy);
        AddReplyDraftMenuItems(builder, thread, row, selectedText);
        if (EditPostBookmark != null)
        {
            Func<bool> CanEdit = () => !_ended && !IsFilenameSearchOpen && EditPostBookmark != null;
            builder.Section().Command("post-bookmarks.edit-post",
                () => _ = ExecutePostBookmarkAsync(new PostBookmarkKey(thread, row.Id), origin),
                available: CanEdit(), availableWhen: CanEdit);
        }
        AddPostFilterMenuItems(builder, row);
        return builder.Build()!;
    }

    /// <summary>
    /// "Copy post link" by key (revision 19: Primary+Shift+C) for the selected post, in both readers. A medium inside the post that has the focus
    /// takes the same key first for its file path (TryRouteArchiveMediaShortcut); a post whose source has no known address scheme copies nothing.
    /// </summary>
    private void OnPostCopyLinkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || IsReaderDialogOpen || _ended || _thread == null
            || ArchivePosts.SelectedItem is not ArchivePostRow row || _thread.FindPostIndex(row.Id) < 0
            || !CommandBindings.Matches(e, "post.copy-link")) return;
        e.Handled = true;
        if (PostMenuText.Link(_thread.Summary.Id, _thread.Summary.Url, row.Id) is { } link) _ = CopyPostTextAsync(link, "post.copy.linkDone");
    }

    /// <summary>Test seam: receives the copied text instead of the clipboard.</summary>
    internal Func<string, Task>? CopyTextForTests { get; set; }

    private async Task CopyPostTextAsync(string text, string doneKey)
    {
        bool copied = await TryCopyPostTextAsync(text);
        if (!_ended) Message(Texts.T(copied ? doneKey : "post.copy.failed"), !copied);
    }

    private async Task<bool> TryCopyPostTextAsync(string text)
    {
        try
        {
            if (CopyTextForTests is { } seam) await seam(text);
            else if (TopLevel.GetTopLevel(ArchiveReaderPane)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else return false;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return false; }
    }

    private async Task ExecutePostBookmarkAsync(PostBookmarkKey frozen, Control origin)
    {
        try { if (!IsFilenameSearchOpen && EditPostBookmark != null) await EditPostBookmark(frozen, origin); }
        catch (Exception error) { if (!_ended) Message(Texts.T("bookmarks.failed", error.Message), true); }
    }

    private MenuItem CreatePostBookmarkMenuItem(PostBookmarkKey frozen, Control origin)
        => CommandBindings.CreateMenuItem("post-bookmarks.edit-post", () => _ = ExecutePostBookmarkAsync(frozen, origin),
            () => !_ended && !IsFilenameSearchOpen && EditPostBookmark != null);

    /// <summary>Reads one local immutable view and refuses any missing-post fallback.</summary>
    internal async Task<bool> OpenPostBookmarkAsync(PostBookmarkKey key, Action beforeShow,
        CancellationToken token = default)
    {
        key.Validate();
        if (_ended || IsFilenameSearchOpen || _busy || !_available || _openReader == null) return false;
        int request = _contentRequest;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await using ArchiveReader reader = await _openReader(operation.Token);
        PostBookmarkTarget? target = await PostBookmarkTarget.ResolveAsync(reader, key, operation.Token);
        operation.Token.ThrowIfCancellationRequested();
        if (_ended || IsFilenameSearchOpen || request != _contentRequest) return false;
        if (target == null) return false;
        // Capture the previous archive state before publishing the exact target view.
        beforeShow();
        ClearQuoteHistory(); CancelReferences();
        ShowCapturedView(target.View, key.Post);
        await RevealPostAsync(key.Post); // An explicit jump: a post the reader view hides is shown.
        await RestoreReaderAnchorAsync(new ReaderAnchor(key.Thread, key.Post, 0, key.Post));
        return !_ended && _thread?.Summary.Id == key.Thread && _thread.FindPostIndex(key.Post) >= 0;
    }
}
