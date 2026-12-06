using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class GalleryThreadDock : Border
{
    private const double TopBorderHeight = 1, RuleHeight = 1, MinimumMediaViewport = 160, RestoreExpandedHeight = 300;
    private const double HeaderVerticalInset = WorkspaceMetrics.Space8, BodyVerticalInset = WorkspaceMetrics.Space12;
    internal const double ExpandedChromeHeight = TopBorderHeight + HeaderVerticalInset * 2 + WorkspaceMetrics.InputHeight + RuleHeight;
    private bool _restoringExpanded;
    private double _lastAvailableHeight = double.NaN;
    private int _maximumHeight = Config.GalleryThreadDockHeightDefault;
    private readonly TextBlock _title = new() { Name = "GalleryThreadDockTitle", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new()
    {
        Name = "GalleryThreadDockSummary", Classes = { "muted", "tnum" },
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _headerRule = new()
    {
        Name = "GalleryThreadDockHeaderRule", Classes = { "thread-dock-rule" },
        IsHitTestVisible = false, IsVisible = false, Height = RuleHeight
    };
    private readonly Border _headerSurface = new() { Name = "GalleryThreadDockHeader", Classes = { "thread-dock-header" } };
    private readonly ScrollViewer _body = new()
    {
        Name = "GalleryThreadDockScroll", IsVisible = false, Focusable = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset - WorkspaceMetrics.PanelScrollGutter, 0)
    };

    protected override Type StyleKeyOverride => typeof(Border);

    internal GalleryThreadDock()
    {
        Name = "GalleryThreadDock";
        Classes.Add("thread-dock");
        Header = new DisclosureButton(opensUp: true)
        {
            Name = "GalleryThreadTagsToggle", Classes = { "disclosure" }, Focusable = true,
            [!Layoutable.HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput),
            Margin = new Thickness(WorkspaceMetrics.SectionInset, HeaderVerticalInset)
        };
        Header.PropertyChanged += (_, change) =>
        {
            if (change.Property == Layoutable.HeightProperty && !double.IsNaN(_lastAvailableHeight))
                LimitHeight(_lastAvailableHeight);
        };
        Control icon = CommandBindings.ButtonIcon(QuickTagCommands.ThreadSection, 16, _title);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid label = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = DisclosureButton.IconGap,
            Children = { icon, _title, _summary }
        };
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_summary, 2);
        Header.Content = label;
        AutomationProperties.SetAutomationId(Header, Header.Name);
        AutomationProperties.SetControlTypeOverride(Header, AutomationControlType.Button);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetControlTypeOverride(_body, AutomationControlType.Group);
        ScrollViewer.SetIsScrollChainingEnabled(_body, false);
        _headerSurface.Child = Header;
        Child = new StackPanel
        {
            Name = "GalleryThreadDockContent",
            Children = { _headerSurface, _headerRule, _body }
        };
    }

    internal DisclosureButton Header { get; }
    internal bool IsExpanded => _body.IsVisible;
    internal event Action? Restored;

    internal int MaximumHeight
    {
        get => _maximumHeight;
        set
        {
            int clamped = Math.Clamp(value, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);
            if (clamped == _maximumHeight) return;
            _maximumHeight = clamped;
            if (!double.IsNaN(_lastAvailableHeight)) LimitHeight(_lastAvailableHeight);
            InvalidateMeasure();
        }
    }

    internal static double ComputeBodyMaxHeight(double availableHeight, int configuredMaxHeight, double chromeHeight = ExpandedChromeHeight)
    {
        double maxHeight = Math.Clamp(configuredMaxHeight, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);
        double limit = double.IsFinite(availableHeight)
            ? Math.Min(maxHeight, Math.Min(availableHeight / 2, availableHeight - MinimumMediaViewport))
            : maxHeight;
        return Math.Max(0, limit - chromeHeight);
    }

    internal void SetContent(ContentControl content)
    {
        content.Margin = new Thickness(0, BodyVerticalInset, WorkspaceMetrics.PanelScrollGutter, BodyVerticalInset);
        _body.Content = content;
    }

    internal void SetExpanded(bool expanded)
    {
        _restoringExpanded = false;
        bool wasVisible = _body.IsVisible;
        _body.IsVisible = expanded;
        _headerRule.IsVisible = expanded;
        Classes.Set("expanded", expanded);
        Header.IsChecked = expanded;
        Header.Classes.Set("popup-open", expanded);
        if (expanded && !wasVisible)
            MeowChan.Desktop.Motion.CompositionMotion.RevealDock(_body, MeowChan.Desktop.Motion.DockEdge.Bottom);
        else if (!expanded && wasVisible)
            MeowChan.Desktop.Motion.CompositionMotion.ResetDock(_body);
    }

    internal void RestoreExpanded(bool expanded) => _restoringExpanded = expanded;

    internal void ApplyRestoredState(double height)
    {
        if (!_restoringExpanded || height <= 0) return;
        SetExpanded(height >= RestoreExpandedHeight);
        Restored?.Invoke();
    }

    internal void LimitHeight(double height)
    {
        _lastAvailableHeight = height;
        double controlHeight = double.IsFinite(Header.Height) ? Header.Height : WorkspaceMetrics.InputHeight;
        _body.MaxHeight = ComputeBodyMaxHeight(height, _maximumHeight, TopBorderHeight + HeaderVerticalInset * 2 + controlHeight + RuleHeight);
    }

    internal void ShowSummary(int tags, int media, int marked, bool offersBatchActions, string? result)
    {
        _title.Text = Texts.T("gallery.thread");
        string summary = result ?? Counts(tags, media, marked);
        if (_summary.Text != summary) _summary.Text = summary;
        string shortcut = CommandBindings.Tooltip(QuickTagCommands.ThreadSection, keyContext: "gallery");
        string state = Texts.T(IsExpanded ? "tags.quick.dock.expanded" : "tags.quick.dock.collapsed");
        string action = Texts.T(IsExpanded ? "tags.quick.dock.collapse" : "tags.quick.dock.expand");
        string tip = action + " · " + shortcut + " · " + summary;
        AutomationProperties.SetName(_body, _title.Text);
        AutomationProperties.SetName(Header, _title.Text);
        AutomationProperties.SetItemStatus(Header, state + " · " + summary);
        AutomationProperties.SetHelpText(Header, tip);
        ToolTip.SetTip(Header, tip);
    }

    private static string Counts(int tags, int media, int marked)
    {
        string counts = Texts.Count("tags.quick.dock.tags", tags) + " · " + Texts.Count("tags.quick.dock.media", media);
        return marked > 0 ? counts + " · " + Texts.Count("tags.quick.dock.marked", marked) : counts;
    }
}
