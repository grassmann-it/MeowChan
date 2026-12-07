using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.Desktop;

public enum ToolBarPanelSlot { Left = -1, None = 0, Right = 1 }

/// <summary>
/// Toolbar with measured overflow, fixed panel slots and keyboard focus repair.
/// Reparents the original controls: commands, disabled reasons and live gestures have
/// exactly one presentation. No command routing or shortcut resolution lives here.
/// </summary>
public sealed partial class ActionToolBar : ToolBar, Controls.IPageHeaderOverflowActions
{
    protected override Type StyleKeyOverride => typeof(ToolBar);
    internal Panel? OverflowHost;
    internal ToggleButton? More;
    private Popup? _popup;
    private Control? _lastOverflowFocus;
    private int _focusRepairRevision;
    private int _overflowCount;
    internal int OverflowCount => _overflowCount;
    private Control[] _generatedItems = Array.Empty<Control>();
    internal ActionToolBarPanel? DirectHost;
    /// <summary>Detached parking panel for <see cref="OmittedProperty"/> items: neither in the bar nor in its overflow.</summary>
    internal readonly Panel OmittedHost = new() { IsVisible = false };

    /// <summary>
    /// Work view "K" (WorkViewPresenter): the item is left out of both the bar and its "More" popup because a context menu
    /// or the app menu carries the same command. It stays an item of this toolbar, so its command, disabled reason and
    /// shortcut keep working (CommandBindings.RouteVisibleActions falls back to such reduced items).
    /// </summary>
    public static readonly AttachedProperty<bool> OmittedProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("Omitted");
    public static bool GetOmitted(Control item) => item.GetValue(OmittedProperty);
    public static void SetOmitted(Control item, bool omitted) => item.SetValue(OmittedProperty, omitted);

    // Work-view tools normally under More can return to the bar together at their full measured width.
    // An explicit Always without this preference remains a menu entry.
    internal static readonly AttachedProperty<bool> PreferOverflowProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("PreferOverflow");

    /// <summary>
    /// Opt-in: AsNeeded items keep their place on the bar by <see cref="OverflowPriorityProperty"/> (lower stays longer) instead
    /// of by item order, so the visual order and the order things move into "More" are two separate decisions. Without it a
    /// toolbar keeps the historical rule (later items overflow first). Ties keep item order.
    /// </summary>
    public static readonly StyledProperty<bool> PrioritizedOverflowProperty =
        AvaloniaProperty.Register<ActionToolBar, bool>(nameof(PrioritizedOverflow));
    public bool PrioritizedOverflow
    {
        get => GetValue(PrioritizedOverflowProperty);
        set => SetValue(PrioritizedOverflowProperty, value);
    }

