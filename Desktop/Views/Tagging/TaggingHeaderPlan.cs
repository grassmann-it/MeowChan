using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop;

internal enum TaggingHeaderKind { A, B, C, Wrapped }
internal enum TaggingHeaderGroup { Walk, AddAndHelp, Stamp, Filters, Queue, Selection, End, More }
internal enum TaggingStampTier { Count, Label, Preview }

internal readonly record struct TaggingHeaderWidths(double Icon, double Text);
internal readonly record struct TaggingHeaderAction(TaggingHeaderWidths Widths, ToolbarItemLabel Label, bool MenuOnly, bool Pinned, int Priority, bool Core = false);
internal sealed record TaggingHeaderMetrics(double Start, double Counter, double WalkGap, bool Progress, TaggingHeaderWidths AddAndHelp,
    TaggingHeaderWidths Stamp, double StampPreview, TaggingHeaderWidths Filters, TaggingHeaderWidths End,
    double SelectionEnd, double More, TaggingHeaderAction[] Queue, TaggingHeaderAction[] Selection, bool HasSelection, bool HasSelectionMenu);

internal readonly record struct TaggingHeaderProjection(bool AddLabel, TaggingStampTier StampTier, bool ViewLabels,
    int QueueInline, int QueueLabels, int SelectionInline, int SelectionLabels, int QueueMenu, int SelectionMenu, uint GroupOrder);

