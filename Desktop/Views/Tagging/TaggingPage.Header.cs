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
    private bool _headerMetricsValid;
    private double _startNaturalWidth, _progressNaturalWidth, _helpNaturalWidth, _panelSlotNaturalWidth,
        _selectionEndNaturalWidth, _groupNaturalWidth, _filterNaturalWidth;
    private (double Count, double Label, double Preview) _stampNaturalWidths;
    private Button[] QueueActions { get; }
    private Button[] SelectionActions { get; }

    private void InvalidateHeaderMetrics() => _headerMetricsValid = false;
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
        _columnsButton.Classes.AddRange(["bar-flat", "view-trigger"]);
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
        _viewSwitch.TabIndex = 0;
        ListViewAction.TabIndex = 0;
        GridViewAction.TabIndex = 1;
        _columnsButton.TabIndex = 2;
        _panelSlot.TabIndex = 3;
        _panelToggle.TabIndex = 3;
        // Keep the plan's indices local to the page so reverse traversal can reach
        // the preceding workspace control after leaving the first header group.
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        _header.TabIndex = 0;
        KeyboardNavigation.SetTabNavigation(_header, KeyboardNavigationMode.Local);
        foreach (Control group in _header.Children)
            if (!ReferenceEquals(group, _selMore)) KeyboardNavigation.SetTabNavigation(group, KeyboardNavigationMode.Local);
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
        Thickness padding = show ? HeaderLabelPadding : HeaderIconPadding;
        if (content.ShowLabel == show && button.Padding == padding) return;
        content.ShowLabel = show;
        button.Padding = padding;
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

    private double NaturalWidth(Control control, ref double cached)
    {
        if (!control.IsVisible) return 0;
        if (_headerMetricsValid && cached > 0 && control.IsMeasureValid) return cached;
        control.Measure(Size.Infinity);
        cached = control.DesiredSize.Width;
        return cached;
    }

    private TaggingHeaderMetrics ReadHeaderMetrics()
    {
        double startWidth = NaturalWidth(_start, ref _startNaturalWidth);
        double progressOverhead = NaturalWidth(_progress, ref _progressNaturalWidth) - TaggingHeaderSettings.ProgressTrackFloor;
        double helpWidth = NaturalWidth(_help, ref _helpNaturalWidth);
        double panelSlotWidth = NaturalWidth(_panelSlot, ref _panelSlotNaturalWidth);
        double selectionEndWidth = NaturalWidth(_selectionEnd, ref _selectionEndNaturalWidth);
        if (!_headerMetricsValid)
            _groupNaturalWidth = PreferredGroupWidth();
        double filterWidth = NaturalWidth(_filter, ref _filterNaturalWidth);
        if (!_headerMetricsValid || _stampNaturalWidths.Label <= 0)
            _stampNaturalWidths = (StampWidth(TaggingStampTier.Count), StampWidth(TaggingStampTier.Label), StampWidth(TaggingStampTier.Preview));
        _headerMetricsValid = true;
        TaggingHeaderWidths add = HeaderButtonWidths(_add);
        ToolbarLayout addLayout = ToolbarCustomization.Current.For(_addAndHelp.Name!);
        if (addLayout.LabelFor(WorkViewElement.GetId(_add)) == ToolbarItemLabel.Icon) add = add with { Text = add.Icon };
        else if (addLayout.LabelFor(WorkViewElement.GetId(_add)) == ToolbarItemLabel.Text) add = add with { Icon = add.Text };
        TaggingHeaderWidths list = HeaderButtonWidths(ListViewAction), grid = HeaderButtonWidths(GridViewAction);
        TaggingHeaderWidths columns = _columnsButton.IsVisible ? HeaderButtonWidths(_columnsButton) : default;
        double overlap = LayoutHelper.RoundLayoutValue(ListViewAction.BorderThickness.Right, LayoutHelper.GetLayoutScale(_viewSwitch));
        double EndWidth(double view, double column) => GroupWidth(GroupWidth(view - overlap, column), panelSlotWidth);
        // Keep the localized default choice readable before spending spare width on optional labels.
        double groupMinimum = _group.SelectedItem is TaggingGroupChoice { Id: null, Ungrouped: false }
            ? _groupNaturalWidth : TaggingHeaderSettings.GroupMinWidth;
        double filterMinimum = groupMinimum + WorkspaceMetrics.Space8 + TaggingHeaderSettings.FilterMinWidth;
        double filterPreferred = _groupNaturalWidth + WorkspaceMetrics.Space8
            + Math.Max(TaggingHeaderSettings.FilterMinWidth, filterWidth);
        Thickness selectionPadding = _selectionBar.Padding, selectionBorder = _selectionBar.BorderThickness;
        double selectionEnd = selectionEndWidth + selectionPadding.Left + selectionPadding.Right
            + selectionBorder.Left + selectionBorder.Right;
        int openQueueMenu = OpenSelectionMenu != null ? _header.Plan?.QueueMenu ?? 0 : 0;
        int openSelectionMenu = OpenSelectionMenu != null && _selectionBar.IsVisible ? _header.Plan?.SelectionMenu ?? 0 : 0;
        return new(startWidth, progressOverhead, WorkspaceMetrics.Space8,
            _progress.IsVisible, new(GroupWidth(add.Icon, helpWidth), GroupWidth(add.Text, helpWidth)),
            new(_stampNaturalWidths.Count, _stampNaturalWidths.Label), _stampNaturalWidths.Preview,
            new(filterMinimum, filterPreferred), new(EndWidth(list.Icon + grid.Icon, columns.Icon), EndWidth(list.Text + grid.Text, columns.Text)),
            selectionEnd, WorkspaceMetrics.InputHeight,
            QueueActions.Select((button, index) => ReadAction(button, _actions.Name!, !ActionToolBar.GetOmitted(button),
                IsInline(openQueueMenu, index))).ToArray(),
            SelectionActions.Select((button, index) => ReadAction(button, SelectionBarKey,
                index != 2 || _selectionStampOffered, IsInline(openSelectionMenu, index))).ToArray(), _selectionBar.IsVisible, _selectionMenuAllowed);
    }

    private double PreferredGroupWidth()
    {
        if (_group.SelectedItem is not TaggingGroupChoice choice) return TaggingHeaderSettings.GroupMinWidth;

        // The selection box can already be trimmed when measured. Shape the full choice label to get its preferred width.
        double textWidth = new FormattedText(choice.Label, Texts.Culture, _group.FlowDirection,
            new Typeface(_group.FontFamily, _group.FontStyle, _group.FontWeight, _group.FontStretch),
            _group.FontSize, _group.Foreground).Width;
        Thickness padding = _group.Padding;
        double chrome = padding.Left + padding.Right + WorkspaceMetrics.ChevronNormal + WorkspaceMetrics.Space12
            + WorkspaceMetrics.IconNormal + 2 * WorkspaceMetrics.IconTextGap;
        return Math.Clamp(Math.Ceiling(textWidth + chrome), TaggingHeaderSettings.GroupMinWidth, TaggingHeaderSettings.GroupMaxWidth);
    }

    private static TaggingHeaderAction ReadAction(Button button, string layoutKey, bool offered, bool inOpenMenu = false)
    {
        string? id = WorkViewElement.GetId(button);
        var layouts = ToolbarCustomization.Current;
        bool forcedMenu = inOpenMenu || id != null && ToolbarCustomization.IsForcedMenu(layouts, id);
        ToolbarItemLabel label = layouts.For(layoutKey).LabelFor(id);
        if (id == "tagging.toolbar.clear" && label == ToolbarItemLabel.Default) label = ToolbarItemLabel.Text;
        return new(offered ? HeaderButtonWidths(button) : default, label, forcedMenu,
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

        int[] order = new int[_header.Children.Count];
        Array.Fill(order, int.MaxValue);
        for (int i = 0; i < plan.Placements.Length; i++)
            order[(int)plan.Placements[i].Group] = 16 * i;
        for (int i = 0; i < _header.Children.Count; i++)
            if (_header.Children[i].TabIndex != order[i]) _header.Children[i].TabIndex = order[i];
        if (focusedHeader && focused?.IsEffectivelyVisible == false)
        {
            if (!_selMore.IsEffectivelyVisible || !_selMore.Focus()) FocusContent();
        }
    }

    private static void ProjectActions(Button[] buttons, int shown, int labelled)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            bool visible = IsInline(shown, i);
            if (visible) SetHeaderLabel(buttons[i], IsInline(labelled, i));
            if (buttons[i].IsVisible != visible) buttons[i].IsVisible = visible;
        }
    }

    private void DescribeHeaderMore()
    {
        string name = _selectionMenuAllowed ? SelectionMenuName(SelectedCount)
            : Texts.T("tagging.page.title") + " · " + ActionToolBar.OverflowAccessibleName(QueueOverflowCount);
        AutomationProperties.SetAutomationId(_selMore, _selectionMenuAllowed ? "tagging.selection.more" : "tagging.actions.more");
        if (!_selectionMenuAllowed && QueueOverflowCount == 1
            && QueueActions.FirstOrDefault(IsQueueOverflowed) is { } single && !ReferenceEquals(single, _clear)
            && WorkViewElement.GetId(single) is { } id && !ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, id)
            && (IconButtons.KeyOf(single) ?? MenuIcons.KeyOf((single.Content as IconLabel)?.Icon)) is { } icon
            && AutomationProperties.GetName(single) is { } label)
        {
            name = label;
            WorkViewMoreSurface.ApplyActionIcon(_selMore, icon, name, ToolTip.GetTip(single) as string);
        }
        else
        {
            WorkViewMoreSurface.Apply(_selMore, name);
            ToolTip.SetTip(_selMore, name);
        }
        AutomationProperties.SetHelpText(_selMore, name);
    }
}
