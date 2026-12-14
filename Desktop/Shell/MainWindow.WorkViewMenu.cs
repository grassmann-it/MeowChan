using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// Work views (plan AP5, WV1): the app menu's complete "view" part (R3, R8) and the bindable view-switch command.
// Group 3 of the app menu gains: Change theme, Enter / exit fullscreen, and "View" with the three views as a radio group
// plus "Switch work view". Nothing here depends on which view is active except the radio's checked entry.
public partial class MainWindow
{
    private const string ThemeCommandId = "appearance.theme";
    private const double FullHeaderMinimumWidth = 500;
    private const double CompactHeaderWithReadingToolsMinimumWidth = 280;
    private MenuItem? _themeMenu, _fullscreenMenu, _viewCycleMenu, _workViewGroupMenu;
    private readonly Dictionary<WorkView, MenuItem> _workViewRadios = new();
    private string? _lastThemeIconState;

    private void InitializeWorkViewMenu()
    {
        if (_workViewGroupMenu != null) return;
        InitializeWorkViewSwitchNotices();
        // The labels of the app menu end in an ellipsis when they do not fit the menu, with the full text as the tooltip (ST-06).
        MeowChan.Desktop.Controls.MenuLayout.SetIsSubmenuManaged(WorkspaceMenuItem, true);
        _themeMenu = new MenuItem { Name = "ThemeMenuItem" };
        // The button's own handler owns the busy/restore guards and saves the choice; the menu entry only presses it.
        _themeMenu.Click += (_, _) => ThemeToggleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _fullscreenMenu = new MenuItem { Name = "FullscreenMenuItem" };
        _fullscreenMenu.Click += (_, _) => ToggleFullscreen();
        _viewCycleMenu = new MenuItem { Name = "WorkViewCycleMenuItem" };
        _viewCycleMenu.Click += (_, _) => _ = CycleWorkViewAsync();
        _workViewGroupMenu = new MenuItem { Name = "WorkViewMenuItem" };
        foreach (WorkView view in WorkViewSetting.All)
        {
            MenuItem radio = new() { Name = view.ToSetting() + "WorkViewMenuItem", ToggleType = MenuItemToggleType.Radio, GroupName = "WorkViewMenu" };
            WorkView captured = view;
            radio.Click += (_, _) => _ = SetWorkViewAsync(captured);
            _workViewRadios[view] = radio;
            _workViewGroupMenu.Items.Add(radio);
        }
        _workViewGroupMenu.Items.Add(new Separator());
        _workViewGroupMenu.Items.Add(_viewCycleMenu);
        WorkViewElement.SetId(_workViewGroupMenu, "shell.appmenu.view-group");
        WorkViewElement.SetId(_viewCycleMenu, "shell.appmenu.view-cycle");
        WorkViewElement.SetId(_themeMenu, "shell.appmenu.theme");
        WorkViewElement.SetId(_fullscreenMenu, "shell.appmenu.fullscreen");
        // After "Pause downloads": the application group reads Pause, Theme, Fullscreen, View, Settings, Shortcuts, About, Exit.
        int at = WorkspaceMenuItem.Items.IndexOf(PauseMenuItem) + 1;
        WorkspaceMenuItem.Items.Insert(at, _themeMenu);
        WorkspaceMenuItem.Items.Insert(at + 1, _fullscreenMenu);
        WorkspaceMenuItem.Items.Insert(at + 2, _workViewGroupMenu);
        _shortcutRouter?.RegisterOwned(new CommandRegistration("workspace.view-cycle", this, () => true, () => CanSwitchWorkView,
            () => _ = CycleWorkViewAsync()));
        WorkspaceMenuItem.SubmenuOpened += (_, e) =>
        {
            if (ReferenceEquals(e.Source, WorkspaceMenuItem)) RefreshThemeAction();
        };
        RefreshThemeAction();
        RefreshWorkViewMenu();
    }

