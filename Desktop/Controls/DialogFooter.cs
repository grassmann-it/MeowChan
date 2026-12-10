using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The one action footer of every dialog (modals plan MD1): status or progress on the left, then the actions in the platform's order
/// (<see cref="PlatformManners"/>: primary right-most on macOS and GNOME, primary left of Cancel on Windows and KDE). Three tiers: the
/// primary action (accent or danger), the secondary ones (default look), and the quiet leading actions (subtle) at the left edge. The buttons keep their own classes (<c>primary</c>, <c>danger</c>, <c>subtle</c>), names,
/// commands and enabled state; the footer only orders and spaces them (8 dip, wrapping into further lines when narrow).
/// </summary>
/// <remarks>
/// Rule 2.1 (polish plan 04.12.2026) &amp; B6 (10.12.2026): feedback ("Saved.") stands at the left of the footer, never above the
/// content; managing actions (Save filters, Rename…, Delete…) go to the left as <c>leading</c> actions, never between Cancel/Close
/// and the primary action; on the right stand strictly one way out (Cancel or Close, <c>secondary</c>) plus at most one primary
/// action in <see cref="PlatformManners.Current"/>'s order. Cancel appears only while an operation is running and replaces Close
/// during the run (<see cref="SwapRunningExit"/>), carrying keyboard focus across the swap.
/// Tab goes left to right in that visual order.
/// The primary slot is the dialog's default way out (Close, Save, Discard), not necessarily an accent button. × in the
/// title bar always cancels or closes and never confirms, so a dialog whose only action is Close may leave the footer out.
/// </remarks>
internal static class DialogFooter
{
    internal const string StatusName = "DialogFooterStatus";
    internal const string ActionsName = "DialogFooterActions";
    internal const string LeadingName = "DialogFooterLeading";

    /// <summary>
    /// Builds the footer border (class <c>workspace-dialog-footer</c>, so <see cref="DialogFrame"/> adopts it as is).
    /// <paramref name="statusAbove"/> stacks a long, multi-line status (a result summary that wraps) above the actions
    /// instead of docking it to their left, so it keeps the full width.
    /// </summary>
    /// <param name="leading">Managing actions at the left edge, before the status (rule 2.1); null or empty keeps the footer as before.</param>
    internal static Border Build(Control? primary, IReadOnlyList<Control>? secondary = null, Control? status = null, bool statusAbove = false,
        IReadOnlyList<Control>? leading = null, DialogButtonOrder? order = null)
    {
        WrapPanel actions = new()
        {
            Name = ActionsName, VerticalAlignment = VerticalAlignment.Center, Classes = { "workspace-actions" }
        };
        foreach (Control control in Order(primary, secondary, order)) actions.Children.Add(control);
        Border footer = new();
        footer.Classes.Add("workspace-dialog-footer");
        if (leading is { Count: > 0 }) { footer.Child = LeadingRow(actions, leading, status, statusAbove); return footer; }
        if (status == null) { footer.Child = actions; return footer; }
        // Docked right, the actions are measured against the real width and still wrap; the status takes what is left.
        status.Name ??= StatusName;
        status.VerticalAlignment = VerticalAlignment.Center;
        if (statusAbove)
        {
            status.Margin = default;
            footer.Child = new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { status, actions } };
            return footer;
        }
        status.Margin = new Avalonia.Thickness(0, 0, WorkspaceMetrics.Space16, 0);
        // At a dialog's minimum width the actions can take nearly the whole row: the row then puts the status above them (DialogFooterRow).
        DialogFooterRow row = new() { LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        row.Children.Add(status);
        footer.Child = row;
        return footer;
    }

    /// <summary>
    /// Fills the footer border <paramref name="host"/> of a window declared in XAML (the named <c>DialogFrameFooter</c>) the way
    /// <see cref="Build"/> does for code-built dialogs. The controls keep their names; they are taken out of the XAML's own
    /// panels first, so a control keeps its single parent.
    /// </summary>
    internal static void Fill(Border host, Control? primary, IReadOnlyList<Control>? secondary = null, Control? status = null, bool statusAbove = false,
        IReadOnlyList<Control>? leading = null, DialogButtonOrder? order = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.Child = null;
        foreach (Control control in Order(primary, secondary, order)) Detach(control);
        if (leading != null) foreach (Control control in leading) Detach(control);
        if (status != null) Detach(status);
        Border built = Build(primary, secondary, status, statusAbove, leading, order);
        Control? content = built.Child;
        built.Child = null;
        host.Child = content;
    }

