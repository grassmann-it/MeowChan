using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

public partial class MainWindow
{
    private PostBookmarksDialog? _postBookmarksDialog;
    private PostBookmarkPopover? _postBookmarkEditor;
    private Action? _postBookmarkReaderReturn;
    private readonly List<IDisposable> _postBookmarkRegistrations = new();
    private MenuItem? _postBookmarksMenu;
    private bool CanOpenPostBookmarks => _archivePage?.IsFilenameSearchOpen != true && !_isClosing && _session.State == DesktopSessionState.Ready
        && (_gallery == null || _gallerySuspended) && _postBookmarkEditor == null;

    private bool _archivePostBookmarksAttached;
    private bool _archivePostBookmarkCommandRegistered;

    private void InitializePostBookmarks()
    {
        _postBookmarksMenu = CommandBindings.CreateMenuItem("post-bookmarks.open-manager",
            async () => await ShowPostBookmarksAsync(), () => CanOpenPostBookmarks);
        // Tools group: behind Continue reading and its reading-history submenu (which sits directly behind it) when they exist,
        // else at the start of the menu (MenuToolsAnchor).
        WorkspaceMenuItem.Items.Insert(InsertIndexBehind(WorkspaceMenuItem.Items, MenuToolsAnchor, _readingHistoryMenu, _resumeReadingMenu), _postBookmarksMenu);
        if (_archivePage != null) AttachArchivePostBookmarks();
        Closed += (_, _) =>
        {
            foreach (IDisposable registration in _postBookmarkRegistrations) registration.Dispose();
            _postBookmarkRegistrations.Clear();
            _postBookmarksDialog?.Dispose();
            _postBookmarkEditor?.Dispose();
        };
    }

    private void AttachArchivePostBookmarks()
    {
        if (_archivePostBookmarksAttached || _archivePage == null) return;
        _archivePostBookmarksAttached = true;
        ArchivePage.EditPostBookmark = EditPostBookmarkAsync;
        ArchivePage.SavePostBookmarkText = _session.SavePostBookmarkTextAsync;
        ArchivePage.OpenPostBookmarks = async () => await ShowPostBookmarksAsync();
        RegisterArchivePostBookmarkCommands();
    }

    /// <summary>The index behind the first of <paramref name="anchors"/> that is in <paramref name="items"/>, else behind <paramref name="fallbackAnchor"/>.</summary>
    internal static int InsertIndexBehind(System.Collections.IList items, int fallbackAnchor, params object?[] anchors)
    {
        foreach (object? anchor in anchors)
        {
            int index = anchor is null ? -1 : items.IndexOf(anchor);
            if (index >= 0) return index + 1;
        }
        return fallbackAnchor + 1;
    }

    // W17 calls after W13 creates _shortcutRouter and workspace pages are available.
    private void RegisterPostBookmarkCommands()
    {
        // W17 shared registration hunk. W13 owns the central router lifecycle.
        _postBookmarkRegistrations.Add(_shortcutRouter!.Register(new CommandRegistration(
            "post-bookmarks.open-manager", this, () => !_isClosing && (_gallery == null || _gallerySuspended)
                && _postBookmarkEditor == null, () => CanOpenPostBookmarks,
            async () => await ShowPostBookmarksAsync())));
        RegisterArchivePostBookmarkCommands();
    }

    private void RegisterArchivePostBookmarkCommands()
    {
        if (_shortcutRouter == null || _archivePage == null || _archivePostBookmarkCommandRegistered) return;
        _archivePostBookmarkCommandRegistered = true;
        _postBookmarkRegistrations.Add(_shortcutRouter.Register(new CommandRegistration(
            "post-bookmarks.edit-post", ArchivePage.BookmarkCommandOwner,
            () => !_isClosing && _gallery == null && _postBookmarkEditor == null && ArchivePage.ReaderShowsPosts,
            () => _session.State == DesktopSessionState.Ready && ArchivePage.FocusedBookmarkPost != null,
            async () => { if (ArchivePage.FocusedBookmarkPost is { } key) await EditPostBookmarkAsync(key, null); }, Priority: 200)));
    }

