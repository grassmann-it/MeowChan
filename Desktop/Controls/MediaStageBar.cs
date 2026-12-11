using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The slots of the stage bar, in their fixed order (workplace design 2.4).</summary>
internal enum MediaStageSlot { Rate, Favorite, Post, Occurrences, More, Enlarge }

/// <summary>
/// The one bar under every stage (Downloads › Posts, Downloads › Media, Media, Reader, Tagging, Booru, dialogs):
/// ‹ position › · 12 · ★ ♡ 💬 ⧉ · free space · … ⤢. 40 high, inset 0 4, every control 32 × 32. A slot a stage does not
/// offer stays empty; nothing moves into another slot. Below 300 DIP the ⧉ slot steps back (the stage menu still has it).
/// </summary>
internal sealed class MediaStageBar : Panel
{
    internal const double Height40 = DockStageMetrics.BandHeight;
    internal const double Control = WorkspaceMetrics.InputHeight;
    internal const double Inset = WorkspaceMetrics.Space4;
    internal const double GroupGap = WorkspaceMetrics.Space12;
    private const int NavigationParts = 3;
    private const int LeftActionSlots = 4;
    internal static readonly MediaStageSlot[] Order =
        [MediaStageSlot.Rate, MediaStageSlot.Favorite, MediaStageSlot.Post, MediaStageSlot.Occurrences, MediaStageSlot.More, MediaStageSlot.Enlarge];

    private readonly Dictionary<MediaStageSlot, Control> _slots = new();
    private bool _narrow;

    internal Button Previous { get; }
    internal Button Next { get; }
    internal TextBlock Position { get; } = new()
    {
        MaxLines = 1, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Classes = { "media-post-small", "tnum", "media-stage-position" }
    };
    internal Action<int>? Step { get; set; }
    internal bool NavigationOnly { get; init; }
    private bool _compactNavigation;
    private double NavigationWidth => _compactNavigation ? 22 : Control;
    internal bool CompactNavigation
    {
        set
        {
            if (_compactNavigation == value) return;
            _compactNavigation = value;
            Previous.Width = Next.Width = NavigationWidth;
            Position.MinWidth = value ? 42 : DockStageMetrics.PositionWidth;
            InvalidateMeasure();
        }
    }

    internal MediaStageBar(string name, string? partPrefix = null)
    {
        Name = name;
        string part = partPrefix ?? name;
        Classes.Add("media-stage-bar");
        Height = Height40;
        ClipToBounds = true;
        Previous = NavButton(part + "Previous", "chevron-left", -1);
        Next = NavButton(part + "Next", "chevron-right", 1);
        Position.Name = part + "Position";
        Position.MinWidth = DockStageMetrics.PositionWidth;
        AutomationProperties.SetAutomationId(this, name);
        AutomationProperties.SetAutomationId(Position, Position.Name);
        Children.AddRange([Previous, Position, Next]);
        SetPosition(0, 0, null);
    }

    private Button NavButton(string name, string icon, int delta)
    {
        Button button = new()
        {
            Name = name, Classes = { "ghost", "icon-only", "dock-stage-button", "dock-stage-navigation", WorkspaceIcons.SquareClass },
            Content = CommandBindings.NamedIcon(icon)
        };
        DockStageMetrics.SizeAction(button);
        AutomationProperties.SetAutomationId(button, name);
        button.Click += (_, _) => Step?.Invoke(delta);
        return button;
    }

    /// <summary>Puts a control into its slot (or empties the slot with null). The control gets the stage size and style.</summary>
    internal void Attach(MediaStageSlot slot, Control? control)
    {
        if (_slots.TryGetValue(slot, out Control? old))
        {
            if (ReferenceEquals(old, control)) return;
            Children.Remove(old);
            _slots.Remove(slot);
        }
        if (control == null) { InvalidateMeasure(); return; }
        (control.Parent as Panel)?.Children.Remove(control);
        if (control is Button button)
        {
            DockStageMetrics.SizeAction(button);
            button.Classes.Remove("media-header-action");
            button.Classes.Remove("panel-action");
            if (!button.Classes.Contains("ghost")) button.Classes.Add("ghost");
            if (!button.Classes.Contains("dock-stage-button")) button.Classes.Add("dock-stage-button");
            if (button.Content is IconLabel label) label.Label.IsVisible = false;
        }
        _slots[slot] = control;
        Children.Insert(NavigationParts + Order.TakeWhile(candidate => candidate != slot).Count(_slots.ContainsKey), control);
        InvalidateMeasure();
    }

    internal Control? this[MediaStageSlot slot] => _slots.TryGetValue(slot, out Control? control) ? control : null;
    internal Button? RateAndTag => this[MediaStageSlot.Rate] as Button;
    internal ToggleButton? Favorite => this[MediaStageSlot.Favorite] as ToggleButton;
    internal ToggleButton? PostToggle => this[MediaStageSlot.Post] as ToggleButton;
    internal Button? Occurrences => this[MediaStageSlot.Occurrences] as Button;
    internal Button? More => this[MediaStageSlot.More] as Button;
    internal Button? Gallery => this[MediaStageSlot.Enlarge] as Button;

