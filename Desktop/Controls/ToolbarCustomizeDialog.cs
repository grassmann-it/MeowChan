using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Controls;

/// <summary>One action of the dialog: its work-view id, the name it shows, and the state the person edits.</summary>
internal sealed class ToolbarCustomizeRow(string id, string label, bool defaultOnBar, bool onBar, bool pinned, int group = 0,
    bool supportsLabel = false, ToolbarItemLabel labelPreference = ToolbarItemLabel.Default)
{
    internal string Id { get; } = id;
    internal string Label { get; } = label;
    /// <summary>Whether the work view of the moment puts the action on the bar (the default the choice is measured against).</summary>
    internal bool DefaultOnBar { get; } = defaultOnBar;
    internal bool OnBar { get; set; } = onBar;
    internal bool Pinned { get; set; } = pinned;
    internal bool SupportsLabel { get; } = supportsLabel;
    internal ToolbarItemLabel LabelPreference { get; set; } = labelPreference;
    /// <summary>The bar's group of the action: a row moves only inside its group (the bar applies the order per group).</summary>
    internal int Group { get; } = group;
}

/// <summary>
/// "Customize toolbar…" (R15, Tom 06.12.): one list of the bar's actions. Each row: a drag handle, a check box (on the bar, or under
/// More ⋯), "Pinned", the label choice and the arrows. Alt+↑/↓ (⌥ on macOS, also ⌘/Ctrl) moves the
/// row under the keyboard, Space toggles the check box. "Restore defaults" resets the draft; "Done" returns the layout, Cancel/Escape nothing.
/// The dialog edits a copy: nothing changes on the bar until Done.
/// </summary>
internal sealed class ToolbarCustomizeDialog : Window
{
    private sealed class RowView
    {
        internal required ToolbarCustomizeRow Row;
        internal required Grid Panel;
        internal required CheckBox OnBar;
        internal required CheckBox Pinned;
        internal required Button Up;
        internal required Button Down;
    }

