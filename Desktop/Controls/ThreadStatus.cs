using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The status in both headers. The passive states expose text, while a live watch has a menu button.</summary>
internal sealed class ThreadStatus : Grid
{
    private readonly Button _button = new() { Classes = { "thread-status" }, IsVisible = false };
    private readonly Border _passive = new() { Classes = { "thread-status-passive" }, IsVisible = false };
    private readonly Grid _face = new() { Classes = { "thread-status-face" }, ColumnDefinitions = new("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _symbolSlot = new() { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new()
    {
        Classes = { "thread-status-label", "tnum" }, TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly IconGlyph _chevron = new() { Role = WorkspaceIcons.ChevronDown, SlotSize = 12, Classes = { "thread-status-chevron" } };
    private readonly TextBlock _announcement = new() { Width = 0, Height = 0, Opacity = 0, IsHitTestVisible = false };
    private readonly TextBlock _separator = new() { Text = "·", Classes = { "thread-status-separator" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ThreadStatusProgress _progress = new();
    private object? _target;
    private ThreadStatusPresentation? _presentation;
    private bool _compact;
    private bool _countOnly;
    private bool _separated;
    private bool _watchingDotOnly;

    public ThreadStatus()
    {
        IsVisible = false;
        ColumnDefinitions = new("Auto,*");
        Grid.SetColumn(_button, 1);
        Grid.SetColumn(_passive, 1);
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(_chevron, 2);
        _face.Children.Add(_symbolSlot);
        _face.Children.Add(_label);
        _face.Children.Add(_chevron);
        Children.Add(_separator);
        Children.Add(_button);
        Children.Add(_passive);
        Children.Add(_announcement);
        AutomationProperties.SetAccessibilityView(_separator, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_face, AccessibilityView.Raw);
        AutomationProperties.SetLiveSetting(_announcement, AutomationLiveSetting.Polite);
        _separator.IsVisible = false;
        PopupToggle.Prepare(_button);
        _button.Focusable = true;
        _button.Click += (_, _) => OpenMenu();
        List<Visual> ancestors = new();
        AttachedToVisualTree += (_, _) =>
        {
            foreach (Visual ancestor in this.GetSelfAndVisualAncestors())
            {
                ancestors.Add(ancestor);
                ancestor.PropertyChanged += VisibilityChanged;
            }
            UpdateCheckingAnimation();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            foreach (Visual ancestor in ancestors) ancestor.PropertyChanged -= VisibilityChanged;
            ancestors.Clear();
            if (_symbolSlot.Children.FirstOrDefault() is IconGlyph glyph) glyph.Classes.Remove("checking");
            CloseMenu();
        };
        void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != IsVisibleProperty) return;
            UpdateCheckingAnimation();
            if (!IsEffectivelyVisible) CloseMenu();
        }
        _button.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Down || e.KeyModifiers != KeyModifiers.Alt || ShortcutService.IsCapturing) return;
            e.Handled = true;
            OpenMenu();
        }, RoutingStrategies.Tunnel);
    }

    internal Func<ContextMenu?>? CreateMenu { get; set; }
    internal Action? BeforeOpenMenu { get; set; }
    internal Button MenuButton => _button;
    internal ThreadStatusPresentation? Presentation => _presentation;
    internal string? Label => _label.Text;
    internal TextBlock LabelControl => _label;
    internal bool CloseMenu() => PopupToggle.Close(_button);

    internal void Present(object? target, ThreadStatusPresentation? status, bool announce = true)
    {
        bool newTarget = !Equals(_target, target);
        if (!newTarget && Equals(_presentation, status)) return;
        if (newTarget || _presentation?.Kind != status?.Kind
            || status?.Kind == ThreadStatusKind.Paused && _presentation?.NoteLine1 != status.NoteLine1) CloseMenu();
        bool announceProblem = announce && IsEffectivelyVisible && this.IsAttachedToVisualTree()
            && !newTarget && status?.IsProblem == true && _presentation?.Kind != status.Kind;
        string? previousIcon = _presentation?.Icon;
        _target = target;
        _presentation = status;
        IsVisible = status != null;
        if (status == null) return;

        bool clickable = status.Tone != ThreadStatusTone.Passive;
        if (clickable != _button.IsVisible || _face.Parent == null)
        {
            _button.Content = null;
            _passive.Child = null;
            if (clickable) _button.Content = _face;
            else _passive.Child = _face;
            _button.IsVisible = clickable;
            _passive.IsVisible = !clickable;
            _chevron.IsVisible = clickable;
        }

        SetTone(_button, status.Tone);
        _label.Classes.Set("paused", status.Kind == ThreadStatusKind.Paused);
        if (previousIcon != status.Icon)
        {
            _symbolSlot.Children.Clear();
            _symbolSlot.Children.Add(status.Icon == ThreadStatusPresenter.ProgressRing ? _progress : Symbol(status.Icon));
            UpdateCheckingAnimation();
        }
        if (status.Icon == ThreadStatusPresenter.ProgressRing) _progress.Value = status.Progress;
        UpdateLabel();
        UpdateWatchingPresentation();
        Control surface = clickable ? _button : _passive;
        if (!_watchingDotOnly && !Equals(ToolTip.GetTip(surface), status.Tip)) ToolTip.SetTip(surface, status.Tip);
        AccessibilityView view = clickable ? AccessibilityView.Raw : AccessibilityView.Content;
        AutomationProperties.SetAccessibilityView(_face, view);
        AutomationProperties.SetAccessibilityView(_label, view);
        if (clickable)
        {
            string name = status.AutomationName;
            if (AutomationProperties.GetName(_button) != name) AutomationProperties.SetName(_button, name);
        }
        Control accessible = clickable ? _button : _label;
        if (AutomationProperties.GetHelpText(accessible) != status.Tip)
            AutomationProperties.SetHelpText(accessible, status.Tip ?? string.Empty);
        if (announceProblem) _announcement.Text = status.AutomationName;
        else if (!string.IsNullOrEmpty(_announcement.Text) && (newTarget || status.IsProblem == false))
            _announcement.Text = string.Empty;
    }