    private async Task<bool> EditPostBookmarkAsync(PostBookmarkKey key, Control? origin)
    {
        if (_archivePage?.IsFilenameSearchOpen == true || _isClosing || _session.State != DesktopSessionState.Ready) return false;
        // The menu restores its own focus on close. Open the editor after that transfer.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (_archivePage?.IsFilenameSearchOpen == true || _isClosing || _session.State != DesktopSessionState.Ready) return false;
        if (_postBookmarkEditor != null) { _postBookmarkEditor.FocusEditor(); return false; }
        Control? anchor = origin ?? (ArchivePage.FocusedBookmarkPost == key ? ArchivePage.FocusedBookmarkAnchor : null);
        if (anchor is not { IsEffectivelyVisible: true } || TopLevel.GetTopLevel(anchor) is not { } root) return false;
        if (anchor is ReaderPostItem && (anchor.DataContext as ArchivePostRow)?.Id != key.Post) return false;
        Control? returnFocus = anchor.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => control.Focusable && control.IsEffectivelyEnabled)
            ?? QuickTagPopover.OriginOf(root, root.FocusManager?.GetFocusedElement() as Control);
        QuickTagPopover.Current?.Close(QuickTagPopoverCloseReason.Replaced);
        using PostBookmarkPopover editor = new(_session, key, anchor, returnFocus);
        _postBookmarkEditor = editor;
        editor.Closed += () => _postBookmarkEditor = null;
        await editor.ShowAsync();
        return await editor.Result;
    }

    private async Task ShowPostBookmarksAsync()
    {
        if (!CanOpenPostBookmarks) return;
        if (ArchivePage.CanShowReaderBookmarks)
        {
            await ArchivePage.ShowReaderBookmarksAsync(_session.ReadPostBookmarksAsync);
            return;
        }
        if (_postBookmarksDialog != null)
        {
            if (!_postBookmarksDialog.IsVisible) _postBookmarksDialog.ReturnFromReader();
            else _postBookmarksDialog.Activate();
            return;
        }
        PostBookmarksDialog dialog = new(_session, OpenBookmarkedPostAsync, CurrentMediaPostReadingOptions);
        _postBookmarksDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_postBookmarksDialog, dialog)) _postBookmarksDialog = null;
            _postBookmarkReaderReturn = null;
        };
        try
        {
            dialog.Show(this);
            await dialog.InitializeAsync();
        }
        catch
        {
            if (ReferenceEquals(_postBookmarksDialog, dialog)) _postBookmarksDialog = null;
            dialog.Dispose();
            throw;
        }
    }

    private async Task<bool> OpenBookmarkedPostAsync(PostBookmarkKey key, CancellationToken token)
    {
        if (_archivePage?.IsFilenameSearchOpen == true || _isClosing || (_gallery != null && !_gallerySuspended)) return false;
        PostBookmarkSnapshot snapshot = await _session.ReadPostBookmarksAsync(token);
        if (_isClosing || (_gallery != null && !_gallerySuspended) || _archivePage?.IsFilenameSearchOpen == true)
            return false;
        PostBookmarkTextAnchor? anchor = snapshot.Bookmarks.FirstOrDefault(entry => entry.Key == key)?.TextAnchor;
        bool opened = await ArchivePage.OpenPostBookmarkAsync(key, () =>
        {
            OpenLargeReader();
            // No bookmark-specific thread scope. Existing reader/quote/gallery navigation remains authoritative.
            if (_largeReaderOpen) _postBookmarkReaderReturn = () => _postBookmarksDialog?.ReturnFromReader();
        }, token, anchor);
        return opened && _largeReaderOpen;
    }

    private void RefreshPostBookmarkLabels()
    {
        if (_postBookmarksMenu != null)
        { CommandBindings.Apply(_postBookmarksMenu, "post-bookmarks.open-manager"); CommandBindings.Refresh(_postBookmarksMenu); }
    }

    private void ReturnToPostBookmarks()
    {
        Action? restore = _postBookmarkReaderReturn;
        _postBookmarkReaderReturn = null;
        if (!_isClosing) restore?.Invoke();
    }
}