    /// <summary>Extra space an action needs to return from width-driven overflow. In DIPs.</summary>
    public double OverflowHysteresis
    {
        get => _overflowHysteresis;
        set
        {
            double margin = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, ToolbarLabelTiers.LabelReturnRoom);
            if (_overflowHysteresis == margin) return;
            _overflowHysteresis = margin;
            DirectHost?.InvalidateMeasure();
        }
    }
    private double _overflowHysteresis;

    /// <summary>The keep-visible rank of an AsNeeded item on a <see cref="PrioritizedOverflow"/> toolbar (WorkViewEntry.OverflowOrder).</summary>
    public static readonly AttachedProperty<int> OverflowPriorityProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, int>("OverflowPriority");
    public static int GetOverflowPriority(Control item) => item.GetValue(OverflowPriorityProperty);
    public static void SetOverflowPriority(Control item, int priority) => item.SetValue(OverflowPriorityProperty, priority);

    /// <summary>
    /// RL1: the group an item belongs to (default 0). On the bar itself, a thin line stands in the gap between two neighbouring
    /// items of different groups; items under "More" and hidden items take no part, so a group that moved away leaves no line
    /// behind. A bar whose items all keep the default group draws none.
    /// </summary>
    public static readonly AttachedProperty<int> GroupProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, int>("Group");
    public static int GetGroup(Control item) => item.GetValue(GroupProperty);
    public static void SetGroup(Control item, int group) => item.SetValue(GroupProperty, group);

    /// <summary>
    /// Opt-in for a trailing joined segment group (the List|Table pair): its segments share the free arrange width up to the
    /// presenter's right edge (left of "More" and its item gap when shown). Other items keep their natural widths and order.
    /// With other items after the group, or while it is under "More", nothing stretches. The items' measured widths and overflow
    /// modes never change, only their arranged slots; Stretch takes precedence over an End shift.
    /// </summary>
    public static readonly AttachedProperty<bool> StretchProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("Stretch");
    public static bool GetStretch(Control item) => item.GetValue(StretchProperty);
    public static void SetStretch(Control item, bool stretch) => item.SetValue(StretchProperty, stretch);

    /// <summary>
    /// Design language (UX-LEDGER-01): primary actions stand on the left, layout and secondary actions (columns, details, list/grid,
    /// help) on the right. An item marked End belongs to that right-hand run: while the bar has spare room the trailing run of End
    /// items shown on the bar is docked to the right edge of the bar (left of "More") instead of trailing the primary actions with
    /// a ragged empty strip behind it. Item order, focus order and the overflow rules do not change; without spare room (or with a
    /// stretching trailing group) nothing moves, and a bar without End items arranges exactly as before.
    /// </summary>
    public static readonly AttachedProperty<bool> EndProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("End");
    public static bool GetEnd(Control item) => item.GetValue(EndProperty);
    public static void SetEnd(Control item, bool end) => item.SetValue(EndProperty, end);

    public static readonly AttachedProperty<ToolBarPanelSlot> PanelSlotProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, ToolBarPanelSlot>("PanelSlot");
    public static ToolBarPanelSlot GetPanelSlot(Control item) => item.GetValue(PanelSlotProperty);
    public static void SetPanelSlot(Control item, ToolBarPanelSlot slot) => item.SetValue(PanelSlotProperty, slot);
    internal static bool IsOmitted(Control item) => GetPanelSlot(item) == ToolBarPanelSlot.None && GetOmitted(item);
    internal static bool IsEnd(Control item) => GetEnd(item) || GetPanelSlot(item) == ToolBarPanelSlot.Right;

    private Control[] _layoutItems = Array.Empty<Control>();
    internal Control[] GeneratedItems => _layoutItems;

    private void UpdateLayoutOrder() =>
        _layoutItems = _generatedItems.OrderBy(GetPanelSlot).ToArray();

    /// <summary>Items that are currently not in the bar itself: in the overflow popup (open or closed) or omitted.</summary>
    internal IEnumerable<Control> ReducedItems => Items.OfType<Control>()
        .Where(item => OverflowHost?.Children.Contains(item) == true || OmittedHost.Children.Contains(item));

    internal event EventHandler<KeyEventArgs>? OverflowKeyDown;

    public ActionToolBar()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        ItemsPanel = new FuncTemplate<Panel?>(() => new ActionToolBarPanel());
        Template = ChromeTemplate;
        ActualThemeVariantChanged += (_, _) => InvalidateLabelWidths();
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(this, InvalidateLabelWidths);
        // ItemsSourceView raises CollectionChanged before its generator's internal
        // PostCollectionChanged. Restore the generated index order for that handoff.
        Items.CollectionChanged += OnActionItemsChanged;
    }

    static ActionToolBar()
    {
        // Items keep the toolbar as their logical parent wherever their panel is. The overflow mode counts too: a work-view switch
        // that only turns an item from Always into AsNeeded (Simple → Advanced: full screen) must re-run the bar's measure, else the
        // item stays under More at an unchanged width.
        GroupProperty.Changed.AddClassHandler<Control>((item, _) =>
        {
            (item.Parent as Panel)?.InvalidateArrange();
            (item.Parent as ActionToolBar)?.InvalidateLabelWidths();
        });
        StretchProperty.Changed.AddClassHandler<Control>((item, _) => (item.Parent as Panel)?.InvalidateArrange());
        EndProperty.Changed.AddClassHandler<Control>((item, _) =>
        {
            // Items retain the toolbar as logical parent even while hosted by the popup.
            if (item.Parent is ActionToolBar toolbar) toolbar.DirectHost?.InvalidateArrange();
        });
        PanelSlotProperty.Changed.AddClassHandler<Control>((item, _) =>
        {
            if (item.Parent is ActionToolBar toolbar) toolbar.UpdateLayoutOrder();
        });
        foreach (AvaloniaProperty property in new AvaloniaProperty[] { PanelSlotProperty, OmittedProperty, PreferOverflowProperty, OverflowPriorityProperty, ToolBar.OverflowModeProperty })
            property.Changed.AddClassHandler<Control>((item, _) =>
            {
                if (item.Parent is not ActionToolBar toolbar) return;
                if (property == PanelSlotProperty || property == OverflowPriorityProperty) toolbar.InvalidateLabelItems();
                else toolbar.InvalidateLabelWidths();
                toolbar.DirectHost?.RefreshOverflow();
                toolbar.DirectHost?.InvalidateMeasure();
                toolbar.InvalidateMeasure();
            });
        PrioritizedOverflowProperty.Changed.AddClassHandler<ActionToolBar>((toolbar, _) => toolbar.InvalidateLabelItems());
    }

    private void OnActionItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool ownedFocus = focused != null && _generatedItems.Any(item =>
            ReferenceEquals(item, focused) || item.IsKeyboardFocusWithin);
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused);
        if (DirectHost is { } direct && OverflowHost is { } popup)
        {
            // PanelContainerGenerator removes/moves by Items index. Leaving the
            // original in Popup.Children makes its generated panel too short.
            foreach (Control item in popup.Children.ToArray()) popup.Children.Remove(item);
            OmittedHost.Children.Clear();
            direct.Children.Clear();
            foreach (Control item in _generatedItems) direct.Children.Add(item);
        }
        foreach (Control item in _generatedItems)
        {
            item.GotFocus -= OnActionGotFocus;
            item.PropertyChanged -= OnActionPropertyChanged;
            if (!Items.Contains(item)) item.ClearValue(IsActionItemProperty);
        }
        _generatedItems = Items.OfType<Control>().ToArray();
        UpdateLayoutOrder();
        foreach (Control item in _generatedItems)
        {
            item.SetValue(IsActionItemProperty, true);
            item.GotFocus += OnActionGotFocus;
            item.PropertyChanged += OnActionPropertyChanged;
            // The popup was emptied above. The next measure restores the projection.
            ActionToolBarPanel.MarkReduced(item, false);
        }
        DirectHost?.RefreshOverflow();
        InvalidateLabelItems();
        if (ownedFocus) QueueAvailableActionFocus(focused, method);
    }

    private void OnActionGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control control && OverflowHost?.Children.Contains(control) == true)
            _lastOverflowFocus = control;
    }

    private void OnActionPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (MeasuringActions) return;
        if (e.Property == ContentControl.ContentProperty || e.Property == ContentControl.ContentTemplateProperty)
            InvalidateLabelItems();
        else if (IsActionSizeProperty(e.Property))
            InvalidateLabelWidths();
        // An item under "More" has the popup panel as its parent, so its own visibility change never reaches the bar's measure: the
        // button would stay behind with an empty menu (hidden Columns button, view switched). Re-run the overflow decision instead.
        if (e.Property == IsVisibleProperty && sender is Control)
            DirectHost?.RefreshOverflow();
        if (e.Property == IsEffectivelyEnabledProperty && sender is Control control
            && !control.IsEffectivelyEnabled && ReferenceEquals(control, _lastOverflowFocus)
            && More?.IsChecked == true)
            QueueAvailableActionFocus(control, WorkspaceFocusInput.Current);
    }

    private static bool IsActionSizeProperty(AvaloniaProperty property) =>
        property == IsVisibleProperty || property == ToggleButton.IsCheckedProperty
        || property == ContentControl.ContentProperty || property == ContentControl.ContentTemplateProperty
        || property == WidthProperty || property == MinWidthProperty || property == MaxWidthProperty
        || property == HeightProperty || property == MinHeightProperty || property == MaxHeightProperty
        || property == MarginProperty || property == PaddingProperty || property == BorderThicknessProperty
        || IconLabel.IsTextMetricProperty(property) || IsFlyoutProperty(property);

    private void QueueAvailableActionFocus(Control? previous, NavigationMethod method)
    {
        int revision = ++_focusRepairRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _focusRepairRevision) return;
            object? current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (current != null && !ReferenceEquals(current, previous) && !ReferenceEquals(current, More)) return;
            bool Usable(Control control) => control.IsEffectivelyVisible && control.IsEffectivelyEnabled
                && control.Focusable && control.Bounds.Width > 0 && control.Bounds.Height > 0
                && TopLevel.GetTopLevel(control) is { IsVisible: true };
            Control? target = previous != null && _generatedItems.Contains(previous) && Usable(previous) ? previous
                : More?.IsChecked == true ? OverflowHost?.Children.FirstOrDefault(Usable) : null;
            target ??= More is { } more && Usable(more) ? more : _generatedItems.FirstOrDefault(Usable);
            target?.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_popup != null) { _popup.Opened -= OnPopupOpened; }
        if (More != null) More.IsCheckedChanged -= OnMoreCheckedChanged;
        _popup = null;
        if (OverflowHost != null)
        {
            OverflowHost.KeyDown -= OnOverflowKeyDown;
            OverflowHost.RemoveHandler(Button.ClickEvent, OnOverflowActionClick);
        }
        base.OnApplyTemplate(e);
        // Use the full slot when arranging right-docked items and joined segments.
        DirectHost = null;
        foreach (ItemsPresenter presenter in this.GetVisualDescendants().OfType<ItemsPresenter>()
            .Where(presenter => ReferenceEquals(presenter.TemplatedParent, this)).ToArray())
        {
            presenter.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        OverflowHost = e.NameScope.Find<Panel>(PART_OverflowPanel);
        More = e.NameScope.Find<ToggleButton>("button");
        // The toggle's left margin is the gap from the preceding action.
        if (More != null) More.Margin = MoreMargin(More.Margin);
        // A4 (P53 polish C, rule 2.3): one overflow sign in the whole app, the horizontal "…" every other More button draws,
        // instead of the template's vertical "⋮".
        if (More != null)
        {
            More.Content = WorkspaceIcons.Create(WorkspaceIcons.More);
            More.ApplyStyling();
        }
        if (More?.Parent is Panel panel) _popup = panel.Children.OfType<Popup>().FirstOrDefault();
        if (_popup != null) { _popup.Opened += OnPopupOpened; }
        if (OverflowHost != null)
        {
            KeyboardNavigation.SetTabNavigation(OverflowHost, KeyboardNavigationMode.Cycle);
            OverflowHost.KeyDown += OnOverflowKeyDown;
            OverflowHost.AddHandler(Button.ClickEvent, OnOverflowActionClick);
        }
        if (More != null) More.IsCheckedChanged += OnMoreCheckedChanged;
        SetOverflow(_overflowCount);
        RefreshOverflowLabel();
        _tierWidths = null;
        LayoutRevision++;
    }

    private void OnMoreCheckedChanged(object? sender, RoutedEventArgs e)
    {
        // A stale activation (including automation) must not open an empty popup,
        // even before the next layout pass can consume the invalidated projection.
        if (More?.IsChecked == true && _overflowCount == 0) SetOverflow(0);
    }

    private ToggleButton? _labelledMore;
    private string? _moreTip;
    private string? _moreName;

    /// <summary>
    /// R7: the overflow button is named "More" and announces how many actions it holds ("More, 5 actions"). A repeated call
    /// with the same texts on the same button writes nothing.
    /// </summary>
    public void RefreshOverflowLabel()
    {
        if (More == null) return;
        string tip = Localization.Texts.T("workview.more");
        string name = OverflowAccessibleName(_overflowCount);
        if (ReferenceEquals(_labelledMore, More) && string.Equals(_moreTip, tip, StringComparison.Ordinal)
            && string.Equals(_moreName, name, StringComparison.Ordinal) && ReferenceEquals(ToolTip.GetTip(More), _moreTip)) return;
        _labelledMore = More;
        _moreTip = tip;
        _moreName = name;
        ToolTip.SetTip(More, tip);
        AutomationProperties.SetName(More, name);
    }

    /// <summary>The accessible name of the overflow button for <paramref name="count"/> reduced actions.</summary>
    internal static string OverflowAccessibleName(int count) => count > 0
        ? Localization.Texts.Count("workview.moreCount", count)
        : Localization.Texts.T("workview.more");

    /// <summary>The margin of the "More" toggle: <see cref="ActionToolBarPanel.ItemGap"/> in front of it, the rest kept.</summary>
    internal static Thickness MoreMargin(Thickness margin) => new(ActionToolBarPanel.ItemGap, margin.Top, margin.Right, margin.Bottom);

    /// <summary>
    /// The width the bar reserves for "More": the toggle itself plus its margins, which hold the item gap in front of it
    /// (<see cref="MoreMargin"/>), so items that move under "More" leave exactly that gap and no more.
    /// </summary>
    internal double MoreWidth() => MeasureMore().Width;

    internal Size MeasureMore()
    {
        if (More == null) return default;
        // Hidden toggles have zero DesiredSize. Measure their actual content instead;
        // no label-, language-, theme- or scale-specific width constants.
        if (More.Content is Control content)
        {
            content.Measure(Size.Infinity);
            return new Size(MoreSlot(content.DesiredSize.Width + More.Padding.Left + More.Padding.Right
                + More.BorderThickness.Left + More.BorderThickness.Right, More.MinWidth, More.Margin),
                Math.Max(More.MinHeight, content.DesiredSize.Height + More.Padding.Top + More.Padding.Bottom
                    + More.BorderThickness.Top + More.BorderThickness.Bottom) + More.Margin.Top + More.Margin.Bottom);
        }
        return More.DesiredSize;
    }

    /// <summary>The slot of "More" on the bar: the toggle (at least its minimum width) and its margins, the leading item gap included.</summary>
    internal static double MoreSlot(double toggleWidth, double minWidth, Thickness margin) =>
        Math.Max(minWidth, toggleWidth) + margin.Left + margin.Right;

    /// <summary>
    /// The one keep-inline rule shared by the header's natural-width probe and the panel's overflow placement: a
    /// <see cref="OverflowMode.Never"/> item, or an <see cref="OverflowMode.AsNeeded"/> primary action. An explicit
    /// <see cref="OverflowMode.Always"/> from a reduced work view still wins, and hidden/omitted items are filtered by the caller.
    /// </summary>
    internal static bool IsRequiredInline(Control item)
    {
        OverflowMode mode = ToolBar.GetOverflowMode(item);
        return GetPanelSlot(item) != ToolBarPanelSlot.None || mode == OverflowMode.Never
            || (mode == OverflowMode.AsNeeded && item.Classes.Contains("primary"));
    }

    internal static bool IsExplicitMenuAction(Control item) => WorkViewElement.GetId(item) is { } id
        && ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, id);

    /// <summary>
    /// UIX-11: minimum single-row width needed beside a <see cref="Controls.PageHeader"/> title without mutating overflow state:
    /// required-inline visible items plus the "More" slot whenever another visible item can overflow.
    /// </summary>
    double Controls.IPageHeaderOverflowActions.MeasureMinimumInlineWidth() => MeasureMinimumInlineWidth();

    internal double MeasureMinimumInlineWidth()
    {
        if (!IsVisible) return 0;
        ApplyTemplate();
        Control[] items = GeneratedItems;
        if (items.Length == 0) return 0;
        double moreWidth = MoreWidth();
        double[,] widths;
        MeasuringActions = true;
        try { widths = GetActionWidths(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, moreWidth); }
        finally { MeasuringActions = false; }
        int compactTier = widths.GetLength(0) - 1;
        double width = 0;
        Control? previous = null;
        int overflowable = 0;
        int singleIndex = -1;
        Control? single = null;
        bool hasVisible = false;
        for (int i = 0; i < items.Length; i++)
        {
            Control item = items[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            hasVisible = true;
            if (IsRequiredInline(item))
            {
                width += ActionToolBarPanel.LeadingGap(previous, item) + widths[compactTier, i];
                previous = item;
            }
            else
            {
                overflowable++;
                single = item;
                singleIndex = i;
            }
        }
        if (!hasVisible) return 0;
        if (overflowable == 1 && single is { } action && !IsExplicitMenuAction(action))
        {
            width += ActionToolBarPanel.LeadingGap(previous, action) + widths[compactTier, singleIndex];
        }
        else if (overflowable > 0)
        {
            double more = moreWidth;
            if (previous == null) more = Math.Max(0, more - ActionToolBarPanel.ItemGap);
            width += more;
        }
        return width;
    }

    private bool _overflowShown;
    /// <summary>
    /// How many eligible actions the panel projects into "More" after visibility/context filtering and view omission.
    /// Disabled actions remain entries under the existing explanatory-state policy. Zero entries hides the affordance
    /// and closes its popup immediately; the pseudo-class and accessible count follow the same projection.
    /// </summary>
    internal void SetOverflow(int count)
    {
        bool hasItems = count > 0;
        ToggleButton? more = More;
        bool leavingMore = !hasItems && more != null && (more.IsChecked == true || more.IsKeyboardFocusWithin);
        Control? focusTarget = null;
        if (leavingMore && OverflowHost is { } overflow)
            focusTarget = _lastOverflowFocus != null && overflow.Children.Contains(_lastOverflowFocus) ? _lastOverflowFocus
                : overflow.Children.FirstOrDefault(item => item.IsVisible && item.IsEffectivelyEnabled && item.Focusable && !IsOmitted(item));
        // The custom panel owns overflow, not Ursa's built-in panel. Drive the toggle from that same count,
        // including when the last item becomes hidden while reparented into a closed popup.
        more?.SetCurrentValue(IsVisibleProperty, hasItems);
        if (_overflowShown != hasItems || PseudoClasses.Contains(PC_Overflow) != hasItems)
        {
            _overflowShown = hasItems;
            PseudoClasses.Set(PC_Overflow, hasItems);
        }
        if (count != _overflowCount)
        {
            _overflowCount = count;
            RefreshOverflowLabel();
        }
        if (!hasItems && _popup != null) _popup.IsOpen = false;
        if (leavingMore)
        {
            more!.IsChecked = false;
            QueueAvailableActionFocus(focusTarget ?? more, WorkspaceFocusInput.ForTransfer(more));
        }
    }

    internal void Moving(Control control, bool toOverflow)
    {
        if (!control.IsKeyboardFocusWithin) return;
        Control focused = TopLevel.GetTopLevel(control)?.FocusManager?.GetFocusedElement() as Control ?? control;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused);
        _lastOverflowFocus = control;
        // Closing the old popup before reparenting prevents a still-open Always
        // overflow from retaining focus in a different popup root. Other actions
        // remain available behind the same More toggle.
        if (!toOverflow && More?.IsChecked == true) More.IsChecked = false;
        Control? target = toOverflow ? More : focused;
        if (target == null) return;
        int revision = ++_focusRepairRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _focusRepairRevision || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled
                || TopLevel.GetTopLevel(target) == null) return;
            object? current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            // Reparenting may clear focus or return it to More. An explicit focus
            // move to any other control wins over this queued layout repair.
            if (current != null && !ReferenceEquals(current, focused) && !ReferenceEquals(current, More)) return;
            target.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(More);
        Dispatcher.UIThread.Post(() =>
        {
            if (More?.IsChecked == true && OverflowHost is { IsKeyboardFocusWithin: false } host)
                host.Children.FirstOrDefault(c => c.IsVisible && c.IsEffectivelyEnabled && c.Focusable)?.Focus(method);
        }, DispatcherPriority.Loaded);
    }
    private void OnOverflowActionClick(object? sender, RoutedEventArgs e)
    {
        // A columns action opens a nested ContextMenu; keep its parent popup.
        // A dialog/gallery action owns its new focus, so closing must not steal it.
        // A split button's arrow opens its flyout menu from inside the overflow; keep the parent popup too.
        if (e.Source is Button button && button.ContextMenu?.IsOpen != true && More != null
            && !(button.TemplatedParent is SplitButton && button.Name == "PART_SecondaryButton"))
            More.IsChecked = false;
    }

    private void OnOverflowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || OverflowHost == null) return;
        OverflowKeyDown?.Invoke(this, e);
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            if (More != null) { More.IsChecked = false; More.Focus(NavigationMethod.Tab); }
            e.Handled = true; return;
        }
        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
        Control[] items = OverflowHost.Children.Where(c => c.IsVisible && c.IsEffectivelyEnabled && c.Focusable).ToArray();
        if (items.Length == 0) return;
        int current = Array.FindIndex(items, c => c.IsKeyboardFocusWithin);
        int next = e.Key switch { Key.Home => 0, Key.End => items.Length - 1,
            Key.Up => (current - 1 + items.Length) % items.Length, _ => (current + 1) % items.Length };
        items[next].Focus(NavigationMethod.Directional); e.Handled = true;
    }
}

