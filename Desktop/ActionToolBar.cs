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
using Avalonia.Data;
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
/// Reparents actions and presents registered choices and submenus as native menu rows under More.
/// </summary>
public sealed partial class ActionToolBar : ToolBar, Controls.IPageHeaderOverflowActions
{
    protected override Type StyleKeyOverride => typeof(ToolBar);
    internal Panel? OverflowHost;
    internal ToggleButton? More;
    private Popup? _popup;
    // A media surface can use the same commands and menu presentation for More and right-click.
    // The label plan reserves the More slot even when all width-dependent actions are inline.
    internal Func<ContextMenu?>? OverflowContextMenu { get; init; }
    internal bool UsesArrangedWidthForOpenOverflow =>
        _popup?.IsOpen == true && double.IsNaN(Width) && !double.IsFinite(HeaderActionWidth);
    private Control? _lastOverflowFocus;
    private Control? _singleOverflowAction;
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
    internal static readonly AttachedProperty<bool> KeepInOverflowProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("KeepInOverflow");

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

    /// <summary>Use the full slot supplied by the parent's measure constraint while retaining ranked labels.</summary>
    public bool FillAvailableWidth { get; set; }

    /// <summary>For parents whose arrange slot can differ from their measure constraint.</summary>
    internal bool FitToArrangedWidth { get; set; }

    /// <summary>The parent gives the stretching toolbar its final slot during measure.</summary>
    internal bool FitToMeasuredSlot { get; set; }
    internal Func<bool>? AwaitDockLayout { get; set; }

    internal bool HasLayoutSlot => FitToArrangedWidth || FitToMeasuredSlot;

    private double _headerActionWidth = double.PositiveInfinity;
    internal double HeaderActionWidth => Parent is PageHeader ? _headerActionWidth : double.PositiveInfinity;

