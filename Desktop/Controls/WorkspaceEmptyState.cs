using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>A shared presentation for a surface whose content is empty, pending or unavailable.</summary>
internal sealed class WorkspaceEmptyState : StackPanel
{
    internal const string TextClass = "workspace-empty-text";
    internal const string TitleClass = "workspace-empty-title";
    internal const string MascotClass = "workspace-empty-mascot";
    internal const string CompactClass = "workspace-empty-compact";
    internal const string NarrowClass = "workspace-empty-narrow";
    internal const string CompactContentClass = "workspace-empty-compact-content";
    internal const string SentenceName = "WorkspaceEmptyStateText";
    internal const string TitleName = "WorkspaceEmptyStateTitle";
    internal const string MascotName = "WorkspaceEmptyStateMascot";
    internal const string CompactContentName = "WorkspaceEmptyStateCompactContent";
    internal const double MascotMinimumEdge = 32;
    private const double CompactStyleWidth = 240;
    private const double CompactCopyMinimumWidth = 120;
    private double _availableHeight;
    private bool _horizontal, _dockHorizontal, _descriptionHidden;
    private readonly System.Collections.Generic.List<(Control Control, Rect Bounds)> _horizontalChildren = [];
    private Size _horizontalSize;

    internal bool DockHorizontal
    {
        get => _dockHorizontal;
        set
        {
            if (_dockHorizontal == value) return;
            _dockHorizontal = value;
            InvalidateMeasure();
        }
    }

    private readonly Image _mascot = new()
    {
        Name = MascotName, Classes = { MascotClass }, IsHitTestVisible = false, IsVisible = false
    };
    private readonly Border _iconField = new() { Classes = { "workspace-empty-icon" }, IsHitTestVisible = false };
    private IconGlyph? _icon;
    private TextBlock? _titleText;
    private StackPanel? _compactContent;
    private string? _title;
    private bool _automationOwned;
    private Control? _action;
    private ScrollViewer? _scrollHost;
    private bool _roomForMascot;
    private bool _mascotQueued;

