using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

internal enum MediaStageSlot { Favorite, Rating, ColorLabel, Rate, Post, CopyLink, OpenSource, Occurrences, More, Enlarge, View, Save }

/// <summary>The fixed-height media action row shared by the docked stages.</summary>
internal sealed class MediaStageBar : Panel
{
    internal const double Height40 = DockStageMetrics.BandHeight;
    internal bool CompactDock { get; set; }
    internal double BandHeight => CompactDock ? DockStageMetrics.CompactBandHeight : Height40;
    internal const double Control = WorkspaceMetrics.InputHeight;
    internal const double Inset = WorkspaceMetrics.Space4;
    internal const double GroupGap = WorkspaceMetrics.Space12;
    private const int NavigationParts = 4;
    private static readonly MediaStageSlot[] Order = Enum.GetValues<MediaStageSlot>();
    private static readonly MediaStageSlot[] OverflowOrder =
        [MediaStageSlot.CopyLink, MediaStageSlot.OpenSource, MediaStageSlot.Occurrences, MediaStageSlot.ColorLabel, MediaStageSlot.Enlarge, MediaStageSlot.Rate, MediaStageSlot.Post];

    private readonly Dictionary<MediaStageSlot, Control> _slots = new();
    private readonly HashSet<MediaStageSlot> _overflow = new();
    private readonly string _part;
    private readonly bool _localDecisions;
    private Grid? _ratingGroup;
    private ToggleButton[] _stars = [];
    private Func<int?, Task>? _writeRating;
    private int? _rating, _hoverRating;
    private object? _ratingTarget;
    private readonly TextBox _number;
    private Func<int, bool>? _jump;
    private int _index, _count;
    private object? _positionTarget;
    private bool _positionExposed = true;
    private string? _positionDescription;
    private double _lastPositionWidth;
    private const double TagActionWidth = 48;
    internal bool FocusLabel { get; set; }
    internal bool KeepFullPosition { get; init; }
    private Button? _colorButton;
    private MediaInfoSections? _details;
    private Action? _toggleDetails;
    private Func<bool>? _canConfigureAutomaticSections;
    private Ellipse? _labelDot;
    private Ellipse? _compactLabelDot;
    private IDisposable? _labelDotStrokeBinding, _compactLabelDotStrokeBinding;
    private bool _overlayInk;
    private TextBlock? _tagCount;
    internal bool DistributeActions { get; init; }
    internal MediaColorLabelEditor? DirectColorEditor { get; private set; }

    internal void UseDirectColorEditor()
    {
        if (DirectColorEditor != null) return;
        var editor = DirectColorEditor = new MediaColorLabelEditor(_part + "ColorButton");
        Attach(MediaStageSlot.ColorLabel, editor);
        editor.UseDotOnly();
        editor.Configure(null, false, null, null);
        _colorButton = editor;
        if (_tagCount == null && RateAndTag is { } tags) AddTagIndicator(tags);
    }

    internal void AttachDetails(MediaInfoSections sections, Action? toggle = null, Func<bool>? canConfigureAutomatic = null)
    {
        _details = sections;
        _toggleDetails = toggle ?? sections.ToggleInfo;
        _canConfigureAutomaticSections = canConfigureAutomatic;
        if (RateAndTag is { } tags) AddTagIndicator(tags);
    }

