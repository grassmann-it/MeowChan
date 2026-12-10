using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// One operation, one immutable plan, at most one confirmed write. Used by the UI
// and synthetic tests alike; cancellation invalidates results even for an uncooperative picker.
internal sealed class UrlTextExportOperation : IDisposable
{
    private readonly ArchiveUrlTextExportPlan _plan;
    private readonly Func<Task<string?>> _choose;
    private readonly Func<ArchiveUrlTextExportPlan, string, CancellationToken, Task<UrlTextExportFileWriteResult>> _write;
    private readonly CancellationTokenSource _lifetime;
    private bool _started, _ended, _canceling, _writeStarted;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal string StatusKey { get; private set; } = "urltext.export.scope";
    internal UrlTextExportFileWriteResult? Result { get; private set; }
    internal int LimitMiB { get; }
    internal bool Started => _started;
    internal bool Ended => _ended;
    internal bool IsCanceling => _canceling;
    internal event Action? Changed;
    internal UrlTextExportOperation(ArchiveUrlTextExportPlan plan, Func<Task<string?>> choose,
        Func<ArchiveUrlTextExportPlan, string, CancellationToken, Task<UrlTextExportFileWriteResult>> write,
        CancellationToken token, int limitMiB = UrlTextExportFileWriter.DefaultLimitMiB)
    {
        if (limitMiB is < UrlTextExportFileWriter.MinimumLimitMiB or > UrlTextExportFileWriter.MaximumLimitMiB)
            throw new ArgumentOutOfRangeException(nameof(limitMiB));
        LimitMiB = limitMiB;
        _plan = plan; _choose = choose; _write = write; _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
    }
    internal Task ConfirmAsync()
    {
        if (_started || _ended || _lifetime.IsCancellationRequested) return Completion;
        _started = true;
        return Completion = RunAsync();
    }
    private void Status(string key, bool canceling = false)
    {
        StatusKey = "urltext.export." + key;
        _canceling = canceling;
        if (!_ended) Changed?.Invoke();
    }
    private async Task RunAsync()
    {
        try
        {
            Status("choosing");
            string? target = await _choose();
            if (_ended) return;
            if (_lifetime.IsCancellationRequested) { Status("canceled"); return; }
            if (target == null) { Status("canceled"); return; }
            Status("writing");
            // Changed callbacks cannot authorize a write after cancellation.
            if (_ended) return;
            if (_lifetime.IsCancellationRequested) { Status("canceled"); return; }
            _writeStarted = true;
            var result = await _write(_plan, target, _lifetime.Token);
            Result = result; // Reconcile even after close/cancellation; never touch stale UI.
            if (_ended) return;
            // A cancellation request is not the outcome. Keep the dialog open until the
            // writer settles, then show the actual receipt (Saved or PartialRetained).
            Status(result.Status switch
            {
                UrlTextExportFileWriteStatus.Saved => "saved",
                UrlTextExportFileWriteStatus.Canceled => "canceled",
                UrlTextExportFileWriteStatus.PartialRetained => result.Error == UrlTextExportFileWriteError.CreationUncertain
                    ? "creationUncertain" : "partialRetained",
                _ => result.Error switch
                {
                    UrlTextExportFileWriteError.DestinationExists => "error.exists",
                    // The writer also uses LimitExceeded for path length/components, not just output bytes.
                    UrlTextExportFileWriteError.LimitExceeded => LimitFailureKey(_plan.ByteCount, LimitMiB),
                    _ => "error.write"
                }
            });
        }
        catch (OperationCanceledException)
        {
            if (_writeStarted) Result = new(UrlTextExportFileWriteStatus.PartialRetained, UrlTextExportFileWriteError.Canceled);
            if (!_ended) Status(_writeStarted ? "partialRetained" : "canceled");
        }
        catch (Exception)
        {
            if (_writeStarted) Result = new(UrlTextExportFileWriteStatus.PartialRetained, UrlTextExportFileWriteError.IoFailure);
            if (!_ended)
                Status(_writeStarted ? "partialRetained" : _lifetime.IsCancellationRequested ? "canceled" : "error.target");
        }
    }
    // The plan still has a separate 1 MiB format ceiling. A larger writer budget does not lift that contract.
    internal static string LimitFailureKey(int byteCount, int limitMiB) =>
        (long)byteCount > (long)limitMiB * 1024 * 1024 ? "error.outputLimit" : "error.pathLimit";

    internal Task CancelAsync()
    {
        TryCancel();
        return Completion;
    }

    internal bool TryCancel()
    {
        if (!_started || _ended || Completion.IsCompleted) return false;
        if (_canceling) return true;
        Status(_writeStarted ? "canceling" : "cancelingPicker", canceling: true);
        _lifetime.Cancel();
        return true;
    }

    internal Task TerminateAsync() { _ended = true; _lifetime.Cancel(); return Completion; }
    public void Dispose() { _lifetime.Dispose(); }
}

