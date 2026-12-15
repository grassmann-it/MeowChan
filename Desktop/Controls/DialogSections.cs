using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The small, composable parts of a nicely typeset dialog body (R15 modal shell): an introduction line, a sectioned surface, a labelled field,
/// a list of facts, an empty state and the two message cards. They only build controls and give them classes
/// (<c>dialog-subtitle</c>, <c>dialog-section-card</c>, <c>section-title</c>, <c>workspace-help</c>, <c>workspace-field-label</c>, ...);
/// every colour, size and radius comes from <c>WorkspaceStyles.axaml</c>, so a dialog built from them follows the theme and the type scale
/// without a literal of its own. Surfaces instead of lines: a section is one quiet card, never a wire frame inside a wire frame.
/// </summary>
/// <remarks>
/// The title of a dialog stays in the title bar (owner decision E1): <see cref="Subtitle(string)"/> and <see cref="Header"/> are for an
/// introduction, never for a repetition of the window title. The spacing is the 4 dip grid: 4 between a label and its input, 8 inside a
/// section, 12 between sections (<c>workspace-dialog-content</c>).
/// </remarks>
internal static class DialogSections
{
    /// <summary>Part name of the facts grid, for tests and smokes.</summary>
    internal const string FactListName = "DialogFactList";
    /// <summary>Part name of the grouped facts stack, for tests and smokes.</summary>
    internal const string FactGroupsName = "DialogFactGroups";

    /// <summary>One titled group of label/value facts shown together in a quiet section card.</summary>
    internal sealed record FactGroup(string? Title, IReadOnlyList<(string Label, string Value)> Facts);

    /// <summary>A wrapped, muted introduction line for the <see cref="DialogFrame"/> header slot (12 to 13 dip, readable line length).</summary>
    internal static TextBlock Subtitle(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Subtitle(new TextBlock { Text = text });
    }

    /// <summary>The same for a text block the caller keeps (a localized one): gets the class, wrapping and left alignment.</summary>
    internal static TextBlock Subtitle(TextBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (!block.Classes.Contains("dialog-subtitle")) block.Classes.Add("dialog-subtitle");
        block.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        block.HorizontalAlignment = HorizontalAlignment.Left;
        return block;
    }

    /// <summary>
    /// The dialog head below the title bar: the introduction at the left, an optional status pill (<paramref name="badge"/>) and an optional
    /// help button or other trailing control (<paramref name="trailing"/>) at the right, top-aligned so a wrapping line never moves them.
    /// </summary>
    internal static Control Header(string? subtitle, Control? trailing = null, Control? badge = null)
    {
        // Only the columns in use: an empty Auto column would still cost its spacing.
        Grid row = new() { ColumnSpacing = WorkspaceMetrics.Space8 };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        if (!string.IsNullOrWhiteSpace(subtitle)) row.Children.Add(Subtitle(subtitle));
        if (badge != null) Place(row, badge);
        if (trailing != null) Place(row, trailing);
        return row;
    }

    private static void Place(Grid row, Control control)
    {
        control.VerticalAlignment = VerticalAlignment.Top;
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(control, row.ColumnDefinitions.Count - 1);
        row.Children.Add(control);
    }

