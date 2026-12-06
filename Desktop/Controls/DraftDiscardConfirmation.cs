using System;
using System.Linq;
using System.Windows.Input;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using Ursa.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Explicit destructive-action surface, bound to a captured draft identity by the caller.</summary>
internal sealed class DraftDiscardConfirmation
{
    private readonly Button _trigger;
    private readonly DraftPopConfirm _surface;
    private Func<Task>? _confirm;
    private Func<bool>? _context;
    private Func<Control?>? _completedFocus;
    private long _generation;
    internal bool IsOpen => _surface.IsDropdownOpen;
    internal event Action? Closed;
    internal DraftDiscardConfirmation(Button trigger)
    {
        _trigger = trigger;
        _surface = new DraftPopConfirm { TriggerMode = (PopConfirmTriggerMode)0, HandleAsyncCommand = false,
            Placement = PlacementMode.Top, MaxWidth = 440 };
        if (trigger.Parent is Panel parent)
        {
            int index = parent.Children.IndexOf(trigger); parent.Children.RemoveAt(index);
            _surface.Content = trigger; parent.Children.Insert(index, _surface);
        }
        _surface.ConfirmCommand = new CallbackCommand(ConfirmAsync);
        _surface.CancelCommand = new CallbackCommand(() => { Close(true); return Task.CompletedTask; });
        _surface.PropertyChanged += (_, e) =>
        {
            if (e.Property != PopConfirm.IsDropdownOpenProperty) return;
            if (IsOpen)
            {
                NavigationMethod openMethod = WorkspaceFocusInput.ForTransfer(_trigger);
                Dispatcher.UIThread.Post(() => PrepareButtons(openMethod), DispatcherPriority.Loaded);
                return;
            }
            Closed?.Invoke();
            if (_confirm == null) return;
            // Ursa closes the popup in Button.Click, before Avalonia executes the button's command.
            // Let that command finish the same input event before treating the close as a dismissal.
            long generation = _generation;
            NavigationMethod method = WorkspaceFocusInput.Current;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _generation || IsOpen || _confirm == null) return;
                _confirm = null;
                ReturnFocus(_trigger, _context, ++_generation, method);
            }, DispatcherPriority.Loaded);
        };
        _surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!IsOpen) return;
            if (e.Key == Key.Escape) { Close(true); e.Handled = true; }
            // Enter belongs to the focused native button. Do not bubble to page commands.
            else if (e.Key == Key.Enter) e.Handled = true;
        }, RoutingStrategies.Bubble);
    }
    internal void Open(string target, Action confirm, string? actionLabel = null, Func<bool>? context = null, Func<Control?>? completedFocus = null,
        string? title = null, string? body = null, string? cancelLabel = null)
        => OpenAsync(target, () => { confirm(); return Task.CompletedTask; }, actionLabel, context, completedFocus, title, body, cancelLabel);
    internal void OpenAsync(string target, Func<Task> confirm, string? actionLabel = null, Func<bool>? context = null, Func<Control?>? completedFocus = null,
        string? title = null, string? body = null, string? cancelLabel = null)
    {
        if (IsOpen) return;
        ++_generation; _confirm = confirm; _context = context; _completedFocus = completedFocus;
        _surface.PopupHeader = title ?? Texts.T("draft.discardTitle", target);
        TextBlock explanation = new() { Text = body ?? Texts.T("draft.discardBody"), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 380 };
        explanation.Classes.Add("workspace-help");
        _surface.PopupContent = explanation;
        _actionLabel = actionLabel ?? Texts.T("rules.discard");
        _cancelLabel = cancelLabel ?? Texts.T("draft.keepEditing");
        _surface.IsDropdownOpen = true;
    }
    private string _actionLabel = string.Empty;
    private string _cancelLabel = string.Empty;
    private void PrepareButtons(NavigationMethod method)
    {
        if (!IsOpen) return;
        Button? cancel = _surface.CancelButton;
        Button? confirm = _surface.ConfirmButton;
        if (cancel != null) { cancel.Content = _cancelLabel; AutomationProperties.SetName(cancel, _cancelLabel); cancel.Focus(method); }
        if (confirm != null) { confirm.Content = _actionLabel; confirm.Classes.Add("danger"); AutomationProperties.SetName(confirm, _actionLabel); }
    }
    private async Task ConfirmAsync()
    {
        Func<Task>? action = _confirm; if (action == null) return;
        Func<bool>? context = _context; Func<Control?>? completedFocus = _completedFocus; long generation = _generation;
        NavigationMethod method = WorkspaceFocusInput.Current;
        _confirm = null; _surface.IsDropdownOpen = false;
        // The callback owns error display. Wait for its entire operation and final UI publication.
        await action();
        if (generation == _generation && context?.Invoke() != false)
            ReturnFocus(completedFocus?.Invoke() ?? _trigger, context, generation, method);
    }
    internal void Close(bool focus = false)
    {
        if (_confirm != null || IsOpen) ++_generation;
        _confirm = null; _surface.IsDropdownOpen = false;
        if (focus) ReturnFocus(_trigger, _context, _generation, WorkspaceFocusInput.Current);
    }
    private void ReturnFocus(Control? target, Func<bool>? context, long generation, NavigationMethod method)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _generation || context?.Invoke() == false || target == null || !target.IsAttachedToVisualTree()
                || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || !target.Focusable) return;
            target.BringIntoView(); target.Focus(method);
        }, DispatcherPriority.Loaded);
    }
    private sealed class DraftPopConfirm : PopConfirm
    {
        protected override Type StyleKeyOverride => typeof(PopConfirm);
        internal Button? CancelButton, ConfirmButton;
        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);
            CancelButton = e.NameScope.Find<Button>(PART_CancelButton); ConfirmButton = e.NameScope.Find<Button>(PART_ConfirmButton);
            if (e.NameScope.Find<Popup>(PART_Popup) is { } popup)
                popup.Closed += (_, _) => { if (IsDropdownOpen) IsDropdownOpen = false; };
        }
    }
    private sealed class CallbackCommand(Func<Task> execute) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await execute();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}
