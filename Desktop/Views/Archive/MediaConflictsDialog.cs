using System;
using System.Collections.Generic;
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
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Lists recorded media alternatives (same place, different original bytes) and lets the user keep
/// or discard each one. The active value is never changed here; every decision is explicit, and
/// discarding needs a second confirmation that names the size.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "Closed cancels and disposes the token source owned by the window.")]
internal sealed class MediaConflictsDialog : Window
{
    private const int DefaultPageSize = 100;
    private readonly Func<int, int, CancellationToken, Task<MediaConflictPage>> _list;
    private readonly Func<string, MediaConflictUserAction, CancellationToken, Task<MediaConflictActionOutcome>> _decide;
    private readonly TextBlock _status = new() { Name = "MediaConflictsStatus", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "MediaConflictsError", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaConflictsEmpty", string.Empty, sentenceName: "MediaConflictsEmptyText");
    private readonly StackPanel _rows = new() { Name = "MediaConflictsRows", Spacing = WorkspaceMetrics.Space8 };
    private readonly List<Button> _rowButtons = new();
    private readonly Button _more = new() { Name = "MediaConflictsMore" };
    private readonly Button _close = new() { Name = "MediaConflictsClose" };
    private readonly Button _reclaim = new() { Name = "MediaConflictsReclaim" };
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _previewReclaim;
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _doReclaim;
    private MeowChan.Archive.MediaReclaimSummary? _reclaimQuote;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<MediaConflictRow> _loaded = new();
    // A reload must never erase what the last decision or reclaim reported.
    private readonly MediaConflictStatusBoard _statusBoard = new();
    private string? _confirming;
    private string? _confirmingPromote;
    private readonly int _pageSize;
    private int _total;
    private bool _busy;
    private bool _hasLoaded;
    private bool _readFailed;
    private bool _closed;

    internal MediaConflictsDialog(Func<int, int, CancellationToken, Task<MediaConflictPage>> list,
        Func<string, MediaConflictUserAction, CancellationToken, Task<MediaConflictActionOutcome>> decide,
        Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? previewReclaim = null,
        Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? reclaim = null,
        int pageSize = DefaultPageSize)
    {
        _previewReclaim = previewReclaim; _doReclaim = reclaim;
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _decide = decide ?? throw new ArgumentNullException(nameof(decide));
        _pageSize = Math.Clamp(pageSize, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
        Name = "MediaConflictsDialog";
        // Modals plan MD2: a modal list dialog on the list step; the title stands in the title bar only, so there is no header.
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        _status.Classes.Add("workspace-meta");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_empty.Sentence!, AutomationLiveSetting.Polite);
        _more.Click += async (_, _) => await LoadAsync(append: true);
        MeowChan.Desktop.Controls.IconButtons.WithText(_more, "list");
        _close.Click += (_, _) => RequestClose();
        _reclaim.Click += async (_, _) => await ReclaimAsync();
        MeowChan.Desktop.Controls.IconButtons.WithText(_reclaim, "hard-drive");
        // Body: the alternatives with their per-row Keep/Promote/Discard and More (or centered empty/loading state);
        // error strip: failure outcomes; footer: polite info status above Reclaim (leading) and Close (right-most).
        StackPanel content = new() { Spacing = WorkspaceMetrics.Space12 };
        content.Children.Add(_rows); content.Children.Add(_more);
        // "More" is a compact pager line under the rows, centred, not a full-width button.
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        Grid body = new();
        body.Children.Add(content); body.Children.Add(_empty);
        bool canReclaim = _previewReclaim != null && _doReclaim != null;
        Border footer = DialogFooter.Build(_close, status: _status, statusAbove: true,
            leading: canReclaim ? new Control[] { _reclaim } : null);
        DialogWindow.Frame(this, DialogFrame.Build(header: null, DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error)), modal: true);
        Title = Texts.T("transfer.conflicts.title");
        Opened += async (_, _) => await LoadAsync(append: false);
        // The title bar and programmatic Close() must observe the same busy guard as Escape.
        // Cancelling Closing keeps the dialog (and its operation's token source) alive.
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Closed += (_, _) => { _closed = true; Texts.Changed -= OnLanguageChanged; _lifetime.Cancel(); _lifetime.Dispose(); };
        // Escape first withdraws a pending confirmation (discard, promote or reclaim), stays open while busy, then closes.
        DialogEscape.Attach(this, () =>
        {
            if (_busy || (_confirming == null && _confirmingPromote == null && _reclaimQuote == null)) return false;
            _confirming = null; _confirmingPromote = null; _reclaimQuote = null; Render(); return true;
        }, isBusy: () => _busy);
        Texts.Changed += OnLanguageChanged;
        Render();
    }