    /// <summary>
    /// One section of a dialog: an optional title (<c>section-title</c>, 14 SemiBold), an optional description (<c>workspace-help</c>) and the
    /// content, 8 dip apart. <paramref name="elevated"/> sets it on a quiet card (<c>dialog-section-card</c>: card fill, hairline, radius 8,
    /// inset 12); false leaves it flat for a section that already sits on a surface of its own.
    /// </summary>
    internal static Control Section(string? title, Control content, string? description = null, bool elevated = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        StackPanel stack = new() { Spacing = WorkspaceMetrics.Space8 };
        if (!string.IsNullOrWhiteSpace(title))
        {
            TextBlock heading = new() { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            heading.Classes.Add("section-title");
            AutomationProperties.SetHeadingLevel(heading, 2);
            stack.Children.Add(heading);
        }
        if (!string.IsNullOrWhiteSpace(description))
            stack.Children.Add(new TextBlock { Text = description, Classes = { "workspace-help" } });
        stack.Children.Add(content);
        if (!elevated) return stack;
        Border card = new() { Child = stack };
        card.Classes.Add("dialog-section-card");
        return card;
    }

    /// <summary>
    /// A labelled input: the label (<c>workspace-field-label</c>), the input and an optional hint (<c>workspace-help</c>), 4 dip apart. The
    /// input is named by the label for screen readers (<see cref="AutomationProperties.LabeledByProperty"/>).
    /// </summary>
    internal static StackPanel Field(string label, Control input, string? hint = null, string? labelAutomationId = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(input);
        TextBlock labelBlock = new() { Text = label };
        labelBlock.Classes.Add("workspace-field-label");
        if (labelAutomationId != null) AutomationProperties.SetAutomationId(labelBlock, labelAutomationId);
        AutomationProperties.SetLabeledBy(input, labelBlock);
        StackPanel field = new() { Children = { labelBlock, input } };
        field.Classes.Add("workspace-field");
        if (!string.IsNullOrWhiteSpace(hint)) field.Children.Add(new TextBlock { Text = hint, Classes = { "workspace-help" } });
        return field;
    }

    /// <summary>
    /// Facts as a two-column grid: a muted label (<c>workspace-meta</c>) and its value (body size, tabular figures) per row, 16 dip between
    /// the columns and 8 between the rows. Selectable values can be copied; this replaces a read-only text box without a label.
    /// </summary>
    internal static Grid FactList(IEnumerable<(string Label, string Value)> facts, bool selectableValues = true, string? labelSizeGroup = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        Grid grid = new() { Name = FactListName, ColumnSpacing = WorkspaceMetrics.Space16, RowSpacing = WorkspaceMetrics.Space8 };
        ColumnDefinition labelColumn = new(GridLength.Auto) { MaxWidth = 160 };
        if (!string.IsNullOrEmpty(labelSizeGroup)) labelColumn.SharedSizeGroup = labelSizeGroup;
        grid.ColumnDefinitions.Add(labelColumn);
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        int row = 0;
        foreach ((string label, string value) in facts)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBlock name = new() { Text = label, VerticalAlignment = VerticalAlignment.Top, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            name.Classes.Add("workspace-meta");
            name.Classes.Add("dialog-fact-label");
            TextBlock text = selectableValues ? new SelectableTextBlock { Focusable = true } : new TextBlock();
            text.Text = value;
            text.VerticalAlignment = VerticalAlignment.Top;
            text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            text.Classes.Add("tnum");
            text.Classes.Add("dialog-fact-value");
            AutomationProperties.SetLabeledBy(text, name);
            Grid.SetRow(name, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            grid.Children.Add(name); grid.Children.Add(text);
            row++;
        }
        return grid;
    }

    /// <summary>
    /// Several groups of label/value facts, each on its own quiet section card. Empty values and groups without any remaining
    /// facts are left out; all groups share one label column width (<c>DialogFactLabel</c>) so their value columns line up vertically.
    /// </summary>
    internal static Control FactGroups(IEnumerable<FactGroup> groups, bool selectableValues = true)
    {
        ArgumentNullException.ThrowIfNull(groups);
        List<(string? Title, List<(string Label, string Value)> Facts)> populated = new();
        foreach (FactGroup group in groups)
        {
            List<(string Label, string Value)> facts = new();
            foreach ((string label, string value) in group.Facts)
            {
                if (!string.IsNullOrWhiteSpace(value)) facts.Add((label, value.Trim()));
            }
            if (facts.Count > 0) populated.Add((group.Title, facts));
        }
        StackPanel stack = new() { Name = FactGroupsName, Classes = { "workspace-dialog-content" } };
        Grid.SetIsSharedSizeScope(stack, true);
        foreach ((string? title, List<(string Label, string Value)> facts) in populated)
            stack.Children.Add(Section(title, FactList(facts, selectableValues, "DialogFactLabel")));
        return stack;
    }

    /// <summary>An empty list or result: a title and an optional line of help, centred, calm (no icon needed).</summary>
    internal static StackPanel EmptyState(string title, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        StackPanel stack = new()
        {
            Spacing = WorkspaceMetrics.Space4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, WorkspaceMetrics.SectionInset)
        };
        stack.Classes.Add("dialog-empty-state");
        stack.Children.Add(new TextBlock { Text = title, Classes = { "section-title" }, TextAlignment = Avalonia.Media.TextAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(description))
            stack.Children.Add(new TextBlock { Text = description, Classes = { "workspace-help" }, TextAlignment = Avalonia.Media.TextAlignment.Center });
        return stack;
    }

    /// <summary>A calm warning surface (<c>workspace-warning</c>, inset 12, radius 8) around any content.</summary>
    internal static Border WarningCard(Control content) => Card("workspace-warning", content);

    /// <summary>A calm information surface (<c>workspace-info</c>, inset 12, radius 8) around any content.</summary>
    internal static Border InfoCard(Control content) => Card("workspace-info", content);

    /// <summary>A warning with a wrapped text, the common case of <see cref="WarningCard"/>.</summary>
    internal static Border WarningBanner(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WarningCard(new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
    }

    private static Border Card(string kind, Control content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Border card = new() { Child = content };
        card.Classes.Add(kind);
        card.Classes.Add("dialog-banner");
        return card;
    }
}
