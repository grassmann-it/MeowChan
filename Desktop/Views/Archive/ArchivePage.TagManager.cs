using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan;

// Entry to the tag manager from the reader tag bar and the archive filter area. One modal at a
// time; when it closes the page re-reads the tag index so chips, rows and filter choices follow.
public partial class ArchivePage
{
    private Func<TagId, string, long, CancellationToken, Task<PrivateTagCommit>>? _renamePrivateTag;
    private Func<TagId, long, CancellationToken, Task<PrivateTagCommit>>? _deletePrivateTag;
    private Func<IReadOnlyCollection<TagId>, long, CancellationToken, Task<PrivateTagCommit>>? _deletePrivateTags;
    private Func<CancellationToken, Task<LocalMediaTagInspection?>>? _inspectLocalTagOrphans;
    private Func<IReadOnlyCollection<PrivateLocalMediaTagAssignment>, long, CancellationToken, Task<PrivateTagCommit>>? _removeLocalTagOrphans;
    private TagMergeCommands? _tagMergeCommands;
    private TagParentCommands? _tagParentCommands;
    internal Func<CancellationToken, Task<IReadOnlyList<ArtistOverviewRow>>>? ReadArtistOverview { get; set; }
    internal Action<MediaFilterTerm>? ArtistFilterRequested { get; set; }
    internal Func<Window, Task>? ManageSavedRatingsFromTagsAsync { get; set; }
    private bool _tagManagerOpen;
    internal TagManagerDialog? TagManagerWindow { get; private set; }
    internal Task TagManagerTask { get; private set; } = Task.CompletedTask;

    private bool CanOpenTagManager => _available && !_ended && !_tagManagerOpen && !IsFilenameSearchOpen
        && !_savedSearchDialogOpen && !IsReaderDialogOpen && !_hashSearchOpen
        && _loadPrivateTags != null && _renamePrivateTag != null && _deletePrivateTag != null;

    private void OnManageTags(object? sender, RoutedEventArgs e) => TagManagerTask = OpenTagManagerAsync(sender as Control,
        sender is Control { Name: "ReaderTagManage" } ? CurrentTagScope : null);

    // The reader's manage entries open the manager narrowed to the open thread (and its media); the archive filter's does not.
    internal ResourceId? CurrentTagScope => _thread?.Summary.Id;

    internal async Task OpenTagManagerAsync(Control? origin = null, ResourceId? scopeThread = null)
    {
        if (!CanOpenTagManager || ResolveTagManagerOwner(origin) is not { } owner
            || owner.OwnedWindows.Any(child => child.IsVisible)) return;
        _tagManagerOpen = true;
        UpdateTagManagerActions(); UpdateHashSearchAction();
        MediaFilterTerm? artistFilter = null;
        try
        {
            TagManagerDialog dialog = new(new TagManagerSession(_loadPrivateTags!, _renamePrivateTag!, _deletePrivateTag!,
                _inspectLocalTagOrphans, _removeLocalTagOrphans, _tagMergeCommands, deleteMany: _deletePrivateTags, scopeThread: scopeThread, parents: _tagParentCommands),
                ReadArtistOverview, _lifetime.Token, ManageSavedRatingsFromTagsAsync)
            {
                Width = Math.Max(340, Math.Min(520, owner.ClientSize.Width - 32)),
                Height = Math.Max(360, Math.Min(560, owner.ClientSize.Height - 32))
            };
            TagManagerWindow = dialog;
            using CancellationTokenRegistration ending = _lifetime.Token.Register(() =>
                Dispatcher.UIThread.Post(dialog.CloseForLifetime));
            await dialog.ShowDialog(owner);
            artistFilter = dialog.ArtistFilter;
        }
        catch (Exception error) { if (!_ended) Message(error.Message); }
        finally
        {
            TagManagerWindow = null;
            _tagManagerOpen = false;
            if (!_ended)
            {
                // Renames, deletions and merges happened in the host; show them everywhere on this page.
                ReloadPrivateTags();
                UpdatePrivateTagActions(); UpdateHashSearchAction();
                if (origin is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) origin.Focus();
            }
        }
        if (!_ended && artistFilter is not null) ArtistFilterRequested?.Invoke(artistFilter);
    }

    // The large reader hosts the reader pane in the main window's reader host; the page itself is then hidden or
    // detached and has no window of its own. The window is the one that shows the clicked control (or the pane).
    internal Window? ResolveTagManagerOwner(Control? origin)
    {
        Control surface = _largeReader ? ArchiveReaderPane : this;
        Window? window = (origin == null ? null : TopLevel.GetTopLevel(origin) as Window)
            ?? TopLevel.GetTopLevel(surface) as Window
            ?? TopLevel.GetTopLevel(ArchiveReaderPane) as Window
            ?? TopLevel.GetTopLevel(this) as Window;
        return window is { IsVisible: true } ? window : null;
    }

    private void UpdateTagManagerActions()
    {
        foreach (string name in new[] { "ReaderTagManage", "ArchiveTagManage" })
        {
            Button button = Control<Button>(name);
            string label = Texts.T("tags.manage.open");
            if (!Equals(button.Content, label)) button.Content = label;
            button.IsEnabled = CanOpenTagManager;
        }
    }
}
