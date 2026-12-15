using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

// Pure request coordination, no UI or search predicate. Each completed page replaces count+rows
// together. Edits, cancellation, supersession and close invalidate both results and selection.
#pragma warning disable CA1001 // Each pending request disposes its source; CloseAsync cancels and joins the pending requests.
internal sealed class FilenameSearchSession
#pragma warning restore CA1001
{
    internal const int PageSize = 100;
    internal sealed record View(string Text, bool Busy, string StatusKey, int Offset,
        long Total, ImmutableArray<ArchiveFilenameHit> Rows, bool Closed, int PageSize = FilenameSearchSession.PageSize)
    {
        internal bool CanPrevious => !Busy && StatusKey == "filename.search.ready" && Offset > 0;
        internal bool CanNext => !Busy && StatusKey == "filename.search.ready" &&
            Rows.Length > 0 && Offset <= int.MaxValue - PageSize && (long)Offset + Rows.Length < Total;
    }
    private readonly object _gate = new();
    private readonly Func<ArchiveFilenameSearch, int, int, CancellationToken, Task<ArchiveFilenamePage>> _search;
    private readonly HashSet<Task> _pending = new();
    private readonly int _pageSize;
    internal int EffectivePageSize => _pageSize;
    private CancellationTokenSource? _request;
    private long _generation;
    private View _view = new("", false, "filename.search.idle", 0, 0, ImmutableArray<ArchiveFilenameHit>.Empty, false);
    internal View Current { get { lock (_gate) return _view; } }
    internal event Action? Changed;

    internal FilenameSearchSession(Func<CancellationToken, Task<ArchiveReader>> readerFactory, int pageSize = PageSize)
        : this(async (query, offset, limit, token) =>
        {
            // Factory transfers ownership of a NEW passive reader per request to this operation.
            await using ArchiveReader reader = await readerFactory(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await reader.SearchFilenamesAsync(query, offset, limit, token).ConfigureAwait(false);
        }, pageSize)
    { ArgumentNullException.ThrowIfNull(readerFactory); }

    // Synthetic pure seam. Production constructor above is the only catalog operation.
    internal FilenameSearchSession(Func<ArchiveFilenameSearch, int, int, CancellationToken, Task<ArchiveFilenamePage>> search,
        int pageSize = PageSize)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _pageSize = Math.Clamp(pageSize, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
        _view = Empty("", "filename.search.idle"); // carry the effective page size into the initial view
    }

    internal void Edit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        CancellationTokenSource? old;
        lock (_gate)
        {
            if (_view.Closed || _view.Text == text) return;
            old = Invalidate();
            _view = Empty(text, "filename.search.idle");
        }
        Cancel(old); Changed?.Invoke();
    }
    private View Empty(string text, string status, bool closed = false) =>
        new(text, false, status, 0, 0, ImmutableArray<ArchiveFilenameHit>.Empty, closed, _pageSize);
    private CancellationTokenSource? Invalidate()
    { _generation++; var old = _request; _request = null; return old; }
    private static void Cancel(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { } // finishing request already released its own source
    }
    internal Task SearchAsync() => Start(0, pageMove: false);
    internal Task PreviousAsync() => Start(-_pageSize, pageMove: true);
    internal Task NextAsync() => Start(_pageSize, pageMove: true);
    private Task Start(int offsetOrDelta, bool pageMove)
    {
        CancellationTokenSource? old;
        CancellationTokenSource? request = null;
        ArchiveFilenameSearch? query = null;
        long generation = 0;
        int offset = 0;
        Task task = Task.CompletedTask;
        lock (_gate)
        {
            if (_view.Closed) return Task.CompletedTask;
            if (pageMove && (offsetOrDelta < 0 ? !_view.CanPrevious : !_view.CanNext)) return Task.CompletedTask;
            offset = pageMove ? Math.Max(0, _view.Offset + offsetOrDelta) : 0;
            old = Invalidate();
            try { query = new ArchiveFilenameSearch(_view.Text); }
            catch (ArgumentException) { _view = Empty(_view.Text, "filename.search.invalid"); }
            if (query != null)
            {
                request = _request = new CancellationTokenSource();
                generation = _generation;
                _view = Empty(_view.Text, "filename.search.reading") with { Busy = true, Offset = offset };
                var capturedQuery = query;
                var capturedRequest = request;
                var token = request.Token;
                // Register before releasing the gate: Close cannot miss a starting operation.
                task = Task.Run(() => RunAsync(capturedQuery, offset, generation, capturedRequest, token));
                _pending.Add(task);
            }
        }
        Cancel(old); Changed?.Invoke();
        _ = task.ContinueWith(done => { lock (_gate) _pending.Remove(done); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
    private async Task RunAsync(ArchiveFilenameSearch query, int offset, long generation,
        CancellationTokenSource request, CancellationToken token)
    {
        ArchiveFilenamePage? page = null;
        string status = "filename.search.ready";
        try
        {
            token.ThrowIfCancellationRequested();
            page = await _search(query, offset, _pageSize, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Defensive bounds for the synthetic seam too. Do not recompute count or matching.
            if (page.Offset != offset || page.TotalCount < 0 || page.Items.Count > _pageSize)
                throw new InvalidOperationException();
        }
        catch (OperationCanceledException) { status = "filename.search.canceled"; }
        catch (Exception) { status = "filename.search.failed"; } // no provider/path/exception details
        bool publish = false;
        lock (_gate)
        {
            if (!_view.Closed && generation == _generation && ReferenceEquals(_request, request) && !token.IsCancellationRequested)
            {
                _request = null;
                _view = status == "filename.search.ready" && page != null
                    ? new(query.Text, false, status, page.Offset, page.TotalCount, page.Items.ToImmutableArray(), false, _pageSize)
                    : Empty(query.Text, status);
                publish = true;
            }
        }
        request.Dispose();
        if (publish) Changed?.Invoke();
    }
    internal void CancelSearch()
    {
        CancellationTokenSource? old;
        lock (_gate)
        {
            if (_view.Closed) return;
            old = Invalidate(); _view = Empty(_view.Text, "filename.search.canceled");
        }
        Cancel(old); Changed?.Invoke();
    }
    internal bool CanReturn(ArchiveFilenameHit? hit)
    {
        lock (_gate) return hit != null && !_view.Closed && !_view.Busy &&
            _view.StatusKey == "filename.search.ready" && _view.Rows.Any(row => ReferenceEquals(row, hit));
    }
    internal Task CloseAsync()
    {
        CancellationTokenSource? old;
        Task[] pending;
        lock (_gate)
        {
            old = Invalidate(); _view = Empty(_view.Text, "filename.search.canceled", closed: true);
            pending = _pending.ToArray();
        }
        Cancel(old); return Task.WhenAll(pending);
    }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The window owns preview resources and releases them in TerminateAsync on close or owner invalidation.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
    Justification = "TerminateAsync disposes the preview lifetime and stage on every close path.")]
internal sealed class FilenameSearchDialog : Window
{
    private readonly CancellationTokenSource _previewLifetime = new();
    private readonly LatestWinsLoad _previewLoads;
    private readonly Func<ImmutableArray<ArchiveFilenameHit>, CancellationToken, Task<GalleryEntry?[]>>? _readPreviews;
    private readonly Func<ArchiveFilenameHit, CancellationToken, Task<string?>>? _readThreadTitle;
    private Task _previewTask = Task.CompletedTask;
    private ImmutableArray<ArchiveFilenameHit> _renderedHits;
    private InspectorDialogMediaItem[] _rows = [];
    private readonly DialogMediaStage _stage;
    private readonly DialogMediaDetails _details = new("FilenameSearchDetails");
    private readonly FilenameSearchSession _session;
    private readonly TextBox _query = new() { Name = "FilenameSearchQuery" };
    private readonly TextBlock _label = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _scope = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Name = "FilenameSearchStatus", TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("FilenameSearchEmpty", "");
    private readonly InspectorMediaGrid _results = new() { Name = "FilenameSearchResults" };
    private readonly Button _search = new() { Name = "FilenameSearchSubmit" };
    private readonly Button _cancel = new() { Name = "FilenameSearchCancel" };
    private readonly Button _previous = new() { Name = "FilenameSearchPrevious" };
    private readonly Button _next = new() { Name = "FilenameSearchNext" };
    private readonly Button _select = new() { Name = "FilenameSearchSelect" };
    private readonly Button _close = new() { Name = "FilenameSearchClose" };
    private bool _terminated;
    internal FilenameSearchSession Session => _session;
    internal DialogMediaStage Stage => _stage;
    // Await ShowDialog<ArchiveFilenameHit?>(owner). Explicit selection returns the SAME metadata hit.
    private readonly bool _searchOnOpen;
    // initialQuery: the draft of the scoped search field (AP2). A non-empty draft is searched once when the
    // dialog opens, exactly as if Search had been chosen; the dialog's own field stays editable.
    internal FilenameSearchDialog(Func<CancellationToken, Task<ArchiveReader>> readerFactory, string? initialQuery = null,
        int pageSize = FilenameSearchSession.PageSize,
        Func<ImmutableArray<ArchiveFilenameHit>, CancellationToken, Task<GalleryEntry?[]>>? readPreviews = null,
        Func<GalleryEntry, bool>? allowsPreview = null, ThumbnailDecodeGate? gate = null, GalleryFitPreferences? fit = null,
        ReaderInlineVideoController? video = null,
        Func<ArchiveFilenameHit, CancellationToken, Task<string?>>? readThreadTitle = null)
    {
        _readPreviews = readPreviews;
        _readThreadTitle = readThreadTitle;
        _previewLoads = new(_previewLifetime.Token);
        gate ??= new(ThumbnailDecodeGate.ArchiveSlots);
        _results.ConfigureDialogItems(gate, list: true);
        _results.SetDecodePaused(false);
        _results.PreviewAllowed = allowsPreview;
        _stage = new("FilenameSearchStage", _results, gate, fit ?? new(), "archive", video);
        _session = new(readerFactory, pageSize);
        if (!string.IsNullOrEmpty(initialQuery))
        {
            _query.Text = initialQuery;
            _session.Edit(initialQuery);
            _searchOnOpen = true;
        }
        Name = "FilenameSearchDialog";
        // Modals plan MD2: a modal list dialog on the list step (fitted to the screen); the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        // The draft, its actions in one compact row; results fill the body (the list keeps its own virtualized scrolling);
        // the request status stands at the left of the footer (rule 2.1), paging leading, Select primary and Close on the right.
        _label.Classes.Add("workspace-field-label"); _scope.Classes.Add("workspace-meta");
        _status.Classes.Add("workspace-meta"); _status.Classes.Add("tnum");
        AutomationProperties.SetLabeledBy(_query, _label);
        var tools = new EqualWidthWrapPanel { FillLine = false, Children = { _search, _cancel } };
        var inputRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _query, tools } };
        Grid.SetColumn(tools, 1);
        var header = new StackPanel { Spacing = WorkspaceMetrics.Space4 };
        header.Children.Add(_label); header.Children.Add(inputRow);
        _select.Classes.Add("primary");
        // The result line keeps the full width above the buttons; between the pager and Close it wrapped into three short lines.
        var pages = new EqualWidthWrapPanel { FillLine = false, Children = { _previous, _next } };
        var footer = DialogFooter.Build(_select, [_close], status: _status, statusAbove: true,
            leading: [pages], order: DialogButtonOrder.PrimaryRight);
        var list = new Grid { RowDefinitions = new("0,*,Auto,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        var results = new Grid { Children = { _results, _empty } };
        Grid.SetRow(results, 1);
        Grid.SetRow(_details, 2);
        Grid.SetRow(_scope, 3);
        _empty.MaxWidth = double.PositiveInfinity;
        _empty.HorizontalAlignment = HorizontalAlignment.Stretch;
        list.Children.Add(results);
        list.Children.Add(_details);
        list.Children.Add(_scope);
        _stage.HostAbove(list, 0, stageWeight: 2);
        var frame = DialogFrame.Build(header, DialogFrame.Body(list), footer, fillBody: true);
        // The caption bar sits outside the frame; the window keeps cycling Tab through both.
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Continue);
        DialogWindow.Frame(this, frame, modal: true, captionName: "FilenameSearchChrome");
        _query.PropertyChanged += OnQueryChanged;
        _query.AddHandler(KeyDownEvent, OnQueryKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _search.Click += OnSearch; _cancel.Click += OnCancel;
        _previous.Click += OnPrevious; _next.Click += OnNext; _select.Click += OnSelect; _close.Click += OnClose;
        // I1b: the tools carry a catalog icon before their text (the primary Close stays text).
        MeowChan.Desktop.Controls.IconButtons.WithText(_search, "search"); MeowChan.Desktop.Controls.IconButtons.WithText(_cancel, "x"); MeowChan.Desktop.Controls.IconButtons.WithText(_previous, "chevron-left"); MeowChan.Desktop.Controls.IconButtons.WithText(_next, "chevron-right"); MeowChan.Desktop.Controls.IconButtons.WithText(_select, "corner-up-right");
        _results.SelectionChanged += OnSelection;
        _results.DialogActivate = () => OnSelect(_select, new Avalonia.Interactivity.RoutedEventArgs());
        Opened += OnOpened; Closed += OnClosed;
        DialogEscape.Attach(this, _stage.Dismiss);
        _session.Changed += OnChanged; Texts.Changed += OnLanguageChanged;
        Refresh();
    }
    private void OnOpened(object? sender, EventArgs e)
    {
        _query.Focus();
        if (_searchOnOpen) _ = _session.SearchAsync();
    }
    private void OnQueryChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // TextChanged may be deferred. Revoke old rows/selection and cancel the current
        // request at the Text mutation, before another action can return a stale hit.
        if (e.Property != TextBox.TextProperty) return;
        _session.Edit(_query.Text ?? "");
        Refresh();
    }
    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);
    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private ArchiveFilenameHit? SelectedHit => (_results.SelectedItem as InspectorDialogMediaItem)?.Value as ArchiveFilenameHit;

    private void OnSelection(object? sender, SelectionChangedEventArgs e) => PresentSelection();

    private void PresentSelection()
    {
        ArchiveFilenameHit? hit = SelectedHit;
        _select.IsEnabled = _session.CanReturn(hit);
        _details.Present(hit == null ? null : DescribeHit(hit, (key, args) => FilenameSearchCatalog.T(key, args)), hit?.OriginalName);
    }
    private async void OnSearch(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await _session.SearchAsync();
    private void OnCancel(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _session.CancelSearch();
    private async void OnPrevious(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await _session.PreviousAsync();
    private async void OnNext(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await _session.NextAsync();
    private void OnSelect(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var hit = SelectedHit;
        if (_session.CanReturn(hit)) Close(hit);
    }
    private void OnClose(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
    private async void OnQueryKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        { e.Handled = true; await _session.SearchAsync(); }
    }
    internal static string DescribeHit(ArchiveFilenameHit hit, Func<string, object?[], string> text) =>
        text("filename.search.row", new object?[] { hit.OriginalName, hit.Thread.Source, hit.Thread.Board,
            hit.Thread.Thread, hit.Post, MediaVariantText.Label(hit.Variant, text), hit.Position,
            hit.AttachmentRevisionKey ?? text("filename.search.unknown", Array.Empty<object?>()), hit.CatalogThreadRevision,
            text(hit.PostIsDeleted ? "filename.search.deleted" : "filename.search.notDeleted", Array.Empty<object?>()),
            text(hit.AttachmentIsDeleted ? "filename.search.deleted" : "filename.search.notDeleted", Array.Empty<object?>()) });
    private void Refresh()
    {
        if (_terminated) return;
        var view = _session.Current;
        Title = FilenameSearchCatalog.T("filename.search.title");
        _label.Text = FilenameSearchCatalog.T("filename.search.query");
        _scope.Text = FilenameSearchCatalog.T("filename.search.scope");
        string placeholder = Texts.T("search.scope.filename.placeholder");
        if (_query.PlaceholderText != placeholder) _query.PlaceholderText = placeholder;
        AutomationProperties.SetName(_query, _label.Text);
        AutomationProperties.SetName(_results, FilenameSearchCatalog.T("filename.search.results"));
        void Label(Button button, string key)
        { button.Content = FilenameSearchCatalog.T("filename.search." + key); AutomationProperties.SetName(button, (string)button.Content); }
        Label(_search, "search"); Label(_cancel, "cancel"); Label(_previous, "previous"); Label(_next, "next"); Label(_select, "select");
        _close.Content = Texts.T("action.close"); AutomationProperties.SetName(_close, (string)_close.Content);
        _cancel.IsEnabled = view.Busy; _previous.IsEnabled = view.CanPrevious; _next.IsEnabled = view.CanNext;
        _status.Text = view.StatusKey == "filename.search.ready"
            ? FilenameSearchCatalog.T(view.StatusKey, view.Total, view.Rows.Length, view.Offset) : FilenameSearchCatalog.T(view.StatusKey);
        bool newPage = _renderedHits != view.Rows;
        if (newPage || _rows.Length > 0 && _renderedLanguage != Texts.Language)
        {
            bool detailsExpanded = _details.IsExpanded;
            ArchiveFilenameHit? selected = SelectedHit;
            InspectorDialogMediaItem[] previous = _rows;
            _rows = view.Rows.Select((hit, index) => new InspectorDialogMediaItem(hit, hit.OriginalName, HitLocation(hit))
            {
                Preview = newPage ? null : previous[index].Preview,
                ReadThreadCaption = _readThreadTitle == null ? null : async token =>
                    await _readThreadTitle(hit, token) is { } title ? HitLocation(hit, title) : null
            }).ToArray();
            _renderedHits = view.Rows;
            _renderedLanguage = Texts.Language;
            _results.SetDialogItems(_rows, Array.FindIndex(_rows, row => ReferenceEquals(row.Value, selected)));
            if (newPage) RefreshPreviewRules();
            else if (selected != null && detailsExpanded) _details.IsExpanded = true;
        }
        PresentSelection();
        _stage.Localize();
        bool none = view.StatusKey == "filename.search.ready" && view.Rows.Length == 0;
        _empty.IsVisible = none; _results.IsVisible = !none;
        if (none) _empty.Show(_status.Text ?? "");
    }
    private string? _renderedLanguage;

    internal static string HitLocation(ArchiveFilenameHit hit, string? title = null) =>
        FilenameSearchCatalog.T("filename.search.location", hit.Thread.Source, hit.Thread.Board,
            string.IsNullOrWhiteSpace(title) ? hit.Thread.Thread : title, hit.Post);

    internal void RefreshPreviewRules()
    {
        if (_terminated || _readPreviews == null) return;
        _results.RefreshDialogTitles();
        foreach (InspectorDialogMediaItem row in _rows) row.Preview = null;
        _results.RefreshDialogPreviews();
        _stage.Refresh();
        var rows = _renderedHits;
        _previewTask = LoadPreviewsAsync(rows);
    }

    private async Task LoadPreviewsAsync(ImmutableArray<ArchiveFilenameHit> hits)
    {
        try
        {
            GalleryEntry?[]? previews = await _previewLoads.RunAsync(token => hits.IsDefaultOrEmpty
                ? Task.FromResult(Array.Empty<GalleryEntry?>()) : _readPreviews!(hits, token));
            if (previews == null || _terminated || hits != _renderedHits) return;
            for (int i = 0; i < previews.Length; i++) _rows[i].Preview = previews[i];
            _results.RefreshDialogPreviews();
            _stage.Refresh();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Serilog.Log.Debug("Could not read filename search previews ({FailureType}).", error.GetType().Name);
        }
    }

    private void OnClosed(object? sender, EventArgs e) => _ = TerminateAsync();
    internal async Task TerminateAsync()
    {
        if (!_terminated)
        {
            _terminated = true;
            _previewLifetime.Cancel();
            _previewLifetime.Dispose();
            _results.SetDecodePaused(true);
            _stage.Dispose();
            _session.Changed -= OnChanged; Texts.Changed -= OnLanguageChanged;
            _query.PropertyChanged -= OnQueryChanged; _query.RemoveHandler(KeyDownEvent, OnQueryKey);
            _search.Click -= OnSearch; _cancel.Click -= OnCancel; _previous.Click -= OnPrevious; _next.Click -= OnNext;
            _select.Click -= OnSelect; _close.Click -= OnClose; _results.SelectionChanged -= OnSelection;
            Opened -= OnOpened; Closed -= OnClosed;
        }
        await Task.WhenAll(_session.CloseAsync(), _previewTask);
    }
}
