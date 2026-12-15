using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The host's decision and independent permission to expose the current local bytes.</summary>
internal readonly record struct LocalPreviewBinding(LocalPreviewIdentity Identity, BooruPreviewTreatment BaseDecision,
    Func<bool>? MayReveal = null, Func<CancellationToken, Task<bool>>? Authorize = null);

/// <summary>Applies the shared visual mask only to the picture. The host owns loaders, leases and other media surfaces.</summary>
internal sealed class LocalPreviewPresentation : IDisposable
{
    private readonly LocalPreviewPolicy _policy;
    private readonly Panel _container;
    private readonly Control _picture, _pointerHost, _keyboardHost;
    private readonly BooruPreviewPresentation _mask;
    private string? _originalHelp, _installedHelp, _originalName, _installedName;
    private object? _originalTip, _installedTip;
    private readonly bool _wasFocusable, _wasTabStop;
    private readonly IBrush? _originalBackground;
    private readonly bool _addedHitSurface;
    private LocalPreviewBinding _binding;
    private BooruPreviewReveal? _reveal;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "This field tracks the active request. The authorization task disposes its source in finally after cancellation has been observed.")]
    private CancellationTokenSource? _authorization;
    private object _ticket = new();
    private Point? _lastPointer;
    private Key? _keyboard;
    private bool _disposed, _detaching, _visible;
    private Action? _stopObservingVisibility;

    private LocalPreviewPresentation(LocalPreviewPolicy policy, Panel container, Control picture,
        Control pointerHost, Control keyboardHost, BooruPreviewHint hint)
    {
        _policy = policy;
        _container = container;
        _picture = picture;
        _pointerHost = pointerHost;
        _keyboardHost = keyboardHost;
        _wasFocusable = keyboardHost.Focusable;
        _wasTabStop = keyboardHost.IsTabStop;
        _originalHelp = AutomationProperties.GetHelpText(keyboardHost);
        _originalName = AutomationProperties.GetName(keyboardHost);
        _originalTip = _installedTip = ToolTip.GetTip(keyboardHost);
        if (pointerHost is Panel panel && panel.Background is null)
        {
            _originalBackground = panel.Background;
            _addedHitSurface = true;
            panel.SetCurrentValue(Panel.BackgroundProperty, Brushes.Transparent);
        }

        int index = container.Children.IndexOf(picture);
        container.Children.RemoveAt(index);
        _mask = new(picture, shortcutContext: policy.ShortcutContext, hint: hint) { IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(_mask, AccessibilityView.Raw);
        _mask.SetTreatment(BooruPreviewTreatment.Blur);
        container.Children.Insert(index, _mask);

        keyboardHost.SetCurrentValue(InputElement.FocusableProperty, true);
        keyboardHost.SetCurrentValue(InputElement.IsTabStopProperty, true);
        keyboardHost.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        keyboardHost.LostFocus += OnLostFocus;
        pointerHost.PointerMoved += OnPointerMoved;
        pointerHost.PointerExited += OnPointerExited;
        pointerHost.AttachedToVisualTree += OnAttached;
        pointerHost.DetachedFromVisualTree += OnDetached;
        UpdateHelp();
    }

    /// <summary>
    /// Bind before publishing a bitmap or video offer, and again for every replacement. The returned presentation
    /// owns no pixels when the area's policy is inactive or the host already applies a stricter decision.
    /// </summary>
    internal static LocalPreviewPresentation? Bind(LocalPreviewPresentation? current, LocalPreviewPolicy? policy,
        LocalPreviewBinding? binding, Panel container, Control picture, Control pointerHost, Control keyboardHost,
        BooruPreviewHint hint = BooruPreviewHint.Pill, string? mediaName = null)
    {
        if (binding is not { } target || policy?.Protects(target.BaseDecision) != true)
        {
            current?.Dispose();
            return null;
        }
        if (current?._policy != policy)
        {
            current?.Dispose();
            current = new(policy, container, picture, pointerHost, keyboardHost, hint);
        }
        current.Rebind(target, mediaName);
        return current;
    }

    internal Control PictureHost => _mask;
    internal bool IsPictureExposed => _mask.IsPictureExposed;
    internal object Ticket => _ticket;
    internal bool IsCurrent(object ticket) => !_disposed && ReferenceEquals(_ticket, ticket);
    internal event Action? PictureExposureChanged
    {
        add => _mask.PictureExposureChanged += value;
        remove => _mask.PictureExposureChanged -= value;
    }

    private void Rebind(LocalPreviewBinding binding, string? mediaName)
    {
        Disconnect();
        _binding = binding;
        if (mediaName is not null) UpdateMediaName(mediaName);
        _stopObservingVisibility ??= ThumbnailViewport.TrackWindow(_picture, OnVisibilityChanged, removable: true);
        Connect();
    }

    internal void UpdateMediaName(string name)
    {
        string? currentName = AutomationProperties.GetName(_keyboardHost);
        if (currentName != _installedName) _originalName = currentName;
        _installedName = name;
        _keyboardHost.SetCurrentValue(AutomationProperties.NameProperty, name);
    }

    internal void Reset()
    {
        Disconnect();
        Connect();
    }

    private bool InView => !_disposed && !_detaching && _visible && _policy.IsActive
        && _picture.IsEffectivelyVisible && _pointerHost.IsAttachedToVisualTree();

    private bool MayReveal => InView && _pointerHost.IsEffectivelyEnabled
        && TopLevel.GetTopLevel(_pointerHost) is not Window { IsActive: false }
        && _binding.MayReveal?.Invoke() == true;

    private void Connect()
    {
        if (!InView || _reveal is not null) return;
        _reveal = _policy.Scope.Subscribe(_binding.Identity, OnRequestChanged);
        _policy.Scope.InputReset += Reset;
        Texts.Changed += OnTextsChanged;
        ShortcutService.Changed += OnShortcutsChanged;
        UpdateHelp();
    }

    private void Disconnect()
    {
        _ticket = new();
        ForgetKeyboardOwner();
        _lastPointer = null;
        _mask.SetTreatment(BooruPreviewTreatment.Blur);
        CancelAuthorization();
        if (_reveal is not { } reveal) return;
        _reveal = null;
        ShortcutService.Changed -= OnShortcutsChanged;
        Texts.Changed -= OnTextsChanged;
        _policy.Scope.InputReset -= Reset;
        _policy.Scope.Unsubscribe(_binding.Identity, reveal, OnRequestChanged, _mask);
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _detaching = false;
        Connect();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _detaching = true;
        Disconnect();
    }

    private void OnVisibilityChanged(bool visible)
    {
        if (_disposed) return;
        _visible = visible;
        if (InView) Connect();
        else Disconnect();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || _reveal is null) return;
        if (!new Rect(_picture.Bounds.Size).Contains(e.GetPosition(_picture)))
        {
            OnPointerExited(sender, e);
            return;
        }
        Point position = e.GetPosition(null);
        bool moved = _lastPointer is { } previous && previous != position;
        _lastPointer = position;
        if (moved && MayReveal && !_reveal.IsPointerRequestedBy(_mask))
            _reveal.Update(_mask, pointer: true);
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        _lastPointer = null;
        _reveal?.Update(_mask, pointer: false);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_keyboardHost.IsFocused || !MayReveal || _reveal is null
            || !ShortcutService.Current.MatchesLocalPreview(e, _policy.ShortcutContext)
            || !CommandRouter.IsRoutingContextActive(_keyboardHost, e.Source)) return;
        if (!_policy.Scope.IsInitialPress(e))
        {
            if (_keyboard == e.Key) e.Handled = true;
            return;
        }
        e.Handled = true;
        ForgetKeyboardOwner();
        _keyboard = e.Key;
        _policy.Scope.TrackKeyboardOwner(e.Key, EndKeyboardReveal);
        _reveal.Update(_mask, keyboard: true);
    }

    private void ForgetKeyboardOwner()
    {
        if (_keyboard is { } key) _policy.Scope.UntrackKeyboardOwner(key, EndKeyboardReveal);
        _keyboard = null;
    }

    private void OnLostFocus(object? sender, FocusChangedEventArgs e) => EndKeyboardReveal();

    private void EndKeyboardReveal()
    {
        ForgetKeyboardOwner();
        _reveal?.Update(_mask, keyboard: false);
    }

    private void CancelAuthorization()
    {
        var pending = _authorization;
        _authorization = null;
        pending?.Cancel();
    }

    private void OnRequestChanged()
    {
        if (_reveal?.IsRequested != true || !MayReveal)
        {
            _mask.SetTreatment(BooruPreviewTreatment.Blur);
            CancelAuthorization();
            return;
        }
        CancelAuthorization();
        if (_binding.Authorize is not { } authorize)
        {
            _mask.SetTreatment(BooruPreviewTreatment.Show);
            return;
        }
        _mask.SetTreatment(BooruPreviewTreatment.Blur);
        CancellationTokenSource cancellation = new();
        _authorization = cancellation;
        object ticket = _ticket;
        OpenActions.Start(async () =>
        {
            try
            {
                bool allowed = await authorize(cancellation.Token);
                if (allowed && ReferenceEquals(_authorization, cancellation) && IsCurrent(ticket)
                    && _reveal?.IsRequested == true && MayReveal)
                    _mask.SetTreatment(BooruPreviewTreatment.Show);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_authorization, cancellation)) _authorization = null;
                cancellation.Dispose();
            }
        }, "localPreview.reveal");
    }

    private void OnTextsChanged(object? sender, EventArgs e) => UpdateHelp();

    private void OnShortcutsChanged()
    {
        Reset();
        UpdateHelp();
    }

    private void UpdateHelp()
    {
        _mask.SetTreatment(_mask.Treatment);
        string? gesture = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruRevealPreview, _policy.ShortcutContext);
        string help = gesture is null ? Texts.T("booru.previewPrivacy.revealPointer") : Texts.T("booru.previewPrivacy.reveal", gesture);
        string? currentHelp = AutomationProperties.GetHelpText(_keyboardHost);
        if (currentHelp != _installedHelp) _originalHelp = currentHelp;
        _installedHelp = string.IsNullOrEmpty(_originalHelp) ? help : _originalHelp + Environment.NewLine + help;
        _keyboardHost.SetCurrentValue(AutomationProperties.HelpTextProperty, _installedHelp);
        object? currentTip = ToolTip.GetTip(_keyboardHost);
        if (!Equals(currentTip, _installedTip)) _originalTip = currentTip;
        _installedTip = _originalTip switch
        {
            null => help,
            string text => text + Environment.NewLine + help,
            _ => _originalTip
        };
        _keyboardHost.SetCurrentValue(ToolTip.TipProperty, _installedTip);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect();
        _stopObservingVisibility?.Invoke();
        _stopObservingVisibility = null;
        _pointerHost.AttachedToVisualTree -= OnAttached;
        _pointerHost.DetachedFromVisualTree -= OnDetached;
        _pointerHost.PointerMoved -= OnPointerMoved;
        _pointerHost.PointerExited -= OnPointerExited;
        _keyboardHost.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _keyboardHost.LostFocus -= OnLostFocus;
        _keyboardHost.SetCurrentValue(InputElement.FocusableProperty, _wasFocusable);
        _keyboardHost.SetCurrentValue(InputElement.IsTabStopProperty, _wasTabStop);
        if (AutomationProperties.GetHelpText(_keyboardHost) == _installedHelp)
            _keyboardHost.SetCurrentValue(AutomationProperties.HelpTextProperty, _originalHelp);
        if (_installedName is not null && AutomationProperties.GetName(_keyboardHost) == _installedName)
            _keyboardHost.SetCurrentValue(AutomationProperties.NameProperty, _originalName);
        if (Equals(ToolTip.GetTip(_keyboardHost), _installedTip))
            _keyboardHost.SetCurrentValue(ToolTip.TipProperty, _originalTip);
        if (_addedHitSurface && _pointerHost is Panel panel)
            panel.SetCurrentValue(Panel.BackgroundProperty, _originalBackground);
        Unwrap(_container, _mask, _picture);
    }

    /// <summary>Transfer the existing child back to the host before changing which presentation owns it.</summary>
    internal static void Unwrap(Panel container, BooruPreviewPresentation mask, Control picture)
    {
        int index = container.Children.IndexOf(mask);
        container.Children.RemoveAt(index);
        ((Border)mask.Children[0]).Child = null;
        container.Children.Insert(index, picture);
    }
}
