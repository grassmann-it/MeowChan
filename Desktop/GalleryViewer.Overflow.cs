using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Automation.Peers;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

// The gallery toolbar keeps the frequent controls in view (close, previous/next with the position, fit, 1:1, the post
// panel, favorite, the GIF transport) and moves the rare ones into one "⋯" menu: zoom in/out, rating, tags, export,
// playback mode and slideshow, the two overlay choices, full screen and the shortcut help.
// The menu hosts the very same controls, so commands, enabled states, tooltips and shortcuts exist once; the shortcuts
// are routed by the viewer's key handler and work without opening the menu.
internal sealed partial class GalleryViewer
{
    /// <summary>Below this viewer width the mode switch and slideshow use their compact presentation (owned by <see cref="GalleryChromePlan"/>).</summary>
    internal const double CompactToolbarWidth = GalleryChromePlan.CompactWidth;
    /// <summary>Below this width Post overlays the picture and Tags uses the compact sidebar layout.</summary>
    internal const double CompactPostWidth = GalleryChromePlan.NarrowWidth;
    /// <summary>The widest strip of the picture the overlaid post panel leaves free; the panel gives way before the picture does.</summary>
    internal const double MinimumPictureWidth = 300;

    // A menu entry: the row content and the parts that change with language, shortcut and state.
    internal sealed class OverflowItem(string id, Grid root, TextBlock label, TextBlock gesture, MenuStateChip icon, bool keepOpen)
    {
        internal string Id { get; } = id;
        internal Grid Root { get; } = root;
        internal TextBlock Label { get; } = label;
        internal TextBlock Gesture { get; } = gesture;
        internal MenuStateChip Icon { get; } = icon;
        internal string? IconKey => MenuIcons.KeyOf(Icon.Content as Control);
        internal bool KeepOpen { get; } = keepOpen;
        internal Func<string>? LabelSource { get; init; }
    }

    private readonly StackPanel _overflowPanel = new()
    {
        Name = "GalleryOverflowMenu", MinWidth = 280, MaxWidth = MenuLayout.DefaultMaximumWidth
    };
    private readonly Button _overflowButton = new() { Name = "GalleryMore", Classes = { "command-icon", "gallery-toolbar-action" } };
    private readonly Flyout _overflowFlyout = new() { Placement = PlacementMode.TopEdgeAlignedRight };
    private readonly List<Button> _overflowButtons = new();
    private readonly TextBlock _playbackHeading = MenuGroupHeading("GalleryMenuPlayback");
    private readonly TextBlock _slideshowHeading = MenuGroupHeading("GalleryMenuSlideshow");
    private readonly TextBlock _viewHeading = MenuGroupHeading("GalleryMenuView");
    // Section headings of the "⋯" menu: each logical group names itself instead of running on as one list.
    private readonly List<(TextBlock Heading, string Key)> _menuHeadings = new();
    private bool _slideshowHomeLent;
    private bool _repeatRowWasVisible = true;
    private readonly TextBlock _secondsCaption = new();
    private StackPanel _focusTools = null!;
    private StackPanel _slideshowHome = null!;
    private bool _compactToolbar;
    private bool _contextOverPicture;
    private bool _overflowHadFocus;
    private ToggleButton? _localPreviewSessionItem;

    internal Button OverflowButton => _overflowButton;
    internal Flyout OverflowFlyout => _overflowFlyout;
    internal bool IsOverflowOpen => _overflowFlyout.IsOpen;
    private double? _overflowDockWidth;
    internal bool IsCompactToolbar => _compactToolbar;
    internal bool IsContextOverPicture => _contextOverPicture;
    internal IReadOnlyList<Button> OverflowItems => _overflowButtons;
    internal Control OverflowMenuContent => _overflowPanel;
    private readonly List<(GalleryFitMode Mode, RadioButton Button)> _fitModeRows = new();
    private readonly ToggleButton _fitLimitToggle = new() { Name = "GalleryFitLimit" };
    private readonly AccessibleNumberInput _fitLimitPercent = GalleryMenuNumber("GalleryFitLimitPercent",
        GalleryFitPreferences.MaxUpscalePercentMinimum, GalleryFitPreferences.MaxUpscalePercentMaximum, increment: 25);
    private readonly TextBlock _fitLimitCaption = new();
    private Grid? _fitLimitNumberRow;