/// <summary>Uses Ursa Never/AsNeeded/Always; preserves priority/order, including future actions.</summary>
public sealed class ActionToolBarPanel : StackPanel
{
    // StackPanel defaults to Vertical. Measurement below is horizontal; arrange
    // must use that same axis, otherwise only the first action fits the clip.
    static ActionToolBarPanel() => OrientationProperty.OverrideDefaultValue<ActionToolBarPanel>(Orientation.Horizontal);

    /// <summary>
    /// Pseudo-class of an item that is not on the bar itself but under "More" (or left out). An item keeps the toolbar as its logical
    /// parent wherever its panel is, so a style cannot tell the bar from the popup by ancestors: <c>:in-overflow</c> is what a style uses
    /// to look different on the bar than in the popup (<c>Button.bar-button:not(:in-overflow)</c>).
    /// </summary>
    public const string ReducedPseudoClass = ":in-overflow";

    internal static void MarkReduced(Control item, bool reduced) => ((IPseudoClasses)item.Classes).Set(ReducedPseudoClass, reduced);

    internal static void ForgetBarWidth(Control item) =>
        (item.Parent as ActionToolBar)?.InvalidateLabelWidths();

    /// <summary>
    /// Toolbar UX review 15.11.: the gap between two neighbouring items on the bar (Workspace.Space.BarGap). The panel owns it, so no
    /// item or toolbar patches it with a margin; the focus ring (4 outside the control) then stays 4 clear of the neighbour.
    /// </summary>
    public const double ItemGap = 8;

