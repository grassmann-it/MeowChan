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
            _replyAutoExpand.UpdateVisible([]);
            _readerReplyExpansion = value;
            _replyAutoExpand.Enabled = value == Config.ReaderRepliesFocus;
            UpdateFocusedReplies(keepPosition: true);
            SchedulePreviewPrefetch();
        }
    }

    private void UpdateVisibleReplyExpansions(ReaderPostRows source, ReaderPreviewReservation.PostWindow window)
    {
        List<ArchivePostRow> visible = [];
        if (_readerReplyExpansion == Config.ReaderRepliesAlways)
        {
            for (int i = window.Start; i < window.End && visible.Count < ReaderAutomaticReplyLimit; i++)
            {
                if (source.MaterializedAt(i) is { } row && ArchivePosts.ContainerFromItem(row) != null
                    && _replyAutoExpand.CanOpenAutomatically(row)) visible.Add(row);
            }
        }
        foreach (ArchivePostRow row in _replyAutoExpand.UpdateVisible(visible))
            LoadExpandedReplies(row);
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
