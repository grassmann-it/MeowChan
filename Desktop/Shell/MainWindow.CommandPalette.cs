using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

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
        "navigation.settings" => _readerSettingsVisit == null && CanSelectPage(WorkspacePage.Settings),
        "navigation.booru" => CanOpenBooru && CanSelectPage(WorkspacePage.Booru),
        _ => MainPageOrder.CommandIds.Contains(id) && CanSelectPage(PageFor(id))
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
        Dictionary<string, Action> shellActions = CollectPaletteShellActions(navigation, registered);
        string? selected;
        _commandPaletteOpen = true;
        try
        {
            Window palette = CommandPaletteDialog.Create(
                navigation.Concat(registered.Keys).Concat(shellActions.Keys).Distinct(StringComparer.Ordinal));
            selected = await DialogWindow.ShowActiveDialogAsync<string?>(palette, this);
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
        else if (navigation.Contains(selected))
        {
            if (NavigateByShellCommand(selected)) RecordStartupInputAccepted(_selectedPage);
        }
        else if (shellActions.TryGetValue(selected, out Action? shellAction)) shellAction();
    }

    private Dictionary<string, Action> CollectPaletteShellActions(
        IReadOnlyCollection<string> navigation,
        IReadOnlyDictionary<string, CommandRegistration> registered)
    {
        Dictionary<string, Action> shellActions = new(StringComparer.Ordinal);
        void Add(string id, Action action)
        {
            if (!navigation.Contains(id, StringComparer.Ordinal) && !registered.ContainsKey(id))
                shellActions.TryAdd(id, action);
        }

        if (_restoreCompleted && !WorkspaceEditorBusy && !_session.Projection.IsPauseTransitioning && PauseButton.IsEnabled)
            Add("session.pause", () => OnPauseClick(this, new RoutedEventArgs()));
        if (CanSizeDownloadsDetails)
            foreach (string command in DownloadsDetailsSizeCommands) Add(command, () => RunDownloadsDetailsSizeCommand(command));
        if (CanChangeFullscreen && _archivePage?.IsReaderDialogOpen != true)
            Add("window.fullscreen", () =>
            {
                if (CanChangeFullscreen && _archivePage?.IsReaderDialogOpen != true)
                    ToggleFullscreen();
            });
        if (CanOpenManualImport)
            Add("import.open", () =>
            {
                if (CanOpenManualImport)
                    OpenManualImportDialog(Array.Empty<string>());
            });
        if (_gallery == null || _gallerySuspended)
            Add("viewer.shortcut-help", () =>
            {
                if (_gallery == null || _gallerySuspended)
                    ShowShellHelp();
            });
        if (CanNavigateByShellCommand("navigation.downloads") && UrlInput.IsEnabled)
            Add("input.focus-url", () =>
            {
                if (!CanNavigateByShellCommand("navigation.downloads") || !UrlInput.IsEnabled) return;
                if (_gallery != null) CloseGallery(restoreOrigin: false);
                if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
                if (NavigateWorkspace(WorkspacePage.Downloads)) UrlInput.Focus();
            });
        if (CanNavigateByShellCommand("navigation.sources"))
            Add("navigation.plugins", () =>
            {
                if (!CanNavigateByShellCommand("navigation.sources")) return;
                if (_gallery != null) CloseGallery(restoreOrigin: false);
                if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
                if (NavigateWorkspace(WorkspacePage.Sources))
                {
                    RecordStartupInputAccepted(WorkspacePage.Sources);
                    if (_sourcesPage is { } sources)
                        OpenActions.Start(() => sources.ActivateAsync(SourcesPluginsFilter.AllPlugins), "navigation.plugins");
                    else
                        _pendingSourcesFilter = SourcesPluginsFilter.AllPlugins;
                }
            });
        foreach (string id in MainPageOrder.StatusSegmentCommandIds)
        {
            if (!CanSelectPage(WorkspacePage.Status) || StatusSegmentFor(id) is not { } segment) continue;
            Add(id, () =>
            {
                if (_gallery != null) CloseGallery(restoreOrigin: false);
                if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
                if (ShowStatus(segment)) RecordStartupInputAccepted(WorkspacePage.Status);
            });
        }
        if (_config.RememberReadingPosition && CanResumeReading && _readingHistoryMenu?.IsEnabled == true)
            Add(ReadingHistoryMenu.HistoryCommandId, () => OpenActions.Start(ShowReadingHistoryAsync, ReadingHistoryMenu.HistoryCommandId));

        foreach (MenuItem item in WorkspaceMenuItem.GetLogicalDescendants().OfType<MenuItem>())
        {
            if (item.ItemCount != 0 || CommandBindings.ActionId(item) is not { } menuCmdId) continue;
            if (menuCmdId is "session.pause" or "window.fullscreen" or "import.open" or "viewer.shortcut-help") continue;
            if (!IsUnroutedShellCommand(menuCmdId) || CommandRouter.HasExplicitRegistration(menuCmdId, this)) continue;
            if (item.Parent is MenuItem parentMenu && !ReferenceEquals(parentMenu, WorkspaceMenuItem) && !WorkViewActionStateGuard.CanInvoke(parentMenu)) continue;
            if (!WorkViewActionStateGuard.CanInvoke(item)) continue;
            MenuItem target = item;
            Add(menuCmdId, () =>
            {
                if (target.Parent is MenuItem parent && !ReferenceEquals(parent, WorkspaceMenuItem) && !WorkViewActionStateGuard.CanInvoke(parent)) return;
                WorkViewActionStateGuard.Invoke(target);
            });
        }

        return shellActions;
    }
}