    /// <summary>The gap between two groups (Workspace.Space.BarGroupGap), with the group line centred in it.</summary>
    public const double GroupGap = 16;

    /// <summary>The class of a joined segment (the List/Table toggle): two neighbouring segments stand with no gap.</summary>
    public const string SegmentClass = "segment";

    /// <summary>The width of the line between two groups (device-independent pixels).</summary>
    public const double GroupSeparatorThickness = 1;
    private const double GroupSeparatorHeight = 20;

    public ActionToolBarPanel()
    {
        _separatorLayer = new GroupSeparatorLayer(_separators);
        VisualChildren.Add(_separatorLayer);
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(this, RefreshSeparatorBrush);
    }

    private ActionToolBar? Owner => TemplatedParent as ActionToolBar;
    private readonly List<Rect> _separators = new();
    private readonly List<Rect> _lines = new();
    private readonly GroupSeparatorLayer _separatorLayer;
    private readonly HashSet<Control> _overflow = new();
    // The shown items of one arrange pass (scratch).
    private readonly List<Control> _shown = new();
    private double[] _stretched = Array.Empty<double>();
    // Scratch buffers for the fit and the last measured projection.
    private OverflowMode[] _modes = Array.Empty<OverflowMode>();
    private bool[] _visible = Array.Empty<bool>();
    private bool[] _overflowed = Array.Empty<bool>();
    private int[] _priorities = Array.Empty<int>();
    private int[] _order = Array.Empty<int>();
    private double[] _itemWidths = Array.Empty<double>();
    private int[] _groups = Array.Empty<int>();
    private bool[] _segments = Array.Empty<bool>();
    private bool[] _preferred = Array.Empty<bool>();
    private bool[] _returning = Array.Empty<bool>();
    private bool[] _ends = Array.Empty<bool>();
    private readonly ActionOverflowLayout.FitScratch _fitScratch = new();
    private (double Width, int Tier, long Revision, double Scale, double Margin, double MoreWidth)? _lastFit;
    private double _fittedWidth;
    private double _moreSlot;
    private double _measureWidth = double.PositiveInfinity;
    private double _arrangedWidth = double.PositiveInfinity;
    private (double Constraint, double Slot)? _slotCorrection;
    private bool _slotCheckQueued;
    internal int FitPassCount { get; private set; }
    internal int MeasurePassCount { get; private set; }

