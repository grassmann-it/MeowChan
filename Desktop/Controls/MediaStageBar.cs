using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal enum MediaStageSlot { Favorite, Rating, Rate, Post, CopyLink, OpenSource, Occurrences, More, Enlarge, View, Save }

/// <summary>The fixed-height media action row shared by the docked stages.</summary>
internal sealed class MediaStageBar : Panel
{
    internal const double Height40 = DockStageMetrics.BandHeight;
    internal const double Control = WorkspaceMetrics.InputHeight;
    internal const double Inset = WorkspaceMetrics.Space4;
    internal const double GroupGap = WorkspaceMetrics.Space12;
    private const int NavigationParts = 3;
    private static readonly MediaStageSlot[] Order = Enum.GetValues<MediaStageSlot>();
    private static readonly MediaStageSlot[] OverflowOrder =
        [MediaStageSlot.CopyLink, MediaStageSlot.OpenSource, MediaStageSlot.Occurrences, MediaStageSlot.Enlarge, MediaStageSlot.Rate, MediaStageSlot.Post];

    private readonly Dictionary<MediaStageSlot, Control> _slots = new();
    private readonly HashSet<MediaStageSlot> _overflow = new();
    private readonly string _part;
    private readonly bool _localDecisions;
    private Grid? _ratingGroup;
    private ToggleButton[] _stars = [];
    private Func<int?, Task>? _writeRating;
    private int? _rating, _hoverRating;
    private object? _ratingTarget;

    internal Button Previous { get; }
    internal Button Next { get; }
    internal TextBlock Position { get; } = new()
    {
        MaxLines = 1, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        Classes = { "media-post-small", "tnum", "media-stage-position" }
    };
    internal Action<int>? Step { get; set; }

    internal MediaStageBar(string name, string? partPrefix = null, bool localDecisions = true)
    {
        Name = name;
        _part = partPrefix ?? name;
        // The Booru caller currently uses the legacy constructor. Its stage represents provider posts.
        _localDecisions = localDecisions && name != "BooruMediaStageBar";
        Classes.Add("media-stage-bar");
        Height = Height40;
        ClipToBounds = true;
        Previous = NavButton(_part + "Previous", "chevron-left", -1);
        Next = NavButton(_part + "Next", "chevron-right", 1);
        Position.Name = _part + "Position";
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
        if (!_localDecisions && slot is (MediaStageSlot.Favorite or MediaStageSlot.Rating)) return;
        if (_slots.TryGetValue(slot, out Control? old))
        {
            if (ReferenceEquals(old, control)) return;
            Children.Remove(old);
            _slots.Remove(slot);
            _overflow.Remove(slot);
            old.Opacity = 1;
            old.IsHitTestVisible = true;
            if (old is Button oldButton) oldButton.IsTabStop = true;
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
            if (slot is MediaStageSlot.View or MediaStageSlot.Save)
            {
                button.Width = double.NaN;
                button.MinWidth = DockStageMetrics.StagePrimaryActionMinimumWidth;
                button.Padding = new Thickness(WorkspaceMetrics.Space8, 0);
                button.Classes.Remove("icon-only");
                button.Classes.Remove(WorkspaceIcons.SquareClass);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (slot == MediaStageSlot.Save)
                {
                    button.Classes.Remove("ghost");
                    button.Classes.Add("primary");
                }
            }
            else if (button.Content is IconLabel label) label.Label.IsVisible = false;
            if (slot == MediaStageSlot.Rate)
                button.Content = CommandBindings.NamedIcon("tag");
        }
        _slots[slot] = control;
        Children.Insert(NavigationParts + Order.TakeWhile(candidate => candidate != slot).Count(_slots.ContainsKey), control);
        InvalidateMeasure();
    }

    internal Control? this[MediaStageSlot slot] => _slots.TryGetValue(slot, out Control? control) ? control : null;
    internal Button? RateAndTag => this[MediaStageSlot.Rate] as Button;
    internal ToggleButton? Favorite => this[MediaStageSlot.Favorite] as ToggleButton;
    internal Button? Occurrences => this[MediaStageSlot.Occurrences] as Button;
    internal Button? More => this[MediaStageSlot.More] as Button;
    internal Button? Gallery => this[MediaStageSlot.Enlarge] as Button;

