using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

internal enum PluginListGroup { Chans, Boorus, Taggers, Other }
internal enum PluginListFilter { All, Active, Inactive, Problems, Account }

internal sealed record PluginListRow(string Id, string Target, PluginListGroup Group, string Name, string Search,
    string Status, bool Active, bool Problem, bool AccountRequired, bool? Enabled, string? ToggleHelp = null,
    string? Details = null, bool Warning = false, bool Dirty = false, bool Marked = false, bool ShowMark = false, bool CanToggle = true, bool Repair = false, bool IsGroup = false, bool Expanded = true, int GroupCount = 0)
{
    internal bool Matches(string query, PluginListFilter filter) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => Search.Contains(word, StringComparison.OrdinalIgnoreCase)) && (filter switch
        {
            PluginListFilter.Active => Active,
            PluginListFilter.Inactive => !Active,
            PluginListFilter.Problems => Problem,
            PluginListFilter.Account => AccountRequired,
            _ => true
        });

    internal static PluginListGroup Classify(IEnumerable<SourceCapabilities> sources, bool hasTaggers = false)
    {
        SourceCapabilities capabilities = sources.Aggregate(SourceCapabilities.None, (all, next) => all | next);
        if (capabilities.HasFlag(SourceCapabilities.PostSearch)) return PluginListGroup.Boorus;
        if ((capabilities & (SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog)) != 0) return PluginListGroup.Chans;
        return hasTaggers ? PluginListGroup.Taggers : PluginListGroup.Other;
    }
}

/// <summary>One finite viewport over group headers and data rows. IDs outlive recycled containers and candidate changes.</summary>
public sealed class PluginSelectionList : ListBox
{
    private readonly ObservableCollection<PluginListRow> _visible = new();
    private readonly HashSet<PluginListGroup> _collapsed = new();
    private readonly HashSet<PluginListGroup> _collapsedDuringSearch = new();
    private IReadOnlyList<PluginListRow> _matches = Array.Empty<PluginListRow>();
    private string? _selectedId;
    private bool _searching;
    private bool _updating;
    private int _focusRequest;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal event Action<PluginListRow>? Opened;
    internal event Action<PluginListRow, Control>? ToggleRequested;
    internal event Action<PluginListRow>? MarkRequested;
    internal event Action<PluginListRow>? RepairRequested;
    internal event Action<Control>? RowClearing;
    internal IReadOnlyList<PluginListRow> Matches => _matches;
    internal PluginListRow? Current => SelectedItem as PluginListRow;
    internal Func<bool>? CanInteract { get; set; }

