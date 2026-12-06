using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;

namespace MeowChan.Desktop.Controls;

/// <summary>A toggle that expands a region outside the button.</summary>
internal sealed class DisclosureButton : ToggleButton
{
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron();
    private readonly bool _opensUp;
    private const double ChevronInset = WorkspaceMetrics.Space8;
    internal const double IconGap = WorkspaceMetrics.IconTextGap;

    public DisclosureButton() : this(opensUp: false) { }

    internal DisclosureButton(bool opensUp)
    {
        _opensUp = opensUp;
        if (!opensUp) return;
        _chevron.Name = "PART_Chevron";
        _chevron.Role = WorkspaceIcons.ChevronUp;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4,
            ChevronInset + WorkspaceMetrics.ChevronNormal + IconGap, WorkspaceMetrics.Space4);
        Template = new FuncControlTemplate<DisclosureButton>((_, scope) =>
        {
            ContentPresenter presenter = new()
            {
                Name = "PART_ContentPresenter",
                [!ContentPresenter.ContentProperty] = new TemplateBinding(ContentProperty),
                [!ContentPresenter.ContentTemplateProperty] = new TemplateBinding(ContentTemplateProperty),
                [!ContentPresenter.BackgroundProperty] = new TemplateBinding(BackgroundProperty),
                [!ContentPresenter.BorderBrushProperty] = new TemplateBinding(BorderBrushProperty),
                [!ContentPresenter.BorderThicknessProperty] = new TemplateBinding(BorderThicknessProperty),
                [!ContentPresenter.CornerRadiusProperty] = new TemplateBinding(CornerRadiusProperty),
                [!ContentPresenter.PaddingProperty] = new TemplateBinding(PaddingProperty),
                [!ContentPresenter.ForegroundProperty] = new TemplateBinding(ForegroundProperty),
                [!ContentPresenter.FontSizeProperty] = new TemplateBinding(FontSizeProperty),
                [!ContentPresenter.FontWeightProperty] = new TemplateBinding(FontWeightProperty),
                [!ContentPresenter.HorizontalContentAlignmentProperty] = new TemplateBinding(HorizontalContentAlignmentProperty),
                [!ContentPresenter.VerticalContentAlignmentProperty] = new TemplateBinding(VerticalContentAlignmentProperty)
            };
            scope.Register(presenter.Name, presenter);
            scope.Register(_chevron.Name!, _chevron);
            if (_chevron.Parent is Border previous) previous.Child = null;
            var trailing = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, ChevronInset, 0),
                IsHitTestVisible = false,
                Child = _chevron
            };
            return new Panel { Children = { presenter, trailing } };
        });
    }

    protected override Type StyleKeyOverride => typeof(ToggleButton);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsCheckedProperty || (change.OldValue is true) == (IsChecked == true)) return;
        bool expanded = IsChecked == true;
        if (_opensUp) _chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
        (ControlAutomationPeer.FromElement(this) as Peer)?.NotifyStateChanged(expanded);
    }

    private sealed class Peer(DisclosureButton owner) : ToggleButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public bool ShowsMenu => false;
        public ExpandCollapseState ExpandCollapseState => owner.IsChecked == true
            ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public void Expand() => Set(true);
        public void Collapse() => Set(false);

        private void Set(bool expanded)
        {
            if (owner.IsEffectivelyEnabled && (owner.IsChecked == true) != expanded) owner.OnClick();
        }

        internal void NotifyStateChanged(bool expanded) =>
            RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                expanded ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded, ExpandCollapseState);
    }
}