    internal StackPanel RowsForTests => _rows;
    internal TextBlock StatusForTests => !string.IsNullOrEmpty(_error.Text) ? _error : _status;
    internal TextBlock ErrorForTests => _error;

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Render();
    });

    private void RequestClose()
    {
        if (!_busy) Close();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _close.IsEnabled = !busy;
        if (!busy) return;
        _reclaim.IsEnabled = false;
        _more.IsEnabled = false;
        foreach (Button button in _rowButtons) button.IsEnabled = false;
        if (_loaded.Count == 0) UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        bool showLoading = _loaded.Count == 0 && (_busy || !_hasLoaded);
        bool showEmpty = _loaded.Count == 0 && !showLoading && !_readFailed;
        if (showLoading) _empty.Show(Texts.T("resume.history.loading"));
        else if (showEmpty) _empty.Show(Texts.T("transfer.conflicts.empty"));
        _empty.IsVisible = showLoading || showEmpty;
        _rows.IsVisible = _loaded.Count > 0;
    }

    private async Task LoadAsync(bool append)
    {
        if (_busy || _closed) return;
        SetBusy(true);
        try
        {
            int offset = append ? _loaded.Count : 0;
            MediaConflictPage page = await _list(offset, _pageSize, _lifetime.Token);
            if (_closed) return;
            if (!append) _loaded.Clear();
            _loaded.AddRange(page.Rows);
            _total = page.Total;
            _hasLoaded = true;
            _readFailed = false;
            _statusBoard.ListRead(_loaded.Count);
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { return; }
        catch (Exception) { _hasLoaded = true; _readFailed = _loaded.Count == 0; _statusBoard.ListReadFailed(); }
        finally { _busy = false; }
        if (!_closed) Render();
    }

    private async Task DecideAsync(MediaConflictRow row, MediaConflictUserAction action)
    {
        if (_busy || _closed) return;
        SetBusy(true);
        try
        {
            MediaConflictActionOutcome outcome = await _decide(row.Id, action, _lifetime.Token);
            _statusBoard.DecisionRecorded();
            if (outcome is not (MediaConflictActionOutcome.Applied or MediaConflictActionOutcome.AlreadyApplied))
                _statusBoard.DecisionFailed(MediaConflictStatus.Failure(outcome == MediaConflictActionOutcome.Unavailable
                    ? "transfer.conflicts.error.promoteUnavailable" : "transfer.conflicts.error.action"));
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { return; }
        catch (Exception) { _statusBoard.DecisionFailed(MediaConflictStatus.Failure("transfer.conflicts.error.action")); }
        finally { _busy = false; _confirming = null; _confirmingPromote = null; }
        if (!_closed) await LoadAsync(append: false);
    }

    // Two steps: the first press measures what would be freed and names it, the second performs it.
    private async Task ReclaimAsync()
    {
        if (_busy || _closed || _previewReclaim == null || _doReclaim == null) return;
        SetBusy(true);
        try
        {
            if (_reclaimQuote is null)
            {
                var quote = await _previewReclaim(_lifetime.Token);
                if (quote.Bytes == 0) _statusBoard.Reclaim(MediaConflictStatus.Information("transfer.conflicts.reclaim.none"));
                else { _statusBoard.DecisionRecorded(); _reclaimQuote = quote; }
            }
            else
            {
                var done = await _doReclaim(_lifetime.Token);
                _reclaimQuote = null;
                _statusBoard.Reclaim(MediaConflictStatus.Reclaimed(done.Bytes));
            }
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { return; }
        catch (Exception) { _reclaimQuote = null; _statusBoard.Reclaim(MediaConflictStatus.Failure("transfer.conflicts.reclaim.error")); }
        finally { _busy = false; }
        if (!_closed) Render();
    }

    private void Render()
    {
        _reclaim.Content = _reclaimQuote is { } q
            ? Texts.T("transfer.conflicts.reclaim.confirmWithSize", SizeText.Format(q.Bytes), q.Roots) : Texts.T("transfer.conflicts.reclaim");
        _reclaim.Classes.Set("danger", _reclaimQuote is not null);
        _reclaim.IsEnabled = !_busy;
        Title = Texts.T("transfer.conflicts.title");
        _close.Content = Texts.T("action.close");
        _close.IsEnabled = !_busy;
        _more.Content = Texts.T("transfer.conflicts.more", _loaded.Count, _total);
        _more.IsVisible = _loaded.Count < _total;
        _more.IsEnabled = !_busy;
        // Reclaim and More change their words (confirmation, counts); the accessible names follow them.
        AutomationProperties.SetName(_reclaim, (string)_reclaim.Content);
        AutomationProperties.SetName(_close, (string)_close.Content);
        AutomationProperties.SetName(_more, (string)_more.Content);
        AutomationProperties.SetName(_rows, Title);
        _rows.Children.Clear();
        _rowButtons.Clear();
        // Resolve at render time so a language switch re-renders the pending outcome as well.
        MediaConflictStatus display = _statusBoard.Display;
        bool failure = display.Tone == MediaConflictStatusTone.Failure;
        string message = display.Resolve();
        _error.Text = failure ? message : string.Empty;
        _status.Text = failure ? string.Empty : message;
        UpdateEmptyState();
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text) && !(_empty.IsVisible && display.Key == "transfer.conflicts.empty");
        foreach (MediaConflictRow row in _loaded) _rows.Children.Add(BuildRow(row));
    }

    private Control BuildRow(MediaConflictRow row)
    {
        TextBlock text = new()
        {
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = Texts.T("transfer.conflicts.rowWithSizes", row.Resource.Source, row.Resource.Board,
                row.Resource.Thread, SizeText.Format(row.ActiveBytes), SizeText.Format(row.CandidateBytes), StatusLabel(row.Status),
                row.CandidateSha256[..12])
        };
        AutomationProperties.SetName(text, text.Text);
        WrapPanel actions = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
        bool open = row.Status is MediaConflictUserStatus.Open or MediaConflictUserStatus.Kept;
        Button keep = new() { Name = "MediaConflictKeep", Content = Texts.T("transfer.conflicts.keep"),
            IsEnabled = !_busy && row.Status == MediaConflictUserStatus.Open };
        MeowChan.Desktop.Controls.IconButtons.WithText(keep, "check"); // I1b: keep and use-as-active carry a catalog icon; Discard stays text (no trash icon in the catalog).
        keep.Click += async (_, _) => await DecideAsync(row, MediaConflictUserAction.Keep);
        bool confirm = _confirming == row.Id;
        Button discard = new() { Name = "MediaConflictDiscard", IsEnabled = !_busy && open,
            Content = confirm ? Texts.T("transfer.conflicts.confirmDiscardWithSize", SizeText.Format(row.CandidateBytes)) : Texts.T("transfer.conflicts.discard") };
        if (confirm) discard.Classes.Add("danger");
        discard.Click += async (_, _) =>
        {
            if (_busy) return;
            if (_confirming == row.Id) await DecideAsync(row, MediaConflictUserAction.Discard);
            else { _confirmingPromote = null; _confirming = row.Id; Render(); }
        };
        // Promote needs its own confirmation: it changes which bytes the slot serves. The old active
        // version stays referenced until a later cleanup, so the action is not destructive by itself.
        bool confirmPromote = _confirmingPromote == row.Id;
        Button promote = new() { Name = "MediaConflictPromote", IsEnabled = !_busy && open,
            Content = confirmPromote ? Texts.T("transfer.conflicts.confirmPromoteWithSize", SizeText.Format(row.CandidateBytes)) : Texts.T("transfer.conflicts.promote") };
        MeowChan.Desktop.Controls.IconButtons.WithText(promote, "check");
        promote.Click += async (_, _) =>
        {
            if (_busy) return;
            if (_confirmingPromote == row.Id) await DecideAsync(row, MediaConflictUserAction.Promote);
            else { _confirming = null; _confirmingPromote = row.Id; Render(); }
        };
        // Every row repeats Keep, Promote and Discard: each name says which alternative it decides.
        foreach (Button action in new[] { keep, promote, discard })
        {
            AutomationProperties.SetName(action, RowActionName((string)action.Content!, row));
            _rowButtons.Add(action);
        }
        actions.Children.Add(keep); actions.Children.Add(promote); actions.Children.Add(discard);
        StackPanel panel = new() { Spacing = WorkspaceMetrics.Space4 };
        panel.Children.Add(text); panel.Children.Add(actions);
        Border border = new() { Child = panel, Name = "MediaConflictRow" };
        border.Classes.Add("dialog-section-card");
        return border;
    }

    /// <summary>The accessible name of a row action: the action, then the place and the alternative's hash prefix.</summary>
    internal static string RowActionName(string action, MediaConflictRow row) =>
        action + ", " + row.Resource.Source + " /" + row.Resource.Board + "/ " + row.Resource.Thread + " (" + row.CandidateSha256[..12] + "…)";

    private static string StatusLabel(MediaConflictUserStatus status) => Texts.T(status switch
    {
        MediaConflictUserStatus.Kept => "transfer.conflicts.status.kept",
        MediaConflictUserStatus.Discarded => "transfer.conflicts.status.discarded",
        MediaConflictUserStatus.Promoted => "transfer.conflicts.status.promoted",
        _ => "transfer.conflicts.status.open"
    });
}
