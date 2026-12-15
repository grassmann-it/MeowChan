using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
    private static readonly FuncControlTemplate<ActionToolBar> ChromeTemplate = new((toolbar, scope) =>
    {
        ContentPresenter header = new()
        {
            Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center,
            [!ContentPresenter.ContentProperty] = new TemplateBinding(HeaderProperty),
            [!ContentPresenter.ContentTemplateProperty] = new TemplateBinding(HeaderTemplateProperty)
        };
        ItemsPresenter presenter = new()
        {
            Name = "PART_ItemsPresenter", VerticalAlignment = VerticalAlignment.Center,
            [!ItemsPresenter.ItemsPanelProperty] = new TemplateBinding(ItemsPanelProperty)
        };
        ToggleButton more = new()
        {
            Name = "button", Padding = new Thickness(8, 0), IsVisible = false,
            [!ThemeProperty] = new DynamicResourceExtension("ToolBarExpandToggleButton")
        };
        StackPanel overflow = new() { Name = PART_OverflowPanel };
        Popup popup = new()
        {
            PlacementTarget = more, IsLightDismissEnabled = true, OverlayInputPassThroughElement = more,
            [!Popup.PlacementProperty] = new TemplateBinding(PopupPlacementProperty),
            Child = new Border
            {
                Padding = new Thickness(2), Child = overflow,
                [!ThemeProperty] = new DynamicResourceExtension("CardBorder")
            }
        };
        scope.Register(presenter.Name, presenter);
        scope.Register(more.Name, more);
        scope.Register(overflow.Name, overflow);
        Panel popupHost = new OverflowPopupHost(toolbar, more, popup);
        return new Border
        {
            [!Border.PaddingProperty] = new TemplateBinding(PaddingProperty),
            [!Border.BackgroundProperty] = new TemplateBinding(BackgroundProperty),
            [!Border.BorderBrushProperty] = new TemplateBinding(BorderBrushProperty),
            [!Border.BorderThicknessProperty] = new TemplateBinding(BorderThicknessProperty),
            Child = new Chrome(toolbar, header, presenter, popupHost)
        };
    });

    internal void ArrangeMorePlacement()
    {
        if (More?.Parent?.Parent is Chrome chrome) chrome.ArrangeMorePlacement();
    }

    private sealed class OverflowPopupHost : Panel
    {
        private readonly ActionToolBar _toolbar;
        private readonly ToggleButton _more;
        private readonly Popup _popup;

        internal OverflowPopupHost(ActionToolBar toolbar, ToggleButton more, Popup popup)
        {
            _toolbar = toolbar;
            _more = more;
            _popup = popup;
            Children.AddRange([more, popup]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = _toolbar.DirectHost is { KeepsActionFit: true } host ? host.ArrangedMoreWidth : availableSize.Width;
            _more.Measure(availableSize.WithWidth(width));
            _popup.Measure(availableSize);
            // The action panel already includes the toggle in its desired size.
            // Opening or hiding it must not change the desired size of this host too.
            return default;
        }
    }

    private sealed class Chrome : Panel
    {
        private readonly ActionToolBar _toolbar;
        private readonly Control _header, _presenter, _popupHost;
        private bool _arrangingPresenter;

        internal Chrome(ActionToolBar toolbar, Control header, Control presenter, Control popupHost)
        {
            _toolbar = toolbar;
            _header = header;
            _presenter = presenter;
            _popupHost = popupHost;
            Children.AddRange([header, presenter, popupHost]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _header.IsVisible = _toolbar.Header != null;
            _header.Measure(availableSize);
            _presenter.Measure(new Size(Math.Max(0, availableSize.Width - _header.DesiredSize.Width), availableSize.Height));
            _popupHost.Measure(availableSize);
            // The presenter already measures the More slot. The open popup belongs to its own layout root.
            return new Size(_header.DesiredSize.Width + _presenter.DesiredSize.Width,
                Math.Max(_header.DesiredSize.Height, _presenter.DesiredSize.Height));
        }

        internal void ArrangeMorePlacement()
        {
            // A standalone presenter arrange can move More without changing Chrome's slot.
            if (!_arrangingPresenter) ArrangePopupHost(Bounds.Size);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double header = _header.DesiredSize.Width;
            _header.Arrange(new Rect(0, 0, header, finalSize.Height));
            double width = Math.Max(0, finalSize.Width - header);
            _arrangingPresenter = true;
            try { _presenter.Arrange(new Rect(header, 0, width, finalSize.Height)); }
            finally { _arrangingPresenter = false; }
            ArrangePopupHost(finalSize);
            return finalSize;
        }

        private void ArrangePopupHost(Size size)
        {
            double header = _header.DesiredSize.Width;
            double width = Math.Max(0, size.Width - header);
            double more = _toolbar.DirectHost?.ArrangedMoreWidth ?? 0;
            double offset = _toolbar.DirectHost?.MoreOffset ?? Math.Max(0, width - more);
            _popupHost.Arrange(new Rect(header + offset, 0, more, size.Height));
        }
    }
}