    private void EnsureScratch(int count)
    {
        if (_itemWidths.Length >= count) return;
        int size = Math.Max(count, 8);
        _modes = new OverflowMode[size]; _visible = new bool[size];
        _overflowed = new bool[size]; _preferred = new bool[size]; _returning = new bool[size]; _priorities = new int[size]; _order = new int[size];
        _itemWidths = new double[size]; _groups = new int[size]; _segments = new bool[size];
    }

    private static bool IsSegment(Control item) => item.Classes.Contains(SegmentClass);

    /// <summary>
    /// The gap in front of an item on the bar after the shown item before it: the group gap where a new group starts, none between two
    /// joined segments, the item gap otherwise. The first shown item has none (<see cref="LeadingGap(Control?, Control)"/>).
    /// </summary>
    public static double LeadingGap(bool previousSegment, int previousGroup, bool segment, int group) =>
        StartsNewGroup(previousGroup, group) ? GroupGap : previousSegment && segment ? 0 : ItemGap;

    /// <summary>The gap in front of <paramref name="item"/> on the bar; <paramref name="previous"/> is the shown item before it (null: none).</summary>
    public static double LeadingGap(Control? previous, Control item) => previous == null ? 0
        : LeadingGap(IsSegment(previous), ActionToolBar.GetGroup(previous), IsSegment(item), ActionToolBar.GetGroup(item));

