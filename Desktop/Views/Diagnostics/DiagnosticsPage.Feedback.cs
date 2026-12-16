using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class DiagnosticsPage
{
    private SessionFeedbackStore? _feedback;
    private Func<Task>? _openTrashFromFeedback;
    internal void AttachFeedback(SessionFeedbackStore feedback, Func<Task>? openTrash = null)
    {
        if (_feedback != null)
        {
            _feedback.Changed -= RefreshFeedback;
            _feedback.Dismissed -= OnFeedbackDismissed;
        }
        _feedback = feedback;
        _openTrashFromFeedback = openTrash;
        _feedback.Changed += RefreshFeedback;
        _feedback.Dismissed += OnFeedbackDismissed;
        RefreshFeedback();
    }

    private void OnFeedbackDismissed(SessionFeedback entry)
    {
        if (_ended) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnFeedbackDismissed(entry));
            return;
        }
        if (!_ended) RefreshFeedbackSelection();
    }

    internal void RevealSessionFeedback(long id)
    {
        if (_ended || _feedback?.Entries.FirstOrDefault(entry => entry.Id == id) is not { } entry) return;
        Expander section = this.FindControl<Expander>("SessionFeedbackSection")!;
        DataGrid grid = this.FindControl<DataGrid>("SessionFeedbackGrid")!;
        section.IsExpanded = true;
        grid.SelectedItem = entry;
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || !grid.IsEffectivelyVisible || grid.SelectedItem is not SessionFeedback selected || selected.Id != id) return;
            grid.ScrollIntoView(selected, null);
            grid.Focus();
            grid.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
    private void RefreshFeedback()
    {
        if (_ended) return;
        DataGrid grid = this.FindControl<DataGrid>("SessionFeedbackGrid")!;
        long? selected = (grid.SelectedItem as SessionFeedback)?.Id;
        SessionFeedback[] entries = _feedback?.Entries.ToArray() ?? Array.Empty<SessionFeedback>();
        grid.ItemsSource = entries;
        grid.SelectedItem = entries.FirstOrDefault(entry => entry.Id == selected);
        grid.Columns[0].Header = Texts.T("feedback.time");
        grid.Columns[1].Header = Texts.T("diagnostics.category");
        grid.Columns[2].Header = Texts.T("diagnostics.message");
        Expander section = this.FindControl<Expander>("SessionFeedbackSection")!;
        section.Header = DiagnosticGroupHeading(Texts.T("feedback.title"), entries.Length);
        // "Clear" empties the list and the section leaves with the focused button: hand focus to the diagnostics list (or "Check now").
        bool focusLeaves = entries.Length == 0 && section.IsVisible && section.IsKeyboardFocusWithin;
        NavigationMethod method = WorkspaceFocusInput.Current;
        section.IsVisible = entries.Length > 0;
        SyncDiagnosticsSectionHosts();
        if (focusLeaves)
        {
            Control diagnostics = this.FindControl<Control>("DiagnosticsGrid")!;
            if (!(diagnostics.IsEffectivelyVisible && diagnostics.Focus(method)))
                this.FindControl<Button>("RetryDiagnosticButton")!.Focus(method);
        }
        this.FindControl<TextBlock>("SessionFeedbackEmpty")!.Text = Texts.T("feedback.empty");
        this.FindControl<TextBlock>("SessionFeedbackEmpty")!.IsVisible = entries.Length == 0;
        this.FindControl<Button>("ClearSessionFeedbackButton")!.IsEnabled = entries.Length != 0;
        ApplyFeedbackButtonLabels();
        AutomationProperties.SetName(grid, Texts.T("feedback.title"));
        AutomationProperties.SetName(this.FindControl<TextBox>("SessionFeedbackDetails")!, Texts.T("settings.errorDetails"));
        RefreshFeedbackSelection();
    }
    // Copy (one copy button per context), "mark as read" (it only changes how the row is presented; nothing is hidden or
    // removed) and clear: icon and text each, names from the catalog.
    private void ApplyFeedbackButtonLabels()
    {
        Button copy = this.FindControl<Button>("CopySessionFeedbackButton")!;
        SetIconLabel(copy, "copy", Texts.T("feedback.copy"));
        ToolTip.SetTip(copy, Texts.T("diagnostics.copyPrivacy"));
        AutomationProperties.SetHelpText(copy, Texts.T("diagnostics.copyPrivacy"));
        SetIconLabel(this.FindControl<Button>("DismissSessionFeedbackButton")!, "check", Texts.T("feedback.markRead"));
        SetIconLabel(this.FindControl<Button>("ClearSessionFeedbackButton")!, "x-circle", Texts.T("feedback.clear"));
        SetIconLabel(this.FindControl<Button>("OpenTrashFromSessionFeedbackButton")!, "trash-2", Texts.T("mediaTrash.open"));
    }

    /// <summary>A button of icon and text (catalog icon by file name): the content is built once, a language change only renames it.</summary>
    private static void SetIconLabel(Button button, string icon, string label)
    {
        button.Classes.Set("command-icon", true);
        if (button.Content is IconLabel { Tag: string current } content && current == icon)
            content.Text = label;
        else
            button.Content = new IconLabel(CommandBindings.NamedIcon(icon), new TextBlock { Text = label }) { Tag = icon };
        AutomationProperties.SetName(button, label);
    }

    private void OnFeedbackSelectionChanged(object? sender, SelectionChangedEventArgs e) => RefreshFeedbackSelection();
    private void RefreshFeedbackSelection()
    {
        SessionFeedback? entry = this.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem as SessionFeedback;
        this.FindControl<TextBox>("SessionFeedbackDetails")!.Text = entry?.DetailText ?? string.Empty;
        this.FindControl<Button>("CopySessionFeedbackButton")!.IsEnabled = !_ended && _copy != null && entry != null;
        this.FindControl<Button>("DismissSessionFeedbackButton")!.IsEnabled = !_ended && entry != null
            && _feedback != null && !_feedback.IsDismissed(entry);
        this.FindControl<Button>("OpenTrashFromSessionFeedbackButton")!.IsVisible = !_ended && _openTrashFromFeedback != null
            && entry?.Operation == MainWindow.MediaTrashMoveFailureOperation;
        RenderDiagnosticActionFeedback();
    }
    private void OnOpenTrashFromSessionFeedback(object? sender, RoutedEventArgs e)
    {
        if (!_ended && _openTrashFromFeedback is { } openTrash
            && this.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem is SessionFeedback { Operation: MainWindow.MediaTrashMoveFailureOperation })
            OpenActions.Start(openTrash, "diagnostics.feedback.trash");
    }
    private void OnDismissFeedback(object? sender, RoutedEventArgs e)
    {
        if (_ended || _feedback == null
            || this.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem is not SessionFeedback entry) return;
        // Acknowledgement changes presentation only: retain the row, details,
        // timestamp and repeat count. Dismiss intentionally emits no Changed event.
        _feedback.Dismiss(entry);
        RefreshFeedbackSelection();
    }
    private void OnClearFeedback(object? sender, RoutedEventArgs e) { if (!_ended) _feedback?.Clear(); }
    private async void OnCopyFeedback(object? sender, RoutedEventArgs e)
    {
        if (_ended || _copy == null || this.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem is not SessionFeedback entry) return;
        int generation = BeginDiagnosticAction();
        ActionContext context = new(ActionContextKind.SessionFeedback, FeedbackId: entry.Id);
        try
        {
            await _copy(entry.DetailText);
            ShowDiagnosticActionFeedback(generation, context, Texts.T("startup.messageCopied"),
                failed: false, messageKey: "startup.messageCopied");
        }
        catch (Exception)
        {
            if (_ended) return;
            string message = Texts.T("ctxmenu.copyFailed");
            ShowDiagnosticActionFeedback(generation, context, message, messageKey: "ctxmenu.copyFailed");
            _feedback?.Record(FeedbackCategory.Error, "diagnostics.copy-message", entry.Id.ToString(), message);
        }
    }
}
