using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// Compares the recorded versions of a media conflict alongside the explicit decision controls.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "Closed cancels and disposes the token source owned by the window.")]
internal sealed class MediaConflictsDialog : Window
{
    private const int DefaultPageSize = 100;
    private const double StackedWidth = 900;
    private const int PreviewIntervalMilliseconds = 120;
    private sealed class PreviewPane(string name, string titleKey)
    {
        internal readonly Canvas Viewport = new()
        {
            Name = name, ClipToBounds = true, Focusable = true,
            [!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            [!Control.FocusAdornerProperty] = new DynamicResourceExtension("Workspace.InsetViewportFocusAdorner")
        };
        internal readonly TextBlock Title = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        internal readonly TextBlock Metadata = new() { Name = name + "Metadata", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta", "tnum" } };
        internal readonly TextBlock Placeholder = new()
        {
            Name = name + "Placeholder", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(WorkspaceMetrics.Space8),
            IsHitTestVisible = false, Classes = { "workspace-meta" }
        };
        internal readonly Image Image = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
        internal readonly string TitleKey = titleKey;
        internal string? PlaceholderKey;
        internal Size OriginalSize;
        internal Size ImageSize;
        internal DateTimeOffset? SavedAt;
        internal MediaComparisonPane Dimensions => new(Viewport.Bounds.Size, ImageSize);
    }

    private readonly Func<int, int, CancellationToken, Task<MediaConflictPage>> _list;
    private readonly Func<string, MediaConflictUserAction, CancellationToken, Task<MediaConflictActionOutcome>> _decide;
    private readonly TextBlock _status = new() { Name = "MediaConflictsStatus", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "MediaConflictsError", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaConflictsEmpty", string.Empty, sentenceName: "MediaConflictsEmptyText");
    private readonly StackPanel _rows = new() { Name = "MediaConflictsRows", Spacing = WorkspaceMetrics.Space8 };
    private readonly Grid _body = new() { RowSpacing = WorkspaceMetrics.Space12, ColumnSpacing = WorkspaceMetrics.Space12 };
    private readonly Grid _comparison = new() { Name = "MediaConflictComparison", RowSpacing = WorkspaceMetrics.Space8, ColumnSpacing = WorkspaceMetrics.Space8 };
    private readonly PreviewPane _active = new("MediaConflictActive", "transfer.conflicts.compare.active");
    private readonly PreviewPane _candidate = new("MediaConflictCandidate", "transfer.conflicts.compare.candidate");
    private readonly ScrollViewer _listScroll;
    private readonly ScrollViewer _comparisonScroll;
    private readonly List<Button> _rowButtons = new();
    private readonly Button _more = new() { Name = "MediaConflictsMore" };
    private readonly Button _close = new() { Name = "MediaConflictsClose" };
    private readonly Button _reclaim = new() { Name = "MediaConflictsReclaim" };
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _previewReclaim;
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _doReclaim;
    private readonly LocalPreviewPolicy? _localPreview;
    private readonly Func<ResourceId, CancellationToken, bool>? _allowsBooruPreview;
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
    private int _selectedIndex = -1;
    private MediaConflictRow? _previewRow;
    private readonly List<Task> _previewReads = [];
    private CancellationTokenSource? _previewLoad;
    private long? _previewStarted;
    private MediaComparisonView _view = MediaComparisonView.Fit;
    private IPointer? _drag;
    private Point _lastPosition;

    internal MediaConflictsDialog(Func<int, int, CancellationToken, Task<MediaConflictPage>> list,
        Func<string, MediaConflictUserAction, CancellationToken, Task<MediaConflictActionOutcome>> decide,
        Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? previewReclaim = null,
        Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? reclaim = null,
        int pageSize = DefaultPageSize, LocalPreviewPolicy? localPreview = null,
        Func<ResourceId, CancellationToken, bool>? allowsBooruPreview = null)
    {
        _previewReclaim = previewReclaim; _doReclaim = reclaim;
        _localPreview = localPreview;
        _allowsBooruPreview = allowsBooruPreview;
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _decide = decide ?? throw new ArgumentNullException(nameof(decide));
        _pageSize = Math.Clamp(pageSize, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
        Name = "MediaConflictsDialog";
        // Modals plan MD2: a modal list dialog on the list step; the title stands in the title bar only, so there is no header.
        DialogWindow.Configure(this, DialogSize.XL, modal: true);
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
        _listScroll = new()
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _comparisonScroll = new()
        {
            Name = "MediaConflictComparisonScroll", Content = _comparison,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        AddPreviewPane(_active);
        AddPreviewPane(_candidate);
        _body.Children.AddRange([_listScroll, _comparisonScroll, _empty]);
        SizeChanged += (_, e) => ArrangeComparison(e.NewSize.Width);
        ArrangeComparison(Width);
        bool canReclaim = _previewReclaim != null && _doReclaim != null;
        Border footer = DialogFooter.Build(_close, status: _status, statusAbove: true,
            leading: canReclaim ? new Control[] { _reclaim } : null);
        DialogWindow.Frame(this, DialogFrame.Build(header: null, DialogFrame.Body(_body), footer,
            DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        Title = Texts.T("transfer.conflicts.title");
        Opened += async (_, _) =>
        {
            await LoadAsync(append: false);
            if (_selectedIndex >= 0 && FocusManager?.GetFocusedElement() == null)
                FocusRow(_selectedIndex, NavigationMethod.Tab);
        };
        // The title bar and programmatic Close() must observe the same busy guard as Escape.
        // Cancelling Closing keeps the dialog (and its operation's token source) alive.
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnLanguageChanged;
            if (_localPreview != null) _localPreview.Scope.Changed -= RefreshPreviewPrivacy;
            StopPreview();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        // Escape first withdraws a pending confirmation (discard, promote or reclaim), stays open while busy, then closes.
        DialogEscape.Attach(this, () =>
        {
            if (_busy || (_confirming == null && _confirmingPromote == null && _reclaimQuote == null)) return false;
            _confirming = null; _confirmingPromote = null; _reclaimQuote = null; Render(); return true;
        }, isBusy: () => _busy);
        Texts.Changed += OnLanguageChanged;
        if (_localPreview != null) _localPreview.Scope.Changed += RefreshPreviewPrivacy;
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
        _listScroll.IsVisible = _comparisonScroll.IsVisible = _loaded.Count > 0;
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
            await DrainPreviewReadsAsync();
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
                await DrainPreviewReadsAsync();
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
        Control? focused = FocusManager?.GetFocusedElement() as Control;
        Border? focusedRow = focused?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name == "MediaConflictRow");
        string? selectedId = (_rows.Children.ElementAtOrDefault(_selectedIndex) as Control)?.Tag as string;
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
        Grid.SetIsSharedSizeScope(_rows, false);
        Grid.SetIsSharedSizeScope(_rows, true);
        // Resolve at render time so a language switch re-renders the pending outcome as well.
        MediaConflictStatus display = _statusBoard.Display;
        bool failure = display.Tone == MediaConflictStatusTone.Failure;
        string message = display.Resolve();
        _error.Text = failure ? message : string.Empty;
        _status.Text = failure ? string.Empty : message;
        UpdateEmptyState();
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text) && !(_empty.IsVisible && display.Key == "transfer.conflicts.empty");
        for (int index = 0; index < _loaded.Count; index++) _rows.Children.Add(BuildRow(_loaded[index], index));
        int restored = _loaded.FindIndex(row => row.Id == selectedId);
        _selectedIndex = -1;
        if (_loaded.Count > 0) SelectRow(Math.Max(0, restored));
        else SetPreview(null);
        UpdatePreviewText(_active, _previewRow?.ActiveBytes);
        UpdatePreviewText(_candidate, _previewRow?.CandidateBytes);
        if (focusedRow != null && _selectedIndex >= 0)
        {
            Control replacement = _rows.Children[_selectedIndex];
            Button? action = selectedId == (replacement.Tag as string)
                ? replacement.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => button.Name == focused?.Name && button.IsEnabled) : null;
            (action ?? replacement).Focus(NavigationMethod.Tab);
        }
    }

    private Control BuildRow(MediaConflictRow row, int index)
    {
        string summary = Texts.T("transfer.conflicts.rowWithSizes", row.Resource.Source, row.Resource.Board,
            row.Resource.Thread, SizeText.Format(row.ActiveBytes), SizeText.Format(row.CandidateBytes), StatusLabel(row.Status),
            row.CandidateSha256[..12]);
        TextBlock text = new()
        {
            Name = "MediaConflictLocation",
            FontWeight = FontWeight.SemiBold,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = $"{row.Resource.Source} /{row.Resource.Board}/ {row.Resource.Thread}"
        };
        AutomationProperties.SetName(text, text.Text);
        TextBlock status = new()
        {
            Name = "MediaConflictStatus",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Classes = { "workspace-meta" },
            Text = StatusLabel(row.Status)
        };
        TextBlock activeSize = new()
        {
            Name = "MediaConflictActiveSize",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Classes = { "workspace-meta", "tnum" },
            Text = Texts.T("transfer.conflicts.compare.active") + " " + SizeText.Format(row.ActiveBytes)
        };
        TextBlock candidateSize = new()
        {
            Name = "MediaConflictCandidateSize",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Classes = { "workspace-meta", "tnum" },
            Text = Texts.T("transfer.conflicts.compare.candidate") + " " + SizeText.Format(row.CandidateBytes)
        };
        StackPanel info = new()
        {
            Name = "MediaConflictInfo",
            Spacing = WorkspaceMetrics.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { text, status, activeSize, candidateSize }
        };
        StackPanel actions = new()
        {
            Name = "MediaConflictActions",
            Spacing = WorkspaceMetrics.Space4,
            VerticalAlignment = VerticalAlignment.Center
        };
        bool open = row.Status is MediaConflictUserStatus.Open or MediaConflictUserStatus.Kept;
        Button keep = new() { Name = "MediaConflictKeep", Content = Texts.T("transfer.conflicts.keep"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !_busy && row.Status == MediaConflictUserStatus.Open };
        MeowChan.Desktop.Controls.IconButtons.WithText(keep, "check"); // I1b: keep and use-as-active carry a catalog icon; Discard stays text (no trash icon in the catalog).
        keep.Click += async (_, _) => await DecideAsync(row, MediaConflictUserAction.Keep);
        bool confirm = _confirming == row.Id;
        Button discard = new() { Name = "MediaConflictDiscard", IsEnabled = !_busy && open,
            HorizontalAlignment = HorizontalAlignment.Stretch,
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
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
        Grid panel = new()
        {
            Name = "MediaConflictCardGrid",
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space12,
            Children = { info, actions }
        };
        panel.ColumnDefinitions[1].SharedSizeGroup = "MediaConflictActions";
        Grid.SetColumn(actions, 1);
        Border border = new()
        {
            Child = panel, Name = "MediaConflictRow", Tag = row.Id, Focusable = true, IsTabStop = false,
            Classes = { "workspace-card", "workspace-card-focusable" }
        };
        AutomationProperties.SetName(border, summary);
        ToolTip.SetTip(border, summary + "\n" + Texts.T("archive.media.sha256", row.CandidateSha256));
        border.GotFocus += (_, _) => SelectRow(index);
        border.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            SelectRow(index);
            if (e.Source is Visual source && !source.GetSelfAndVisualAncestors().OfType<Button>().Any())
                border.Focus(NavigationMethod.Pointer);
        }, RoutingStrategies.Tunnel);
        border.AddHandler(KeyDownEvent, OnRowArrow, RoutingStrategies.Tunnel);
        return border;
    }

    private void ArrangeComparison(double width)
    {
        bool stacked = width < StackedWidth;
        int columns = stacked ? 1 : 2;
        if (_body.ColumnDefinitions.Count == columns) return;
        _body.ColumnDefinitions = new(stacked ? "*" : "54*,46*");
        _body.RowDefinitions = new(stacked ? "2*,3*" : "*");
        Grid.SetColumn(_comparisonScroll, stacked ? 0 : 1);
        Grid.SetRow(_comparisonScroll, stacked ? 1 : 0);
        Grid.SetColumnSpan(_empty, stacked ? 1 : 2);
        Grid.SetRowSpan(_empty, stacked ? 2 : 1);

        _comparison.ColumnDefinitions = new(stacked ? "*" : "*,*");
        _comparison.RowDefinitions = new(stacked ? "*,*" : "*");
        Grid.SetColumn(_comparison.Children[1], stacked ? 0 : 1);
        Grid.SetRow(_comparison.Children[1], stacked ? 1 : 0);
    }

    private void OnRowArrow(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down) || _selectedIndex < 0) return;
        int next = Math.Clamp(_selectedIndex + (e.Key == Key.Up ? -1 : 1), 0, _loaded.Count - 1);
        FocusRow(next, NavigationMethod.Directional);
        e.Handled = true;
    }

    private void FocusRow(int index, NavigationMethod navigation)
    {
        SelectRow(index);
        Control row = _rows.Children[index];
        row.Focus(navigation);
        row.BringIntoView();
    }

    private void SelectRow(int index)
    {
        if (_closed || index == _selectedIndex || index >= _rows.Children.Count) return;
        if (_selectedIndex >= 0)
            _rows.Children[_selectedIndex].Classes.Set("workspace-card-active", false);
        _selectedIndex = index;
        _rows.Children[index].Classes.Set("workspace-card-active", true);
        SetPreview(_loaded[index]);
    }

    private void AddPreviewPane(PreviewPane pane)
    {
        pane.Viewport.MinHeight = 76;
        pane.Viewport.Children.Add(pane.Image);
        Grid preview = new() { Children = { pane.Viewport, pane.Placeholder } };
        Grid content = new() { RowDefinitions = new("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space4 };
        Grid.SetRow(preview, 1);
        Grid.SetRow(pane.Metadata, 2);
        content.Children.AddRange([pane.Title, preview, pane.Metadata]);
        _comparison.Children.Add(new Border { Child = content, Classes = { "workspace-card" } });

        pane.Viewport.SizeChanged += (_, _) => SetView(_view);
        pane.Viewport.PointerWheelChanged += (_, e) =>
        {
            if (pane.Image.Source == null || e.Delta.Y == 0) return;
            // A plain wheel scrolls the stacked preview. Ctrl+wheel zooms either layout.
            if (Bounds.Width < StackedWidth && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            Point point = e.GetPosition(pane.Viewport);
            Size bounds = pane.Viewport.Bounds.Size;
            SetView(_view.ZoomBy(Math.Pow(1.25, e.Delta.Y), pane.Dimensions,
                new Point(point.X - bounds.Width / 2, point.Y - bounds.Height / 2)));
            e.Handled = true;
        };
        pane.Viewport.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(pane.Viewport).Properties.IsLeftButtonPressed) return;
            pane.Viewport.Focus(NavigationMethod.Pointer);
            if (pane.Image.Source == null || _drag != null || MediaComparisonView.IsFitZoom(_view.Zoom)) return;
            _drag = e.Pointer;
            _lastPosition = e.GetPosition(pane.Viewport);
            e.Pointer.Capture(pane.Viewport);
        };
        pane.Viewport.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _drag) return;
            Point position = e.GetPosition(pane.Viewport);
            SetView(_view.Pan(pane.Dimensions, position - _lastPosition));
            _lastPosition = position;
        };
        pane.Viewport.PointerReleased += (_, e) =>
        {
            if (e.Pointer == _drag) EndPan();
        };
        pane.Viewport.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _drag) _drag = null;
        };
        pane.Viewport.KeyDown += (_, e) =>
        {
            OnRowArrow(pane.Viewport, e);
            if (e.Handled || pane.Image.Source == null || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
            MediaComparisonView requested = e.Key switch
            {
                Key.Add or Key.OemPlus => _view.ZoomBy(1.25, pane.Dimensions, default),
                Key.Subtract or Key.OemMinus => _view.ZoomBy(.8, pane.Dimensions, default),
                Key.D0 or Key.NumPad0 => MediaComparisonView.Fit,
                Key.Left => _view.Pan(pane.Dimensions, new Vector(40, 0)),
                Key.Right => _view.Pan(pane.Dimensions, new Vector(-40, 0)),
                _ => _view
            };
            if (requested == _view) return;
            SetView(requested);
            e.Handled = true;
        };
    }