    internal void Fit(bool compact, bool countOnly, bool separated)
    {
        if (_compact != compact || _countOnly != countOnly)
        {
            _compact = compact;
            _countOnly = countOnly;
            UpdateLabel();
        }
        if (_separated == separated) return;
        _separated = separated;
        _separator.IsVisible = separated;
    }

    internal double HiddenWatchingWidth
    {
        get
        {
            if (!_watchingDotOnly || _presentation is not { Kind: ThreadStatusKind.Watching } status) return 0;
            var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            using var layout = new TextLayout(status.Label, typeface, _label.FontSize, foreground: null);
            return Math.Ceiling(layout.Width) + 12 + WorkspaceMetrics.Space8;
        }
    }

    internal bool SetWatchingDotOnly(bool compact)
    {
        bool enabled = compact && _presentation?.Kind == ThreadStatusKind.Watching;
        if (enabled == _watchingDotOnly) return false;
        _watchingDotOnly = enabled;
        UpdateWatchingPresentation();
        return true;
    }

    private void UpdateWatchingPresentation()
    {
        bool dot = _watchingDotOnly && _presentation?.Kind == ThreadStatusKind.Watching;
        _label.IsVisible = !dot;
        _chevron.IsVisible = _button.IsVisible && !dot;
        if (_presentation is { } status)
            ToolTip.SetTip(_button, dot ? status.Label + " · " + status.Tip : status.Tip);
    }

    private void UpdateCheckingAnimation()
    {
        if (_symbolSlot.Children.FirstOrDefault() is IconGlyph glyph)
            glyph.Classes.Set("checking", IsEffectivelyVisible && _presentation?.Icon == WorkspaceIcons.Refresh);
    }

    private void UpdateLabel()
    {
        if (_presentation is not { } status) return;
        string text = (_countOnly ? status.CountLabel : null) ?? (_compact ? status.CompactLabel : null) ?? status.Label;
        if (_label.Text != text) _label.Text = text;
    }

