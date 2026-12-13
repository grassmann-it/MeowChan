using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeowChan.Desktop;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly ReplyAutoExpandPolicy _replyAutoExpand = new() { Enabled = true };

    private string _readerReplyExpansion = Config.ReaderRepliesFocus;
    internal int ReaderAutomaticReplyLimit { get; set; } = Config.ReaderAutomaticReplyLimitDefault;

    internal bool ReaderExpandRepliesPreference
    {
        get => ReaderReplyExpansionPreference != Config.ReaderRepliesOff;
        set => ReaderReplyExpansionPreference = value ? Config.ReaderRepliesFocus : Config.ReaderRepliesOff;
    }

    internal string ReaderReplyExpansionPreference
    {
        get => _readerReplyExpansion;
        set
        {
            if (_ended || _readerReplyExpansion == value) return;
            Func<Task>? restore = !ReaderJumpOwnsScroll ? CaptureReaderCountLayoutCorrection(firstVisible: true) : null;
            _replyAutoExpand.CloseAutomatic();
            _readerReplyExpansion = value;
            _replyAutoExpand.Enabled = value == Config.ReaderRepliesFocus;
            UpdateFocusedReplies(keepPosition: true);
            if (restore != null) OpenActions.Start(restore, "archive.reader.replies.layout");
            SchedulePreviewPrefetch();
        }
    }

    private void UpdateVisibleReplyExpansions(ReaderPostRows source, ReaderPreviewReservation.PostWindow window)
    {
        if (_readerReplyExpansion != Config.ReaderRepliesAlways) return;
        int remaining = ReaderAutomaticReplyLimit - _replyAutoExpand.AutomaticCount;
        if (remaining <= 0) return;
        List<ArchivePostRow> visible = [];
        for (int i = window.Start; i < window.End && visible.Count < remaining; i++)
        {
            if (source.MaterializedAt(i) is { } row && ArchivePosts.ContainerFromItem(row) != null
                && _replyAutoExpand.CanOpenAutomatically(row)) visible.Add(row);
        }
        if (visible.Count == 0) return;
        Func<Task>? restore = !ReaderJumpOwnsScroll ? CaptureReaderCountLayoutCorrection(firstVisible: true) : null;
        foreach (ArchivePostRow row in _replyAutoExpand.AdmitVisible(visible))
            LoadExpandedReplies(row);
        if (restore != null) OpenActions.Start(restore, "archive.reader.replies.layout");
    }

    private void UpdateFocusedReplies(bool keepPosition = false)
    {
        if (_ended || (!_replyAutoExpand.Enabled && _replyAutoExpand.AutomaticallyOpened == null)) return;
        Func<Task>? restore = keepPosition && !ReaderJumpOwnsScroll ? CaptureReaderCountLayoutCorrection() : null;
        ArchivePostRow? previous = _replyAutoExpand.AutomaticallyOpened;
        _replyAutoExpand.Focus(ArchivePosts.SelectedItem as ArchivePostRow);
        ArchivePostRow? current = _replyAutoExpand.AutomaticallyOpened;
        if (current != null) LoadExpandedReplies(current);
        if (restore != null && !ReferenceEquals(previous, current))
            OpenActions.Start(restore, "archive.reader.replies.layout");
    }
}