    private void AddTagIndicator(Button button)
    {
        _labelDot = new Ellipse
        {
            Name = _part + "ColorLabel", Width = 11, Height = 11, StrokeThickness = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (DirectColorEditor == null)
        {
            _colorButton = Action(_part + "ColorButton", "tag", null, () =>
            {
                if (button.IsEffectivelyEnabled && button.IsEffectivelyVisible)
                {
                    FocusLabel = true;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            });
            _colorButton.Content = _labelDot;
            _colorButton.Bind(IsEnabledProperty, button.GetObservable(IsEnabledProperty));
            _colorButton.Bind(IsVisibleProperty, button.GetObservable(IsVisibleProperty));
            Attach(MediaStageSlot.ColorLabel, _colorButton);
        }
        button.AddHandler(PointerPressedEvent, (_, _) => FocusLabel = false, RoutingStrategies.Tunnel);
        button.AddHandler(KeyDownEvent, (_, _) => FocusLabel = false, RoutingStrategies.Tunnel);
        _tagCount = new TextBlock
        {
            Name = _part + "TagCount", [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Caption.Size"), MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0)
        };
        _compactLabelDot = new Ellipse
        {
            Name = _part + "CompactColorLabel", Width = 8, Height = 8, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        ApplyLabelDotOverlayInk();
        var icon = new Grid
        {
            Width = 24, Height = 24, Children = { CommandBindings.NamedIcon("tag"), _compactLabelDot }
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Height = 24, IsHitTestVisible = false,
            Children = { icon, _tagCount }
        };
        MenuIcons.Record(content, "tag");
        button.Width = TagActionWidth;
        button.Content = content;
        PresentTags(null, null);
    }

    internal void PresentTags(int? count, string? color)
    {
        if (_labelDot == null || _tagCount == null || RateAndTag is not { } button) return;
        _labelDot.Fill = _compactLabelDot!.Fill = color == null ? Brushes.Transparent : MediaLabelText.Brush(this, color);
        _labelDot.StrokeThickness = _compactLabelDot.StrokeThickness = color == null ? 1 : 0;
        _tagCount.Text = count is > 0 ? count.Value.ToString(Texts.Culture) : null;
        string caption = color == null ? Texts.T("media.label.none") : MediaLabelText.Name(color);

        string label = Texts.T("media.rating.accessibleValue", Texts.T("media.filter.label"), caption);
        if (DirectColorEditor == null)
        {
            AutomationProperties.SetName(_colorButton!, label);
            ToolTip.SetTip(_colorButton!, label);
        }
        string? help = count.HasValue ? Texts.T("media.sections.tags") + " · " + count.Value.ToString("N0", Texts.Culture) : null;
        help = help == null ? label : help + " · " + label;
        AutomationProperties.SetItemStatus(button, help ?? string.Empty);
    }

    internal Button Previous { get; }
    internal Button Next { get; }
    internal InlineLinkText Position { get; } = new()
    {
        MaxLines = 1, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Classes = { "media-post-small", "tnum", "media-stage-position" }
    };
    internal Action<int>? Step { get; set; }
    internal bool NavigationOnly { get; init; }
    private bool _compactNavigation;
    private bool _compactActions;
    private double NavigationButtonWidth => _compactNavigation || _compactActions ? WorkspaceMetrics.Space24 : Control;
    private double MinimumPositionWidth => _compactNavigation && _details == null && !KeepFullPosition
        ? 42 : DockStageMetrics.PositionWidth;
    internal bool CompactNavigation
    {
        set
        {
            if (_compactNavigation == value) return;
            _compactNavigation = value;
            Previous.Width = Next.Width = NavigationButtonWidth;
            Position.MinWidth = MinimumPositionWidth;
            InvalidateMeasure();
        }
    }

    internal MediaStageBar(string name, string? partPrefix = null, bool localDecisions = true)
    {
        Name = name;
        _part = partPrefix ?? name;
        // The Booru caller currently uses the legacy constructor. Its stage represents provider posts.
        _localDecisions = localDecisions && name != "BooruMediaStageBar";
        Classes.Add("media-stage-bar");
        Height = Height40;
        ClipToBounds = true;
        Previous = NavButton(_part + "Previous", "chevron-left", -1);
        Next = NavButton(_part + "Next", "chevron-right", 1);
        Position.Name = _part + "Position";
        _number = new TextBox
        {
            Name = _part + "GoToNumber", Classes = { "nav-stepper-field", "tnum", "media-stage-goto" }, TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch, MinWidth = 0, MinHeight = 0, Padding = new Thickness(2, 0),
            MaxLength = int.MaxValue.ToString(CultureInfo.InvariantCulture).Length, IsVisible = false
        };
        AutomationProperties.SetAutomationId(_number, _number.Name);
        _number.LostFocus += (_, _) => EndPositionEdit();
        _number.TextChanging += (_, _) => SetPositionError(null);
        _number.AddHandler(KeyDownEvent, (_, e) => RoutePositionKey(e), RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => { EndPositionEdit(); _resumeTags = false; };
        AutomationProperties.SetAutomationId(this, name);
        AutomationProperties.SetAutomationId(Position, Position.Name);
        Children.AddRange([Previous, Position, _number, Next]);
        Classes.CollectionChanged += (_, _) => SyncOverlayInk();
        ActualThemeVariantChanged += (_, _) => { if (_overlayInk) DrawRating(force: true); };
        ThemeRuntime.FollowApplied(this, () => { if (_overlayInk) DrawRating(force: true); });
        SetPosition(0, 0, null);
    }

    private void SyncOverlayInk()
    {
        bool overlay = Classes.Contains("dock-controls-overlay");
        if (_overlayInk == overlay) return;
        _overlayInk = overlay;
        if (Favorite is ArchiveFavoriteButton favorite) favorite.UseOverlayTint = overlay;
        if (this[MediaStageSlot.ColorLabel] is MediaColorLabelEditor colorEditor) colorEditor.SetOverlayInk(overlay);
        ApplyLabelDotOverlayInk();
        DrawRating(force: true);
    }

    private void ApplyLabelDotOverlayInk()
    {
        string key = _overlayInk ? "Workspace.OnMediaOverlayScrim" : "Workspace.Line.Strong";
        _labelDotStrokeBinding?.Dispose();
        _labelDotStrokeBinding = _labelDot?.Bind(Ellipse.StrokeProperty, _labelDot.GetResourceObservable(key));
        _compactLabelDotStrokeBinding?.Dispose();
        _compactLabelDotStrokeBinding = _compactLabelDot?.Bind(Ellipse.StrokeProperty, _compactLabelDot.GetResourceObservable(key));
    }

    private bool _resumeTags;
    internal bool TagEditorOpen { get; private set; }

    internal void SetTagEditorOpen(bool open)
    {
        TagEditorOpen = open;
        (Parent as MediaStageLayout)?.UpdateOverlay();
    }

    internal void OnTargetReady()
    {
        if (!_resumeTags) return;
        _resumeTags = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (QuickTagPopover.Current == null && IsEffectivelyVisible && this.IsAttachedToVisualTree()
                && RateAndTag is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } tags)
                tags.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private Button NavButton(string name, string icon, int delta)
    {
        Button button = new()
        {
            Name = name, Classes = { "ghost", "icon-only", "dock-stage-button", "dock-stage-navigation", WorkspaceIcons.SquareClass },
            Content = CommandBindings.NamedIcon(icon)
        };
        DockStageMetrics.SizeAction(button);
        AutomationProperties.SetAutomationId(button, name);
        button.Click += (_, _) =>
        {
            if (_details != null && QuickTagPopover.Current is { } popup && this.IsVisualAncestorOf(popup.Anchor))
            {
                // A step changes the write target. Retire the old session before changing selection.
                popup.Close(QuickTagPopoverCloseReason.Replaced);
                _resumeTags = true;
            }
            Step?.Invoke(delta);
        };
        return button;
    }

    /// <summary>Puts a control into its slot (or empties the slot with null). The control gets the stage size and style.</summary>
    internal void Attach(MediaStageSlot slot, Control? control)
    {
        if (!_localDecisions && slot is (MediaStageSlot.Favorite or MediaStageSlot.Rating)) return;
        if (_slots.TryGetValue(slot, out Control? old))
        {
            if (ReferenceEquals(old, control)) return;
            Children.Remove(old);
            _slots.Remove(slot);
            _overflow.Remove(slot);
            old.Opacity = 1;
            old.IsHitTestVisible = true;
            if (old is Button oldButton) oldButton.IsTabStop = true;
            if (old is ArchiveFavoriteButton oldFavorite) oldFavorite.UseOverlayTint = false;
            if (old is MediaColorLabelEditor oldColor) oldColor.SetOverlayInk(false);
        }
        if (control == null) { InvalidateMeasure(); return; }
        (control.Parent as Panel)?.Children.Remove(control);
        if (control is Button button)
        {
            DockStageMetrics.SizeAction(button);
            button.Classes.Remove("media-header-action");
            button.Classes.Remove("panel-action");
            if (!button.Classes.Contains("ghost")) button.Classes.Add("ghost");
            if (!button.Classes.Contains("dock-stage-button")) button.Classes.Add("dock-stage-button");
            if (slot is MediaStageSlot.View or MediaStageSlot.Save)
            {
                button.Width = double.NaN;
                button.MinWidth = DockStageMetrics.StagePrimaryActionMinimumWidth;
                button.Padding = new Thickness(WorkspaceMetrics.Space8, 0);
                button.Classes.Remove("icon-only");
                button.Classes.Remove(WorkspaceIcons.SquareClass);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (slot == MediaStageSlot.Save)
                {
                    button.Classes.Remove("ghost");
                    button.Classes.Add("primary");
                }
            }
            else if (button.Content is IconLabel label) label.Label.IsVisible = false;
            if (slot == MediaStageSlot.Rate)
                button.Content = CommandBindings.NamedIcon("tag");
            if (slot == MediaStageSlot.Enlarge && _details != null && button.Content is not IconLabel)
            {
                button.Content = CommandBindings.NamedIcon("maximize-2");
                IconButtons.Record(button, "maximize-2");
            }
        }
        _slots[slot] = control;
        if (control is ArchiveFavoriteButton attachedFavorite) attachedFavorite.UseOverlayTint = _overlayInk;
        if (control is MediaColorLabelEditor attachedColor) attachedColor.SetOverlayInk(_overlayInk);
        if (slot == MediaStageSlot.Rate && _details != null && control is Button tagButton) AddTagIndicator(tagButton);
        Children.Insert(NavigationParts + Order.TakeWhile(candidate => candidate != slot).Count(_slots.ContainsKey), control);
        InvalidateMeasure();
    }

    internal Control? this[MediaStageSlot slot] => _slots.TryGetValue(slot, out Control? control) ? control : null;
    internal Button? RateAndTag => this[MediaStageSlot.Rate] as Button;
    internal ToggleButton? Favorite => this[MediaStageSlot.Favorite] as ToggleButton;
    internal Button? Occurrences => this[MediaStageSlot.Occurrences] as Button;
    internal Button? More => this[MediaStageSlot.More] as Button;
    internal Button? Gallery => this[MediaStageSlot.Enlarge] as Button;

    /// <summary>The slots that are shown, in bar order (contract seam).</summary>
    internal IReadOnlyList<Control> VisibleControls()
    {
        List<Control> shown = [Previous, _number.IsVisible ? _number : Position, Next];
        foreach (MediaStageSlot slot in Order)
            if (_slots.TryGetValue(slot, out Control? control) && control.IsVisible && !_overflow.Contains(slot))
            {
                if (slot == MediaStageSlot.Rating) shown.AddRange(_stars);
                else shown.Add(control);
            }
        return shown;
    }

    // A single attachment has no position to jump to. Arrows can still reach adjacent posts.
    internal void SetAttachmentPosition(int index, int count, object? target, bool canPrevious, bool canNext)
    {
        if (count <= 1) SetPosition(0, 0, null, target, canPrevious, canNext);
        else SetPosition(index, count, Texts.T("reader.sidebar.position", index, count), target, canPrevious, canNext);
    }

    /// <summary>Shows the position and keeps its full text available to assistive technology.</summary>
    internal void SetPosition(int index, int count, string? description, object? target = null,
        bool? canPrevious = null, bool? canNext = null)
    {
        bool known = index > 0 && count > 0;
        if ((_index, _count) != (index, count) || !Equals(_positionTarget, target)) EndPositionEdit();
        (_index, _count, _positionTarget) = (index, count, target);
        _positionDescription = known ? description : null;
        bool enablePrevious = canPrevious ?? (known && index > 1);
        bool enableNext = canNext ?? (known && index < count);
        bool previousFocused = Previous.IsFocused;
        bool nextFocused = Next.IsFocused;
        Previous.IsEnabled = enablePrevious;
        Next.IsEnabled = enableNext;
        if (previousFocused && !enablePrevious) FocusNavigationFallback(Next);
        else if (nextFocused && !enableNext) FocusNavigationFallback(Previous);
        string previous = CommandCatalog.Label("gallery.previous"), next = CommandCatalog.Label("gallery.next");
        ToolTip.SetTip(Previous, previous);
        AutomationProperties.SetName(Previous, previous);
        ToolTip.SetTip(Next, next);
        AutomationProperties.SetName(Next, next);
        PresentPosition();
    }

    private void FocusNavigationFallback(Button sibling)
    {
        NavigationMethod method = WorkspaceFocusInput.Current;
        if (method == NavigationMethod.Unspecified) method = NavigationMethod.Directional;
        if (sibling.IsEffectivelyVisible && sibling.IsEffectivelyEnabled && sibling.Focus(method)) return;
        if (Position.IsTabStop && Position.IsEffectivelyVisible && Position.IsEffectivelyEnabled && Position.Focus(method)) return;
        if (More is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) More.Focus(method);
    }

    internal void SetPositionPending(string description)
    {
        SetPosition(0, 0, null);
        Position.Present(null, "…", description);
        AutomationProperties.SetName(Position, description);
    }

    internal void SetPositionExposed(bool exposed)
    {
        if (_positionExposed == exposed) return;
        if (!exposed) EndPositionEdit();
        _positionExposed = exposed;
        PresentPosition();
    }

    private void PresentPosition()
    {
        bool known = _positionExposed && _index > 0 && _count > 0;
        string text = known ? Texts.Number(_index) + " / " + Texts.Number(_count) : string.Empty;
        if (known && _jump != null)
        {
            string hint = CommandBindings.Tooltip("media.stage.goto", keyContext: CommandCatalog.MediaStageContext);
            Position.Present(new(text, hint, (_index, _count, _positionTarget), (_, _) => BeginPositionEdit()),
                tooltip: _positionDescription == null ? hint : _positionDescription + Environment.NewLine + hint);
        }
        else
            Position.Present(null, text, known ? _positionDescription : null);
        AutomationProperties.SetName(Position, known ? _positionDescription ?? text : null);
        if (_number.IsVisible) Position.IsTabStop = false;
        InvalidateMeasure();
    }

    internal void BindPositionJump(Control stage, Action<int> jump, Func<object?, bool>? accepts = null) =>
        BindPositionJump(stage, number =>
        {
            jump(number);
            return true;
        }, accepts);

    internal void BindPositionJump(Control stage, Func<int, bool> jump, Func<object?, bool>? accepts = null)
    {
        _jump = jump;
        PresentPosition();
        stage.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (accepts?.Invoke(e.Source) != false
                && e.Source is Visual source && (ReferenceEquals(stage, source) || stage.IsVisualAncestorOf(source)))
                RoutePositionKey(e);
        }, RoutingStrategies.Tunnel);
    }

    internal bool RoutePositionKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || _jump == null || !IsEffectivelyVisible) return false;
        if (_number.IsFocused && IsPositionEditor(e.Source) && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Escape)
        {
            if (ItemActivation.IsComposing(_number)) return false;
            e.Handled = true;
            if (e.Key == Key.Escape) EndPositionEdit(restoreFocus: true);
            else if (ParsePosition(_number.Text, _count) is { } target)
            {
                if (_jump(target)) EndPositionEdit(restoreFocus: true);
                else SetPositionError(Texts.T("media.stage.goToUnavailable", target));
            }
            else SetPositionError(Texts.T("media.stage.goToRange", Texts.Number(_count)));
            return true;
        }
        bool matches = !CommandRouter.IsNativeInput(e.Source, e.Key)
            && (e.Source as Visual)?.FindAncestorOfType<Slider>(includeSelf: true) == null
            && CommandRouter.IsRoutingContextActive(this, e.Source)
            && ShortcutService.Current.Matches(e, "media.stage.goto", CommandCatalog.MediaStageContext);
        if (!matches || !BeginPositionEdit()) return false;
        e.Handled = true;
        return true;
    }

    internal static bool IsPositionEditor(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().Any(node => node is TextBox field && field.Classes.Contains("media-stage-goto"));

    internal static int? ParsePosition(string? text, int count) =>
        int.TryParse(text, NumberStyles.Integer, Texts.Culture, out int target) && target >= 1 && target <= count ? target : null;

    private bool BeginPositionEdit()
    {
        if (!Position.IsLink || _jump == null || !IsEffectivelyVisible || !IsEffectivelyEnabled) return false;
        _number.Watermark = CommandCatalog.Label("media.stage.goto");
        AutomationProperties.SetName(_number, _number.Watermark);
        _number.Text = _index.ToString(Texts.Culture);
        _number.IsVisible = true;
        Position.Opacity = 0;
        Position.IsHitTestVisible = Position.IsTabStop = false;
        AutomationProperties.SetAccessibilityView(Position, AccessibilityView.Raw);
        if (!_number.Focus(WorkspaceFocusInput.Current))
        {
            EndPositionEdit();
            return false;
        }
        _number.SelectAll();
        return true;
    }

    private void EndPositionEdit(bool restoreFocus = false)
    {
        if (!_number.IsVisible) return;
        Position.Opacity = 1;
        Position.IsHitTestVisible = true;
        Position.IsTabStop = Position.IsLink;
        AutomationProperties.SetAccessibilityView(Position, AccessibilityView.Content);
        _number.IsVisible = false;
        _number.Text = null;
        SetPositionError(null);
        if (restoreFocus) Position.Focus(NavigationMethod.Tab);
    }

    private void SetPositionError(string? error)
    {
        _number.Classes.Set("workspace-invalid", error != null);
        ToolTip.SetTip(_number, error);
        AutomationProperties.SetHelpText(_number, error);
    }

    internal void EnableRating()
    {
        if (!_localDecisions || _ratingGroup != null) return;
        _ratingGroup = new Grid { ColumnDefinitions = new("*,*,*,*,*") };
        _stars = new ToggleButton[5];
        for (int i = 0; i < _stars.Length; i++)
        {
            int value = i + 1;
            ToggleButton star = new()
            {
                Name = _part + "Rating" + value,
                Classes = { "ghost", "icon-only", "dock-stage-star", WorkspaceIcons.SquareClass }
            };
            DockStageMetrics.SizeAction(star);
            star.Width = double.NaN;
            star.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(star, i);
            AutomationProperties.SetAutomationId(star, star.Name);
            object? pressedTarget = null;
            bool pointerPressed = false;
            star.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(star).Properties.IsLeftButtonPressed) return;
                pointerPressed = true;
                pressedTarget = _ratingTarget;
            }, RoutingStrategies.Tunnel);
            star.AddHandler(InputElement.KeyDownEvent, (_, _) => pointerPressed = false, RoutingStrategies.Tunnel);
            star.Click += (_, _) =>
            {
                bool current = !pointerPressed || Equals(pressedTarget, _ratingTarget);
                pointerPressed = false;
                DrawRating();
                if (current) RequestRating(_rating == value ? null : value);
            };
            TransientHover.Attach(star, over =>
            {
                if (over && _writeRating != null) _hoverRating = value;
                else if (_hoverRating == value) _hoverRating = null;
                DrawRating();
            });
            _stars[i] = star;
            _ratingGroup.Children.Add(star);
        }
        Attach(MediaStageSlot.Rating, _ratingGroup);
        _ratingGroup.KeyDown += (_, e) => { if (!e.Handled && RouteRatingKey(e)) e.Handled = true; };
        PresentRating(null, null);
    }

    private static string RatingCommand(int? value) => value is int stars ? "media.rating.set-" + stars : "media.rating.clear";

    internal void PresentRating(int? value, Func<int?, Task>? write, object? target = null, bool visible = true)
    {
        if (_ratingGroup == null) return;
        _ratingGroup.IsVisible = visible;
        _rating = value;
        if (!Equals(_ratingTarget, target) || write == null) _hoverRating = null;
        _ratingTarget = target;
        _writeRating = write;
        DrawRating();
    }

    private void DrawRating(bool force = false)
    {
        for (int i = 0; i < _stars.Length; i++)
        {
            ToggleButton star = _stars[i];
            int value = i + 1;
            bool filled = value <= (_hoverRating ?? _rating ?? 0);
            if (force || RatingStar.FilledOf(star.Content) != filled) star.Content = RatingStar.Create(filled, overlay: _overlayInk);
            star.IsChecked = _rating == value;
            star.IsEnabled = _writeRating != null;
            AutomationProperties.SetName(star, CommandCatalog.Label(RatingCommand(value)));
            AutomationProperties.SetHelpText(star, _rating == value && _writeRating != null
                ? CommandCatalog.Label(RatingCommand(null)) : null);
            ToolTip.SetTip(star, _writeRating == null ? null : Texts.T("media.stage.ratingHint"));
        }
    }

    internal bool RequestRating(int? value)
    {
        if (_writeRating is not { } write || _ratingGroup is not { IsEffectivelyVisible: true }) return false;
        OpenActions.Start(() => write(value), RatingCommand(value));
        return true;
    }

    internal bool RouteRatingKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return false;
        int focused = Array.FindIndex(_stars, star => star.IsFocused);
        if (focused == -1) return false;
        int target = e.Key switch
        {
            Key.Left => Math.Max(0, focused - 1),
            Key.Right => Math.Min(_stars.Length - 1, focused + 1),
            Key.Home => 0,
            _ => _stars.Length - 1
        };
        if (target != focused) _stars[target].Focus(NavigationMethod.Directional);
        return true;
    }

    internal bool IsOverflowed(MediaStageSlot slot) => _overflow.Contains(slot);
    internal Control ActionAnchor(MediaStageSlot slot, Control fallback) =>
        IsOverflowed(slot) && More is { } menu ? menu : fallback;

    internal List<Control> OverflowItems(Func<bool> current)
    {
        List<Control> items = [];
        foreach (MediaStageSlot slot in OverflowOrder)
        {
            if (!_overflow.Contains(slot) || this[slot] is not Button { IsVisible: true, IsEnabled: true } button) continue;
            string? command = slot switch
            {
                MediaStageSlot.Enlarge => "gallery.open",
                MediaStageSlot.Rate => "media.rating.edit",
                MediaStageSlot.Post => "media.post.toggle",
                _ => null
            };
            string icon = slot switch
            {
                MediaStageSlot.Enlarge => "maximize-2",
                MediaStageSlot.Rate or MediaStageSlot.ColorLabel => "tag",
                MediaStageSlot.Occurrences => "copy",
                MediaStageSlot.OpenSource => "globe",
                MediaStageSlot.CopyLink => "link",
                _ => "message-square"
            };
            string? label = slot == MediaStageSlot.Rate ? Texts.T("media.stage.tagsAndLabel") : AutomationProperties.GetName(button);
            MenuItem item = new()
            {
                Tag = "media.stage.overflow." + (command ?? slot.ToString()),
                Header = label ?? (command == null ? Texts.T("media.occurrences") : CommandCatalog.Label(command)),
                Icon = CommandBindings.NamedIcon(icon),
                InputGesture = command == null ? null : CommandBindings.Gesture(command)
            };
            item.Click += (_, _) =>
            {
                if (!current() || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible || !ReferenceEquals(this[slot], button)) return;
                if (button is MediaColorLabelEditor editor && More is { } anchor)
                    Dispatcher.UIThread.Post(() => { if (current()) editor.Flyout?.ShowAt(anchor); }, DispatcherPriority.Input);
                else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            items.Add(item);
        }
        if (_details != null && (Parent is not MediaStageLayout { SideOnlySections: true, Horizontal: true }))
        {
            bool infoChecked = Parent is MediaStageLayout layout ? layout.InfoChecked : _details.InfoVisible;
            MenuItem info = new()
            {
                Tag = MediaInfoSections.InfoKey, Header = Texts.T(MediaInfoSections.InfoKey),
                ToggleType = MenuItemToggleType.CheckBox, IsChecked = infoChecked,
                Classes = { "menu-choice-icon" },
                Icon = CommandBindings.NamedIcon("info")
            };
            info.Click += (_, _) => { if (current()) _toggleDetails?.Invoke(); };
            items.Add(info);
            if (_canConfigureAutomaticSections?.Invoke() == true) items.Add(_details.AutomaticMenuItem(current));
        }
        return items;
    }

    internal ContextMenu PrependOverflow(ContextMenu menu, Func<bool> current) =>
        PrependMenuItems(menu, OverflowItems(current));

    internal static ContextMenu PrependMenuItems(ContextMenu menu, List<Control> items)
    {
        if (items.Count == 0) return menu;
        items.Add(new Separator());
        if (menu.ItemsSource != null)
            menu.ItemsSource = items.Cast<object>().Concat(menu.Items.Cast<object>()).ToArray();
        else
            for (int i = 0; i < items.Count; i++) menu.Items.Insert(i, items[i]);
        return menu;
    }

    internal void MeasureActions()
    {
        foreach (Control child in Children) child.Measure(new Size(double.PositiveInfinity, Control));
    }

    private int _measuredActions;

    // Measures the actions in slices: after each child, stop once the budget is spent. Returns true while children remain.
    internal bool MeasureActions(TimeSpan budget)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Size available = new(double.PositiveInfinity, Control);
        while (_measuredActions < Children.Count)
        {
            Children[_measuredActions++].Measure(available);
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start) >= budget) break;
        }
        if (_measuredActions < Children.Count) return true;
        _measuredActions = 0;
        return false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_details != null) CompactNavigation = availableSize.Width < (CompactDock ? 480 : 400);
        // Keep the five full star targets and the position. Reclaim padding from square actions first.
        _compactActions = IsOffered(MediaStageSlot.Rating) && availableSize.Width < 400;
        Previous.Width = Next.Width = NavigationButtonWidth;
        foreach (var (slot, control) in _slots)
        {
            if (slot is MediaStageSlot.Favorite or MediaStageSlot.More or MediaStageSlot.Enlarge && control is Button button)
                button.Width = _compactActions ? WorkspaceMetrics.Space24 : Control;
        }
        if (_compactLabelDot != null && _tagCount != null && RateAndTag is { } tags)
        {
            bool compactTags = availableSize.Width < 360;
            _tagCount.IsVisible = !CompactDock && !compactTags;
            tags.Width = CompactDock || compactTags ? (_compactActions ? DockStageMetrics.CompactControl : Control)
                : availableSize.Width < 400 ? 40 : TagActionWidth;
            if (_colorButton != null) _colorButton.Width = DockStageMetrics.CompactControl;
        }
        MeasureActions();
        if (_positionExposed) _lastPositionWidth = Math.Ceiling(Position.DesiredSize.Width);
        double width = NavigationOnly ? 2 * Inset + NavigationWidth + PositionWidth()
            : double.IsFinite(availableSize.Width) ? availableSize.Width : DesiredStageWidth;
        return new Size(Math.Max(0, width), BandHeight);
    }

    internal double DesiredStageWidth => 2 * Inset + NavigationWidth + PositionWidth()
        + Order.Where(IsOffered).Sum(slot => SlotWidth(slot, DockStageMetrics.StarHitWidth))
        + (Order.Any(slot => slot < MediaStageSlot.More && IsOffered(slot)) ? GroupGap : 0);

    private bool IsOffered(MediaStageSlot slot) => this[slot]?.IsVisible == true;
    private double PositionWidth() => Math.Max(MinimumPositionWidth, _lastPositionWidth);
    private double NavigationWidth => 2 * NavigationButtonWidth;
    private double LeftGroupGap(double gap) => Order.Any(slot => slot < MediaStageSlot.More && IsOffered(slot) && !_overflow.Contains(slot)) ? gap : 0;

    private double SlotWidth(MediaStageSlot slot, double starWidth) => slot switch
    {
        MediaStageSlot.Rating => _stars.Length * starWidth,
        MediaStageSlot.Favorite or MediaStageSlot.More or MediaStageSlot.Enlarge when _compactActions => WorkspaceMetrics.Space24,
        MediaStageSlot.ColorLabel => (_colorButton?.Width ?? DockStageMetrics.CompactControl) + WorkspaceMetrics.Space4,
        MediaStageSlot.Rate when _tagCount != null => RateAndTag?.Width ?? TagActionWidth,
        MediaStageSlot.View or MediaStageSlot.Save => Math.Max(DockStageMetrics.StagePrimaryActionMinimumWidth,
            Math.Max(this[MediaStageSlot.View]?.DesiredSize.Width ?? 0, this[MediaStageSlot.Save]?.DesiredSize.Width ?? 0)),
        _ => Control
    };

    protected override Size ArrangeOverride(Size finalSize)
    {
        _overflow.Clear();
        double width = Math.Max(0, finalSize.Width - 2 * Inset);
        double top = (finalSize.Height - Control) / 2;
        double positionWidth = PositionWidth();
        const double starWidth = DockStageMetrics.StarHitWidth;
        if (_details != null)
        {
            if (IsOffered(MediaStageSlot.Occurrences)) _overflow.Add(MediaStageSlot.Occurrences);
            if (finalSize.Width < 360 && IsOffered(MediaStageSlot.ColorLabel)) _overflow.Add(MediaStageSlot.ColorLabel);
            positionWidth = Math.Min(positionWidth, Math.Max(DockStageMetrics.PositionWidth, finalSize.Width - 340));
        }
        double actions = Order.Where(slot => IsOffered(slot) && !_overflow.Contains(slot)).Sum(slot => SlotWidth(slot, starWidth));
        double gap = GroupGap;
        const double minGap = WorkspaceMetrics.Space4;
        if (NavigationWidth + positionWidth + actions + LeftGroupGap(gap) > width) gap = minGap;
        foreach (MediaStageSlot slot in OverflowOrder)
        {
            if (!IsOffered(slot) || _overflow.Contains(slot)) continue;
            bool compactOccurrences = slot == MediaStageSlot.Occurrences && finalSize.Width < DockStageMetrics.StageFullActionsWidth
                && (IsOffered(MediaStageSlot.Rating) && IsOffered(MediaStageSlot.Rate) && IsOffered(MediaStageSlot.Enlarge)
                    || IsOffered(MediaStageSlot.View) && IsOffered(MediaStageSlot.Save));
            if (NavigationWidth + positionWidth + actions + LeftGroupGap(gap) <= width && !compactOccurrences) break;
            _overflow.Add(slot);
            actions -= SlotWidth(slot, starWidth);
        }
        if (_compactLabelDot != null) _compactLabelDot.IsVisible = IsOverflowed(MediaStageSlot.ColorLabel);
        if (KeepFullPosition)
        {
            foreach (MediaStageSlot slot in new[] { MediaStageSlot.Rating, MediaStageSlot.Favorite })
            {
                if (NavigationWidth + positionWidth + actions + LeftGroupGap(gap) <= width) break;
                if (IsOffered(slot) && _overflow.Add(slot)) actions -= SlotWidth(slot, starWidth);
            }
        }
        else positionWidth = Math.Min(positionWidth, Math.Max(0, width - NavigationWidth - actions - LeftGroupGap(gap)));
        double x = Inset;
        Previous.Arrange(new Rect(x, top, NavigationButtonWidth, Control));
        x += NavigationButtonWidth;
        Position.Arrange(new Rect(x, top, positionWidth, Control));
        if (_number.IsVisible) _number.Arrange(new Rect(x, top, positionWidth, Control));
        x += positionWidth;
        Next.Arrange(new Rect(x, top, NavigationButtonWidth, Control));
        x += NavigationButtonWidth + LeftGroupGap(gap);
        double right = finalSize.Width - Inset - Order.Where(slot => slot >= MediaStageSlot.More
            && IsOffered(slot) && !_overflow.Contains(slot)).Sum(slot => SlotWidth(slot, starWidth));
        double whitespace = Math.Max(0, width - NavigationWidth - positionWidth - actions - LeftGroupGap(gap));
        double distributedGap = DistributeActions && whitespace >= WorkspaceMetrics.Space16 ? whitespace / 3 : 0;
        x += distributedGap;
        foreach (MediaStageSlot slot in Order)
        {
            if (this[slot] is not { } control) continue;
            bool shown = IsOffered(slot) && !_overflow.Contains(slot);
            control.Opacity = shown ? 1 : 0;
            control.IsHitTestVisible = shown;
            if (control is Button button) button.IsTabStop = shown;
            if (!shown) { control.Arrange(default); continue; }
            double length = SlotWidth(slot, starWidth);
            if (slot < MediaStageSlot.More)
            {
                if (slot is MediaStageSlot.ColorLabel or MediaStageSlot.Rate) x += distributedGap;
                double inset = slot == MediaStageSlot.ColorLabel ? WorkspaceMetrics.Space4 : 0;
                control.Arrange(new Rect(x + inset, top, length - inset, Control));
                x += length;
            }
            else
            {
                control.Arrange(new Rect(right, top, length, Control));
                right += length;
            }
        }
        return finalSize;
    }

    internal static void LabelTags(Button button, string keyContext)
    {
        string label = Texts.T("media.stage.tagsAndLabel");
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay("media.rating.edit", keyContext);
        AutomationProperties.SetName(button, label);
        string tip = shortcut == null ? label : label + " (" + shortcut + ")";
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
        if (!button.Classes.Contains("dock-stage-button")) return;
        if (MenuIcons.KeyOf(button.Content as Control) != "tag") button.Content = CommandBindings.NamedIcon("tag");
    }

    /// <summary>A plain 32 DIP stage action with an icon and its command label.</summary>
    internal static Button Action(string name, string icon, string? labelId, Action click)
    {
        Button button = new() { Name = name, Classes = { "ghost", "icon-only", "dock-stage-button", WorkspaceIcons.SquareClass },
            Content = CommandBindings.NamedIcon(icon) };
        DockStageMetrics.SizeAction(button);
        AutomationProperties.SetAutomationId(button, name);
        if (labelId != null)
        {
            ToolTip.SetTip(button, CommandCatalog.Label(labelId));
            AutomationProperties.SetName(button, CommandCatalog.Label(labelId));
        }
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The "…" slot: opens the stage's media menu, the same menu as a right click on the picture.</summary>
    internal static Button MoreButton(string name, Func<Control, ContextMenu?> build)
    {
        Button more = Action(name, "more-horizontal", null, () => { });
        void Localize()
        {
            string label = Texts.T("media.stage.moreActions");
            ToolTip.SetTip(more, label);
            AutomationProperties.SetName(more, label);
        }
        Localize();
        CommandBindings.ObservePresentation(more, Localize);
        more.Click += (_, e) =>
        {
            e.Handled = true;
            if (more.ContextMenu is { IsOpen: true } open) { open.Close(); return; }
            if (build(more) is not { } menu) return;
            menu.Placement = PlacementMode.TopEdgeAlignedRight;
            more.ContextMenu = menu;
            menu.Open(more);
        };
        return more;
    }
}