    private void OpenMenu()
    {
        if (PopupToggle.ConsumeActivation(_button) || CreateMenu?.Invoke() is not { } menu) return;
        BeforeOpenMenu?.Invoke();
        _button.ContextMenu = menu;
        PopupToggle.Track(_button, menu);
        menu.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !PopupToggle.CanToggleMenuFromKey(menu, e)) return;
            e.Handled = true;
            menu.Close();
            if (_button.IsEffectivelyVisible) _button.Focus(NavigationMethod.Tab);
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_button.ContextMenu, menu)) _button.ContextMenu = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_button.ContextMenu == null && _button.IsAttachedToVisualTree() && _button.IsEffectivelyVisible
                    && TopLevel.GetTopLevel(_button)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true, Focusable: true })
                    _button.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Background);
        };
        menu.Open(_button);
    }

    internal static ContextMenu BuildMenu(ThreadStatusMenuNote note, ThreadStatusCommand commands,
        Action<ThreadStatusCommand> execute, string context, bool busy = false)
    {
        var builder = new ContextMenuBuilder();
        void Add(ThreadStatusCommand command, string id, string? label = null)
        {
            if ((commands & command) == 0) return;
            string? reason = busy ? Texts.T("archive.command.busy") : null;
            builder.Command(id, () => execute(command), !busy, reason, label, keyContext: context);
        }

        if ((commands & ThreadStatusCommand.Resume) != 0)
            builder.Item("session.pause", Texts.T("action.resume"), () => execute(ThreadStatusCommand.Resume),
                !busy, busy ? Texts.T("archive.command.busy") : null, icon: "play", shortcutCommandId: "session.pause");
        Add(ThreadStatusCommand.Check, "watch.check");
        Add(ThreadStatusCommand.Retry, "watch.retry-media");
        Add(ThreadStatusCommand.ShowInDownloads, "thread.details", note.Emphasis.Kind == ThreadStatusKind.ConfirmLocation
            ? Texts.T("reader.status.confirmInDownloads") : CommandCatalog.Label("watch.show-in-downloads"));

        return BuildMenu(note, builder.ComposeItems(), busy);
    }

    internal static ContextMenu BuildMenu(ThreadStatusMenuNote note, IEnumerable<Control> items, bool busy = false)
    {
        var line1 = new TextBlock { Text = note.Line1, TextWrapping = TextWrapping.Wrap, Classes = { "thread-status-note-title" } };
        var first = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.IconTextGap, Children = { line1 } };
        Grid.SetColumn(line1, 1);
        SetTone(first, note.Emphasis.Tone);
        if (note.Emphasis.Tone is ThreadStatusTone.Warning or ThreadStatusTone.Error)
        {
            Control symbol = Symbol(note.Emphasis.Icon);
            symbol.VerticalAlignment = VerticalAlignment.Top;
            symbol.Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0);
            first.Children.Add(symbol);
        }
        var detail = new TextBlock { Text = note.Line2, IsVisible = note.Line2.Length > 0, TextWrapping = TextWrapping.Wrap, Classes = { "thread-status-note-detail" } };
        var header = new StackPanel { Children = { first, detail } };
        var item = new MenuItem { Header = header, Classes = { "menu-group-label", "thread-status-note" },
            IsEnabled = false, Focusable = false };
        AutomationProperties.SetName(item, note.Line1 + ". " + note.Line2);
        AutomationProperties.SetAutomationId(item, "ThreadStatusNote");
        if (note.ExactTimesTip != null)
        {
            ToolTip.SetTip(item, note.ExactTimesTip);
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetHelpText(item, note.ExactTimesTip);
        }
        Control[] actions = items.ToArray();
        if (busy)
        {
            foreach (MenuItem action in actions.OfType<MenuItem>())
            {
                var reason = new TextBlock { Text = Texts.T("archive.command.busy"), TextWrapping = TextWrapping.Wrap,
                    Classes = { "thread-status-note-detail" } };
                action.Header = new StackPanel { Children = { new ContentControl { Content = action.Header }, reason } };
            }
        }
        var menu = new ContextMenu
        {
            Classes = { "thread-status-menu" },
            Width = 288,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            VerticalOffset = 8,
            ItemsSource = actions.Length == 0 ? new Control[] { item } : new Control[] { item, new Separator() }.Concat(actions).ToArray()
        };
        AutomationProperties.SetName(menu, Texts.T("detail.infoDownloadStatus"));
        return menu;
    }

    private static void SetTone(Control control, ThreadStatusTone tone)
    {
        control.Classes.Set("tone-quiet", tone == ThreadStatusTone.Quiet);
        control.Classes.Set("tone-active", tone == ThreadStatusTone.Active);
        control.Classes.Set("tone-warning", tone == ThreadStatusTone.Warning);
        control.Classes.Set("tone-error", tone == ThreadStatusTone.Error);
    }

    private static Control Symbol(string icon)
    {
        if (icon == ThreadStatusPresenter.Dot) return new Border { Classes = { "thread-status-dot" } };
        var glyph = new IconGlyph { Role = icon, SlotSize = 12, Classes = { "thread-status-icon" } };
        glyph.Classes.Set("success", icon == WorkspaceIcons.Check);
        glyph.Classes.Set("accent", icon is WorkspaceIcons.Refresh or "clock");
        return glyph;
    }
}

internal sealed class ThreadStatusProgress : Control
{
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<ThreadStatusProgress, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> IndicatorProperty = AvaloniaProperty.Register<ThreadStatusProgress, IBrush?>(nameof(Indicator));
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<ThreadStatusProgress, double>(nameof(Value));

    static ThreadStatusProgress() => AffectsRender<ThreadStatusProgress>(TrackProperty, IndicatorProperty, ValueProperty);

    public ThreadStatusProgress()
    {
        IsHitTestVisible = false;
        this[!TrackProperty] = new DynamicResourceExtension("Workspace.ProgressTrack");
        this[!IndicatorProperty] = new DynamicResourceExtension("Workspace.Progress");
    }

    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Indicator { get => GetValue(IndicatorProperty); set => SetValue(IndicatorProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public override void Render(DrawingContext context)
    {
        const double radius = 5;
        Point center = new(6, 6);
        if (Track != null) context.DrawEllipse(null, new Pen(Track, 2), center, radius, radius);
        if (Indicator == null || Value <= 0) return;
        var pen = new Pen(Indicator, 2);
        if (Value >= 1)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        double angle = Value * 2 * Math.PI;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext arc = geometry.Open())
        {
            arc.BeginFigure(new Point(6, 1), false);
            arc.ArcTo(new Point(6 + radius * Math.Sin(angle), 6 - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, Value > 0.5, SweepDirection.Clockwise, true);
            arc.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
