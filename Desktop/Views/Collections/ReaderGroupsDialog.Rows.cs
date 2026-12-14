using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

public partial class ReaderGroupsDialog
{
    internal abstract class DisplayRow : INotifyPropertyChanged
    {
        private string _display = "";
        public string Display { get => _display; protected set => Set(ref _display, value, nameof(Display)); }
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
        protected void Set<T>(ref T field, T value, string property)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            Notify(property);
        }

        public override string ToString() => Display;
    }

    internal sealed class GroupRow : DisplayRow
    {
        private ReaderGroup _group;
        private string _name = "", _count = "";

        internal GroupRow(ReaderGroup group) { _group = group; Refresh(); }
        public Guid Id => _group.Id;
        public string Name => _name;
        public string Count => _count;

        internal void Refresh(ReaderGroup? current = null)
        {
            if (current != null) _group = current;
            Set(ref _name, _group.Name.Length == 0 ? Texts.T("readerGroups.newGroup") : _group.Name, nameof(Name));
            Set(ref _count, _group.Members.Count.ToString(Texts.Culture), nameof(Count));
            Display = $"{Name} · {Count} · {Id}";
        }
    }

    internal sealed class MemberRow(ReaderGroupCandidate item) : DisplayRow
    {
        private string _status = "", _position = "", _dragTip = "", _addLabel = "", _addName = "";
        private string _upName = "", _downName = "", _removeName = "";
        private bool _canMoveUp, _canMoveDown, _canRemove, _inGroup, _canAdd;

        public ReaderGroupCandidate Item { get; private set; } = item;
        public string ThreadId => Identity(Item.Id);
        public string Title => ThreadTitlePresentation.Display(Item.Id, Item.Title);
        public string Subtitle => string.IsNullOrWhiteSpace(Item.Title) || Title == ThreadId ? "" : ThreadId;
        public bool HasSubtitle => Subtitle.Length > 0;
        public string Status => _status;
        public string Position => _position;
        public string DragTip => _dragTip;
        public string UpName => _upName;
        public string DownName => _downName;
        public string RemoveName => _removeName;
        public string AddLabel => _addLabel;
        public string AddName => _addName;
        public bool InGroup => _inGroup;
        public bool CanMoveUp => _canMoveUp;
        public bool CanMoveDown => _canMoveDown;
        public bool CanRemove => _canRemove;
        public bool CanAdd => _canAdd;

        internal void Refresh(ReaderGroupCandidate? current = null)
        {
            if (current != null && current != Item)
            {
                Item = current;
                Notify(nameof(Title));
                Notify(nameof(Subtitle));
                Notify(nameof(HasSubtitle));
            }
            Set(ref _status, Texts.T(Item.HasLocalPosts ? "readerGroups.localPosts"
                : Item.Watched ? "readerGroups.watchedNoPosts" : "readerGroups.unavailableLocally"), nameof(Status));
            Set(ref _dragTip, Texts.T("toolbar.customize.drag"), nameof(DragTip));
            Set(ref _upName, ActionName("reader-groups.move-up"), nameof(UpName));
            Set(ref _downName, ActionName("reader-groups.move-down"), nameof(DownName));
            Set(ref _removeName, ActionName("reader-groups.remove-member"), nameof(RemoveName));
            RefreshAddLabel();
            Display = $"{ThreadId} · {Title} · {Status}";
        }

        private string ActionName(string id) => CommandCatalog.Label(id) + ": " + Title;

        internal void SetPosition(int index, int count, bool editable)
        {
            Set(ref _position, (index + 1).ToString(Texts.Culture), nameof(Position));
            Set(ref _canMoveUp, editable && index > 0, nameof(CanMoveUp));
            Set(ref _canMoveDown, editable && index < count - 1, nameof(CanMoveDown));
            Set(ref _canRemove, editable, nameof(CanRemove));
        }

        internal void SetMembership(bool inGroup, bool canAdd)
        {
            if (_inGroup != inGroup)
            {
                _inGroup = inGroup;
                Notify(nameof(InGroup));
                RefreshAddLabel();
            }
            Set(ref _canAdd, !inGroup && canAdd, nameof(CanAdd));
        }

        private void RefreshAddLabel()
        {
            Set(ref _addLabel, Texts.T(_inGroup ? "readerGroups.candidate.added" : "readerGroups.candidate.add"), nameof(AddLabel));
            Set(ref _addName, AddLabel + ": " + Title, nameof(AddName));
        }
    }

    private static Control GroupTemplate(GroupRow? row)
    {
        if (row == null) return new Grid();
        TextBlock name = RowLabel(row, nameof(GroupRow.Name));
        TextBlock count = RowLabel(row, nameof(GroupRow.Count), "caption", "tnum");
        Grid panel = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        panel.Children.Add(name);
        panel.Children.Add(count);
        Grid.SetColumn(count, 1);
        BindDescription(panel, row, nameof(DisplayRow.Display));
        return panel;
    }

    private Control MemberTemplate(MemberRow? row)
    {
        if (row == null) return new Grid();
        Border grip = new()
        {
            Name = "GroupMemberGrip", Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.SizeAll), Padding = new Thickness(WorkspaceMetrics.Space4),
            Child = CommandBindings.IconFromKey("list", 12, deferMask: true)
        };
        grip.Bind(ToolTip.TipProperty, RowBinding(row, nameof(MemberRow.DragTip)));
        grip.PointerPressed += (_, e) => BeginMemberDrag(row, grip, e);

        TextBlock position = RowLabel(row, nameof(MemberRow.Position), "caption", "tnum");
        StackPanel thread = ThreadLabel(row);
        Border pill = MemberStatus(row);
        StackPanel actions = new() { Classes = { "list-row-actions" }, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(MemberAction(row, "GroupMemberUp", WorkspaceIcons.ArrowUp, "reader-groups.move-up", nameof(MemberRow.CanMoveUp), nameof(MemberRow.UpName)));
        actions.Children.Add(MemberAction(row, "GroupMemberDown", WorkspaceIcons.ArrowDown, "reader-groups.move-down", nameof(MemberRow.CanMoveDown), nameof(MemberRow.DownName)));
        actions.Children.Add(MemberAction(row, "GroupMemberRemove", WorkspaceIcons.Close, "reader-groups.remove-member", nameof(MemberRow.CanRemove), nameof(MemberRow.RemoveName)));

        Grid panel = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space4,
            Children = { grip, position, thread, pill, actions }
        };
        Grid.SetColumn(position, 1);
        Grid.SetColumn(thread, 2);
        Grid.SetColumn(pill, 3);
        Grid.SetColumn(actions, 4);
        return panel;
    }

    private Button MemberAction(MemberRow row, string name, string icon, string id, string enabledProperty, string labelProperty)
    {
        Button button = new() { Name = name, Classes = { "row-action", "ghost" } };
        if (id == "reader-groups.remove-member") button.Classes.Add("danger");
        WorkspaceIcons.MakeSquare(button, icon, "");
        button.Bind(IsEnabledProperty, RowBinding(row, enabledProperty));
        BindDescription(button, row, labelProperty);
        ToolTip.SetShowOnDisabled(button, true);
        button.Click += (_, _) =>
        {
            if (!Editable || !_memberRows.Contains(row) || !button.IsEnabled) return;
            C<ListBox>("GroupMembers").SelectedItem = row;
            RunCommand(id);
        };
        return button;
    }

    private Control CandidateTemplate(MemberRow? row)
    {
        if (row == null) return new Grid();
        Button add = new() { Name = "GroupCandidateAdd", Classes = { "row-action", "subtle", "ghost" }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock label = RowLabel(row, nameof(MemberRow.AddLabel));
        Control plus = CommandBindings.ButtonIcon("plus", (int)WorkspaceMetrics.IconNormal, label, byKey: true);
        Control check = CommandBindings.ButtonIcon("check", (int)WorkspaceMetrics.IconNormal, label, byKey: true);
        plus.Name = "GroupCandidatePlus";
        check.Name = "GroupCandidateCheck";
        plus.Bind(IsVisibleProperty, new Binding(nameof(MemberRow.InGroup)) { Source = row, Converter = BoolConverters.Not });
        check.Bind(IsVisibleProperty, RowBinding(row, nameof(MemberRow.InGroup)));
        add.Content = new IconLabel(new Grid { Children = { plus, check } }, label);
        add.Bind(IsEnabledProperty, RowBinding(row, nameof(MemberRow.CanAdd)));
        BindDescription(add, row, nameof(MemberRow.AddName));
        ToolTip.SetShowOnDisabled(add, true);
        add.Click += (_, _) => AddCandidate(row, add);
        StackPanel thread = ThreadLabel(row);
        Grid panel = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8, Children = { thread, add } };
        Grid.SetColumn(add, 1);
        return panel;
    }

    internal static StackPanel ThreadLabel(MemberRow row)
    {
        TextBlock subtitle = RowLabel(row, nameof(MemberRow.Subtitle), "caption", "muted");
        subtitle.Bind(IsVisibleProperty, RowBinding(row, nameof(MemberRow.HasSubtitle)));
        StackPanel thread = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { RowLabel(row, nameof(MemberRow.Title)), subtitle }
        };
        BindDescription(thread, row, nameof(DisplayRow.Display));
        return thread;
    }

    internal static Border MemberStatus(MemberRow row)
    {
        TextBlock label = RowLabel(row, nameof(MemberRow.Status), "caption");
        label.TextWrapping = TextWrapping.Wrap;
        Border pill = new()
        {
            Child = label, Classes = { "status-pill" },
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 180
        };
        void SyncTone()
        {
            pill.Classes.Set("status-success", row.Item.HasLocalPosts);
            pill.Classes.Set("status-watching", !row.Item.HasLocalPosts && row.Item.Watched);
            pill.Classes.Set("status-paused", !row.Item.HasLocalPosts && !row.Item.Watched);
        }
        void OnRowChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(MemberRow.Status)) SyncTone();
        }
        SyncTone();
        pill.AttachedToVisualTree += (_, _) => { row.PropertyChanged += OnRowChanged; SyncTone(); };
        pill.DetachedFromVisualTree += (_, _) => row.PropertyChanged -= OnRowChanged;
        pill.Bind(ToolTip.TipProperty, RowBinding(row, nameof(MemberRow.Status)));
        return pill;
    }

    private static TextBlock RowLabel(DisplayRow row, string property, params string[] classes)
    {
        TextBlock text = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        text.Classes.AddRange(classes);
        text.Bind(TextBlock.TextProperty, RowBinding(row, property));
        return text;
    }

    private static Binding RowBinding(DisplayRow row, string property) => new(property) { Source = row };

    private static void BindDescription(Control control, DisplayRow row, string property)
    {
        Binding name = RowBinding(row, property);
        control.Bind(AutomationProperties.NameProperty, name);
        control.Bind(ToolTip.TipProperty, RowBinding(row, property));
    }

    private void AddCandidate(MemberRow row, Button button)
    {
        ListBox candidates = C<ListBox>("GroupCandidates");
        if (!Editable || SelectedGroup is not { } group || !candidates.Items.Contains(row)
            || group.Members.Contains(row.Item.Id) || !HasMemberCapacity(group, 1, MembershipCount)) return;
        // Transfer focus within the same result before its Add button becomes disabled.
        if (button.IsFocused) (candidates.ContainerFromItem(row) ?? candidates).Focus();
        AddMembers(group, [row.Item.Id], SelectedMember);
    }

    private void OnMemberKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        const string context = CommandCatalog.ReaderGroupsMembersContext;
        var bindings = ShortcutService.Current;
        string? command = bindings.Matches(e, "reader-groups.move-up", context) ? "reader-groups.move-up"
            : bindings.Matches(e, "reader-groups.move-down", context) ? "reader-groups.move-down" : null;
        if (command == null) return;
        e.Handled = true;
        RunCommand(command);
    }

    private IPointer? _memberPointer;
    private MemberRow? _draggedMember;

    private void BeginMemberDrag(MemberRow row, Border grip, PointerPressedEventArgs e)
    {
        if (_memberPointer != null || !Editable || _memberRows.Count < 2 || !_memberRows.Contains(row)
            || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        ListBox members = C<ListBox>("GroupMembers");
        members.SelectedItem = row;
        // Capture on the list, which stays attached when virtualization moves the dragged row's container.
        _draggedMember = row;
        _memberPointer = e.Pointer;
        e.Pointer.Capture(members);
        e.Handled = true;
    }

    private void OnMemberDrag(object? sender, PointerEventArgs e)
    {
        if (_draggedMember == null || _memberPointer != e.Pointer || !Editable || SelectedGroup is not { } group) return;
        ListBox list = C<ListBox>("GroupMembers");
        double y = e.GetPosition(list).Y;
        int from = _memberRows.IndexOf(_draggedMember);
        int target = from;
        foreach (Control container in list.GetRealizedContainers())
        {
            int index = list.IndexFromContainer(container);
            if (index < 0 || container.TranslatePoint(new Point(0, container.Bounds.Height / 2), list) is not { } center) continue;
            if (index > from && y > center.Y) target = Math.Max(target, index);
            if (index < from && y < center.Y) target = Math.Min(target, index);
        }
        if (target != from) MoveMember(group.Id, from, target);

        // Scroll one neighbouring row into reach when the pointer leaves the list.
        if (y < 0 && target > 0) list.ScrollIntoView(target - 1);
        else if (y > list.Bounds.Height && target < _memberRows.Count - 1) list.ScrollIntoView(target + 1);
        e.Handled = true;
    }

    private void EndMemberDrag()
    {
        IPointer? pointer = _memberPointer;
        _memberPointer = null;
        _draggedMember = null;
        if (pointer != null && ReferenceEquals(pointer.Captured, C<ListBox>("GroupMembers"))) pointer.Capture(null);
    }

    private void MoveMember(Guid group, int from, int to)
    {
        if (from == to || from < 0 || from >= _memberRows.Count || to < 0 || to >= _memberRows.Count) return;
        _draft!.MoveTo(group, from, to);
        ListBox list = C<ListBox>("GroupMembers");
        MemberRow row = _memberRows[from];
        _rendering = true;
        try
        {
            _memberRows.Move(from, to);
            list.SelectedItem = row;
        }
        finally { _rendering = false; }
        DraftChanged();
        RefreshActions();
    }
}
