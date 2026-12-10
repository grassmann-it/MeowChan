using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Transfer;

namespace MeowChan.Desktop;

/// <summary>
/// Native transfer inventory only; no Apply command. Sole session owner after construction.
/// The UI-thread picker delegate returns a local absolute file path or null, never a URI/stream.
/// The optional label delegate returns composite-format templates (not package-authored text).
/// The caller must await TerminateAsync in its finally path, including a failed ShowDialog,
/// before releasing the operation root. Closed and explicit termination share one task.
/// </summary>
internal sealed class NativeTransferPreviewDialog : Window
{
    private readonly NativeTransferPreviewSession _session;
    private readonly Func<Task<string?>> _chooseFile;
    private readonly Func<string, string> _label;
    private readonly Button _choose;
    private readonly Button _cancel;
    private readonly Button _close;
    private readonly TextBlock _source = new() { Name = "NativeTransferPreviewSource", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _state = new() { Name = "NativeTransferPreviewState", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = new() { Name = "NativeTransferPreviewSummary", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { Name = "NativeTransferPreviewDetails", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { Name = "NativeTransferPreviewNotice", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "NativeTransferPreviewError", TextWrapping = TextWrapping.Wrap };
    private NativeTransferPreviewSnapshot _display;
    private (string? FileName, TransferImportPreview Inventory)? _completed;
    private long _operation;
    private bool _closed, _pickerPending, _pickerCanceled;
    private string? _attemptFileName;
    // Inventory text is rebuilt only for a new inventory object or a language/label change.
    private TransferImportPreview? _formattedInventory;
    private long _languageVersion, _formattedVersion = -1;
    private string _formattedSummary = string.Empty, _formattedDetails = string.Empty;
    private Task? _cleanupTask;

    internal NativeTransferPreviewDialog(NativeTransferPreviewSession session, Func<Task<string?>> chooseFile,
        Func<string, string>? label = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _chooseFile = chooseFile ?? throw new ArgumentNullException(nameof(chooseFile));
        _label = label ?? (key => Texts.T(key));
        _display = session.Current;
        Name = "NativeTransferPreviewDialog";
        // Modals plan MD2: a modal form step (M, no maximize: a short inventory); the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.M, modal: true, maximize: false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");

        _choose = CreateButton("NativeTransferPreviewChoose", "transfer.preview.choose", OnChooseAsync);
        _cancel = CreateButton("NativeTransferPreviewCancel", "action.cancel", OnCancel);
        _close = CreateButton("NativeTransferPreviewClose", "action.close", () => Close());
        MeowChan.Desktop.Controls.IconButtons.WithText(_choose, "folder"); // I1b: the file chooser carries its catalog icon before the text.
        _cancel.IsEnabled = false;
        _cancel.IsVisible = false;
        _notice.Classes.Add("workspace-help");
        _error.Classes.Add("workspace-error");
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);

        _source.Classes.Add("workspace-meta");
        _state.Classes.Add("workspace-meta");
        _summary.Classes.Add("workspace-meta");
        // Body (R15 cards): the chosen source with the file choice right beside it, the inventory and the inventory-only notice.
        // Error strip: the local read/package error; footer: the polite state line above Close (replaced by Cancel while running).
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space12 };
        Grid sourceRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        _source.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_choose, 1);
        sourceRow.Children.Add(_source); sourceRow.Children.Add(_choose);
        body.Children.Add(DialogSections.Section(null, sourceRow));
        Control inventory = DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { _summary, _details } });
        void RefreshInventoryCard() => inventory.IsVisible = !string.IsNullOrEmpty(_summary.Text) || !string.IsNullOrEmpty(_details.Text);
        _summary.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) RefreshInventoryCard(); };
        _details.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) RefreshInventoryCard(); };
        RefreshInventoryCard();
        body.Children.Add(inventory);
        body.Children.Add(_notice);

        _close.Classes.Add("primary");
        Border footer = DialogFooter.Build(_close, [_cancel], _state, statusAbove: true);
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error)), modal: true);

        Closed += (_, _) => _ = TerminateAsync();
        // Escape cancels the pending choice or read before closing.
        DialogEscape.Attach(this, () =>
        {
            if (!_cancel.IsEnabled) return false;
            OnCancel(); return true;
        });
        Texts.Changed += OnLanguageChanged;
        IsLanguageSubscribedForTests = true;
        ApplyLabels();
        Render(_display);
    }

    internal Button ChooseButton => _choose;
    internal Button CancelButton => _cancel;
    internal Button CloseButton => _close;
    internal TextBlock StateText => _state;
    internal TextBlock SummaryText => _summary;
    internal TextBlock ErrorText => _error;
    internal Task CleanupCompletion => _cleanupTask ?? Task.CompletedTask;

    // UI-thread terminal ownership is explicit even if ShowDialog never reaches Closed.
    // Retain the session's own idempotency as defense-in-depth, not as two-owner cleanup.
    internal Task TerminateAsync()
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (_cleanupTask != null) return _cleanupTask;
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _cleanupTask = completion.Task; // Publish ownership before cancellation callbacks can reenter.
        Volatile.Write(ref _closed, true);
        ++_operation;
        Texts.Changed -= OnLanguageChanged;
        IsLanguageSubscribedForTests = false;
        _choose.IsEnabled = _cancel.IsEnabled = _close.IsEnabled = false;
        ++SessionDisposalCountForTests;
        _ = DisposeSessionAsync(completion);
        return _cleanupTask;
    }

    private async Task DisposeSessionAsync(TaskCompletionSource completion)
    {
        try { await _session.DisposeAsync(); completion.TrySetResult(); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    internal bool IsLanguageSubscribedForTests { get; private set; }
    internal int SessionDisposalCountForTests { get; private set; }
    internal Task ChooseForTestsAsync() => OnChooseAsync();

    private Button CreateButton(string name, string key, Func<Task> action)
    {
        Button button = new() { Name = name };
        button.Click += async (_, _) => await action();
        SetButtonLabel(button, key);
        return button;
    }

    private Button CreateButton(string name, string key, Action action)
    {
        Button button = new() { Name = name };
        button.Click += (_, _) => action();
        SetButtonLabel(button, key);
        return button;
    }

    private string Label(string key, params object?[] arguments)
    {
        string template;
        try { template = _label(key) ?? key; }
        catch { return key; }
        if (arguments.Length == 0) return template;
        try { return string.Format(Texts.Culture, template, arguments); }
        catch (FormatException) { return template; }
    }

    private void SetButtonLabel(Button button, string key)
    {
        string text = Label(key);
        button.Content = text;
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, text);
    }

    private bool IsChoosing => _pickerPending && !_pickerCanceled;

    private async Task OnChooseAsync()
    {
        if (_closed || _pickerPending) return;
        _pickerPending = true;
        _pickerCanceled = false;
        Render(_display);

        string? path = null;
        bool pickerFailed = false;
        try { path = await _chooseFile(); }
        catch (Exception) { pickerFailed = true; } // Never expose picker/provider diagnostics.

        // Cancel invalidates the choice but cannot dismiss the native picker. Only now
        // can another picker open. A dismissed picker does not touch the inspection.
        _pickerPending = false;
        if (_closed) return;
        if (_pickerCanceled || string.IsNullOrWhiteSpace(path))
        {
            if (pickerFailed && !_pickerCanceled && _display.State != NativeTransferPreviewState.Reading)
                _attemptFileName = null; // A picker failure names no file; never blame the previous attempt.
            Render(pickerFailed && !_pickerCanceled && _display.State != NativeTransferPreviewState.Reading
                ? _display with { State = NativeTransferPreviewState.Rejected, Error = NativeTransferPreviewError.ReadFailure }
                : _display);
            return;
        }

        await InspectAsync(path);
    }

    private async Task InspectAsync(string path)
    {
        long operation = ++_operation;
        try
        {
            string? fileName = _attemptFileName = Path.GetFileName(path);
            Task<NativeTransferPreviewSnapshot> pending = _session.InspectAsync(path);
            Render(_session.Current);
            NativeTransferPreviewSnapshot result = await pending;
            if (_closed || operation != _operation) return;
            // Publish the filename and inventory together, only for the current successful read.
            if (result.Inventory is { } inventory) _completed = (fileName, inventory);
            Render(result);
        }
        catch (Exception)
        {
            if (!_closed && operation == _operation)
                Render(new(operation, NativeTransferPreviewState.Rejected,
                    NativeTransferPreviewError.ReadFailure, null, _session.Current.CleanupRetained));
        }
        finally
        {
            // A stale operation may refresh ONLY the sticky cleanup warning, not inventory,
            // errors, the chosen file or state. This also exposes cleanup after Cancel.
            if (!_closed && operation != _operation) Render(_display);
        }
    }

    private void OnCancel()
    {
        if (_closed || !_cancel.IsEnabled) return;
        if (IsChoosing)
        {
            _pickerCanceled = true;
            if (_display.State != NativeTransferPreviewState.Idle)
            {
                Render(_display);
                return;
            }
            // Preserve the cancellation feedback for a first choice with no prior inspection.
        }
        ++_operation;
        _session.Cancel();
        Render(_session.Current);
    }

    private void RefreshControls()
    {
        if (_closed) return;
        _choose.IsEnabled = !_pickerPending;
        DialogFooter.SwapRunningExit(_close, _cancel, IsChoosing || _display.State == NativeTransferPreviewState.Reading);
    }

    private void Render(NativeTransferPreviewSnapshot snapshot)
    {
        if (_closed) return;
        snapshot = snapshot with { CleanupRetained = snapshot.CleanupRetained || _session.Current.CleanupRetained };
        _display = snapshot;
        RefreshControls();
        Title = Label("transfer.preview.title");
        string? displayedFileName = _completed is { } completed ? completed.FileName : _attemptFileName;
        // A failed or running replacement names its own file; the kept inventory is labelled as the last successful preview.
        bool replacementShown = _completed != null && snapshot.State != NativeTransferPreviewState.Inventory;
        string? attempt = snapshot.State is NativeTransferPreviewState.Reading or NativeTransferPreviewState.Rejected ? _attemptFileName : null;
        _source.Text = displayedFileName == null ? Label("transfer.preview.noSource")
            : Label(replacementShown ? "transfer.preview.lastSuccessful" : "transfer.preview.source", displayedFileName);
        _state.Text = IsChoosing ? Label("transfer.preview.choosing")
            : attempt != null && snapshot.State == NativeTransferPreviewState.Reading ? Label("transfer.preview.readingFile", attempt)
            : attempt != null ? Label("transfer.preview.rejectedFile", attempt)
            : Label(StateKey(snapshot));
        _notice.Text = snapshot.CleanupRetained
            ? Label("transfer.preview.inventoryOnly") + Environment.NewLine + Label("transfer.preview.cleanupRetained")
            : Label("transfer.preview.inventoryOnly");
        _error.Text = snapshot.Error == NativeTransferPreviewError.None ? string.Empty
            : attempt != null ? Label("transfer.preview.errorFile", attempt, Label(ErrorKey(snapshot.Error)))
            : Label(ErrorKey(snapshot.Error));
        if ((_completed?.Inventory ?? snapshot.Inventory) is not { } inventory)
        {
            _summary.Text = string.Empty;
            _details.Text = string.Empty;
            _formattedInventory = null;
            return;
        }

        bool derived = inventory.DerivedPreviews.Total + inventory.VideoPosters.Total > 0;
        if (derived) _notice.Text += Environment.NewLine + Label("transfer.preview.derivedNotice");
        if (ReferenceEquals(_formattedInventory, inventory) && _formattedVersion == _languageVersion)
        {
            _summary.Text = _formattedSummary;
            _details.Text = _formattedDetails;
            return;
        }

        _formattedSummary = string.Join(Environment.NewLine,
            Label("transfer.preview.summaryWithSize", inventory.Threads.Length, inventory.Posts,
                inventory.UniquePayloads, SizeText.Format(inventory.UniquePayloadBytes)),
            Counts("transfer.preview.originals", inventory.CurrentOriginals),
            Counts("transfer.preview.previews", inventory.CurrentPreviews),
            Counts("transfer.preview.retained", inventory.RetainedBindings))
            + DerivedCounts(inventory.DerivedPreviews, inventory.VideoPosters);
        // Plain TextBlocks only: no post HTML, media, title, hyperlinks or source activation.
        _formattedDetails = string.Join(Environment.NewLine, inventory.Threads.Select(thread =>
            Label("transfer.preview.thread", thread.Id.Source, thread.Id.Board, thread.Id.Thread, thread.Posts,
                Counts("transfer.preview.originals", thread.CurrentOriginals),
                Counts("transfer.preview.previews", thread.CurrentPreviews),
                Counts("transfer.preview.retained", thread.RetainedBindings))
            + DerivedCounts(thread.DerivedPreviews, thread.VideoPosters)));
        _formattedInventory = inventory;
        _formattedVersion = _languageVersion;
        _summary.Text = _formattedSummary;
        _details.Text = _formattedDetails;
    }

    private string DerivedCounts(TransferImportStatusCounts previews, TransferImportStatusCounts posters) =>
        previews.Total + posters.Total == 0 ? string.Empty : Environment.NewLine
            + Counts("transfer.preview.derivedPreviews", previews) + Environment.NewLine
            + Counts("transfer.preview.videoPosters", posters);

    private string Counts(string key, TransferImportStatusCounts counts) =>
        Label(key, counts.Contained, counts.Omitted, counts.Unknown, counts.Unavailable, counts.Failed, counts.Cancelled);

    private static string StateKey(NativeTransferPreviewSnapshot snapshot) => snapshot.State switch
    {
        NativeTransferPreviewState.Reading => "transfer.preview.reading",
        NativeTransferPreviewState.Inventory => "transfer.preview.ready",
        NativeTransferPreviewState.Canceled => "transfer.preview.canceled",
        NativeTransferPreviewState.Closed => "transfer.preview.closed",
        NativeTransferPreviewState.Rejected => "transfer.preview.rejected",
        _ => "transfer.preview.idle"
    };

    private static string ErrorKey(NativeTransferPreviewError error) => error switch
    {
        NativeTransferPreviewError.InvalidSource => "transfer.preview.error.source",
        NativeTransferPreviewError.InvalidWorkDirectory => "transfer.preview.error.workDirectory",
        NativeTransferPreviewError.UnsupportedPlatform => "transfer.preview.error.platform",
        NativeTransferPreviewError.InvalidPackage => "transfer.preview.error.package",
        NativeTransferPreviewError.PrivateMetadataNotYetSupported => "transfer.preview.error.private",
        NativeTransferPreviewError.LimitExceeded => "transfer.preview.error.limit",
        _ => "transfer.preview.error.read"
    };

    private void ApplyLabels()
    {
        if (_closed) return;
        SetButtonLabel(_choose, "transfer.preview.choose");
        SetButtonLabel(_cancel, "action.cancel");
        SetButtonLabel(_close, "action.close");
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _closed)) return;
        void Refresh()
        {
            if (_closed) return;
            ++_languageVersion;
            ApplyLabels();
            Render(_display);
        }
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        else Refresh();
    }

}
