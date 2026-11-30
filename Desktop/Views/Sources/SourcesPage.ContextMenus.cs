using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using Serilog;
using Ursa.Controls;

namespace MeowChan;

public partial class SourcesPage
{
    private void InitializeContextMenus()
    {
        ListBox grid = this.FindControl<ListBox>("SourceWatchesList")!;
        grid.ContextMenu = ContextMenuBuilder.Empty();
        grid.ContextMenu.Opening += (_, args) =>
        {
            BuildWatchContextMenu(grid);
            args.Cancel = grid.ContextMenu.ItemCount == 0;
        };
        grid.AddHandler(PointerPressedEvent, OnWatchContextPointer, RoutingStrategies.Tunnel);
        grid.AddHandler(ContextRequestedEvent, OnWatchContextRequested, RoutingStrategies.Tunnel);
    }

    private void OnSourceContextPointer(object? sender, PointerPressedEventArgs e)
    {
        if (!ContextClick.IsPress(e, SourceList) || ItemActivation.IsOwnedByInteractivePart(e.Source, SourceList)) return;
        e.Handled = true;
        if (ItemActivation.ItemAt<PluginListRow>(e.Source, SourceList) is { IsGroup: false } row
            && SourceList.Realized(row.Id) is { } item) OpenSourceContextMenu(item, row.Id, atPointer: true);
    }

    internal bool OpenSourceContextMenu(ListBoxItem button, string sourceId, bool atPointer = false)
    {
        button.ContextMenu?.Close();
        var menu = ContextMenuBuilder.Empty();
        button.ContextMenu = menu;
        if (!BuildSourceContextMenu(button, sourceId)) { button.ContextMenu = null; return false; }
        menu.Placement = atPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
        };
        menu.Open(button);
        return true;
    }

    private bool BuildSourceContextMenu(ListBoxItem button, string sourceId)
    {
        ContextMenu menu = button.ContextMenu!;
        SourceListRow? source = _rows.FirstOrDefault(row => row.Id == sourceId);
        if (source == null || _ended) return false;
        bool Ready() => !_ended && !IsBusy;
        string reason = UnavailableReason();
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(source.Name);
        // Selecting and opening the address need no session; rules and diagnostics do (same gates as the detail buttons).
        void Add(string id, Action action, bool available = true, bool needsSession = true)
        {
            bool CanExecute() => Ready() && available && (!needsSession || _available);
            builder.Command(id, action, CanExecute(), CanExecute() ? null : reason,
                availableWhen: CanExecute, reasonWhen: () => CanExecute() ? null : reason);
        }
        Add("sources.select", () =>
        {
            if (_ended || !_rows.Any(row => row.Id == source.Id)) return;
            if (_selectedId != source.Id) SetActionError(string.Empty);
            SetSelectedSource(source.Id);
            _showDetails = true; RenderDetails();
            FocusSourceControlAfterLayout(this.FindControl<TextBlock>("SourceHeading")!);
        }, needsSession: false);
        Add("location.open-source", () => _ = OpenFrozenSourceAsync(source.Address), needsSession: false);
        Add("rules.edit-scope", () => _editRules?.Invoke(source.Id), _editRules != null);
        Add("navigation.diagnostics", () => _openDiagnostics?.Invoke(source.Id), _openDiagnostics != null);
        if (source.Plugin is { } plugin)
        {
            if (!IsBusy)
            {
                SetSelectedSource(sourceId);
                if (_showDetails) RenderDetails();
                else SourcePluginManagement.SelectSourcePlugin(plugin.Key);
            }
            SourcePluginManagement.AppendSourcePluginActions(builder, plugin.Key, button);
        }
        builder.Populate(menu);
        return true;
    }

    private async Task OpenFrozenSourceAsync(string address)
    {
        try { await ExternalLauncher.OpenAsync(address); }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not open the frozen source address.");
            if (!_ended) SetActionError(Texts.T("sources.openFailed"));
        }
    }

    private void OnWatchContextPointer(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox grid || !ContextClick.IsPress(e, grid)) return;
        ListBoxItem? row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        grid.SelectedItem = row?.DataContext is SourceWatchRow watch ? watch : null;
        if (grid.ContextMenu is { } menu)
        {
            if (row == null) menu.Close();
            else menu.Placement = PlacementMode.Pointer;
        }
        ContextClick.RequestOnMacControlPress(e, grid);
    }

    private void OnWatchContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is ListBox grid && grid.SelectedItem is not SourceWatchRow)
            e.Handled = true;
    }

    private void BuildWatchContextMenu(ListBox grid)
    {
        ContextMenu menu = grid.ContextMenu!;
        if (grid.SelectedItem is not SourceWatchRow frozen || _ended) { ContextMenuBuilder.Clear(menu); menu.Close(); return; }
        bool Ready() => !_ended && _available && !IsBusy && _openWatch != null;
        string reason = UnavailableReason();
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("sources.watches"));
        bool CanExecute() => Ready();
        builder.Command("watch.show-in-downloads", () =>
        {
            if (_ended || _openWatch?.Invoke(frozen.Target) != false) return;
            SetActionError(Texts.T("diagnostics.removed"));
        }, CanExecute(), CanExecute() ? null : reason, availableWhen: CanExecute,
            reasonWhen: () => CanExecute() ? null : reason);
        builder.Populate(menu);
    }

    private static string UnavailableReason() => Texts.T("menu.unavailable.target");
}
