using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

internal sealed record InlineLinkTarget(string Text, string Hint, object Identity, Action<Control, bool> Activated,
    Func<Control, ContextMenuBuilder?>? Menu = null);

/// <summary>Text-sized link that shares its left press with a dock header's drag gesture.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The menu host closes on visual detach and lives with the link's input handlers.")]
internal sealed class InlineLinkText : TrimTipTextBlock
{
    private readonly ContextMenuHost _menu;
    private InlineLinkTarget? _target;
    private (IPointer Pointer, MouseButton Button, Point Start, bool Alternate)? _press;

    public InlineLinkText()
    {
        MaxLines = 1;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        _menu = new ContextMenuHost(this, () => _target?.Menu?.Invoke(this),
            acceptSource: _ => _target?.Menu != null);
        AddHandler(PointerPressedEvent, OnPress, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMove, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnRelease, RoutingStrategies.Bubble, handledEventsToo: true);
        PointerCaptureLost += (_, _) => CancelPress();
        DetachedFromVisualTree += (_, _) => CancelPress();
    }

    internal bool IsLink => _target != null;

    internal void Present(InlineLinkTarget? target, string? plainText = null, string? tooltip = null)
    {
        bool changed = !Equals(_target?.Identity, target?.Identity) || _target?.Text != target?.Text;
        _target = target;
        if (changed)
        {
            CancelPress();
            _menu.Close();
        }
        Text = target?.Text ?? plainText;
        TipSuffix = target?.Hint;
        FixedTip = tooltip;
        if (string.IsNullOrEmpty(Text)) ToolTip.SetTip(this, null);
        AutomationProperties.SetName(this, Text);
        AutomationProperties.SetHelpText(this, target?.Hint);
        Classes.Set("workspace-inline-link", IsLink);
        Focusable = IsTabStop = IsLink;
    }

    internal static bool Owns(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().Any(node => node is InlineLinkText { IsLink: true });

    internal static bool WithinClickDistance(Point start, Point end) => new Vector(end.X - start.X, end.Y - start.Y).Length < WorkspaceMetrics.DragStartDistance;

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (!IsLink || !IsEffectivelyEnabled) return;
        PointerUpdateKind kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.MiddleButtonPressed)) return;
        KeyModifiers primary = ContextClick.IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((e.KeyModifiers & ~primary) != 0) return;
        CancelPress();
        bool middle = kind == PointerUpdateKind.MiddleButtonPressed;
        _press = (e.Pointer, middle ? MouseButton.Middle : MouseButton.Left, e.GetPosition(TopLevel.GetTopLevel(this)),
            middle || e.KeyModifiers == primary);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (_press is { } press && press.Pointer == e.Pointer && !WithinClickDistance(press.Start, e.GetPosition(TopLevel.GetTopLevel(this))))
            CancelPress();
    }

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_press is not { } press || press.Pointer != e.Pointer || press.Button != e.InitialPressMouseButton) return;
        bool activate = !e.Handled && WithinClickDistance(press.Start, e.GetPosition(TopLevel.GetTopLevel(this)))
            && new Rect(Bounds.Size).Contains(e.GetPosition(this));
        CancelPress();
        e.Handled = true;
        if (activate) Activate(press.Alternate);
    }

    private void CancelPress()
    {
        IPointer? pointer = _press?.Pointer;
        _press = null;
        if (pointer != null && ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !IsLink || ShortcutService.IsCapturing || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        Activate(false);
    }

    private void Activate(bool alternate)
    {
        if (CommandRouter.IsRoutingContextActive(this, this)) _target?.Activated(this, alternate);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LinkPeer(this);

    private sealed class LinkPeer(InlineLinkText owner) : ControlAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            owner.IsLink ? AutomationControlType.Hyperlink : AutomationControlType.Text;

        public void Invoke()
        {
            InlineLinkTarget? target = owner._target;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(target, owner._target)) owner.Activate(false);
            });
        }
    }
}

internal sealed class InlineLinkRow : Grid
{
    private readonly InlineLinkText _prefix = new();
    private readonly TextBlock _prefixSeparator = Separator();
    private readonly InlineLinkText _first = new();
    private readonly InlineLinkText _second = new();
    private readonly TextBlock _separator = Separator();

    public InlineLinkRow()
    {
        ColumnDefinitions = new("Auto,Auto,Auto,Auto,*");
        _prefix.Classes.Add("workspace-meta");
        _first.Classes.Add("workspace-meta");
        _second.Classes.Add("workspace-meta");
        ClipToBounds = true;
        Children.Add(_prefix);
        SetColumn(_prefixSeparator, 1);
        Children.Add(_prefixSeparator);
        SetColumn(_first, 2);
        Children.Add(_first);
        SetColumn(_separator, 3);
        Children.Add(_separator);
        SetColumn(_second, 4);
        Children.Add(_second);
        Present(null, null);
    }

    internal void Present(InlineLinkTarget? first, InlineLinkTarget? second, string? secondText = null, InlineLinkTarget? prefix = null,
        string? prefixText = null)
    {
        _prefix.Present(prefix, prefixText);
        _first.Present(first);
        _second.Present(second, secondText);
        _first.IsVisible = first != null;
        _second.IsVisible = !string.IsNullOrEmpty(_second.Text);
        _prefix.IsVisible = !string.IsNullOrEmpty(_prefix.Text);
        _prefixSeparator.IsVisible = _prefix.IsVisible && (_first.IsVisible || _second.IsVisible);
        _separator.IsVisible = _first.IsVisible && _second.IsVisible;
        IsVisible = _prefix.IsVisible || _first.IsVisible || _second.IsVisible;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Keep a provider's unusually long board identifier from taking the whole line.
        _first.MaxWidth = _second.IsVisible ? Math.Floor(availableSize.Width / 2) : availableSize.Width;
        _prefix.MaxWidth = Math.Floor(availableSize.Width / 3);
        return base.MeasureOverride(availableSize);
    }

    private static TextBlock Separator() => new()
        { Text = " · ", Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center };
}