internal sealed class UrlTextExportDialog : Window, IAsyncDisposable
{
    private readonly ArchiveUrlTextExportPlan _plan;
    private readonly UrlTextExportOperation _operation;
    private readonly StackPanel _labels = new() { Name = "UrlTextExportConsent", Spacing = WorkspaceMetrics.Space8 };
    private readonly TextBlock _source = new() { Name = "UrlTextExportSource", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _board = new() { Name = "UrlTextExportBoard", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _thread = new() { Name = "UrlTextExportThread", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _url = new() { Name = "UrlTextExportUrl", TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, TextBlock> _notes = new(StringComparer.Ordinal);
    private readonly Button _save = new() { Name = "UrlTextExportSave" };
    private readonly Button _close = new() { Name = "UrlTextExportClose" };
    private readonly TextBlock _status = new() { Name = "UrlTextExportStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "UrlTextExportError", TextWrapping = TextWrapping.Wrap };
    private bool _terminated;
    private Task? _termination;
    internal UrlTextExportOperation Operation => _operation;

    internal UrlTextExportDialog(ArchiveUrlTextExportPlan plan, Func<Task<string?>> choose,
        Func<ArchiveUrlTextExportPlan, string, CancellationToken, Task<UrlTextExportFileWriteResult>> write,
        CancellationToken token, int limitMiB = UrlTextExportFileWriter.DefaultLimitMiB)
    {
        _plan = plan;
        _operation = new(plan, choose, write, token, limitMiB);
        Name = "UrlTextExportDialog";
        // Modals plan MD2: a modal form-step dialog; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.M, modal: true, heightToContent: true, maximize: false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        _status.Classes.Add("workspace-meta");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _save.Classes.Add("primary");
        var footer = DialogFooter.Build(_save, [_close], _status);
        _labels.Spacing = WorkspaceMetrics.Space12;
        var identity = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _source, _board, _thread, _url } };
        _labels.Children.Add(DialogSections.Section(null, identity));
        var notes = new StackPanel { Spacing = WorkspaceMetrics.Space8 };
        foreach (string key in new[] { "scope", "excluded", "privacy", "noClient", "availability" })
        {
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
            notes.Children.Add(note);
            _notes.Add(key, note);
        }
        _labels.Children.Add(notes);
        // Consent labels scroll (the title is in the title bar), failures in the local strip, actions and status in the footer.
        var frame = DialogFrame.Build(header: null, DialogFrame.Body(_labels), footer, DialogFrame.ErrorStrip(_error));
        DialogWindow.Frame(this, frame, modal: true, captionName: "UrlTextExportChrome");
        _save.Click += OnSave;
        _close.Click += OnClose;
        DialogEscape.Attach(this, tryCancelLocal: _operation.TryCancel);
        Closing += (_, e) =>
        {
            if (e.CloseReason == WindowCloseReason.WindowClosing && _operation.TryCancel()) e.Cancel = true;
        };
        // The first focus is the safe way out: a keystroke on a fresh dialog must not start a save.
        Opened += (_, _) => _close.Focus();
        Closed += OnClosed;
        _operation.Changed += Refresh;
        Texts.Changed += OnTextsChanged;
        Refresh();
    }
    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private void Refresh()
    {
        if (_terminated) return;
        Title = Texts.T("urltext.export.title");
        _source.Text = Texts.T("urltext.export.source", _plan.Id.Source);
        _board.Text = Texts.T("urltext.export.board", _plan.Id.Board);
        _thread.Text = Texts.T("urltext.export.thread", _plan.Id.Thread);
        _url.Text = Texts.T("urltext.export.url", _plan.Url);
        foreach (var (key, note) in _notes) note.Text = Texts.T("urltext.export." + key);
        _save.Content = Texts.T("urltext.export.save");
        _save.IsEnabled = !_operation.Started && !_operation.Ended;
        bool cancelAction = !_operation.Started || _operation.IsCanceling
            || _operation.StatusKey is "urltext.export.choosing" or "urltext.export.writing";
        _close.Content = Texts.T(cancelAction ? "urltext.export.cancel" : "action.close");
        _close.IsEnabled = !_operation.IsCanceling;
        AutomationProperties.SetName(_save, (string)_save.Content!);
        AutomationProperties.SetName(_close, (string)_close.Content!);
        // Failures go to the local error strip; progress and outcomes stay in the footer status.
        bool failed = _operation.StatusKey.StartsWith("urltext.export.error.", StringComparison.Ordinal);
        string message = Texts.T(_operation.StatusKey, _operation.LimitMiB);
        // Before the export starts the status would repeat the scope note of the body word for word; the footer stays empty until there is progress.
        _status.Text = failed || _operation.StatusKey == "urltext.export.scope" ? string.Empty : message;
        _status.IsVisible = _status.Text.Length > 0;
        _error.Text = failed ? message : string.Empty;
    }
    private async void OnSave(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _close.Focus();
        await _operation.ConfirmAsync();
        if (!_terminated && FocusManager?.GetFocusedElement() is null) _close.Focus();
    }

    private void OnClose(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!_operation.TryCancel()) Close();
    }
    private void OnClosed(object? sender, EventArgs e) => _ = TerminateAsync();
    public ValueTask DisposeAsync() => new(TerminateAsync());

    internal Task TerminateAsync()
    {
        if (_termination != null) return _termination;
        _terminated = true;
        Texts.Changed -= OnTextsChanged;
        _operation.Changed -= Refresh;
        _save.Click -= OnSave; _close.Click -= OnClose;
        Closed -= OnClosed;
        return _termination = DrainAsync();
    }
    private async Task DrainAsync() { await _operation.TerminateAsync(); _operation.Dispose(); }
}
