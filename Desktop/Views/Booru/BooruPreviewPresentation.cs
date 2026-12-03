using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

/// <summary>Masks only the child picture. The caller still owns permission and must rebind the presentation with its target.</summary>
internal sealed class BooruPreviewPresentation : Panel
{
    private BlurEffect? _blur;
    private readonly Border _picture;
    private readonly TextBlock _notice = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false,
        Classes = { "workspace-meta" }, Margin = new Thickness(4)
    };
    private readonly Func<bool>? _canReveal;
    private bool _keyboard, _hover;
    private Point? _lastPointer;
    private Window? _window;

    internal BooruPreviewPresentation(Control preview, Func<bool>? canReveal = null)
    {
        _canReveal = canReveal;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _picture = new() { Child = preview };
        Children.Add(_picture);
        Children.Add(_notice);
        Apply();
    }

    internal BooruPreviewTreatment Treatment { get; private set; }

    internal void SetTreatment(BooruPreviewTreatment treatment, bool resetReveal = false)
    {
        if (Treatment == treatment && !resetReveal) return;
        _keyboard = _hover = false;
        _lastPointer = null;
        Treatment = treatment;
        Apply();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Treatment != BooruPreviewTreatment.Blur || e.Pointer.Type != PointerType.Mouse) return;
        Point position = e.GetPosition(this);
        if (_lastPointer is { } previous && previous != position && !_hover)
        {
            _hover = true;
            Apply();
        }
        _lastPointer = position;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _lastPointer = null;
        if (_hover)
        {
            _hover = false;
            Apply();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsFocused && Treatment == BooruPreviewTreatment.Blur && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            _keyboard = true;
            e.Handled = true;
            Apply();
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_keyboard && e.Key == Key.Space)
        {
            _keyboard = false;
            Apply();
            e.Handled = true;
        }
        base.OnKeyUp(e);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboard = false;
        Apply();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => SetTreatment(Treatment, resetReveal: true);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        SetTreatment(Treatment, resetReveal: true);
        base.OnDetachedFromVisualTree(e);
    }

    private void Apply()
    {
        bool reveal = Treatment == BooruPreviewTreatment.Blur && (_keyboard || _hover) && _canReveal?.Invoke() != false;
        bool hidden = Treatment == BooruPreviewTreatment.Hide;
        bool blurred = Treatment == BooruPreviewTreatment.Blur && !reveal;
        _picture.Effect = blurred ? (_blur ??= new BlurEffect { Radius = 22 }) : null;
        _picture.Opacity = hidden ? 0 : blurred ? .72 : 1;
        Focusable = Treatment == BooruPreviewTreatment.Blur;
        IsTabStop = Focusable;
        _notice.IsVisible = hidden || blurred;
        string? hint = hidden ? Texts.T("booru.previewPrivacy.hidden")
            : Treatment == BooruPreviewTreatment.Blur ? Texts.T("booru.previewPrivacy.reveal") : null;
        _notice.Text = hint;
        AutomationProperties.SetName(this, hint);
    }
}