    /// <summary>The slots that are shown, in bar order (contract seam).</summary>
    internal IReadOnlyList<Control> VisibleControls()
    {
        List<Control> shown = [Previous, Position, Next];
        foreach (MediaStageSlot slot in Order)
            if (_slots.TryGetValue(slot, out Control? control) && control.IsVisible && !_overflow.Contains(slot))
            {
                if (slot == MediaStageSlot.Rating) shown.AddRange(_stars);
                else shown.Add(control);
            }
        return shown;
    }

    /// <summary>Shows the position and keeps its full text available to assistive technology.</summary>
    internal void SetPosition(int index, int count, string? description)
    {
        bool known = index > 0 && count > 0;
        Position.Text = known ? string.Format(Texts.Culture, "{0} / {1}", index, count) : string.Empty;
        Previous.IsEnabled = known && index > 1;
        Next.IsEnabled = known && index < count;
        string previous = CommandCatalog.Label("gallery.previous"), next = CommandCatalog.Label("gallery.next");
        ToolTip.SetTip(Previous, previous);
        AutomationProperties.SetName(Previous, previous);
        if (!known) description = null;
        ToolTip.SetTip(Next, next);
        AutomationProperties.SetName(Next, next);
        ToolTip.SetTip(Position, description);
        AutomationProperties.SetName(Position, description ?? Position.Text);
        InvalidateMeasure();
    }

