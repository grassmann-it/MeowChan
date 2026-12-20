using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tags;

namespace MeowChan;

/// <summary>TG2's named queue scopes: the page keeps the existing state-filter seam and narrows it with this selection.</summary>
public sealed partial class TaggingPage
{
    private readonly ComboBox _group = new() { Name = "TaggingGroup", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _groupManage = new() { Name = "TaggingGroupManage", Classes = { "bar-flat" } };
    private ContextMenuHost? _groupManageHost;
    private string? _selectedGroupId;
    private bool _ungroupedSelected;
    private bool _groupLocalizing;

    internal ComboBox GroupBox => _group;
    internal string? SelectedGroupId => _selectedGroupId;
    internal bool UngroupedGroupSelected => _ungroupedSelected;
    internal IReadOnlyList<TaggingGroupChoice> GroupChoices => TaggingQueueView.GroupChoices(_queueWork.Queue);
    internal Button GroupManageButton => _groupManage;

    private Func<TagQueueItem, bool>? _effectiveScope;
    private (TaggingQueueFilter Filter, string? GroupId, bool Ungrouped, Func<TagQueueItem, bool>? Custom) _renderedScope;
    internal int FocusWalkScopeRevision { get; private set; }

    private void CaptureScope(TagQueueSnapshot queue)
    {
        var scope = (Filter, _selectedGroupId, _ungroupedSelected, Scope);
        if (scope != _renderedScope)
        {
            _renderedScope = scope;
            FocusWalkScopeRevision++;
        }

        bool untagged = Filter == TaggingQueueFilter.Untagged;
        if (!untagged && Scope == null && _selectedGroupId == null && !_ungroupedSelected)
        {
            _effectiveScope = null;
            return;
        }
        var keys = queue.Items.Where(item => TaggingQueueView.InGroup(item, _selectedGroupId, _ungroupedSelected)
            && (Scope == null || Scope(item))
            && (!untagged || (_userData?.TagSnapshot != null && _userData.LacksMediaTags(EntryOf(item)))))
            .Select(item => item.Key).ToHashSet();
        _effectiveScope = item => keys.Contains(item.Key);
    }

    // The combo box builds its selection box while ItemsSource is being swapped, and then the item is null for a moment:
    // the template must tolerate that (an exception here aborted Render and left the queue table empty).
    internal static FuncDataTemplate<TaggingGroupChoice> GroupChoiceTemplate() =>
        new((choice, _) => new IconLabel(CommandBindings.IconFromKey("folder", deferMask: true),
            new TrimTipTextBlock { Text = choice?.Label }));

    private void InitializeGroups()
    {
        AutomationProperties.SetAutomationId(_group, "tagging.group");
        // Closed field: one line trimmed with the tooltip (TrimTipTextBlock, kept for callers and tests); the open drop-down
        // wraps the whole name instead, so long DE/RU group names stay readable there (like TagManagerDialog's merge target).
        _group.ItemTemplate = new FuncDataTemplate<TaggingGroupChoice>((choice, _) => new TextBlock { Text = choice?.Label, TextWrapping = TextWrapping.Wrap });
        _group.SelectionBoxItemTemplate = GroupChoiceTemplate();
        _group.SelectionChanged += (_, _) =>
        {
            if (_groupLocalizing || _group.SelectedItem is not TaggingGroupChoice choice) return;
            _selectedGroupId = choice.Id;
            _ungroupedSelected = choice.Ungrouped;
            _queueWork.SelectGroup(_selectedGroupId, _ungroupedSelected);
            Render();
        };
        PopupToggle.Prepare(_groupManage);
        ToolTip.SetShowOnDisabled(_groupManage, true);
        _groupManageHost = new ContextMenuHost(_group, ComposeGroupManageMenu, fallbackFocus: () => FocusContent(),
            resolveOrigin: () => _groupManage.IsEffectivelyVisible && _groupManage.IsAttachedToVisualTree() ? _groupManage : _group,
            acceptSource: _ => !_group.IsDropDownOpen, toggle: true, allowNativeContextKey: true);
        _groupManage.Click += (_, _) => _groupManageHost?.Activate();
        RenderGroups();
    }

    private void RenderGroups()
    {
        IReadOnlyList<TaggingGroupChoice> choices = GroupChoices;
        if (_group.ItemsSource is IReadOnlyList<TaggingGroupChoice> displayed && displayed.SequenceEqual(choices))
            choices = displayed;
        TaggingGroupChoice selected = choices.FirstOrDefault(choice => choice.Id == _selectedGroupId && choice.Ungrouped == _ungroupedSelected)
            ?? choices[0];
        _selectedGroupId = selected.Id;
        _ungroupedSelected = selected.Ungrouped;
        _queueWork.SelectGroup(_selectedGroupId, _ungroupedSelected);
        _groupLocalizing = true;
        try
        {
            if (!ReferenceEquals(_group.ItemsSource, choices)) _group.ItemsSource = choices;
            if (!ReferenceEquals(_group.SelectedItem, selected)) _group.SelectedItem = selected;
        }
        finally { _groupLocalizing = false; }
        // The button stays usable while "New group" is: the entries inside the menu carry their own enabled rules.
        _groupManage.IsEnabled = CanChange;
        ToolTip.SetTip(_group, selected.Label);
        AutomationProperties.SetHelpText(_group, selected.Label);
    }

    private void LocalizeGroups()
    {
        string manage = Texts.T("tagging.page.group.manage");
        SetHeaderContent(_groupManage, TaggingCommands.GroupMenuIcon, manage, opensMenu: true);
        ToolTip.SetTip(_groupManage, manage);
        AutomationProperties.SetName(_groupManage, manage);
        AutomationProperties.SetName(_group, Texts.T("tagging.page.group"));
        RenderGroups();
    }

    /// <summary>
    /// Runs a group menu action whose task nobody awaits (a menu callback is synchronous). A failure does not vanish in the dropped task:
    /// it is said in the page's status line, like the failure of any other queue change.
    /// </summary>
    private async Task RunGroupAction(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_queueWork.Ended) return;
            ShowStatus(TagQueueActions.DescribeFailure(error));
        }
    }

    private async Task CreateGroupDialogAsync()
    {
        IReadOnlyList<TaggingQueueRow> selected = Selected;
        string? name = await GroupNameDialog.ShowAsync(this, Texts.T("tagging.page.group.new"), string.Empty);
        if (name == null) return;
        bool done = await _queueWork.CreateGroupAsync(name, selected.Select(row => row.Key).ToArray());
        if (done) _selectedGroupId = _queueWork.Queue.Groups[^1].Id;
        Show();
        ShowStatus(_queueWork.Status);
    }

    private async Task RenameGroupDialogAsync()
    {
        if (_selectedGroupId == null || _queueWork.Queue.Group(_selectedGroupId) is not { } group) return;
        string? name = await GroupNameDialog.ShowAsync(this, Texts.T("tagging.page.group.rename"), group.Name);
        if (name == null) return;
        bool done = await _queueWork.RenameGroupAsync(group.Id, name);
        Show();
        ShowStatus(_queueWork.Status);
        if (done) RenderGroups();
    }

    private async Task DeleteGroupAsync()
    {
        if (_selectedGroupId == null || TopLevel.GetTopLevel(this) is not Window owner || _queueWork.Queue.Group(_selectedGroupId) is not { } group) return;
        string message = Texts.T("tagging.page.group.delete.ask", group.Name);
        if (group.Stamp.Count > 0) message += "\n" + Texts.T("tagging.page.group.delete.stamp");
        if (group.Checklist.Count > 0) message += "\n" + Texts.T("tagging.checklist.delete");
        bool confirmed = await DialogPrompt.ConfirmAsync(owner, Texts.T("tagging.page.group.delete"),
            message, Texts.T("tagging.page.group.delete"), Texts.T("action.cancel"), automationId: "tagging.group.delete");
        if (!confirmed) return;
        bool done = await _queueWork.DeleteGroupAsync(group.Id);
        if (done) { _selectedGroupId = null; _ungroupedSelected = true; }
        Show();
        ShowStatus(_queueWork.Status);
    }

    private async Task EditChecklistAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        string? groupId = _selectedGroupId;
        TagQueueGroup? group = _queueWork.Queue.Groups.FirstOrDefault(candidate => candidate.Id == groupId);
        string scope = group?.Name ?? Texts.T("tagging.page.group.ungrouped");
        Window dialog = DialogWindow.Create(Texts.T("tagging.checklist.edit", scope), DialogSize.S, modal: true, heightToContent: true);
        string hint = Texts.T("tagging.checklist.input", TagQueueSnapshot.MaximumStamp);
        TextBox input = new()
        {
            Text = string.Join(Environment.NewLine, _queueWork.Queue.ChecklistFor(groupId)),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 220
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(input, ScrollBarVisibility.Disabled);
        TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
        input.TextChanged += (_, _) => error.Text = string.Empty;
        StackPanel field = DialogSections.Field(Texts.T("tagging.checklist.title"), input, hint);
        Button save = new() { Content = Texts.T("tagging.checklist.save"), Classes = { "primary" } };
        Button cancel = new() { Content = Texts.T("action.cancel"), Classes = { "subtle" } };
        save.Click += (_, _) =>
        {
            string[] names = (input.Text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            HashSet<string> keys = new(StringComparer.Ordinal);
            if (names.Length > TagQueueSnapshot.MaximumStamp
                || names.Any(name => !PrivateTagName.TryCreate(name, out PrivateTagName? tag, out _) || tag == null || !keys.Add(tag.Key)))
            {
                error.Text = Texts.T("tagging.checklist.invalid");
                return;
            }
            dialog.Close(names);
        };
        cancel.Click += (_, _) => dialog.Close(null);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(field), DialogFooter.Build(save, new Control[] { cancel }), DialogFrame.ErrorStrip(error)), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(null));
        dialog.Opened += (_, _) => input.Focus();
        string[]? result = await dialog.ShowDialog<string[]?>(owner);
        if (result != null) await AfterAsync(_queueWork.SetChecklistAsync(groupId, result));
    }

    /// <summary>The "Manage groups" menu as plain data (tests and smokes).</summary>
    internal ContextMenuModel? GroupManageMenuModel() => ComposeGroupManageMenu().ToModel();

    // New group, Rename and Delete as the three buttons were: the same handlers and the same enabled rules (RenameGroup and DeleteGroup
    // need a named group to be selected).
    private ContextMenuBuilder ComposeGroupManageMenu()
    {
        bool named = _selectedGroupId != null && CanChange;
        return new ContextMenuBuilder().Named(Texts.T("tagging.page.group.manage"))
            .Item("tagging.group.new", Texts.T("tagging.page.group.newMenu"), () => _ = RunGroupAction(CreateGroupDialogAsync),
                CanChange, icon: TaggingCommands.GroupNewIcon)
            .Item("tagging.group.rename", Texts.T("tagging.page.group.rename"), () => _ = RunGroupAction(RenameGroupDialogAsync),
                named, icon: CommandCatalog.Get("reader-groups.rename").Icon)
            .Item("tagging.group.delete", Texts.T("tagging.page.group.delete"), () => _ = RunGroupAction(DeleteGroupAsync),
                named, icon: CommandCatalog.Get("reader-groups.delete").Icon)
            .Item("tagging.group.checklist", Texts.T("tagging.checklist.edit", _queueWork.ActiveGroup?.Name ?? Texts.T("tagging.page.group.ungrouped")),
                () => _ = RunGroupAction(EditChecklistAsync), CanChange, icon: "check-square");
    }

    private Task AssignSelectionToGroupAsync(string? groupId) => AfterAsync(_queueWork.AssignGroupAsync(Selected.Select(row => row.Key).ToArray(), groupId));

    private sealed class GroupNameDialog
    {
        internal static async Task<string?> ShowAsync(Control owner, string title, string initial)
        {
            if (TopLevel.GetTopLevel(owner) is not Window windowOwner) return null;
            Window dialog = DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
            string label = Texts.T("tagging.page.group.name");
            TextBox input = new() { Text = initial, PlaceholderText = label };
            StackPanel field = DialogSections.Field(label, input);
            Button cancel = new() { Content = Texts.T("action.cancel"), Classes = { "subtle" } };
            Button accept = new() { Content = Texts.T("queue.ask.yes"), Classes = { "primary" } };
            accept.Click += (_, _) => dialog.Close((input.Text ?? string.Empty).Trim());
            cancel.Click += (_, _) => dialog.Close(null);
            input.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; dialog.Close((input.Text ?? string.Empty).Trim()); } };
            DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(field),
                DialogFooter.Build(accept, new Control[] { cancel })), modal: true);
            DialogEscape.Attach(dialog, close: () => dialog.Close(null));
            dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
            string? result = await dialog.ShowDialog<string?>(windowOwner);
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
    }
}
