using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Gallery;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private GalleryPlaybackPreferences _playbackPreferences = new();
    private GallerySlideshowController _slideshow = null!;
    private readonly DispatcherTimer _interactionTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _updatingPlaybackControls;
    private bool _interactionAvailable = true;
    private bool _slideshowSurface = true;
    private readonly GallerySlideshowWindowGate _windowGate = new();
    private bool _viewerInteractionStopped;
    private bool _navigationPending;
    private bool _mediaFailed;
    private int _imageReadyRequest = -1, _videoReadyRequest = -1;
    private bool _lastRunning;
    private bool _slideshowStarted;
    private bool _selectionVideoPaused;
    private SlideshowStatus _shownSlideshowStatus;
    private readonly TextBlock _slideshowStatus = new() { Name = "GallerySlideshowStatus", TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(8, 0, 8, 0), IsVisible = false };
    private long _slideshowGeneration;
    private Action? _videoEndedHandler, _videoSeekHandler, _videoFailedHandler;
    private Action<string>? _videoNoticeHandler;
    private Action<bool>? _videoPlaybackHandler;
    private readonly ComboBox _playbackMode = new() { Name = "GalleryPlaybackModeSelector", MinWidth = 120 };
    // macOS can close a native ComboBox popup before the Escape event reaches the
    // owning window. Keep the close ownership for a short bounded grace so that the
    // same Escape cannot fall through and close the gallery (which would retire
    // the native video and look like a delayed pause/stop).
    private const int PlaybackMenuEscapeGraceMs = 500;
    private ComboBox? _recentlyClosedPlaybackMenu;
    private long _playbackMenuCloseRevision;
    // How long each image stays in the slideshow (1–300 s, typed or stepped ±1, PageUp/PageDown ±10); shown only in slideshow
    // mode, written through the same preferences as the settings page.
    private readonly AccessibleNumberInput _slideshowSeconds = GalleryMenuNumber("GallerySlideshowSecondsInput",
        GalleryPlaybackPreferences.ImageSecondsMinimum, GalleryPlaybackPreferences.ImageSecondsMaximum);
    // "Repeat video" for the shown video outside a slideshow; the transport's loop button writes the same preference.
    private readonly ToggleButton _videoRepeatToggle = new() { Name = "GalleryVideoRepeatToggle" };
    // What a running slideshow does with a video, and the number its rule needs (seconds or passes).
    private readonly ComboBox _videoRule = new() { Name = "GallerySlideshowVideoRuleSelector", MinWidth = 120, IsVisible = false };
    private readonly AccessibleNumberInput _videoSeconds = GalleryMenuNumber("GallerySlideshowVideoSecondsInput",
        Config.GallerySlideshowVideoSecondsMinimum, Config.GallerySlideshowVideoSecondsMaximum);
    private readonly AccessibleNumberInput _videoRepeats = GalleryMenuNumber("GallerySlideshowVideoRepeatsInput",
        Config.GallerySlideshowVideoRepeatsMinimum, Config.GallerySlideshowVideoRepeatsMaximum);
    private readonly TextBlock _videoRuleCaption = new();
    private readonly TextBlock _videoSecondsCaption = new();
    private readonly TextBlock _videoRepeatsCaption = new();
    private Grid _modeSetting = null!;
    private Grid _secondsSetting = null!;
    private Grid _videoRuleSetting = null!;
    private Grid _videoSecondsSetting = null!;
    private Grid _videoRepeatsSetting = null!;
    private readonly TextBlock _reducedMotionNote = new() { Name = "GallerySlideshowReducedMotionNote", Classes = { "workspace-help" },
        Margin = new Thickness(MenuLayout.RowInset, 0, MenuLayout.RowInset, 4), TextWrapping = TextWrapping.Wrap, MaxWidth = 300, IsVisible = false };
    // "Pause when MeowChan loses focus" (off by default): a row of the slideshow settings, shown with the other slideshow choices.
    private readonly ToggleButton _pauseOnFocusLossToggle = new() { Name = "GallerySlideshowPauseOnFocusLossToggle" };
    private readonly ToggleButton _slideshowToggle = new() { Name = "GallerySlideshowToggle" }; // on the bar it is the main half of the split button (class split-main, set by PlaceSlideshowToggle)
    private readonly ToggleButton _overlayToggle = new() { Name = "GalleryOverlayToggle" };
    private readonly ToggleButton _autoHideToggle = new() { Name = "GalleryAutoHideToggle" };
    private readonly ToggleButton _postOverlayToggle = new() { Name = "GalleryPostOverlayToggle" };
    private readonly TextBlock _overlayFallbackNotice = new() { Name = "GalleryOverlayFallbackNotice",
        IsVisible = false, TextWrapping = TextWrapping.Wrap };

    internal event Action<GalleryPlaybackPreferences>? PlaybackPreferencesChanged;

    internal void ConfigurePlayback(GalleryPlaybackPreferences prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        prefs = prefs.Normalize();
        if (prefs == _playbackPreferences) return;
        bool modeChanged = _playbackPreferences.Mode != prefs.Mode;
        bool durationChanged = _playbackPreferences.ImageSeconds != prefs.ImageSeconds;
        if (modeChanged) { PauseSlideshow(pauseVideo: false); _slideshowStarted = false; } // Switching automation mode is not a native Pause command.
        bool enablingEdgeControls = prefs.OverlayControls && prefs.AutoHideControls
            && (!_playbackPreferences.OverlayControls || !_playbackPreferences.AutoHideControls);
        bool orderChanged = _playbackPreferences.Order != prefs.Order;
        _playbackPreferences = prefs;
        if (orderChanged || modeChanged) RestartSlideshowOrder();
        if (enablingEdgeControls)
        {
            _overlayHidden = false;
            _lastOverlayActivity = Stopwatch.GetTimestamp();
            _overlayActivityHeld = WorkHoldsFooter;
        }
        if (modeChanged) _slideshow.SetMode(prefs.Mode);
        if (durationChanged) _slideshow.SetImageDuration(TimeSpan.FromSeconds(prefs.ImageSeconds));
        ApplySlideshowVideoRule();
        ApplyEffectiveVideoLoop();
        SetMediaFocus(prefs.MediaFocus, notify: false);
        ApplyOverlayPlacement();
        RefreshPlaybackControls();
        // Applying a saved mode is not a Start request, including after focus returns.
    }

    /// <param name="available">The window is the active one and usable: the viewer's own input, overlay and presentation follow it.</param>
    /// <param name="slideshowSurface">The gallery can be worked with at all (main window enabled, gallery not put away for the reader), whatever the focus;
    /// without it the slideshow stops waiting even when "Pause when MeowChan loses focus" is off. Defaults to <paramref name="available"/>.</param>
    internal void SetInteractionAvailable(bool available, bool? slideshowSurface = null)
    {
        bool surface = slideshowSurface ?? available;
        if (_interactionAvailable == available && _slideshowSurface == surface) return;
        bool availableChanged = _interactionAvailable != available;
        _interactionAvailable = available;
        _slideshowSurface = surface;
        ObserveSlideshowWindow();
        if (availableChanged) UpdateGifPresentation();
        if (!SlideshowWindowAllows) HoldSlideshowAdvance();
        if (!available && availableChanged)
        {
            _pressedPointers.Clear();
            RevealOverlayControls();
        }
        RefreshPlaybackControls();
    }

    // Config controls selected-video playback, never progression. A running slideshow is a
    // separate explicit request to play its selected videos, even when normal autoplay is off.
    private bool EffectiveVideoAutoplay => GalleryPlaybackPolicy.ShouldPlaySelection(_videoAutoplay, _slideshow.IsRunning, _selectionVideoPaused);

    private void InitializePlaybackControls(Panel toolbar, StackPanel focusTools)
    {
        _slideshow = new GallerySlideshowController(RequestSlideshowNext, requestReplay: RequestSlideshowReplay);
        _slideshow.StateChanged += ApplyEffectiveVideoLoop; // Running or not decides who repeats a video.
        _slideshow.StateChanged += RefreshSlideshowPictureOnly;
        _slideshow.SetMode(_playbackPreferences.Mode);
        _slideshow.SetImageDuration(TimeSpan.FromSeconds(_playbackPreferences.ImageSeconds));
        ApplySlideshowVideoRule();
        // The settings panel is shared by "⋯" and the slideshow flyout.
        _slideshowHome = new StackPanel { Name = "GalleryPlaybackTools", Children = { _playbackHeading } };
        AddOverflowItem(_videoRepeatToggle, "video.loop", check: true, keepOpen: true,
            label: () => GalleryPlaybackCatalog.Get("viewer.playback.repeat"), host: _slideshowHome);
        _videoRepeatToggle.Click += (_, _) =>
        {
            bool enabled = !_playbackPreferences.VideoRepeat;
            if (enabled) ReleaseSlideshowForVideoRepeat();
            ChangePlaybackPreferences(_playbackPreferences with { VideoRepeat = enabled });
        };
        _modeSetting = AddPlaybackSetting(_playbackMode, _modeCaption, "play");
        InitializeSlideshowPresentationSettings();
        _secondsSetting = AddPlaybackSetting(_slideshowSeconds, _secondsCaption);
        _videoRuleSetting = AddPlaybackSetting(_videoRule, _videoRuleCaption);
        _videoSecondsSetting = AddPlaybackSetting(_videoSeconds, _videoSecondsCaption);
        _videoRepeatsSetting = AddPlaybackSetting(_videoRepeats, _videoRepeatsCaption);
        _slideshowHome.Children.Add(_reducedMotionNote);
        AddOverflowItem(_pauseOnFocusLossToggle, "gallery.slideshow-pause-on-focus-loss", check: true, keepOpen: true,
            label: () => GalleryPlaybackCatalog.Get("viewer.playback.pauseOnFocusLoss"), host: _slideshowHome, iconKey: "pause-circle");
        _pauseOnFocusLossToggle.Click += (_, _) => ChangePlaybackPreferences(_playbackPreferences with { PauseOnFocusLoss = !_playbackPreferences.PauseOnFocusLoss });
        void Number(AccessibleNumberInput input, Func<int, GalleryPlaybackPreferences> change) => input.ValueChanged += (_, e) =>
        {
            if (!_updatingPlaybackControls && e.NewValue is decimal value && value >= (decimal)input.Minimum && value <= (decimal)input.Maximum)
                ChangePlaybackPreferences(change(decimal.ToInt32(decimal.Round(value))));
        };
        Number(_slideshowSeconds, seconds => _playbackPreferences with { ImageSeconds = seconds });
        Number(_videoSeconds, seconds => _playbackPreferences with { VideoSeconds = seconds });
        Number(_videoRepeats, repeats => _playbackPreferences with { VideoRepeats = repeats });
        foreach (ComboBox choice in new[] { _playbackMode, _videoRule, _slideshowOrderInput })
        {
            choice.DropDownOpened += (_, _) => { HoldSlideshowAdvance(); RefreshPlaybackControls(); };
            choice.DropDownClosed += (_, _) =>
            {
                RememberPlaybackMenuClose(choice);
                RefreshPlaybackControls();
            };
        }
        _playbackMode.SelectionChanged += (_, _) =>
        {
            if (!_updatingPlaybackControls && _playbackMode.SelectedIndex is >= 0 and <= 1)
                ChangePlaybackPreferences(_playbackPreferences with { Mode = (GalleryPlaybackMode)_playbackMode.SelectedIndex });
        };
        _videoRule.SelectionChanged += (_, _) =>
        {
            if (!_updatingPlaybackControls && _videoRule.SelectedIndex is >= 0 and <= 2)
                ChangePlaybackPreferences(_playbackPreferences with { VideoRule = (SlideshowVideoRule)_videoRule.SelectedIndex });
        };
        foreach (var (button, id) in PlaybackActions())
        {
            CommandBindings.BindExisting(button, id);
            button.Click += async (_, _) => await ExecutePlaybackActionAsync(id);
        }
        InitializeSlideshowMenu(); // G2: the menu button and the flyout of the split control (GalleryViewer.SlideshowMenu.cs)
        _interactionTimer.Tick += (_, _) => OnViewerInteractionTick();
        RefreshPlaybackControls();
    }

    private Grid AddPlaybackSetting(Control input, TextBlock label, string? icon = null)
    {
        AutomationProperties.SetAutomationId(input, input.Name);
        AutomationProperties.SetAutomationId(label, input.Name + "Label");
        var row = MenuLayout.CreateFlyoutSetting(input, label, icon);
        AutomationProperties.SetAutomationId(row, input.Name + "Row");
        _slideshowHome.Children.Add(row);
        return row;
    }

    private static void SetSettingLabel(TextBlock label, string text)
    {
        label.Text = text;
        ToolTip.SetTip(label, text);
    }

    private (ToggleButton Button, string Id)[] PlaybackActions() => new[]
    {
        (_slideshowToggle, "gallery.slideshow-toggle"), (_overlayToggle, "gallery.overlay-toggle"),
        (_autoHideToggle, "gallery.overlay-autohide-toggle"), (_postOverlayToggle, "gallery.post-overlay-toggle")
    };

    internal bool CanExecutePlaybackAction(string id) => !_viewerInteractionStopped && id switch
    {
        "gallery.slideshow-toggle" => _slideshow.IsRunning || CanRunSlideshow && !_navigationPending,
        "gallery.overlay-toggle" or "gallery.overlay-autohide-toggle" or "gallery.post-overlay-toggle" => true,
        _ => false
    };

    internal async Task ExecutePlaybackActionAsync(string id)
    {
        if (!CanExecutePlaybackAction(id)) { RefreshPlaybackControls(); return; }
        switch (id)
        {
            case "gallery.slideshow-toggle":
                if (_slideshow.IsRunning) PauseSlideshow(pauseVideo: true);
                else
                {
                    if (_playbackPreferences.Mode != GalleryPlaybackMode.Slideshow)
                        ChangePlaybackPreferences(_playbackPreferences with { Mode = GalleryPlaybackMode.Slideshow });
                    StartSlideshowNavigation();
                    if (_slideshow.IsRunning && _gif != null) await _gif.PlayAsync();
                    if (_slideshow.IsRunning && _entry?.Kind == SavedMediaKind.Video && _video != null && _videoReadyRequest == _request)
                        await _video.PlayForSlideshowAsync();
                }
                break;
            case "gallery.overlay-toggle":
            case "gallery.overlay-autohide-toggle": // Compatibility alias, not a second visible setting.
                // Switching overlay placement moves the toolbar that anchors More. Close while the anchor is still
                // attached, then return keyboard focus after the new placement has been laid out.
                bool returnToPicture = _overflowFlyout.IsOpen && _overflowHadFocus && _keyboardInteraction;
                if (_overflowFlyout.IsOpen) _overflowFlyout.Hide();
                ChangePlaybackPreferences(_playbackPreferences.WithControlsOverlay(!_playbackPreferences.OverlayControls));
                if (returnToPicture)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_terminalRetirement && !_viewerInteractionStopped && _keyboardInteraction && IsGalleryWindowActive && !HasGalleryPopup)
                            FocusGallerySurface();
                    }, DispatcherPriority.Loaded);
                break;
            case "gallery.post-overlay-toggle": ChangePlaybackPreferences(_playbackPreferences with { OverlayPostContext = !_playbackPreferences.OverlayPostContext }); break;
        }
        RefreshPlaybackControls();
    }

    private SlideshowStatus CurrentSlideshowStatus => new SlideshowStatusInput(
        _playbackPreferences.Mode == GalleryPlaybackMode.Slideshow, _slideshow.IsRunning, _slideshowStarted, _slideshow.IsTerminal,
        _entry != null && _entry.Kind != SavedMediaKind.Other, _mediaFailed,
        _navigationPending || _entry != null && (_entry.Kind == SavedMediaKind.Video ? _videoReadyRequest != _request : _imageReadyRequest != _request),
        SlideshowBlockedByPanel, _helpOpen || IsFavoriteConfirmOpen, HasGalleryPopup || HasGalleryDialog,
        SlideshowWindowAllows && !_videoSuspended, false, Tagging: IsTagMode, TagHold: _taggingHold).Resolve();

    private string SlideshowStatusText(SlideshowStatus state)
    {
        return state switch
        {
            SlideshowStatus.Ready => GalleryPlaybackCatalog.Get("viewer.playback.status.ready"),
            SlideshowStatus.Running => GalleryPlaybackCatalog.Get("viewer.playback.status.running"),
            SlideshowStatus.Loading => GalleryPlaybackCatalog.Get("viewer.playback.status.loading"),
            SlideshowStatus.Context => GalleryPlaybackCatalog.Get("viewer.playback.status.context"),
            SlideshowStatus.Help => GalleryPlaybackCatalog.Get("viewer.playback.status.help"),
            SlideshowStatus.Menu => GalleryPlaybackCatalog.Get("viewer.playback.status.menu"),
            SlideshowStatus.Inactive => GalleryPlaybackCatalog.Get("viewer.playback.status.inactive"),
            SlideshowStatus.Ended => GalleryPlaybackCatalog.Get("viewer.playback.status.ended"),
            SlideshowStatus.NoMedia => GalleryPlaybackCatalog.Get("viewer.playback.status.noMedia"),
            SlideshowStatus.Failed => GalleryPlaybackCatalog.Get("viewer.playback.status.failed"),
            SlideshowStatus.SeekPaused => GalleryPlaybackCatalog.Get("viewer.playback.status.seekPaused"),
            SlideshowStatus.Paused => GalleryPlaybackCatalog.Get("viewer.playback.status.paused"),
            SlideshowStatus.TagHold => GalleryPlaybackCatalog.Get("viewer.playback.status.tagHold"),
            _ => string.Empty
        };
    }

    private void RefreshSlideshowStatus()
    {
        _shownSlideshowStatus = CurrentSlideshowStatus;
        // GL0: what the slideshow does is a hint (the layout's Hints, off with hidden tools); why it waits and a failure always show.
        bool shown = _playbackPreferences.Mode == GalleryPlaybackMode.Slideshow
            && (!GalleryChromePlan.IsHint(_shownSlideshowStatus) || _modeTools == null || BuildChromePlan().Hints);
        string text = ApplyStatusDwell(_shownSlideshowStatus, shown ? SlideshowStatusText(_shownSlideshowStatus) : string.Empty); // GL5c: "ready" fades out after the dwell time
        if (_slideshowStatus.Text != text) _slideshowStatus.Text = text;
        _slideshowStatus.IsVisible = text.Length > 0;
    }

    private void RememberPlaybackMenuClose(ComboBox choice)
    {
        _recentlyClosedPlaybackMenu = choice;
        long revision = ++_playbackMenuCloseRevision;
        // A pointer selection also closes the popup. Do not let that close arm a
        // future Escape indefinitely; the bounded grace covers native popup
        // teardown and delayed key delivery on macOS.
        DispatcherTimer.RunOnce(() =>
        {
            if (revision == _playbackMenuCloseRevision) _recentlyClosedPlaybackMenu = null;
        }, TimeSpan.FromMilliseconds(PlaybackMenuEscapeGraceMs));
    }

    internal bool ConsumeRecentlyClosedPlaybackMenuEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _recentlyClosedPlaybackMenu == null) return false;
        _recentlyClosedPlaybackMenu = null;
        ++_playbackMenuCloseRevision;
        e.Handled = true;
        return true;
    }

    private void ChangePlaybackPreferences(GalleryPlaybackPreferences prefs)
    {
        prefs = prefs.Normalize();
        if (_updatingPlaybackControls || prefs == _playbackPreferences) return;
        ConfigurePlayback(prefs);
        RevealOverlayControls(); // Explicit user choice, not incidental pointer movement or media change.
        PlaybackPreferencesChanged?.Invoke(_playbackPreferences);
    }

    private void RefreshPlaybackControls()
    {
        if (_slideshow == null) return;
        RefreshSlideshowPictureOnly();
        _updatingPlaybackControls = true;
        try
        {
            RefreshPlaybackModeChoices(new[] { GalleryPlaybackCatalog.Get("viewer.playback.manual"), GalleryPlaybackCatalog.Get("viewer.playback.slideshow") });
            AutomationProperties.SetName(_playbackMode, GalleryPlaybackCatalog.Get("viewer.playback.mode"));
            ToolTip.SetTip(_playbackMode, GalleryPlaybackCatalog.Get("viewer.playback.modeHelp"));
            RefreshSlideshowNumbers();
            RefreshSlideshowPresentationSettings();
            string slideshowLabel = GalleryPlaybackCatalog.Get(_slideshow.IsRunning ? "viewer.playback.pause" : "viewer.playback.start");
            // The split button owns its icon and label. Replacing it with plain text on every refresh
            // rebuilds the hovered content even when the visible state has not changed.
            if (_slideshowToggle.Tag is OverflowItem) SetButtonLabel(_slideshowToggle, slideshowLabel);
            AutomationProperties.SetName(_slideshowToggle, slideshowLabel);
            ToolTip.SetTip(_slideshowToggle, slideshowLabel);
            PresentSlideshowIcon();
            _slideshowToggle.IsChecked = _slideshow.IsRunning;
            _slideshowToggle.IsEnabled = _slideshow.IsRunning || CanRunSlideshow && !_navigationPending;
            SetToggleLabel(_overlayToggle, GalleryPlaybackCatalog.Get("viewer.playback.controlsOverlay"));
            SetToggleLabel(_autoHideToggle, GalleryPlaybackCatalog.Get("viewer.playback.autoHide"));
            ToolTip.SetTip(_autoHideToggle, GalleryPlaybackCatalog.Get("viewer.playback.autoHideHelp"));
            SetToggleLabel(_postOverlayToggle, CommandCatalog.Label("gallery.post-overlay-toggle"));
            _overlayToggle.IsChecked = _playbackPreferences.OverlayControls;
            _autoHideToggle.IsChecked = _playbackPreferences.AutoHideControls;
            _autoHideToggle.IsEnabled = _playbackPreferences.OverlayControls && !_nativeOverlayFallback;
            _postOverlayToggle.IsChecked = _playbackPreferences.OverlayPostContext;
            _overlayFallbackNotice.Text = GalleryPlaybackCatalog.Get("viewer.playback.overlayUnavailable");
            foreach (var (button, id) in PlaybackActions())
            {
                button.IsEnabled = CanExecutePlaybackAction(id);
                string? reason = id == "gallery.slideshow-toggle" && !button.IsEnabled ? SlideshowStatusText(CurrentSlideshowStatus)
                    : id == "gallery.overlay-autohide-toggle" && !button.IsEnabled
                        ? GalleryPlaybackCatalog.Get("viewer.playback.enableOverlay") : null;
                // A menu row's content is its Grid (the row layout), never a text: the visible label is the row's label block.
                string label = LabelOf(button) ?? CommandCatalog.Label(id);
                string tip = id == "gallery.post-overlay-toggle" ? PostPanelPlacementHelp() : CommandBindings.Tooltip(id, reason, label);
                ToolTip.SetTip(button, tip); AutomationProperties.SetHelpText(button, tip);
            }
            PresentSlideshowMenu();
            RefreshFrameCommands(); // save frame and rotate follow the video's readiness (entry point audit)
            PlaceSlideshowToggle();
            RefreshOverflowItems();
            RefreshSlideshowStatus();
            ApplyChrome();
            _lastRunning = _slideshow.IsRunning;
        }
        finally { _updatingPlaybackControls = false; }
        UpdateViewerInteractionTimer();
    }

    private static string PostPanelPlacementHelp()
    {
        string label = CommandCatalog.Label("gallery.post-overlay-toggle");
        return Commands.ShortcutHelp.GalleryPostPanelKeys() is { } keys ? label + " · " + keys : label;
    }

    // Compare resolved text rather than a language code: Texts.Changed also fires
    // for a same-code pack reload. Keep the existing ItemsSource on no-op ticks.
    // The semantic mode, not a transient ComboBox clear, owns the restored index.
    internal void RefreshPlaybackModeChoices(string[] labels)
    {
        bool wasUpdating = _updatingPlaybackControls;
        _updatingPlaybackControls = true;
        try
        {
            if (_playbackMode.ItemsSource is not string[] current || !current.SequenceEqual(labels, StringComparer.Ordinal))
                _playbackMode.ItemsSource = labels;
            if (_playbackMode.SelectedIndex != (int)_playbackPreferences.Mode)
                _playbackMode.SelectedIndex = (int)_playbackPreferences.Mode;
        }
        finally { _updatingPlaybackControls = wasUpdating; }
    }

    // GL3: the slideshow control shows a play icon while stopped and a pause icon while running, like the other tools (catalog icons from
    // the command's state icons). On the bar it is icon + text (icon only in the compact toolbar); in the "⋯" menu the row's lead icon is
    // swapped, the row keeps its text. The built content is kept while neither state, label nor density changed.
    private void PresentSlideshowIcon()
    {
        if (_slideshow == null) return;
        string key = CommandCatalog.IconForState("gallery.slideshow-toggle", _slideshow.IsRunning ? "running" : "stopped");
        if (_slideshowToggle.Tag is OverflowItem item)
        {
            MenuLayout.SetFlyoutIcon(item.Icon, key);
            return;
        }
        string label = AutomationProperties.GetName(_slideshowToggle) ?? string.Empty;
        string signature = key + "|" + _compactToolbar + "|" + label;
        if (_slideshowToggle.Content is Control { Tag: string shown } && shown == signature) return;
        Border icon = (Border)CommandBindings.Icon("gallery.slideshow-toggle", _compactToolbar ? 16 : 14, _slideshow.IsRunning ? "running" : "stopped");
        icon.Bind(Border.BackgroundProperty, icon.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
        _slideshowToggle.Classes.Set("command-icon", true);
        if (_compactToolbar) { icon.Tag = signature; _slideshowToggle.Content = icon; return; }
        // A fitted label like the toolbar actions': the panel drops the words before the pager leaves the toolbar's centre.
        _slideshowToggle.Content = new GalleryToolbarActionContent(icon, label) { Tag = signature };
    }

    private static void SetToggleLabel(ToggleButton button, string label)
    {
        SetButtonLabel(button, label);
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }

    private static AccessibleNumberInput GalleryMenuNumber(string name, int minimum, int maximum, int increment = 1)
    {
        AccessibleNumberInput input = new()
        {
            Name = name, Minimum = minimum, Maximum = maximum, Increment = increment, FormatString = "0",
            ParsingNumberStyle = System.Globalization.NumberStyles.Integer, ClipValueToMinMax = true, IsVisible = false, MinWidth = 120
        };
        // The menu reserves plain Up/Down for navigation. Alt+Up/Down still step the number there.
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            int step = (e.KeyModifiers, e.Key) switch
            {
                (Avalonia.Input.KeyModifiers.Alt, Avalonia.Input.Key.Up) => increment,
                (Avalonia.Input.KeyModifiers.Alt, Avalonia.Input.Key.Down) => -increment,
                (Avalonia.Input.KeyModifiers.None, Avalonia.Input.Key.PageUp) => increment * 10,
                (Avalonia.Input.KeyModifiers.None, Avalonia.Input.Key.PageDown) => -increment * 10,
                _ => 0
            };
            if (step == 0) return;
            decimal current = input.Value ?? (decimal)input.Minimum;
            input.Value = Math.Clamp(current + step, (decimal)input.Minimum, (decimal)input.Maximum);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        return input;
    }

    /// <summary>The rule a running slideshow applies to videos now: the chosen one, or "play once" while the
    /// operating system or the Animations setting asks for reduced motion (no automatic repetition then).</summary>
    internal SlideshowVideoRule EffectiveSlideshowVideoRule => Motion.MotionPolicy.Reduced ? SlideshowVideoRule.PlayOnce : _playbackPreferences.VideoRule;

    private void ApplySlideshowVideoRule() => _slideshow?.SetVideoRule(EffectiveSlideshowVideoRule,
        TimeSpan.FromSeconds(_playbackPreferences.VideoSeconds), _playbackPreferences.VideoRepeats);

    // The player repeats a video by itself only outside a running slideshow; inside, the slideshow's video rule decides
    // (two loops must never compete). An explicit Repeat intent can hand the current video back to the player
    // and stop slideshow navigation without issuing a native pause.
    private void ApplyEffectiveVideoLoop()
    {
        if (_video == null || _slideshow == null) return;
        bool slideshowOwns = _slideshow.IsRunning;
        _video.SetRepeatOwnedBySlideshow(slideshowOwns, GalleryPlaybackCatalog.Get("viewer.playback.repeatInSlideshow"));
        _video.SetLoopEnabled(_playbackPreferences.VideoRepeat && !slideshowOwns);
        _video.SetKeepSpeed(_playbackPreferences.KeepVideoSpeed);
    }

    private void SetNumber(AccessibleNumberInput input, int value, bool visible, string name, string? help = null)
    {
        if (input.Value != value) input.Value = value;
        input.IsVisible = visible;
        AutomationProperties.SetName(input, name);
        string tip = help == null ? name : name + " · " + help;
        AutomationProperties.SetHelpText(input, tip);
        ToolTip.SetTip(input, tip);
    }

    private void RefreshSlideshowNumbers()
    {
        bool slideshow = _playbackPreferences.Mode == GalleryPlaybackMode.Slideshow;
        string numberHelp = Texts.T("viewer.playback.numberHelp", PlatformKeyNames.Alt());
        SetNumber(_slideshowSeconds, _playbackPreferences.ImageSeconds, slideshow, Texts.T("gallery.slideshow.secondsLabel"), numberHelp);
        _modeSetting.IsVisible = ReferenceEquals(_playbackMode.Parent, _modeSetting);
        _secondsSetting.IsVisible = slideshow && ReferenceEquals(_slideshowSeconds.Parent, _secondsSetting);
        string[] rules =
        {
            GalleryPlaybackCatalog.Get("viewer.playback.videoRule.once"), GalleryPlaybackCatalog.Get("viewer.playback.videoRule.atLeast"),
            GalleryPlaybackCatalog.Get("viewer.playback.videoRule.repeat")
        };
        bool wasUpdating = _updatingPlaybackControls;
        _updatingPlaybackControls = true;
        try
        {
            if (_videoRule.ItemsSource is not string[] current || !current.SequenceEqual(rules, StringComparer.Ordinal)) _videoRule.ItemsSource = rules;
            if (_videoRule.SelectedIndex != (int)_playbackPreferences.VideoRule) _videoRule.SelectedIndex = (int)_playbackPreferences.VideoRule;
        }
        finally { _updatingPlaybackControls = wasUpdating; }
        _videoRule.IsVisible = _videoRuleSetting.IsVisible = slideshow;
        string ruleName = GalleryPlaybackCatalog.Get("viewer.playback.videoRule");
        AutomationProperties.SetName(_videoRule, ruleName);
        string ruleHelp = GalleryPlaybackCatalog.Get("viewer.playback.videoRuleHelp");
        AutomationProperties.SetHelpText(_videoRule, ruleHelp);
        ToolTip.SetTip(_videoRule, ruleName + " · " + ruleHelp);
        bool seconds = slideshow && _playbackPreferences.VideoRule == SlideshowVideoRule.LoopAtLeastSeconds;
        bool repeats = slideshow && _playbackPreferences.VideoRule == SlideshowVideoRule.RepeatTimes;
        string secondsName = GalleryPlaybackCatalog.Get("viewer.playback.videoSeconds");
        string repeatsName = GalleryPlaybackCatalog.Get("viewer.playback.videoRepeats");
        SetNumber(_videoSeconds, _playbackPreferences.VideoSeconds, seconds, secondsName, GalleryPlaybackCatalog.Get("viewer.playback.videoSecondsHelp"));
        SetNumber(_videoRepeats, _playbackPreferences.VideoRepeats, repeats, repeatsName, numberHelp);
        _videoSecondsSetting.IsVisible = seconds;
        _videoRepeatsSetting.IsVisible = repeats;
        SetSettingLabel(_videoSecondsCaption, secondsName);
        SetSettingLabel(_videoRepeatsCaption, repeatsName);
        _reducedMotionNote.Text = GalleryPlaybackCatalog.Get("viewer.playback.reducedMotion");
        _reducedMotionNote.IsVisible = slideshow && Motion.MotionPolicy.Reduced && _playbackPreferences.VideoRule != SlideshowVideoRule.PlayOnce;
        _pauseOnFocusLossToggle.IsChecked = _playbackPreferences.PauseOnFocusLoss;
        _pauseOnFocusLossToggle.IsVisible = slideshow;
        string focusName = GalleryPlaybackCatalog.Get("viewer.playback.pauseOnFocusLoss");
        string focusTip = focusName + " · " + GalleryPlaybackCatalog.Get("viewer.playback.pauseOnFocusLossHelp");
        AutomationProperties.SetName(_pauseOnFocusLossToggle, focusName);
        AutomationProperties.SetHelpText(_pauseOnFocusLossToggle, focusTip);
        ToolTip.SetTip(_pauseOnFocusLossToggle, focusTip);
        _videoRepeatToggle.IsChecked = _playbackPreferences.VideoRepeat;
        string repeatTip = CommandBindings.Tooltip("video.loop", GalleryPlaybackCatalog.Get("viewer.playback.repeatHelp"),
            GalleryPlaybackCatalog.Get("viewer.playback.repeat"));
        ToolTip.SetTip(_videoRepeatToggle, repeatTip);
        AutomationProperties.SetName(_videoRepeatToggle, GalleryPlaybackCatalog.Get("viewer.playback.repeat"));
        AutomationProperties.SetHelpText(_videoRepeatToggle, repeatTip);
    }


    // The transport's loop button: the same "Repeat video" preference as the menu row; the playback mode stays as it is.
    // Enabling it is an explicit takeover of the current video, not a native pause command.
    private void OnVideoLoopChanged(bool enabled)
    {
        if (enabled) ReleaseSlideshowForVideoRepeat();
        ChangePlaybackPreferences(_playbackPreferences with { VideoRepeat = enabled });
    }

    private void ReleaseSlideshowForVideoRepeat()
    {
        if (_slideshow.IsRunning && _entry?.Kind == SavedMediaKind.Video)
            PauseSlideshow(pauseVideo: false);
    }

    // The slideshow's video rule asks for another pass of the same video: replay it from the start (silently, as the
    // slideshow's own playback). Selection and generation stay; a newer selection has already rebound these signals.
    private void RequestSlideshowReplay()
    {
        if (_video == null || _entry?.Kind != SavedMediaKind.Video || _navigationPending || _videoReadyRequest != _request) return;
        _ = _video.PlayForSlideshowAsync();
    }

    private void BeginSlideshowMedia(GalleryEntry entry)
    {
        UnbindVideoPlaybackSignals();
        _navigationPending = false; _mediaFailed = false; _selectionVideoPaused = false;
        _imageReadyRequest = _videoReadyRequest = -1;
        ScheduleQueuedBrowse(); // Browse wheel turns of the navigation just landed
        ApplySlideshowVideoRule(); // The reduced-motion answer may have changed since the last medium.
        if (_playbackPreferences.Order == GallerySlideshowOrder.Shuffle) _slideshowShuffle.Show(entry);
        _slideshow.BeginMedia(++_slideshowGeneration, entry.Kind == SavedMediaKind.Video, SlideshowStep() != 0);
        // Readiness may arrive before the next interaction tick while a panel is open.
        // Start held so no hidden/loading interval is charged to the next image.
        _slideshow.SetAdvanceHeld(_slideshowGeneration, true);
        if (entry.Kind == SavedMediaKind.Other) StopSlideshow();
        RefreshPlaybackControls();
    }

    private void MarkVisibleImageReady()
    {
        if (_imageReadyRequest == _request || _info == null || _image.Source == null || !ShownInWindow(_image)
            || _entry?.Kind == SavedMediaKind.Video || _navigationPending || _sessionCancellation.IsCancellationRequested) return;
        _imageReadyRequest = _request;
        _slideshow.ImageReady(_slideshowGeneration);
        RefreshPlaybackControls();
    }

    private void UpdateSlideshowAvailability()
    {
        if (_slideshow == null || _navigationPending || _entry == null) return;
        // Availability changes do not re-arm an ended medium or restart its image clock.
        _slideshow.UpdateHasNext(_slideshowGeneration, SlideshowStep() != 0);
    }

    private void BindVideoPlaybackSignals(int request)
    {
        if (_video == null) return;
        UnbindVideoPlaybackSignals();
        long generation = _slideshowGeneration;
        bool Current() => request == _request && generation == _slideshowGeneration;
        _videoEndedHandler = () =>
        {
            if (!Current() || _entry?.Kind != SavedMediaKind.Video || _navigationPending) return;
            ObserveSlideshowWindow();
            _slideshow.SetAdvanceHeld(generation, IsSlideshowAdvanceBlocked);
            _slideshow.VideoEnded(generation);
            RefreshPlaybackControls();
        };
        _videoPlaybackHandler = playing =>
        {
            if (!Current() || _playbackPreferences.Mode != GalleryPlaybackMode.Slideshow) return;
            if (playing)
            {
                _selectionVideoPaused = false;
                if (CanRunSlideshow && !_navigationPending && !_slideshow.IsRunning) StartSlideshowNavigation();
            }
            else PauseSlideshow(pauseVideo: false);
            RefreshPlaybackControls();
        };
        _videoSeekHandler = () =>
        {
            if (!Current()) return;
            _slideshow.SeekStarted(generation);
            HoldSlideshowAdvance();
            RefreshPlaybackControls();
        };
        _videoFailedHandler = () =>
        {
            if (!Current()) return;
            _mediaFailed = true;
            StopSlideshow();
        };
        _video.PlaybackEnded += _videoEndedHandler;
        _video.UserPlaybackRequested += _videoPlaybackHandler;
        _video.SeekInteractionStarted += _videoSeekHandler;
        _video.PlaybackFailed += _videoFailedHandler;
        _videoNoticeHandler = message =>
        {
            if (Current()) ReportDiagnostic("video", message, mediaUnavailable: true);
        };
        _video.DiagnosticNotice += _videoNoticeHandler;
    }

    private void UnbindVideoPlaybackSignals()
    {
        if (_video == null) return;
        if (_videoEndedHandler != null) _video.PlaybackEnded -= _videoEndedHandler;
        if (_videoPlaybackHandler != null) _video.UserPlaybackRequested -= _videoPlaybackHandler;
        if (_videoSeekHandler != null) _video.SeekInteractionStarted -= _videoSeekHandler;
        if (_videoFailedHandler != null) _video.PlaybackFailed -= _videoFailedHandler;
        if (_videoNoticeHandler != null) _video.DiagnosticNotice -= _videoNoticeHandler;
        _videoEndedHandler = _videoSeekHandler = _videoFailedHandler = null; _videoNoticeHandler = null; _videoPlaybackHandler = null;
    }

    private void StartSlideshowNavigation()
    {
        _selectionVideoPaused = false;
        if (_playbackPreferences.Order == GallerySlideshowOrder.Shuffle && (!_slideshowStarted || _slideshow.IsTerminal))
            RestartSlideshowOrder();
        _slideshowStarted = true;
        _slideshow.SetAdvanceHeld(_slideshowGeneration, IsSlideshowAdvanceBlocked);
        _slideshow.Start();
        if (_slideshow.IsRunning || _entry == null || _navigationPending) return;
        // A completed/consumed medium may be replayed only by this explicit user
        // request. Re-arm with a new identity, not a duplicate old Ended callback.
        _slideshow.BeginMedia(++_slideshowGeneration, _entry.Kind == SavedMediaKind.Video, SlideshowStep() != 0);
        if (_imageReadyRequest == _request) _slideshow.ImageReady(_slideshowGeneration);
        if (_entry.Kind == SavedMediaKind.Video && _videoReadyRequest == _request) _slideshow.VideoReady(_slideshowGeneration);
        if (_entry.Kind == SavedMediaKind.Video) BindVideoPlaybackSignals(_request);
        _slideshow.SetAdvanceHeld(_slideshowGeneration, IsSlideshowAdvanceBlocked);
        _slideshow.Start();
    }

    private void RequestSlideshowNext()
    {
        int step = SlideshowStep();
        if (!CanRunSlideshow || _navigationPending || step == 0) { StopSlideshow(); return; }
        RequestGalleryMove(step);
    }

    // UI interruption API shared with the overlay partial. These methods never issue a native
    // transport command. IsRunning retains explicit progression intent during temporary holds.
    private bool IsSlideshowAdvanceBlocked => !CanRunSlideshow || _navigationPending || _dragging
        || _pressedPointers.Count != 0 || _lastPointer?.Captured != null
        || _video?.IsSeekInteracting == true || _keyboardInteraction && _infoOverlay.IsKeyboardFocusWithin;

    private void HoldSlideshowAdvance()
    {
        _slideshow?.SetAdvanceHeld(_slideshowGeneration, true);
        UpdateViewerInteractionTimer();
    }

    private void UpdateSlideshowInteraction(bool blocked)
    {
        if (_slideshow == null) return;
        _slideshow.SetAdvanceHeld(_slideshowGeneration, blocked || IsSlideshowAdvanceBlocked);
        _slideshow.Tick();
    }

    private void PauseSlideshow(bool pauseVideo = false)
    {
        if (_slideshow == null) return;
        bool wasRunning = _slideshow.IsRunning;
        _slideshow.Pause();
        if (wasRunning && pauseVideo && _entry?.Kind == SavedMediaKind.Video)
        {
            // The explicit pause may precede ShowAsync admission while the previous input
            // drains. Carry it into this selection's initial policy, not the next selection.
            _selectionVideoPaused = true;
            if (_video != null) _ = _video.PauseAsync();
        }
        if (wasRunning) RefreshPlaybackControls();
    }

    private void StopSlideshow()
    {
        _slideshow?.Stop();
        RefreshPlaybackControls();
    }

    private void UpdateViewerInteractionTimer()
    {
        // A manual, docked gallery needs no periodic whole-window popup/focus scan.
        // Optional idle hiding and a running/pending slideshow own the single timer.
        bool waitingForImage = _playbackPreferences.Mode == GalleryPlaybackMode.Slideshow
            && !_mediaFailed && _entry != null && _entry.Kind != SavedMediaKind.Video
            && _entry.Kind != SavedMediaKind.Other && _imageReadyRequest != _request;
        bool hiding = OverlayControlsEffective && _playbackPreferences.AutoHideControls
            && !_overlayHidden && !IsPictureOnlySlideshow && !WorkHoldsFooter && _interactionAvailable && IsGalleryWindowActive;
        bool needed = !_viewerInteractionStopped && _scaleOwner != null && _slideshow != null && (hiding || CornerRevealTimed || _slideshow.IsRunning || waitingForImage || _hoverContextOpen || _filmstripPeek);
        if (needed && !_interactionTimer.IsEnabled) _interactionTimer.Start();
        else if (!needed && _interactionTimer.IsEnabled) _interactionTimer.Stop();
    }

    private void StopViewerInteraction()
    {
        _viewerInteractionStopped = true;
        ClearSpread();
        _gif?.SetActive(false);
        _interactionTimer.Stop();
        PauseSlideshow();
        StopSlideshow();
        _pressedPointers.Clear();
        _lastPointer = null;
        _lastIndicatorMotion = null;
        _lastPointerScreen = null; _controlsHot = _postHot = _pointerInControls = _pointerInPost = false;
        if (_hoverContextOpen) SetContextOpen(false, notify: false, hover: true);
        _revealPointerId = null; _swallowRevealTap = false;
        RevealOverlayControls();
    }
}