    /// <summary>
    /// The footer with managing actions: a left group (the leading actions, then the status) and the right-aligned actions. The left group
    /// is laid out like a status (<see cref="DialogFooterRow"/>: above the actions when they leave it too little room), and it comes first
    /// in the tab order although the row measures the right actions first.
    /// </summary>
    private static Control LeadingRow(WrapPanel actions, IReadOnlyList<Control> leading, Control? status, bool statusAbove)
    {
        WrapPanel lead = new()
        {
            Name = LeadingName, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Classes = { "workspace-tool-group" }
        };
        foreach (Control control in leading)
        {
            ArgumentNullException.ThrowIfNull(control);
            if (!actions.Children.Contains(control)) lead.Children.Add(control);
        }
        Control left = lead;
        if (status != null && !statusAbove)
        {
            status.Name ??= StatusName;
            status.VerticalAlignment = VerticalAlignment.Center;
            status.Margin = new Avalonia.Thickness(WorkspaceMetrics.Space8, 0, WorkspaceMetrics.Space16, 0);
            DockPanel group = new() { LastChildFill = true };
            DockPanel.SetDock(lead, Dock.Left);
            group.Children.Add(lead);
            group.Children.Add(status);
            left = group;
        }
        DialogFooterRow row = new()
        {
            LastChildFill = true, HorizontalSpacing = ReferenceEquals(left, lead) ? WorkspaceMetrics.Space16 : 0
        };
        DockPanel.SetDock(actions, Dock.Right);
        // DockPanel measures the right side first. Tab visits the left group first.
        KeyboardNavigation.SetTabNavigation(left, KeyboardNavigationMode.Local);
        KeyboardNavigation.SetTabNavigation(actions, KeyboardNavigationMode.Local);
        left.TabIndex = 0;
        actions.TabIndex = 1;
        row.Children.Add(actions);
        row.Children.Add(left);
        KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Local);
        if (!statusAbove || status == null) return row;

        status.Name ??= StatusName;
        status.Margin = default;
        return new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { status, row } };
    }

    private static void Detach(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel: panel.Children.Remove(control); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentControl holder: holder.Content = null; break;
        }
    }

    /// <summary>
    /// Left-to-right order of the actions for a platform (<see cref="PlatformManners"/>): <see cref="DialogButtonOrder.PrimaryRight"/> puts the
    /// secondary ones as given and the primary one last (macOS, GNOME); <see cref="DialogButtonOrder.PrimaryLeft"/> puts the primary one first
    /// (Windows, KDE). Without <paramref name="order"/> the running platform decides. Leading (managing) actions are not part of this: they
    /// stay at the left edge on every platform, and Tab follows the visual order either way.
    /// </summary>
    internal static IReadOnlyList<Control> Order(Control? primary, IReadOnlyList<Control>? secondary, DialogButtonOrder? order = null)
    {
        DialogButtonOrder resolved = order ?? PlatformManners.CurrentDialogButtonOrder;
        List<Control> ordered = new();
        if (primary != null && resolved == DialogButtonOrder.PrimaryLeft) ordered.Add(primary);
        if (secondary != null)
            foreach (Control control in secondary)
            {
                ArgumentNullException.ThrowIfNull(control);
                if (!ReferenceEquals(control, primary)) ordered.Add(control);
            }
        if (primary != null && resolved == DialogButtonOrder.PrimaryRight) ordered.Add(primary);
        return ordered;
    }

    /// <summary>
    /// Replaces <paramref name="close"/> with <paramref name="cancel"/> while an operation is running (B6): the right side
    /// of the footer keeps a single way-out button, and Cancel appears only while work can actually be canceled. When the
    /// outgoing button holds keyboard focus, focus moves to the incoming button so keyboard users stay on the way-out slot.
    /// </summary>
    internal static void SwapRunningExit(Control close, Control cancel, bool running)
    {
        ArgumentNullException.ThrowIfNull(close);
        ArgumentNullException.ThrowIfNull(cancel);
        Control incoming = running ? cancel : close;
        Control outgoing = running ? close : cancel;
        bool hadFocus = outgoing.IsKeyboardFocusWithin || outgoing.IsFocused;
        NavigationMethod method = hadFocus ? WorkspaceFocusInput.ForTransfer(outgoing) : NavigationMethod.Unspecified;
        if (running)
        {
            cancel.IsEnabled = true;
            cancel.IsVisible = true;
        }
        else
        {
            close.IsVisible = true;
        }
        if (hadFocus && incoming.IsEffectivelyEnabled && incoming.IsEffectivelyVisible)
            incoming.Focus(method);
        if (running)
        {
            close.IsVisible = false;
        }
        else
        {
            cancel.IsVisible = false;
            cancel.IsEnabled = false;
        }
    }
}