    /// <summary>The slots that are shown, in bar order (contract seam).</summary>
    internal IReadOnlyList<Control> VisibleControls()
    {
        List<Control> shown = [Previous, Position, Next];
        foreach (MediaStageSlot slot in Order)
            if (_slots.TryGetValue(slot, out Control? control) && control.IsVisible && control.IsHitTestVisible
                && !(slot == MediaStageSlot.Occurrences && _narrow))
                shown.Add(control);
        return shown;
    }

    /// <summary>"6 / 29": always complete, the slot grows with the digits (never "No. 12…").</summary>
    internal void SetPosition(int index, int count, string? description)
    {
        bool known = index > 0 && count > 0;
        Position.Text = known ? string.Format(Texts.Culture, "{0} / {1}", index, count) : string.Empty;
        Previous.IsEnabled = known && index > 1;
        Next.IsEnabled = known && index < count;
        string previous = CommandCatalog.Label("gallery.previous"), next = CommandCatalog.Label("gallery.next");
        ToolTip.SetTip(Previous, previous);
        AutomationProperties.SetName(Previous, previous);
        ToolTip.SetTip(Next, next);
        AutomationProperties.SetName(Next, next);
        ToolTip.SetTip(Position, description);
        AutomationProperties.SetName(Position, description ?? Position.Text);
        InvalidateMeasure();
    }

    internal bool IsNarrow => _narrow;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (Control child in Children) child.Measure(new Size(double.PositiveInfinity, Control));
        double width = NavigationOnly ? 2 * Inset + 2 * NavigationWidth + PositionWidth()
            : double.IsFinite(availableSize.Width) ? availableSize.Width : DesiredStageWidth;
        return new Size(Math.Max(0, width), Height40);
    }

    internal double DesiredStageWidth
    {
        get
        {
            int leftSlots = Array.FindLastIndex(Order, LeftActionSlots - 1, LeftActionSlots, _slots.ContainsKey) + 1;
            return 2 * Inset + (4 + leftSlots) * Control + PositionWidth() + (leftSlots > 0 ? GroupGap : 0);
        }
    }

    private double PositionWidth() => Math.Max(Position.MinWidth, Math.Ceiling(Position.DesiredSize.Width));

    internal double ActionGap(double width) => Math.Clamp(width - 2 * Inset - (2 + Order.Length) * Control - PositionWidth(),
        WorkspaceMetrics.Space4, GroupGap);

    protected override Size ArrangeOverride(Size finalSize)
    {
        _narrow = finalSize.Width < DockStageMetrics.OccurrenceOverflowWidth;
        double top = (finalSize.Height - Control) / 2;
        double x = Inset;
        Previous.Arrange(new Rect(x, top, NavigationWidth, Control));
        x += NavigationWidth;
        double positionWidth = PositionWidth();
        Position.Arrange(new Rect(x, top, positionWidth, Control));
        x += positionWidth;
        Next.Arrange(new Rect(x, top, NavigationWidth, Control));
        x += NavigationWidth + ActionGap(finalSize.Width);
        double right = finalSize.Width - Inset - 2 * Control;
        for (int index = 0; index < Order.Length; index++)
        {
            MediaStageSlot slot = Order[index];
            if (!_slots.TryGetValue(slot, out Control? control)) continue;
            bool leftAction = index < LeftActionSlots;
            double left = leftAction ? x + index * Control : right + (index - LeftActionSlots) * Control;
            bool fits = control.IsVisible && (!leftAction || left + Control <= right)
                && !(slot == MediaStageSlot.Occurrences && _narrow);
            control.Opacity = fits ? 1 : 0;
            control.IsHitTestVisible = fits;
            if (control is Button button) button.IsTabStop = fits;
            control.Arrange(fits ? new Rect(left, top, Control, Control) : default);
        }
        return finalSize;
    }

    /// <summary>A plain 32 DIP stage action with an icon and its command label.</summary>
    internal static Button Action(string name, string icon, string? labelId, Action click)
    {
        Button button = new() { Name = name, Classes = { "ghost", "icon-only", "dock-stage-button", WorkspaceIcons.SquareClass },
            Content = CommandBindings.NamedIcon(icon) };
        DockStageMetrics.SizeAction(button);
        AutomationProperties.SetAutomationId(button, name);
        if (labelId != null)
        {
            ToolTip.SetTip(button, CommandCatalog.Label(labelId));
            AutomationProperties.SetName(button, CommandCatalog.Label(labelId));
        }
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The "…" slot: opens the stage's media menu, the same menu as a right click on the picture.</summary>
    internal static Button MoreButton(string name, Func<Control, ContextMenu?> build)
    {
        Button more = Action(name, "more-horizontal", null, () => { });
        string label = Texts.T("detail.moreActions");
        ToolTip.SetTip(more, label);
        AutomationProperties.SetName(more, label);
        more.Click += (_, e) =>
        {
            e.Handled = true;
            if (more.ContextMenu is { IsOpen: true } open) { open.Close(); return; }
            if (build(more) is not { } menu) return;
            menu.Placement = PlacementMode.TopEdgeAlignedRight;
            more.ContextMenu = menu;
            menu.Open(more);
        };
        return more;
    }
}
