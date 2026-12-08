using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private static readonly Thickness HeaderLabelPadding = new(8, 4);
    private static readonly Thickness HeaderIconPadding = new(0, 4);
    private Button[] QueueActions { get; }
    private Button[] SelectionActions { get; }
    internal bool SelectionStampOnBar => _selectionStampOffered && IsInline(_header.Plan?.SelectionInline ?? 0, 2);
    internal int QueueOverflowCount => System.Numerics.BitOperations.PopCount((uint)(_header.Plan?.QueueMenu ?? 0));
    internal bool IsQueueOverflowed(Button action) => IsInline(_header.Plan?.QueueMenu ?? 0, Array.IndexOf(QueueActions, action));
    private static bool IsInline(int mask, int index) => index >= 0 && (mask & 1 << index) != 0;

    private static StackPanel HeaderGroup(string name) => new()
    {
        Name = name, Orientation = Orientation.Horizontal,
        [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Space.BarGap")
    };

    private void InitializeHeaderControls()
    {
        _addAndHelp.Children.AddRange([_add, _help]);
        _actions.Children.AddRange(QueueActions);
        _panelSlot.Children.Add(_panelToggle);
        _listPresentation.Children.AddRange([_viewSwitch, _columnsButton, _panelSlot]);
        _add.Classes.Add("bar-flat");
        _columnsButton.Classes.Add("bar-flat");
        _clearDone.Classes.Add("bar-flat");
        _clear.Classes.Add("bar-flat");
        foreach (Button button in new[] { _start, _add, _help, _stampButton, _groupManage, _clearDone, _clear,
                     ListViewAction, GridViewAction, _columnsButton, _selTag, _selDone, _selStamp, _selClear, _selMore })
        {
            button[!MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.Input");
            button[!MinWidthProperty] = new DynamicResourceExtension("Workspace.Size.Input");
            button.VerticalAlignment = VerticalAlignment.Center;
        }
        _help.MinWidth = WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact;
        KeyboardNavigation.SetTabNavigation(_header, KeyboardNavigationMode.Local);
    }

    private static void PrepareHeaderLabel(Button button)
    {
        if (button.Content is not IconLabel content) return;
        content.Label.TextTrimming = TextTrimming.None;
        content.ReserveCompactMenuSlots = true;
        if (content.Children.Count > 2 && content.Children[2] is IconGlyph chevron)
            chevron.SlotSize = WorkspaceMetrics.ChevronCompact;
    }

    private static void SetHeaderLabel(Button button, bool show)
    {
        if (button.Content is not IconLabel content) return;
        content.ShowLabel = show;
        button.Padding = show ? HeaderLabelPadding : HeaderIconPadding;
    }

    private static void SetHeaderContent(Button button, string icon, string label, bool opensMenu = false)
    {
        if (button.Content is GalleryToolbarActionContent content && MenuIcons.KeyOf(content.Icon) == icon)
            content.Text = label;
        else
        {
            button.Content = new GalleryToolbarActionContent(CommandBindings.NamedIcon(icon), label,
                opensMenu ? WorkspaceIcons.CreateChevron(compact: true) : null) { ShowLabel = true };
            PrepareHeaderLabel(button);
        }
    }

    private static double FaceWidth(Button button, double face, Thickness padding)
    {
        Thickness border = button.BorderThickness;
        return Math.Ceiling(Math.Max(button.MinWidth, face + padding.Left + padding.Right + border.Left + border.Right));
    }

    private static TaggingHeaderWidths HeaderButtonWidths(Button button)
    {
        if (button.Content is IconLabel face)
            return new(FaceWidth(button, face.WidthForLabel(false), HeaderIconPadding),
                FaceWidth(button, face.WidthForLabel(true), HeaderLabelPadding));
        button.Measure(Size.Infinity);
        return new(button.DesiredSize.Width, button.DesiredSize.Width);
    }

    private static double GroupWidth(double first, double second, double gap = WorkspaceMetrics.Space8) =>
        first + second + (first > 0 && second > 0 ? gap : 0);

    private TaggingHeaderMetrics ReadHeaderMetrics()
    {
        _start.Measure(Size.Infinity);
        _progressText.Measure(Size.Infinity);
        _help.Measure(Size.Infinity);
        _panelSlot.Measure(Size.Infinity);
        _selectionEnd.Measure(Size.Infinity);
        _group.Measure(Size.Infinity);
        _filter.Measure(Size.Infinity);
        TaggingHeaderWidths add = HeaderButtonWidths(_add);
        ToolbarLayout addLayout = ToolbarCustomization.Current.For(_addAndHelp.Name!);
        if (addLayout.LabelFor(WorkViewElement.GetId(_add)) == ToolbarItemLabel.Icon) add = add with { Text = add.Icon };
        else if (addLayout.LabelFor(WorkViewElement.GetId(_add)) == ToolbarItemLabel.Text) add = add with { Icon = add.Text };
        TaggingHeaderWidths list = HeaderButtonWidths(ListViewAction), grid = HeaderButtonWidths(GridViewAction);
        TaggingHeaderWidths columns = _columnsButton.IsVisible ? HeaderButtonWidths(_columnsButton) : default;
        double overlap = LayoutHelper.RoundLayoutValue(ListViewAction.BorderThickness.Right, LayoutHelper.GetLayoutScale(_viewSwitch));
        double EndWidth(double view, double column) => GroupWidth(GroupWidth(view - overlap, column), _panelSlot.DesiredSize.Width);
        double filterMinimum = TaggingHeaderSettings.GroupMinWidth + WorkspaceMetrics.Space8 + TaggingHeaderSettings.FilterMinWidth;
        double filterPreferred = Math.Max(TaggingHeaderSettings.GroupMinWidth, _group.DesiredSize.Width) + WorkspaceMetrics.Space8
            + Math.Max(TaggingHeaderSettings.FilterMinWidth, _filter.DesiredSize.Width);
        Thickness selectionPadding = _selectionBar.Padding, selectionBorder = _selectionBar.BorderThickness;
        double selectionEnd = _selectionEnd.DesiredSize.Width + selectionPadding.Left + selectionPadding.Right
            + selectionBorder.Left + selectionBorder.Right;
        int openQueueMenu = OpenSelectionMenu != null ? _header.Plan?.QueueMenu ?? 0 : 0;
        int openSelectionMenu = OpenSelectionMenu != null && _selectionBar.IsVisible ? _header.Plan?.SelectionMenu ?? 0 : 0;
        return new(_start.DesiredSize.Width, _progressText.DesiredSize.Width + WorkspaceMetrics.Space4, WorkspaceMetrics.Space8,
            _progress.IsVisible, new(GroupWidth(add.Icon, _help.DesiredSize.Width), GroupWidth(add.Text, _help.DesiredSize.Width)),
            new(StampWidth(TaggingStampTier.Count), StampWidth(TaggingStampTier.Label)), StampWidth(TaggingStampTier.Preview),
            new(filterMinimum, filterPreferred), new(EndWidth(list.Icon + grid.Icon, columns.Icon), EndWidth(list.Text + grid.Text, columns.Text)),
            selectionEnd, WorkspaceMetrics.InputHeight,
            QueueActions.Select((button, index) => ReadAction(button, _actions.Name!, !ActionToolBar.GetOmitted(button),
                IsInline(openQueueMenu, index))).ToArray(),
            SelectionActions.Select((button, index) => ReadAction(button, SelectionBarKey,
                index != 2 || _selectionStampOffered, IsInline(openSelectionMenu, index))).ToArray(), _selectionBar.IsVisible, _selectionMenuAllowed);
    }

    private static TaggingHeaderAction ReadAction(Button button, string layoutKey, bool offered, bool inOpenMenu = false)
    {
        string? id = WorkViewElement.GetId(button);
        var layouts = ToolbarCustomization.Current;
        bool forcedMenu = inOpenMenu || id != null && ToolbarCustomization.IsForcedMenu(layouts, id);
        return new(offered ? HeaderButtonWidths(button) : default, layouts.For(layoutKey).LabelFor(id), forcedMenu,
            id != null && layouts.ChoiceOf(id)?.Pinned == true, ActionToolBar.GetOverflowPriority(button),
            layoutKey == WorkViewPolicy.TaggingToolbarLabels.Key
                && WorkViewPolicy.TaggingToolbarLabels.RankOf(id).Class == ToolbarLabelClass.Core);
    }

    private void ProjectHeader(TaggingHeaderPlan plan)
    {
        if (_queueWork.Ended) return;
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool focusedHeader = focused != null && _header.IsVisualAncestorOf(focused);
        ToolbarItemLabel addChoice = ToolbarCustomization.Current.For(_addAndHelp.Name!).LabelFor(WorkViewElement.GetId(_add));
        SetHeaderLabel(_add, addChoice == ToolbarItemLabel.Text || addChoice != ToolbarItemLabel.Icon && plan.AddLabel);
        SetHeaderLabel(ListViewAction, plan.ViewLabels);
        SetHeaderLabel(GridViewAction, plan.ViewLabels);
        SetHeaderLabel(_columnsButton, plan.ViewLabels);
        SetStampTier(plan.StampTier);
        ProjectActions(QueueActions, plan.QueueInline, plan.QueueLabels);
        ProjectActions(SelectionActions, plan.SelectionInline, plan.SelectionLabels);
        _actions.IsVisible = plan.QueueInline != 0;
        _selectionRow.ColumnSpacing = plan.SelectionInline != 0 ? WorkspaceMetrics.Space8 : 0;
        _selMore.IsVisible = _selectionMenuAllowed || plan.QueueMenu != 0;
        DescribeHeaderMore();
        if (OpenSelectionMenu is { IsOpen: true } && _openHeaderMenuOverflow != CurrentHeaderMenuOverflow())
            SyncOpenHeaderMenu();

        foreach (var (group, index) in plan.Placements.Select((slot, index) => (slot.Group, index)))
        {
            int tab = 16 * index;
            foreach (Control control in HeaderTabStops(group)) control.TabIndex = tab++;
        }
        if (focusedHeader && focused?.IsEffectivelyVisible == false)
        {
            if (!_selMore.IsEffectivelyVisible || !_selMore.Focus()) FocusContent();
        }
    }

    private static void ProjectActions(Button[] buttons, int shown, int labelled)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            if (IsInline(shown, i)) SetHeaderLabel(buttons[i], IsInline(labelled, i));
            buttons[i].IsVisible = IsInline(shown, i);
        }
    }

    private IEnumerable<Control> HeaderTabStops(TaggingHeaderGroup group) => group switch
    {
        TaggingHeaderGroup.Walk => [_start],
        TaggingHeaderGroup.AddAndHelp => _addAndHelp.Children,
        TaggingHeaderGroup.Stamp => [_stampButton],
        TaggingHeaderGroup.Filters => [_group, _filter],
        TaggingHeaderGroup.Queue => _actions.Children.Where(control => control.IsVisible),
        TaggingHeaderGroup.Selection => [..SelectionActions.Where(control => control.IsVisible), _selClear],
        TaggingHeaderGroup.End => [ListViewAction, GridViewAction, _columnsButton, _panelToggle],
        TaggingHeaderGroup.More => [_selMore],
        _ => throw new ArgumentOutOfRangeException(nameof(group)),
    };

    private void DescribeHeaderMore()
    {
        string name = _selectionMenuAllowed ? SelectionMenuName(SelectedCount)
            : Texts.T("tagging.page.title") + " · " + ActionToolBar.OverflowAccessibleName(QueueOverflowCount);
        AutomationProperties.SetAutomationId(_selMore, _selectionMenuAllowed ? "tagging.selection.more" : "tagging.actions.more");
        ToolTip.SetTip(_selMore, name);
        AutomationProperties.SetName(_selMore, name);
        AutomationProperties.SetHelpText(_selMore, name);
    }
}
