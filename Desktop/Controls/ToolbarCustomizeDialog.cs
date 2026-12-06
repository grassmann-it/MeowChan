using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Controls;

/// <summary>One action of the dialog: its work-view id, the name it shows, and the state the person edits.</summary>
internal sealed class ToolbarCustomizeRow(string id, string label, bool defaultOnBar, bool onBar, bool pinned, int group = 0)
{
    internal string Id { get; } = id;
    internal string Label { get; } = label;
    /// <summary>Whether the work view of the moment puts the action on the bar (the default the choice is measured against).</summary>
    internal bool DefaultOnBar { get; } = defaultOnBar;
    internal bool OnBar { get; set; } = onBar;
    internal bool Pinned { get; set; } = pinned;
    /// <summary>The bar's group of the action: a row moves only inside its group (the bar applies the order per group).</summary>
    internal int Group { get; } = group;
}

/// <summary>
/// "Customize toolbar…" (R15, Tom 06.12.): one list of the bar's actions. Each row: a drag handle, a check box (on the bar, or under
/// More ⋯), "Pinned" (the last to move under More when the window is narrow) and the arrows. Alt+↑/↓ (⌥ on macOS, also ⌘/Ctrl) moves the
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
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly IReadOnlyList<ToolbarCustomizeRow> _initial;
    private readonly IReadOnlyList<string> _baselineOrder;
    private readonly ComboBox _labels = new() { Name = "ToolbarCustomizeLabels", MinWidth = 180 };
    private readonly bool _labelsOffered;
    private readonly bool _pinsOffered;
    private readonly ToolbarLabels _initialLabels;
    private int _dragFrom = -1;

    /// <summary>The layout the person chose, once the dialog was closed with Done; null for Cancel.</summary>
    internal ToolbarLayout? Result { get; private set; }

    internal ToolbarCustomizeDialog(string barName, IReadOnlyList<ToolbarCustomizeRow> rows, IReadOnlyList<string> baselineOrder,
        ToolbarLabels labels, bool labelsOffered, bool pinsOffered)
    {
        _initial = rows.Select(row => new ToolbarCustomizeRow(row.Id, row.Label, row.DefaultOnBar, row.OnBar, row.Pinned, row.Group)).ToArray();
        _baselineOrder = baselineOrder;
        _labelsOffered = labelsOffered;
        _pinsOffered = pinsOffered;
        _initialLabels = labels;
        Title = Texts.T("toolbar.customize.title");
        AutomationProperties.SetAutomationId(this, "ToolbarCustomizeDialog");
        DialogWindow.Configure(this, DialogSize.M, modal: true);

        TextBlock bar = new() { Text = barName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        TextBlock hint = new() { Text = Texts.T("toolbar.customize.hint"), TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        TextBlock keys = new() { Text = Texts.T("toolbar.customize.keys", PlatformKeyNames.Alt()), TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        StackPanel body = new() { Margin = new Thickness(16, 0, 16, 8), Spacing = 8, Children = { bar, hint, keys } };
        if (labelsOffered)
        {
            _labels.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelsText"), Tag = ToolbarLabels.Text });
            _labels.Items.Add(new ComboBoxItem { Content = Texts.T("toolbar.customize.labelsIcons"), Tag = ToolbarLabels.Icons });
            _labels.SelectedIndex = labels == ToolbarLabels.Icons ? 1 : 0;
            AutomationProperties.SetName(_labels, Texts.T("toolbar.customize.labels"));
            body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = Texts.T("toolbar.customize.labels"), VerticalAlignment = VerticalAlignment.Center }, _labels }
            });
        }
        body.Children.Add(rows.Count == 0
            ? new TextBlock { Text = Texts.T("toolbar.customize.empty"), TextWrapping = TextWrapping.Wrap }
            : _list);
        Build(rows);

        Button done = new() { Content = Texts.T("toolbar.customize.done"), Name = "ToolbarCustomizeDone", Classes = { "primary" } };
        Button cancel = new() { Content = Texts.T("toolbar.customize.cancel"), Name = "ToolbarCustomizeCancel" };
        Button reset = new() { Content = Texts.T("toolbar.customize.reset"), Name = "ToolbarCustomizeReset" };
        done.Click += (_, _) => { Result = BuildResult(); Close(true); };
        cancel.Click += (_, _) => Close(false);
        reset.Click += (_, _) => ResetDraft();
        DialogWindow.Frame(this, DialogFrame.Build(null, body, DialogFooter.Build(done, new Control[] { cancel }, leading: new Control[] { reset })), modal: true);
        DialogEscape.Attach(this, close: () => Close(false));
        Opened += (_, _) => (_rows.FirstOrDefault()?.OnBar as Control ?? done).Focus();
    }

    private void Build(IReadOnlyList<ToolbarCustomizeRow> rows)
    {
        _list.Children.Clear();
        _rows.Clear();
        foreach (ToolbarCustomizeRow row in rows) AddRow(row);
        RefreshArrows();
    }

    private void AddRow(ToolbarCustomizeRow row)
    {
        TextBlock grip = new()
        {
            Text = "⠿", FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.SizeAll),
            Margin = new Thickness(4, 0, 8, 0), Background = Brushes.Transparent
        };
        ToolTip.SetTip(grip, Texts.T("toolbar.customize.drag"));
        AutomationProperties.SetName(grip, Texts.T("toolbar.customize.drag") + ": " + row.Label);
        CheckBox onBar = new() { Content = row.Label, IsChecked = row.OnBar, VerticalAlignment = VerticalAlignment.Center, MinWidth = 160 };
        AutomationProperties.SetName(onBar, row.Label + ", " + Texts.T("toolbar.customize.onBar"));
        CheckBox pinned = new() { Content = Texts.T("toolbar.customize.pinned"), IsChecked = row.Pinned, IsEnabled = row.OnBar, VerticalAlignment = VerticalAlignment.Center, IsVisible = _pinsOffered };
        ToolTip.SetTip(pinned, Texts.T("toolbar.customize.pinnedTip"));
        AutomationProperties.SetName(pinned, row.Label + ", " + Texts.T("toolbar.customize.pinned"));
        Button up = new() { Content = "▲", MinWidth = 32, Padding = new Thickness(8, 2) };
        Button down = new() { Content = "▼", MinWidth = 32, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(up, Texts.T("toolbar.customize.moveUp"));
        ToolTip.SetTip(down, Texts.T("toolbar.customize.moveDown"));
        AutomationProperties.SetName(up, Texts.T("toolbar.customize.moveUp") + ": " + row.Label);
        AutomationProperties.SetName(down, Texts.T("toolbar.customize.moveDown") + ": " + row.Label);
        Grid panel = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 8, Name = "ToolbarCustomizeRow_" + row.Id.Replace('.', '_') };
        Grid.SetColumn(grip, 0); Grid.SetColumn(onBar, 1); Grid.SetColumn(pinned, 2); Grid.SetColumn(up, 3); Grid.SetColumn(down, 4);
        panel.Children.Add(grip); panel.Children.Add(onBar); panel.Children.Add(pinned); panel.Children.Add(up); panel.Children.Add(down);
        RowView view = new() { Row = row, Panel = panel, OnBar = onBar, Pinned = pinned, Up = up, Down = down };
        _rows.Add(view);
        _list.Children.Add(panel);

        onBar.IsCheckedChanged += (_, _) =>
        {
            row.OnBar = onBar.IsChecked == true;
            pinned.IsEnabled = row.OnBar;
            if (!row.OnBar) { row.Pinned = false; pinned.IsChecked = false; }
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

    /// <summary>Alt+↑/↓ everywhere (⌥ on macOS); the primary key (⌘ on macOS, Ctrl elsewhere) does the same.</summary>
    internal static bool MovesRow(KeyModifiers modifiers) =>
        modifiers == KeyModifiers.Alt || modifiers == KeyModifiers.Control || modifiers == KeyModifiers.Meta;

    private void MoveRow(RowView view, int delta, Control? focus)
    {
        int from = _rows.IndexOf(view), to = from + delta;
        if (from < 0 || to < 0 || to >= _rows.Count || _rows[to].Row.Group != view.Row.Group) return; // the bar orders inside a group only
        _rows.RemoveAt(from);
        _rows.Insert(to, view);
        _list.Children.Move(from, to);
        RefreshArrows();
        if (focus != null && focus.IsEffectivelyEnabled) focus.Focus();
        else if (focus != null) view.OnBar.Focus(); // an arrow that became disabled at the end of the list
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
            .Select(row => new ToolbarCustomizeRow(row.Id, row.Label, row.DefaultOnBar, row.DefaultOnBar, pinned: false, row.Group))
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
            items.Add(new ToolbarItemChoice(row.Id, placement, _pinsOffered && row.OnBar && row.Pinned)); // a pin is a feature of the bars that overflow by width
        }
        string[] order = _rows.Select(view => view.Row.Id).ToArray();
        // An unchanged order is saved as "no order", so the bar keeps following its own order (and later additions).
        string[] baseline = _baselineOrder.Where(id => order.Contains(id)).ToArray();
        if (order.SequenceEqual(baseline, StringComparer.Ordinal)) order = Array.Empty<string>();
        ToolbarLabels labels = _labelsOffered && _labels.SelectedItem is ComboBoxItem { Tag: ToolbarLabels chosen } ? chosen : _initialLabels;
        return new ToolbarLayout(labels, order, items).Normalize();
    }
}
