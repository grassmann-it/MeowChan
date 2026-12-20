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
using Avalonia.Controls.Templates;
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
    Justification = "Closed cancels and disposes the token sources owned by the window.")]
internal sealed class MediaConflictsDialog : Window
{
    private readonly DialogContentSize _contentSize = new();
    private const int DefaultPageSize = 100;
    private const double StackedWidth = 900;
    private const double ThumbnailSize = 36;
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

    private sealed class RowThumbnails(Border activeFrame, Image activeImage, Border candidateFrame, Image candidateImage)
    {
        internal readonly Border ActiveFrame = activeFrame;
        internal readonly Image ActiveImage = activeImage;
        internal readonly Border CandidateFrame = candidateFrame;
        internal readonly Image CandidateImage = candidateImage;
    }

    private readonly Func<int, int, CancellationToken, Task<MediaConflictPage>> _list;
    private readonly Func<string, MediaConflictUserAction, CancellationToken, Task<MediaConflictActionOutcome>> _decide;
    private readonly TextBlock _status = new() { Name = "MediaConflictsStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "MediaConflictsError", TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaConflictsEmpty", string.Empty, sentenceName: "MediaConflictsEmptyText");
    private readonly TextBlock _listTitle = new()
    {
        Name = "MediaConflictsListTitle",
        TextWrapping = TextWrapping.Wrap,
        FontWeight = FontWeight.SemiBold,
        Classes = { "tnum" }
    };
    private readonly Grid _listColumn = new() { Name = "MediaConflictsListColumn", RowDefinitions = new("Auto,*"), RowSpacing = WorkspaceMetrics.Space8 };
    private readonly StackPanel _rows = new() { Name = "MediaConflictsRows", Spacing = WorkspaceMetrics.Space8 };
    private readonly Grid _body = new() { RowSpacing = WorkspaceMetrics.Space12, ColumnSpacing = WorkspaceMetrics.Space12 };
    private readonly Grid _comparison = new() { Name = "MediaConflictComparison", RowSpacing = WorkspaceMetrics.Space8, ColumnSpacing = WorkspaceMetrics.Space8 };
    private readonly Grid _actions = new() { Name = "MediaConflictActions", ColumnDefinitions = new("*,*,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
    private readonly PreviewPane _active = new("MediaConflictActive", "transfer.conflicts.compare.active");
    private readonly PreviewPane _candidate = new("MediaConflictCandidate", "transfer.conflicts.compare.candidate");
    private readonly ScrollViewer _listScroll;
    private readonly ScrollViewer _comparisonScroll;
    private readonly Button _discard = new()
    {
        Name = "MediaConflictDiscard",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly Button _promote = new()
    {
        Name = "MediaConflictPromote",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly Button _keep = new()
    {
        Name = "MediaConflictKeep",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly Button _more = new() { Name = "MediaConflictsMore", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _close = new() { Name = "MediaConflictsClose" };
    private readonly Button _reclaim = new() { Name = "MediaConflictsReclaim" };
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _previewReclaim;
    private readonly Func<CancellationToken, Task<MeowChan.Archive.MediaReclaimSummary>>? _doReclaim;
    private readonly LocalPreviewPolicy? _localPreview;
    private readonly Func<ResourceId, CancellationToken, bool>? _allowsBooruPreview;
    private MeowChan.Archive.MediaReclaimSummary? _reclaimQuote;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<MediaConflictRow> _loaded = new();
    private readonly List<RowThumbnails> _rowThumbnails = new();
    private readonly Dictionary<string, (Bitmap? Active, Bitmap? Candidate)> _thumbnailCache = new(StringComparer.Ordinal);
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
    private bool _previewDeferred;
    private readonly List<Task> _previewReads = [];
    private CancellationTokenSource? _previewLoad;
    private CancellationTokenSource? _thumbnailLoad;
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
        IconButtons.WithText(_more, "list");
        _close.Click += (_, _) => RequestClose();
        _reclaim.Click += async (_, _) => await ReclaimAsync();
        IconButtons.WithText(_reclaim, "hard-drive");
        ConfigureDecisionActions();
        // Body: compact conflict list with dual thumbnails on the left, side-by-side comparison on the right,
        // and one equal-width decision row below both; error strip: failure outcomes; footer: Reclaim and Close.
        StackPanel content = new() { Spacing = WorkspaceMetrics.Space12 };
        content.Children.Add(_rows); content.Children.Add(_more);
        _listScroll = new()
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(_listScroll, 1);
        _listColumn.Children.AddRange([_listTitle, _listScroll]);
        _comparisonScroll = new()
        {
            Name = "MediaConflictComparisonScroll", Content = _comparison,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        AddPreviewPane(_active);
        AddPreviewPane(_candidate);
        _body.Children.AddRange([_listColumn, _comparisonScroll, _actions, _empty]);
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
            StopThumbnails();
            StopPreview();
            ClearThumbnails();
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
    internal MediaConflictRow? SelectedRow => _selectedIndex >= 0 && _selectedIndex < _loaded.Count ? _loaded[_selectedIndex] : null;

    private void ConfigureDecisionActions()
    {
        // I1b: keep-both and use-alternative carry the check icon (centred together with the text);
        // keep-active (which discards the alternative) stays text-only for its destructive confirmation.
        _discard.ContentTemplate = new FuncDataTemplate<object>((content, _) => new TextBlock
        {
            Text = content?.ToString(),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        IconButtons.WithText(_promote, "check", wrapLabel: true);
        IconButtons.WithText(_keep, "check", wrapLabel: true);

        _discard.Click += async (_, _) =>
        {
            if (_busy || SelectedRow is not { } row) return;
            if (_confirming == row.Id) await DecideAsync(row, MediaConflictUserAction.Discard);
            else { _confirmingPromote = null; _confirming = row.Id; UpdateDecisionActions(); }
        };
        // Promote needs its own confirmation: it changes which bytes the slot serves. The old active
        // version stays referenced until a later cleanup, so the action is not destructive by itself.
        _promote.Click += async (_, _) =>
        {
            if (_busy || SelectedRow is not { } row) return;
            if (_confirmingPromote == row.Id) await DecideAsync(row, MediaConflictUserAction.Promote);
            else { _confirming = null; _confirmingPromote = row.Id; UpdateDecisionActions(); }
        };
        _keep.Click += async (_, _) =>
        {
            if (_busy || SelectedRow is not { } row) return;
            await DecideAsync(row, MediaConflictUserAction.Keep);
        };

        Grid.SetColumn(_discard, 0);
        Grid.SetColumn(_promote, 1);
        Grid.SetColumn(_keep, 2);
        _actions.Children.AddRange([_discard, _promote, _keep]);
    }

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
        _discard.IsEnabled = false;
        _promote.IsEnabled = false;
        _keep.IsEnabled = false;
        if (_loaded.Count == 0) UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        bool showLoading = _loaded.Count == 0 && (_busy || !_hasLoaded);
        bool showEmpty = _loaded.Count == 0 && !showLoading && !_readFailed;
        if (!showLoading && !_readFailed) _contentSize.Empty(this, showEmpty);
        if (showLoading) _empty.Show(Texts.T("resume.history.loading"));
        else if (showEmpty) _empty.Show(Texts.T("transfer.conflicts.empty"));
        _empty.IsVisible = showLoading || showEmpty;
        _listColumn.IsVisible = _comparisonScroll.IsVisible = _actions.IsVisible = _loaded.Count > 0;
    }

    private async Task LoadAsync(bool append, string? advanceFromId = null, int fallbackIndex = 0, Button? focusedAction = null)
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
            PruneThumbnailCache();
            _total = page.Total;
            _hasLoaded = true;
            _readFailed = false;
            _statusBoard.ListRead(_loaded.Count);
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { return; }
        catch (Exception) { _hasLoaded = true; _readFailed = _loaded.Count == 0; _statusBoard.ListReadFailed(); }
        finally { _busy = false; }
        if (!_closed) Render(advanceFromId, fallbackIndex, focusedAction);
    }

    private async Task DecideAsync(MediaConflictRow row, MediaConflictUserAction action)
    {
        if (_busy || _closed) return;
        int decidedIndex = Math.Max(0, _selectedIndex);
        Button? focusedAction = FocusManager?.GetFocusedElement() is Button button
            && (ReferenceEquals(button, _discard) || ReferenceEquals(button, _promote) || ReferenceEquals(button, _keep))
            ? button : null;
        bool advance = false;
        SetBusy(true);
        try
        {
            await DrainPreviewReadsAsync();
            MediaConflictActionOutcome outcome = await _decide(row.Id, action, _lifetime.Token);
            _statusBoard.DecisionRecorded();
            if (outcome is MediaConflictActionOutcome.Applied or MediaConflictActionOutcome.AlreadyApplied)
            {
                InvalidateRowThumbnails(row.Id);
                advance = true;
            }
            else
                _statusBoard.DecisionFailed(MediaConflictStatus.Failure(outcome == MediaConflictActionOutcome.Unavailable
                    ? "transfer.conflicts.error.promoteUnavailable" : "transfer.conflicts.error.action"));
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { return; }
        catch (Exception) { _statusBoard.DecisionFailed(MediaConflictStatus.Failure("transfer.conflicts.error.action")); }
        finally { _busy = false; _confirming = null; _confirmingPromote = null; }
        if (!_closed) await LoadAsync(append: false, advance ? row.Id : null, decidedIndex, focusedAction);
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
                ClearThumbnails();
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

    private void Render(string? advanceFromId = null, int fallbackIndex = 0, Button? focusedAction = null)
    {
        Control? focused = FocusManager?.GetFocusedElement() as Control;
        Border? focusedRow = focused?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name == "MediaConflictRow");
        string? selectedId = (_rows.Children.ElementAtOrDefault(_selectedIndex) as Control)?.Tag as string;
        int currentFallback = _selectedIndex >= 0 ? _selectedIndex : fallbackIndex;
        _reclaim.Content = _reclaimQuote is { } q
            ? Texts.T("transfer.conflicts.reclaim.confirmWithSize", SizeText.Format(q.Bytes), q.Roots) : Texts.T("transfer.conflicts.reclaim");
        _reclaim.Classes.Set("danger", _reclaimQuote is not null);
        _reclaim.IsEnabled = !_busy;
        Title = Texts.T("transfer.conflicts.title");
        _listTitle.Text = Texts.T("transfer.conflicts.listCount", _total);
        _close.Content = Texts.T("action.close");
        _close.IsEnabled = !_busy;
        _more.Content = Texts.T("transfer.conflicts.more", _loaded.Count, _total);
        _more.IsVisible = _loaded.Count < _total;
        _more.IsEnabled = !_busy;
        // Reclaim and More change their words (confirmation, counts); the accessible names follow them.
        AutomationProperties.SetName(_reclaim, (string)_reclaim.Content);
        AutomationProperties.SetName(_close, (string)_close.Content);
        AutomationProperties.SetName(_more, (string)_more.Content);
        AutomationProperties.SetName(_rows, _listTitle.Text);
        _rows.Children.Clear();
        _rowThumbnails.Clear();
        // Resolve at render time so a language switch re-renders the pending outcome as well.
        MediaConflictStatus display = _statusBoard.Display;
        bool failure = display.Tone == MediaConflictStatusTone.Failure;
        string message = display.Resolve();
        _error.Text = failure ? message : string.Empty;
        _status.Text = failure ? string.Empty : message;
        UpdateEmptyState();
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text) && !(_empty.IsVisible && display.Key == "transfer.conflicts.empty");
        for (int index = 0; index < _loaded.Count; index++) _rows.Children.Add(BuildRow(_loaded[index], index));
        int nextIndex = ResolveSelectedIndex(_loaded, selectedId, advanceFromId, currentFallback);
        _selectedIndex = -1;
        if (nextIndex >= 0) SelectRow(nextIndex, preserveConfirmation: advanceFromId == null && _loaded[nextIndex].Id == selectedId);
        else
        {
            _confirming = null;
            _confirmingPromote = null;
            UpdateDecisionActions();
            SetPreview(null);
        }
        UpdatePreviewText(_active, _previewRow?.ActiveBytes);
        UpdatePreviewText(_candidate, _previewRow?.CandidateBytes);
        if (advanceFromId != null && _selectedIndex >= 0)
            _rows.Children[_selectedIndex].BringIntoView();
        if (focusedAction != null && _selectedIndex >= 0)
            (focusedAction.IsEnabled ? (Control)focusedAction : _rows.Children[_selectedIndex]).Focus(NavigationMethod.Tab);
        else if (focusedRow != null && _selectedIndex >= 0)
            _rows.Children[_selectedIndex].Focus(NavigationMethod.Tab);
    }

    private void UpdateDecisionActions()
    {
        MediaConflictRow? row = SelectedRow;
        bool openOrKept = row is { Status: MediaConflictUserStatus.Open or MediaConflictUserStatus.Kept };
        bool confirmDiscard = row != null && _confirming == row.Id;
        bool confirmPromote = row != null && _confirmingPromote == row.Id;

        _discard.Content = confirmDiscard
            ? Texts.T("transfer.conflicts.confirmDiscardWithSize", SizeText.Format(row!.CandidateBytes))
            : Texts.T("transfer.conflicts.discard");
        _discard.Classes.Set("danger", confirmDiscard);
        _discard.IsEnabled = !_busy && openOrKept;

        _promote.Content = confirmPromote
            ? Texts.T("transfer.conflicts.confirmPromoteWithSize", SizeText.Format(row!.CandidateBytes))
            : Texts.T("transfer.conflicts.promote");
        _promote.IsEnabled = !_busy && openOrKept;

        _keep.Content = Texts.T("transfer.conflicts.keep");
        _keep.IsEnabled = !_busy && row is { Status: MediaConflictUserStatus.Open };

        foreach (Button action in new[] { _discard, _promote, _keep })
            AutomationProperties.SetName(action, SelectedActionName((string)action.Content!, row));
    }

    /// <summary>
    /// Selects the next open conflict after a decision (wrapping around when earlier rows remain open),
    /// or restores the previously selected conflict across ordinary reloads.
    /// </summary>
    internal static int ResolveSelectedIndex(IReadOnlyList<MediaConflictRow> rows, string? selectedId,
        string? advanceFromId, int fallbackIndex)
    {
        if (rows.Count == 0) return -1;
        if (advanceFromId != null)
        {
            int decided = IndexOfId(rows, advanceFromId);
            int start = decided >= 0 ? decided + 1 : Math.Clamp(fallbackIndex, 0, rows.Count - 1);
            for (int offset = 0; offset < rows.Count; offset++)
            {
                int candidate = (start + offset) % rows.Count;
                if (rows[candidate].Status == MediaConflictUserStatus.Open) return candidate;
            }
            return decided >= 0 ? decided : Math.Clamp(fallbackIndex, 0, rows.Count - 1);
        }
        int restored = selectedId == null ? -1 : IndexOfId(rows, selectedId);
        return restored >= 0 ? restored : Math.Clamp(fallbackIndex, 0, rows.Count - 1);
    }

    private static int IndexOfId(IReadOnlyList<MediaConflictRow> rows, string id)
    {
        for (int index = 0; index < rows.Count; index++)
            if (rows[index].Id == id) return index;
        return -1;
    }

    private Control BuildRow(MediaConflictRow row, int index)
    {
        string summary = RowSummary(row);
        (Border activeFrame, Image activeImage) = CreateThumbnailSlot("MediaConflictActiveThumbnail", "MediaConflictActiveThumbImage");
        (Border candidateFrame, Image candidateImage) = CreateThumbnailSlot("MediaConflictCandidateThumbnail", "MediaConflictCandidateThumbImage");
        RowThumbnails thumbsSlot = new(activeFrame, activeImage, candidateFrame, candidateImage);
        _rowThumbnails.Add(thumbsSlot);
        if (_localPreview?.IsActive != true && _thumbnailCache.TryGetValue(row.Id, out var cached))
            ApplyRowThumbnails(thumbsSlot, cached.Active, cached.Candidate);

        StackPanel thumbs = new()
        {
            Name = "MediaConflictThumbnails",
            Orientation = Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { activeFrame, candidateFrame }
        };
        AutomationProperties.SetAccessibilityView(thumbs, AccessibilityView.Raw);

        TextBlock text = new()
        {
            Name = "MediaConflictLocation",
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Text = LocationText(row)
        };
        AutomationProperties.SetName(text, text.Text);
        TextBlock status = new()
        {
            Name = "MediaConflictStatus",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "workspace-meta" },
            Text = StatusLabel(row.Status)
        };
        StackPanel info = new()
        {
            Name = "MediaConflictInfo",
            Spacing = WorkspaceMetrics.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { text, status }
        };
        Grid.SetColumn(info, 1);
        Grid panel = new()
        {
            Name = "MediaConflictCardGrid",
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { thumbs, info }
        };
        Border border = new()
        {
            Child = panel, Name = "MediaConflictRow", Tag = row.Id, Focusable = true, IsTabStop = false,
            Classes = { "workspace-card", "workspace-card-focusable" }
        };
        AutomationProperties.SetName(border, summary);
        ToolTip.SetTip(border, summary);
        border.GotFocus += (_, _) => SelectRow(index);
        border.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            SelectRow(index);
            border.Focus(NavigationMethod.Pointer);
        }, RoutingStrategies.Tunnel);
        border.AddHandler(KeyDownEvent, OnRowArrow, RoutingStrategies.Tunnel);
        return border;
    }

    private static (Border Frame, Image Image) CreateThumbnailSlot(string frameName, string imageName)
    {
        Image image = new()
        {
            Name = imageName,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false
        };
        Border frame = new()
        {
            Name = frameName,
            Width = ThumbnailSize,
            Height = ThumbnailSize,
            ClipToBounds = true,
            Child = image,
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
            Classes = { "workspace-thumb-placeholder" }
        };
        return (frame, image);
    }

    private static void ApplyRowThumbnails(RowThumbnails target, Bitmap? active, Bitmap? candidate)
    {
        ApplyThumbnailSlot(target.ActiveFrame, target.ActiveImage, active);
        ApplyThumbnailSlot(target.CandidateFrame, target.CandidateImage, candidate);
    }

    private static void ApplyThumbnailSlot(Border frame, Image image, Bitmap? bitmap)
    {
        image.Source = bitmap;
        frame.Classes.Set("workspace-thumb-placeholder", bitmap == null);
        if (bitmap == null) frame.ClearValue(Border.BackgroundProperty);
        else frame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
    }

    private void ArrangeComparison(double width)
    {
        bool stacked = width < StackedWidth;
        int columns = stacked ? 1 : 2;
        if (_body.ColumnDefinitions.Count == columns) return;
        _body.ColumnDefinitions = new(stacked ? "*" : "32*,68*");
        _body.RowDefinitions = new(stacked ? "2*,3*,Auto" : "*,Auto");
        Grid.SetColumn(_listColumn, 0);
        Grid.SetRow(_listColumn, 0);
        Grid.SetColumn(_comparisonScroll, stacked ? 0 : 1);
        Grid.SetRow(_comparisonScroll, stacked ? 1 : 0);
        Grid.SetColumn(_actions, 0);
        Grid.SetRow(_actions, stacked ? 2 : 1);
        Grid.SetColumnSpan(_actions, stacked ? 1 : 2);
        Grid.SetColumnSpan(_empty, stacked ? 1 : 2);
        Grid.SetRowSpan(_empty, stacked ? 3 : 2);

        _comparison.ColumnDefinitions = new(stacked ? "*" : "*,*");
        _comparison.RowDefinitions = new(stacked ? "*,*" : "*");
        Grid.SetColumn(_comparison.Children[1], stacked ? 0 : 1);
        Grid.SetRow(_comparison.Children[1], stacked ? 1 : 0);
    }

    private void OnRowArrow(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _selectedIndex < 0 || _loaded.Count == 0) return;
        int next = e.Key switch
        {
            Key.Up => Math.Max(0, _selectedIndex - 1),
            Key.Down => Math.Min(_loaded.Count - 1, _selectedIndex + 1),
            Key.Home => 0,
            Key.End => _loaded.Count - 1,
            _ => -1
        };
        if (next < 0) return;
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

    private void SelectRow(int index, bool preserveConfirmation = false)
    {
        if (_closed || index < 0 || index == _selectedIndex || index >= _rows.Children.Count) return;
        if (_selectedIndex >= 0 && _selectedIndex < _rows.Children.Count)
        {
            Control previous = _rows.Children[_selectedIndex];
            previous.Classes.Set("workspace-card-active", false);
            previous.IsTabStop = false;
        }
        _selectedIndex = index;
        Control current = _rows.Children[index];
        current.Classes.Set("workspace-card-active", true);
        current.IsTabStop = true;
        if (!preserveConfirmation)
        {
            _confirming = null;
            _confirmingPromote = null;
        }
        UpdateDecisionActions();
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
            // A plain wheel scrolls the stacked preview; the shared zoom gesture works in either layout.
            if (Bounds.Width < StackedWidth && !ItemActivation.IsZoomWheel(e.KeyModifiers)) return;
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
        _previewDeferred = false;
        EndPan();
        ResetPreview(_active);
        ResetPreview(_candidate);
    }

    private void StopThumbnails()
    {
        _thumbnailLoad?.Cancel();
        _thumbnailLoad = null;
    }

    private void ClearThumbnails()
    {
        foreach (RowThumbnails row in _rowThumbnails) ApplyRowThumbnails(row, null, null);
        if (_thumbnailCache.Count == 0) return;
        (Bitmap? Active, Bitmap? Candidate)[] bitmaps = _thumbnailCache.Values.ToArray();
        _thumbnailCache.Clear();
        foreach ((Bitmap? active, Bitmap? candidate) in bitmaps)
        {
            active?.Dispose();
            candidate?.Dispose();
        }
    }

    private void PruneThumbnailCache()
    {
        if (_thumbnailCache.Count == 0) return;
        HashSet<string> live = new(_loaded.Select(static row => row.Id), StringComparer.Ordinal);
        foreach (string stale in _thumbnailCache.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            if (_thumbnailCache.Remove(stale, out var cached))
            {
                cached.Active?.Dispose();
                cached.Candidate?.Dispose();
            }
        }
    }

    private void InvalidateRowThumbnails(string rowId)
    {
        if (!_thumbnailCache.Remove(rowId, out var cached)) return;
        int index = IndexOfId(_loaded, rowId);
        if (index >= 0 && index < _rowThumbnails.Count) ApplyRowThumbnails(_rowThumbnails[index], null, null);
        cached.Active?.Dispose();
        cached.Candidate?.Dispose();
    }

    private void StoreRowThumbnails(string rowId, Bitmap? active, Bitmap? candidate)
    {
        if (_closed || _localPreview?.IsActive == true)
        {
            active?.Dispose();
            candidate?.Dispose();
            return;
        }
        int index = IndexOfId(_loaded, rowId);
        if (index >= 0 && index < _rowThumbnails.Count)
            ApplyRowThumbnails(_rowThumbnails[index], active, candidate);
        if (_thumbnailCache.Remove(rowId, out var previous))
        {
            if (!ReferenceEquals(previous.Active, active)) previous.Active?.Dispose();
            if (!ReferenceEquals(previous.Candidate, candidate)) previous.Candidate?.Dispose();
        }
        if (index >= 0) _thumbnailCache[rowId] = (active, candidate);
        else
        {
            active?.Dispose();
            candidate?.Dispose();
        }
    }

    private async Task DrainPreviewReadsAsync()
    {
        StopThumbnails();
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
        if (_loaded.Any(static row => BooruMediaIdentity.IsProviderNamespace(row.Resource))) RefreshPreviewPrivacy();
    }

    private void RefreshPreviewPrivacy()
    {
        if (_closed) return;
        StopThumbnails();
        MediaConflictRow? row = _previewRow;
        StopPreview();
        ClearThumbnails();
        _previewRow = null;
        SetPreview(row);
    }

    private void SetPreview(MediaConflictRow? row)
    {
        if (ReferenceEquals(_previewRow, row) && (!_previewDeferred || _busy)) return;
        StopPreview();
        _previewRow = row;
        _view = MediaComparisonView.Fit;
        if (row == null) return;
        bool hidden = _localPreview?.IsActive == true;
        SetPreviewPlaceholders(row, hidden ? "booru.previewPrivacy.hidden" : row.ReadPreviews == null
            ? "transfer.conflicts.compare.missing" : "media.compare.loading");
        if (hidden)
        {
            StopThumbnails();
            ClearThumbnails();
            return;
        }
        // Keep the comparison in step with selection, but defer new reads until the busy operation renders again.
        if (_busy)
        {
            _previewDeferred = true;
            return;
        }
        if (row.ReadPreviews == null)
        {
            QueueRowThumbnails();
            return;
        }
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

    private GalleryDecodeRequest.Fit ThumbnailFit()
    {
        double edge = Math.Min(160, Math.Ceiling(ThumbnailSize * Math.Max(1, RenderScaling) * 2));
        return new(edge, edge);
    }

    private async Task LoadPreviewAsync(MediaConflictRow row, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        bool booru = BooruMediaIdentity.IsProviderNamespace(row.Resource);
        Task<bool> AllowsBooruPreviewAsync() => Task.Run(() => _allowsBooruPreview?.Invoke(row.Resource, token) == true, token);
        bool continueThumbnails = false;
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
                continueThumbnails = true;
                return;
            }
            token.ThrowIfCancellationRequested();
            var (active, candidate) = await row.ReadPreviews!(token);
            if (booru && !await AllowsBooruPreviewAsync())
            {
                token.ThrowIfCancellationRequested();
                SetPreviewPlaceholders(row, "booru.previewPrivacy.hidden");
                continueThumbnails = true;
                return;
            }
            token.ThrowIfCancellationRequested();
            Func<Task<bool>>? canPublish = booru ? AllowsBooruPreviewAsync : null;
            await Task.WhenAll(LoadPaneAsync(_active, active, row.ActiveBytes, canPublish, token),
                LoadPaneAsync(_candidate, candidate, row.CandidateBytes, canPublish, token));
            if (!token.IsCancellationRequested && !_thumbnailCache.ContainsKey(row.Id))
                await PopulateRowThumbnailsAsync(row.Id, active, candidate, canPublish, token);
            continueThumbnails = !token.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (token.IsCancellationRequested) return;
            SetPreviewPlaceholders(row, "transfer.conflicts.compare.unreadable");
            if (!_thumbnailCache.ContainsKey(row.Id)) StoreRowThumbnails(row.Id, null, null);
            continueThumbnails = true;
        }
        finally
        {
            if (ReferenceEquals(_previewLoad, request)) _previewLoad = null;
            request.Dispose();
        }
        if (continueThumbnails && !_closed && !_busy) QueueRowThumbnails();
    }

    private void QueueRowThumbnails()
    {
        StopThumbnails();
        if (_busy || _closed || _localPreview?.IsActive == true) return;
        bool hasPending = false;
        for (int index = 0; index < _loaded.Count; index++)
        {
            MediaConflictRow row = _loaded[index];
            if (!ReferenceEquals(row, _previewRow) && row.ReadPreviews != null && !_thumbnailCache.ContainsKey(row.Id))
            {
                hasPending = true;
                break;
            }
        }
        if (!hasPending) return;
        _previewReads.RemoveAll(static task => task.IsCompleted);
        Task[] priorReads = _previewReads.ToArray();
        CancellationTokenSource request = new();
        _thumbnailLoad = request;
        Task running = OpenActions.StartObserved(() => LoadUnselectedThumbnailsAsync(request, priorReads), "media.conflicts.thumbnails");
        if (!running.IsCompleted) _previewReads.Add(running);
    }

    private async Task LoadUnselectedThumbnailsAsync(CancellationTokenSource request, Task[] priorReads)
    {
        CancellationToken token = request.Token;
        try
        {
            if (priorReads.Length > 0)
                await Task.WhenAll(priorReads).WaitAsync(token);
            for (int index = 0; index < _loaded.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (_busy || _closed || _localPreview?.IsActive == true) return;
                MediaConflictRow row = _loaded[index];
                if (ReferenceEquals(row, _previewRow) || row.ReadPreviews == null || _thumbnailCache.ContainsKey(row.Id))
                    continue;
                bool booru = BooruMediaIdentity.IsProviderNamespace(row.Resource);
                Task<bool> AllowsBooruPreviewAsync() => Task.Run(() => _allowsBooruPreview?.Invoke(row.Resource, token) == true, token);
                if (booru && !await AllowsBooruPreviewAsync()) continue;
                token.ThrowIfCancellationRequested();
                try
                {
                    var (active, candidate) = await row.ReadPreviews(token);
                    if (booru && !await AllowsBooruPreviewAsync()) continue;
                    token.ThrowIfCancellationRequested();
                    await PopulateRowThumbnailsAsync(row.Id, active, candidate, booru ? AllowsBooruPreviewAsync : null, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or InvalidOperationException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
                {
                    if (token.IsCancellationRequested) return;
                    StoreRowThumbnails(row.Id, null, null);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_thumbnailLoad, request)) _thumbnailLoad = null;
            request.Dispose();
        }
    }

    private async Task PopulateRowThumbnailsAsync(string rowId, MediaConflictPreview? active, MediaConflictPreview? candidate,
        Func<Task<bool>>? canPublish, CancellationToken token)
    {
        Bitmap? activeThumb = null, candidateThumb = null;
        try
        {
            GalleryDecodeRequest.Fit fit = ThumbnailFit();
            activeThumb = await DecodeThumbnailAsync(active, fit, canPublish, token);
            candidateThumb = await DecodeThumbnailAsync(candidate, fit, canPublish, token);
            token.ThrowIfCancellationRequested();
            StoreRowThumbnails(rowId, activeThumb, candidateThumb);
            activeThumb = candidateThumb = null;
        }
        finally
        {
            activeThumb?.Dispose();
            candidateThumb?.Dispose();
        }
    }

    private static async Task<Bitmap?> DecodeThumbnailAsync(MediaConflictPreview? preview, GalleryDecodeRequest.Fit fit,
        Func<Task<bool>>? canPublish, CancellationToken token)
    {
        if (preview?.Original is not { } entry) return null;
        Bitmap? bitmap = null;
        try
        {
            if (entry.Kind == SavedMediaKind.Video)
                bitmap = await ReadPosterAsync(entry, preview.Poster, fit, token);
            else
                (bitmap, _) = await GalleryImageDecoder.DecodeAsync(entry, fit, token);
            token.ThrowIfCancellationRequested();
            if (bitmap != null && canPublish != null && !await canPublish())
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
            Bitmap? accepted = bitmap;
            bitmap = null;
            return accepted;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or OperationCanceledException)
        {
            return null;
        }
        finally { bitmap?.Dispose(); }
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

    internal static string LocationText(MediaConflictRow row) =>
        $"{row.Resource.Source} /{row.Resource.Board}/ {row.Resource.Thread}";

    internal static string RowSummary(MediaConflictRow row) =>
        $"{LocationText(row)} · {StatusLabel(row.Status)} · {Texts.T("transfer.conflicts.compare.active")} {SizeText.Format(row.ActiveBytes)} · {Texts.T("transfer.conflicts.compare.candidate")} {SizeText.Format(row.CandidateBytes)}";

    /// <summary>The accessible name of a decision button: the action label, followed by the selected conflict's place.</summary>
    internal static string SelectedActionName(string action, MediaConflictRow? row) =>
        row == null ? action : action + ", " + LocationText(row);

    private static string StatusLabel(MediaConflictUserStatus status) => Texts.T(status switch
    {
        MediaConflictUserStatus.Kept => "transfer.conflicts.status.kept",
        MediaConflictUserStatus.Discarded => "transfer.conflicts.status.discarded",
        MediaConflictUserStatus.Promoted => "transfer.conflicts.status.promoted",
        _ => "transfer.conflicts.status.open"
    });
}