    private static bool Stretches(Control item) => IsSegment(item) && ActionToolBar.GetStretch(item);

    /// <summary>
    /// The index of the first member of the trailing stretch run among the shown items (the last shown item and the segments of its
    /// group directly before it that all carry <see cref="ActionToolBar.StretchProperty"/>), or -1 when the bar does not end in one.
    /// </summary>
    private static int StretchRunStart(List<Control> shown)
    {
        int start = shown.Count - 1;
        if (start < 0 || !Stretches(shown[start])) return -1;
        int group = ActionToolBar.GetGroup(shown[start]);
        while (start > 0 && Stretches(shown[start - 1]) && ActionToolBar.GetGroup(shown[start - 1]) == group) start--;
        return start;
    }

    /// <summary>
    /// The index of the first member of the trailing End run among the shown items (every item from there to the last one is marked
    /// <see cref="ActionToolBar.EndProperty"/>), or -1 when the last shown item is not an End item.
    /// </summary>
    public static int EndRunStart(IReadOnlyList<bool> ends)
    {
        int start = ends.Count - 1;
        if (start < 0 || !ends[start]) return -1;
        while (start > 0 && ends[start - 1]) start--;
        return start;
    }

    /// <summary>The extra room in front of the End run that docks it to the right edge: what is left of <paramref name="right"/> after the natural row (never negative).</summary>
    public static double EndShift(double right, double natural) => double.IsFinite(right) && right > natural ? right - natural : 0;