    public WorkspaceEmptyState()
    {
        AutomationProperties.SetAccessibilityView(_mascot, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_iconField, AccessibilityView.Raw);
        Children.Add(_mascot);
        Children.Add(_iconField);
        // Keep a single follower per state. It only resolves artwork while the state can display it.
        AttachedToVisualTree += (_, _) =>
        {
            _scrollHost = this.FindAncestorOfType<ScrollViewer>();
            if (_scrollHost != null) _scrollHost.PropertyChanged += OnScrollHostChanged;
            ThemeLogo.Follow(_mascot, _ => RefreshGraphic());
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_scrollHost != null) _scrollHost.PropertyChanged -= OnScrollHostChanged;
            _scrollHost = null;
        };
    }

    /// <summary>The contextual glyph used when the mascot is off or the available area is small.</summary>
    public string? IconRole
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            UpdateIcon();
        }
    }

    /// <summary>Keep the warning glyph visible even when the mascot fits.</summary>
    public bool IsError
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            UpdateIcon();
            Classes.Set("workspace-empty-warning", value);
            _iconField.IsVisible = !HasInlineIcon && (value || !_mascot.IsVisible);
        }
    }

    public bool IconOnly { get; set; }
    /// <summary>A state whose content is a whole block inside a scroll viewer keeps its vertical form and scrolls when it is too tall.</summary>
    internal bool ScrollsWhenTall { get; set; }
    internal bool HasInlineIcon { get; init; }

    // Startup can paint the sentence and icon without resolving a bitmap on its first layout pass.
    public bool DeferMascot { get; set; }
    internal double HostHorizontalInset { get; set; }
    internal double NarrowWidth { get; set; } = 280;

    private Panel ContentOwner => _compactContent ?? this;
    private int CopyStart => IsCompact ? 0 : 2;
    internal TextBlock? Sentence => ContentOwner.Children.OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains(TextClass));
    internal Control? Action => _action ??= ContentOwner.Children.OfType<Button>().FirstOrDefault();
    internal Image Mascot => _mascot;
    internal TextBlock? TitleText => _titleText;

    protected override Size MeasureCore(Size availableSize)
    {
        // Use the surface's measure constraint, before margin and the reading-width limit.
        Classes.Set(NarrowClass, availableSize.Width + HostHorizontalInset < NarrowWidth);
        double width = availableSize.Width, height = availableSize.Height;
        if (_scrollHost is { } scroll)
        {
            if (double.IsPositiveInfinity(width)) width = scroll.Viewport.Width;
            if (double.IsPositiveInfinity(height)) height = scroll.Viewport.Height;
        }
        _availableHeight = height;
        _roomForMascot = !IconOnly && width >= MascotMinimumEdge + Margin.Left + Margin.Right
            && height >= MascotMinimumEdge + Margin.Top + Margin.Bottom;
        Classes.Set("workspace-empty-small", !_roomForMascot || width < CompactStyleWidth);
        RefreshGraphic();
        return base.MeasureCore(availableSize);
    }

    internal double MeasureDockHeight(double width)
    {
        SetDescriptionHidden(false);
        double copyWidth = Math.Max(0, Math.Min(width - Margin.Left - Margin.Right, MaxWidth));
        return MeasureHorizontal(copyWidth, double.PositiveInfinity, fit: false).Height + Margin.Top + Margin.Bottom;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (availableSize.Height <= 0) return default;

        SetDescriptionHidden(false);
        if (_compactContent is { } copy && Classes.Contains("workspace-empty-inline"))
        {
            double width = double.IsPositiveInfinity(availableSize.Width) && _scrollHost?.Viewport.Width > 0
                ? Math.Max(0, _scrollHost.Viewport.Width - Margin.Left - Margin.Right) : availableSize.Width;
            _iconField.Measure(availableSize);
            double iconWidth = _iconField.IsVisible ? _iconField.DesiredSize.Width : 0;
            double inset = iconWidth > 0 && copy.IsVisible ? iconWidth + Spacing : iconWidth;
            copy.Measure(new Size(Math.Max(0, width - inset), availableSize.Height));
            return new Size(inset + copy.DesiredSize.Width, Math.Max(_iconField.DesiredSize.Height, copy.DesiredSize.Height));
        }
        if (IsCompact || ScrollsWhenTall) return base.MeasureOverride(availableSize);
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height
            : Math.Max(0, _availableHeight - Margin.Top - Margin.Bottom);
        if (DockHorizontal)
        {
            // A horizontal dock already chose the layout. Keep the graphic's fitted
            // limits until the next horizontal measurement has computed a new size.
            _horizontal = true;
            Classes.Set("workspace-empty-horizontal", true);
            return MeasureHorizontal(availableSize.Width, height, fit: true);
        }
        _mascot.MaxWidth = _mascot.MaxHeight = _iconField.MaxWidth = _iconField.MaxHeight = double.PositiveInfinity;
        double fullHeight = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            fullHeight += (fullHeight > 0 ? Spacing : 0) + child.DesiredSize.Height;
        }
        _horizontal = (_mascot.IsVisible || _iconField.IsVisible) && fullHeight > height;
        Classes.Set("workspace-empty-horizontal", _horizontal);
        return _horizontal ? MeasureHorizontal(availableSize.Width, height, fit: true) : base.MeasureOverride(availableSize);
    }

    private Size MeasureHorizontal(double width, double height, bool fit)
    {
        Control? graphic = _iconField.IsVisible ? _iconField : _mascot.IsVisible || !fit && !MascotStore.IsHidden ? _mascot : null;
        double preferred = 0;
        if (graphic != null)
        {
            preferred = graphic.Width;
            if (double.IsNaN(preferred))
            {
                graphic.Measure(Size.Infinity);
                preferred = graphic.DesiredSize.Width;
            }
        }
        double edge = Math.Min(preferred, Math.Max(0, width - CompactCopyMinimumWidth - Spacing));
        if (graphic == _mascot && edge < MascotMinimumEdge) edge = 0;

        if (!fit)
        {
            double gap = edge > 0 ? Spacing : 0;
            double copyHeight = 0;
            foreach (Control child in Children.Skip(2))
            {
                if (!child.IsVisible) continue;
                child.Measure(new Size(Math.Max(0, width - edge - gap), double.PositiveInfinity));
                copyHeight += (copyHeight > 0 ? WorkspaceMetrics.Space4 : 0) + child.DesiredSize.Height;
            }
            return new Size(width, Math.Max(edge, copyHeight));
        }

        Size content = MeasureHorizontalChildren(width, edge, inline: false);
        if (content.Height > height && graphic == _mascot)
        {
            edge = Math.Min(edge, MascotMinimumEdge);
            content = MeasureHorizontalChildren(width, edge, inline: false);
        }
        if (content.Height > height && TitleText != null && Sentence is { IsVisible: true })
        {
            SetDescriptionHidden(true);
            content = MeasureHorizontalChildren(width, edge, inline: false);
        }
        if (content.Height > height && Action is { IsVisible: true } && TitleText != null)
        {
            if (graphic == _mascot || graphic == _iconField && !IsError) edge = 0;
            content = MeasureHorizontalChildren(width, edge, inline: true);
        }

        if (_mascot.IsVisible) _mascot.MaxWidth = _mascot.MaxHeight = graphic == _mascot ? edge : 0;
        if (_iconField.IsVisible && edge == 0) _iconField.MaxWidth = _iconField.MaxHeight = 0;
        if (graphic != null && edge > 0)
        {
            graphic.MaxWidth = graphic.MaxHeight = edge;
            graphic.Measure(new Size(edge, edge));
            _horizontalChildren.Add((graphic, new Rect(0, (content.Height - edge) / 2, edge, edge)));
        }
        _horizontalSize = content;
        return content;
    }

    private Size MeasureHorizontalChildren(double width, double edge, bool inline)
    {
        _horizontalChildren.Clear();
        double left = edge > 0 ? edge + Spacing : 0;
        double room = Math.Max(0, width - left);
        double copyWidth = 0, copyHeight = 0;
        double gap = WorkspaceMetrics.Space4;
        if (inline && Action is { } action && TitleText is { } title)
        {
            action.Measure(new Size(Math.Max(0, room - CompactCopyMinimumWidth - gap), double.PositiveInfinity));
            title.Measure(new Size(Math.Max(0, room - action.DesiredSize.Width - gap), double.PositiveInfinity));
            copyWidth = title.DesiredSize.Width + gap + action.DesiredSize.Width;
            copyHeight = Math.Max(title.DesiredSize.Height, action.DesiredSize.Height);
            _horizontalChildren.Add((title, new Rect(left, (copyHeight - title.DesiredSize.Height) / 2, title.DesiredSize.Width, title.DesiredSize.Height)));
            _horizontalChildren.Add((action, new Rect(left + title.DesiredSize.Width + gap, (copyHeight - action.DesiredSize.Height) / 2,
                action.DesiredSize.Width, action.DesiredSize.Height)));
        }
        else
        {
            foreach (Control child in Children.Skip(2))
            {
                if (!child.IsVisible) continue;
                child.Measure(new Size(room, double.PositiveInfinity));
                if (copyHeight > 0) copyHeight += gap;
                _horizontalChildren.Add((child, new Rect(left, copyHeight, child.DesiredSize.Width, child.DesiredSize.Height)));
                copyWidth = Math.Max(copyWidth, child.DesiredSize.Width);
                copyHeight += child.DesiredSize.Height;
            }
        }
        double height = Math.Max(edge, copyHeight);
        for (int i = 0; i < _horizontalChildren.Count; i++)
        {
            var (control, bounds) = _horizontalChildren[i];
            _horizontalChildren[i] = (control, bounds.Translate(new Vector(0, (height - copyHeight) / 2)));
        }
        return new Size(left + copyWidth, height);
    }

    private void SetDescriptionHidden(bool hidden)
    {
        if (_descriptionHidden == hidden) return;
        _descriptionHidden = hidden;
        if (Sentence is { } text)
        {
            text.IsVisible = !hidden;
            ToolTip.SetTip(this, hidden ? text.Text : null);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_horizontal || IsCompact) return base.ArrangeOverride(finalSize);
        var offset = new Vector(Math.Max(0, (finalSize.Width - _horizontalSize.Width) / 2),
            Math.Max(0, (finalSize.Height - _horizontalSize.Height) / 2));
        foreach (Control child in Children)
        {
            int index = _horizontalChildren.FindIndex(entry => entry.Control == child);
            if (index >= 0) child.Arrange(_horizontalChildren[index].Bounds.Translate(offset));
            else child.Arrange(default);
        }
        return finalSize;
    }

    private void OnScrollHostChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ScrollViewer.ViewportProperty) InvalidateMeasure();
    }

    internal string? Title
    {
        get => _title;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_title == normalized) return;
            _title = normalized;
            if (normalized == null)
            {
                if (_titleText != null) ContentOwner.Children.Remove(_titleText);
                _titleText = null;
            }
            else
            {
                if (_titleText == null)
                {
                    _titleText = new TextBlock { Name = TitleName, Classes = { TitleClass }, IsHitTestVisible = false };
                    ContentOwner.Children.Insert(CopyStart, _titleText);
                }
                _titleText.Text = normalized;
            }
            RefreshAutomation();
        }
    }

    /// <summary>Aligns the copy beside the graphic in an inline band.</summary>
    internal bool IsCompact
    {
        get => _compactContent != null;
        set
        {
            if (IsCompact == value) return;
            Classes.Set(CompactClass, value);
            if (value)
            {
                Control[] copy = Children.Skip(CopyStart).ToArray();
                _compactContent = new StackPanel { Name = CompactContentName, Classes = { CompactContentClass } };
                foreach (Control child in copy)
                {
                    Children.Remove(child);
                    _compactContent.Children.Add(child);
                }
                Children.Add(_compactContent);
            }
            else if (_compactContent is { } compact)
            {
                Control[] copy = compact.Children.ToArray();
                compact.Children.Clear();
                Children.Remove(compact);
                _compactContent = null;
                Children.AddRange(copy);
            }
        }
    }

    internal static WorkspaceEmptyState Create(string? name, string sentence, Control? action = null,
        string? sentenceName = null, string? iconRole = null)
    {
        WorkspaceEmptyState state = new() { Name = name, IconRole = iconRole };
        state.Children.Add(new TextBlock { Name = sentenceName ?? SentenceName, Classes = { TextClass } });
        state.Show(sentence, action);
        return state;
    }

    internal static WorkspaceEmptyState CreateInline(string? name, string sentenceName, string iconRole)
    {
        WorkspaceEmptyState state = Create(name, string.Empty, sentenceName: sentenceName, iconRole: iconRole);
        state.IconOnly = true;
        state.IsCompact = true;
        state.Classes.Add("workspace-empty-inline");
        return state;
    }

    internal void Show(string sentence, Control? action = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        if (title != null) Title = title;
        TextBlock? text = Sentence;
        if (text == null)
        {
            text = new TextBlock { Name = SentenceName, Classes = { TextClass } };
            ContentOwner.Children.Insert(CopyStart + (_titleText != null ? 1 : 0), text);
        }
        text.Text = sentence;
        if (_descriptionHidden) ToolTip.SetTip(this, sentence);
        RefreshAutomation();
        Control? current = Action;
        if (ReferenceEquals(current, action)) return;
        if (current?.Parent is Panel owner) owner.Children.Remove(current);
        _action = action;
        if (action == null) return;
        if (action.Parent is Panel previous) previous.Children.Remove(action);
        ContentOwner.Children.Add(action);
    }

    private void UpdateIcon()
    {
        if (_icon == null)
        {
            _icon = new IconGlyph { Classes = { "workspace-empty-glyph" } };
            _iconField.Child = _icon;
        }
        _icon.Classes.Set("workspace-empty-error", IsError);
        _icon.Role = IsError ? WorkspaceIcons.SeverityWarning
            : IconRole is { } role && WorkspaceIcons.HasGlyph(role) ? role : WorkspaceIcons.SeverityInfo;
    }

    private void RefreshGraphic()
    {
        bool canShow = _roomForMascot && IsEffectivelyVisible && _mascot.IsAttachedToVisualTree() && !MascotStore.IsHidden;
        if (canShow && DeferMascot && !_mascotQueued)
        {
            _mascotQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                DeferMascot = false;
                RefreshGraphic();
            }, DispatcherPriority.Background);
        }
        bool show = canShow && !DeferMascot;
        _mascot.Source = show ? ThemeLogo.BitmapFor(_mascot.ActualThemeVariant) : null;
        _mascot.IsVisible = show;
        _iconField.IsVisible = !HasInlineIcon && (!show || IsError);
        if (_iconField.IsVisible && _icon == null) UpdateIcon();
    }

    internal void RefreshAutomation()
    {
        if (_title != null)
        {
            AutomationProperties.SetName(this, _title);
            AutomationProperties.SetHelpText(this, Sentence?.Text ?? string.Empty);
            _automationOwned = true;
        }
        else if (_automationOwned)
        {
            AutomationProperties.SetName(this, string.Empty);
            AutomationProperties.SetHelpText(this, string.Empty);
            _automationOwned = false;
        }
    }
}
