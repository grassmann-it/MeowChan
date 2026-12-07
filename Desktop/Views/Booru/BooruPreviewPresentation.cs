using System;
using System.Threading.Tasks;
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
    private Border? _noticePill;
    private readonly Func<bool>? _canReveal;
    private readonly Func<Task<bool>>? _authorizeReveal;
    private long _revealRevision;
    private bool? _revealApproved;
    private bool _keyboard, _hover;
    private Point? _lastPointer;
    private Window? _window;
    private string? _language;

    internal BooruPreviewPresentation(Control preview, Func<bool>? canReveal = null, Func<Task<bool>>? authorizeReveal = null)
    {
        _canReveal = canReveal;
        _authorizeReveal = authorizeReveal;
        Classes.Add("booru-preview-blur");
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _picture = new() { Child = preview };
        Children.Add(_picture);
        Apply();
    }

    internal BooruPreviewTreatment Treatment { get; private set; }

    internal void SetTreatment(BooruPreviewTreatment treatment, bool resetReveal = false)
    {
        bool unchanged = Treatment == treatment && !resetReveal;
        if (unchanged && string.Equals(_language, Texts.Language, StringComparison.Ordinal)) return;
        if (!unchanged)
        {
            _keyboard = _hover = false;
            _lastPointer = null;
            Treatment = treatment;
        }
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
        bool requested = Treatment == BooruPreviewTreatment.Blur && (_keyboard || _hover) && _canReveal?.Invoke() != false;
        if (_authorizeReveal is { } authorize)
        {
            if (!requested)
            {
                _revealRevision++;
                _revealApproved = null;
            }
            else if (_revealApproved == null)
            {
                long revision = ++_revealRevision;
                _revealApproved = false; // Stay blurred while the authorization is in flight.
                OpenActions.Start(async () =>
                {
                    bool approved = await authorize();
                    if (revision != _revealRevision) return;
                    _revealApproved = approved;
                    Apply();
                }, "booru.previewReveal");
            }
        }
        bool reveal = requested && (_authorizeReveal == null || _revealApproved == true);
        bool hidden = Treatment == BooruPreviewTreatment.Hide;
        bool blurred = Treatment == BooruPreviewTreatment.Blur && !reveal;
        _picture.Effect = blurred ? (_blur ??= new BlurEffect { Radius = 22 }) : null;
        _picture.Opacity = hidden ? 0 : blurred ? .72 : 1;
        _picture.IsVisible = !hidden;
        Focusable = Treatment == BooruPreviewTreatment.Blur;
        IsTabStop = Focusable;
        _language = Texts.Language;
        string? hint = hidden ? Texts.T("booru.previewPrivacy.hidden")
            : Treatment == BooruPreviewTreatment.Blur ? Texts.T("booru.previewPrivacy.reveal") : null;
        if ((hidden || blurred) && _noticePill is null)
        {
            _noticePill = new Border
            {
                Classes = { "booru-preview-notice" }, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                Child = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false,
                    Classes = { "workspace-meta" }
                }
            };
            Children.Add(_noticePill);
        }
        if (_noticePill is { } pill)
        {
            pill.IsVisible = hidden || blurred;
            AutomationProperties.SetAccessibilityView(pill, Focusable ? AccessibilityView.Raw : AccessibilityView.Content);
            ((TextBlock)pill.Child!).Text = hint;
        }
        AutomationProperties.SetName(this, hint);
    }
}
