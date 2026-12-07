using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    internal const string SelectionBarKey = "TaggingSelectionBar";
    internal const string SelectionStampPolicyId = "tagging.selection.stamp";

    private readonly Border _selectionBar = new() { Name = "TaggingSelectionBar", Classes = { "tagging-selection" }, IsVisible = false,
        Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space8) };
    private readonly TextBlock _selectionText = new() { Name = "TaggingSelectionStatus", Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _selTag = new TaggingActivationButton() { Name = "TaggingSelectionTag", Classes = { "bar-button" } };
    private readonly Button _selDone = new TaggingActivationButton() { Name = "TaggingSelectionDone", Classes = { "bar-button" } };
    private readonly Button _selStamp = new TaggingActivationButton() { Name = "TaggingSelectionStamp", IsVisible = false, Classes = { "bar-button" } };
    // Model suggestions and similarity live in the selection and row menus (A-TA); keep these detached fields for source compatibility.
    private readonly Button _selSimilar = new TaggingActivationButton() { Name = "TaggingSelectionSimilar", IsVisible = false, Classes = { "bar-button" } };
    private readonly Button _selSuggestions = new TaggingActivationButton() { Name = "TaggingSelectionSuggestions", IsVisible = false, Classes = { "bar-button" } };
    private readonly Button _selMore = new TaggingActivationButton() { Name = "TaggingSelectionMore", Classes = { "bar-button" } };
    private readonly TaggingControlRow _selectionRow = new() { Name = "TaggingSelectionRow" };
    private readonly StackPanel _selectionEnd = new() { Name = "TaggingSelectionEnd", Classes = { "workspace-tool-group" } };
    private readonly Button _selClear = new TaggingActivationButton() { Name = "TaggingSelectionClear", Classes = { "bar-button" } };
    private ContextMenuHost? _selectionMenuHost;
    private TagQueueKey[] _lastSelectionKeys = Array.Empty<TagQueueKey>();
    private TagQueueKey? _lastSelectionLead;

    internal Border SelectionBar => _selectionBar;
    internal TextBlock SelectionText => _selectionText;
    internal Button SelectionTagButton => _selTag;
    internal Button SelectionDoneButton => _selDone;
    internal Button SelectionStampButton => _selStamp;
    internal Button SelectionSimilarButton => _selSimilar;
    internal Button SelectionMoreButton => _selMore;
    internal Button SelectionClearButton => _selClear;

    internal bool IsSelectionStampPinned =>
        WorkViewPolicy.Rank(WorkViewPolicy.Resolve(SelectionStampPolicyId, _workView)) >= WorkViewPolicy.Rank(Presence.Direct);

    private Control BuildSelectionBar()
    {
        AutomationProperties.SetLiveSetting(_selectionText, AutomationLiveSetting.Polite);
        _selTag.Click += (_, _) => OpenActions.Start(() => RowsAllowed(Selected) && CanRowCommand(SelectionTagCommand)
            ? TagSelectionAsync(_selTag) : Task.CompletedTask, "tagging.selection.tag");
        _selDone.Click += (_, _) => OpenActions.Start(() => ExecuteRowCommandAsync(TaggingCommands.MarkDone), "tagging.selection.done");
        _selStamp.Click += (_, _) => OpenActions.Start(() => ExecuteRowCommandAsync(TaggingCommands.ApplyStamp, explain: true), "tagging.selection.stamp");
        AutomationProperties.SetAutomationId(_selStamp, SelectionStampPolicyId);
        CommandBindings.ShowIconBeforeText(_selStamp, CommandCatalog.Get(TaggingCommands.ApplyStamp).Icon,
            showLabel: _selectionRow.GetObservable(TaggingControlRow.ShowActionLabelsProperty));
        AutomationProperties.SetAutomationId(_selSimilar, "tagging.selection.similar");
        AutomationProperties.SetAutomationId(_selSuggestions, "tagging.selection.suggestions");
        PopupToggle.Prepare(_selMore);
        _selectionMenuHost = new ContextMenuHost(_selMore, ComposeSelectionMenu, fallbackFocus: () => FocusContent(), toggle: true);
        _selMore.Click += (_, _) => ShowSelectionMenu();
        CommandBindings.ShowIconBeforeText(_selMore, CommandCatalog.Get("menu.context-open").Icon,
            showLabel: _selectionRow.GetObservable(TaggingControlRow.ShowActionLabelsProperty));
        _selClear.Click += (_, _) => ClearSelection();
        _selectionBar.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None
                || OpenSelectionMenu != null || OpenListMenu != null) return;
            if (DismissStampByEscape() || TryDismissClearQuestion()) { e.Handled = true; return; }
            e.Handled = true;
            ClearSelection();
        };

        StackPanel actions = new() { Name = "TaggingSelectionActions", Classes = { "workspace-tool-group" },
            Children = { _selTag, _selDone, _selStamp, _selMore } };
        AutomationProperties.SetControlTypeOverride(_selectionEnd, AutomationControlType.Group);
        _selectionEnd.Children.AddRange([_selectionText, _selClear]);
        _selectionRow.Children.AddRange([actions, _selectionEnd]);
        _selectionRow.CompactActions = actions;
        _selectionRow.TrailingChild = _selectionEnd;
        _selectionBar.Child = _selectionRow;
        CommandBindings.ObservePresentation(_selectionBar, UpdateSelectionBar);
        return _selectionBar;
    }

    private void LocalizeSelection()
    {
        AutomationProperties.SetName(_selectionBar, Texts.T("tagging.page.selection.name"));
        AutomationProperties.SetName(_selectionEnd, Texts.T("media.selection.exportScope"));
        _selMore.Content = Texts.T("workview.more");
        string clear = Texts.T("media.selection.clear");
        WorkspaceIcons.MakeSquare(_selClear, WorkspaceIcons.CloseSmall, clear);
        string tip = clear + " · " + ShortcutGesture.Parse("Escape").Display(EffectiveShortcutBindings.CurrentPlatform);
        AutomationProperties.SetHelpText(_selClear, tip);
        ToolTip.SetTip(_selClear, tip);
        UpdateSelectionBar();
    }

    internal int SelectedCount => ActiveList.SelectedItems?.Count ?? 0;

    internal void ClearSelection()
    {
        TagQueueKey? focus = FocusedResultKey() ?? Lead?.Key;
        ActiveList.SelectedItems?.Clear();
        FocusContent(focus);
    }

    private string SelectionTagCommand => SelectedCount > 1 ? TaggingCommands.TagTogether : TaggingCommands.Tag;

    private static string SelectionMenuName(int count) => count > 0
        ? Texts.T("tagging.page.selection.name") + " · " + MediaLibraryCatalog.SelectionCount(count)
        : Texts.T("tagging.page.selection.name");

    private ContextMenuBuilder? ComposeSelectionMenu()
    {
        TaggingCommandContext context = CommandContext();
        if (context.Lead is not { } lead || !RowsAllowed(context.Selected)) return null;
        TagQueueKey[] keys = context.Selected.Select(row => row.Key).ToArray();
        TagQueueKey leadKey = lead.Key;
        int scopeRevision = FocusWalkScopeRevision;
        bool Current() => !_queueWork.Ended && Lead?.Key == leadKey && keys.SequenceEqual(Selected.Select(row => row.Key))
            && RowsAllowed(context.Selected);
        Action Invoke(string id) => () => OpenActions.Start(() =>
            !Current() || (id == TaggingCommands.ContinueHere && scopeRevision != FocusWalkScopeRevision)
                ? Task.CompletedTask
                : ExecuteRowCommandAsync(id, explain: id == TaggingCommands.FindSimilar), "tagging.selection.more");

        string menuName = SelectionMenuName(context.Selected.Count);
        bool singleSuggestions = context.Selected.Count == 1 && HasSuggestions(lead.Item);
        bool singleSimilar = context.Selected.Count == 1 && FindSimilar != null;
        if (!singleSuggestions && !singleSimilar)
            return TaggingQueueMenu.ComposeSelection(context, Invoke).Named(menuName);

        ContextMenuModel baseModel = TaggingQueueMenu.ComposeSelection(context, Invoke).ToModel();
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(menuName);
        for (int section = 0; section < baseModel.Sections.Count; section++)
        {
            if (section > 0) menu.Section();
            if (section == baseModel.Sections.Count - 1)
            {
                if (singleSuggestions)
                    menu.Item("tagging.suggestions", Texts.T("tagging.page.suggestions.open"),
                        () => OpenActions.Start(() => Current() ? ShowTagSuggestionsAsync(lead.Item) : Task.CompletedTask, "tagging.suggestions"),
                        icon: "search");
                if (singleSimilar)
                {
                    TaggingCommandState similar = TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, context);
                    menu.Command(TaggingCommands.FindSimilar, Invoke(TaggingCommands.FindSimilar),
                        similar.Available, similar.Reason, keyContext: "tagging");
                }
                menu.Section();
            }
            foreach (ContextMenuEntry entry in baseModel.Sections[section])
            {
                if (entry.Kind == ContextMenuEntryKind.Submenu)
                {
                    if (entry.Children is { } children && children.Any(section => section.Count > 0))
                        menu.Submenu(entry.Id, entry.Label, new ContextMenuModel(children), entry.Available, entry.Reason, entry.Icon, entry.Tooltip);
                }
                else if (entry.CommandId is { } commandId)
                    menu.Command(commandId, entry.Invoke ?? (() => { }), entry.Available, entry.Reason,
                        label: entry.Label, entryId: entry.Id, showShortcut: entry.ShowShortcut,
                        dangerous: entry.Dangerous, keyContext: entry.KeyContext);
                else
                    menu.Item(entry.Id, entry.Label, entry.Invoke ?? (() => { }), entry.Available, entry.Reason,
                        icon: entry.Icon, dangerous: entry.Dangerous, tooltip: entry.Tooltip);
            }
        }
        return menu;
    }

    internal ContextMenuModel? SelectionMenuModel() => ComposeSelectionMenu()?.ToModel();
    internal void ShowSelectionMenu()
    {
        ActiveMenuHost?.Close();
        _selectionMenuHost?.Activate();
    }
    internal ContextMenu? OpenSelectionMenu => _selectionMenuHost?.OpenMenu;

    private bool CanShowPinnedSelectionStamp(TaggingCommandContext context) =>
        _queueWork.StampNames.Count > 0
        && TagServices != null
        && _queueWork.Loaded
        && _queueWork.LoadError == null
        && TaggingRowCommands.Taggable(context.Selected).Count > 0;

    private void UpdateSelectionBar()
    {
        TagQueueKey[] currentKeys = SelectedKeys();
        TagQueueKey? currentLead = Lead?.Key;
        if (!_lastSelectionKeys.SequenceEqual(currentKeys) || _lastSelectionLead != currentLead)
        {
            _lastSelectionKeys = currentKeys;
            _lastSelectionLead = currentLead;
            CloseOpenMenus();
        }

        int count = SelectedCount;
        bool hasSelection = count > 0;
        _selectionText.Text = hasSelection ? MediaLibraryCatalog.SelectionCount(count) : string.Empty;
        TaggingCommandContext context = CommandContext();
        bool allowed = hasSelection && context.Selected.All(row => TaggingItemAllowedForDisplay(row.Item));
        SetSelectionAction(_selTag, SelectionTagCommand, context, allowed);
        SetSelectionAction(_selDone, TaggingCommands.MarkDone, context, allowed);

        bool stampVisible = allowed && CanShowPinnedSelectionStamp(context) && IsSelectionStampPinned;
        if (!stampVisible && _selStamp.IsFocused)
        {
            if (_selTag.IsEffectivelyVisible && _selTag.IsEffectivelyEnabled) _selTag.Focus();
            else ActiveList.Focus();
        }
        _selStamp.IsVisible = stampVisible;
        if (stampVisible) UpdateSelectionStampAction(context);

        string moreName = SelectionMenuName(count);
        ToolTip.SetTip(_selMore, moreName);
        AutomationProperties.SetName(_selMore, moreName);
        AutomationProperties.SetHelpText(_selMore, moreName);
        _selMore.IsEnabled = !hasSelection || allowed;

        // One primary goal per state: walkthrough leads without selection, tagging leads when rows are selected.
        _start.Classes.Set("primary", _emptyKind == TaggingEmptyKind.None && !hasSelection);
        _selTag.Classes.Set("primary", hasSelection && _selTag.IsEnabled);
        _selDone.Classes.Set("primary", false);
        _selStamp.Classes.Set("primary", false);

        if (!hasSelection) _selectionMenuHost?.Close();
        WorkViewGate.Apply(_selectionBar, _workView, stateVisible: hasSelection);
        _selClear.IsEnabled = hasSelection;
        _selectionRow.InvalidateMeasure();
    }

    private void UpdateSelectionStampAction(TaggingCommandContext context)
    {
        TaggingCommandState state = TaggingRowCommands.Evaluate(TaggingCommands.ApplyStamp, context);
        IReadOnlyList<string> names = _queueWork.StampNames;
        string label = Texts.T("media.selection.stampCount", names.Count.ToString("N0", Texts.Culture));
        string tip = CommandBindings.Tooltip(TaggingCommands.ApplyStamp, state.Reason, visibleLabel: label, keyContext: "tagging");
        if (names.Count > 0) tip += "\n" + string.Join(Texts.Culture.TextInfo.ListSeparator + " ", names);
        _selStamp.Content = label;
        string icon = CommandCatalog.Get(TaggingCommands.ApplyStamp).Icon;
        if (IconButtons.KeyOf(_selStamp) != icon)
            CommandBindings.ShowIconBeforeText(_selStamp, icon, showLabel: _selectionRow.GetObservable(TaggingControlRow.ShowActionLabelsProperty));
        _selStamp.IsEnabled = state.Available;
        ToolTip.SetTip(_selStamp, tip);
        ToolTip.SetShowOnDisabled(_selStamp, true);
        AutomationProperties.SetName(_selStamp, label);
        AutomationProperties.SetHelpText(_selStamp, tip);
    }

    private void SetSelectionAction(Button button, string id, TaggingCommandContext context, bool allowed)
    {
        TaggingCommandState state = allowed || context.Selected.Count == 0
            ? TaggingRowCommands.Evaluate(id, context)
            : new TaggingCommandState(false, MediaMenuReasons.Unavailable);
        string label = CommandCatalog.Label(id);
        string tip = CommandBindings.Tooltip(id, state.Reason, keyContext: "tagging");
        button.Content = label;
        string icon = CommandCatalog.Get(id).Icon;
        if (IconButtons.KeyOf(button) != icon)
            CommandBindings.ShowIconBeforeText(button, icon, showLabel: _selectionRow.GetObservable(TaggingControlRow.ShowActionLabelsProperty),
                opensMenu: id == SelectionTagCommand);
        button.IsEnabled = state.Available;
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, tip);
    }
}