    /// <summary>Whether a view switch may run now: the same guard as the footer's view selector.</summary>
    private bool CanSwitchWorkView => _workspaceInitialized && _restoreCompleted && !_isClosing && IsEnabled
        && !WorkspaceCommandBusy && WorkspaceModeComboBox.IsEnabled && !HasVisibleShellDialog();

    /// <summary>Saves <paramref name="view"/> as the work view; the window applies it at once (no restart, same session).</summary>
    private async Task SetWorkViewAsync(WorkView view, WorkViewSwitchNoticeState.Notice? undoNotice = null)
    {
        WorkViewSwitchNoticeState.UndoRequest? undo = null;
        try
        {
            if (CanSwitchWorkView && view != ConfiguredWorkView)
            {
                if (undoNotice != null)
                {
                    if (!WorkViewSwitchNoticeEnabled) return;
                    undo = _workViewSwitchNotices.BeginUndo(undoNotice, ConfiguredWorkView);
                    if (undo == null) return; // Expired, dismissed, or superseded by a more recent switch.
                }
                else _workViewSwitchNotices.BeginSwitch();
                CloseWorkViewSwitchToast();
                Config candidate = _config.Clone();
                candidate.WorkspaceMode = view.ToSetting();
                await SaveAppearanceAsync(candidate);
            }
        }
        finally
        {
            if (undo != null) _workViewSwitchNotices.EndUndo(undo);
            // A refused or failed change must not leave a different radio checked.
            if (!_isClosing) RefreshWorkViewMenu();
        }
    }

    /// <summary>Barebones, Simple, Advanced, and back to Barebones: the bindable "workspace.view-cycle" command.</summary>
    internal Task CycleWorkViewAsync() => SetWorkViewAsync(NextWorkView(ConfiguredWorkView));

    internal static WorkView NextWorkView(WorkView view) =>
        WorkViewSetting.All[(WorkViewSetting.All.ToList().IndexOf(view) + 1) % WorkViewSetting.All.Count];

    private (string IconState, string LabelKey) ThemeActionTarget => MeowChan.Desktop.Theming.ThemePreference.IsDark(ActualThemeVariant)
        ? ("choose_light", "shell.switchToLight") : ("choose_dark", "shell.switchToDark");

    private string ThemeActionLabel() => Texts.T(ThemeActionTarget.LabelKey);

    private void RefreshThemeAction()
    {
        string state = ThemeActionTarget.IconState;
        if (_lastThemeIconState != state)
        {
            ThemeToggleButton.Content = CommandBindings.Icon(ThemeCommandId, state: state);
            _lastThemeIconState = state;
        }
        string label = ThemeActionLabel();
        AutomationProperties.SetName(ThemeToggleButton, label);
        ToolTip.SetTip(ThemeToggleButton, label);
        if (_themeMenu is { } menu)
            CommandBindings.ApplyStateful(menu, ThemeCommandId, () => ThemeActionTarget.IconState, ThemeActionLabel);
    }

    /// <summary>Labels, checked view and availability of the entries above; called when the language, view or readiness changes.</summary>
    private void RefreshWorkViewMenu()
    {
        RefreshWorkViewSwitchNoticeAvailability();
        RefreshBooruToolsPresentation();
        if (_workViewGroupMenu == null || _themeMenu == null || _fullscreenMenu == null || _viewCycleMenu == null) return;
        WorkView current = ConfiguredWorkView;
        CommandBindings.Apply(_fullscreenMenu, "window.fullscreen");
        CommandBindings.Apply(_viewCycleMenu, "workspace.view-cycle");
        _workViewGroupMenu.Header = Texts.T("shell.mode");
        // The submenu parent has no command of its own: it wears the icon of the view switch ("eye"), so the row is not the one entry of
        // the group without an icon (ST-07).
        _workViewGroupMenu.Icon ??= CommandBindings.Icon("workspace.view-cycle");
        AutomationProperties.SetName(_workViewGroupMenu, Texts.T("shell.mode"));
        foreach ((WorkView view, MenuItem radio) in _workViewRadios)
        {
            string key = "mode." + view.ToSetting().ToLowerInvariant();
            radio.Header = Texts.T(key);
            radio.IsChecked = view == current;
            AutomationProperties.SetName(radio, Texts.T(key));
            AutomationProperties.SetHelpText(radio, Texts.T(key + "Description"));
        }
        bool ready = WorkspaceModeComboBox.IsEnabled;
        _themeMenu.IsEnabled = ThemeToggleButton.IsEnabled;
        _workViewGroupMenu.IsEnabled = ready;
    }

    private void OnWorkspaceHeaderSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        bool hadWordmark = WorkspaceWordmark.IsVisible;
        ApplyHeaderWorkView(ConfiguredWorkView);
        if (hadWordmark != WorkspaceWordmark.IsVisible)
        {
            // A compactness change affects the width available to both header displays.
            Dispatcher.UIThread.Post(() =>
            {
                if (_workspaceInitialized) ApplyHeaderMonitorVisibility();
            }, DispatcherPriority.Background);
        }
    }

    private void OnReaderFullscreenHostVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) RefreshHeaderForReader();
    }

    private void RefreshHeaderForReader()
    {
        if (!_workspaceInitialized) return;
        bool wasVisible = FullscreenButton.IsVisible;
        ApplyHeaderWorkView(ConfiguredWorkView);
        if (wasVisible != FullscreenButton.IsVisible) ApplyHeaderMonitorVisibility();
    }

    private void ApplyHeaderWorkView(WorkView view)
    {
        // The layout slot excludes both custom captions and the inset for native captions.
        // Include the margins so switching to compact spacing does not change the breakpoint.
        double width = WorkspaceHeader.Bounds.Width + WorkspaceHeader.Margin.Left + WorkspaceHeader.Margin.Right;
        bool compact = WorkspaceHeader.Bounds.Width > 0 && width < FullHeaderMinimumWidth;
        double readingRoom = ContinueReadingGroup.IsVisible ? 0 : ReadingControlsWidth + WorkspaceMetrics.Space4;
        bool useMenu = compact && width + readingRoom < CompactHeaderWithReadingToolsMinimumWidth;
        // Both buttons invoke the same window command. The reader toolbar keeps it within reach even with the title bar hidden.
        bool readerOwnsFullscreen = !GalleryHost.IsVisible && (ReaderHost.IsVisible
            || ReaderHost.Content == null && ArchivePageHost.IsVisible && _archivePage?.ReaderPane.IsVisible == true);
        bool showFullscreen = !useMenu && !readerOwnsFullscreen;
        bool themeMenuOpen = useMenu && _headerThemeMenu?.OpenMenu != null;
        bool moveFocus = !showFullscreen && FullscreenButton.IsKeyboardFocusWithin
            || useMenu && (themeMenuOpen || ThemeToggleButton.IsKeyboardFocusWithin);
        double inset = WorkViewDensity.Compact(view) ? 12 : 16;
        WorkspaceHeader.Margin = new Thickness(compact ? 4 : inset, 0);
        WorkspaceHeader.ColumnSpacing = compact ? 4 : 12;
        WorkspaceHeaderTools.Spacing = compact ? 4 : 8;
        WorkspaceWordmark.IsVisible = !compact;

        // Theme and fullscreen already have entries in the app menu. Keep the saved-reading pair,
        // Pause and the drag area in the title bar even at the 340 DIP window minimum.
        WorkViewGate.Apply(FullscreenButton, view, stateVisible: showFullscreen);
        WorkViewGate.Apply(ThemeToggleButton, view, stateVisible: !useMenu);
        if (compact) WorkspaceMenuItem.Padding = new Thickness(8, 0);
        else WorkspaceMenuItem.ClearValue(TemplatedControl.PaddingProperty);
        if (themeMenuOpen) _headerThemeMenu?.Close();
        if (moveFocus) WorkspaceMenuItem.Focus(NavigationMethod.Tab);
    }

}
