using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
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
