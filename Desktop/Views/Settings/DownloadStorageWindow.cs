using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using Serilog;

namespace MeowChan;

internal sealed class DownloadStorageWindow : Window, IDisposable
{
    private readonly string _destination;
    private readonly DownloadStorageActions? _actions;
    private readonly Func<Task>? _saveDestination;
    private readonly CancellationTokenSource _reads = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<ResourceId> _selected = [];
    private readonly RadioButton _newOnly = Mode("NewOnly", "downloadStorage.newOnly");
    private readonly RadioButton _active = Mode("SelectedThreads", "downloadStorage.selected");
    private readonly RadioButton _all = Mode("AllManaged", "downloadStorage.all");
    private readonly CheckBox _booru = new() { Content = Texts.T("downloadStorage.booru") };
    private readonly CheckBox _privateDestination = new() { Content = TextLine(text: Texts.T("downloadStorage.privateDestination")) };
    private readonly TextBlock _privateHint = TextLine(text: Texts.T("downloadStorage.privateHint"));
    private readonly TextBlock _newOnlyHint = TextLine(text: Texts.T("downloadStorage.newOnlyHint"));
    private readonly ListBox _threads = new();
    private readonly TextBlock _threadHint = TextLine();
    private readonly TextBlock _priority = TextLine();
    private readonly StackPanel _selection = new() { Spacing = 4 };
    private readonly StackPanel _choices = new() { Spacing = 8 };
    private readonly SelectableTextBlock _target = SelectableLine();
    private readonly TextBlock _volumeStatus = TextLine("DownloadStorageVolumeStatus");
    private readonly Button _checkVolume = IconButtons.WithText(Action("CheckVolume", "downloadStorage.checkVolume"), "hard-drive");
    private readonly SelectableTextBlock _previewText = SelectableLine("DownloadStoragePreview");
    private readonly SelectableTextBlock _statusText = SelectableLine("DownloadStorageStatus");
    private readonly TextBlock _error = TextLine("DownloadStorageError");
    private readonly TextBlock _working = TextLine();
    private readonly TextBlock _destinationBlocked = TextLine();
    private readonly Button _close = Action("Close", "action.close");
    private readonly Button _previewButton = IconButtons.WithText(Action("Preview", "downloadStorage.preview"), "eye");
    // The primary and the destructive action stay text-only: the icon added nothing the label does not say.
    private readonly Button _save = Action("Save", "downloadStorage.save");
    private readonly Button _copy = IconButtons.WithText(Action("Copy", "downloadStorage.copy"), "copy");
    private readonly Button _move = Action("Move", "downloadStorage.move");
    private readonly Button _resume = IconButtons.WithText(Action("Resume", "downloadStorage.resume"), "play");
    private readonly Button _pause = IconButtons.WithText(Action("Pause", "downloadStorage.pause"), "pause");
    private readonly Button _end = IconButtons.WithText(Action("End", "downloadStorage.end"), "square");
    private readonly Button _release = IconButtons.WithText(Action("Release", "downloadStorage.release"), "minus");
    private readonly Border _destinationBlockedCard;
    private DownloadStoragePreview? _preview;
    // What the preview text currently shows, so a language change can render it again.
    private DownloadStoragePreview? _renderedPreview;
    private DownloadStorageStatus? _status;
    private DownloadStorageThread[]? _candidates;
    private string _volumeKey = "downloadStorage.volumeUnconfirmed";
    private Action? _cancelTransfer;
    private Action? _unsubscribeContentChanges;
    private long _contentRevision;
    private bool _transferCancelRequested;
    private bool _reading, _statusKnown, _busy, _committingSettings, _closed, _disposed;

    internal bool DestinationSaved { get; private set; }