    private readonly List<RowView> _rows = new();
    private readonly StackPanel _list = new() { Spacing = WorkspaceMetrics.Space4 };
    private readonly IReadOnlyList<ToolbarCustomizeRow> _initial;
    private readonly IReadOnlyList<string> _baselineOrder;
    private readonly ComboBox _labels = new() { Name = "ToolbarCustomizeLabels", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly bool _labelsOffered;
    private readonly bool _pinsOffered;
    private readonly ToolbarLabels _initialLabels;
    private int _dragFrom = -1;

    /// <summary>The layout the person chose, once the dialog was closed with Done; null for Cancel.</summary>
    internal ToolbarLayout? Result { get; private set; }

    internal ToolbarCustomizeDialog(string barName, IReadOnlyList<ToolbarCustomizeRow> rows, IReadOnlyList<string> baselineOrder,
        ToolbarLabels labels, bool labelsOffered, bool pinsOffered)
    {
        _initial = rows.Select(row => new ToolbarCustomizeRow(row.Id, row.Label, row.DefaultOnBar, row.OnBar, row.Pinned,
            row.Group, row.SupportsLabel, row.LabelPreference)).ToArray();
        _baselineOrder = baselineOrder;
        _labelsOffered = labelsOffered;
        _pinsOffered = pinsOffered;
        _initialLabels = labels;
        Title = Texts.T("toolbar.customize.title");
        AutomationProperties.SetAutomationId(this, "ToolbarCustomizeDialog");
        DialogWindow.Configure(this, DialogSize.L, modal: true);

        TextBlock bar = new() { Text = barName, Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
        TextBlock hint = DialogSections.Subtitle(Texts.T("toolbar.customize.hint"));
        TextBlock keys = new()
        {
            Text = Texts.T("toolbar.customize.keys", PlatformKeyNames.Alt()), Classes = { "workspace-meta" }
        };
        StackPanel header = new() { Spacing = WorkspaceMetrics.Space4, Children = { bar, hint, keys } };
        Grid content = new() { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = labelsOffered ? WorkspaceMetrics.Space12 : 0 };
        if (labelsOffered)
        {
            _labels.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelsText"), Tag = ToolbarLabels.Text });
            _labels.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelsIcons"), Tag = ToolbarLabels.Icons });
            _labels.SelectedIndex = labels == ToolbarLabels.Icons ? 1 : 0;
            TextBlock iconsHint = DialogSections.Subtitle(Texts.T("toolbar.customize.labelsOff"));
            iconsHint.IsVisible = labels == ToolbarLabels.Icons;
            _labels.SelectionChanged += (_, _) => iconsHint.IsVisible = _labels.SelectedIndex == 1;
            StackPanel labelField = DialogSections.Field(Texts.T("toolbar.customize.labels"), _labels);
            labelField.Children.Add(iconsHint);
            content.Children.Add(DialogSections.Section(null, labelField));
        }
        Grid.SetIsSharedSizeScope(_list, true);
        _list.Styles.Add(new Style(selector => selector.OfType<Border>().Class("toolbar-customize-grip").Class(":pointerover"))
        {
            Setters = { new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Workspace.Hover")) }
        });
        ScrollViewer actions = new()
        {
            Content = _list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BringIntoViewOnFocusChange = true
        };
        // Use the section card style directly: the stack inside DialogSections.Section would measure the scroll viewer at infinite height.
        Border actionCard = new()
        {
            Classes = { "dialog-section-card" },
            Child = rows.Count == 0 ? WorkspaceEmptyState.Create("ToolbarCustomizeEmpty", Texts.T("toolbar.customize.empty")) : actions
        };
        Grid.SetRow(actionCard, 1);
        content.Children.Add(actionCard);
        Build(rows);

        Button done = new() { Content = Texts.T("toolbar.customize.done"), Name = "ToolbarCustomizeDone", Classes = { "primary" } };
        Button cancel = new() { Content = Texts.T("toolbar.customize.cancel"), Name = "ToolbarCustomizeCancel", Classes = { "subtle" } };
        Button reset = new() { Content = Texts.T("toolbar.customize.reset"), Name = "ToolbarCustomizeReset", Classes = { "subtle" } };
        done.Click += (_, _) => { Result = BuildResult(); Close(true); };
        cancel.Click += (_, _) => Close(false);
        reset.Click += (_, _) => ResetDraft();
        Border footer = DialogFooter.Build(done, [cancel], leading: [reset]);
        DialogWindow.Frame(this, DialogFrame.Build(header, DialogFrame.Body(content), footer, fillBody: true), modal: true);
        DialogEscape.Attach(this, close: () => Close(false));
        Opened += (_, _) => (_rows.FirstOrDefault()?.OnBar as Control ?? done).Focus();
    }

    private void Build(IReadOnlyList<ToolbarCustomizeRow> rows)
    {
        _list.Children.Clear();
        _rows.Clear();
        foreach (ToolbarCustomizeRow row in rows)
        {
            if (_rows.Count > 0 && _rows[^1].Row.Group != row.Group)
            {
                _list.Children.Add(new Border
                {
                    Height = 1, Margin = new Thickness(0, WorkspaceMetrics.Space4), IsHitTestVisible = false,
                    [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Divider")
                });
            }
            AddRow(row);
        }
        RefreshArrows();
    }

    private void AddRow(ToolbarCustomizeRow row)
    {
        Border grip = new Border
        {
            Classes = { "toolbar-customize-grip" }, VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.SizeAll), Padding = new Thickness(WorkspaceMetrics.Space4),
            Child = new TextBlock
            {
                Text = "⠿", Classes = { "workspace-meta" }, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        }.ControlSized();
        grip.SetValue(Border.BackgroundProperty, Brushes.Transparent, BindingPriority.Style);
        ToolTip.SetTip(grip, Texts.T("toolbar.customize.drag"));
        AutomationProperties.SetName(grip, Texts.T("toolbar.customize.drag") + ": " + row.Label);
        CheckBox onBar = new()
        {
            Content = new TextBlock { Text = row.Label, TextWrapping = TextWrapping.Wrap }, IsChecked = row.OnBar,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(onBar, row.Label + ", " + Texts.T("toolbar.customize.onBar"));
        CheckBox pinned = new() { Content = Texts.T("toolbar.customize.pinned"), IsChecked = row.Pinned, IsEnabled = row.OnBar, VerticalAlignment = VerticalAlignment.Center, IsVisible = _pinsOffered };
        ToolTip.SetTip(pinned, Texts.T("toolbar.customize.pinnedTip"));
        AutomationProperties.SetName(pinned, row.Label + ", " + Texts.T("toolbar.customize.pinned"));
        Button up = new() { Classes = { "icon-only" }, VerticalAlignment = VerticalAlignment.Center };
        Button down = new() { Classes = { "icon-only" }, VerticalAlignment = VerticalAlignment.Center };
        string moveUp = Texts.T("toolbar.customize.moveUp"), moveDown = Texts.T("toolbar.customize.moveDown");
        WorkspaceIcons.MakeSquare(up, WorkspaceIcons.ChevronUp, moveUp + ": " + row.Label, moveUp);
        WorkspaceIcons.MakeSquare(down, WorkspaceIcons.ChevronDown, moveDown + ": " + row.Label, moveDown);
        ComboBox? labelChoice = _labelsOffered && row.SupportsLabel ? BuildLabelChoice(row) : null;
        int upColumn = 2 + (_pinsOffered ? 1 : 0) + (_labelsOffered ? 1 : 0);
        Grid panel = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*" + (_pinsOffered ? ",Auto" : "")
                + (_labelsOffered ? ",Auto" : "") + ",Auto,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8, Name = "ToolbarCustomizeRow_" + row.Id.Replace('.', '_'),
            Children = { grip, onBar, pinned, up, down }
        };
        Grid.SetColumn(onBar, 1);
        Grid.SetColumn(pinned, 2);
        if (labelChoice != null)
        {
            panel.ColumnDefinitions[upColumn - 1].SharedSizeGroup = "ToolbarLabelChoice";
            Grid.SetColumn(labelChoice, upColumn - 1);
            panel.Children.Add(labelChoice);
        }
        Grid.SetColumn(up, upColumn);
        Grid.SetColumn(down, upColumn + 1);
        RowView view = new() { Row = row, Panel = panel, OnBar = onBar, Pinned = pinned, Up = up, Down = down };
        _rows.Add(view);
        _list.Children.Add(panel);

        onBar.IsCheckedChanged += (_, _) =>
        {
            row.OnBar = onBar.IsChecked == true;
            pinned.IsEnabled = row.OnBar;
            if (!row.OnBar) { row.Pinned = false; pinned.IsChecked = false; }
            if (labelChoice != null) UpdateLabelAvailability(labelChoice, row.OnBar);
        };
        pinned.IsCheckedChanged += (_, _) => row.Pinned = pinned.IsChecked == true;
        up.Click += (_, _) => MoveRow(view, -1, focus: up);
        down.Click += (_, _) => MoveRow(view, 1, focus: down);
        panel.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down) || !MovesRow(e.KeyModifiers)) return;
            MoveRow(view, e.Key == Key.Up ? -1 : 1, focus: e.Source as Control ?? onBar);
            e.Handled = true;
        };
        // Drag by the handle: the row follows the pointer over its neighbours.
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            _dragFrom = _rows.IndexOf(view);
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (_dragFrom < 0 || !ReferenceEquals(e.Pointer.Captured, grip)) return;
            double y = e.GetPosition(_list).Y;
            int target = _rows.FindIndex(other => y < other.Panel.Bounds.Bottom);
            if (target < 0) target = _rows.Count - 1;
            int from = _rows.IndexOf(view);
            target = ToolbarCustomization.ClampToGroup(_rows.Select(r => r.Row.Group).ToArray(), from, target);
            if (target != from) MoveRow(view, target - from, focus: null);
        };
        grip.PointerReleased += (_, e) => { _dragFrom = -1; e.Pointer.Capture(null); };
        grip.PointerCaptureLost += (_, _) => _dragFrom = -1;
    }

