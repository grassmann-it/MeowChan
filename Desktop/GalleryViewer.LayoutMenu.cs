using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly Button _layoutButton = new() { Name = "GalleryLayoutButton", Classes = { "gallery-toolbar-action", "view-trigger" } };
    private GalleryToolbarActionContent _layoutButtonLabel = null!;
    private readonly StackPanel _layoutSection = new() { Name = "GalleryLayoutSection", Spacing = WorkspaceMetrics.Space4, IsVisible = false };
    private readonly Button _overflowView = new() { Name = "GalleryOverflowView" };
    private ViewFlyout _galleryView = null!;

    internal Button LayoutButton => _layoutButton;
    internal Flyout LayoutFlyout => _galleryView.Flyout;
    internal ViewFlyout GalleryView => _galleryView;
    internal bool IsLayoutMenuOpen => _galleryView?.IsOpen == true;
    internal Panel LayoutSection => _layoutSection;
    internal Button OverflowViewButton => _overflowView;
    internal Action? OpenViewSettings { get; set; }

    /// <summary>"Reset layout" ran for <c>mode</c>; the second argument is the choice it replaced, so the window can offer the undo with <see cref="ChangeLayoutChoice"/>.</summary>
    internal event Action<GalleryChromeMode, GalleryLayoutChoice>? LayoutResetPerformed;

    /// <summary>The menu for the mode on the screen now: what is shown, the person's choice, the work view's default and the state's reasons.</summary>
    internal LayoutMenuModel LayoutMenuNow()
    {
        GalleryChromeMode mode = ShownChromeMode;
        return GalleryLayoutMenu.Rows(BuildChromePlan(), EffectiveLayoutChoice(mode), GalleryChromePlan.ViewDefault(mode, _workView), BuildChromeInput());
    }

    internal bool SetLayoutMenuOpen(bool open, Control? fallbackAnchor = null)
    {
        if (!open) { _galleryView.Hide(); return true; }
        if (_galleryView.IsOpen) return true;
        if (_terminalRetirement) return false;
        Control? anchor = _layoutButton.IsEffectivelyVisible ? _layoutButton
            : _overflowButton.IsEffectivelyVisible ? _overflowButton : fallbackAnchor;
        if (anchor?.IsEffectivelyVisible != true) return false;
        _galleryView.Show(anchor);
        return true;
    }

    private void InitializeLayoutMenu()
    {
        AddHandler(KeyDownEvent, OnGalleryModeEscape, RoutingStrategies.Tunnel);
        _nativeVideoOverlay.AddHandler(KeyDownEvent, OnGalleryModeEscape, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnToolbarLayoutContextKey, RoutingStrategies.Tunnel);
        _nativeVideoOverlay.AddHandler(KeyDownEvent, OnToolbarLayoutContextKey, RoutingStrategies.Tunnel);
        _toolbar.AddHandler(ContextRequestedEvent, OnToolbarLayoutContextRequested, RoutingStrategies.Tunnel);

        _layoutButtonLabel = new GalleryToolbarActionContent(CommandBindings.NamedIcon(ViewFlyout.Icon),
            string.Empty, trailingIcon: WorkspaceIcons.CreateChevron(compact: true));
        _layoutButton.Content = _layoutButtonLabel;
        _galleryView = new("GalleryViewFlyout", ReadGalleryView, ApplyGalleryView, "view.allSettings", () => OpenViewSettings?.Invoke(),
            aboveAnchor: true);
        _galleryView.InitialEditor = anchor => ReferenceEquals(anchor, _slideshowMenuButton) ? PlaybackModeId(_playbackPreferences.Mode) : null;
        _galleryView.Surface.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled) TryToggleLayoutFromMenu(e, _galleryView.Flyout);
        }, RoutingStrategies.Tunnel);
        _galleryView.Surface.AddHandler(KeyUpEvent, OnContextKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        _galleryView.Flyout.Opening += (_, _) =>
        {
            _galleryView.Flyout.Popup.ShouldUseOverlayLayer = !_nativeOverlayActive && !_nativeOverlayFallback;
            _overflowFlyout.Hide();
            if (MediaMenu?.IsOpen == true) InvalidateMediaMenu();
            HoldSlideshowAdvance();
        };
        _galleryView.Flyout.Opened += (_, _) =>
        {
            if (ReferenceEquals(_galleryView.Flyout.Target, _overflowButton)) PopupToggle.Present(_overflowButton, true);
            RevealOverlayControls();
            RefreshPlaybackControls();
        };
        _galleryView.Flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_galleryView.Flyout.Target, _overflowButton)) PopupToggle.Present(_overflowButton, false);
            RememberPlaybackMenuClose();
            RefreshPlaybackControls();
            RevealOverlayControls();
        };
        _galleryView.BindTrigger(_layoutButton);
        BindSlideshowView();

        AddOverflowItem(_overflowView, GalleryLayoutMenu.OpenCommandId, label: () => Texts.T("view.name"), host: _layoutSection);
        _overflowView.Click += (_, _) =>
        {
            _overflowFlyout.Hide();
            Dispatcher.UIThread.Post(() => SetLayoutMenuOpen(true), DispatcherPriority.Background);
        };
        _overflowPanel.Children.Remove(_compactTools);
        _layoutSection.Children.Add(_compactTools);
        _overflowPanel.Children.Insert(_overflowPanel.Children.IndexOf(_overlayToggle), _layoutSection);
        foreach (Control area in new Control[] { _dockStack, _overlayFooter, _filmstrip })
            area.AddHandler(ContextRequestedEvent, OnDockContextRequested, RoutingStrategies.Bubble);
        PresentLayoutButton();
    }

    private void OnToolbarLayoutContextKey(object? sender, KeyEventArgs e)
    {
        if (!MediaMenuPresenter.IsContextKey(e) || sender is not Control owner || !CanRouteGalleryShortcut(owner, e)
            || IsPictureOnlySlideshow || _helpOpen || IsFavoriteConfirmOpen || QuickTagFieldOwnsKey(e)
            || !IsToolbarLayoutContextSource(e.Source))
            return;

        if (!SetLayoutMenuOpen(true, e.Source as Control)) return;
        // The layout flyout can receive the release after taking focus.
        ConsumeContextKey(e, null);
    }

    private bool IsToolbarLayoutContextSource(object? source) =>
        source is Visual visual && _toolbar.IsVisualAncestorOf(visual) && IsLayoutMenuKeySource(source)
        && (ContextKeyOwner(source) is not { } menuOwner || ReferenceEquals(menuOwner, _toolbar));

    private void OnToolbarLayoutContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        // Handle a platform's positionless request before the toolbar's shared
        // customization menu. A control's own menu and pointer requests keep their routes.
        if (e.Handled || ShortcutService.IsCapturing || e.TryGetPosition(_toolbar, out _)
            || IsPictureOnlySlideshow || _helpOpen || IsFavoriteConfirmOpen
            || MediaMenuPresenter.IsNativeTextSource(e.Source) || !IsToolbarLayoutContextSource(e.Source)) return;
        if (IsLayoutMenuOpen || CommandRouter.IsRoutingContextActive(_toolbar, e.Source) && SetLayoutMenuOpen(true, e.Source as Control))
            e.Handled = true;
    }

    private void OnGalleryModeEscape(object? sender, KeyEventArgs e)
    {
        // The panel is dismissed by the host. Once it is closed, Escape exits Tag before taking the gallery's return route.
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !IsTagMode || _contextOpen || IsLayoutMenuOpen
            || _helpOpen || IsFavoriteConfirmOpen || IsPictureOnlySlideshow || _video?.IsVolumePopupOpen == true
            || sender is not Control owner || !CanRouteGalleryShortcut(owner, e) || QuickTagFieldOwnsKey(e))
            return;
        if (ConsumeRecentlyClosedPlaybackMenuEscape(e)) return;
        RequestGalleryMode(tag: false);
        e.Handled = true;
    }

    // Name, tooltip and help of the button, from the current language, the shortcut and the density: with the labelled bar it shows its name,
    // below CompactToolbarWidth only the icon and the arrow (the name stays the accessible name).
    private void PresentLayoutButton()
    {
        if (_layoutButton.Content == null) return;
        string name = Texts.T("view.name");
        _layoutButtonLabel.Text = name;
        _layoutButtonLabel.AllowLabel = !_compactToolbar;
        string tip = CommandBindings.Tooltip(GalleryLayoutMenu.OpenCommandId, null, name, "gallery");
        AutomationProperties.SetName(_layoutButton, name);
        AutomationProperties.SetAcceleratorKey(_layoutButton, CommandCatalog.ShortcutDisplay(GalleryLayoutMenu.OpenCommandId) ?? string.Empty);
        ToolTip.SetTip(_layoutButton, tip);
        RefreshLayoutMenu();
    }

    private void RefreshLayoutMenu() => _galleryView?.Refresh();

    private void CloseLayoutMenu() => _galleryView?.Hide();

    // A row was chosen (flyout or context menu): the new choice of the shown mode, applied and reported for saving (GL4).
    private void ApplyLayoutRow(LayoutMenuRow row)
    {
        if (_terminalRetirement || !row.Enabled) return;
        GalleryChromeMode mode = ShownChromeMode;
        if (row.Id == GalleryLayoutMenu.ResetId)
        {
            GalleryLayoutChoice previous = ResetLayout(mode);
            if (previous != GalleryLayoutChoice.Default) LayoutResetPerformed?.Invoke(mode, previous);
            return;
        }
        GalleryLayoutChoice? next = GalleryLayoutMenu.Apply(row.Id, BuildChromePlan(), EffectiveLayoutChoice(mode),
            GalleryChromePlan.ViewDefault(mode, _workView), BuildChromeInput());
        if (next == null) return;
        bool filmstrip = row.Id is GalleryLayoutMenu.FilmstripId or GalleryLayoutMenu.FilmstripTopId or GalleryLayoutMenu.FilmstripBottomId;
        if (filmstrip)
        {
            _filmstripPeek = false;
            // A strip that leaves while it held the focus: the focus goes to the picture (the filmstrip key does the same).
            if (row.Id == GalleryLayoutMenu.FilmstripId && BuildChromePlan().Filmstrip && _filmstrip.IsKeyboardFocusWithin) FocusGallerySurface();
        }
        ChangeLayoutChoice(mode, next);
        if (filmstrip) { if (OverlayControlsEffective) RevealOverlayControls(); UpdateFilmstripPlacement(); }
        RefreshLayoutMenu();
    }

    // ---- right click, Menu key and Shift+F10 on free dock area ----

    private void OnDockContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _terminalRetirement || sender is not Control area) return;
        bool pointer = e.TryGetPosition(this, out _);
        if (pointer)
        {
            if (!IsFreeDockArea(e.Source as Visual, area)) return; // a button, slider or thumbnail keeps its own behaviour
        }
        else if (e.Source is not Visual || MediaMenuPresenter.IsNativeTextSource(e.Source)) return; // the keyboard: only from a control of the dock
        // The key already opened the menu (RouteAdmittedKey): Avalonia's positionless request that may follow it is consumed, not opened again.
        else if (IsLayoutMenuOpen) { e.Handled = true; return; }
        if (SetLayoutMenuOpen(true)) e.Handled = true;
    }

    /// <summary>
    /// Whether a pointer at <paramref name="source"/> is on free area of the dock part <paramref name="area"/>: nothing between the hit
    /// element and the part is a control that acts on its own (a button, slider, box, number field, text, scroll bar, any focusable
    /// control) or a thumbnail of the filmstrip.
    /// </summary>
    internal bool IsFreeDockArea(Visual? source, Control area)
    {
        for (Visual? node = source; node != null; node = node.GetVisualParent())
        {
            if (node is Control control)
            {
                if (control is Button or Slider or ComboBox or NumericUpDown or TextBox or ScrollBar or Thumb or ListBoxItem
                    || control.Focusable && control.IsTabStop && !ReferenceEquals(control, area)) return false;
                if (_filmstrip.LiveTileIndices.Any(index => ReferenceEquals(_filmstrip.TileControl(index), control))) return false;
            }
            if (ReferenceEquals(node, area)) return true;
        }
        return false;
    }

    // ---- the keyboard commands ----

    private static bool TryToggleLayoutFromMenu(KeyEventArgs e, FlyoutBase flyout)
    {
        if (ShortcutService.IsCapturing || CascadingMenu.OwnsKey(e)) return false;
        using var context = EffectiveShortcutBindings.EnterKeyContext("gallery");
        if (!CommandBindings.Matches(e, GalleryLayoutMenu.OpenCommandId)) return false;
        flyout.Hide();
        e.Handled = true;
        return true;
    }

    // The unbound layout commands (gallery.layout-menu opens the menu; the others change one block or the filmstrip's position).
    private bool HandleLayoutKey(KeyEventArgs e)
    {
        if (CommandBindings.Matches(e, GalleryLayoutMenu.OpenCommandId))
        {
            e.Handled = true;
            RevealControlsForCommand(); // the button lives in the footer: shown first, never a dead key while auto-hidden
            SetLayoutMenuOpen(!IsLayoutMenuOpen);
            return true;
        }
        foreach (string id in GalleryLayoutMenu.RowIds)
        {
            // The filmstrip's own switch is the filmstrip key (HandleFilmstripKey); its row has no command of its own.
            if (id == GalleryLayoutMenu.FilmstripId || !CommandBindings.Matches(e, id)) continue;
            e.Handled = true;
            if (LayoutMenuNow().Find(id) is { Enabled: true } row) ApplyLayoutRow(row);
            return true;
        }
        return false;
    }
}