    internal void SetHeaderActionWidth(double width)
    {
        if (_headerActionWidth == width) return;
        _headerActionWidth = width;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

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
        .Where(item => IsInOverflow(item) || OmittedHost.Children.Contains(item));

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
        ObserveFlyoutAnchors();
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
        foreach (AvaloniaProperty property in new AvaloniaProperty[] { PanelSlotProperty, OmittedProperty, PreferOverflowProperty, KeepInOverflowProperty, OverflowPriorityProperty, ToolBar.OverflowModeProperty })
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
            ReferenceEquals(item, focused) || item.IsKeyboardFocusWithin || OverflowPresentation(item).IsKeyboardFocusWithin);
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused);
        if (DirectHost is { } direct && OverflowHost is { } popup)
        {
            CloseActionPopups();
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
            if (!Items.Contains(item))
            {
                item.ClearValue(IsActionItemProperty);
                _overflowMenus.Remove(item);
            }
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
        if (sender is Control control && ReferenceEquals(control, _lastOverflowFocus) && More?.IsChecked == true
            && (e.Property == IsVisibleProperty && !control.IsVisible
                || e.Property == IsEffectivelyEnabledProperty && !control.IsEffectivelyEnabled))
            QueueAvailableActionFocus(control, WorkspaceFocusInput.Current);
        if (e.Property == ContentControl.ContentProperty || e.Property == ContentControl.ContentTemplateProperty)
            InvalidateLabelItems();
        else if (e.Property == IsVisibleProperty)
        {
            // A hidden overflow item can leave an empty menu before the next layout pass.
            InvalidateLabelWidths();
            DirectHost?.RefreshOverflow();
        }
        else if (IsActionSizeProperty(e.Property))
        {
            if (e.Property == SelectingItemsControl.SelectedItemProperty
                || e.Priority == BindingPriority.LocalValue && e.Property != ToggleButton.IsCheckedProperty && !HoldsActionProjection)
                InvalidateLabelWidths();
            else InvalidateActionMetrics();
        }
    }

    internal static bool IsActionSizeProperty(AvaloniaProperty property) =>
        property == IsVisibleProperty || property == ToggleButton.IsCheckedProperty
        || property == SelectingItemsControl.SelectedItemProperty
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
            if (current != null && !ReferenceEquals(current, previous) && !ReferenceEquals(current, More)
                && (previous == null || !ReferenceEquals(current, OverflowFocusTarget(OverflowPresentation(previous))))) return;
            bool Usable(Control control) => control.IsEffectivelyVisible && control.IsEffectivelyEnabled
                && control.Focusable && control.Bounds.Width > 0 && control.Bounds.Height > 0
                && TopLevel.GetTopLevel(control) is { IsVisible: true };
            Control? target = previous != null && _generatedItems.Contains(previous) && Usable(previous) ? previous
                : More?.IsChecked == true ? OverflowFocusTargets().FirstOrDefault(Usable) : null;
            target ??= More is { } more && Usable(more) ? more : _generatedItems.FirstOrDefault(Usable);
            target?.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        CloseActionPopups();
        if (_popup != null)
        {
            _popup.Opened -= OnPopupOpened;
            _popup.Closed -= OnPopupClosed;
        }
        if (More != null)
        {
            More.IsCheckedChanged -= OnMoreCheckedChanged;
            if (OverflowContextMenu != null) ContextMenuHost.Uninstall(More);
        }
        _popup = null;
        if (OverflowHost != null)
        {
            OverflowHost.RemoveHandler(KeyDownEvent, OnOverflowKeyDown);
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
            if (OverflowContextMenu is { } compose)
            {
                More.Focusable = true;
                More.IsTabStop = true;
                ContextMenuHost.InstallForMedia(More, compose, toggle: true);
            }
        }
        if (More?.Parent is Panel panel) _popup = panel.Children.OfType<Popup>().FirstOrDefault();
        if (_popup != null)
        {
            _popup.Opened += OnPopupOpened;
            _popup.Closed += OnPopupClosed;
        }
        if (OverflowHost != null)
        {
            KeyboardNavigation.SetTabNavigation(OverflowHost, KeyboardNavigationMode.Cycle);
            OverflowHost.AddHandler(KeyDownEvent, OnOverflowKeyDown, RoutingStrategies.Tunnel);
            OverflowHost.AddHandler(Button.ClickEvent, OnOverflowActionClick);
        }
        if (More != null) More.IsCheckedChanged += OnMoreCheckedChanged;
        SetOverflow(_overflowCount, _singleOverflowAction);
        RefreshOverflowLabel();
        InvalidateLabelWidths();
    }

    private void OnMoreCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (More is not { } more || _popup == null) return;
        if (OverflowContextMenu != null)
        {
            if (more.IsChecked != true) return;
            more.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            ContextMenuHost.InstalledOn(more)?.Activate();
            return;
        }
        if (more.IsChecked == true && (_overflowCount == 0 || HasPopupAtMore || Controls.PopupToggle.HasAnchorPress(more)))
        {
            // More can also anchor a shortcut's popup. Its click can dismiss that popup without opening the action list.
            more.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            return;
        }
        if (more.IsChecked == true)
        {
            // A native popup cannot provide the overlay required by a nested menu on X11.
            _popup.ShouldUseOverlayLayer = OverflowHost?.Children.OfType<CascadingMenu>().Any() == true;
            DirectHost?.HoldActionFit();
        }
        _popup.IsOpen = more.IsChecked == true;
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
        if (_singleOverflowAction is { } action)
        {
            object? content = (action as ContentControl)?.Content;
            string label = AutomationProperties.GetName(action) is { Length: > 0 } nameOfAction ? nameOfAction
                : (content as IconLabel)?.Text ?? content as string
                ?? AutomationProperties.GetName(OverflowPresentation(action)) ?? OverflowAccessibleName(1);
            string? icon = action is Button button ? IconButtons.KeyOf(button) ?? MenuIcons.KeyOf((content as IconLabel)?.Icon) : null;
            if (icon is null or WorkspaceIcons.More or "more-horizontal") icon = WorkspaceIcons.ChevronDown;
            string actionTip = ToolTip.GetTip(action) as string ?? label;
            if (MenuIcons.KeyOf(More.Content as Control) != icon || AutomationProperties.GetName(More) != label
                || !Equals(ToolTip.GetTip(More), actionTip))
                WorkViewMoreSurface.ApplyActionIcon(More, icon, label, actionTip);
            return;
        }
        if (WorkspaceIcons.KeyOf(More.Content) != WorkspaceIcons.More)
            More.Content = WorkspaceIcons.Create(WorkspaceIcons.More);
        string tip = Localization.Texts.T(OverflowContextMenu == null ? "workview.more" : "detail.moreActions");
        string name = OverflowContextMenu == null ? OverflowAccessibleName(_overflowCount) : tip;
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
        // Both the More glyph and the lone-action glyph use the same icon slot.
        // The fit can change the icon, so the current presentation cannot size that fit.
        double icon = WorkspaceMetrics.IconNormal;
        return new Size(MoreSlot(icon + More.Padding.Left + More.Padding.Right
            + More.BorderThickness.Left + More.BorderThickness.Right, More.MinWidth, More.Margin),
            Math.Max(More.MinHeight, icon + More.Padding.Top + More.Padding.Bottom
                + More.BorderThickness.Top + More.BorderThickness.Bottom) + More.Margin.Top + More.Margin.Bottom);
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

    internal static bool IsExplicitMenuAction(Control item) => item.GetValue(KeepInOverflowProperty)
        || (WorkViewElement.GetId(item) is { } id && ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, id));

    /// <summary>
    /// UIX-11: minimum single-row width needed beside a <see cref="Controls.PageHeader"/> title without mutating overflow state.
    /// Reserve the required items and room for the rest through More or a compact final action.
    /// </summary>
    double Controls.IPageHeaderOverflowActions.MeasureMinimumInlineWidth() => MeasureMinimumInlineWidth();

    private double? _preferredInlineWidth, _minimumInlineWidth;

    internal double MeasurePreferredInlineWidth() => MeasureInlineWidth(requiredOnly: false);
    internal double MeasureMinimumInlineWidth() => MeasureInlineWidth(requiredOnly: true);

    private double MeasureInlineWidth(bool requiredOnly)
    {
        if (!IsVisible) return 0;
        ref double? cached = ref (requiredOnly ? ref _minimumInlineWidth : ref _preferredInlineWidth);
        if (DirectHost?.KeepsActionFit == true && cached is { } held) return held;
        double width = MeasureNaturalInlineWidth(requiredOnly);
        cached = width;
        return width;
    }

    private double MeasureNaturalInlineWidth(bool requiredOnly)
    {
        ApplyTemplate();
        Control[] items = GeneratedItems;
        if (items.Length == 0) return 0;
        double moreWidth = MoreWidth();
        MeasuringActions = true;
        ActionWidth[] widths;
        try
        {
            widths = GetActionWidths(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
            if (UsesLabelPlan)
            {
                ToolbarSpacePlan plan = GetSpacePlan(widths, moreWidth);
                return plan.FixedWidth + (requiredOnly ? plan.Needs[0] : plan.Needs[^1]);
            }
        }
        finally { MeasuringActions = false; }
        double width = 0;
        Control? previous = null;
        int overflowable = 0;
        int singleIndex = -1;
        Control? single = null;
        for (int i = 0; i < items.Length; i++)
        {
            Control item = items[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            bool canReturnInline = ToolBar.GetOverflowMode(item) != OverflowMode.Always || item.GetValue(PreferOverflowProperty);
            if (IsRequiredInline(item) || (!requiredOnly && canReturnInline))
            {
                width += ActionToolBarPanel.LeadingGap(previous, item) + (requiredOnly ? widths[i].Icon : widths[i].Text);
                previous = item;
            }
            else
            {
                overflowable++;
                single = item;
                singleIndex = i;
            }
        }
        if (overflowable == 0) return width;
        double menuSlot = ActionOverflowLayout.MenuSlot(true, width, moreWidth);
        if (overflowable == 1 && single is { } action && !IsExplicitMenuAction(action))
        {
            ActionWidth singleWidth = widths[singleIndex];
            double gap = ActionToolBarPanel.LeadingGap(previous, action);
            return width + (requiredOnly ? Math.Min(menuSlot, gap + singleWidth.Icon) : gap + singleWidth.Text);
        }
        return width + menuSlot;
    }

    private bool _overflowShown;
    /// <summary>
    /// How many eligible actions the panel projects into "More" after visibility/context filtering and view omission.
    /// Disabled actions remain entries under the existing explanatory-state policy. Zero entries hides the affordance
    /// and closes its popup immediately; the pseudo-class and accessible count follow the same projection.
    /// </summary>
    internal void SetOverflow(int count, Control? single = null, bool repairFocus = true)
    {
        bool hasItems = count > 0 || OverflowContextMenu != null;
        ToggleButton? more = More;
        bool leavingMore = repairFocus && !hasItems && more != null
            && (more.IsKeyboardFocusWithin || OverflowHost?.IsKeyboardFocusWithin == true);
        Control? focusTarget = null;
        if (leavingMore && OverflowHost is { } overflow)
            focusTarget = _lastOverflowFocus is { IsVisible: true } previous && _generatedItems.Contains(previous)
                && !IsOmitted(previous) ? previous
                : overflow.Children.FirstOrDefault(item => item.IsVisible && item.IsEffectivelyEnabled && item.Focusable && !IsOmitted(item));
        // The custom panel owns overflow, not Ursa's built-in panel. Drive the toggle from that same count,
        // including when the last item becomes hidden while reparented into a closed popup.
        more?.SetCurrentValue(IsVisibleProperty, hasItems);
        if (_overflowShown != hasItems || PseudoClasses.Contains(PC_Overflow) != hasItems)
        {
            _overflowShown = hasItems;
            PseudoClasses.Set(PC_Overflow, hasItems);
        }
        Control? action = OverflowContextMenu == null && count == 1 && single != null && !IsExplicitMenuAction(single) ? single : null;
        if (count != _overflowCount || action != null || _singleOverflowAction != null)
        {
            _overflowCount = count;
            _singleOverflowAction = action;
            RefreshOverflowLabel();
        }
        if (!hasItems)
        {
            more?.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            if (_popup != null) _popup.IsOpen = false;
        }
        if (leavingMore)
            QueueAvailableActionFocus(focusTarget ?? more, WorkspaceFocusInput.ForTransfer(more));
    }

    internal bool Moving(Control control, bool toOverflow)
    {
        if (HasLayoutSlot) CloseDisplacedActionPopups(control);
        Control presentation = IsInOverflow(control) ? OverflowPresentation(control) : control;
        if (!presentation.IsKeyboardFocusWithin) return false;
        Control focused = TopLevel.GetTopLevel(presentation)?.FocusManager?.GetFocusedElement() as Control ?? control;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused);
        _lastOverflowFocus = control;
        // Closing the old popup before reparenting prevents a still-open Always
        // overflow from retaining focus in a different popup root. Other actions
        // remain available behind the same More toggle.
        if (!toOverflow && More?.IsChecked == true) More.IsChecked = false;
        Control? target = toOverflow ? More : ReferenceEquals(presentation, control) ? focused : control;
        if (target == null) return false;
        int revision = ++_focusRepairRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _focusRepairRevision) return;
            object? current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            // Reparenting may clear focus or return it to More. An explicit focus
            // move to any other control wins over this queued layout repair.
            if (current != null && !ReferenceEquals(current, focused) && !ReferenceEquals(current, More)) return;
            if (target.IsEffectivelyVisible && target.IsEffectivelyEnabled && TopLevel.GetTopLevel(target) != null)
                target.Focus(method);
            else QueueAvailableActionFocus(control, method);
        }, DispatcherPriority.Loaded);
        return true;
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        DirectHost?.HoldActionFit();
        More?.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(More);
        Dispatcher.UIThread.Post(() =>
        {
            if (More?.IsChecked == true && OverflowHost is { IsKeyboardFocusWithin: false })
                OverflowFocusTargets().FirstOrDefault(c => c.IsVisible && c.IsEffectivelyEnabled && c.Focusable)?.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        More?.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        ResumeActionFit();
    }

    private void OnOverflowActionClick(object? sender, RoutedEventArgs e)
    {
        // A columns action opens a nested ContextMenu; keep its parent popup.
        // A dialog/gallery action owns its new focus, so closing must not steal it.
        // A split button's arrow opens its flyout menu from inside the overflow; keep the parent popup too.
        if (e.Source is Button { Flyout: null } button && button.ContextMenu?.IsOpen != true && More != null
            && !(button.TemplatedParent is SplitButton && button.Name == "PART_SecondaryButton"))
            CloseOverflowAfterActivation(button);
    }

    private void CloseOverflowAfterActivation(Control action)
    {
        if (More is not { IsChecked: true } more) return;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(action);
        more.IsChecked = false;
        IInputElement? focus = TopLevel.GetTopLevel(more)?.FocusManager?.GetFocusedElement();
        if (more.IsEffectivelyVisible && (focus == null || focus is Visual visual && !visual.IsAttachedToVisualTree()))
            more.Focus(method);
    }

    private void OnOverflowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || OverflowHost == null || CascadingMenu.OwnsKey(e)) return;
        OverflowKeyDown?.Invoke(this, e);
        if (e.Handled) return;
        // The submenu owns its own navigation while open, and Alt+Down opens its options.
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            if (More is { } more)
            {
                _lastOverflowFocus = _generatedItems.FirstOrDefault(item =>
                    OverflowPresentation(item).IsKeyboardFocusWithin) ?? _lastOverflowFocus;
                // Move focus before closing the popup can restore it without the keyboard modality.
                more.Focus(NavigationMethod.Tab);
                more.IsChecked = false;
            }
            e.Handled = true; return;
        }
        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
        Control[] items = OverflowFocusTargets().Where(c => c.IsVisible && c.IsEffectivelyEnabled && c.Focusable).ToArray();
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
    private bool[] _plannedShown = Array.Empty<bool>();
    private bool[] _plannedLabels = Array.Empty<bool>();
    private readonly ActionOverflowLayout.FitScratch _fitScratch = new();
    private (double Width, long Revision, long InputsRevision, double Scale, double Margin, double MoreWidth)? _lastFit;
    private ActionToolBar.ActionWidth[]? _lastFitWidths;
    private (double Width, double HeaderWidth, long InputsRevision)? _popupFit;
    private readonly List<(Control Item, Rect Slot)> _arrangedActions = new();
    private double _fittedWidth;
    private double _measuredHeight;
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
        if (!owner.UsesLabelPlan && count == 1 && remaining is { } single && ToolBar.GetOverflowMode(single) == OverflowMode.Always
            && !single.GetValue(ActionToolBar.PreferOverflowProperty) && !ActionToolBar.IsExplicitMenuAction(single)) count = 0;
        owner.SetOverflow(count, remaining);
    }

    internal void HoldActionFit()
    {
        if (_popupFit == null && _lastFit != null && double.IsFinite(_arrangedWidth) && Owner is { } owner)
            _popupFit = (_arrangedWidth, owner.HeaderActionWidth, owner.ActionInputsRevision);
    }

    internal bool KeepsActionFit => _lastFit is { } fit && Owner is { } owner
        && (owner.HasLayoutSlot
            ? owner.HoldsInlineActionAnchor || owner.HoldsActionProjection && SameSlot(fit.Width, LayoutSlot(owner))
            : owner.HoldsActionProjection || _popupFit != null && !NeedsPopupRefit(owner));

    private double LayoutSlot(ActionToolBar owner) =>
        owner.FitToArrangedWidth || !double.IsFinite(_measureWidth) ? _arrangedWidth : _measureWidth;

    private static bool SameSlot(double first, double second) =>
        first == second || Math.Abs(first - second) <= SlotTolerance;

    private bool NeedsPopupRefit(ActionToolBar owner)
    {
        if (_popupFit is not { } fit) return false;
        if (owner.HasLayoutSlot) return !KeepsActionFit;
        if (owner.HoldsActionProjection) return false;
        // A PageHeader's auto column can keep the old arranged width while More is open.
        return fit.InputsRevision != owner.ActionInputsRevision || fit.HeaderWidth != owner.HeaderActionWidth
            || PopupWidthChanged(owner, fit.Width);
    }

    private bool PopupWidthChanged(ActionToolBar owner, double previousWidth)
    {
        // Grid can probe a different width during dismissal. Use the actual arranged slot
        // and reserve extra room only when bringing actions or labels back.
        double margin = owner.UsesLabelPlan
            ? ToolbarLabelTiers.LabelReturnRoom : Math.Max(owner.OverflowHysteresis, ToolbarLabelTiers.OverflowReturnRoom);
        if (double.IsFinite(owner.Width) && double.IsFinite(_measureWidth)) return !SameSlot(previousWidth, _measureWidth);
        return _arrangedWidth + SlotTolerance < previousWidth
            || _arrangedWidth - previousWidth > Math.Max(SlotTolerance, margin);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        ActionToolBar? owner = Owner;
        if (owner == null) return base.MeasureOverride(availableSize);
        MeasurePassCount++;
        owner.DirectHost = this;
        _measureWidth = Math.Min(availableSize.Width, owner.HeaderActionWidth);
        if (_slotCorrection is { } correction && correction.Constraint != _measureWidth) _slotCorrection = null;
        double width = _measureWidth;
        if (owner.FitToArrangedWidth)
        {
            // Some parents probe at a width other than the slot they will arrange.
            width = _arrangedWidth;
        }
        else if (owner.FillAvailableWidth)
        {
            // The archive grids supply the action slot during measure. Keep that budget
            // during unbounded probes so a projection cannot size its own input.
            if (!double.IsFinite(width)) width = _lastFit?.Width ?? width;
        }
        else
        {
            width = _slotCorrection?.Slot ?? width;
            if (!double.IsFinite(width)) width = _arrangedWidth;
        }
        if (!owner.HasLayoutSlot && owner.UsesArrangedWidthForOpenOverflow && double.IsFinite(_arrangedWidth)) width = _arrangedWidth;
        owner.MeasuringActions = true;
        try
        {
            // A natural-width probe must not replace the projection of a stretched row.
            bool probing = owner.FitToMeasuredSlot && !double.IsFinite(_measureWidth);
            if (KeepsActionFit || _lastFit != null && (probing || owner.AwaitDockLayout?.Invoke() == true))
            {
                foreach ((Control item, Rect slot) in _arrangedActions)
                    if (item.IsVisible && !item.IsMeasureValid) item.Measure(slot.Size);
                _separatorLayer.Measure(Size.Infinity);
                double desired = double.IsFinite(_measureWidth) ? _measureWidth : width;
                return new Size(owner.FillAvailableWidth && double.IsFinite(desired) ? desired : _fittedWidth, _measuredHeight);
            }
            if (_popupFit is { } fit)
            {
                // PageHeader supplies the finite budget. Its auto column can
                // still be arranged to the old, menu-sized projection.
                if (!owner.HasLayoutSlot && double.IsNaN(owner.Width) && !double.IsFinite(owner.HeaderActionWidth)
                    && PopupWidthChanged(owner, fit.Width)) width = _arrangedWidth;
                _popupFit = null;
            }
            Control[] items = owner.GeneratedItems;
            Size more = owner.MeasureMore();
            _moreSlot = more.Width;
            bool canFit = !owner.HasLayoutSlot || double.IsFinite(width) && !probing;
            if (canFit && FitActions(owner, items, width, _moreSlot)) ApplyProjection(owner, items);
            Size measured = MeasureProjection(owner, more);
            if (canFit && owner.RecordInlineActionWidths(measured.Width)
                && (owner.UsesLabelPlan || measured.Width > width + SlotTolerance))
            {
                // A styled face can also be smaller than its estimate after a language
                // change. Let eligible actions use that room in this same measure.
                FitActions(owner, items, width, _moreSlot, correctMetrics: true);
                ApplyProjection(owner, items);
                measured = MeasureProjection(owner, more);
                if (owner.RecordInlineActionWidths(measured.Width) && owner.UsesLabelPlan)
                {
                    // The corrected projection can bring a new face out of More.
                    // Use its real width before settling the labels at this slot.
                    FitActions(owner, items, width, _moreSlot, correctMetrics: true);
                    ApplyProjection(owner, items);
                    measured = MeasureProjection(owner, more);
                    owner.RecordInlineActionWidths(measured.Width);
                }
            }
            if (canFit) _fittedWidth = measured.Width;
            _separatorLayer.Measure(Size.Infinity);
            _measuredHeight = measured.Height;
            double desiredWidth = double.IsFinite(_measureWidth) ? _measureWidth : width;
            return new Size(owner.FillAvailableWidth && double.IsFinite(desiredWidth) ? desiredWidth : measured.Width, measured.Height);
        }
        finally { owner.MeasuringActions = false; }
    }

    private Size MeasureProjection(ActionToolBar owner, Size more)
    {
        bool showMore = owner.OverflowContextMenu != null || _overflow.Count > 0;
        double height = showMore ? more.Height : 0;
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
        return new Size(inlineWidth + ActionOverflowLayout.MenuSlot(showMore, inlineWidth, _moreSlot), height);
    }

    private bool FitActions(ActionToolBar owner, Control[] items, double width, double moreWidth, bool correctMetrics = false)
    {
        double scale = TopLevel.GetTopLevel(owner)?.RenderScaling ?? 1;
        long revision = owner.LayoutRevision;
        long inputsRevision = owner.ActionInputsRevision;
        double hysteresis = owner.OverflowHysteresis;
        if (!correctMetrics && _lastFit is { } previous && SameSlot(previous.Width, width)
            && previous.InputsRevision == inputsRevision && previous.Scale == scale
            && previous.Margin == hysteresis && previous.MoreWidth == moreWidth)
        {
            if (previous.Revision == revision) return false;
            // Docking can restyle a control without moving it or changing its
            // inline widths. Keep the existing projection if those inputs agree.
            if (_lastFitWidths is { } fitted && owner.GetActionWidths(scale).AsSpan().SequenceEqual(fitted))
            {
                _lastFit = (previous.Width, revision, inputsRevision, scale, hysteresis, moreWidth);
                return false;
            }
        }
        ActionToolBar.ActionWidth[] widths = owner.GetActionWidths(scale);
        owner.LabelDecisionWidth = width;
        EnsureScratch(items.Length);
        double margin = owner.UsesLabelPlan ? Math.Max(hysteresis, ToolbarLabelTiers.OverflowReturnRoom) : hysteresis;
        for (int i = 0; i < items.Length; i++)
            _visible[i] = items[i].IsVisible && !ActionToolBar.IsOmitted(items[i]);
        LoadPlacement(owner, items, margin);
        if (owner.UsesLabelPlan)
        {
            if (_plannedShown.Length < items.Length)
            {
                _plannedShown = new bool[items.Length];
                _plannedLabels = new bool[items.Length];
            }
            owner.ApplySpaceLabels(owner.GetSpacePlan(widths, moreWidth), width, _plannedShown, _plannedLabels, _returning, margin);
        }

        FitPassCount++;
        if (owner.UsesLabelPlan)
        {
            for (int i = 0; i < items.Length; i++) _overflowed[i] = _visible[i] && !_plannedShown[i];
        }
        else
        {
            for (int i = 0; i < items.Length; i++) _itemWidths[i] = widths[i].Text;
            ActionOverflowLayout.Fit(items.Length, _itemWidths, _groups, _segments, _modes, _visible,
                width, moreWidth, owner.PrioritizedOverflow ? _priorities : null,
                _overflowed, _order, _preferred, _returning, margin, _fitScratch);
            RestoreSingleIfFits(items, width, margin);
        }
        _lastFit = (width, revision, inputsRevision, scale, hysteresis, moreWidth);
        _lastFitWidths = widths;
        return true;
    }

    private void LoadPlacement(ActionToolBar owner, Control[] items, double reentryMargin)
    {
        for (int i = 0; i < items.Length; i++)
        {
            Control item = items[i];
            OverflowMode mode = ActionToolBar.IsRequiredInline(item) ? OverflowMode.Never : ToolBar.GetOverflowMode(item);
            _modes[i] = mode;
            _preferred[i] = _visible[i] && mode == OverflowMode.Always && item.GetValue(ActionToolBar.PreferOverflowProperty);
            _returning[i] = _visible[i] && reentryMargin > 0 && _overflow.Contains(item)
                && (mode == OverflowMode.AsNeeded || _preferred[i]);
            _groups[i] = ActionToolBar.GetGroup(item);
            _segments[i] = IsSegment(item);
            if (owner.PrioritizedOverflow) _priorities[i] = ActionToolBar.GetOverflowPriority(item);
        }
    }

    private void RestoreSingleIfFits(Control[] items, double available, double margin)
    {
        int count = 0, single = -1;
        for (int i = 0; i < items.Length && count < 2; i++)
            if (_overflowed[i]) { single = i; count++; }
        if (count == 1 && !ActionToolBar.IsExplicitMenuAction(items[single]))
        {
            double room = available - (_returning[single] ? margin : 0);
            ActionOverflowLayout.RestoreSingle(items.Length, single, _itemWidths[single], room,
                _itemWidths, _groups, _segments, _visible, _overflowed);
        }
    }

    private void ApplyProjection(ActionToolBar owner, Control[] items)
    {
        if (owner.OverflowHost is not Panel popup) return;
        _overflow.Clear();
        for (int i = 0; i < items.Length; i++)
        {
            if (_overflowed[i]) _overflow.Add(items[i]);
        }
        bool repairedFocus = false;
        int directIndex = 0, popupIndex = 0, omittedIndex = 0;
        foreach (Control item in items)
        {
            bool omitted = ActionToolBar.IsOmitted(item);
            bool overflow = !omitted && _overflow.Contains(item);
            Control presentation = owner.OverflowPresentation(item);
            if (!ReferenceEquals(presentation, item))
            {
                if (overflow)
                {
                    if (!popup.Children.Contains(presentation))
                    {
                        repairedFocus |= owner.Moving(item, toOverflow: true);
                        Children.Remove(item);
                        if (!owner.OmittedHost.Children.Contains(item)) owner.OmittedHost.Children.Add(item);
                    }
                    Place(popup, presentation, popupIndex++);
                    MarkReduced(item, true);
                    continue;
                }
                if (popup.Children.Contains(presentation))
                {
                    repairedFocus |= owner.Moving(item, toOverflow: omitted);
                    popup.Children.Remove(presentation);
                }
            }
            Panel destination = omitted ? owner.OmittedHost : overflow ? popup : this;
            int index = omitted ? omittedIndex++ : overflow ? popupIndex++ : directIndex++;
            int currentIndex = destination.Children.IndexOf(item);
            if (currentIndex < 0)
            {
                repairedFocus |= owner.Moving(item, overflow || omitted);
                Children.Remove(item); popup.Children.Remove(item); owner.OmittedHost.Children.Remove(item);
                destination.Children.Insert(Math.Min(index, destination.Children.Count), item);
                MarkReduced(item, overflow || omitted);
            }
            else if (currentIndex != index) destination.Children.Move(currentIndex, index);
        }
        if (owner.UsesLabelPlan) owner.PresentSpaceLabels(_plannedLabels);
        owner.SetOverflow(_overflow.Count, _overflow.Count == 1 ? _overflow.First() : null,
            repairFocus: !repairedFocus);

        static void Place(Panel destination, Control control, int index)
        {
            int current = destination.Children.IndexOf(control);
            if (current < 0) destination.Children.Insert(Math.Min(index, destination.Children.Count), control);
            else if (current != index) destination.Children.Move(current, index);
        }
    }

    internal double MoreOffset { get; private set; }
    internal double ArrangedMoreWidth { get; private set; }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ActionToolBar? owner = Owner;
        if (owner?.OverflowHost == null) return base.ArrangeOverride(finalSize);
        bool hasArranged = double.IsFinite(_arrangedWidth);
        _arrangedWidth = finalSize.Width;
        if (owner.FitToArrangedWidth && _lastFit == null)
        {
            QueueFitCorrection();
            return finalSize;
        }
        if (hasArranged && !owner.FitToMeasuredSlot && NeedsPopupRefit(owner)) QueueFitCorrection();
        // Keep the prior slots through dismissal while the popup fit remains valid.
        bool keepPositions = KeepsActionFit;
        if (hasArranged && keepPositions)
        {
            foreach ((Control item, Rect slot) in _arrangedActions)
                if (item.IsVisible) item.Arrange(slot);
            _separatorLayer.Arrange(new Rect(finalSize));
            return finalSize;
        }
        // A measure probe can differ from the final slot in either direction.
        if (NeedsSlotCorrection()) QueueFitCorrection();
        // One horizontal row with the bar's own gaps (the measure counted the same ones): the item gap between neighbours, the group gap
        // where a new group starts (the line stands in its middle), none between two joined segments and none at either end.
        // A trailing joined stretch group (ActionToolBar.Stretch) fills the free room at the end, before "More" when shown.
        _shown.Clear();
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            _shown.Add(child);
        }
        int run = StretchRunStart(_shown);
        double natural = 0;
        Control? last = null;
        foreach (Control child in _shown) { natural += LeadingGap(last, child) + child.DesiredSize.Width; last = child; }
        // Reserve the popup host inside the shared slot.
        bool showMore = owner.More?.IsVisible == true;
        double previousMoreWidth = ArrangedMoreWidth, previousMoreOffset = MoreOffset;
        ArrangedMoreWidth = showMore ? _moreSlot : 0;
        double moreWidth = ActionOverflowLayout.MenuSlot(showMore, natural, ArrangedMoreWidth);
        double right = Math.Max(0, finalSize.Width - moreWidth);
        int stretchedCount = _shown.Count - run;
        if (run >= 0 && right > natural)
        {
            if (_stretched.Length < stretchedCount) _stretched = new double[Math.Max(stretchedCount, 4)];
            double span = right - natural;
            for (int i = 0; i < stretchedCount; i++) span += _shown[run + i].DesiredSize.Width;
            StretchShown(span, _shown, run, _stretched);
        }
        else run = -1;
        // The trailing End run (ActionToolBar.End) docks to the right edge when there is spare room and no stretch group took it.
        int endRun = -1;
        double endShift = 0;
        if (run < 0 && _shown.Count > 0)
        {
            if (_ends.Length < _shown.Count) _ends = new bool[Math.Max(_shown.Count, 8)];
            for (int i = 0; i < _shown.Count; i++) _ends[i] = ActionToolBar.IsEnd(_shown[i]);
            endRun = EndRunStart(new ArraySegment<bool>(_ends, 0, _shown.Count));
            // Layout controls remain right-aligned when every primary action is hidden or omitted.
            if (endRun >= 0) endShift = EndShift(right, natural);
        }
        double x = 0;
        // The chrome and the items presenter share an arrange slot. Insert the popup button
        // just before the view controls, or keep it at the edge for a bar without end items.
        MoreOffset = showMore && _shown.Count == 0 ? right - ItemGap : right;
        Control? previous = null;
        _arrangedActions.Clear();
        for (int index = 0; index < _shown.Count; index++)
        {
            Control child = _shown[index];
            x += LeadingGap(previous, child);
            if (index == endRun)
            {
                x += endShift;
                MoreOffset = x - LeadingGap(previous, child) - (previous == null ? 0 : endShift);
                x += moreWidth;
            }
            double width = run >= 0 && index >= run ? _stretched[index - run] : child.DesiredSize.Width;
            Rect slot = new(x, 0, width, finalSize.Height);
            child.Arrange(slot);
            _arrangedActions.Add((child, slot));
            x += width;
            previous = child;
        }
        _shown.Clear();
        if (previousMoreWidth != ArrangedMoreWidth || (showMore && Math.Abs(previousMoreOffset - MoreOffset) > SlotTolerance))
            owner.ArrangeMorePlacement();
        if (owner.HoldsActionProjection) HoldActionFit();
        UpdateGroupSeparators();
        _separatorLayer.Arrange(new Rect(finalSize));
        return finalSize;
    }

    internal const double SlotTolerance = 0.5;

    private bool NeedsSlotCorrection()
    {
        if (Owner is not { } owner || !double.IsFinite(_arrangedWidth)) return false;
        if (owner.FitToMeasuredSlot) return false;
        if (owner.FitToArrangedWidth) return _lastFit is not { } last || !SameSlot(last.Width, _arrangedWidth);
        return _lastFit is { } fit
            && (_slotCorrection is not { } correction || Math.Abs(_arrangedWidth - correction.Slot) > SlotTolerance)
            && (owner.UsesArrangedWidthForOpenOverflow
                ? Math.Abs(_arrangedWidth - fit.Width) > SlotTolerance
                : !owner.FillAvailableWidth && _arrangedWidth + SlotTolerance < _fittedWidth);
    }

    private void QueueFitCorrection()
    {
        if (_slotCheckQueued) return;
        _slotCheckQueued = true;
        Dispatcher.UIThread.Post(ApplyFitCorrection, DispatcherPriority.Loaded);
    }

    private void ApplyFitCorrection()
    {
        _slotCheckQueued = false;
        if (!this.IsAttachedToVisualTree() || Owner is not { } owner) return;
        bool refitAfterPopup = NeedsPopupRefit(owner);
        if (_popupFit != null && !refitAfterPopup) return;
        bool correctSlot = NeedsSlotCorrection();
        if (correctSlot && !owner.FitToArrangedWidth) _slotCorrection = (_measureWidth, _arrangedWidth);
        if (!correctSlot && !refitAfterPopup && _lastFit?.Revision == owner.LayoutRevision) return;
        InvalidateMeasure();
    }

    /// <summary>Whether a line stands between two neighbouring shown items of these groups (the one rule of the bar's separators).</summary>
    public static bool StartsNewGroup(int previousGroup, int group) => previousGroup != group;

    /// <summary>The indexes of the items in <paramref name="groups"/> in front of which a line stands, given which of them are <paramref name="shown"/> on the bar itself.</summary>
    public static IReadOnlyList<int> GroupStarts(IReadOnlyList<int> groups, IReadOnlyList<bool> shown)
    {
        List<int> starts = new();
        int previous = -1;
        for (int index = 0; index < groups.Count; index++)
        {
            if (!shown[index]) continue;
            if (previous >= 0 && StartsNewGroup(groups[previous], groups[index])) starts.Add(index);
            previous = index;
        }
        return starts;
    }

    /// <summary>The lines between groups on the bar now (left edge x, top, width, height in the panel), in order (tests and smokes).</summary>
    internal IReadOnlyList<Rect> GroupSeparators => _separators;

    // The line stands in the middle of the group gap that precedes the first item of the next group (ActionToolBarPanel.GroupGap),
    // centred on the row; only visible items of the bar itself count.
    private void UpdateGroupSeparators()
    {
        _lines.Clear();
        Control? previous = null;
        foreach (Control child in Children)
        {
            if (!child.IsVisible || child.Bounds.Width <= 0) continue;
            if (previous != null && StartsNewGroup(ActionToolBar.GetGroup(previous), ActionToolBar.GetGroup(child)))
            {
                double start = previous.Bounds.Right;
                if (Owner?.More is { IsVisible: true } && MoreOffset >= start && MoreOffset < child.Bounds.X)
                    start = Math.Min(child.Bounds.X, MoreOffset + ArrangedMoreWidth);
                double gap = child.Bounds.X - start;
                // A docked End run stands apart by the free room itself: the empty strip needs no line in its middle.
                if (ActionToolBar.IsEnd(child) && !ActionToolBar.IsEnd(previous) && gap > GroupGap + 0.5)
                { previous = child; continue; }
                double x = Math.Round(start + (gap - GroupSeparatorThickness) / 2);
                double height = Math.Min(GroupSeparatorHeight, Math.Max(child.Bounds.Height, previous.Bounds.Height));
                double top = child.Bounds.Y + (Math.Max(child.Bounds.Height, previous.Bounds.Height) - height) / 2;
                _lines.Add(new Rect(x, top, GroupSeparatorThickness, height));
            }
            previous = child;
        }
        if (_lines.SequenceEqual(_separators)) return;
        _separators.Clear();
        _separators.AddRange(_lines);
        _separatorLayer.InvalidateVisual();
    }

    private IBrush? SeparatorBrush()
    {
        if (this.TryFindResource(DesignTokenKeys.LineStrong, ActualThemeVariant, out object? found) && found is IBrush line)
            return line;
        return this.TryFindResource("Workspace.Border", ActualThemeVariant, out found) ? found as IBrush : null;
    }

    private void RefreshSeparatorBrush() => _separatorLayer.Fill = SeparatorBrush();

    // Panel seals Render. This visual stays after the items and paints their separators.
    private sealed class GroupSeparatorLayer : Control
    {
        private readonly IReadOnlyList<Rect> _lines;
        private TopLevel? _scaleOwner;

        public static readonly StyledProperty<IBrush?> FillProperty =
            AvaloniaProperty.Register<GroupSeparatorLayer, IBrush?>(nameof(Fill));
        static GroupSeparatorLayer() => AffectsRender<GroupSeparatorLayer>(FillProperty);
        public GroupSeparatorLayer(IReadOnlyList<Rect> lines)
        {
            _lines = lines;
            IsHitTestVisible = false;
        }
        public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _scaleOwner = TopLevel.GetTopLevel(this);
            if (_scaleOwner != null) _scaleOwner.ScalingChanged += OnScalingChanged;
            InvalidateVisual();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_scaleOwner != null) _scaleOwner.ScalingChanged -= OnScalingChanged;
            _scaleOwner = null;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnScalingChanged(object? sender, EventArgs e) => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            if (Fill is not { } brush) return;
            double hairline = DesignTokenContract.PhysicalHairlineDip(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0);
            using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                foreach (Rect line in _lines)
                {
                    double width = Math.Min(line.Width, hairline);
                    context.FillRectangle(brush, new Rect(line.X + (line.Width - width) / 2, line.Y, width, line.Height));
                }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The saved-media tab reuses the panel after the old popup and its children were detached.
        // Measure the inline templates in the current host before placing actions again.
        Owner?.InvalidateLabelWidths();
        ActualThemeVariantChanged += OnThemeChanged;
        RefreshSeparatorBrush();
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RefreshSeparatorBrush();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        _lastFit = null;
        _popupFit = null;
        _arrangedActions.Clear();
        _slotCorrection = null;
        _arrangedWidth = double.PositiveInfinity;
        // Return popup children before a template or host is discarded.
        if (Owner?.OverflowHost is Panel popup)
            foreach (Control item in popup.Children.ToArray())
            {
                popup.Children.Remove(item);
                if (item is CascadingMenu) continue;
                Children.Add(item);
                MarkReduced(item, false);
            }
        if (Owner is { } owner)
            foreach (Control item in owner.OmittedHost.Children.ToArray()) { owner.OmittedHost.Children.Remove(item); Children.Add(item); MarkReduced(item, false); }
        base.OnDetachedFromVisualTree(e);
    }
}

