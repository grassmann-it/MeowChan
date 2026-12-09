using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// How a masked preview says why and how to reveal it (booru-design-final 3.4). <see cref="Pill"/>: the sentence on the picture (pages
/// outside Booru). <see cref="Full"/>: the Booru stage's chip with an icon, the reason and the reveal key as a key cap; a hidden preview gets
/// "Open content rules". <see cref="Badge"/>: Booru tiles, list rows and the Details panel show an eye badge in the corner only, the sentence
/// is their tooltip and name.
/// </summary>
internal enum BooruPreviewHint { Pill, Full, Badge }

/// <summary>Momentary reveal requests for one result, shared by its attached presentations.</summary>
internal sealed class BooruPreviewReveal
{
    private BooruPreviewPresentation? _pointer, _keyboard;
    internal bool IsRequested => _pointer is not null || _keyboard is not null;
    internal bool HasListeners => Changed is not null;
    internal event Action? Changed;

    internal bool IsPointerRequestedBy(BooruPreviewPresentation owner) => _pointer == owner;

    internal void Update(BooruPreviewPresentation owner, bool? pointer = null, bool? keyboard = null)
    {
        bool wasRequested = IsRequested;
        UpdateOwner(ref _pointer, owner, pointer);
        UpdateOwner(ref _keyboard, owner, keyboard);
        if (IsRequested != wasRequested) Changed?.Invoke();
    }

    private static void UpdateOwner(ref BooruPreviewPresentation? current, BooruPreviewPresentation owner, bool? requested)
    {
        if (requested == true) current = owner;
        else if (requested == false && current == owner) current = null;
    }
}

/// <summary>Shares the reveal within a workbench and its viewer, scoped to a post in one search revision.</summary>
internal sealed class BooruPreviewRevealScope
{
    private readonly Dictionary<(BooruResultRevision Revision, BooruPostKey Post), BooruPreviewReveal> _results = new();

    internal BooruPreviewReveal Subscribe((BooruResultRevision, BooruPostKey) result, Action changed)
    {
        if (!_results.TryGetValue(result, out BooruPreviewReveal? reveal))
            _results.Add(result, reveal = new());
        reveal.Changed += changed;
        return reveal;
    }

    internal void Unsubscribe((BooruResultRevision, BooruPostKey) result, Action changed, BooruPreviewPresentation owner)
    {
        BooruPreviewReveal reveal = _results[result];
        reveal.Changed -= changed;
        if (!reveal.HasListeners) _results.Remove(result);
        reveal.Update(owner, pointer: false, keyboard: false);
    }
}

/// <summary>Masks only the child picture. The caller still owns permission and must rebind the presentation with its target.</summary>
internal sealed class BooruPreviewPresentation : Panel
{
    private const double NarrowStage = 480;
    private const char KeyMarker = '\uE000';
    private BlurEffect? _blur;
    private readonly Border _picture;
    private readonly BooruPreviewHint _hint;
    private Border? _noticePill;
    private Border? _chip;
    private TextBlock? _reason, _before, _after, _key;
    private Border? _keyCap;
    private StackPanel? _hiddenHost;
    private Button? _openRules;
    private Border? _badge;
    private bool _narrow;
    private readonly Func<bool>? _canReveal;
    private readonly Func<Task<bool>>? _authorizeReveal;
    private readonly string _shortcutContext;
    private readonly Control? _pointerHost;
    private long _revealRevision;
    private long _shortcutRevision;
    private bool? _revealApproved;
    private Key? _revealKey;
    private readonly BooruPreviewReveal _localReveal = new();
    private BooruPreviewReveal? _sharedReveal;
    private (BooruResultRevision, BooruPostKey)? _revealResult;
    private Point? _lastPointer;
    private Window? _window;
    private string? _language;