    internal DownloadStorageWindow(string destination, DownloadStorageActions? actions, Func<Task>? saveDestination = null,
        DownloadRootBinding? confirmedRoot = null)
    {
        _destination = destination;
        _actions = actions;
        _saveDestination = saveDestination;
        Title = Texts.T(saveDestination == null ? "downloadStorage.manageTitle" : "downloadStorage.changeTitle");
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(this, "DownloadStorageWindow");
        AutomationProperties.SetAutomationId(_threads, "DownloadStorageThreads");
        AutomationProperties.SetAutomationId(_booru, "DownloadStorageIncludeBooru");
        AutomationProperties.SetAutomationId(_privateDestination, "DownloadStoragePrivateDestination");
        AutomationProperties.SetLiveSetting(_statusText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_previewText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_working, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_volumeStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_destinationBlocked, AutomationLiveSetting.Assertive);
        // Every line gets a class of the type scale; nothing stays at the inherited default.
        _target.Classes.Add("workspace-meta");
        _volumeStatus.Classes.Add("workspace-help");
        _privateHint.Classes.Add("workspace-help");
        _newOnlyHint.Classes.Add("workspace-help");
        _threadHint.Classes.Add("workspace-field-label");
        _priority.Classes.Add("workspace-meta");
        _statusText.Classes.Add("workspace-meta"); _statusText.Classes.Add("tnum");
        _previewText.Classes.Add("workspace-meta"); _previewText.Classes.Add("tnum");
        _volumeStatus.IsVisible = saveDestination == null;
        _volumeKey = "downloadStorage." + (confirmedRoot == null ? "volumeUnconfirmed" : "volumeNotChecked");
        _checkVolume.IsVisible = saveDestination == null && confirmedRoot != null;
        if (confirmedRoot != null) _checkVolume.Click += async (_, _) => await CheckVolumeAsync(confirmedRoot);
        _threads.ItemTemplate = new FuncDataTemplate<DownloadStorageThread>((row, _) => row == null ? null : ThreadRow(row));
        _selection.Children.Add(_threadHint);
        _selection.Children.Add(_threads);
        _selection.Children.Add(_priority);
        // Not yet attached, the buttons register with Avalonia's process-wide default group manager: a fixed name would join them to
        // the buttons of every other dialog (and of other UI threads), and setting IsChecked would read those across threads.
        string scopeGroup = "DownloadStorageScope:" + Interlocked.Increment(ref s_scopeGroups).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _newOnly.GroupName = _active.GroupName = _all.GroupName = scopeGroup;
        _choices.Children.Add(_newOnly);
        _choices.Children.Add(_newOnlyHint);
        _choices.Children.Add(_active);
        _choices.Children.Add(_selection);
        _choices.Children.Add(_all);
        _choices.Children.Add(_booru);
        _choices.Children.Add(_privateDestination);
        _choices.Children.Add(_privateHint);
        _choices.Children.Add(_previewButton);
        _newOnly.IsVisible = saveDestination != null;
        _newOnlyHint.IsVisible = saveDestination != null;
        _newOnly.IsChecked = saveDestination != null;
        _active.IsChecked = saveDestination == null;
        _newOnly.IsCheckedChanged += (_, _) => InvalidatePreview();
        _active.IsCheckedChanged += (_, _) => InvalidatePreview();
        _all.IsCheckedChanged += (_, _) => InvalidatePreview();
        _booru.IsCheckedChanged += (_, _) => InvalidatePreview();
        _privateDestination.IsCheckedChanged += (_, _) => InvalidatePreview();

        _destinationBlockedCard = DialogSections.WarningCard(_destinationBlocked);
        var statusActions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _resume, _pause, _end, _release } };
        // Three quiet surfaces instead of one flat column: where the files go, what a running transfer is doing,
        // and what the preview selected. The body scrolls as a whole, so the thread list needs no nested scroll.
        var body = new StackPanel
        {
            Classes = { "workspace-dialog-content" },
            Children =
            {
                DialogSections.Section(null, new StackPanel { Spacing = 8, Children = { _target, _volumeStatus, _checkVolume, _destinationBlockedCard } }),
                DialogSections.Section(null, new StackPanel { Spacing = 8, Children = { _statusText, statusActions } }),
                DialogSections.Section(null, new StackPanel { Spacing = 8, Children = { _choices, _previewText } })
            }
        };
        _close.Click += (_, _) => Close();
        _save.Classes.Add("primary");
        _move.Classes.Add("danger");
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(_save, [_close], _working, statusAbove: true, leading: [_copy, _move]), DialogFrame.ErrorStrip(_error)), modal: true);
        DialogEscape.Attach(this, isBusy: () => _committingSettings);
        Closing += (_, e) => { if (_committingSettings && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnLanguageChanged;
            StopContentRefresh();
            _timer.Stop();
            if (!_disposed) _reads.Cancel();
        };
        Opened += async (_, _) =>
        {
            _close.Focus();
            if (_actions == null) return;
            _unsubscribeContentChanges = _actions.SubscribeToContentChanges?.Invoke(OnContentChanged);
            _timer.Start();
            await RefreshStatusAsync();
        };
        _timer.Tick += async (_, _) => await RefreshStatusAsync();
        _previewButton.Click += async (_, _) => await PreviewAsync();
        _save.Click += async (_, _) => await SaveOnlyAsync();
        _copy.Click += async (_, _) => await ConfirmTransferAsync(move: false);
        _move.Click += async (_, _) => await ConfirmTransferAsync(move: true);
        _resume.Click += async (_, _) =>
        {
            if (_statusKnown && _status?.CanResume == true && _actions != null) await RunTransferAsync(_actions.Resume);
        };
        _pause.Click += async (_, _) => await PauseAsync();
        _end.Click += async (_, _) => await ConfirmEndAsync();
        _release.Click += async (_, _) => await ConfirmReleaseAsync();
        Texts.Changed += OnLanguageChanged;
        ApplyTexts();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (!_closed) ApplyTexts(); });

    /// <summary>Re-applies every localized string: the dialog has no texts of its own to re-read later.</summary>
    private void ApplyTexts()
    {
        if (_closed) return;
        Title = Texts.T(_saveDestination == null ? "downloadStorage.manageTitle" : "downloadStorage.changeTitle");
        _booru.Content = Texts.T("downloadStorage.booru");
        _privateDestination.Content = Texts.T("downloadStorage.privateDestination");
        AutomationProperties.SetName(_privateDestination, Texts.T("downloadStorage.privateDestination"));
        AutomationProperties.SetHelpText(_privateDestination, Texts.T("downloadStorage.privateHint"));
        _privateHint.Text = Texts.T("downloadStorage.privateHint");
        _newOnlyHint.Text = Texts.T("downloadStorage.newOnlyHint");
        AutomationProperties.SetHelpText(_newOnly, Texts.T("downloadStorage.newOnlyHint"));
        SetMode(_newOnly, "downloadStorage.newOnly");
        SetMode(_active, "downloadStorage.selected");
        SetMode(_all, "downloadStorage.all");
        AutomationProperties.SetName(_threads, Texts.T("downloadStorage.threads"));
        _checkVolume.Content = Texts.T("downloadStorage.checkVolume");
        _previewButton.Content = Texts.T("downloadStorage.preview");
        _save.Content = Texts.T("downloadStorage.save");
        _copy.Content = Texts.T("downloadStorage.copy");
        _move.Content = Texts.T("downloadStorage.move");
        _resume.Content = Texts.T("downloadStorage.resume");
        _pause.Content = Texts.T("downloadStorage.pause");
        _end.Content = Texts.T("downloadStorage.end");
        _release.Content = Texts.T("downloadStorage.release");
        _close.Content = Texts.T("action.close");
        _volumeStatus.Text = Texts.T(_volumeKey);
        if (_renderedPreview is { } rendered) _previewText.Text = RenderPreview(rendered);
        // The thread rows come from the item template, so a language change rebuilds them.
        if (_candidates != null) { _threads.ItemsSource = null; _threads.ItemsSource = _candidates; }
        RenderStatus();
        UpdateControls();
    }

    private async Task CheckVolumeAsync(DownloadRootBinding confirmedRoot)
    {
        if (_closed || !_checkVolume.IsEnabled) return;
        _checkVolume.IsEnabled = false;
        _volumeKey = "downloadStorage.volumeChecking";
        _volumeStatus.Text = Texts.T(_volumeKey);
        try
        {
            DownloadDestinationResult observed = await DownloadDestinationValidator.Shared.ReadVolumeAsync(
                confirmedRoot, TimeSpan.FromSeconds(5), _reads.Token);
            if (_closed) return;
            string key = observed.VerifiedRoot is { } actual
                ? actual.Volume == confirmedRoot.Volume ? "volumeMatched" : "volumeMismatch"
                : observed.Status is DownloadDestinationStatus.Busy or DownloadDestinationStatus.TimedOut
                    ? "volumeCheckIncomplete" : "volumeUnavailable";
            _volumeKey = "downloadStorage." + key;
            _volumeStatus.Text = Texts.T(_volumeKey);
        }
        finally
        {
            if (!_closed) _checkVolume.IsEnabled = true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closed = true;
        StopContentRefresh();
        _timer.Stop();
        try { _reads.Cancel(); }
        catch (ObjectDisposedException) { }
        _reads.Dispose();
    }

    private void StopContentRefresh()
    {
        _unsubscribeContentChanges?.Invoke();
        _unsubscribeContentChanges = null;
    }

    private void OnContentChanged()
    {
        Interlocked.Increment(ref _contentRevision);
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            _status = null;
            _statusKnown = false;
            RenderStatus();
            InvalidatePreview();
            OpenActions.Start(RefreshStatusAsync, "storage.refreshStatus");
        }, DispatcherPriority.Send);
    }

    private Control ThreadRow(DownloadStorageThread row)
    {
        string name = string.IsNullOrWhiteSpace(row.Title) ? row.Id.ToString() : row.Title;
        var choose = new CheckBox
        {
            IsChecked = _selected.Contains(row.Id),
            Content = TextLine(text: Texts.T("downloadStorage.threadSize", name, row.Files, SizeText.Format(row.Bytes)))
        };
        AutomationProperties.SetAutomationId(choose, $"DownloadStorageThread:{row.Id.Source}/{row.Id.Board}/{row.Id.Thread}");
        AutomationProperties.SetName(choose, $"{name} · {row.Url}");
        var first = IconButtons.WithText(Action("Prioritize", "downloadStorage.prioritize"), "trending-up");
        first.IsEnabled = choose.IsChecked == true;
        AutomationProperties.SetName(first, $"{first.Content} · {name}");
        choose.IsCheckedChanged += (_, _) =>
        {
            _selected.Remove(row.Id);
            if (choose.IsChecked == true) _selected.Add(row.Id);
            first.IsEnabled = choose.IsChecked == true;
            InvalidatePreview();
        };
        first.Click += (_, _) =>
        {
            if (_selected.Remove(row.Id)) _selected.Insert(0, row.Id);
            InvalidatePreview();
        };
        return new StackPanel { Spacing = 4, Children = { choose, TextLine(text: row.Url), first } };
    }

    private bool HasNewDestination => _saveDestination != null && !DestinationSaved;
    private bool CanPlan => !_busy && _actions != null && _statusKnown && _status?.BlocksNewOperation != true;
    private bool CurrentOperationNeedsOtherDestination => _status is { BlocksNewOperation: true } status &&
        !string.Equals(Path.TrimEndingDirectorySeparator(_destination), Path.TrimEndingDirectorySeparator(status.Destination),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private bool CanSaveDestination => _actions == null || (_statusKnown && !CurrentOperationNeedsOtherDestination);

    private void InvalidatePreview()
    {
        _preview = null;
        _renderedPreview = null;
        _previewText.Text = null;
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (_closed) return;
        bool onlyNew = _newOnly.IsChecked == true;
        bool active = _active.IsChecked == true;
        bool previewReady = CanPlan && !onlyNew && _preview?.Start != null;
        _target.Text = Texts.T(HasNewDestination ? "downloadStorage.proposedTarget" : "downloadStorage.target", _destination);
        _destinationBlocked.IsVisible = HasNewDestination && _statusKnown && CurrentOperationNeedsOtherDestination;
        if (_destinationBlocked.IsVisible)
            _destinationBlocked.Text = Texts.T("downloadStorage.destinationBlocked", _status!.Destination);
        _destinationBlockedCard.IsVisible = _destinationBlocked.IsVisible;
        _choices.IsVisible = _actions != null || HasNewDestination;
        _choices.IsEnabled = !_busy;
        _active.IsEnabled = _all.IsEnabled = CanPlan;
        _selection.IsVisible = active && _candidates != null;
        _threadHint.Text = _candidates?.Length > 0 ? Texts.T("downloadStorage.threads") : Texts.T("downloadStorage.noThreads");
        _threads.IsVisible = _candidates?.Length > 0;
        _priority.Text = _selected.Count > 1 && _candidates?.FirstOrDefault(thread => thread.Id == _selected[0]) is { } first
            ? Texts.T("downloadStorage.first", string.IsNullOrWhiteSpace(first.Title) ? first.Url : first.Title) : null;
        _booru.IsVisible = _all.IsChecked == true;
        _privateDestination.IsVisible = _privateHint.IsVisible = !onlyNew && _actions != null;
        _previewButton.IsVisible = !onlyNew;
        _previewButton.IsEnabled = CanPlan;
        _previewButton.Content = Texts.T(active && _selected.Count == 0 ? "downloadStorage.chooseThreads" : "downloadStorage.preview");
        _save.IsVisible = HasNewDestination && onlyNew;
        _save.IsEnabled = !_busy && CanSaveDestination;
        _copy.IsVisible = previewReady;
        _move.IsVisible = previewReady && _preview?.CanMove == true;
        _resume.IsVisible = _status?.CanResume == true;
        _resume.IsEnabled = _statusKnown && !_busy;
        _pause.IsVisible = (_cancelTransfer != null && !_transferCancelRequested) || _status?.CanPause == true;
        _pause.IsEnabled = (_cancelTransfer != null && !_transferCancelRequested) || (_statusKnown && !_busy);
        _end.IsVisible = _status?.CanEnd == true && _actions?.End != null;
        _end.IsEnabled = _statusKnown && !_busy;
        _release.IsVisible = _status?.CanRelease == true && _actions?.Release != null;
        _release.IsEnabled = _statusKnown && !_busy;
        _working.IsVisible = _busy;
    }

    private async Task PreviewAsync()
    {
        if (!CanPlan || _newOnly.IsChecked == true) return;
        bool all = _all.IsChecked == true;
        var request = new DownloadStorageRequest(_destination, all ? DownloadStorageScope.AllManaged : DownloadStorageScope.SelectedThreads,
            all ? [] : _selected.ToArray(), all && _booru.IsChecked == true, _privateDestination.IsChecked == true);
        InvalidatePreview();
        await RunAsync("downloadStorage.inspecting", "downloadStorage.previewFailed", async () =>
        {
            long revision = Volatile.Read(ref _contentRevision);
            DownloadStoragePreview result = await _actions!.Preview(request, _reads.Token);
            if (_closed || revision != Volatile.Read(ref _contentRevision)) return;
            if (!all && request.Threads.Count == 0)
            {
                _candidates = result.Threads.ToArray();
                _threads.ItemsSource = _candidates;
            }
            else _preview = result;
            bool show = !(!all && request.Threads.Count == 0 && result.Findings.Count == 0);
            _renderedPreview = show ? result : null;
            _previewText.Text = show ? RenderPreview(result) : null;
        });
    }

    private async Task SaveOnlyAsync()
    {
        if (_busy || !HasNewDestination || !CanSaveDestination || _newOnly.IsChecked != true) return;
        await RunAsync("downloadStorage.working", "downloadStorage.saveFailed", SaveDestinationAsync);
        if (!_closed && DestinationSaved) Close();
    }

    private async Task SaveDestinationAsync()
    {
        if (!HasNewDestination) return;
        _committingSettings = true;
        try
        {
            await _saveDestination!();
            DestinationSaved = true;
            _newOnly.IsVisible = _newOnlyHint.IsVisible = false;
        }
        finally { _committingSettings = false; }
    }

    private async Task ConfirmTransferAsync(bool move)
    {
        if (!CanPlan || _preview is not { Start: { } start } preview) return;
        if (move && !preview.CanMove) return;
        string confirm = Texts.T(move ? "downloadStorage.moveConfirm" : "downloadStorage.copyConfirm");
        string summary = Texts.T("downloadStorage.confirmTarget", _destination) + "\n" +
            Texts.T("downloadStorage.files", preview.Files, SizeText.Format(preview.Bytes));
        if (move) confirm += "\n\n" + Texts.T("downloadStorage.releasePrivateConfirm");
        if (!await DialogPrompt.ConfirmAsync(this, Title!, confirm + "\n\n" + summary,
            Texts.T(move ? "downloadStorage.move" : "downloadStorage.copy"), Texts.T("action.cancel"),
            danger: move, automationId: "DownloadStorageConfirm")) return;
        if (_closed || !CanPlan || !ReferenceEquals(_preview, preview)) return;
        await RunAsync("downloadStorage.working", "downloadStorage.saveFailed", SaveDestinationAsync);
        if (_closed || HasNewDestination) return;
        InvalidatePreview();
        await RunTransferAsync(token => start(move, token));
    }

    private async Task ConfirmEndAsync()
    {
        if (_busy || !_statusKnown || _status is not { CanEnd: true } status || _actions?.End is not { } end) return;
        if (!await DialogPrompt.ConfirmAsync(this, Title!, Texts.T("downloadStorage.endConfirm", status.Destination),
            (string)_end.Content!, Texts.T("action.cancel"), automationId: "DownloadStorageEndConfirm")) return;
        if (_closed || _busy || !_statusKnown || _status is not { CanEnd: true } current || current.OperationId != status.OperationId) return;
        await RunTransferAsync(end);
    }

    private async Task ConfirmReleaseAsync()
    {
        if (_busy || !_statusKnown || _status is not { CanRelease: true } status || _actions?.Release is not { } release) return;
        if (!await DialogPrompt.ConfirmAsync(this, Title!, Texts.T("downloadStorage.releaseConfirm", status.Destination)
            + "\n\n" + Texts.T("downloadStorage.releasePrivateConfirm"),
            (string)_release.Content!, Texts.T("action.cancel"), automationId: "DownloadStorageReleaseConfirm")) return;
        if (_closed || _busy || !_statusKnown || _status is not { CanRelease: true } current || current.OperationId != status.OperationId) return;
        await RunTransferAsync(token => release(status.OperationId, token));
    }

    private async Task RunTransferAsync(Func<CancellationToken, Task> execute)
    {
        if (_busy) return;
        using var transfer = new CancellationTokenSource();
        _transferCancelRequested = false;
        _cancelTransfer = transfer.Cancel;
        try
        {
            await RunAsync("downloadStorage.working", "downloadStorage.operationFailed", () => execute(transfer.Token));
        }
        finally
        {
            _cancelTransfer = null;
            _transferCancelRequested = false;
            UpdateControls();
        }
        await RefreshStatusAsync();
    }

    private async Task PauseAsync()
    {
        if (_cancelTransfer is { } cancel && !_transferCancelRequested)
        {
            _transferCancelRequested = true;
            cancel();
            UpdateControls();
        }
        else if (_statusKnown && _status?.CanPause == true && _actions != null)
        {
            await RunAsync("downloadStorage.working", "downloadStorage.operationFailed", () => _actions.Pause(_reads.Token));
            await RefreshStatusAsync();
        }
    }

    private async Task RunAsync(string activity, string failure, Func<Task> execute)
    {
        if (_busy || _closed) return;
        _busy = true;
        _error.Text = null;
        _working.Text = Texts.T(activity);
        UpdateControls();
        try { await execute(); }
        catch (OperationCanceledException) when (_closed || _transferCancelRequested) { }
        catch (DownloadStoragePreviewChangedException)
        {
            if (!_closed) _error.Text = Texts.T("downloadStorage.previewChanged");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "Download storage operation failed ({Activity}).", activity);
            if (!_closed) _error.Text = Texts.T(failure);
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private async Task RefreshStatusAsync()
    {
        if (_actions == null || _reading || _closed) return;
        _reading = true;
        try
        {
            long revision = Volatile.Read(ref _contentRevision);
            DownloadStorageStatus? status = await _actions.ReadStatus(_reads.Token);
            if (_closed || revision != Volatile.Read(ref _contentRevision)) return;
            _status = status;
            _statusKnown = true;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_statusKnown) Log.Warning(error, "Could not read the download storage status.");
            _statusKnown = false;
        }
        finally { _reading = false; }
        if (_closed) return;
        RenderStatus();
        UpdateControls();
    }

    private void RenderStatus()
    {
        string text;
        if (_actions == null) text = Texts.T("downloadStorage.unavailable");
        else if (!_statusKnown) text = Texts.T("downloadStorage.statusUnavailable");
        else if (_status == null) text = Texts.T("downloadStorage.noOperation");
        else
        {
            text = Texts.T("downloadStorage.status", _status.Phase, _status.Destination) + "\n" + _status.Scope + "\n" +
                Texts.T("downloadStorage.totals", SizeText.Format(_status.CopiedBytes), SizeText.Format(_status.SwitchedBytes),
                    SizeText.Format(_status.ReleasedBytes), SizeText.Format(_status.ProtectedBytes));
            if (_status.ReleaseRequested) text += "\n" + Texts.T("downloadStorage.releaseRecorded");
            if (_status.Findings.Count > 0) text += "\n" + string.Join("\n", _status.Findings);
        }
        if (_statusText.Text != text) _statusText.Text = text;
    }

    private static string RenderPreview(DownloadStoragePreview preview)
    {
        var lines = new List<string>
        {
            Texts.T("downloadStorage.files", preview.Files, SizeText.Format(preview.Bytes)),
            preview.FreeBytes is long free ? Texts.T("downloadStorage.free", SizeText.Format(free)) : Texts.T("downloadStorage.freeUnknown"),
            Texts.T("downloadStorage.reserve", SizeText.Format(preview.ReserveBytes))
        };
        if (preview.Roots.Count > 0)
        {
            lines.Add(Texts.T("downloadStorage.roots"));
            lines.AddRange(preview.Roots);
        }
        lines.AddRange(preview.Findings);
        return string.Join("\n", lines);
    }

    private static int s_scopeGroups;

    private static RadioButton Mode(string id, string label)
    {
        RadioButton result = new();
        AutomationProperties.SetAutomationId(result, "DownloadStorage" + id);
        SetMode(result, label);
        return result;
    }

    private static void SetMode(RadioButton mode, string label)
    {
        mode.Content = Texts.T(label);
        AutomationProperties.SetName(mode, Texts.T(label));
    }

    private static Button Action(string id, string label)
    {
        Button result = new() { Content = Texts.T(label), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(result, "DownloadStorage" + id);
        return result;
    }

    private static TextBlock TextLine(string? id = null, string? text = null)
    {
        TextBlock result = new() { TextWrapping = TextWrapping.Wrap, Text = text };
        if (id != null) AutomationProperties.SetAutomationId(result, id);
        return result;
    }

    private static SelectableTextBlock SelectableLine(string? id = null, string? text = null)
    {
        SelectableTextBlock result = new() { TextWrapping = TextWrapping.Wrap, Text = text, Focusable = true };
        if (id != null) AutomationProperties.SetAutomationId(result, id);
        return result;
    }
}