/// <summary>
/// The footer row of <see cref="DialogFooter"/> with a status beside the actions (narrow-window sweep, Tom 16.11.2026). It docks the actions
/// right and gives the status the rest, like a <see cref="DockPanel"/>, while that rest still holds the status (or at least
/// <see cref="StatusMinimumWidth"/> dip of it). At a dialog's minimum width in a long language the wrapped actions could leave the status a
/// sliver: a wrapping status became a column of single words, a trimmed one only an ellipsis. Then the status stands above the actions at
/// the full width and the actions stay right-aligned below it.
/// </summary>
internal sealed class DialogFooterRow : DockPanel
{
    /// <summary>The narrowest room (dip) a long status keeps beside the actions; a shorter status only needs its own width.</summary>
    internal const double StatusMinimumWidth = 160;

    /// <summary>The gap between a stacked status and the actions below it.</summary>
    internal const double StackedGap = WorkspaceMetrics.Space8;

    /// <summary>Whether the last layout put the status above the actions (tests and smokes).</summary>
    internal bool Stacked { get; private set; }

    /// <summary>
    /// Whether the status goes above the actions: when the room left beside actions of <paramref name="actionsWidth"/> dip is narrower than the
    /// status (<paramref name="statusWidth"/>, its natural width) and narrower than <see cref="StatusMinimumWidth"/>. Pure, for tests.
    /// </summary>
    internal static bool Stacks(double available, double actionsWidth, double statusWidth, double leadingWidth = 0)
    {
        if (!double.IsFinite(available) || statusWidth <= 0) return false;
        double reservedLeading = Math.Max(0, leadingWidth);
        double remainingStatus = Math.Max(0, statusWidth - reservedLeading);
        return available - Math.Max(0, actionsWidth) < reservedLeading + Math.Min(remainingStatus, StatusMinimumWidth);
    }

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
    {
        Stacked = false;
        if (Children.Count != 2 || !Children[0].IsVisible || !Children[1].IsVisible) return base.MeasureOverride(availableSize);
        Control actions = Children[0], status = Children[1];
        actions.Measure(availableSize);
        status.Measure(new Avalonia.Size(double.PositiveInfinity, availableSize.Height));
        double leadingWidth = status is DockPanel { Children.Count: 2 } group && group.Children[0].Name == DialogFooter.LeadingName
            ? group.Children[0].DesiredSize.Width : 0;
        Stacked = Stacks(availableSize.Width - HorizontalSpacing, actions.DesiredSize.Width, status.DesiredSize.Width, leadingWidth);
        if (!Stacked) return base.MeasureOverride(availableSize);
        status.Measure(new Avalonia.Size(availableSize.Width, double.PositiveInfinity));
        double width = Math.Max(actions.DesiredSize.Width, status.DesiredSize.Width);
        double height = status.DesiredSize.Height + StackedGap + actions.DesiredSize.Height;
        return new Avalonia.Size(double.IsFinite(availableSize.Width) ? Math.Min(width, availableSize.Width) : width, height);
    }

    protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
    {
        if (!Stacked || Children.Count != 2) return base.ArrangeOverride(finalSize);
        Control actions = Children[0], status = Children[1];
        double statusHeight = status.DesiredSize.Height;
        status.Arrange(new Avalonia.Rect(0, 0, finalSize.Width, statusHeight));
        double top = Math.Min(finalSize.Height, statusHeight + StackedGap);
        // The actions keep their right alignment (HorizontalAlignment.Right) inside the full width.
        actions.Arrange(new Avalonia.Rect(0, top, finalSize.Width, Math.Max(0, finalSize.Height - top)));
        return finalSize;
    }
}