public static class ActionOverflowLayout
{
    internal static double MenuSlot(bool hasMenu, double directWidth, double moreWidth) => hasMenu
        ? directWidth > 0 ? moreWidth : Math.Max(0, moreWidth - ActionToolBarPanel.ItemGap)
        : 0;

    // The last action can use the space released by the menu, including its leading gap.
    // Try its text first, then its icon, without changing any of the other placements.
    internal static double RestoreSingle(int count, int action, double compactWidth, double available,
        double[] widths, int[] groups, bool[] segments, bool[] visible, bool[] overflow)
    {
        double fullWidth = widths[action];
        overflow[action] = false;
        double direct = BarWidth(count, widths, groups, segments, visible, overflow);
        if (direct <= available) return direct;
        direct -= fullWidth - compactWidth;
        if (direct <= available)
        {
            widths[action] = compactWidth;
            return direct;
        }
        overflow[action] = true;
        return direct;
    }

    // Prefix counts of items already on the bar support predecessor/successor queries when a group is tried.
    internal sealed class FitScratch
    {
        private int[] _tree = [];
        internal readonly record struct Unit(int Start, int End, double Width, int Count, bool Returning);
        internal Unit[] Units { get; private set; } = [];
        private int _length;

        internal void Reset(int count)
        {
            if (_tree.Length <= count)
            {
                _tree = new int[count + 1];
                Units = new Unit[count];
            }
            else Array.Clear(_tree, 0, count + 1);
            _length = count;
        }

