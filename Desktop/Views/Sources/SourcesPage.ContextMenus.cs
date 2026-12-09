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
    private ContextMenu? _sourceContextMenu;
    private SourceListRow? _sourceContextRow;
    private string? _sourceContextLanguage;
    private bool _sourceContextWasAvailable;
    private bool _sourceContextCouldEditRules;
    private bool _sourceSessionHasBeenAvailable;
    private SourceWatchRow? _watchContextRow;
    private string? _watchContextSourceId;

    private void CloseSourceContextMenu() => _sourceContextMenu?.Close();

    private void SynchronizeSourceActionReadiness()
    {
        _sourceSessionHasBeenAvailable |= _available;
        // Early local drafts are available during startup. Once live, the rules
        // capability inferred from that session must expire when it goes away.
        if (!_available && (_sourceSessionHasBeenAvailable || !_earlySourcesStateActive))
            _rulesReadable = false;
        ValidateSourceContextMenu();
    }

    private void ValidateSourceContextMenu()
    {
        if (_sourceContextMenu?.IsOpen == true && (_ended || IsBusy || _sourceContextWasAvailable != _available
            || _sourceContextCouldEditRules != (_available || _rulesReadable)
            || _sourceContextLanguage != Texts.Language || !SourceList.IsEffectivelyVisible
            || SourcePluginManagement.Filter != SourcesPluginsFilter.Sources
            || _sourceContextRow is not { } target || !_rows.Any(row => ReferenceEquals(row, target))
            || !SourceList.Matches.Any(row => row.Id == target.Id)))
            CloseSourceContextMenu();
        if (this.FindControl<ListBox>("SourceWatchesList") is { ContextMenu: { IsOpen: true } menu } grid
            && (_ended || IsBusy || !_available || _selectedId != _watchContextSourceId
                || SourcePluginManagement.Filter != SourcesPluginsFilter.Sources || !grid.IsEffectivelyVisible
                || !Equals(grid.SelectedItem, _watchContextRow)))
            menu.Close();
    }

    private void InitializeContextMenus()
    {
        SourcePluginManagement.OpenFocusedSourceActions = OpenFocusedSourceActions;
        ListBox grid = this.FindControl<ListBox>("SourceWatchesList")!;
        grid.ContextMenu = ContextMenuBuilder.Empty();
        grid.ContextMenu.Opening += (_, args) =>
        {
            BuildWatchContextMenu(grid);
            args.Cancel = grid.ContextMenu.ItemCount == 0;
        };
        grid.SelectionChanged += (_, _) => ValidateSourceContextMenu();
        SourceList.RowClearing += item =>
        {
            if (ReferenceEquals(_sourceContextMenu?.PlacementTarget, item)) CloseSourceContextMenu();
        };
        SourcePluginManagement.SourceListProjected += (_, _) => ValidateSourceContextMenu();
        SourcePluginManagement.PresentationChanged += (_, _) => ValidateSourceContextMenu();
        Border details = this.FindControl<Border>("SourceDetailsPanel")!;
        details.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            SourcePluginManagement.SetSourceDetailVisible(details.IsVisible);
            if (!details.IsVisible)
            {
                SourcePluginManagement.CloseSourceDetailMenu();
                grid.ContextMenu.Close();
            }
        };
        grid.AddHandler(PointerPressedEvent, OnWatchContextPointer, RoutingStrategies.Tunnel);
        grid.AddHandler(ContextRequestedEvent, OnWatchContextRequested, RoutingStrategies.Tunnel);
    }

    private bool OpenFocusedSourceActions()
    {
        if (FocusInSourceDetails())
        {
            Button more = this.FindControl<Button>("SourcePluginMore")!;
            if (!more.IsEffectivelyVisible || !more.IsEffectivelyEnabled) return false;
            OnSourcesMoreClick(more, new RoutedEventArgs());
            return true;
        }

        return SourceList.IsKeyboardFocusWithin && SourceList.Current is { IsGroup: false } row
            && SourceList.Realized(row.Id) is { } item && OpenSourceContextMenu(item, row.Id);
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
        if (_sourceContextMenu is { IsOpen: true } open && ReferenceEquals(open.PlacementTarget, button))
        {
            CloseSourceContextMenu();
            return true;
        }
        CloseSourceContextMenu();
        SourcePluginManagement.ClosePluginMenus();
        button.ContextMenu?.Close();
        var menu = ContextMenuBuilder.Empty();
        button.ContextMenu = menu;
        if (!BuildSourceContextMenu(button, sourceId)) { button.ContextMenu = null; return false; }
        _sourceContextMenu = menu;
        menu.PlacementTarget = button;
        menu.Placement = atPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
            if (!ReferenceEquals(_sourceContextMenu, menu)) return;
            _sourceContextMenu = null;
            _sourceContextRow = null;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                if (!_ended && _sourceContextMenu == null && SourceList.IsEffectivelyVisible
                    && focused is null or MenuItem or Avalonia.Controls.ContextMenu)
                    SourceList.FocusCursor();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        menu.Open(button);
        return true;
    }

    private bool BuildSourceContextMenu(ListBoxItem button, string sourceId)
    {
        ContextMenu menu = button.ContextMenu!;
        SourceListRow? source = _rows.FirstOrDefault(row => row.Id == sourceId);
        if (source == null || _ended) return false;
        _sourceContextRow = source;
        _sourceContextLanguage = Texts.Language;
        _sourceContextWasAvailable = _available;
        _sourceContextCouldEditRules = _available || _rulesReadable;
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("plugins.actionsFor", source.Name));
        bool Ready() => !_ended && !IsBusy && SourcePluginManagement.Filter == SourcesPluginsFilter.Sources
            && SourceList.IsEffectivelyVisible && ReferenceEquals(SourceList.Realized(sourceId), button)
            && _rows.Any(row => ReferenceEquals(row, source));
        builder.Command("sources.select", () => SelectSource(source.Id), Ready(),
            Ready() ? null : UnavailableReason(), availableWhen: Ready, reasonWhen: () => Ready() ? null : UnavailableReason());
        AppendSourceActions(builder, source, fromList: true);
        if (source.Plugin is { } plugin)
            SourcePluginManagement.AppendSourcePluginActions(builder, plugin.Key, sourceId, button);
        builder.Populate(menu);
        return true;
    }

    private async Task OpenFrozenSourceAsync(SourceListRow source)
    {
        if (_selectedId == source.Id)
        {
            OnWebsiteClick(this, new RoutedEventArgs());
            return;
        }
        try { await (OpenExternalAddress ?? ExternalLauncher.OpenAsync)(source.Address); }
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
        _watchContextRow = frozen;
        _watchContextSourceId = _selectedId;
        string? sourceId = _selectedId;
        bool Ready() => !_ended && _available && !IsBusy && _openWatch != null && grid.IsEffectivelyVisible
            && _selectedId == sourceId && Equals(grid.SelectedItem, frozen);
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
