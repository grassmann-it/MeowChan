using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan;

// Interaction audit 1.1.0: in both tables a double click on a row and Enter run the row's primary action, "Show in Downloads" (the
// toolbar button and the context menu entry), for a row that names a thread or board; the platform facts have none and stay as they
// are. Ctrl/Cmd+C copies the row's details like "Copy details" (the table's own copy of the cell texts would lose the details).
// The Menu key, Shift+F10 and the rebindable "Open context menu" (menu.context-open) open the menu of the selected row, as in the other lists.
public partial class DiagnosticsPage
{
    private void InitializeRowInteraction()
    {
        AddHandler(KeyDownEvent, (_, e) => RouteDiagnosticFilterKey(e), RoutingStrategies.Tunnel);
        TextBox details = this.FindControl<TextBox>("DiagnosticDetails")!;
        ScrollViewer detailScroll = this.FindControl<ScrollViewer>("DiagnosticDetailScroll")!;
        ScrollViewer contentScroll = this.FindControl<ScrollViewer>("DiagnosticsContentScroll")!;
        detailScroll.AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (!ReferenceEquals(e.TargetObject, details)) return;
            // The inner presenter may already have handled the request. Reveal the editor in
            // the page as well, once the inner offset and the page layout have been arranged.
            e.Handled = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (_ended || !details.IsAttachedToVisualTree() || !details.IsEffectivelyVisible
                    || contentScroll.Presenter is not ScrollContentPresenter { Viewport.Height: > 0 } presenter) return;
                // Keep the editor's leading edge reachable when the viewport is shorter than it.
                double height = Math.Min(details.Bounds.Height, presenter.Viewport.Height);
                presenter.BringDescendantIntoView(details, new Rect(0, 0, details.Bounds.Width, height));
            }, DispatcherPriority.Loaded);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        foreach (string name in new[] { "DiagnosticsGrid", "PlatformGrid" })
        {
            DataGrid grid = this.FindControl<DataGrid>(name)!;
            grid.DoubleTapped += OnDiagnosticRowDoubleTapped;
            // Tunnel: the table moves to the next row on Enter and copies its cells on Ctrl+C before a bubbling handler would see the key.
            grid.AddHandler(KeyDownEvent, OnDiagnosticRowKeyDown, RoutingStrategies.Tunnel);
        }
    }

    // Both the page and the shell defer to the native dropdown or IME for these keys.
    internal bool RouteDiagnosticFilterKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing) return false;
        bool escape = e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None;
        using var context = EffectiveShortcutBindings.EnterKeyContext("diagnostics");
        if (!escape && !CommandBindings.Matches(e, "input.focus-diagnostics-search")) return false;
        if (DiagnosticFilterOwnsInput()) return true;
        if (escape)
        {
            e.Handled = TryDismissDiagnosticFilters() || TryClearDiagnosticSelection();
            return e.Handled;
        }
        FocusSearch();
        e.Handled = true;
        return true;
    }

    internal bool TryClearDiagnosticSelection()
    {
        if (_ended || !IsEffectivelyVisible || Selected == null) return false;
        DataGrid platformGrid = this.FindControl<DataGrid>("PlatformGrid")!;
        if (DiagnosticGrid.ContextMenu?.IsOpen == true || platformGrid.ContextMenu?.IsOpen == true) return false;
        Border detailPane = this.FindControl<Border>("DiagnosticDetailPane")!;
        Control grip = this.FindControl<Control>("DiagnosticSplitGrip")!;
        if (!detailPane.IsKeyboardFocusWithin && !grip.IsFocused
            && !DiagnosticGrid.IsKeyboardFocusWithin && !platformGrid.IsKeyboardFocusWithin)
            return false;
        bool fromPlatform = CurrentDiagnosticLead == null && platformGrid.SelectedItem != null;
        DataGrid returnGrid = fromPlatform ? platformGrid : DiagnosticGrid;
        // Clearing either table raises SelectionChanged synchronously and can hide
        // the detail editor before RefreshSelection receives the original table.
        returnGrid.Focus(NavigationMethod.Tab);
        _diagnosticSelection = [];
        _diagnosticLead = null;
        _diagnosticSelectionRemoved = false;
        ClearOtherSelection(DiagnosticGrid);
        ClearOtherSelection(platformGrid);
        RefreshSelection();
        return true;
    }

    private bool DiagnosticFilterOwnsInput() => this.FindControl<ComboBox>("DiagnosticSourceFilter")!.IsDropDownOpen
        || this.FindControl<SearchBox>("DiagnosticTextFilter") is { IsKeyboardFocusWithin: true, IsComposing: true };

    internal void FocusSearchFromMenu()
    {
        if (!DiagnosticFilterOwnsInput()) FocusSearch();
    }

    /// <summary>Whether the row has a primary action (a target that can be shown in Downloads).</summary>
    internal static bool HasPrimaryAction(DiagnosticEntry entry) => entry.Target is DiagnosticTarget && entry.Kind != DiagnosticKind.Storage;

    private void OnDiagnosticRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not DataGrid grid || !ItemActivation.IsItemDoubleClick(e, grid)
            || ItemActivation.ItemAt<DiagnosticEntry>(e.Source, grid) is not { } entry || !HasPrimaryAction(entry)) return;
        e.Handled = true;
        OpenFrozenDiagnostic(entry);
    }

    private async void OnDiagnosticRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not DataGrid grid || e.Handled || ShortcutService.IsCapturing || !MainWindow.IsListCommandSource(e.Source, grid)
            || grid.SelectedItem is not DiagnosticEntry entry) return;
        // The rebindable "Open context menu" (Shift+F10 and the Menu key by default), like the Downloads, Archive and Plugins lists.
        if (ContextClick.IsKey(e))
        {
            e.Handled = true;
            OpenDiagnosticKeyboardMenu(grid);
            ContextClick.ConsumeOpeningKeyRelease(grid.ContextMenu, e.Key, grid);
            return;
        }
        if (ItemActivation.IsPrimaryKey(e))
        {
            if (!HasPrimaryAction(entry) || grid.SelectedItems.Count != 1) return;
            e.Handled = true;
            OpenFrozenDiagnostic(entry);
            return;
        }
        if (CommandBindings.Matches(e, "diagnostics.copy"))
        {
            e.Handled = true;
            if (!_ended && _copy != null) await CopyFrozenDiagnosticAsync(entry);
        }
    }
}