        internal void Add(int index)
        {
            for (int i = index + 1; i <= _length; i += i & -i) _tree[i]++;
        }

        internal int Before(int index)
        {
            int sum = 0;
            for (int i = index; i > 0; i -= i & -i) sum += _tree[i];
            return sum;
        }

        internal int Find(int rank)
        {
            int index = 0;
            int bit = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)_length);
            for (; bit > 0; bit >>= 1)
            {
                int next = index + bit;
                if (next > _length || _tree[next] >= rank) continue;
                rank -= _tree[next];
                index = next;
            }
            return index;
        }
    }

    // Rank determines who tries first. A group adds only its own widths and the gaps at its neighbours.
    internal static double Fit(int count, double[] widths, int[] groups, bool[] segments, OverflowMode[] modes,
        bool[] visible, double available, double moreWidth, int[]? priorities, bool[] overflow, int[] order,
        bool[] preferred, bool[] returning, double reentryMargin, FitScratch? scratch = null)
    {
        bool needsMenu = false, hasReturning = false;
        for (int i = 0; i < count; i++)
        {
            order[i] = i;
            overflow[i] = visible[i] && modes[i] == OverflowMode.Always && !preferred[i];
            needsMenu |= overflow[i];
            hasReturning |= returning[i] && (modes[i] == OverflowMode.AsNeeded || preferred[i]);
        }
        double direct = BarWidth(count, widths, groups, segments, visible, overflow);
        if (direct + MenuSlot(needsMenu, direct, moreWidth) + (hasReturning ? reentryMargin : 0) <= available) return direct;
        if (priorities != null) SortByPriority(count, priorities, order);

        FitScratch shown = scratch ?? new();
        shown.Reset(count);
        int hidden = 0, inline = 0;
        for (int i = 0; i < count; i++)
        {
            overflow[i] = visible[i] && modes[i] != OverflowMode.Never;
            if (overflow[i]) hidden++;
            else if (visible[i]) { inline++; shown.Add(i); }
        }
        for (int start = 0; start < count; start++)
        {
            if (!overflow[start]) continue;
            int end = UnitEnd(start, count, groups, segments, modes, visible, preferred);
            double width = 0;
            int previous = -1, members = 0;
            bool restores = false;
            for (int j = start; j <= end; j++)
            {
                if (!visible[j]) continue;
                width += Gap(previous, j) + widths[j];
                previous = j;
                members++;
                restores |= returning[j];
            }
            var unit = new FitScratch.Unit(start, end, width, members, restores);
            for (int j = start; j <= end; j++) if (visible[j]) shown.Units[j] = unit;
            start = end;
        }
        direct = BarWidth(count, widths, groups, segments, visible, overflow);
        Place(false);
        Place(true);
        return direct;

        double Gap(int before, int after) => before < 0 || after < 0 ? 0
            : ActionToolBarPanel.LeadingGap(segments[before], groups[before], segments[after], groups[after]);

        void Place(bool soft)
        {
            for (int k = 0; k < count; k++)
            {
                int i = order[k];
                if (!overflow[i] || (soft ? !preferred[i] : modes[i] != OverflowMode.AsNeeded)) continue;
                var (start, end, width, added, restores) = shown.Units[i];
                int before = shown.Before(start);
                int preceding = before > 0 ? shown.Find(before) : -1;
                int following = before < inline ? shown.Find(before + 1) : -1;
                double occupied = direct - Gap(preceding, following) + Gap(preceding, start) + width + Gap(end, following);
                if (occupied + MenuSlot(hidden > added, occupied, moreWidth) + (restores ? reentryMargin : 0) > available)
                    continue;
                direct = occupied;
                hidden -= added;
                inline += added;
                for (int j = start; j <= end; j++)
                {
                    if (!visible[j]) continue;
                    overflow[j] = false;
                    shown.Add(j);
                }
            }
        }
    }

    /// <summary>
    /// Which items go into "More". Never items always stay, Always items always move; AsNeeded items take the remaining
    /// width in item order, or by ascending <paramref name="priorities"/> (ties in item order) when given. The first one
    /// that does not fit and every later one in that order overflow, so what moves into "More" is always the tail.
    /// </summary>
    public static bool[] Resolve(IReadOnlyList<double> widths, IReadOnlyList<OverflowMode> modes,
        IReadOnlyList<bool> visible, double available, double moreWidth, IReadOnlyList<int>? priorities = null)
    {
        int count = widths.Count;
        double[] w = new double[count]; OverflowMode[] m = new OverflowMode[count]; bool[] v = new bool[count];
        int[]? p = priorities == null ? null : new int[count];
        for (int i = 0; i < count; i++)
        {
            w[i] = widths[i]; m[i] = modes[i]; v[i] = visible[i];
            if (p != null) p[i] = priorities![i];
        }
        bool[] result = new bool[count];
        Resolve(count, w, m, v, available, moreWidth, p, result, new int[count]);
        return result;
    }

    /// <summary>
    /// <see cref="Resolve(IReadOnlyList{double}, IReadOnlyList{OverflowMode}, IReadOnlyList{bool}, double, double, IReadOnlyList{int}?)"/>
    /// with the bar's gaps (<see cref="ActionToolBarPanel.LeadingGap(bool, int, bool, int)"/>): which items go into "More" and the width
    /// the items that stay take on the bar, gaps included. <paramref name="widths"/> are the items' own widths.
    /// </summary>
    public static (bool[] Overflow, double Width) ResolveSpaced(IReadOnlyList<double> widths, IReadOnlyList<int> groups, IReadOnlyList<bool> segments,
        IReadOnlyList<OverflowMode> modes, IReadOnlyList<bool> visible, double available, double moreWidth, IReadOnlyList<int>? priorities = null)
    {
        int count = widths.Count;
        double[] w = widths.ToArray(); int[] g = groups.ToArray(); bool[] s = segments.ToArray();
        OverflowMode[] m = modes.ToArray(); bool[] v = visible.ToArray(); int[]? p = priorities?.ToArray();
        bool[] result = new bool[count];
        double width = ResolveSpaced(count, w, g, s, m, v, available, moreWidth, p, result, new double[count], new double[count], new bool[count], new int[count]);
        return (result, width);
    }

    /// <summary>
    /// Allocation-free form of <see cref="ResolveSpaced(IReadOnlyList{double}, IReadOnlyList{int}, IReadOnlyList{bool}, IReadOnlyList{OverflowMode}, IReadOnlyList{bool}, double, double, IReadOnlyList{int}?)"/>
    /// for the toolbar panel; returns the width on the bar. The gap in front of an item depends on the shown item before it, which depends
    /// on what overflows: each pass counts every item with the largest gap it had so far against the items then on the bar, so the widths
    /// only grow, what overflows only grows, and the passes end; a prioritized bar whose middle item moved away is never underestimated.
    /// A final greedy pass then takes back the items that fit with the gaps they really have.
    /// A joined pair (a run of neighbouring visible segments of one group and one overflow mode, <see cref="JoinedSegments"/>) is one
    /// unit for every decision: its width is the sum of its members, its rank the best of theirs, and it stays or moves as a whole, so
    /// the bar never keeps half of a List|Table choice while the other half sits under "More".
    /// <paramref name="gaps"/> ends with the real gap of each item that stays (0 for the others); <paramref name="widths"/>,
    /// <paramref name="previous"/> and <paramref name="order"/> are scratch of at least <paramref name="count"/>.
    /// <paramref name="preferred"/> marks Always items that can return to the bar after the normal width race.
    /// <paramref name="reentryMargin"/> reserves extra space when a previously overflowed item returns.
    /// </summary>
    public static double ResolveSpaced(int count, double[] itemWidths, int[] groups, bool[] segments, OverflowMode[] modes, bool[] visible,
        double available, double moreWidth, int[]? priorities, bool[] result, double[] gaps, double[] widths, bool[] previous, int[] order, bool[]? preferred = null,
        double reentryMargin = 0)
    {
        // First guess: every visible item stands on the bar except the Always ones.
        for (int i = 0; i < count; i++) { previous[i] = visible[i] && modes[i] == OverflowMode.Always; gaps[i] = 0; }
        for (int pass = 0; pass <= count; pass++)
        {
            int last = -1;
            for (int i = 0; i < count; i++)
            {
                if (!visible[i]) { widths[i] = 0; continue; }
                double gap = last < 0 ? 0 : ActionToolBarPanel.LeadingGap(segments[last], groups[last], segments[i], groups[i]);
                gaps[i] = Math.Max(gaps[i], gap);
                widths[i] = itemWidths[i] + gaps[i];
                if (!previous[i]) last = i;
            }
            Resolve(count, widths, modes, visible, available, moreWidth, priorities, result, order, segments, groups);
            bool settled = true;
            for (int i = 0; i < count; i++)
                if (result[i] != previous[i]) { settled = false; previous[i] = result[i]; }
            if (settled) break;
        }
        // The loop above counted every item with the largest gap it ever had, so an item can be under "More" although it fits with the gap
        // it really has (a group start that fits at 8 but not at 16). One greedy pass takes such items back, in the order they would have
        // been kept (first overflowed item first, so what stays under More is still the tail) and stops at the first one that does not fit.
        // Each candidate is counted with the real gaps of the bar it would make, and More is counted while anything remains under it.
        // A joined pair comes back as a whole or not at all (its best-ranked member comes first in the order; the others then stand on
        // the bar already or the pass has stopped).
        RestoreFittingItems(false);
        // Work-view overflow is a soft preference. After placing normal tools, use any space left for these tools,
        // in keep-visible order. The menu still needs its space for fixed or remaining actions.
        if (preferred != null) RestoreFittingItems(true);
        return BarWidth(count, itemWidths, groups, segments, visible, result, gaps);

        void RestoreFittingItems(bool restorePreferred)
        {
            for (int k = 0; k < count; k++)
            {
                int i = order[k];
                if (!visible[i] || !result[i]) continue;
                if (restorePreferred)
                {
                    if (!preferred![i])
                    {
                        if (reentryMargin > 0 && modes[i] == OverflowMode.AsNeeded) break;
                        continue;
                    }
                }
                else if (modes[i] == OverflowMode.Always) continue;
                bool[]? unitPreferences = restorePreferred ? preferred : null;
                int start = UnitStart(i, groups, segments, modes, visible, unitPreferences);
                int end = UnitEnd(i, count, groups, segments, modes, visible, unitPreferences);
                SetUnit(start, end, visible, result, false);
                bool remaining = false;
                for (int j = 0; j < count; j++) if (visible[j] && result[j]) { remaining = true; break; }
                double required = BarWidth(count, itemWidths, groups, segments, visible, result)
                    + (remaining ? moreWidth : 0) + (restorePreferred ? reentryMargin : 0);
                if (required <= available) continue;
                SetUnit(start, end, visible, result, true);
                if (!restorePreferred || reentryMargin > 0) break;
            }
        }
    }

    // The width of the items that stay on the bar with their real gaps (no allocation).
    internal static double BarWidth(int count, double[] itemWidths, int[] groups, bool[] segments, bool[] visible, bool[] overflowed,
        double[]? gaps = null)
    {
        double total = 0;
        int shown = -1;
        for (int i = 0; i < count; i++)
        {
            bool direct = visible[i] && !overflowed[i];
            double gap = !direct || shown < 0 ? 0 : ActionToolBarPanel.LeadingGap(segments[shown], groups[shown], segments[i], groups[i]);
            if (gaps != null) gaps[i] = gap;
            if (!direct) continue;
            total += itemWidths[i] + gap;
            shown = i;
        }
        return total;
    }

    /// <summary>
    /// Whether the visible items <paramref name="previous"/> and <paramref name="item"/> (neighbours among the visible items) form one
    /// joined unit: both are segments of one group with one overflow mode. Items with different modes stay independent, because an
    /// explicit Never or Always of one item must not drag its neighbour along.
    /// </summary>
    public static bool JoinedSegments(int previous, int item, int[] groups, bool[] segments, OverflowMode[] modes) =>
        segments[previous] && segments[item] && groups[previous] == groups[item] && modes[previous] == modes[item];

    // The first and last index of the joined unit of item i (i itself when it stands alone); invisible items in between take no part.
    private static int UnitStart(int i, int[] groups, bool[] segments, OverflowMode[] modes, bool[] visible, bool[]? preferred = null)
    {
        int start = i;
        for (int j = i - 1; j >= 0; j--)
        {
            if (!visible[j]) continue;
            if (!JoinedSegments(j, start, groups, segments, modes) || preferred?[j] != preferred?[start]) break;
            start = j;
        }
        return start;
    }

    private static int UnitEnd(int i, int count, int[] groups, bool[] segments, OverflowMode[] modes, bool[] visible, bool[]? preferred = null)
    {
        int end = i;
        for (int j = i + 1; j < count; j++)
        {
            if (!visible[j]) continue;
            if (!JoinedSegments(end, j, groups, segments, modes) || preferred?[end] != preferred?[j]) break;
            end = j;
        }
        return end;
    }

    private static void SetUnit(int start, int end, bool[] visible, bool[] result, bool overflow)
    {
        for (int j = start; j <= end; j++) if (visible[j]) result[j] = overflow;
    }

    /// <summary>
    /// Allocation-free form for the toolbar panel: the first <paramref name="count"/> entries of the arrays are read and
    /// <paramref name="result"/> is overwritten. <paramref name="order"/> is scratch of at least <paramref name="count"/>.
    /// </summary>
    public static void Resolve(int count, double[] widths, OverflowMode[] modes, bool[] visible, double available,
        double moreWidth, int[]? priorities, bool[] result, int[] order) =>
        Resolve(count, widths, modes, visible, available, moreWidth, priorities, result, order, null, null);

    // With segments and groups, a joined unit (JoinedSegments) is decided once, at the place of its best-ranked member (lowest
    // priority, ties in item order: the member the stable sort puts first), with the sum of its members' widths; without them every
    // item is its own unit (the historical rule).
    private static void Resolve(int count, double[] widths, OverflowMode[] modes, bool[] visible, double available,
        double moreWidth, int[]? priorities, bool[] result, int[] order, bool[]? segments, int[]? groups)
    {
        double total = 0, requiredWidth = 0; bool forced = false;
        for (int i = 0; i < count; i++)
        {
            result[i] = false;
            order[i] = i;
            if (!visible[i]) continue;
            if (modes[i] == OverflowMode.Always) forced = true;
            else total += widths[i];
            if (modes[i] == OverflowMode.Never) requiredWidth += widths[i];
        }
        double budget = Math.Max(0, available - (forced || total > available ? moreWidth : 0));
        if (priorities != null) SortByPriority(count, priorities, order);
        bool spilling = false;
        for (int k = 0; k < count; k++)
        {
            int i = order[k];
            if (!visible[i] || modes[i] == OverflowMode.Never) continue;
            if (modes[i] == OverflowMode.Always) { result[i] = true; continue; }
            int start = i, end = i;
            if (segments != null && groups != null)
            {
                start = UnitStart(i, groups, segments, modes, visible);
                end = UnitEnd(i, count, groups, segments, modes, visible);
            }
            if (start == end)
            {
                if (spilling || requiredWidth + widths[i] > budget) result[i] = spilling = true;
                else requiredWidth += widths[i];
                continue;
            }
            int head = -1;
            double unit = 0;
            for (int j = start; j <= end; j++)
            {
                if (!visible[j]) continue;
                unit += widths[j];
                if (head < 0 || (priorities != null && priorities[j] < priorities[head])) head = j;
            }
            // The other members were (or will be) decided with their head.
            if (head != i) continue;
            if (spilling || requiredWidth + unit > budget) { SetUnit(start, end, visible, result, true); spilling = true; }
            else requiredWidth += unit;
        }
    }

    internal static void SortByPriority(int count, int[] priorities, int[] order)
    {
        // Stable insertion sort by (priority, item index): ties keep item order.
        for (int i = 1; i < count; i++)
        {
            int current = order[i], j = i - 1;
            while (j >= 0 && priorities[order[j]] > priorities[current]) { order[j + 1] = order[j]; j--; }
            order[j + 1] = current;
        }
    }
}