    private sealed class FitModeButton : RadioButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        // The viewer owns the selection, including when a choice cannot act on the current media.
        protected override void Toggle() { }

        private sealed class Peer(FitModeButton owner) : RadioButtonAutomationPeer(owner), ISelectionItemProvider
        {
            void ISelectionItemProvider.Select()
            {
                EnsureEnabled();
                // Selecting Fit can reset the image preference even if video already shows the row as selected.
                owner.OnClick();
            }
        }
    }

    private void InitializeFitModeMenu()
    {
        int insertAt = _overflowPanel.Children.IndexOf(_zoomIn);
        foreach (var (mode, commandId) in FitCommands)
        {
            RadioButton button = AddOverflowItem(new FitModeButton(), commandId, keepOpen: true,
                label: () => FitModeLabel(mode));
            _overflowPanel.Children.Move(_overflowPanel.Children.IndexOf(button), insertAt++);
            button.Click += (_, _) => SelectFitMode(mode);
            _fitModeRows.Add((mode, button));
        }
        AddOverflowItem(_fitLimitToggle, "gallery.fit-limit", check: true, keepOpen: true,
            label: () => Texts.T("gallery.fitLimit"), iconKey: "zoom-in");
        _overflowPanel.Children.Move(_overflowPanel.Children.IndexOf(_fitLimitToggle), insertAt++);
        _fitLimitToggle.Click += (_, _) => SelectFitEnlargement(!_fitPreferences.Limit, _fitPreferences.MaxUpscalePercent);
        _fitLimitNumberRow = MenuLayout.CreateFlyoutSetting(_fitLimitPercent, _fitLimitCaption, "zoom-in");
        _overflowPanel.Children.Insert(insertAt++, _fitLimitNumberRow);
        _overflowPanel.Children.Insert(insertAt, OverflowSeparator());
        AutomationProperties.SetAutomationId(_fitLimitPercent, "gallery.fit-limit-percent");
        AutomationProperties.SetLabeledBy(_fitLimitPercent, _fitLimitCaption);
        _fitLimitPercent.ValueChanged += (_, e) =>
        {
            if (_fitPreferences.Limit && e.NewValue is decimal value && value >= _fitLimitPercent.Minimum && value <= _fitLimitPercent.Maximum)
                SelectFitEnlargement(true, decimal.ToInt32(decimal.Round(value)));
        };
    }

    private void RefreshFitModeRows()
    {
        foreach (var (mode, button) in _fitModeRows)
        {
            button.IsChecked = mode == EffectiveFitMode;
            button.IsEnabled = mode == GalleryFitMode.Fit
                ? _fit.IsEnabled || _fitPreferences.Mode != GalleryFitMode.Fit
                : CanSelectImageFitMode;
        }
        if (_fitLimitNumberRow == null) return;
        bool editable = CanSelectImageFitMode && EffectiveFitMode != GalleryFitMode.Fill;
        _fitLimitToggle.IsChecked = _fitPreferences.Limit;
        _fitLimitToggle.IsEnabled = editable;
        _fitLimitNumberRow.IsVisible = _fitLimitPercent.IsVisible = _fitPreferences.Limit;
        _fitLimitPercent.IsEnabled = editable;
        if (_fitLimitPercent.Value != _fitPreferences.MaxUpscalePercent && (_fitLimitPercent.Value.HasValue || !_fitLimitPercent.IsKeyboardFocusWithin))
            _fitLimitPercent.Value = _fitPreferences.MaxUpscalePercent;
    }

    /// <summary>Opens or closes the "⋯" menu without a pointer or key (smokes and tests).</summary>
    internal void SetOverflowOpen(bool open)
    {
        if (open == _overflowFlyout.IsOpen) return;
        if (open)
        {
            // Opening More is itself a keyboard/pointer entry to the gallery chrome. If
            // auto-hide retired the footer, reveal it before the flyout measures its
            // anchor; otherwise the slideshow action can remain hidden for this layout
            // turn even though the menu reports open.
            RevealOverlayControls();
            _overflowFlyout.ShowAt(_overflowButton);
        }
        else _overflowFlyout.Hide();
    }

    private void InitializeOverflowMenu()
    {
        InitializeFitModeMenu();
        _overflowButton.Content = OverflowGlyph();
        // The collection source and target need the same pointer root throughout
        // the drag, including on platforms that use a native window for popups.
        _overflowFlyout.Popup.ShouldUseOverlayLayer = true;
        _overflowFlyout.FlyoutPresenterClasses.Add("gallery-overflow");
        _overflowFlyout.Content = new ScrollViewer
        {
            Content = _overflowPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        PopupToggle.BindFlyout(_overflowButton, _overflowFlyout);
        _overflowButton.Focusable = true;
        KeyboardNavigation.SetTabNavigation(_overflowPanel, KeyboardNavigationMode.Cycle);
        _overflowPanel.AddHandler(KeyDownEvent, OnOverflowKeyDown, RoutingStrategies.Tunnel);
        _overflowPanel.AddHandler(Button.ClickEvent, OnOverflowItemClick);
        _overflowFlyout.Opening += (_, _) =>
        {
            _overflowDockWidth = DockWidth;
            _overflowHadFocus = false;
            CloseLayoutMenu();
            CloseSlideshowMenu();
            if (MediaMenu?.IsOpen == true) InvalidateMediaMenu();
            HoldSlideshowAdvance();
            if (_overflowFlyout.Content is ScrollViewer scroller)
                scroller.MaxHeight = Math.Max(160, Bounds.Height - 72);
            RefreshOverflowItems();
        };
        _overflowFlyout.Opened += (_, _) =>
        {
            StartSidecarCheck();
            RevealOverlayControls();
            RefreshPlaybackControls();
            NavigationMethod method = WorkspaceFocusInput.ForTransfer(_overflowButton);
            Dispatcher.UIThread.Post(() =>
            {
                if (_overflowFlyout.IsOpen && !_overflowPanel.IsKeyboardFocusWithin)
                    OverflowFocusables().FirstOrDefault()?.Focus(method);
            }, DispatcherPriority.Loaded);
        };
        _overflowFlyout.Closed += (_, _) =>
        {
            _overflowDockWidth = null;
            ApplyChrome();
            ResetSidecarCheck();
            RefreshPlaybackControls();
            RevealOverlayControls();
            if (!_overflowHadFocus || _terminalRetirement || _viewerInteractionStopped || !IsGalleryWindowActive || _overflowFlyout.IsOpen) return;
            _overflowHadFocus = false;
            RestoreGallerySurfaceFocus();
        };
        _overflowPanel.GotFocus += (_, _) => _overflowHadFocus = true;
        ApplyOverflowButtonText();
    }

    private Border OverflowGlyph()
    {
        Border icon = (Border)CommandBindings.NamedIcon("more-horizontal", 16);
        icon.Bind(Border.BackgroundProperty, icon.GetObservable(TextElement.ForegroundProperty));
        return icon;
    }

    private void ApplyOverflowButtonText(string? name = null)
    {
        name ??= Texts.T("gallery.overflow.label");
        string help = Texts.T("gallery.overflow.help");
        AutomationProperties.SetName(_overflowButton, name);
        AutomationProperties.SetName(_overflowPanel, name);
        AutomationProperties.SetHelpText(_overflowButton, help);
        ToolTip.SetTip(_overflowButton, name + " · " + help);
    }

    /// <summary>Formats an existing button as a menu row and adds it to the "⋯" menu.</summary>
    private T AddOverflowItem<T>(T button, string id, bool check = false, bool keepOpen = false, Func<string>? label = null,
        Panel? host = null, string? iconKey = null) where T : Button
    {
        MenuItemToggleType toggle = button is RadioButton ? MenuItemToggleType.Radio
            : check ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
        MenuStateChip icon = MenuLayout.CreateFlyoutChip(button, toggle);
        MenuLayout.SetFlyoutIcon(icon, iconKey ?? (CommandCatalog.TryGet(id, out var command) ? command?.Icon : null));
        TextBlock text = new()
        {
            Text = label?.Invoke() ?? button.Content as string ?? AutomationProperties.GetName(button) ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (label != null) AutomationProperties.SetName(button, text.Text);
        TextBlock gesture = new();
        Grid root = MenuLayout.CreateFlyoutRow(icon, text, gesture);
        OverflowItem item = new(id, root, text, gesture, icon, keepOpen) { LabelSource = label };
        button.Tag = item;
        AutomationProperties.SetAutomationId(button, id);
        StyleAsOverflowRow(button, true);
        button.Content = root;
        MenuLayout.SetFlyoutShortcut(gesture, OverflowShortcut(id));
        _overflowButtons.Add(button);
        (host ?? _overflowPanel).Children.Add(button);
        return button;
    }

    private static void StyleAsOverflowRow(Button button, bool row)
    {
        button.Classes.Set("gallery-overflow-item", row);
        button.HorizontalAlignment = row ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        button.HorizontalContentAlignment = row ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
    }

    private Border AddOverflowSeparator(Control? visibleWith = null)
    {
        Border separator = OverflowSeparator();
        if (visibleWith != null) separator.Bind(IsVisibleProperty, visibleWith.GetObservable(IsVisibleProperty));
        _overflowPanel.Children.Add(separator);
        return separator;
    }

    private static Border OverflowSeparator() => new() { Classes = { "gallery-menu-separator" }, IsHitTestVisible = false };

    // Names a group of the "⋯" menu: the heading sits right before <paramref name="before"/> and shows only while <paramref name="visibleWith"/> does.
    private void AddMenuHeading(string id, string key, Control before, Control? visibleWith = null)
    {
        TextBlock heading = MenuGroupHeading(id);
        if (visibleWith != null) heading.Bind(IsVisibleProperty, visibleWith.GetObservable(IsVisibleProperty));
        int at = _overflowPanel.Children.IndexOf(before);
        _overflowPanel.Children.Insert(at < 0 ? _overflowPanel.Children.Count : at, heading);
        _menuHeadings.Add((heading, key));
    }

    private void InitializeOverflowHeadings()
    {
        // Keep the existing rows and their handlers together by task.
        _overflowPanel.Children.Remove(_viewHeading);
        _overflowPanel.Children.Insert(0, _viewHeading);
        foreach (Button button in new Button[] { _overlayToggle, _postOverlayToggle, _fullscreenButton })
        {
            _overflowPanel.Children.Remove(button);
            _overflowPanel.Children.Insert(_overflowPanel.Children.IndexOf(_findSimilarButton) - 1, button);
        }
        AddMenuHeading("GalleryMenuZoom", "viewer.playback.group.zoom", _fitModeRows.Count > 0 ? _fitModeRows[0].Button : _zoomIn);
        AddMenuHeading("GalleryMenuRotate", "viewer.playback.group.rotate", _rotate);
        AddMenuHeading("GalleryMenuSpread", "viewer.playback.group.spread", _spreadSingle, _spreadSingle);
        AddMenuHeading("GalleryMenuTags", "viewer.playback.group.tags", _findSimilarButton);
        AddMenuHeading("GalleryMenuFile", "viewer.playback.group.file", _exportOriginal);
        _slideshowHome.Children.Insert(_slideshowHome.Children.IndexOf(_modeSetting), _slideshowHeading);
    }

    /// <summary>While the slideshow flyout borrows the settings panel it is "Slideshow" and the video repeat row (a video option) stays home.</summary>
    private void SetSlideshowHomeLent(bool lent)
    {
        if (_slideshowHomeLent == lent) return;
        _slideshowHomeLent = lent;
        if (lent) { _repeatRowWasVisible = _videoRepeatToggle.IsVisible; _videoRepeatToggle.IsVisible = false; }
        else _videoRepeatToggle.IsVisible = _repeatRowWasVisible;
        PresentSlideshowHeadings();
    }

    private void PresentSlideshowHeadings()
    {
        string slideshow = GalleryPlaybackCatalog.Get("viewer.playback.slideshow");
        _playbackHeading.Text = _slideshowHomeLent ? slideshow : GalleryPlaybackCatalog.Get("viewer.playback.group.playback");
        _slideshowHeading.Text = slideshow;
        _slideshowHeading.IsVisible = !_slideshowHomeLent;
    }

    private static TextBlock MenuGroupHeading(string id)
    {
        var label = new TextBlock { Classes = { "menu-group-label" } };
        AutomationProperties.SetAutomationId(label, id);
        AutomationProperties.SetHeadingLevel(label, 1);
        return label;
    }

    /// <summary>Re-reads labels and shortcut texts of the menu rows; cheap, and safe before the viewer was shown.</summary>
    private Button _compactFavorite = null!, _compactMode = null!, _compactTools = null!;

    private void InitializeCompactTools()
    {
        _compactFavorite = AddCompactTool("favorites.toggle", ToggleFavorite, _favorite,
            () => CompactLabelFor("GalleryFavorite")!);
        _compactMode = AddCompactTool("gallery.mode-toggle", () => RequestGalleryMode(!IsTagMode),
            label: () => Texts.T(IsTagMode ? "gallery.mode.view" : "gallery.mode.tag"));
        _compactTools = AddCompactTool("gallery.tools-toggle", () => SetMediaFocus(!_mediaFocus), _toolsToggle,
            () => Texts.T(_mediaFocus ? "viewer.tools.show" : "viewer.tools.hide"));
    }

    private Button AddCompactTool(string id, Action click, Button? source = null, Func<string>? label = null)
    {
        Button button = new() { IsVisible = false };
        if (source is not null) button.Bind(IsEnabledProperty, source.GetObservable(IsEnabledProperty));
        button.Click += (_, _) => click();
        return AddOverflowItem(button, id, label: label ?? (() => CommandCatalog.Label(id)));
    }

    private void ApplyCompactTools(GalleryChromePlan plan)
    {
        _compactFavorite.IsVisible = plan.FavoriteInMenu;
        _compactMode.IsVisible = plan.ModeSwitchInMenu;
        _compactTools.IsVisible = plan.ToolsToggleInMenu;
    }

    private void RefreshOverflowItems()
    {
        RefreshFilmstripPrivacyMenu();
        foreach (Button button in _overflowButtons)
        {
            if (button.Tag is not OverflowItem item) continue;
            if (item.LabelSource != null)
            {
                item.Label.Text = item.LabelSource();
                AutomationProperties.SetName(button, item.Label.Text);
            }
            string? shortcut = OverflowShortcut(item.Id);
            MenuLayout.SetFlyoutShortcut(item.Gesture, shortcut);
            if (ReferenceEquals(button, _moveToTrash))
            {
                AutomationProperties.SetAcceleratorKey(button, shortcut ?? string.Empty);
                ToolTip.SetTip(button, shortcut == null ? item.Label.Text : item.Label.Text + " · " + shortcut);
            }
            // A command presenter (shortcut or language change) may have replaced the row with plain text.
            if (!ReferenceEquals(button.Content, item.Root)) button.Content = item.Root;
        }
        RefreshSidecarButton();
        UpdateFindSimilarButton();
        RefreshFrameCommands(); // the moment-dependent rows are enabled exactly while they can act
        RefreshSavedRotationMenu();
        RefreshFitModeRows();
        string fitHelp = Texts.T("gallery.fitLimit.help");
        ToolTip.SetTip(_fitLimitToggle, fitHelp);
        AutomationProperties.SetHelpText(_fitLimitToggle, fitHelp);
        SetSettingLabel(_fitLimitCaption, Texts.T("settings.gallery.fitUpscalePercent"));
        AutomationProperties.SetName(_fitLimitPercent, _fitLimitCaption.Text);
        string capRange = Texts.T("settings.reader.range", GalleryFitPreferences.MaxUpscalePercentMinimum, GalleryFitPreferences.MaxUpscalePercentMaximum);
        ToolTip.SetTip(_fitLimitPercent, capRange);
        AutomationProperties.SetHelpText(_fitLimitPercent, capRange);
        _flipHorizontal.IsEnabled = CanFlipView;
        PresentSlideshowHeadings();
        foreach (var (heading, key) in _menuHeadings) heading.Text = GalleryPlaybackCatalog.Get(key);
        _viewHeading.Text = GalleryPlaybackCatalog.Get("viewer.playback.group.view");
        SetSettingLabel(_secondsCaption, GalleryPlaybackCatalog.Get("viewer.playback.menu.seconds"));
        MenuLayout.SetFlyoutLead(_overflowButtons.Where(button => button.IsVisible)
            .Select(button => button.Tag).OfType<OverflowItem>().Select(item => item.Root));
        RefreshWheelBrowseHelp();
        ApplyOverflowButtonText();
    }

    private void RefreshFilmstripPrivacyMenu()
    {
        if (!_filmstrip.HasLocalPreviewSessionItem)
        {
            if (_localPreviewSessionItem is not { } old) return;
            _overflowPanel.Children.Remove(old);
            _overflowButtons.Remove(old);
            _localPreviewSessionItem = null;
            return;
        }
        if (_localPreviewSessionItem is null)
        {
            ToggleButton item = new();
            item.Click += (_, _) => _filmstrip.ToggleLocalPreviewSession();
            _localPreviewSessionItem = AddOverflowItem(item, "mediaPrivacy.session", check: true,
                label: () => Texts.T("mediaPrivacy.session"));
        }
        _localPreviewSessionItem.IsChecked = _filmstrip.LocalPreviewSessionChecked;
    }

    internal void ConfigureFilmstripLocalPreview(LocalPreviewPolicy policy)
    {
        _filmstrip.LocalPreviewSettingsChanged += RefreshFilmstripPrivacyMenu;
        _filmstrip.LocalPreviewSettingsChanged += RefreshBackdropPrivacy;
        _filmstrip.LocalPreviewSettingsChanged += RefreshGallerySectionsPrivacy;
        _filmstrip.SetLocalPreviewPolicy(policy);
    }

    private string? OverflowShortcut(string id) =>
        id switch
        {
            "gallery.post-overlay-toggle" => Commands.ShortcutHelp.GalleryPostPanelKeys(),
            CommandCatalog.MoveMediaToTrash => CommandCatalog.ShortcutTooltipDisplay(id, TrashKeyContext),
            _ => CommandCatalog.ShortcutDisplay(id)
        };

    /// <summary>The visible text of a toolbar button or menu row (smokes and tests).</summary>
    internal static string? LabelOf(Button button) => button.Tag is OverflowItem item ? item.Label.Text : button.Content as string;

    // A label shown in a menu row replaces the row's text; anywhere else it is the button's content.
    private static void SetButtonLabel(Button button, string label)
    {
        if (button.Tag is OverflowItem item) { item.Label.Text = label; if (!ReferenceEquals(button.Content, item.Root)) button.Content = item.Root; }
        else if (button.Tag is not null) { } // A tool a work view put on the toolbar keeps its icon; the label is its name and tooltip.
        else button.Content = label;
    }

    // The slideshow control stays on the toolbar while a slideshow is chosen or running, so "pause" is always one click
    // away; otherwise it is one of the menu rows.
    private void PlaceSlideshowToggle()
    {
        if (_slideshowToggle == null || _viewTools == null || _slideshowHome == null || _slideshow == null) return;
        // Chosen or running (R6) or put on the bar by the work view (Simple, Advanced); Barebones keeps it under More until then.
        bool inline = SlideshowOnBarByView;
        bool inMenu = _slideshowToggle.Tag is OverflowItem;
        if (inline != inMenu && _slideshowToggle.Parent != null) return;
        bool hadFocus = _slideshowToggle.IsKeyboardFocusWithin || _slideshowMenuButton.IsKeyboardFocusWithin;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(_slideshowToggle);
        if (!inline) CloseSlideshowMenu(); // G2: the menu button leaves the bar with the toggle, so its flyout (the borrowed rows) goes back first
        string name = AutomationProperties.GetName(_slideshowToggle) ?? string.Empty;
        (_slideshowToggle.Parent as Panel)?.Children.Remove(_slideshowToggle);
        (_slideshowSplit.Parent as Panel)?.Children.Remove(_slideshowSplit);
        if (inline)
        {
            _overflowButtons.Remove(_slideshowToggle);
            _slideshowToggle.Tag = null;
            StyleAsOverflowRow(_slideshowToggle, false);
            _slideshowToggle.Classes.Set("split-main", true); // the main half of the split button: same height and joined edge as the menu button
            _slideshowToggle.Classes.Set("gallery-toolbar-action", true);
            _slideshowToggle.Content = name;
            _slideshowSplit.Children.Insert(0, _slideshowToggle);
            _viewTools.Children.Insert(_viewTools.Children.IndexOf(_layoutButton), _slideshowSplit);
        }
        else
        {
            _slideshowToggle.Classes.Set("split-main", false); // a menu row, not a half of the split button
            _slideshowToggle.Classes.Set("gallery-toolbar-action", false);
            AddOverflowItem(_slideshowToggle, "gallery.slideshow-toggle", host: _slideshowHome);
            ((OverflowItem)_slideshowToggle.Tag!).Label.Text = name;
        }
        PresentSlideshowIcon(); // GL3: play/pause icon for the new place (bar: icon + text, menu: the row's lead icon)
        if (hadFocus && _slideshowToggle.IsEffectivelyVisible) _slideshowToggle.Focus(method);
        else if (hadFocus && WorkspaceFocusInput.IsKeyboard(method)) FocusGallerySurface();
        else if (hadFocus) ReclaimGallerySurface();
    }

    private IEnumerable<Control> OverflowFocusables() => MenuFocusables(_overflowPanel);

    private static IEnumerable<Control> MenuFocusables(Panel root) => root.GetVisualDescendants().OfType<Control>()
        .Where(control => (control is Button or NumericUpDown or MenuItem { Parent: CascadingMenu })
            && control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled
            && !control.GetVisualAncestors().Any(parent => parent is NumericUpDown));

    // Arrow keys move through the outer rows. The native menu handles keys inside each submenu.
    private void OnOverflowKeyDown(object? sender, KeyEventArgs e)
    {
        // A key routed inside the open flyout belongs to it. The shell still uses
        // the close grace for Escape delivered after native submenu teardown.
        if (CascadingMenu.OwnsKey(e)) return;
        if (!e.Handled && _layoutSection.IsVisible && TryToggleLayoutFromMenu(e, _overflowFlyout)) return;
        OnMenuKeyDown(e, _overflowPanel, _overflowFlyout);
    }

    // The same keys serve the slideshow flyout (G2), which borrows rows of this menu.
    private static void OnMenuKeyDown(KeyEventArgs e, Panel root, FlyoutBase flyout)
    {
        if (e.Handled || CascadingMenu.OwnsKey(e)) return;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) { flyout.Hide(); e.Handled = true; return; }
        // Home/End in a number field move the caret. PageUp/PageDown still step its value.
        if (e.Key is Key.Home or Key.End && e.Source is Visual number && number.GetSelfAndVisualAncestors().OfType<NumericUpDown>().Any()) return;
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Down or Key.Up or Key.Home or Key.End)) return;
        Control[] items = MenuFocusables(root).ToArray();
        if (items.Length == 0) return;
        int current = Array.FindIndex(items, item => item.IsKeyboardFocusWithin);
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => items.Length - 1,
            Key.Down => current < 0 ? 0 : (current + 1) % items.Length,
            _ => current < 0 ? items.Length - 1 : (current - 1 + items.Length) % items.Length
        };
        items[next].Focus(NavigationMethod.Tab);
        e.Handled = true;
    }

    private void OnOverflowItemClick(object? sender, RoutedEventArgs e)
    {
        // Choosing an action closes the menu; zoom stays open because it is used in steps.
        if (e.Source is Button { Tag: OverflowItem { KeepOpen: true } }) return;
        if (e.Source is Button { Tag: string } && _layoutSection.IsVisible) return; // a layout row: a switch stays open, "Reset layout" closes it itself
        if (e.Source is Button) _overflowFlyout.Hide();
    }

    // ---- density and post panel placement ----

    private void UpdateToolbarDensity()
    {
        bool compact = GalleryChromePlan.UseIcons(_overflowDockWidth ?? DockWidth, ToolbarCustomization.Current);
        if (compact == _compactToolbar) return;
        _compactToolbar = compact;
        _toolbar.Classes.Set("compact", compact);
        PresentLayoutButton();
        PresentSlideshowIcon();
        PresentModeSwitch();
    }

    private bool ContextOverPicture => !_nativeOverlayFallback && !UseCompactTagSidebar
        && (PostOverlayEffective || Bounds.Width < CompactPostWidth);

    // The side panel's wished width (V2), fitted to the viewer: the overlay option only has to fit, the narrow placement keeps a strip
    // of the picture free as far as the panel's minimum width allows.
    private double ContextOverlayWidth => MeowChan.Desktop.Controls.GallerySidePanel.EffectiveWidth(_panelWidth, Bounds.Width,
        overlayOption: PostOverlayEffective, narrow: true, MinimumPictureWidth);
}
