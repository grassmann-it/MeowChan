using System;
using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The one short confirmation of the app (R15, level E4): a flyout on the <c>confirm-popover</c> frame with the dialog header (title and ×),
/// the question (<c>workspace-help</c>) and two answers in the platform's order (<see cref="DialogFooter.Order"/>): the calm Cancel
/// (<c>subtle</c>, holds the initial focus) and the one loud thing, the confirming <c>danger</c> button. Escape and × cancel, and the
/// owner's trigger shows the open state (<see cref="Track"/>). The owner decides what confirming does and where focus goes afterwards.
/// </summary>
internal sealed class ConfirmPopover
{
    private readonly Flyout _flyout;
    private readonly TextBlock _question;
    private readonly TextBlock _title;
    private readonly Button _close = new();
    private readonly WrapPanel _actions;
    private readonly StackPanel _panel;

    internal ConfirmPopover(string title, string question, string confirmText, string cancelText,
        string? confirmId = null, string? cancelId = null, string? closeName = null, PlacementMode placement = PlacementMode.BottomEdgeAlignedRight)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(question);
        _title = new TextBlock { Text = title };
        _question = new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _question.Classes.Add("workspace-help");
        AutomationProperties.SetLiveSetting(_question, AutomationLiveSetting.Polite);
        ConfirmButton = Answer(confirmText, confirmId, "danger");
        CancelButton = Answer(cancelText, cancelId, "subtle");
        _actions = new WrapPanel { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (Control control in Order()) _actions.Children.Add(control);
        _panel = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space12,
            Children = { OverlayFrame.Header(_title, _close, closeName ?? cancelText), _question, _actions }
        };
        AutomationProperties.SetName(_panel, question);
        _flyout = new Flyout { Placement = placement, Content = _panel, FlyoutPresenterClasses = { "confirm-popover" } };
        _close.Click += (_, _) => Cancel();
        CancelButton.Click += (_, _) => Cancel();
        ConfirmButton.Click += (_, _) => Confirmed?.Invoke();
        _panel.KeyDown += (_, e) => OverlayFrame.TryHandleEscape(e, Cancel);
        _flyout.Opened += (_, _) => CancelButton.Focus(WorkspaceFocusInput.ForTransfer(_flyout.Target));
        _flyout.Closed += (_, _) => Closed?.Invoke();
    }

    internal Flyout Flyout => _flyout;
    internal Button ConfirmButton { get; }
    internal Button CancelButton { get; }
    internal Button CloseButton => _close;
    internal StackPanel Content => _panel;
    internal bool IsOpen => _flyout.IsOpen;

    /// <summary>The confirming button was pressed; the owner acts and hides the popover (<see cref="Hide"/>) when it is done.</summary>
    internal event Action? Confirmed;

    /// <summary>The popover has closed, by an answer, ×, Escape or a click outside; the owner returns focus.</summary>
    internal event Action? Closed;

    /// <summary>The buttons left to right for the running platform (or <paramref name="order"/>): Cancel then the confirmation where the primary stands right.</summary>
    internal IReadOnlyList<Control> Order(DialogButtonOrder? order = null) => DialogFooter.Order(ConfirmButton, [CancelButton], order);

    internal void SetTexts(string title, string question, string confirmText, string cancelText)
    {
        _title.Text = title;
        _question.Text = question;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
        AutomationProperties.SetName(ConfirmButton, confirmText);
        AutomationProperties.SetName(CancelButton, cancelText);
        AutomationProperties.SetName(_panel, question);
        OverlayFrame.MakeClose(_close, cancelText);
    }

    internal void Show(Control origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        _flyout.ShowAt(origin);
        if (_flyout.IsOpen && !CancelButton.IsFocused) CancelButton.Focus(WorkspaceFocusInput.ForTransfer(origin));
    }

    internal void Hide() => _flyout.Hide();

    private void Cancel() => _flyout.Hide();

    /// <summary>
    /// Shows the open state of <paramref name="flyout"/> on <paramref name="trigger"/> (<see cref="PopupToggle"/>) for a flyout the owner
    /// opens itself (<c>ShowAt</c>), so the button's own click does not open it a second time. The trigger stays in the Tab order.
    /// </summary>
    internal static void Track(Button trigger, FlyoutBase flyout)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(flyout);
        bool focusable = trigger.Focusable;
        PopupToggle.Prepare(trigger);
        trigger.Focusable = focusable;
        flyout.Opened += (_, _) => PopupToggle.Present(trigger, ReferenceEquals(flyout.Target, trigger));
        flyout.Closed += (_, _) => PopupToggle.Present(trigger, false);
    }

    private static Button Answer(string text, string? id, string cls)
    {
        Button button = new() { Content = text };
        button.Classes.Add(cls);
        AutomationProperties.SetName(button, text);
        if (id != null) AutomationProperties.SetAutomationId(button, id);
        return button;
    }
}