internal sealed record TaggingHeaderPlan(TaggingHeaderKind Kind, bool AddLabel, TaggingStampTier StampTier, bool ViewLabels,
    int QueueInline, int QueueLabels, int SelectionInline, int SelectionLabels, int QueueMenu, int SelectionMenu,
    double Track, TaggingHeaderPlan.TaggingHeaderPlacement[] Placements)
{
    internal readonly record struct TaggingHeaderPlacement(TaggingHeaderGroup Group, int Row, double Left, double Width);

    internal TaggingHeaderProjection Projection => new(AddLabel, StampTier, ViewLabels,
        QueueInline, QueueLabels, SelectionInline, SelectionLabels, QueueMenu, SelectionMenu, GroupOrderKey());

    private uint GroupOrderKey()
    {
        uint order = 0;
        foreach (TaggingHeaderPlacement slot in Placements) order = (order << 4) | ((uint)slot.Group + 1);
        return order;
    }

    internal static TaggingHeaderPlan Resolve(TaggingHeaderMetrics sizes, double width, TaggingHeaderPlan? previous)
    {
        Planner planner = new(sizes, width, previous);
        return planner.Resolve();
    }

    private sealed class Planner(TaggingHeaderMetrics sizes, double width, TaggingHeaderPlan? previous)
    {
        private const double Gap = WorkspaceMetrics.Space16;
        private const double ItemGap = WorkspaceMetrics.Space8;
        private TaggingHeaderKind _kind;
        private bool _addLabel, _viewLabels;
        private TaggingStampTier _stampTier;
        private int _queueInline, _queueLabels, _selectionInline, _selectionLabels;
        private double _track, _filters;
        private bool _restoring;
        private TaggingHeaderGroup[][] _rows = [];
        private readonly int _queue = Offered(sizes.Queue);
        private readonly int _selection = Offered(sizes.Selection);

        internal TaggingHeaderPlan Resolve()
        {
            for (_kind = TaggingHeaderKind.A; _kind < TaggingHeaderKind.Wrapped; _kind++)
            {
                _restoring = previous?.Kind == _kind;
                _track = sizes.Progress ? TaggingHeaderSettings.ProgressTrackMin : 0;
                _filters = sizes.Filters.Icon;
                _addLabel = _kind == TaggingHeaderKind.A;
                _stampTier = _kind == TaggingHeaderKind.A ? TaggingStampTier.Label : TaggingStampTier.Count;
                _rows = Rows();
                double reserve = previous != null && previous.Kind > _kind ? TaggingHeaderSettings.RestoreReserve : 0;
                if (_kind == TaggingHeaderKind.C && sizes.Progress && !Fits(0))
                    _track = TaggingHeaderSettings.ProgressTrackFloor;
                if (Fits(reserve)) break;
            }
            if (_kind == TaggingHeaderKind.Wrapped)
            {
                _restoring = previous?.Kind == _kind;
                _track = sizes.Progress ? TaggingHeaderSettings.ProgressTrackFloor : 0;
                _addLabel = false;
                _stampTier = TaggingStampTier.Count;
                _rows = Rows();
            }
            else
            {
                if (_kind != TaggingHeaderKind.A)
                {
                    _stampTier = TaggingStampTier.Label;
                    if (!FitsGroup(TaggingHeaderGroup.Stamp, LabelReserve(previous != null && previous.StampTier >= TaggingStampTier.Label)))
                        _stampTier = TaggingStampTier.Count;
                    _addLabel = true;
                    if (!FitsGroup(TaggingHeaderGroup.AddAndHelp, LabelReserve(previous?.AddLabel == true))) _addLabel = false;
                }
                if (sizes.HasSelection) FillActions(selection: true);
                if (!sizes.HasSelection || _kind == TaggingHeaderKind.A) FillActions(selection: false);

                // Once the queue actions fit, give a full-length track priority over the optional view labels.
                if (_kind == TaggingHeaderKind.A && sizes.Progress && _queueInline == Inlineable(sizes.Queue)
                    && _queueLabels == Labelable(sizes.Queue, _queueInline)
                    && Spare(_rows[0]) >= TaggingHeaderSettings.ProgressTrackMax - _track)
                    _track = TaggingHeaderSettings.ProgressTrackMax;

                // Reserve the mix of actions that needs more room, so switching selection leaves the fields in place.
                _filters = Math.Clamp(_filters + Math.Max(0, FilterSpare()), sizes.Filters.Icon,
                    Math.Max(sizes.Filters.Icon, sizes.Filters.Text));
                _viewLabels = true;
                if (!FitsGroup(TaggingHeaderGroup.End, LabelReserve(previous?.ViewLabels == true))) _viewLabels = false;
                TaggingStampTier oldTier = _stampTier;
                if (sizes.StampPreview > sizes.Stamp.Text && oldTier == TaggingStampTier.Label)
                {
                    _stampTier = TaggingStampTier.Preview;
                    if (!FitsGroup(TaggingHeaderGroup.Stamp, LabelReserve(previous?.StampTier == TaggingStampTier.Preview))) _stampTier = oldTier;
                }
                if (sizes.Progress)
                    _track += Math.Clamp(Spare(_rows[0]), 0, TaggingHeaderSettings.ProgressTrackMax - _track);
            }

            var placements = new List<TaggingHeaderPlacement>();
            int line = 0;
            foreach (TaggingHeaderGroup[] row in _rows)
            {
                double x = 0;
                TaggingHeaderGroup? last = null;
                foreach (TaggingHeaderGroup group in row)
                {
                    double size = Math.Min(width, Width(group));
                    if (size == 0) continue;
                    x += GapBefore(last, group);
                    if (double.IsFinite(width))
                    {
                        if (group == TaggingHeaderGroup.End) x = width - size;
                        if (group == TaggingHeaderGroup.Selection)
                        {
                            double more = row.Contains(TaggingHeaderGroup.More) ? Width(TaggingHeaderGroup.More) : 0;
                            size = Math.Max(size, width - x - (more > 0 ? GapBefore(group, TaggingHeaderGroup.More) + more : 0));
                        }
                    }
                    placements.Add(new(group, line, x, size));
                    x += size;
                    last = group;
                }
                line++;
            }
            return new(_kind, _addLabel, _stampTier, _viewLabels, _queueInline, _queueLabels, _selectionInline,
                _selectionLabels, _queue & ~_queueInline, _selection & ~_selectionInline, _track, placements.ToArray());
        }

        private void FillActions(bool selection)
        {
            TaggingHeaderAction[] actions = selection ? sizes.Selection : sizes.Queue;
            int[] ordered = Enumerable.Range(0, actions.Length)
                .Where(i => !actions[i].MenuOnly && actions[i].Widths.Icon > 0)
                .OrderBy(i => !selection && !actions[i].Pinned).ThenBy(i => actions[i].Priority).ToArray();
            TaggingHeaderGroup group = selection ? TaggingHeaderGroup.Selection : TaggingHeaderGroup.Queue;
            ref int inline = ref (selection ? ref _selectionInline : ref _queueInline);
            ref int labels = ref (selection ? ref _selectionLabels : ref _queueLabels);
            int previousInline = (selection ? previous?.SelectionInline : previous?.QueueInline) ?? 0;
            int previousLabels = (selection ? previous?.SelectionLabels : previous?.QueueLabels) ?? 0;
            foreach (int i in ordered)
            {
                int bit = 1 << i;
                bool textRequired = actions[i].Label == ToolbarItemLabel.Text;
                inline |= bit;
                if (textRequired) labels |= bit;
                double reserve = _restoring && (previousInline & bit) == 0 ? TaggingHeaderSettings.RestoreReserve : 0;
                if (!FitsGroup(group, reserve)) { inline &= ~bit; labels &= ~bit; return; }
                // The queue's core action gets its label before optional actions get slots.
                if (actions[i].Core && !TryLabel(group, actions[i], bit, inline, ref labels, previousLabels)) return;
            }
            foreach (int i in ordered)
                if (!TryLabel(group, actions[i], 1 << i, inline, ref labels, previousLabels)) return;
        }

        private bool TryLabel(TaggingHeaderGroup group, TaggingHeaderAction action, int bit, int inline, ref int labels, int previousLabels)
        {
            if ((inline & bit) == 0 || (labels & bit) != 0 || action.Label == ToolbarItemLabel.Icon) return true;
            labels |= bit;
            if (FitsGroup(group, LabelReserve((previousLabels & bit) != 0))) return true;
            labels &= ~bit;
            return false;
        }

        private double LabelReserve(bool alreadyShown) => _restoring && !alreadyShown ? TaggingHeaderSettings.LabelRestoreReserve : 0;
        private bool Fits(double reserve) => _rows.All(row => Spare(row) >= reserve);
        private bool FitsGroup(TaggingHeaderGroup group, double reserve) => Spare(_rows.Single(row => row.Contains(group))) >= reserve;

        private double FilterSpare()
        {
            TaggingHeaderGroup[] filterRow = _rows.Single(row => row.Contains(TaggingHeaderGroup.Filters));
            double spare = Spare(filterRow);
            int maxQueueInline = Inlineable(sizes.Queue), maxQueueLabels = Labelable(sizes.Queue, maxQueueInline);
            double fullQueue = ActionWidth(sizes.Queue, maxQueueInline, maxQueueLabels);
            double fullQueueMore = (_queue & ~maxQueueInline) != 0 ? sizes.More : 0;
            if (_kind == TaggingHeaderKind.A)
            {
                TaggingHeaderGroup[] queueRow = [TaggingHeaderGroup.Walk, TaggingHeaderGroup.AddAndHelp, TaggingHeaderGroup.Stamp,
                    TaggingHeaderGroup.Filters, TaggingHeaderGroup.Queue, TaggingHeaderGroup.More, TaggingHeaderGroup.End];
                return Math.Min(spare, width - RowWidth(queueRow, group => group switch
                {
                    TaggingHeaderGroup.Queue => fullQueue,
                    TaggingHeaderGroup.More => fullQueueMore,
                    _ => Width(group),
                }));
            }

            TaggingHeaderGroup[] prefix = _kind == TaggingHeaderKind.C ? [TaggingHeaderGroup.Stamp] : [];
            TaggingHeaderGroup[] fullQueueRow = [..prefix, TaggingHeaderGroup.Filters, TaggingHeaderGroup.Queue, TaggingHeaderGroup.More];
            spare = Math.Min(spare, width - RowWidth(fullQueueRow, group => group switch
            {
                TaggingHeaderGroup.Queue => fullQueue,
                TaggingHeaderGroup.More => fullQueueMore,
                _ => Width(group),
            }));
            if (sizes.Selection.Length > 0 || sizes.SelectionEnd > 0)
            {
                int maxSelectionInline = Inlineable(sizes.Selection), maxSelectionLabels = Labelable(sizes.Selection, maxSelectionInline);
                double fullSelection = sizes.SelectionEnd + ActionWidth(sizes.Selection, maxSelectionInline, maxSelectionLabels)
                    + (maxSelectionInline != 0 ? ItemGap : 0);
                TaggingHeaderGroup[] fullSelectionRow = [..prefix, TaggingHeaderGroup.Filters, TaggingHeaderGroup.Selection, TaggingHeaderGroup.More];
                spare = Math.Min(spare, width - RowWidth(fullSelectionRow, group => group switch
                {
                    TaggingHeaderGroup.Selection => fullSelection,
                    TaggingHeaderGroup.More => sizes.More,
                    _ => Width(group),
                }));
            }
            return spare;
        }

        private double Spare(TaggingHeaderGroup[] row)
        {
            double used = RowWidth(row, Width);
            // With selection the shared menu moves down. Keep the same top-row budget for the queue and walk.
            if (_kind == TaggingHeaderKind.A && sizes.HasSelection && row.Contains(TaggingHeaderGroup.Queue) && (_queue & ~_queueInline) != 0)
                used += sizes.More + GapBefore(Width(TaggingHeaderGroup.Queue) > 0 ? TaggingHeaderGroup.Queue : TaggingHeaderGroup.Filters, TaggingHeaderGroup.More);
            return width - used;
        }

        private static double RowWidth(TaggingHeaderGroup[] row, Func<TaggingHeaderGroup, double> widthOf)
        {
            double used = 0;
            TaggingHeaderGroup? last = null;
            foreach (TaggingHeaderGroup group in row)
            {
                double size = widthOf(group);
                if (size == 0) continue;
                used += GapBefore(last, group) + size;
                last = group;
            }
            return used;
        }

        private TaggingHeaderGroup[][] Rows()
        {
            const TaggingHeaderGroup walk = TaggingHeaderGroup.Walk, add = TaggingHeaderGroup.AddAndHelp,
                stamp = TaggingHeaderGroup.Stamp, filters = TaggingHeaderGroup.Filters, queue = TaggingHeaderGroup.Queue,
                selection = TaggingHeaderGroup.Selection, end = TaggingHeaderGroup.End, more = TaggingHeaderGroup.More;
            TaggingHeaderGroup[] actions = sizes.HasSelection ? [selection, more] : [queue, more];
            return _kind switch
            {
                TaggingHeaderKind.A when sizes.HasSelection => [[walk, add, stamp, filters, queue, end], [selection, more]],
                TaggingHeaderKind.A => [[walk, add, stamp, filters, queue, more, end]],
                TaggingHeaderKind.B => [[walk, add, stamp, end], [filters, ..actions]],
                TaggingHeaderKind.C => [[walk, add, end], [stamp, filters, ..actions]],
                _ => Wrap([walk, add, stamp, filters, ..actions]),
            };
        }

        private TaggingHeaderGroup[][] Wrap(TaggingHeaderGroup[] groups)
        {
            var rows = new List<TaggingHeaderGroup[]>();
            var current = new List<TaggingHeaderGroup>();
            TaggingHeaderGroup end = TaggingHeaderGroup.End;
            bool first = true;
            foreach (TaggingHeaderGroup group in groups.Where(group => Width(group) > 0))
            {
                if (Spare(first ? [..current, group, end] : [..current, group]) < 0 && (current.Count > 0 || first))
                {
                    rows.Add(first ? [..current, end] : current.ToArray());
                    current.Clear();
                    first = false;
                }
                current.Add(group);
            }
            if (first) current.Add(end);
            if (current.Count > 0) rows.Add(current.ToArray());
            return rows.ToArray();
        }

        private double Width(TaggingHeaderGroup group) => group switch
        {
            TaggingHeaderGroup.Walk => sizes.Start + (sizes.Progress ? sizes.WalkGap + sizes.Counter + _track : 0),
            TaggingHeaderGroup.AddAndHelp => _addLabel ? sizes.AddAndHelp.Text : sizes.AddAndHelp.Icon,
            TaggingHeaderGroup.Stamp => _stampTier switch
            {
                TaggingStampTier.Preview => sizes.StampPreview,
                TaggingStampTier.Label => sizes.Stamp.Text,
                _ => sizes.Stamp.Icon,
            },
            TaggingHeaderGroup.Filters => _filters,
            TaggingHeaderGroup.Queue => ActionWidth(sizes.Queue, _queueInline, _queueLabels),
            TaggingHeaderGroup.Selection => sizes.HasSelection ? sizes.SelectionEnd + ActionWidth(sizes.Selection, _selectionInline, _selectionLabels)
                + (_selectionInline != 0 ? ItemGap : 0) : 0,
            TaggingHeaderGroup.End => _viewLabels ? sizes.End.Text : sizes.End.Icon,
            TaggingHeaderGroup.More => sizes.HasSelectionMenu || (_queue & ~_queueInline) != 0 ? sizes.More : 0,
            _ => throw new ArgumentOutOfRangeException(nameof(group)),
        };

        private static double GapBefore(TaggingHeaderGroup? last, TaggingHeaderGroup next) => last switch
        {
            null => 0,
            TaggingHeaderGroup.Queue or TaggingHeaderGroup.Selection when next == TaggingHeaderGroup.More => ItemGap,
            _ => Gap,
        };

        private static int Offered(TaggingHeaderAction[] actions) => Enumerable.Range(0, actions.Length)
            .Where(i => actions[i].Widths.Icon > 0).Aggregate(0, (mask, i) => mask | 1 << i);

        private static int Inlineable(TaggingHeaderAction[] actions) => Enumerable.Range(0, actions.Length)
            .Where(i => !actions[i].MenuOnly && actions[i].Widths.Icon > 0).Aggregate(0, (mask, i) => mask | 1 << i);

        private static int Labelable(TaggingHeaderAction[] actions, int inline) => Enumerable.Range(0, actions.Length)
            .Where(i => (inline & 1 << i) != 0 && actions[i].Label != ToolbarItemLabel.Icon).Aggregate(0, (mask, i) => mask | 1 << i);

        private static double ActionWidth(TaggingHeaderAction[] actions, int inline, int labels)
        {
            double total = 0;
            for (int i = 0; i < actions.Length; i++)
            {
                int bit = 1 << i;
                if ((inline & bit) == 0) continue;
                if (total > 0) total += ItemGap;
                total += (labels & bit) != 0 ? actions[i].Widths.Text : actions[i].Widths.Icon;
            }
            return total;
        }
    }
}
