using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Interfaces;

namespace MeowChan.Desktop;

/// <summary>Tracks the reply expansion owned by the current reader selection and the reader's choices for the open thread.</summary>
internal sealed class ReplyAutoExpandPolicy
{
    private ResourceId? _thread;
    private readonly Dictionary<string, bool> _manualChoices = new(StringComparer.Ordinal);

    private readonly HashSet<ArchivePostRow> _visibleAutomatic = [];
    internal bool Enabled { get; set; }

    internal bool CanOpenAutomatically(ArchivePostRow row) =>
        _thread != null && !row.IsStub && !row.SuppressReplyToggle && row.HasBacklinks && !_manualChoices.ContainsKey(row.Id)
        && (!row.RepliesExpanded || _visibleAutomatic.Contains(row));

    internal ArchivePostRow[] UpdateVisible(IReadOnlyCollection<ArchivePostRow> visible)
    {
        foreach (ArchivePostRow row in _visibleAutomatic.Where(row => !visible.Contains(row)).ToArray())
        {
            _visibleAutomatic.Remove(row);
            row.RepliesExpanded = false;
            row.ReleaseAutomaticReplies();
        }
        foreach (ArchivePostRow row in visible)
            if (_visibleAutomatic.Add(row)) row.RepliesExpanded = true;
        return visible.ToArray();
    }
    internal ArchivePostRow? AutomaticallyOpened { get; private set; }

    internal void SwitchThread(ResourceId? thread)
    {
        if (_thread == thread) return;
        Focus(null);
        _manualChoices.Clear();
        _thread = thread;
    }

    internal void Focus(ArchivePostRow? row)
    {
        ArchivePostRow? automatic = Enabled && _thread != null
            && row is { IsStub: false, SuppressReplyToggle: false, HasBacklinks: true }
            && !_manualChoices.ContainsKey(row.Id)
            && (!row.RepliesExpanded || ReferenceEquals(row, AutomaticallyOpened))
            ? row : null;
        if (ReferenceEquals(AutomaticallyOpened, automatic)) return;
        ArchivePostRow? previous = AutomaticallyOpened;
        AutomaticallyOpened = automatic;
        if (previous != null) previous.RepliesExpanded = false;
        if (automatic != null) automatic.RepliesExpanded = true;
    }

    internal void RememberChoice(ArchivePostRow row, bool open)
    {
        _visibleAutomatic.Remove(row);
        if (ReferenceEquals(AutomaticallyOpened, row)) AutomaticallyOpened = null;
        if (_thread != null) _manualChoices[row.Id] = open;
        row.RepliesExpanded = open;
    }

    internal KeyValuePair<string, bool>[] CaptureManualChoices() => _manualChoices.ToArray();

    internal void RestoreManualChoices(IEnumerable<KeyValuePair<string, bool>> choices)
    {
        _manualChoices.Clear();
        foreach ((string id, bool open) in choices) _manualChoices[id] = open;
    }

    internal void RestoreChoice(ArchivePostRow row)
    {
        if (_manualChoices.TryGetValue(row.Id, out bool open)) row.RepliesExpanded = open;
    }
}