    private static void StretchShown(double span, List<Control> shown, int start, double[] slots)
    {
        int count = shown.Count - start;
        double[] naturals = new double[count], margins = new double[count];
        for (int i = 0; i < count; i++)
        {
            Control member = shown[start + i];
            naturals[i] = member.DesiredSize.Width;
            margins[i] = member.Margin.Left + member.Margin.Right;
        }
        StretchWidths(span, naturals, margins).CopyTo(slots, 0);
    }

    /// <summary>
    /// The slot widths of a joined stretch group that shares <paramref name="span"/> (the slots' sum; the members' natural widths are
    /// <paramref name="naturals"/> and <paramref name="margins"/> their horizontal margins, negative for the overlapping edge of a segment).
    /// The members' visible widths (slot minus margins) become equal; where one member's natural width is wider than that share, or
    /// there is no spare room, every member keeps its natural width and the spare room is split evenly, so nothing is ever clipped.
    /// </summary>
    public static double[] StretchWidths(double span, IReadOnlyList<double> naturals, IReadOnlyList<double> margins)
    {
        int count = naturals.Count;
        double[] slots = new double[count];
        if (count == 0) return slots;
        double sum = 0, marginSum = 0;
        for (int i = 0; i < count; i++) { sum += naturals[i]; marginSum += margins[i]; }
        double extra = span - sum;
        if (!(extra > 0))
        {
            for (int i = 0; i < count; i++) slots[i] = naturals[i];
            return slots;
        }
        double visible = (span - marginSum) / count;
        bool fits = true;
        for (int i = 0; i < count; i++) if (visible + margins[i] < naturals[i]) { fits = false; break; }
        for (int i = 0; i < count; i++) slots[i] = fits ? visible + margins[i] : naturals[i] + extra / count;
        return slots;
    }