    private void EndPan()
    {
        IPointer? pointer = _drag;
        _drag = null;
        pointer?.Capture(null);
    }

    private void SetView(MediaComparisonView requested)
    {
        // A missing second image leaves the readable one independently zoomable and pannable.
        MediaComparisonPane left = _active.Dimensions, right = _candidate.Dimensions;
        _view = requested.Clamp(left.Image.Width > 0 ? left : right, right.Image.Width > 0 ? right : left);
        PlacePreview(_active);
        PlacePreview(_candidate);
    }

    private void PlacePreview(PreviewPane pane)
    {
        Rect bounds = _view.Place(pane.Dimensions);
        Canvas.SetLeft(pane.Image, bounds.X);
        Canvas.SetTop(pane.Image, bounds.Y);
        pane.Image.Width = bounds.Width;
        pane.Image.Height = bounds.Height;
    }

    private void StopPreview()
    {
        _previewLoad?.Cancel();
        _previewLoad = null;
        EndPan();
        ResetPreview(_active);
        ResetPreview(_candidate);
    }

    private async Task DrainPreviewReadsAsync()
    {
        StopPreview();
        _previewRow = null;
        await Task.WhenAll(_previewReads).WaitAsync(TimeSpan.FromSeconds(15), _lifetime.Token);
        _previewReads.Clear();
    }