    internal void EnableRating()
    {
        if (!_localDecisions || _ratingGroup != null) return;
        _ratingGroup = new Grid { ColumnDefinitions = new("*,*,*,*,*") };
        _stars = new ToggleButton[5];
        for (int i = 0; i < _stars.Length; i++)
        {
            int value = i + 1;
            ToggleButton star = new()
            {
                Name = _part + "Rating" + value,
                Classes = { "ghost", "icon-only", "dock-stage-star", WorkspaceIcons.SquareClass }
            };
            DockStageMetrics.SizeAction(star);
            star.Width = double.NaN;
            star.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(star, i);
            AutomationProperties.SetAutomationId(star, star.Name);
            object? pressedTarget = null;
            bool pointerPressed = false;
            star.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(star).Properties.IsLeftButtonPressed) return;
                pointerPressed = true;
                pressedTarget = _ratingTarget;
            }, RoutingStrategies.Tunnel);
            star.AddHandler(InputElement.KeyDownEvent, (_, _) => pointerPressed = false, RoutingStrategies.Tunnel);
            star.Click += (_, _) =>
            {
                bool current = !pointerPressed || Equals(pressedTarget, _ratingTarget);
                pointerPressed = false;
                DrawRating();
                if (current) RequestRating(_rating == value ? null : value);
            };
            TransientHover.Attach(star, over =>
            {
                if (over && _writeRating != null) _hoverRating = value;
                else if (_hoverRating == value) _hoverRating = null;
                DrawRating();
            });
            _stars[i] = star;
            _ratingGroup.Children.Add(star);
        }
        Attach(MediaStageSlot.Rating, _ratingGroup);
        _ratingGroup.KeyDown += (_, e) => { if (!e.Handled && RouteRatingKey(e)) e.Handled = true; };
        PresentRating(null, null);
    }

    private static string RatingCommand(int? value) => value is int stars ? "media.rating.set-" + stars : "media.rating.clear";

    internal void PresentRating(int? value, Func<int?, Task>? write, object? target = null, bool visible = true)
    {
        if (_ratingGroup == null) return;
        _ratingGroup.IsVisible = visible;
        _rating = value;
        if (!Equals(_ratingTarget, target) || write == null) _hoverRating = null;
        _ratingTarget = target;
        _writeRating = write;
        DrawRating();
    }

    private void DrawRating()
    {
        for (int i = 0; i < _stars.Length; i++)
        {
            ToggleButton star = _stars[i];
            int value = i + 1;
            bool filled = value <= (_hoverRating ?? _rating ?? 0);
            if (RatingStar.FilledOf(star.Content) != filled) star.Content = RatingStar.Create(filled);
            star.IsChecked = _rating == value;
            star.IsEnabled = _writeRating != null;
            string label = CommandCatalog.Label(RatingCommand(_rating == value ? null : value));
            AutomationProperties.SetName(star, label);
            ToolTip.SetTip(star, _writeRating == null ? null : Texts.T("media.stage.ratingHint"));
        }
    }

    internal bool RequestRating(int? value)
    {
        if (_writeRating is not { } write || _ratingGroup is not { IsEffectivelyVisible: true }) return false;
        OpenActions.Start(() => write(value), RatingCommand(value));
        return true;
    }

    internal bool RouteRatingKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return false;
        int focused = Array.FindIndex(_stars, star => star.IsFocused);
        if (focused == -1) return false;
        int target = e.Key switch
        {
            Key.Left => Math.Max(0, focused - 1),
            Key.Right => Math.Min(_stars.Length - 1, focused + 1),
            Key.Home => 0,
            _ => _stars.Length - 1
        };
        if (target != focused) _stars[target].Focus(NavigationMethod.Directional);
        return true;
    }

    internal bool IsOverflowed(MediaStageSlot slot) => _overflow.Contains(slot);
    internal Control ActionAnchor(MediaStageSlot slot, Control fallback) =>
        IsOverflowed(slot) && More is { } menu ? menu : fallback;

    internal List<Control> OverflowItems(Func<bool> current)
    {
        List<Control> items = [];
        foreach (MediaStageSlot slot in OverflowOrder)
        {
            if (!_overflow.Contains(slot) || this[slot] is not Button { IsVisible: true, IsEnabled: true } button) continue;
            string? command = slot switch
            {
                MediaStageSlot.Enlarge => "gallery.open",
                MediaStageSlot.Rate => "media.rating.edit",
                MediaStageSlot.Post => "media.post.toggle",
                _ => null
            };
            string icon = slot switch
            {
                MediaStageSlot.Enlarge => "maximize-2",
                MediaStageSlot.Rate => "tag",
                MediaStageSlot.Occurrences => "copy",
                MediaStageSlot.OpenSource => "globe",
                MediaStageSlot.CopyLink => "link",
                _ => "message-square"
            };
            string? label = slot == MediaStageSlot.Rate ? Texts.T("media.stage.tagsAndLabel") : AutomationProperties.GetName(button);
            MenuItem item = new()
            {
                Tag = "media.stage.overflow." + (command ?? slot.ToString()),
                Header = label ?? (command == null ? Texts.T("media.occurrences") : CommandCatalog.Label(command)),
                Icon = CommandBindings.NamedIcon(icon),
                InputGesture = command == null ? null : CommandBindings.Gesture(command)
            };
            item.Click += (_, _) =>
            {
                if (current() && button.IsEffectivelyEnabled && button.IsEffectivelyVisible && ReferenceEquals(this[slot], button))
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            items.Add(item);
        }
        return items;
    }

    internal ContextMenu PrependOverflow(ContextMenu menu, Func<bool> current) =>
        PrependMenuItems(menu, OverflowItems(current));

    internal static ContextMenu PrependMenuItems(ContextMenu menu, List<Control> items)
    {
        if (items.Count == 0) return menu;
        items.Add(new Separator());
        if (menu.ItemsSource != null)
            menu.ItemsSource = items.Cast<object>().Concat(menu.Items.Cast<object>()).ToArray();
        else
            for (int i = 0; i < items.Count; i++) menu.Items.Insert(i, items[i]);
        return menu;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (Control child in Children) child.Measure(new Size(double.PositiveInfinity, Control));
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : DesiredStageWidth;
        return new Size(Math.Max(0, width), Height40);
    }

    internal double DesiredStageWidth => 2 * Inset + NavigationWidth + PositionWidth()
        + Order.Where(IsOffered).Sum(slot => SlotWidth(slot, DockStageMetrics.StarHitWidth))
        + (Order.Any(slot => slot < MediaStageSlot.More && IsOffered(slot)) ? GroupGap : 0);

    private bool IsOffered(MediaStageSlot slot) => this[slot]?.IsVisible == true;
    private double PositionWidth() => Math.Max(DockStageMetrics.PositionWidth, Math.Ceiling(Position.DesiredSize.Width));
    private const double NavigationWidth = 2 * Control;
    private double LeftGroupGap(double gap) => Order.Any(slot => slot < MediaStageSlot.More && IsOffered(slot) && !_overflow.Contains(slot)) ? gap : 0;

    private double SlotWidth(MediaStageSlot slot, double starWidth) => slot switch
    {
        MediaStageSlot.Rating => _stars.Length * starWidth,
        MediaStageSlot.View or MediaStageSlot.Save => Math.Max(DockStageMetrics.StagePrimaryActionMinimumWidth,
            Math.Max(this[MediaStageSlot.View]?.DesiredSize.Width ?? 0, this[MediaStageSlot.Save]?.DesiredSize.Width ?? 0)),
        _ => Control
    };

    protected override Size ArrangeOverride(Size finalSize)
    {
        _overflow.Clear();
        double width = Math.Max(0, finalSize.Width - 2 * Inset);
        double top = (finalSize.Height - Control) / 2;
        double positionWidth = PositionWidth();
        double starWidth = finalSize.Width < DockStageMetrics.CompactStageWidth ? WorkspaceMetrics.IconNormal : DockStageMetrics.StarHitWidth;
        double actions = Order.Where(IsOffered).Sum(slot => SlotWidth(slot, starWidth));
        double gap = GroupGap;
        const double minGap = WorkspaceMetrics.Space4;
        if (NavigationWidth + positionWidth + actions + LeftGroupGap(gap) > width) gap = minGap;
        foreach (MediaStageSlot slot in OverflowOrder)
        {
            if (!IsOffered(slot)) continue;
            bool compactOccurrences = slot == MediaStageSlot.Occurrences && finalSize.Width < DockStageMetrics.StageFullActionsWidth
                && (IsOffered(MediaStageSlot.Rating) && IsOffered(MediaStageSlot.Rate) && IsOffered(MediaStageSlot.Enlarge)
                    || IsOffered(MediaStageSlot.View) && IsOffered(MediaStageSlot.Save));
            if (NavigationWidth + positionWidth + actions + LeftGroupGap(gap) <= width && !compactOccurrences) break;
            _overflow.Add(slot);
            actions -= SlotWidth(slot, starWidth);
        }
        positionWidth = Math.Min(positionWidth, Math.Max(0, width - NavigationWidth - actions - LeftGroupGap(gap)));
        double x = Inset;
        Previous.Arrange(new Rect(x, top, Control, Control));
        x += Control;
        Position.Arrange(new Rect(x, top, positionWidth, Control));
        x += positionWidth;
        Next.Arrange(new Rect(x, top, Control, Control));
        x += Control + LeftGroupGap(gap);
        double right = finalSize.Width - Inset - Order.Where(slot => slot >= MediaStageSlot.More
            && IsOffered(slot) && !_overflow.Contains(slot)).Sum(slot => SlotWidth(slot, starWidth));
        foreach (MediaStageSlot slot in Order)
        {
            if (this[slot] is not { } control) continue;
            bool shown = IsOffered(slot) && !_overflow.Contains(slot);
            control.Opacity = shown ? 1 : 0;
            control.IsHitTestVisible = shown;
            if (control is Button button) button.IsTabStop = shown;
            if (!shown) { control.Arrange(default); continue; }
            double length = SlotWidth(slot, starWidth);
            if (slot < MediaStageSlot.More)
            {
                control.Arrange(new Rect(x, top, length, Control));
                x += length;
            }
            else
            {
                control.Arrange(new Rect(right, top, length, Control));
                right += length;
            }
        }
        return finalSize;
    }

    internal static void LabelTags(Button button, string keyContext)
    {
        string label = Texts.T("media.stage.tagsAndLabel");
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay("media.rating.edit", keyContext);
        AutomationProperties.SetName(button, label);
        string tip = shortcut == null ? label : label + " (" + shortcut + ")";
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
        if (!button.Classes.Contains("dock-stage-button")) return;
        if (MenuIcons.KeyOf(button.Content as Control) != "tag") button.Content = CommandBindings.NamedIcon("tag");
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
        void Localize()
        {
            string label = Texts.T("media.stage.moreActions");
            ToolTip.SetTip(more, label);
            AutomationProperties.SetName(more, label);
        }
        Localize();
        CommandBindings.ObservePresentation(more, Localize);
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
