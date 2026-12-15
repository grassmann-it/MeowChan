using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A small modal question (modals plan MD3): the step-S dialog with a message, a secondary "keep" action and the primary
/// action right-most. The title stands in the title bar only; Escape and × answer "no", exactly like the keep action.
/// </summary>
internal static class DialogPrompt
{
    /// <summary>The way a prompt was answered (<see cref="Cancel"/> also for Escape and ×).</summary>
    internal enum Choice { Cancel, Accept, Secondary }

    /// <summary>The answer of <see cref="ChooseAsync"/>: the choice and whether "don't ask again" was ticked (always false without that box).</summary>
    internal readonly record struct Answer(Choice Choice, bool Remember);

    /// <summary>
    /// The prompt window and its buttons, for callers that wire more than the answer (and for tests). <see cref="Secondary"/> and
    /// <see cref="Remember"/> exist only when the prompt was built with a <c>secondaryActionLabel</c> or a <c>checkBoxLabel</c>.
    /// </summary>
    internal sealed record Parts(Window Window, Button Accept, Button Cancel, Button? Secondary = null, CheckBox? Remember = null)
    {
        internal Choice SecondaryChosen { get; set; }
        internal TextBlock Message { get; init; } = null!;
        internal TextBlock? Detail { get; init; }
    }

    /// <summary>
    /// Builds the prompt without showing it. <paramref name="danger"/> marks the accept action as destructive.
    /// <paramref name="detail"/> (R15) turns the message into a structured prompt: the question stands out as a short heading and the
    /// detail is a muted block below it, instead of one wall of text with a blank line. <paramref name="secondaryActionLabel"/> adds a
    /// third action in the middle tier (Save / Don't save / Cancel); it answers <see cref="Choice.Secondary"/> and closes with false.
    /// <paramref name="checkBoxLabel"/> adds an unticked "don't ask again" box that is never the default focus.
    /// </summary>
    internal static Parts Build(string title, string message, string acceptLabel, string cancelLabel, bool danger, string? automationId = null,
        string? detail = null, string? secondaryActionLabel = null, string? checkBoxLabel = null, DialogButtonOrder? order = null)
    {
        Window window = DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
        Button cancel = new() { Content = cancelLabel };
        Button accept = new() { Content = acceptLabel };
        accept.Classes.Add(danger ? "danger" : "primary");
        Button? secondary = secondaryActionLabel == null ? null : new Button { Content = secondaryActionLabel };
        CheckBox? remember = checkBoxLabel == null ? null : new CheckBox { Content = checkBoxLabel, Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0) };
        TextBlock text = new() { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        TextBlock? explanation = detail == null ? null : new() { Text = detail,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "workspace-help" } };
        Control content = text;
        if (explanation != null || remember != null)
        {
            StackPanel stack = new() { Spacing = WorkspaceMetrics.Space8 };
            if (explanation != null) text.Classes.Add("section-title");
            stack.Children.Add(text);
            if (explanation != null) stack.Children.Add(explanation);
            if (remember != null) stack.Children.Add(remember);
            content = stack;
        }
        content[!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody");
        if (automationId != null)
        {
            AutomationProperties.SetAutomationId(window, automationId);
            AutomationProperties.SetAutomationId(text, automationId + ".message");
            AutomationProperties.SetAutomationId(accept, automationId + ".accept");
            if (secondary != null) AutomationProperties.SetAutomationId(secondary, automationId + ".secondary");
            if (remember != null) AutomationProperties.SetAutomationId(remember, automationId + ".remember");
        }
        List<Control> others = new();
        if (secondary != null) others.Add(secondary);
        others.Add(cancel);
        DialogWindow.Frame(window, DialogFrame.Build(header: null, content, DialogFooter.Build(accept, others, order: order)), modal: true);
        Parts parts = new(window, accept, cancel, secondary, remember) { Message = text, Detail = explanation };
        accept.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);
        if (secondary != null) secondary.Click += (_, _) => { parts.SecondaryChosen = Choice.Secondary; window.Close(false); };
        // Keep stays the default focus: a stray Enter never confirms the destructive action.
        window.Opened += (_, _) => cancel.Focus();
        DialogEscape.Attach(window, close: () => window.Close(false));
        return parts;
    }

    /// <summary>Asks <paramref name="owner"/>'s user; true only for the explicit accept action.</summary>
    internal static async Task<bool> ConfirmAsync(Window owner, string title, string message, string acceptLabel, string cancelLabel,
        bool danger = true, string? automationId = null, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await Build(title, message, acceptLabel, cancelLabel, danger, automationId, detail).Window.ShowDialog<bool>(owner);
    }

    /// <summary>The three-way or remembered question: which action was chosen, and whether "don't ask again" was ticked.</summary>
    internal static async Task<Answer> ChooseAsync(Window owner, string title, string message, string acceptLabel, string cancelLabel,
        bool danger = false, string? automationId = null, string? detail = null, string? secondaryActionLabel = null, string? checkBoxLabel = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Parts parts = Build(title, message, acceptLabel, cancelLabel, danger, automationId, detail, secondaryActionLabel, checkBoxLabel);
        bool accepted = await parts.Window.ShowDialog<bool>(owner);
        Choice choice = accepted ? Choice.Accept : parts.SecondaryChosen;
        return new Answer(choice, parts.Remember?.IsChecked == true);
    }

    internal static Window BuildNotice(string title, string message, string closeLabel, string? automationId = null, bool selectable = false)
    {
        Window window = DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
        Button close = new() { Content = closeLabel };
        TextBlock text = selectable ? new SelectableTextBlock { Focusable = true } : new TextBlock();
        text.Text = message;
        text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        text[!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody");
        if (automationId != null)
        {
            AutomationProperties.SetAutomationId(window, automationId);
            AutomationProperties.SetAutomationId(text, automationId + ".message");
            AutomationProperties.SetAutomationId(close, automationId + ".accept");
        }
        DialogWindow.Frame(window, DialogFrame.Build(header: null, text, DialogFooter.Build(close)), modal: true);
        close.Click += (_, _) => window.Close();
        window.Opened += (_, _) => close.Focus();
        DialogEscape.Attach(window);
        return window;
    }
}