    public PluginSelectionList()
    {
        Classes.Add("plugin-data-list");
        Focusable = true;
        AutoScrollToSelectedItem = false;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        ItemTemplate = new FuncDataTemplate<PluginListRow>((_, _) => new RowView(this), supportsRecycling: true);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        ItemsSource = _visible;
        ContainerPrepared += (_, e) =>
        {
            if (e.Container is not ListBoxItem item || item.DataContext is not PluginListRow row) return;
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            item.Classes.Set("plugin-group-header", row.IsGroup);
            AutomationProperties.SetAutomationId(item, "PluginListRow:" + Uri.EscapeDataString(row.Id));
            AutomationProperties.SetName(item, AccessibleName(row));
        };
        ContainerClearing += (_, e) =>
        {
            e.Container.ContextMenu?.Close();
            RowClearing?.Invoke(e.Container);
        };
        SelectionChanged += (_, _) => { if (!_updating && Current is { IsGroup: false } row) _selectedId = row.Id; };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble);
    }

    internal void Present(IReadOnlyList<PluginListRow> matches, bool searching)
    {
        _matches = matches;
        if (searching != _searching) _collapsedDuringSearch.Clear();
        _searching = searching;
        Rebuild();
    }

    internal void SelectId(string? id, bool reveal = false)
    {
        _selectedId = id;
        if (reveal && _matches.FirstOrDefault(row => row.Id == id) is { } row && Collapsed.Remove(row.Group)) Rebuild();
        SetSelection(id);
    }

    private HashSet<PluginListGroup> Collapsed => _searching ? _collapsedDuringSearch : _collapsed;

    private void Rebuild()
    {
        var next = new List<PluginListRow>();
        foreach (var group in _matches.GroupBy(row => row.Group).OrderBy(group => group.Key))
        {
            bool expanded = !Collapsed.Contains(group.Key);
            string name = Texts.T("plugins.list.group." + group.Key);
            next.Add(new("group:" + group.Key, "", group.Key, name, "", "",
                false, false, false, null, IsGroup: true, Expanded: expanded, GroupCount: group.Count()));
            if (expanded) next.AddRange(group);
        }
        if (_visible.SequenceEqual(next)) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var focusedId = ItemActivation.ItemAt<PluginListRow>(focused, this)?.Id;
        var focusPart = focused is Control control && AutomationProperties.GetAutomationId(control) is { } id ? id : null;
        string? cursor = Current?.Id ?? _selectedId;
        var anchor = GetRealizedContainers().OfType<ListBoxItem>()
            .Select(item => (Row: item.DataContext as PluginListRow, Position: item.TranslatePoint(default, this)))
            .Where(item => item.Position is { Y: >= 0 } && item.Row is not null)
            .OrderBy(item => item.Position!.Value.Y).FirstOrDefault().Row?.Id;
        bool sameOrder = _visible.Count == next.Count && _visible.Select(row => row.Id).SequenceEqual(next.Select(row => row.Id));
        _updating = true;
        try
        {
            if (sameOrder)
            {
                for (int i = 0; i < next.Count; i++)
                    if (_visible[i] != next[i]) _visible[i] = next[i];
            }
            else
            {
                // Keep unchanged data items so virtualization can preserve their containers and anchor.
                var wanted = next.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
                for (int i = _visible.Count - 1; i >= 0; i--)
                    if (!wanted.Contains(_visible[i].Id)) _visible.RemoveAt(i);
                for (int i = 0; i < next.Count; i++)
                {
                    if (i == _visible.Count || _visible[i].Id != next[i].Id)
                    {
                        int from = i == _visible.Count ? -1 : FindIndex(next[i].Id, i + 1);
                        if (from < 0) _visible.Insert(i, next[i]); else _visible.Move(from, i);
                    }
                    if (_visible[i] != next[i]) _visible[i] = next[i];
                }
            }
            int selected = FindIndex(cursor);
            SelectedIndex = selected >= 0 ? selected : FindIndex(_selectedId);
        }
        finally { _updating = false; }
        if (focusedId != null && FindIndex(focusedId) >= 0 && !ReferenceEquals(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement(), focused)) FocusId(focusedId, focusPart);
        else if (!sameOrder && FindIndex(anchor) is int at && at >= 0 && IsEffectivelyVisible) ScrollIntoView(at);
    }

    private int FindIndex(string? id, int start = 0)
    {
        if (id is null) return -1;
        for (int i = start; i < _visible.Count; i++) if (_visible[i].Id == id) return i;
        return -1;
    }

    private void SetSelection(string? id)
    {
        _updating = true;
        try { SelectedIndex = FindIndex(id); }
        finally { _updating = false; }
    }

    internal ListBoxItem? Realized(string? id) => FindIndex(id) is int index && index >= 0 ? ContainerFromIndex(index) as ListBoxItem : null;

    internal bool FocusId(string? id, string? part = null, NavigationMethod? method = null)
    {
        int index = FindIndex(id);
        if (!IsEffectivelyVisible || index < 0) return false;
        ScrollIntoView(index);
        int request = ++_focusRequest;
        bool FocusContainer()
        {
            if (Realized(id) is not { IsEffectivelyVisible: true } item) return false;
            if (part != null && item.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(child => AutomationProperties.GetAutomationId(child) == part && child.IsEffectivelyVisible) is { } child
                && child.Focus(method ?? NavigationMethod.Unspecified)) return true;
            return item.Focus(method ?? NavigationMethod.Directional);
        }
        if (!FocusContainer()) Dispatcher.UIThread.Post(() =>
        {
            if (request == _focusRequest && IsEffectivelyVisible) FocusContainer();
        }, DispatcherPriority.Loaded);
        return true;
    }

    internal bool FocusCursor(NavigationMethod? method = null) =>
        FocusId(Current?.Id ?? _selectedId, method: method) || FocusId(_visible.FirstOrDefault()?.Id, method: method);

    internal void AttachTypeAhead()
    {
        PluginListRow[] rows = [];
        TypeAheadSearch.Attach(this,
            () => { rows = _visible.Where(row => !row.IsGroup).ToArray(); return rows.Select(row => row.Name).ToArray(); },
            () => Current is { } current ? Array.IndexOf(rows, current) : -1,
            index => { SelectedItem = rows[index]; FocusId(rows[index].Id); },
            source => MainWindow.IsListCommandSource(source, this),
            () => IsEffectivelyVisible && CanInteract?.Invoke() != false);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || CanInteract?.Invoke() == false
            || ItemActivation.IsOwnedByInteractivePart(e.Source, this)) return;
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End && _visible.Count > 0)
        {
            SelectedIndex = e.Key switch
            {
                Key.Home => 0, Key.End => _visible.Count - 1, Key.Up => Math.Max(0, SelectedIndex - 1),
                _ => Math.Min(_visible.Count - 1, SelectedIndex + 1)
            };
            FocusCursor();
            e.Handled = true;
        }
        else if ((ItemActivation.ItemAt<PluginListRow>(e.Source, this) ?? Current) is { } row)
        {
            if (ItemActivation.IsPrimaryKey(e)) Activate(row);
            else if (row.IsGroup && e.Key is Key.Left or Key.Right)
            {
                if (row.Expanded == (e.Key == Key.Left)) Activate(row);
            }
            else if (e.Key == Key.Space && !row.IsGroup)
            {
                if (row.ShowMark) MarkRequested?.Invoke(row);
                else if (row.CanToggle && row.Enabled.HasValue && Realized(row.Id) is { } item) ToggleRequested?.Invoke(row, item);
            }
            else return;
            e.Handled = true;
        }
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (CanInteract?.Invoke() == false || ItemActivation.IsOwnedByInteractivePart(e.Source, this)
            || ItemActivation.ItemAt<PluginListRow>(e.Source, this) is not { } row) return;
        Activate(row);
        e.Handled = true;
    }

    private void Activate(PluginListRow row)
    {
        if (!row.IsGroup) { Opened?.Invoke(row); return; }
        if (!Collapsed.Add(row.Group)) Collapsed.Remove(row.Group);
        Rebuild();
        FocusId(row.Id);
    }

    private static string AccessibleName(PluginListRow row) => row.IsGroup
        ? Texts.T(row.Expanded ? "plugins.list.expanded" : "plugins.list.collapsed",
            Texts.T("plugins.list.groupCount", row.Name, row.GroupCount))
        : string.Join(" · ", new[] { row.Name, Texts.T("plugins.list.group." + row.Group),
            row.Enabled switch { true => Texts.T("plugins.step.enabled"), false => Texts.T("plugins.state.disabled"), _ => null },
            row.Status, row.Details, row.Dirty ? Texts.T("plugins.draft") : null }.Where(value => !string.IsNullOrEmpty(value)));

    private sealed class RowView : Panel
    {
        private readonly TrimTipTextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly StatusLabel _status = new();
        private readonly StatusLabel _repairStatus = new();
        private readonly Button _repair = new() { Classes = { "bar-flat", "plugin-row-review" }, Focusable = false };
        private readonly CheckBox _mark = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, IsTabStop = false };
        private readonly ToggleSwitch _toggle = new() { OnContent = null, OffContent = null, [!WidthProperty] = new DynamicResourceExtension("Workspace.Size.SwitchTrack"), VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
        private readonly TrimTipTextBlock _groupName = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly IconGlyph _groupChevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight, compact: true);
        private readonly TextBlock _groupCount = new() { Classes = { "muted", "tnum" }, VerticalAlignment = VerticalAlignment.Center };

        internal RowView(PluginSelectionList list)
        {
            _groupName[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
            _groupCount[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
            _repair.Content = _repairStatus;
            var statusSlot = new Panel
            {
                MaxWidth = 150, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Children = { _status, _repair }
            };
            var identity = new Grid { ColumnDefinitions = new("Auto,*"), Children = { _mark, _name } };
            Grid.SetColumn(_name, 1);
            var rowGrid = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space8, Children = { identity, statusSlot, _toggle } };
            Grid.SetColumn(statusSlot, 1);
            Grid.SetColumn(_toggle, 2);
            var rowBody = new Border
            {
                Child = rowGrid,
                [!MinHeightProperty] = new DynamicResourceExtension("Workspace.Layout.RowHeight.Comfortable"),
                Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space4),
                Classes = { "plugin-list-row" }
            };
            var groupGrid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.IconTextGapCompact,
                Children = { _groupChevron, _groupName, _groupCount } };
            Grid.SetColumn(_groupName, 1);
            Grid.SetColumn(_groupCount, 2);
            var groupBody = new Border
            {
                Child = groupGrid,
                [!MinHeightProperty] = new DynamicResourceExtension("Workspace.Layout.RowHeight.Active"),
                Padding = new Thickness(WorkspaceMetrics.Space12, 0)
            };
            Children.AddRange([rowBody, groupBody]);
            AutomationProperties.SetAutomationId(_toggle, "PluginRowSwitch");
            AutomationProperties.SetAutomationId(_mark, "PluginRowMark");
            AutomationProperties.SetAutomationId(_repair, "PluginRowRepair");
            _repair.Click += (_, _) =>
            {
                if (DataContext is PluginListRow row && list.CanInteract?.Invoke() != false) list.RepairRequested?.Invoke(row);
            };
            _toggle.Click += (_, _) =>
            {
                if (DataContext is not PluginListRow row) return;
                _toggle.IsChecked = row.Enabled ?? row.Active;
                if (list.CanInteract?.Invoke() != false) list.ToggleRequested?.Invoke(row, _toggle);
            };
            _mark.Click += (_, _) =>
            {
                if (DataContext is PluginListRow row && list.CanInteract?.Invoke() != false) list.MarkRequested?.Invoke(row);
            };
            DataContextChanged += (_, _) =>
            {
                if (DataContext is not PluginListRow row) return;
                groupBody.IsVisible = row.IsGroup;
                rowBody.IsVisible = !row.IsGroup;
                if (row.IsGroup)
                {
                    _groupChevron.Role = row.Expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
                    _groupName.Text = row.Name;
                    _groupCount.Text = row.GroupCount.ToString(Texts.Culture);
                    return;
                }

                _name.Text = row.Name + (row.Dirty ? " *" : "");
                _name.FontWeight = row.Enabled == true ? FontWeight.SemiBold : FontWeight.Normal;
                _name.Classes.Set("muted", row.Enabled == false);
                _status.IsVisible = !row.Repair;
                _repair.IsVisible = row.Repair;
                if (row.Repair)
                {
                    _repairStatus.Present(row);
                    AutomationProperties.SetName(_repair, row.Name + " · " + Texts.T("plugins.repair.review"));
                    ToolTip.SetTip(_repair, row.Details ?? row.Status);
                }
                else _status.Present(row);
                ToolTip.SetTip(statusSlot, row.Details ?? row.Status);
                statusSlot.IsVisible = row.Status.Length > 0 || !string.IsNullOrEmpty(row.Details);
                _toggle.IsEnabled = row.CanToggle && row.Enabled.HasValue;
                _toggle.IsChecked = row.Enabled ?? row.Active;
                ToolTip.SetTip(_toggle, row.ToggleHelp);
                ToolTip.SetShowOnDisabled(_toggle, true);
                AutomationProperties.SetName(_toggle, row.Name);
                AutomationProperties.SetHelpText(_toggle, row.ToggleHelp ?? string.Empty);
                _mark.IsVisible = row.ShowMark;
                _mark.IsChecked = row.Marked;
                AutomationProperties.SetName(_mark, Texts.T("plugins.list.mark", row.Name));
            };
        }
    }
    private sealed class StatusLabel : Grid
    {
        private readonly TextBlock _label = new()
        {
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        private readonly Avalonia.Controls.Shapes.Path _icon = WorkspaceIcons.CreatePath(WorkspaceIcons.SeverityError, inheritForeground: false);

        internal StatusLabel()
        {
            _label[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
            ColumnDefinitions = new("Auto,*");
            VerticalAlignment = VerticalAlignment.Center;
            _icon.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_label, 1);
            Children.AddRange([_icon, _label]);
        }

        internal void Present(PluginListRow row)
        {
            _label.Text = row.Status;
            bool warning = row.Warning && row.Enabled != false;
            _label.Classes.Set("workspace-error", warning);
            _label.Classes.Set("muted", !warning);
            _icon.IsVisible = row.Warning;
            ColumnSpacing = row.Warning ? WorkspaceMetrics.Space4 : 0;
            _icon.Classes.Set("plugin-row-error", warning);
            _icon.Classes.Set("plugin-row-muted", !warning);
        }
    }
}