    private static void ResetPreview(PreviewPane pane)
    {
        Bitmap? bitmap = pane.Image.Source as Bitmap;
        pane.Image.Source = null;
        bitmap?.Dispose();
        pane.OriginalSize = pane.ImageSize = default;
        pane.SavedAt = null;
        pane.PlaceholderKey = null;
    }

    internal void RefreshBooruPreviewPrivacy()
    {
        if (_previewRow is { } row && BooruMediaIdentity.IsProviderNamespace(row.Resource)) RefreshPreviewPrivacy();
    }

    private void RefreshPreviewPrivacy()
    {
        if (_closed || _previewRow is not { } row) return;
        StopPreview();
        _previewRow = null;
        SetPreview(row);
    }

    private void SetPreview(MediaConflictRow? row)
    {
        if (_busy || ReferenceEquals(_previewRow, row)) return;
        StopPreview();
        _previewRow = row;
        _view = MediaComparisonView.Fit;
        if (row == null) return;
        bool hidden = _localPreview?.IsActive == true;
        SetPreviewPlaceholders(row, hidden ? "booru.previewPrivacy.hidden" : row.ReadPreviews == null
            ? "transfer.conflicts.compare.missing" : "media.compare.loading");
        if (hidden || row.ReadPreviews == null) return;
        CancellationTokenSource request = new();
        _previewLoad = request;
        Task running = OpenActions.StartObserved(() => LoadPreviewAsync(row, request), "media.conflicts.preview");
        _previewReads.RemoveAll(static task => task.IsCompleted);
        if (!running.IsCompleted) _previewReads.Add(running);
    }

