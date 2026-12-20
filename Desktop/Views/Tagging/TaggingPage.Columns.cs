using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// View edits the media sidebar and the table's optional preview column. Hiding that column preserves the row's semantic order.
/// </summary>
public sealed partial class TaggingPage
{
    private readonly Button _columnsButton = new() { Name = "TaggingColumnsButton" };
    private bool _showPreviewColumn = true;
    private const string PanelViewId = "tagging.view.panel";
    private const string PreviewColumnId = "tagging.preview-column";
    private ViewFlyout _taggingView = null!;
    internal Action? OpenViewSettings { get; set; }
    internal ViewFlyout TaggingView => _taggingView;

    internal bool ShowPreviewColumn => _showPreviewColumn;
    internal bool CanTogglePreviewColumn => !_queueWork.Ended && _viewMode == TaggingViewMode.List;
    internal Grid ColumnHeader => _columnHeader;
    internal TaggingHeader Header => _header;
    internal Button ColumnsButton => _columnsButton;
    internal Action<bool>? SavePreviewColumn { get; set; }

    private void InitializeColumns()
    {
        WorkViewElement.SetId(_columnsButton, "tagging.columns");
        _list.Classes.Set("with-preview", _showPreviewColumn);
        _taggingView = new("TaggingViewFlyout", ReadTaggingView, ApplyTaggingView, "view.allSettings", () => OpenViewSettings?.Invoke());
        _taggingView.BindTrigger(_columnsButton);
        _columnHeader.ContextRequested += (_, e) =>
        {
            if (_queueWork.Ended || !CanTogglePreviewColumn) return;
            e.Handled = true;
            _taggingView.Show(_columnsButton);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || _queueWork.Ended || ShortcutService.IsCapturing
                || CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source)
                || !ShortcutService.Current.Matches(e, "tagging.view", "tagging")) return;
            e.Handled = true;
            if (_taggingView.IsOpen) _taggingView.Hide();
            else _taggingView.Show(_columnsButton);
        }, RoutingStrategies.Bubble);
    }

    private void LocalizeColumnTrigger()
    {
        string name = Texts.T("view.name");
        SetHeaderContent(_columnsButton, ViewFlyout.Icon, name, opensMenu: true);
        ToolTip.SetTip(_columnsButton, CommandBindings.Tooltip("tagging.view", null, name, "tagging"));
        AutomationProperties.SetName(_columnsButton, name);
    }

    internal void RestorePreviewColumn(bool visible) => SetPreviewColumnVisible(visible, save: false);

    internal void TogglePreviewColumn()
    {
        if (!CanTogglePreviewColumn) return;
        SetPreviewColumnVisible(!_showPreviewColumn);
    }

    private ViewFlyoutModel ReadTaggingView()
    {
        ReaderMediaSidebar sidebar = EnsureTaggingPanel();
        LayoutMenuModel dock = _taggingDock!.Menu();
        string panel = Texts.T("media.layout.panel");
        List<ViewRow> shows = [ViewRow.Switch(new(LayoutMenuRowKind.Toggle, PanelViewId, panel)
        {
            Checked = PanelEnabled,
            DisabledReason = _tagBusy ? Texts.T("view.taggingBusy") : null
        })];
        if (sidebar.CanConfigureAutomaticSections)
        {
            shows.Add(ViewRow.Switch(new(LayoutMenuRowKind.Toggle, MediaInfoSections.InfoKey, Texts.T(MediaInfoSections.InfoKey))
                { Checked = sidebar.InfoVisible, IconKey = "info" }));
            shows.Add(ViewRow.Switch(MediaInfoSections.AutomaticRow(sidebar.AutomaticSections)));
            shows.Add(ViewRow.Switch(MediaTagDock.FillRow(_host.Config.TagDock.FillFreeSpace)));
        }
        return new(
        [
            new("view.show", shows),
            new("view.arrange", [ViewFlyout.Placement(panel, dock), ViewRow.Switch(dock.Find(MediaLayoutMenu.LockId)!)]),
            new("view.rows",
            [
                ViewRow.Switch(new(LayoutMenuRowKind.Toggle, PreviewColumnId, Texts.T("command.tagging.preview-column"))
                {
                    Checked = _showPreviewColumn,
                    DisabledReason = CanTogglePreviewColumn ? null : Texts.T("view.listRequired")
                })
            ])
        ], MediaLayoutMenu.ResetRow(_panelLayoutLocked));
    }

    private void ApplyTaggingView(LayoutMenuRow row)
    {
        switch (row.Id)
        {
            case PanelViewId: TogglePanel(); break;
            case MediaInfoSections.InfoKey: EnsureTaggingPanel().ToggleInfoPanel(); break;
            case MediaInfoSections.AutomaticKey: EnsureTaggingPanel().SetAutomaticSections(!row.Checked); break;
            case MediaTagDock.FillKey: SavePanelSetting?.Invoke(config => config.TagDock = config.TagDock with { FillFreeSpace = !row.Checked }); break;
            case PreviewColumnId: TogglePreviewColumn(); break;
            case MediaLayoutMenu.ResetId:
                SetPreviewColumnVisible(true);
                if (!_panelEnabled || _panelInfo.TaggingPagePanelClosedWide) SetPanelChoices(true, false);
                ApplyPanelPlacement(MediaSidebarPlacement.Auto);
                ApplyPanelDockHeight(Config.TaggingPanelDockHeightDefault, manual: false);
                EnsureTaggingPanel().SetAutomaticSections(true);
                break;
            default: _taggingDock?.Apply(row); break;
        }
    }

    private void OpenTaggingViewFromPanel() => Dispatcher.UIThread.Post(() =>
    {
        if (!_queueWork.Ended && _columnsButton.IsEffectivelyVisible) _taggingView.Show(_columnsButton);
    }, DispatcherPriority.Background);

    private void SetPreviewColumnVisible(bool visible, bool save = true)
    {
        if (_showPreviewColumn == visible) return;
        _showPreviewColumn = visible;
        _list.Classes.Set("with-preview", visible);
        LocalizeColumns();
        _list.ItemTemplate = RowTemplate();
        Render();
        if (save) SavePreviewColumn?.Invoke(visible);
    }

    private void EndColumns() => _taggingView.Dispose();
}
