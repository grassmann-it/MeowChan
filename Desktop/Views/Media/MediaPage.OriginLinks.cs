using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    internal Func<ResourceId, Control, Func<bool>, ContextMenuBuilder?>? BoardMediaMenu { get; set; }
    internal Func<ResourceId, Uri?>? PanelSourceLocation { get; set; }

    private InlineLinkTarget PanelBoardLink(ResourceId thread, Func<bool> current) =>
        OriginLinkMenus.Board(thread, current, () => FilterToBoard(thread.Source, thread.Board),
            BoardMediaMenu == null ? null : (origin, valid) => BoardMediaMenu(thread, origin, valid));

    private InlineLinkTarget? PanelThreadLink(MediaLibraryEntry entry, string title, Func<bool> current, Action? read, Action? filter)
    {
        if (read == null || filter == null) return null;
        return new(title, Texts.T("media.link.thread"), entry,
            (_, alternate) => { if (alternate) filter(); else read(); },
            origin =>
            {
                if (!current()) return null;
                return OriginLinkMenus.Thread(read, filter,
                    () => OpenActions.Start(() => UseThreadSourceAsync(origin, entry, current, copy: false), "location.open-source"),
                    () => OpenActions.Start(() => UseThreadSourceAsync(origin, entry, current, copy: true), "post.copy-link"));
            });
    }

    internal async Task UseThreadSourceAsync(Control origin, MediaLibraryEntry entry, Func<bool> current, bool copy)
    {
        if (!current()) return;
        string? address = PanelThreadAddress(entry.Thread);
        if (address == null)
            address = OriginLinkMenus.WebAddress((await ReadArchiveLinkSummaryAsync(entry.Thread, _lifetime))?.Url);
        if (!current() || address == null) return;
        if (copy) await MenuClipboard.CopyAsync(origin, PanelPostAddress(entry, address) ?? address);
        else await ExternalLauncher.OpenAsync(address);
    }

    private async Task<ArchiveThreadSummary?> ReadArchiveLinkSummaryAsync(ResourceId thread, CancellationToken token)
    {
        await using ArchiveReader reader = await _openReader(token);
        return await reader.ReadThreadSummaryAsync(thread, token);
    }

    internal async Task<Uri?> ReadCurrentArchivePostSourceAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        ArchiveThreadSummary? thread = await ReadArchiveLinkSummaryAsync(entry.Thread, token);
        return thread?.Revision == entry.ThreadRevision && PostMenuText.Link(entry.Thread, thread.Url, entry.PostId!) is { } link
            ? new Uri(link) : null;
    }

    private string? PanelThreadAddress(ResourceId thread) => OriginLinkMenus.WebAddress(
        _postDock?.Replies.Opening is { } capture && capture.Thread.Summary.Id == thread
            ? capture.Thread.Summary.Url : PanelSourceLocation?.Invoke(thread)?.AbsoluteUri);

    private static string? PanelPostAddress(MediaLibraryEntry entry, string? threadAddress) =>
        entry.PostId is { } post ? PostMenuText.Link(entry.Thread, threadAddress, post) : null;

    private void PresentPanelPostLinks(MediaStagePostSection dock, MediaLibraryTileRow? row, MediaLibraryEntry? entry,
        (ArchivePostId Id, long Revision)? target, string title)
    {
        if (row == null || entry == null || target is not { } post || _panel is not { } panel
            || !panel.IsLocalPictureExposed)
        {
            dock.PresentLinks(null, null, null);
            return;
        }

        long query = _queryVersion, boundary = _stampBoundaryVersion;
        bool Current() => CanRunPanel && !_panelObscured && _postTarget == post && ReferenceEquals(_panelRow, row)
            && ReferenceEquals(_panelWanted, row) && SingleTagScopeIsCurrent(query, boundary)
            && panel.IsLocalPictureExposed && !panel.IsShowingStalePicture && AllowsPanelPostThread(entry.Thread);
        Action? read = ShowInThread is { } show
            ? OriginLinkMenus.Guard(Current, () => OpenActions.Start(() => show(entry), "gallery.show-in-thread")) : null;
        Action filter = OriginLinkMenus.Guard(Current, () => ShowOnlyThread(entry.Thread, title));
        InlineLinkTarget? number = ReadPanelPost == null ? null : OriginLinkMenus.PostNumber(post.Id.PostId, post,
            Texts.T("media.link.post"), Current,
            origin => OpenActions.Start(() => OpenPanelPostNumberAsync(origin), "media.post.read"),
            () => PanelPostAddress(entry, PanelThreadAddress(entry.Thread)));
        dock.PresentLinks(number, PanelBoardLink(entry.Thread, Current), PanelThreadLink(entry, title, Current, read, filter));

        async Task OpenPanelPostNumberAsync(Control origin)
        {
            if (PanelPostOptions() is not { } options || _postReader == null) return;
            MediaPostCapture? capture = dock.Replies.Opening is { } shown && shown.Thread.Summary.Id == post.Id.Thread
                && shown.Post.PostId == post.Id.PostId ? shown : await _postReader.FindAsync(post.Id, options, _lifetime);
            if (capture != null && Current() && options == PanelPostOptions()) ReadPanelPost?.Invoke(capture, origin);
        }
    }
}
