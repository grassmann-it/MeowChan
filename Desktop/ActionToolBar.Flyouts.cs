using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
    private readonly Dictionary<Popup, Control> _openActionPopups = new();
    private Button? _pressedFlyoutAction;

    private static void ObserveFlyoutAnchors()
    {
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, change) =>
        {
            // Context menus, attached flyouts and cascades all ultimately use a Popup.
            if (change.NewValue is not true || popup.Child is ToolTip) return;
            Control? target = popup.PlacementTarget ?? popup.TemplatedParent as Control ?? popup.Parent as Control;
            if (target == null || FindActionAnchor(target) is not { } anchor) return;
            if (ReferenceEquals(popup, anchor.Toolbar._popup)) anchor.Toolbar.DirectHost?.HoldActionFit();
            else anchor.Toolbar.HoldPopupAnchor(popup, anchor.Action);
        });
        Button.IsPressedProperty.Changed.AddClassHandler<Button>((button, change) =>
        {
            if (FindActionAnchor(button) is not { } anchor) return;
            if (change.NewValue is true && (ReferenceEquals(anchor.Action, anchor.Toolbar.More) || HasFlyout(anchor.Action)))
            {
                anchor.Toolbar._pressedFlyoutAction = button;
                if (anchor.Toolbar.FitToArrangedWidth) anchor.Toolbar.DirectHost?.HoldActionFit();
            }
            else if (ReferenceEquals(anchor.Toolbar._pressedFlyoutAction, button))
            {
                anchor.Toolbar._pressedFlyoutAction = null;
                anchor.Toolbar.ResumeActionFit();
            }
        });
    }

    private static (ActionToolBar Toolbar, Control Action)? FindActionAnchor(Control target)
    {
        for (Control? control = target; control != null; control = control.GetVisualParent() as Control)
        {
            if (control.Parent is ActionToolBar owner && control.GetValue(IsActionItemProperty)) return (owner, control);
            if (control.TemplatedParent is ActionToolBar toolbar && ReferenceEquals(control, toolbar.More))
                return (toolbar, control);
            // A cascaded submenu lives in a separate popup tree. Its parent More popup already holds the projection.
            if (control is ActionToolBar bar && ReferenceEquals(control, target)) return (bar, control);
            if (control is ActionToolBar or TopLevel) break;
        }
        return null;
    }

    private void HoldPopupAnchor(Popup popup, Control action)
    {
        DirectHost?.HoldActionFit();
        if (!_openActionPopups.TryAdd(popup, action)) return;
        popup.Closed += OnActionPopupClosed;
    }

    private void OnActionPopupClosed(object? sender, EventArgs e)
    {
        Popup popup = (Popup)sender!;
        popup.Closed -= OnActionPopupClosed;
        _openActionPopups.Remove(popup);
        ResumeActionFit();
    }

    private void ResumeActionFit()
    {
        // A popup can close while its action is moving during an active fit.
        if (MeasuringActions) return;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

    internal bool HoldsActionProjection => _popup?.IsOpen == true
        || (_pressedFlyoutAction is { IsEffectivelyVisible: true, IsPressed: true } button
            && FindActionAnchor(button) is { } pressed && !IsOmitted(pressed.Action))
        || _openActionPopups.Any(entry => entry.Key.IsOpen
            && entry.Value.IsEffectivelyVisible && !IsOmitted(entry.Value))
        || _overflowMenus.Any(entry => entry.Value is { IsEffectivelyVisible: true, Row.IsSubMenuOpen: true }
            && !IsOmitted(entry.Key));

    internal bool HoldsInlineActionAnchor => DirectHost is { } host
        && _openActionPopups.Any(entry => entry.Key.IsOpen && entry.Value.IsEffectivelyVisible
            && host.Children.Contains(entry.Value) && !IsOmitted(entry.Value));

    private void CloseActionPopups()
    {
        _pressedFlyoutAction = null;
        if (_popup != null) _popup.IsOpen = false;
        foreach (Popup popup in _openActionPopups.Keys.ToArray()) popup.IsOpen = false;
    }

    private void CloseDisplacedActionPopups(Control action)
    {
        foreach (Popup popup in _openActionPopups.Where(entry => ReferenceEquals(entry.Value, action)).Select(entry => entry.Key).ToArray())
            popup.IsOpen = false;
    }

    private bool HasPopupAtMore => _openActionPopups.Any(entry => entry.Key.IsOpen && ReferenceEquals(entry.Value, More));

    /// <summary>Marks an item whose primary activation opens a popup through a command or click handler.</summary>
    public static readonly AttachedProperty<bool> OpensFlyoutProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("OpensFlyout");

    public static bool GetOpensFlyout(Control item) => item.GetValue(OpensFlyoutProperty);
    public static void SetOpensFlyout(Control item, bool value) => item.SetValue(OpensFlyoutProperty, value);

    internal static readonly AttachedProperty<bool> IsActionItemProperty =
        AvaloniaProperty.RegisterAttached<ActionToolBar, Control, bool>("IsActionItem");

    internal static bool HasFlyout(Control item) =>
        GetOpensFlyout(item) || FlyoutBase.GetAttachedFlyout(item) != null
        || item is Button { Flyout: not null } or SplitButton { Flyout: not null } or ComboBox;

    internal static bool ShowsFlyoutChevron(Control item) => HasFlyout(item)
        && (item is not Button button || !IsMore(button));

    internal static bool IsFlyoutProperty(AvaloniaProperty property) =>
        property == OpensFlyoutProperty || property == Button.FlyoutProperty
        || property == FlyoutBase.AttachedFlyoutProperty;

    private static bool IsMore(Button item) =>
        WorkspaceIcons.KeyOf(item.Content) == WorkspaceIcons.More
        || IconButtons.KeyOf(item) is WorkspaceIcons.More or "more-horizontal"
        || item.Content is "⋯" or "…";
}
