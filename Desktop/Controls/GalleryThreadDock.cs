using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class GalleryThreadDock : StackPanel
{
    private const double RuleHeight = 1, MinimumMediaViewport = 160, RestoreExpandedHeight = 300;
    private bool _restoringExpanded;
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new()
    {
        Name = "GalleryThreadDockSummary", Classes = { "muted" },
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly ScrollViewer _body = new()
    {
        Name = "GalleryThreadDockScroll", IsVisible = false, Focusable = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset - WorkspaceMetrics.PanelScrollGutter, 0)
    };

    internal GalleryThreadDock()
    {
        Name = "GalleryThreadDock";
        Border rule = new()
        {
            Classes = { "thread-dock-rule" }, IsHitTestVisible = false, Height = RuleHeight
        };
        Header = new DisclosureButton(opensUp: true)
        {
            Name = "GalleryThreadTagsToggle", Classes = { "disclosure" }, Height = WorkspaceMetrics.InputHeight, Focusable = true,
            Margin = new Thickness(WorkspaceMetrics.SectionInset, 0)
        };
        Control icon = CommandBindings.ButtonIcon(QuickTagCommands.ThreadSection, 16, _title);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid label = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = DisclosureButton.IconGap,
            Children = { icon, _title, _summary } };
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_summary, 2);
        Header.Content = label;
        AutomationProperties.SetAutomationId(Header, Header.Name);
        AutomationProperties.SetControlTypeOverride(Header, AutomationControlType.Button);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetControlTypeOverride(_body, AutomationControlType.Group);
        ScrollViewer.SetIsScrollChainingEnabled(_body, false);
        Children.Add(rule);
        Children.Add(Header);
        Children.Add(_body);
    }

    internal DisclosureButton Header { get; }
    internal bool IsExpanded => _body.IsVisible;
    internal event Action? Restored;

    internal void SetContent(ContentControl content)
    {
        content.Margin = new Thickness(0, 4, WorkspaceMetrics.PanelScrollGutter, 0);
        _body.Content = content;
    }

    internal void SetExpanded(bool expanded)
    {
        _restoringExpanded = false;
        bool wasVisible = _body.IsVisible;
        _body.IsVisible = expanded;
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
        _body.MaxHeight = Math.Max(0, Math.Min(height / 2, height - MinimumMediaViewport)
            - WorkspaceMetrics.InputHeight - RuleHeight);
    }

    internal void ShowSummary(int tags, int media, int marked, bool offersBatchActions, string? result)
    {
        _title.Text = Texts.T("gallery.thread");
        string summary = result ?? Counts(tags, media, marked);
        if (_summary.Text != summary) _summary.Text = summary;
        string shortcut = CommandBindings.Tooltip(QuickTagCommands.ThreadSection, keyContext: "gallery");
        string state = Texts.T(IsExpanded ? "shortcuts.group.expanded" : "shortcuts.group.collapsed");
        AutomationProperties.SetName(_body, _title.Text);
        AutomationProperties.SetName(Header, Texts.T(offersBatchActions ? "tags.quick.dock.name" : "tags.quick.thread.chips"));
        AutomationProperties.SetItemStatus(Header, state + " · " + summary);
        AutomationProperties.SetHelpText(Header, shortcut + " · " + summary);
        ToolTip.SetTip(Header, shortcut + " · " + summary);
    }

    private static string Counts(int tags, int media, int marked)
    {
        string counts = Texts.Count("tags.quick.dock.tags", tags) + " · " + Texts.Count("tags.quick.dock.media", media);
        return marked > 0 ? counts + " · " + Texts.Count("tags.quick.dock.marked", marked) : counts;
    }
}