    /// <summary>
    /// Revalidate the last measured projection against live filtering, without
    /// waiting for layout. IsEnabled deliberately does not filter: a disabled
    /// action and its explanation remain discoverable under the existing policy.
    /// New placements still belong to MeasureOverride; no controls are recreated.
    /// </summary>
    internal void RefreshOverflow()
    {
        if (Owner is not { } owner) return;
        int count = 0;
        Control? remaining = null;
        foreach (Control item in owner.GeneratedItems)
        {
            if (!_overflow.Contains(item) || !item.IsVisible || ActionToolBar.IsOmitted(item)) continue;
            remaining = item;
            count++;
        }
        if (count == 1 && remaining is { } single && ToolBar.GetOverflowMode(single) == OverflowMode.Always
            && !single.GetValue(ActionToolBar.PreferOverflowProperty) && !ActionToolBar.IsExplicitMenuAction(single)) count = 0;
        owner.SetOverflow(count);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        ActionToolBar? owner = Owner;
        if (owner == null) return base.MeasureOverride(availableSize);
        MeasurePassCount++;
        owner.DirectHost = this;
        _measureWidth = availableSize.Width;
        double width = _slotCorrection is { } correction && correction.Constraint == _measureWidth
            ? correction.Slot : _measureWidth;
        // A wider probe must leave the open popup and its anchor in place. A real resize
        // supplies a new arranged slot and is handled by the next measure.
        if (owner.More?.IsChecked == true || !double.IsFinite(width))
            width = Math.Min(width, _arrangedWidth);
        owner.MeasuringActions = true;
        try
        {
            Control[] items = owner.GeneratedItems;
            Size more = owner.MeasureMore();
            _moreSlot = more.Width;
            if (FitActions(owner, items, width, more.Width)) ApplyProjection(owner, items);
            double height = _overflow.Count > 0 ? more.Height : 0;
            double inlineWidth = 0;
            Control? previous = null;
            foreach (Control item in Children)
            {
                if (!item.IsVisible) continue;
                item.Measure(Size.Infinity);
                height = Math.Max(height, item.DesiredSize.Height);
                inlineWidth += LeadingGap(previous, item) + item.DesiredSize.Width;
                previous = item;
            }
            double measuredWidth = inlineWidth + ActionOverflowLayout.MenuSlot(_overflow.Count > 0, inlineWidth, more.Width);
            if (measuredWidth > width + SlotTolerance && owner.RecordWiderInlineActions()) QueueFitCorrection();
