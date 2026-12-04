using System;
using System.Linq;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// DS-P3: the one empty-state pattern of a list or grid surface: centred in the area, one muted sentence and at most one primary
/// next step below it (Downloads threads and boards, Archive, Media). Alignment, width, margin and spacing come from the
/// <c>Workspace.Size.EmptyStateWidth</c>, <c>Workspace.Inset.EmptyState</c> and <c>Workspace.Space.12</c> tokens through the style in
/// WorkspaceStyles.axaml; the sentence takes the <see cref="TextClass"/> class. A page keeps its own names, texts and actions and
/// decides when the state is visible; code-built pages create the control and add the sentence and the action. A short inline sentence at the top of a list (Sources, Diagnostics) stays what it was.
/// </summary>
/// <remarks>
/// Rule 2.6 (polish plan 04.12.2026): the state stands in the area that otherwise shows the content, never as a line at the top left of
/// a large area or in a footer. "Filtered empty" and "really empty" are two sentences; the filtered one offers "Reset filters" as its
/// action. A dependent area (details, preview) without a selection uses the same control without an action. Code-built surfaces use
/// <see cref="Create"/> and <see cref="Show"/>, which keep the one sentence and the at most one action.
/// </remarks>
internal sealed class WorkspaceEmptyState : StackPanel
{
    /// <summary>The style class of the sentence: muted body text, centred and wrapped.</summary>
    internal const string TextClass = "workspace-empty-text";

    /// <summary>The name of the sentence <see cref="Create"/> makes, unless the caller names it.</summary>
    internal const string SentenceName = "WorkspaceEmptyStateText";

    /// <summary>The sentence of the state (the first text with <see cref="TextClass"/>), or null before one is added.</summary>
    internal TextBlock? Sentence => Children.OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains(TextClass));

    private Control? _action;

    /// <summary>The one next step below the sentence, or null.</summary>
    internal Control? Action => _action ??= Children.OfType<Button>().FirstOrDefault();

    /// <summary>
    /// A new empty state with <paramref name="sentence"/> and at most one <paramref name="action"/> (a button the caller names and wires).
    /// <paramref name="name"/> names the state, <paramref name="sentenceName"/> the sentence (default <see cref="SentenceName"/>).
    /// </summary>
    internal static WorkspaceEmptyState Create(string? name, string sentence, Control? action = null, string? sentenceName = null)
    {
        WorkspaceEmptyState state = new() { Name = name };
        state.Children.Add(new TextBlock { Name = sentenceName ?? SentenceName, Classes = { TextClass } });
        state.Show(sentence, action);
        return state;
    }

    /// <summary>
    /// Shows <paramref name="sentence"/> and replaces the action with <paramref name="action"/> (null removes it): the switch between
    /// "really empty" and "filtered empty" (with "Reset filters"). The sentence keeps its control, so a screen reader's place survives.
    /// </summary>
    internal void Show(string sentence, Control? action = null)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        TextBlock text = Sentence ?? AddSentence();
        text.Text = sentence;
        Control? current = Action;
        if (ReferenceEquals(current, action)) return;
        if (current != null) Children.Remove(current);
        _action = action;
        if (action == null) return;
        if (action.Parent is Panel owner) owner.Children.Remove(action);
        Children.Add(action);
    }

    private TextBlock AddSentence()
    {
        TextBlock text = new() { Name = SentenceName, Classes = { TextClass } };
        Children.Insert(0, text);
        return text;
    }
}
