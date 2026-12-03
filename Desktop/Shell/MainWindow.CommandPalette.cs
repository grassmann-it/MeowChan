using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    private const string CommandPaletteId = "workspace.command-palette";
    private bool _commandPaletteOpen;

    private MenuItem CreateCommandPaletteMenu()
    {
        var item = new MenuItem { Name = "CommandPaletteMenuItem" };
        CommandBindings.Apply(item, CommandPaletteId);
        item.Click += (_, e) =>
        {
            e.Handled = true;
            WorkspaceMenuItem.IsSubMenuOpen = false;
            Dispatcher.UIThread.Post(() => OpenActions.Start(OpenCommandPaletteAsync, CommandPaletteId));
        };
        return item;
    }

    private bool TryOpenCommandPaletteByKey(KeyEventArgs e)
    {
        if (CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source)) return false;
        if (ShellKeyContext(e) is { } context)
        {
            using var scope = EffectiveShortcutBindings.EnterKeyContext(context);
            if (!CommandBindings.Matches(e, CommandPaletteId)) return false;
        }
        else if (!CommandBindings.Matches(e, CommandPaletteId)) return false;
        if (!CanOpenCommandPalette()) return false;
        e.Handled = true;
        OpenActions.Start(OpenCommandPaletteAsync, CommandPaletteId);
        return true;
    }

    private bool CanOpenCommandPalette() =>
        !_commandPaletteOpen && !ShortcutService.IsCapturing && _gallery == null
        && CanExecuteShellPowerCommand(this, Key.None)
        && CommandRouter.IsRoutingContextActive(this, this);

    private bool CanNavigateByShellCommand(string id) => id switch
    {
        "navigation.settings" => _readerSettingsVisit == null,
        "navigation.booru" => CanOpenBooru,
        _ => MainPageOrder.CommandIds.Contains(id)
    };

    private bool NavigateByShellCommand(string id)
    {
        if (!CanNavigateByShellCommand(id)) return false;
        WorkspacePage page = id == "navigation.settings" ? WorkspacePage.Settings : PageFor(id);
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        return page switch
        {
            WorkspacePage.Status => ShowStatus(),
            WorkspacePage.Tagging => ShowTaggingPage(),
            _ => NavigateWorkspace(page)
        };
    }

    private async Task OpenCommandPaletteAsync()
    {
        if (!CanOpenCommandPalette()) return;
        var origin = FocusManager?.GetFocusedElement() as Control;
        if (origin == null || !ReferenceEquals(TopLevel.GetTopLevel(origin), this)
            || origin.GetSelfAndVisualAncestors().OfType<MenuItem>().Any(item => item != WorkspaceMenuItem))
            origin = WorkspaceMenuItem;
        var page = _selectedPage;
        bool reader = _largeReaderOpen;
        var navigation = MainPageOrder.CommandIds.Append("navigation.settings").Where(CanNavigateByShellCommand).ToArray();
        Dictionary<string, CommandRegistration> registered = (_shortcutRouter?.AvailableActions() ?? [])
            .Where(action => !navigation.Contains(action.CommandId))
            .ToDictionary(action => action.CommandId, StringComparer.Ordinal);
        string? selected;
        _commandPaletteOpen = true;
        try
        {
            Window palette = CommandPaletteDialog.Create(navigation.Concat(registered.Keys));
            Task<string?> closed = palette.ShowDialog<string?>(this);
            // Let the menu release its native focus before requesting it for the mapped dialog.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (palette.IsVisible && !palette.IsActive) palette.Activate();
            }, DispatcherPriority.Background);
            selected = await closed;
            // Give the native owner activation and menu focus restoration their dispatcher turn.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        finally
        {
            _commandPaletteOpen = false;
            if (IsActive && origin is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }
                && ReferenceEquals(TopLevel.GetTopLevel(origin), this) && page == _selectedPage && reader == _largeReaderOpen) origin.Focus();
        }
        if (selected == null || page != _selectedPage || reader != _largeReaderOpen || !CanOpenCommandPalette()) return;
        if (registered.TryGetValue(selected, out var registration)) _shortcutRouter?.TryExecuteAvailable(registration);
        else if (navigation.Contains(selected)) NavigateByShellCommand(selected);
    }
}
