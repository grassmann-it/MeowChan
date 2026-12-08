using System;
using Avalonia.Controls;
using Avalonia.Automation;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// The toolbar and table header open the same column menu. It keeps the optional preview column in sync with the table.
/// Hiding the preview collapses its column rather than changing the row's semantic order.
/// </summary>
public sealed partial class TaggingPage
{
    private readonly Button _columnsButton = new() { Name = "TaggingColumnsButton" };
    private bool _showPreviewColumn = true;
    private ContextMenuHost? _columnMenuHost, _columnTriggerHost;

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
        PopupToggle.Prepare(_columnsButton);
        _columnsButton.Focusable = true;
        _columnTriggerHost = new ContextMenuHost(_columnsButton, ComposeColumnMenu, fallbackFocus: () => FocusContent(), toggle: true);
        _columnsButton.Click += (_, _) => _columnTriggerHost.Activate();
        _columnMenuHost = new ContextMenuHost(_columnHeader, ComposeColumnMenu, fallbackFocus: () => FocusContent());
    }

    private void LocalizeColumnTrigger()
    {
        string name = Texts.T("command.table.choose-columns");
        SetHeaderContent(_columnsButton, CommandCatalog.Get("table.choose-columns").Icon, name, opensMenu: true);
        ToolTip.SetTip(_columnsButton, name);
        AutomationProperties.SetName(_columnsButton, name);
    }

    internal void RestorePreviewColumn(bool visible) => SetPreviewColumnVisible(visible, save: false);

    internal void TogglePreviewColumn()
    {
        if (!CanTogglePreviewColumn) return;
        SetPreviewColumnVisible(!_showPreviewColumn);
    }

    internal ContextMenuModel? ColumnMenuModel() => ComposeColumnMenu()?.ToModel();

    private ContextMenuBuilder? ComposeColumnMenu()
    {
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("command.table.choose-columns"));
        menu.Check("tagging.preview-column", _showPreviewColumn, TogglePreviewColumn, keyContext: "tagging");
        return menu;
    }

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

    private void EndColumns()
    {
        _columnMenuHost?.Dispose();
        _columnMenuHost = null;
        _columnTriggerHost?.Dispose();
        _columnTriggerHost = null;
    }
}
