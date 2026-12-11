using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Free text remains authoritative. Selection writes a canonical value only;
/// this control never applies a search, opens a rule scope or writes a profile.</summary>
public sealed class IdentitySuggestionBox : Ursa.Controls.AutoCompleteBox, IDisposable
{
    // The editor can end preedit before the key bubbles. Keep the tunnel decision with the event.
    private static readonly ConditionalWeakTable<KeyEventArgs, object> CompositionEscapes = new();

    internal static bool IsCompositionEscape(KeyEventArgs e) =>
        e.Key == Key.Escape && CompositionEscapes.TryGetValue(e, out _);

    internal Func<string, CancellationToken, Task<IdentitySuggestion[]>>? Candidates { get; set; }
    internal event Action<IdentitySuggestion>? CandidateAccepted;
    internal event Action<Exception?>? LoadCompleted;
    internal IdentitySuggestion? AcceptedCandidate { get; private set; }
    /// <summary>Opt-in: Enter on an open list with no highlighted suggestion closes the list and is left
    /// unhandled for the parent, which decides what free text means. Off: Enter only closes the list.</summary>
    internal bool ReleaseUnselectedEnter { get; set; }
    /// <summary>Opt-in: Tab on an open list writes the highlighted (else the first) suggestion into the editor without
    /// accepting it, see <see cref="IdentitySuggestions.TabCompletion"/>. Off: Tab only closes the list.</summary>
    internal bool TabCompletes { get; set; }
    /// <summary>Opt-in: Escape with no open list is left unhandled for the owner (a dialog's Escape policy, <c>DialogEscape</c>); an open
    /// list is still closed by it. Off: Escape is always consumed here.</summary>
    internal bool ReleaseEscape { get; set; }
    /// <summary>Keep quick-tag navigation and autocomplete out of an active composition.</summary>
    internal bool ProtectComposition { get; set; }
    /// <summary>Rows shown at most; the screen reader hint still counts every match.</summary>
    internal int VisibleLimit { get; set; } = IdentitySuggestions.VisibleLimit;
    /// <summary>Catalog key of the hint announced after each list update; formatted with the match count and the limit.</summary>
    internal string CountHelpKey { get; set; } = "suggestions.count";
    /// <summary>True while the list is populated because Up/Down opened it, not because of focus or typing.</summary>
    internal bool IsExplicitRequest { get; private set; }
    /// <summary>The suggestion Up/Down (or an exact typed match, or a preselected row) highlights in the open list, else null.</summary>
    internal IdentitySuggestion? HighlightedCandidate => IsDropDownOpen
        && (SelectionAdapter?.SelectedItem ?? SelectedItem) is IdentitySuggestion item
        && (ItemsSource?.Cast<object>().Contains(item) ?? false) ? item : null;
    /// <summary>True while the highlighted row is the one the list preselected (<see cref="IdentitySuggestion.Preselect"/>), not one
    /// the user chose with Up/Down.</summary>
    /// <summary>True while an input method composes in the editor (Enter then belongs to the composition).</summary>
    internal bool IsComposing => this.GetVisualDescendants().OfType<TextPresenter>().Any(x => !string.IsNullOrEmpty(x.PreeditText));
    internal bool IsPreselected => _preselected != null && ReferenceEquals(HighlightedCandidate, _preselected);
    /// <summary>
    /// Opt-in: the list follows the caret. Given the text and the editor's selection it returns the token the list concerns (any
    /// value with equality); a caret move (keys, a click) that changes it asks <see cref="Candidates"/> again. Null: the list only
    /// follows the text.
    /// </summary>
    internal Func<string, int, int, object?>? CaretToken { get; set; }
    /// <summary>The editor's selection (start ≤ end; both the caret without a selection), the end of the text without an editor.</summary>
    internal (int Start, int End) EditorSelection
    {
        get
        {
            int length = Text?.Length ?? 0;
            if (Editor() is not { } editor) return (length, length);
            int start = Math.Min(editor.SelectionStart, editor.SelectionEnd), end = Math.Max(editor.SelectionStart, editor.SelectionEnd);
            if (start == end) start = end = editor.CaretIndex;
            return (Math.Clamp(start, 0, length), Math.Clamp(end, 0, length));
        }
    }
    private IdentitySuggestion? _preselected;
    private object? _populatedToken;
    private (int Start, int End)? _navigationCaret;
    private TextBox? _editor;
    private CancellationTokenSource? _request;
    private int _revision;
    private bool _publishing;
    private bool _ended;
    private bool _suppressed;
    private bool _explicitListPending;
    internal bool HasSuggestionList => IsDropDownOpen || _explicitListPending;
    protected override Type StyleKeyOverride => typeof(Ursa.Controls.AutoCompleteBox);
    public IdentitySuggestionBox()
    {
        MinimumPrefixLength = 0;
        MinimumPopulateDelay = TimeSpan.Zero;
        IsTextCompletionEnabled = false;
        FilterMode = AutoCompleteFilterMode.None;
        ValueMemberBinding = new Binding(nameof(IdentitySuggestion.Value));
        ItemSelector = (text, _) => text ?? string.Empty; // Navigation never changes the draft.
        ItemTemplate = new FuncDataTemplate<IdentitySuggestion>((item, _) =>
        {
            TextBlock row = new()
            {
                Text = item?.Label, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                [ToolTip.TipProperty] = item?.Description ?? item?.Label,
                [AutomationProperties.NameProperty] = item?.Description ?? item?.Label
            };
            if (item?.GroupHeader is not { } header) return row;
            // The group label sits above its first row, inside that row: it is never a selectable item of its own.
            TextBlock label = new() { Text = header, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "workspace-meta" },
                [AutomationProperties.AccessibilityViewProperty] = AccessibilityView.Raw };
            return new StackPanel { Spacing = 2, Children = { label, row },
                [ToolTip.TipProperty] = item.Description ?? item.Label,
                [AutomationProperties.NameProperty] = header + ": " + (item.Description ?? item.Label) };
        });
        Populating += (_, e) => { e.Cancel = true; };
        // A click in an already-focused editor does not raise GotFocus or TextChanged.
        // After Escape the base control may nevertheless reopen its now-empty popup.
        // Treat that explicit editor click as a fresh request, not a revival of a
        // dismissed candidate or a captured release. Keep the normal caret gesture.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_ended || !_suppressed || !IsKeyboardFocusWithin || e.Pointer.Type != PointerType.Mouse
                || e.GetCurrentPoint(null).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
                || e.Source is not Visual visual
                || !visual.GetSelfAndVisualAncestors().OfType<TextBox>().Any(this.IsVisualAncestorOf)) return;
            int revision = _revision;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_ended || revision != _revision || !IsKeyboardFocusWithin) return;
                _suppressed = false;
                StartPopulate();
            }, Avalonia.Threading.DispatcherPriority.Input);
        }, RoutingStrategies.Tunnel);
        // Focus entering a suggestion (the popup is a logical child) is not the editor gaining focus:
        // repopulating then would clear the list under the click and fault the selection update.
        GotFocus += (_, e) =>
        {
            if (_restoringFocus || _pointerInPopup || SuggestionAt(e.Source) != null) return;
            _suppressed = false;
            int revision = _revision;
            // A cached provider can finish synchronously inside the routed focus event,
            // before the base editor finishes updating its popup/search state. Publish
            // only after that event, and never revive a request superseded by typing.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // "More…" focused the editor for its explicit list: that request is queued right behind this one and
                // would be superseded by this populate (an empty field lists nothing unless asked explicitly).
                if (!_ended && !_suppressed && !_explicitListPending && revision == _revision && IsKeyboardFocusWithin)
                    StartPopulate();
            }, Avalonia.Threading.DispatcherPriority.Input);
        };
        LostFocus += (_, e) =>
        {
            if (e.NewFocusedElement is Control next && (this.IsVisualAncestorOf(next)
                || next.DataContext is IdentitySuggestion
                || next.GetVisualAncestors().OfType<ListBoxItem>().Any(x => x.DataContext is IdentitySuggestion))) return;
            Dismiss();
        };
        TextChanged += (_, _) =>
        {
            if (_publishing) return;
            AcceptedCandidate = null; _suppressed = false; _explicitListPending = false;
            // The base control raises TextChanged before it records the new search text. Clearing the list
            // here would drop a list selection, which makes the base control write the OLD search text back
            // into the editor (and mutates the list inside a selection update). Close now, repopulate right
            // after this change has completed and before any further input is processed.
            CancelPointerGesture();
            int revision = ++_revision;
            _request?.Cancel();
            IsDropDownOpen = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (revision == _revision) StartPopulate(); },
                Avalonia.Threading.DispatcherPriority.Send);
        };
        AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        // After the list's own Up/Down handling: moving the highlight never moves the caret (it says which token is completed).
        AddHandler(KeyDownEvent, (_, _) =>
        {
            if (_navigationCaret is not { } caret) return;
            _navigationCaret = null;
            if (EditorSelection != caret) PlaceCaret(caret.Start, caret.End);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (SelectionAdapter != null) SelectionAdapter.Commit -= OnCommit;
        base.OnApplyTemplate(e);
        if (SelectionAdapter != null) SelectionAdapter.Commit += OnCommit;
        AttachPopupPointer(e.NameScope.Find<SelectingItemsControl>("PART_SelectingItemsControl"));
        if (_editor != null) _editor.PropertyChanged -= OnEditorProperty;
        _editor = e.NameScope.Find<TextBox>("PART_TextBox");
        if (_editor != null) _editor.PropertyChanged += OnEditorProperty;
    }
    internal TextBox? Editor() => _editor ?? this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
    internal string? DraftText => Editor() is { } editor ? editor.Text : Text;
