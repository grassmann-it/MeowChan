using System;
using Avalonia;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Gives one control a context menu from a <see cref="ContextMenuBuilder"/>: a right-click opens it at the pointer, the Menu key,
/// Shift+F10 and the configurable context-open command open it under the control, the menu is composed fresh at every opening (so
/// its checked entries and texts are current), it is the control's menu only while it is open (so Escape closes it with the other
/// shell popups) and the keyboard focus returns to where it was when it closes.
/// </summary>
internal sealed class ContextMenuHost : IDisposable
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, ContextMenuHost> Installed = new();
    private static readonly TimeSpan PairedRequestWindow = TimeSpan.FromMilliseconds(400);

    private readonly Control _origin;
    private readonly Func<ContextMenu?> _compose;
    private readonly Func<Control>? _resolveOrigin;
    private readonly Func<object?, bool>? _acceptSource;
    private readonly bool _toggle;
    private readonly PlacementMode _placement;
    private readonly Button? _toggleAnchor;
    private readonly bool _allowNativeContextKey;
    private readonly bool _allowNativeContextPointer;
    private readonly bool _allowItemControls;
    private readonly bool _macControlClick;
    private readonly Func<object?, bool>? _openOnPress;
    private readonly PressOpenedContextGate? _pressContext;
    private MouseButton _contextButton;
    private Control? _openOn;
    private readonly Action? _fallbackFocus;
    private ContextMenu? _menu;
    private DateTime _lastKeyOpen = DateTime.MinValue;
    private bool _disposed;

    /// <param name="origin">The control the menu belongs to; focus returns to it.</param>
    /// <param name="compose">Composes the menu for this opening; null (or an empty composition) opens nothing.</param>
    /// <param name="fallbackFocus">Where focus goes when neither the previous focus nor the origin can take it any more.</param>
    /// <param name="resolveOrigin">Optional: the control the menu opens on for this opening (a sibling when <paramref name="origin"/> is not on the screen,
    /// for example a button that moved under "More"); the handlers stay on <paramref name="origin"/>.</param>
    /// <param name="acceptSource">Optional: whether this source belongs to the surface rather than to a child with its own actions.</param>
    /// <param name="toggle">Whether explicit activations toggle a button menu on the same anchor.</param>
    /// <param name="allowNativeContextKey">Whether the origin owns the menu gesture even when it is normally a native input.</param>
    /// <param name="toggleAnchor">A separate toggle button for the origin's menu, such as a button inside a card.</param>
    /// <param name="placement">Placement for keyboard activation and button menus, relative to their anchor.</param>
    internal ContextMenuHost(Control origin, Func<ContextMenuBuilder?> compose, Action? fallbackFocus = null, Func<Control>? resolveOrigin = null,
        Func<object?, bool>? acceptSource = null, bool toggle = false, bool allowNativeContextKey = false, Button? toggleAnchor = null,
        PlacementMode placement = PlacementMode.BottomEdgeAlignedLeft, bool macControlClick = true)
        : this(origin, () => compose()?.Build(), fallbackFocus, resolveOrigin, acceptSource, toggle, allowNativeContextKey, toggleAnchor,
            placement, false, macControlClick: macControlClick)
    {
        ArgumentNullException.ThrowIfNull(compose);
    }

    internal static ContextMenuHost ForMedia(Control origin, Func<ContextMenu?> compose, Action? fallbackFocus = null,
        Func<Control>? resolveOrigin = null, Func<object?, bool>? acceptSource = null, bool allowItemControls = false,
        Func<object?, bool>? openOnPress = null, bool allowNativeContext = false, bool toggle = false, PlacementMode placement = PlacementMode.BottomEdgeAlignedLeft) =>
        new(origin, compose, fallbackFocus, resolveOrigin, acceptSource, toggle, allowNativeContext, null,
            placement, allowItemControls, openOnPress, allowNativeContext);

    internal static void InstallForMedia(Control origin, Func<ContextMenu?> compose, Action? fallbackFocus = null,
        Func<Control>? resolveOrigin = null, Func<object?, bool>? acceptSource = null, bool toggle = false)
    {
        origin.AttachedToVisualTree += (_, _) => Install();
        if (origin.IsAttachedToVisualTree()) Install();

        void Install()
        {
            Uninstall(origin);
            Installed.GetValue(origin, control => ForMedia(control, compose, fallbackFocus, resolveOrigin, acceptSource, toggle: toggle));
            origin.DetachedFromVisualTree += UninstallOnDetach;
        }
    }

    internal static ContextMenuHost? InstalledOn(Control origin) =>
        Installed.TryGetValue(origin, out ContextMenuHost? host) ? host : null;

    private ContextMenuHost(Control origin, Func<ContextMenu?> compose, Action? fallbackFocus, Func<Control>? resolveOrigin,
        Func<object?, bool>? acceptSource, bool toggle, bool allowNativeContextKey, Button? toggleAnchor, PlacementMode placement,
        bool allowItemControls, Func<object?, bool>? openOnPress = null, bool allowNativeContextPointer = false, bool macControlClick = true)
    {
        _toggle = toggle;
        _placement = placement;
        _toggleAnchor = toggleAnchor;
        _allowNativeContextKey = allowNativeContextKey;
        _allowNativeContextPointer = allowNativeContextPointer;
        _allowItemControls = allowItemControls;
        _macControlClick = macControlClick;
        _openOnPress = openOnPress;
        _pressContext = openOnPress == null ? null : new();
        _resolveOrigin = resolveOrigin;
        _acceptSource = acceptSource;
        _origin = origin ?? throw new ArgumentNullException(nameof(origin));
        _compose = compose ?? throw new ArgumentNullException(nameof(compose));
        _fallbackFocus = fallbackFocus;
        // A list or table takes the key in the tunnel phase: its focused item or row consumes Enter, Space, Home, End and the arrows before a bubble
        // handler of the list sees them. A surface that owns context presses also takes the key before its children.
        // Other origins let a child with its own menu keep the key in the bubble phase.
        origin.AddHandler(InputElement.KeyDownEvent, OnKeyDown,
            origin is ListBox or DataGrid || allowNativeContextKey || openOnPress != null ? RoutingStrategies.Tunnel : RoutingStrategies.Bubble);
        origin.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        origin.AddHandler(Control.ContextRequestedEvent, OnContextRequested, RoutingStrategies.Bubble);
        if (openOnPress != null)
        {
            origin.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            origin.AddHandler(Control.ContextRequestedEvent, OnPressContextRequested, RoutingStrategies.Tunnel);
        }
        // A card/row can be rebuilt while its popup is open (Booru paging, archive refresh, virtualized lists).
        // Close before the detached control can leave a menu whose buttons still point at the old row.
        origin.DetachedFromVisualTree += OnOriginDetached;
    }

    /// <summary>The menu that is open now, if any.</summary>
    internal ContextMenu? OpenMenu => _menu is { IsOpen: true } ? _menu : null;

    internal static ContextMenuHost Install(Control origin, Func<ContextMenuBuilder?> compose,
        Action? fallbackFocus = null, bool toggle = false, Button? toggleAnchor = null)
    {
        Uninstall(origin);
        ContextMenuHost host = Installed.GetValue(origin, control => new ContextMenuHost(control, compose, fallbackFocus,
            toggle: toggle, toggleAnchor: toggleAnchor));
        origin.DetachedFromVisualTree += UninstallOnDetach;
        return host;
    }

    internal static void Uninstall(Control origin)
    {
        origin.DetachedFromVisualTree -= UninstallOnDetach;
        if (Installed.TryGetValue(origin, out ContextMenuHost? host)) host.Dispose();
        Installed.Remove(origin);
    }

    private static void UninstallOnDetach(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control origin) Uninstall(origin);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        _pressContext?.Reset();
        if (_disposed || e.Handled || ShortcutService.IsCapturing || _acceptSource?.Invoke(e.Source) == false) return;
        if (!(_allowNativeContextKey ? IsMenuGesture(e) : ContextClick.IsKey(e))) return;
        // In the tunnel phase an interactive part of a row (a nested button or text field) keeps the key.
        if (!_allowItemControls && _origin is (ListBox or DataGrid) && ItemActivation.IsOwnedByInteractivePart(e.Source, _origin)) return;
        _lastKeyOpen = DateTime.UtcNow;
        e.Handled = true;
        if (!_toggle && OpenMenu != null) return;
        Activate(atPointer: false);
        ContextClick.ConsumeOpeningKeyRelease(OpenMenu, e.Key, TopLevel.GetTopLevel(_origin) ?? _origin);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressContext?.BeginPress();
        if (_disposed || _acceptSource?.Invoke(e.Source) == false || !_allowItemControls && ItemActivation.IsOwnedByInteractivePart(e.Source, _origin)
            || !_allowNativeContextPointer && MediaMenuPresenter.IsNativeTextSource(e.Source)) return;
        if (_pressContext is { } gate && ContextClick.IsPress(e, _origin) && _openOnPress?.Invoke(e.Source) == true)
        {
            e.Handled = true;
            _contextButton = ContextClick.Button(e, _origin);
            Show(atPointer: true);
            if (OpenMenu != null) gate.MenuOpenedByPress(_contextButton);
            return;
        }
        if (_macControlClick) ContextClick.RequestOnMacControlPress(e, _origin);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressContext is not { IsPending: true } gate || e.InitialPressMouseButton != _contextButton) return;
        gate.Released(e.InitialPressMouseButton);
        // A macOS Control-click must not release into a picture's primary action.
        if (_contextButton == MouseButton.Left) e.Handled = true;
    }

    private void OnPressContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.TryGetPosition(_origin, out _) && _pressContext?.TryConsume() == true)
            e.Handled = true;
        else if (_openOnPress?.Invoke(e.Source) == true)
            OnContextRequested(sender, e);
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_disposed || e.Handled || _acceptSource?.Invoke(e.Source) == false) return;
        if (!_allowItemControls && _origin is (ListBox or DataGrid) && ItemActivation.IsOwnedByInteractivePart(e.Source, _origin)) return;
        bool positioned = e.TryGetPosition(_origin, out _);
        if ((positioned ? !_allowNativeContextPointer : !_allowNativeContextKey) && MediaMenuPresenter.IsNativeTextSource(e.Source)) return;
        e.Handled = true;
        if (!positioned && (_toggle ? DateTime.UtcNow - _lastKeyOpen < PairedRequestWindow : OpenMenu != null)) return;
        Activate(atPointer: positioned);
    }

    internal void Activate(bool atPointer = false)
    {
        Control origin = _resolveOrigin?.Invoke() ?? _origin;
        if (_toggle && ReferenceEquals(_openOn, origin) && OpenMenu != null) { Close(); return; }
        if (_toggle && (_toggleAnchor ?? origin as Button) is { } anchor && PopupToggle.ConsumeActivation(anchor)) return;
        Show(atPointer);
    }

    /// <summary>Opens the menu on the origin: at the pointer, or under the control for the keyboard.</summary>
    internal void Show(bool atPointer = false)
    {
        Control origin = _resolveOrigin?.Invoke() ?? _origin;
        if (_disposed || !origin.IsAttachedToVisualTree() || !origin.IsEffectivelyVisible || !origin.IsEffectivelyEnabled) return;
        Close();
        ContextMenu? menu = _compose();
        if (menu == null) return;
        object? previousFocus = TopLevel.GetTopLevel(origin)?.FocusManager?.GetFocusedElement();
        if (!atPointer)
        {
            menu.Placement = _placement;
            if (_toggleAnchor is not null) menu.PlacementTarget = _toggleAnchor;
        }
        _menu = menu;
        _openOn = origin;
        origin.ContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_menu, menu))
            {
                if (ReferenceEquals(origin.ContextMenu, menu)) origin.ContextMenu = null;
                _menu = null;
            }
            NavigationMethod method = WorkspaceFocusInput.Current;
            if (method == NavigationMethod.Unspecified)
                method = atPointer ? NavigationMethod.Pointer : NavigationMethod.Tab;
            RestoreFocus(menu, previousFocus as Control, origin, method);
        };
        if (_toggle)
        {
            if ((_toggleAnchor ?? origin as Button) is { } button) PopupToggle.Track(button, menu);
            menu.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (!PopupToggle.CanToggleMenuFromKey(menu, e)) return;
                if (!IsMenuGesture(e)) return;
                _lastKeyOpen = DateTime.UtcNow;
                e.Handled = true;
                Close();
            }, RoutingStrategies.Tunnel);
        }
        menu.Open(origin);
    }

    private static bool IsMenuGesture(KeyEventArgs e) => e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None
        || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift || ShortcutService.Current.Matches(e, "menu.context-open");

    private void OnOriginDetached(object? sender, VisualTreeAttachmentEventArgs e) => Close();

    /// <summary>Closes the open menu, if any.</summary>
    internal void Close()
    {
        ContextMenu? previous = _menu;
        if (previous == null) return;
        _menu = null;
        previous.Close();
        Control openOn = _openOn ?? _origin;
        if (ReferenceEquals(openOn.ContextMenu, previous)) openOn.ContextMenu = null;
    }

    private void RestoreFocus(ContextMenu menu, Control? previous, Control origin, NavigationMethod method)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // A newer menu, or a window or page that the chosen entry opened, owns the focus now.
            if (_disposed || _menu != null || menu.IsOpen) return;
            TopLevel? top = TopLevel.GetTopLevel(origin);
            if (top is Window owner && owner.OwnedWindows.Any(window => window.IsVisible)) return;
            static bool Usable(Control? control) => control is { Focusable: true } && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;
            // Focus held by something else that can take it (the page an entry opened) stays; focus left in the closed menu returns.
            object? focused = top?.FocusManager?.GetFocusedElement();
            if (focused is Control current && Usable(current) && !current.GetSelfAndVisualAncestors().OfType<ContextMenu>().Any()) return;
            if (Usable(previous) && previous!.Focus(method)) return;
            if (Usable(origin) && origin.Focus(method)) return;
            _fallbackFocus?.Invoke();
        }, DispatcherPriority.Background);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
        _origin.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _origin.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
        _origin.RemoveHandler(InputElement.PointerReleasedEvent, OnPointerReleased);
        _origin.RemoveHandler(Control.ContextRequestedEvent, OnContextRequested);
        _origin.RemoveHandler(Control.ContextRequestedEvent, OnPressContextRequested);
        _origin.DetachedFromVisualTree -= OnOriginDetached;
    }
}
