using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// Work views (WorkViewPolicy.Tagging.cs): the page only applies the table. Progress, start, list and errors are the page in every
// view; the stamp set and the filter stay as tools (a filter other than "All entries" is a state, R6); shortcuts live in Help;
// queue management uses the toolbar's measured space. Row commands stay in the context menu and keys.
public sealed partial class TaggingPage
{
    private WorkView _workView = WorkView.Advanced;

    internal WorkView CurrentWorkView => _workView;

    private void InitializeWorkView()
    {
        WorkViewElement.SetId(_progress, "tagging.progress");
        WorkViewElement.SetId(_start, "tagging.start");
        WorkViewElement.SetId(_list, "tagging.list");
        WorkViewElement.SetId(_error, "tagging.error");
        WorkViewElement.SetId(_filter, "tagging.filter");
        AutomationProperties.SetAutomationId(_list, "tagging.list");
        AutomationProperties.SetAutomationId(_filter, "tagging.filter");
        WorkViewElement.SetId(_group, "tagging.group");
        WorkViewElement.SetId(_help, "tagging.help");
        WorkViewElement.SetId(_selectionBar, "tagging.selection-bar");
        WorkViewElement.SetId(_selectionText, "tagging.selection.status");
        WorkViewElement.SetId(_selTag, "tagging.selection.tag");
        WorkViewElement.SetId(_selDone, "tagging.selection.done");
        WorkViewElement.SetId(_selStamp, SelectionStampPolicyId);
        WorkViewElement.SetId(_selMore, "tagging.selection.more");
        WorkViewElement.SetId(_selClear, "tagging.selection.clear");
        WorkViewElement.SetId(_add, "tagging.toolbar.add");
        WorkViewElement.SetId(_groupManage, "tagging.toolbar.groups");
        WorkViewElement.SetId(_clearDone, "tagging.toolbar.clear-done");
        WorkViewElement.SetId(_clear, "tagging.toolbar.clear");
        ToolbarCustomization.Changed += OnToolbarCustomizationChanged;
    }

    private void OnToolbarCustomizationChanged()
    {
        if (_queueWork.Ended) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshWorkView();
        else Dispatcher.UIThread.Post(RefreshWorkView);
    }

    /// <summary>Applies <paramref name="view"/> (when the page is built and whenever the window changes its view).</summary>
    internal void ApplyWorkView(WorkView view)
    {
        if (_queueWork.Ended) return;
        _workView = view;
        RefreshWorkView();
    }

    private void RefreshWorkView()
    {
        if (_queueWork.Ended) return;
        Button[] queue = QueueActions;
        foreach (Button action in queue) WorkViewPresenter.ApplyToolBarItem(action, _workView);
        string?[] ids = queue.Select(WorkViewElement.GetId).ToArray();
        var order = ToolbarCustomization.ArrangeOrder(ids.Select(id => (id, 0)).ToArray(),
            ToolbarCustomization.Current.For(_actions.Name!).Order);
        for (int i = 0; i < order.Count; i++)
        {
            int item = Array.IndexOf(ids, order[i]);
            if (item < 0) continue;
            int current = _actions.Children.IndexOf(queue[item]);
            if (current != i) _actions.Children.Move(current, i);
        }
        WorkViewGate.Apply(_progress, _workView, stateVisible: _queueWork.Queue.Count > 0);
        WorkViewGate.Apply(_error, _workView, stateVisible: !string.IsNullOrEmpty(_errorText.Text));
        WorkViewGate.Apply(_clearConfirm, _workView, stateVisible: _clearConfirm.IsVisible);
        WorkViewGate.Apply(_stampButton, _workView);
        UpdateStampPinState();
        UpdateSelectionBar();
        _header.InvalidateProjection();
    }
}