    private static ComboBox BuildLabelChoice(ToolbarCustomizeRow row)
    {
        ComboBox choice = new() { Name = "ToolbarCustomizeItemLabel", VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        choice.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelAuto"), Tag = ToolbarItemLabel.Default });
        choice.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelText"), Tag = ToolbarItemLabel.Text });
        choice.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelIcon"), Tag = ToolbarItemLabel.Icon });
        choice.SelectedIndex = (int)row.LabelPreference;
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is ComboBoxItem { Tag: ToolbarItemLabel label }) row.LabelPreference = label;
        };
        AutomationProperties.SetName(choice, row.Label + ", " + Texts.T("toolbar.customize.labels"));
        ToolTip.SetShowOnDisabled(choice, true);
        UpdateLabelAvailability(choice, row.OnBar);
        return choice;
    }

    private static void UpdateLabelAvailability(ComboBox choice, bool onBar)
    {
        choice.IsEnabled = onBar;
        string? hint = onBar ? null : Texts.T("toolbar.customize.labelMenu");
        ToolTip.SetTip(choice, hint);
        if (hint == null) choice.ClearValue(AutomationProperties.HelpTextProperty);
        else AutomationProperties.SetHelpText(choice, hint);
    }

    /// <summary>Alt+↑/↓ everywhere (⌥ on macOS); the primary key (⌘ on macOS, Ctrl elsewhere) does the same.</summary>
    internal static bool MovesRow(KeyModifiers modifiers) =>
        modifiers == KeyModifiers.Alt || modifiers == KeyModifiers.Control || modifiers == KeyModifiers.Meta;

    private void MoveRow(RowView view, int delta, Control? focus)
    {
        int from = _rows.IndexOf(view), to = from + delta;
        if (from < 0 || to < 0 || to >= _rows.Count || _rows[to].Row.Group != view.Row.Group) return; // the bar orders inside a group only
        // The list also holds fixed separators, so its indices can differ from the draft indices.
        int visualFrom = _list.Children.IndexOf(view.Panel), visualTo = _list.Children.IndexOf(_rows[to].Panel);
        if (visualTo - visualFrom != delta) return;
        _rows.RemoveAt(from);
        _rows.Insert(to, view);
        _list.Children.Move(visualFrom, visualTo);
        RefreshArrows();
        if (focus != null)
        {
            (focus.IsEffectivelyEnabled ? focus : view.OnBar).Focus();
            Dispatcher.UIThread.Post(() => view.Panel.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void RefreshArrows()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].Up.IsEnabled = i > 0 && _rows[i - 1].Row.Group == _rows[i].Row.Group;
            _rows[i].Down.IsEnabled = i < _rows.Count - 1 && _rows[i + 1].Row.Group == _rows[i].Row.Group;
        }
    }

    private void ResetDraft()
    {
        // The defaults: every action where the work view puts it, unpinned, in the bar's own order, with icon and text.
        string[] baseline = _baselineOrder.ToArray();
        ToolbarCustomizeRow[] rows = _initial
            .OrderBy(row => { int index = Array.IndexOf(baseline, row.Id); return index < 0 ? int.MaxValue : index; })
            .Select(row => new ToolbarCustomizeRow(row.Id, row.Label, row.DefaultOnBar, row.DefaultOnBar, pinned: false,
                row.Group, row.SupportsLabel))
            .ToArray();
        Build(rows);
        if (_labelsOffered) _labels.SelectedIndex = 0;
    }

    private ToolbarLayout BuildResult()
    {
        List<ToolbarItemChoice> items = new();
        foreach (RowView view in _rows)
        {
            ToolbarCustomizeRow row = view.Row;
            ToolbarPlacement placement = row.OnBar == row.DefaultOnBar ? ToolbarPlacement.Default
                : row.OnBar ? ToolbarPlacement.Bar : ToolbarPlacement.Menu;
            items.Add(new ToolbarItemChoice(row.Id, placement, _pinsOffered && row.OnBar && row.Pinned, row.LabelPreference));
        }
        string[] order = _rows.Select(view => view.Row.Id).ToArray();
        // An unchanged order is saved as "no order", so the bar keeps following its own order (and later additions).
        string[] baseline = _baselineOrder.Where(id => order.Contains(id)).ToArray();
        if (order.SequenceEqual(baseline, StringComparer.Ordinal)) order = Array.Empty<string>();
        ToolbarLabels labels = _labelsOffered && _labels.SelectedItem is ComboBoxItem { Tag: ToolbarLabels chosen } ? chosen : _initialLabels;
        return new ToolbarLayout(labels, order, items).Normalize();
    }
}