    private void SetPreviewPlaceholders(MediaConflictRow row, string key)
    {
        _active.PlaceholderKey = _candidate.PlaceholderKey = key;
        UpdatePreviewText(_active, row.ActiveBytes);
        UpdatePreviewText(_candidate, row.CandidateBytes);
    }

    private async Task LoadPreviewAsync(MediaConflictRow row, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        bool booru = BooruMediaIdentity.IsProviderNamespace(row.Resource);
        Task<bool> AllowsBooruPreviewAsync() => Task.Run(() => _allowsBooruPreview?.Invoke(row.Resource, token) == true, token);
        try
        {
            if (_previewStarted is { } started)
            {
                TimeSpan wait = TimeSpan.FromMilliseconds(PreviewIntervalMilliseconds) - Stopwatch.GetElapsedTime(started);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
            }
            _previewStarted = Stopwatch.GetTimestamp();
            if (booru && !await AllowsBooruPreviewAsync())
            {
                token.ThrowIfCancellationRequested();
                SetPreviewPlaceholders(row, "booru.previewPrivacy.hidden");
                return;
            }
            token.ThrowIfCancellationRequested();
            var (active, candidate) = await row.ReadPreviews!(token);
            if (booru && !await AllowsBooruPreviewAsync())
            {
                token.ThrowIfCancellationRequested();
                SetPreviewPlaceholders(row, "booru.previewPrivacy.hidden");
                return;
            }
            token.ThrowIfCancellationRequested();
            Func<Task<bool>>? canPublish = booru ? AllowsBooruPreviewAsync : null;
            await Task.WhenAll(LoadPaneAsync(_active, active, row.ActiveBytes, canPublish, token),
                LoadPaneAsync(_candidate, candidate, row.CandidateBytes, canPublish, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (token.IsCancellationRequested) return;
            SetPreviewPlaceholders(row, "transfer.conflicts.compare.unreadable");
        }
        finally
        {
            if (ReferenceEquals(_previewLoad, request)) _previewLoad = null;
            request.Dispose();
        }
    }

    private async Task LoadPaneAsync(PreviewPane pane, MediaConflictPreview? preview, long bytes,
        Func<Task<bool>>? canPublish, CancellationToken token)
    {
        pane.OriginalSize = new Size(preview?.Width ?? 0, preview?.Height ?? 0);
        pane.SavedAt = preview?.SavedAt;
        UpdatePreviewText(pane, bytes);
        Bitmap? bitmap = null;
        string? reason = "transfer.conflicts.compare.missing";
        try
        {
            if (preview?.Original is { } entry)
            {
                // Ask for a little more than the displayed fit so zoom reveals detail within the gallery's pixel budget.
                Size target = MediaComparisonDecode.Initial(pane.Viewport.Bounds.Size, RenderScaling * 2);
                GalleryDecodeRequest.Fit fit = new(Math.Min(2048, target.Width), Math.Min(2048, target.Height));
                if (entry.Kind == SavedMediaKind.Video)
                {
                    bitmap = await ReadPosterAsync(entry, preview.Poster, fit, token);
                    reason = "transfer.conflicts.compare.noPoster";
                }
                else
                {
                    GalleryImageInfo info;
                    (bitmap, info) = await GalleryImageDecoder.DecodeAsync(entry, fit, token);
                    token.ThrowIfCancellationRequested();
                    pane.OriginalSize = new Size(info.Width, info.Height);
                }
            }
            token.ThrowIfCancellationRequested();
            if (bitmap != null)
            {
                bool allowed = canPublish == null || await canPublish();
                token.ThrowIfCancellationRequested();
                if (allowed)
                {
                    pane.ImageSize = preview?.Original?.Kind == SavedMediaKind.Video
                        ? new Size(bitmap.PixelSize.Width, bitmap.PixelSize.Height) : pane.OriginalSize;
                    pane.Image.Source = bitmap;
                    bitmap = null;
                    reason = null;
                    SetView(_view);
                }
                else reason = "booru.previewPrivacy.hidden";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        { reason = "transfer.conflicts.compare.unreadable"; }
        finally { bitmap?.Dispose(); }
        if (token.IsCancellationRequested) return;
        pane.PlaceholderKey = reason;
        UpdatePreviewText(pane, bytes);
    }

    private static async Task<Bitmap?> ReadPosterAsync(GalleryEntry entry, Storage.MediaDerivedRepresentation? poster,
        GalleryDecodeRequest.Fit fit, CancellationToken token)
    {
        Config.MediaDecoderOptions limits = Config.MediaDecoderOptions.Current;
        if (poster is { Blob: { } blob } && blob.Actual.Length <= limits.ImageBytes)
        {
            return await Task.Run(async () =>
            {
                await using (await entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId, MediaTileThumbnails.Verified, token)
                    .ConfigureAwait(false)) { }
                await using Stream input = await entry.Manifest.OpenVerifiedDerivedReadAsync(poster, token).ConfigureAwait(false);
                GalleryImageInfo info = GalleryImageDecoder.Inspect(input, limits.ImagePixels, token: token,
                    configuredMegapixels: limits.ImageMP);
                using IDisposable lease = await PixelDecodeAdmission.Shared.AcquireAsync(info.Pixels * 8, token, foreground: true)
                    .ConfigureAwait(false);
                input.Position = 0;
                token.ThrowIfCancellationRequested();
                return GalleryImageDecoder.DecodeFit(input, GalleryFitTarget.Calculate(info, fit), limits.ImagePixels);
            }, token).ConfigureAwait(false);
        }
        using IDisposable inputLease = await VideoPosterCache.PreviewInputs
            .AcquireAsync(VideoPosterCache.MaximumPngBytes, token, foreground: true).ConfigureAwait(false);
        byte[]? png = await VideoPosterCache.TryGetCachedPngAsync(entry.Manifest, entry.Asset, null, token, MediaTileThumbnails.Verified)
            .ConfigureAwait(false);
        return png == null ? null : await VideoPosterCache.DecodeBitmapAsync(png, entry.Asset.AssetId,
            (int)fit.PhysicalWidth, (int)fit.PhysicalHeight, token).ConfigureAwait(false);
    }

    private static void UpdatePreviewText(PreviewPane pane, long? bytes)
    {
        pane.Title.Text = Texts.T(pane.TitleKey);
        AutomationProperties.SetName(pane.Viewport, pane.Title.Text);
        pane.Placeholder.IsVisible = pane.PlaceholderKey != null;
        pane.Placeholder.Text = pane.PlaceholderKey == null ? null : Texts.T(pane.PlaceholderKey);
        if (bytes is not { } length) return;
        string dimensions = pane.OriginalSize.Width > 0 && pane.OriginalSize.Height > 0
            ? $"{pane.OriginalSize.Width:0} × {pane.OriginalSize.Height:0}"
            : Texts.T("transfer.conflicts.compare.dimensionsUnknown");
        string date = pane.SavedAt?.ToLocalTime().ToString("g", Texts.Culture) ?? Texts.T("transfer.conflicts.compare.dateUnknown");
        pane.Metadata.Text = $"{dimensions} · {SizeText.Format(length)} · {date}";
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
