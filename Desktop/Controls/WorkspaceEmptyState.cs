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
    private double _availableHeight, _graphicWidth, _copyWidth, _copyHeight;
    private bool _horizontal;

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

    protected override Size MeasureOverride(Size availableSize)
    {
        if (IsCompact) return base.MeasureOverride(availableSize);
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height
            : Math.Max(0, _availableHeight - Margin.Top - Margin.Bottom);
        double width = availableSize.Width;
        double fullHeight = _mascot.Height;
        if (_mascot.IsVisible)
        {
            foreach (Control child in Children)
            {
                if (ReferenceEquals(child, _mascot) || !child.IsVisible) continue;
                child.Measure(new Size(width, double.PositiveInfinity));
                fullHeight += Spacing + child.DesiredSize.Height;
            }
        }
        _horizontal = _mascot.IsVisible && fullHeight > height;
        Classes.Set("workspace-empty-horizontal", _horizontal);
        if (!_horizontal)
        {
            _mascot.MaxWidth = _mascot.MaxHeight = double.PositiveInfinity;
            return base.MeasureOverride(availableSize);
        }

        double graphic = Math.Min(Math.Min(_mascot.Width, height), width - CompactCopyMinimumWidth - Spacing);
        graphic = graphic >= MascotMinimumEdge ? graphic : 0;
        _mascot.MaxWidth = _mascot.MaxHeight = graphic;
        _mascot.Measure(new Size(graphic, graphic));
        _graphicWidth = graphic > 0 ? graphic + Spacing : 0;
        double copyRoom = Math.Max(0, width - _graphicWidth);
        _copyWidth = _copyHeight = 0;
        foreach (Control child in Children)
        {
            if (ReferenceEquals(child, _mascot) || !child.IsVisible) continue;
            child.Measure(new Size(copyRoom, double.PositiveInfinity));
            if (_copyHeight > 0) _copyHeight += WorkspaceMetrics.Space4;
            _copyHeight += child.DesiredSize.Height;
            _copyWidth = Math.Max(_copyWidth, child.DesiredSize.Width);
        }
        return new Size(_graphicWidth + _copyWidth, Math.Max(graphic, _copyHeight));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_horizontal || IsCompact) return base.ArrangeOverride(finalSize);
        double left = Math.Max(0, (finalSize.Width - _graphicWidth - _copyWidth) / 2);
        double edge = _mascot.MaxHeight;
        _mascot.Arrange(new Rect(left, Math.Max(0, (finalSize.Height - edge) / 2), edge, edge));
        double y = Math.Max(0, (finalSize.Height - _copyHeight) / 2);
        foreach (Control child in Children)
        {
            if (ReferenceEquals(child, _mascot) || !child.IsVisible) continue;
            double height = Math.Min(child.DesiredSize.Height, Math.Max(0, finalSize.Height - y));
            child.Arrange(new Rect(left + _graphicWidth, y, child.DesiredSize.Width, height));
            y += height + WorkspaceMetrics.Space4;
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
                    _titleText = new TextBlock { Name = TitleName, Classes = { TitleClass } };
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