    internal BooruPreviewPresentation(Control preview, Func<bool>? canReveal = null, Func<Task<bool>>? authorizeReveal = null,
        string shortcutContext = "booru", BooruPreviewHint hint = BooruPreviewHint.Pill, Control? pointerHost = null)
    {
        _hint = hint;
        _canReveal = canReveal;
        _authorizeReveal = authorizeReveal;
        _shortcutContext = shortcutContext;
        _pointerHost = pointerHost;
        _localReveal.Changed += Apply;
        if (pointerHost is not null)
        {
            pointerHost.PointerMoved += (_, e) => TrackPointer(e);
            pointerHost.PointerExited += (_, _) => EndPointerReveal();
        }
        Classes.Add("booru-preview-blur");
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _picture = new() { Child = preview };
        Children.Add(_picture);
        if (hint == BooruPreviewHint.Full)
            SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < NarrowStage;
                if (narrow == _narrow) return;
                _narrow = narrow;
                Apply();
            };
        Apply();
    }

    internal BooruPreviewTreatment Treatment { get; private set; }
    internal BooruPreviewHint Hint => _hint;
    internal bool IsPictureExposed { get; private set; }
    internal event Action? PictureExposureChanged;
    internal BooruPreviewRevealScope? RevealScope { get; set; }
    private BooruPreviewReveal Reveal => _sharedReveal ?? _localReveal;

    /// <summary>Full hint: why the preview is blurred ("Questionable" in the warning tone, or "Preview privacy"); null names no reason.</summary>
    internal Func<(string Text, bool Warning)?>? BlurReason { get; set; }

    /// <summary>Full hint: the content rules (the shield's command) for a hidden preview; without it the placeholder offers no action.</summary>
    internal Action? OpenContentRules { get; set; }

    /// <summary>The sentence the hint says (name and tooltip), for tests and the stage's help.</summary>
    internal string? HintText => AutomationProperties.GetName(this);

    internal void SetResultTreatment(BooruResultRevision revision, BooruPostKey post, BooruPreviewTreatment treatment,
        bool resetReveal = false)
    {
        var result = (revision, post);
        bool rebound = _revealResult != result;
        if (rebound)
        {
            DisconnectReveal();
            _revealResult = result;
        }
        SetTreatment(treatment, resetReveal || rebound);
    }

    internal void SetTreatment(BooruPreviewTreatment treatment, bool resetReveal = false)
    {
        bool unchanged = Treatment == treatment && !resetReveal;
        if (unchanged && _shortcutRevision == ShortcutService.Revision && string.Equals(_language, Texts.Language, StringComparison.Ordinal)) return;
        if (!unchanged)
        {
            // A held key must be released before it can reveal a different preview.
            _lastPointer = null;
            if (Treatment != treatment) DisconnectReveal();
            Treatment = treatment;
            Reveal.Update(this, pointer: false, keyboard: false);
            ConnectReveal();
        }
        Apply();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointerHost is null) TrackPointer(e);
    }

    private void TrackPointer(PointerEventArgs e)
    {
        if (Treatment != BooruPreviewTreatment.Blur || e.Pointer.Type != PointerType.Mouse) return;
        Point position = e.GetPosition(this);
        if (_lastPointer is { } previous && previous != position && !Reveal.IsPointerRequestedBy(this) && CanRequestReveal())
            Reveal.Update(this, pointer: true);
        _lastPointer = position;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_pointerHost is null) EndPointerReveal();
    }

    private void EndPointerReveal()
    {
        _lastPointer = null;
        Reveal.Update(this, pointer: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsFocused) TryRevealKeyDown(e);
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        RevealKeyUp(e);
        base.OnKeyUp(e);
    }

    internal bool TryRevealKeyDown(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || Treatment != BooruPreviewTreatment.Blur
            || !ShortcutService.Current.Matches(e, CommandCatalog.BooruRevealPreview, _shortcutContext)) return false;
        e.Handled = true;
        if (_revealKey is null)
        {
            _revealKey = e.Key;
            if (CanRequestReveal()) Reveal.Update(this, keyboard: true);
        }
        return true;
    }

    internal void RevealKeyUp(KeyEventArgs e)
    {
        if (_revealKey != e.Key) return;
        EndKeyboardReveal();
        e.Handled = true;
    }

    internal void EndKeyboardReveal()
    {
        _revealKey = null;
        Reveal.Update(this, keyboard: false);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        EndKeyboardReveal();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
        ConnectReveal();
        if (_sharedReveal?.IsRequested == true) Apply();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _revealKey = null;
        _lastPointer = null;
        Reveal.Update(this, pointer: false, keyboard: false);
    }

    private void ConnectReveal()
    {
        if (_sharedReveal is null && Treatment == BooruPreviewTreatment.Blur && this.IsAttachedToVisualTree()
            && RevealScope is { } scope && _revealResult is { } result)
            _sharedReveal = scope.Subscribe(result, Apply);
    }

    private void DisconnectReveal()
    {
        if (_sharedReveal is null) return;
        _sharedReveal = null;
        RevealScope!.Unsubscribe(_revealResult!.Value, Apply, this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        DisconnectReveal();
        _revealKey = null;
        _lastPointer = null;
        _localReveal.Update(this, pointer: false, keyboard: false);
        Apply();
        base.OnDetachedFromVisualTree(e);
    }

    private bool CanRequestReveal() => _sharedReveal is null || IsEffectivelyVisible && _canReveal?.Invoke() != false;

    private void Apply()
    {
        bool requested = Treatment == BooruPreviewTreatment.Blur && Reveal.IsRequested && _canReveal?.Invoke() != false;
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
        Focusable = Treatment == BooruPreviewTreatment.Blur && IsHitTestVisible;
        IsTabStop = Focusable;
        _language = Texts.Language;
        _shortcutRevision = ShortcutService.Revision;
        string? hint = hidden ? Texts.T("booru.previewPrivacy.hidden")
            : Treatment == BooruPreviewTreatment.Blur ? RevealHint() : null;
        (string Text, bool Warning)? reason = blurred && _hint == BooruPreviewHint.Full ? BlurReason?.Invoke() : null;
        string? name = reason is { } why && hint is not null ? why.Text + " · " + hint : hint;
        switch (_hint)
        {
            case BooruPreviewHint.Full:
                PresentChip(blurred, reason);
                PresentHidden(hidden, hint);
                break;
            case BooruPreviewHint.Badge:
                PresentBadge(hidden || blurred);
                break;
            default:
                PresentPill(hidden, blurred, hint);
                break;
        }
        AutomationProperties.SetName(this, name);
        // A tile's badge says nothing itself: the sentence is the tooltip (for a hidden tile too).
        ToolTip.SetTip(this, blurred || hidden && _hint == BooruPreviewHint.Badge ? name : null);
        bool exposed = !hidden && !blurred;
        if (IsPictureExposed != exposed)
        {
            IsPictureExposed = exposed;
            PictureExposureChanged?.Invoke();
        }
    }

    private void PresentPill(bool hidden, bool blurred, string? hint)
    {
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
    }

    /// <summary>The stage's chip: eye-off, the reason, then the way to reveal with the key as a key cap; below 480 DIP icon and key only.</summary>
    private void PresentChip(bool blurred, (string Text, bool Warning)? reason)
    {
        if (blurred && _chip is null)
        {
            _reason = new TextBlock { Name = "BooruPreviewReason", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
            _before = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            _key = new TextBlock();
            _keyCap = new Border { Classes = { KeyCapText.CapClass }, Child = _key, VerticalAlignment = VerticalAlignment.Center };
            _after = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            _chip = new Border
            {
                Name = "BooruPreviewChip", Classes = { "booru-preview-notice", "booru-preview-chip" }, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center,
                    Children = { CommandBindings.IconFromKey("eye-off", 16, deferMask: true), _reason, _before, _keyCap, _after }
                }
            };
            // The presentation itself carries the whole sentence as its name; the chip's parts are only drawn.
            AutomationProperties.SetAccessibilityView(_chip, AccessibilityView.Raw);
            Children.Add(_chip);
        }
        if (_chip is null) return;
        _chip.IsVisible = blurred;
        if (!blurred) return;
        string? keys = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruRevealPreview, _shortcutContext);
        string way = keys is null ? Texts.T("booru.previewPrivacy.revealPointer") : Texts.T("booru.previewPrivacy.reveal", KeyMarker.ToString());
        int marker = way.IndexOf(KeyMarker);
        _before!.Text = (marker < 0 ? way : way[..marker]).TrimEnd();
        _after!.Text = marker < 0 ? null : way[(marker + 1)..].TrimStart();
        _key!.Text = keys;
        _keyCap!.IsVisible = keys is not null;
        _reason!.Text = reason?.Text;
        _reason.Classes.Set("workspace-warning", reason?.Warning == true);
        _reason.IsVisible = reason is not null && !_narrow;
        // Below 480 DIP of stage width only the icon and the key cap remain; the name keeps the whole sentence.
        _before.IsVisible = !_narrow && !string.IsNullOrEmpty(_before.Text);
        _after.IsVisible = !_narrow && !string.IsNullOrEmpty(_after.Text);
    }

    /// <summary>A hidden preview on the stage: no picture, "Preview hidden" and "Open content rules" (the shield's command).</summary>
    private void PresentHidden(bool hidden, string? hint)
    {
        if (hidden && _hiddenHost is null)
        {
            _openRules = new Button { Name = "BooruPreviewOpenRules", HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(_openRules, _openRules.Name);
            CommandBindings.EnsureIconBeforeText(_openRules, "shield", wrapLabel: true);
            _openRules.Click += (_, _) => OpenContentRules?.Invoke();
            _hiddenHost = new StackPanel
            {
                Name = "BooruPreviewHidden", Spacing = WorkspaceMetrics.Space8, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Classes = { "workspace-meta" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap }, _openRules }
            };
            Children.Add(_hiddenHost);
        }
        if (_hiddenHost is null) return;
        _hiddenHost.IsVisible = hidden;
        ((TextBlock)_hiddenHost.Children[0]).Text = hint;
        _openRules!.Content = Texts.T("booru.preview.openRules");
        _openRules.IsVisible = OpenContentRules is not null;
    }

    /// <summary>Tiles, list rows and the Details panel: an eye badge in the corner, the sentence only in tooltip and name.</summary>
    private void PresentBadge(bool shown)
    {
        if (shown && _badge is null)
        {
            _badge = new Border
            {
                Name = "BooruPreviewBadge", Classes = { "booru-preview-badge" }, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(WorkspaceMetrics.Space4), Padding = new Thickness(WorkspaceMetrics.Space2),
                Child = CommandBindings.IconFromKey("eye-off", 14, deferMask: true)
            };
            BooruGalleryPanel.ApplyOverlaySurface(_badge);
            AutomationProperties.SetAccessibilityView(_badge, AccessibilityView.Raw);
            Children.Add(_badge);
        }
        if (_badge is not null) _badge.IsVisible = shown;
    }

    private string RevealHint() => CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruRevealPreview, _shortcutContext) is { } keys
        ? Texts.T("booru.previewPrivacy.reveal", keys)
        : Texts.T("booru.previewPrivacy.revealPointer");
}
