using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;

namespace MeowChan;

// Captured metadata only. Never opens MediaAssetSnapshot.Directory or asset paths.
// Production constructs this with one immutable snapshot and the existing hash query.
internal sealed class MediaHashSearchOperation
{
    internal const int PageSize = 100;
    internal enum Status { Ready, Invalid, Searching, Available, NoMeasurements, Missing, Corrupt, Failed, Canceled, Closed }
    internal sealed record View(long Request, Status Status, string? Generation, int Offset,
        int Count, ImmutableArray<MediaAssetReference> Page);
    internal sealed record WorkResult(MediaSnapshotHashSearchResult Result, bool HasMeasurements);
    private readonly object _gate = new();
    private readonly MediaAssetSnapshot _snapshot;
    private readonly CancellationToken _parent;
    private readonly CancellationTokenRegistration _parentRegistration;
    private readonly Func<MediaSnapshotHashQuery, CancellationToken, Task<WorkResult>> _execute;
    private readonly List<Task> _runs = new();
    private readonly int _pageSize;
    internal int EffectivePageSize => _pageSize;
    private CancellationTokenSource? _requestCancellation;
    private MediaSnapshotHashSearchResult? _result;
    private long _request;
    private bool _closed;
    private Task? _termination;
    private View _view;
    internal event Action? Changed;
    internal View Current { get { lock (_gate) return _view; } }

    internal MediaHashSearchOperation(MediaAssetSnapshot snapshot, CancellationToken parent = default,
        Func<MediaSnapshotHashQuery, CancellationToken, Task<WorkResult>>? executeForTests = null, int pageSize = PageSize)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        _parent = parent;
        _execute = executeForTests ?? ExecuteAsync;
        _pageSize = Math.Clamp(pageSize, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
        _view = Empty(Status.Ready);
        _parentRegistration = parent.Register(OnParentCanceled);
    }
    private void OnParentCanceled()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_closed) return;
            ++_request;
            cancellation = _requestCancellation;
            _requestCancellation = null;
            _result = null;
            _view = Empty(Status.Canceled);
            Changed?.Invoke();
        }
        Cancel(cancellation);
    }
    private View Empty(Status status) => new(_request, status, _snapshot.Generation, 0, 0,
        ImmutableArray<MediaAssetReference>.Empty);

    internal static bool IsExactSha256(string? value)
    {
        if (value == null || value.Length != 64) return false;
        foreach (char c in value)
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return false;
        return true;
    }
    private Task<WorkResult> ExecuteAsync(MediaSnapshotHashQuery query, CancellationToken token) => Task.Run(() =>
    {
        MediaSnapshotHashSearchResult result = query.Search(token);
        bool measured = false;
        if (result.Status == MediaSnapshotHashSearchStatus.Available)
        {
            // Distinguish absent metadata measurements from a measured inventory with no match.
            for (int offset = 0; offset < _snapshot.Count && !measured;)
            {
                token.ThrowIfCancellationRequested();
                foreach (var reference in _snapshot.GetPage(offset, _pageSize))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsExactSha256(reference.Sha256)) { measured = true; break; }
                }
                offset += Math.Min(_pageSize, _snapshot.Count - offset);
            }
        }
        token.ThrowIfCancellationRequested();
        return new WorkResult(result, measured);
    }, token);

    // Invalidation is not a search. Editing the input immediately revokes old selection authority.
    internal void Invalidate()
    {
        CancellationTokenSource? cancel;
        lock (_gate)
        {
            if (_closed) return;
            _request++;
            cancel = _requestCancellation;
            _requestCancellation = null;
            _result = null;
            _view = Empty(_parent.IsCancellationRequested ? Status.Canceled : Status.Ready);
            Changed?.Invoke(); // UI subscriber only posts a refresh; never waits for the UI thread.
        }
        Cancel(cancel);
    }
    internal Task SearchAsync(string? input)
    {
        CancellationTokenSource? old;
        Task run;
        lock (_gate)
        {
            if (_closed) return Task.CompletedTask;
            old = _requestCancellation;
            _requestCancellation = null;
            long request = ++_request;
            _result = null;
            if (_parent.IsCancellationRequested)
            {
                _view = Empty(Status.Canceled);
                run = Task.CompletedTask;
            }
            else if (!IsExactSha256(input))
            {
                _view = Empty(Status.Invalid);
                run = Task.CompletedTask;
            }
            else
            {
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_parent);
                _requestCancellation = cancellation;
                _view = Empty(Status.Searching);
                var query = MediaSnapshotHashSearch.CreateQuery(_snapshot, input!);
                run = RunAsync(query, request, cancellation);
                _runs.RemoveAll(task => task.IsCompleted);
                _runs.Add(run);
            }
            Changed?.Invoke();
        }
        Cancel(old);
        return run;
    }
    private async Task RunAsync(MediaSnapshotHashQuery query, long request, CancellationTokenSource cancellation)
    {
        try
        {
            WorkResult work = await _execute(query, cancellation.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (!Accept(request, cancellation)) return;
                _result = work.Result;
                Status status = work.Result.Status switch
                {
                    MediaSnapshotHashSearchStatus.MissingManifest => Status.Missing,
                    MediaSnapshotHashSearchStatus.CorruptManifest => Status.Corrupt,
                    _ => work.HasMeasurements ? Status.Available : Status.NoMeasurements
                };
                if (status == Status.Available)
                    _view = new(request, status, work.Result.Generation, 0, work.Result.Count,
                        ImmutableArray.CreateRange(work.Result.GetPage(0, _pageSize)));
                else _view = Empty(status);
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { FinishFailure(request, Status.Canceled); }
        catch (Exception) { FinishFailure(request, Status.Failed); } // No raw exception/path/URL diagnostics.
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_requestCancellation, cancellation)) _requestCancellation = null;
            }
            cancellation.Dispose();
        }
    }
    private bool Accept(long request, CancellationTokenSource cancellation) =>
        !_closed && request == _request && !_parent.IsCancellationRequested && !cancellation.IsCancellationRequested;
    private void FinishFailure(long request, Status status)
    {
        lock (_gate)
        {
            if (_closed || request != _request) return;
            _result = null;
            _view = Empty(status);
            Changed?.Invoke();
        }
    }
    internal void MovePage(int direction)
    {
        lock (_gate)
        {
            if (_closed || _parent.IsCancellationRequested || _view.Status != Status.Available || _result == null ||
                direction is not (-1 or 1)) return;
            long offset = (long)_view.Offset + direction * _pageSize;
            if (offset < 0 || offset >= _view.Count) return;
            _view = _view with { Offset = (int)offset,
                Page = ImmutableArray.CreateRange(_result.GetPage((int)offset, _pageSize)) };
            Changed?.Invoke();
        }
    }
    internal MediaAssetReference? Select(long request, int offset, int index)
    {
        lock (_gate)
        {
            if (_closed || _parent.IsCancellationRequested || request != _request || offset != _view.Offset ||
                _view.Status != Status.Available || index < 0 || index >= _view.Page.Length) return null;
            return _view.Page[index]; // Exact original reference, not an ID/URL/path reconstruction.
        }
    }
    internal Task TerminateAsync()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_termination != null) return _termination;
            _closed = true;
            ++_request;
            cancellation = _requestCancellation;
            _requestCancellation = null;
            _result = null;
            _view = Empty(Status.Closed);
            _termination = Task.WhenAll(_runs.ToArray());
        }
        _parentRegistration.Dispose();
        Cancel(cancellation);
        return _termination;
    }
    private static void Cancel(CancellationTokenSource? cancellation)
    {
        // A concurrently finishing worker owns disposal; cancellation is best effort,
        // request/generation/lifetime checks, not cancellation, revoke result authority.
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
    }
}

internal sealed class MediaHashSearchDialog : Window
{
    private readonly MediaHashSearchOperation _operation;
    private readonly TextBox _input = new() { Name = "MediaHashSearchInput", MaxLength = 256 };
    private readonly TextBlock _scope = Label("MediaHashSearchScope");
    private readonly TextBlock _inputLabel = Label("MediaHashSearchInputLabel");
    private readonly TextBlock _generation = Label("MediaHashSearchGeneration");
    private readonly TextBlock _status = Label("MediaHashSearchStatus");
    private readonly TextBlock _page = Label("MediaHashSearchPage");
    private readonly StackPanel _rows = new() { Name = "MediaHashSearchResults", Spacing = WorkspaceMetrics.Space8 };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaHashSearchEmpty", "");
    private readonly Button _search = new() { Name = "MediaHashSearchStart" };
    private readonly Button _previous = new() { Name = "MediaHashSearchPrevious" };
    private readonly Button _next = new() { Name = "MediaHashSearchNext" };
    private readonly Button _close = new() { Name = "MediaHashSearchClose" };
    private bool _closed;
    internal MediaHashSearchOperation Operation => _operation;

    private readonly bool _searchOnOpen;
    // initialHash: the draft of the scoped search field (AP2). A non-empty draft is searched once when the
    // dialog opens, through the same validation as the Search button.
    internal MediaHashSearchDialog(MediaAssetSnapshot snapshot, CancellationToken lifetime = default, string? initialHash = null,
        int pageSize = MediaHashSearchOperation.PageSize)
    {
        _operation = new(snapshot, lifetime, pageSize: pageSize);
        if (!string.IsNullOrEmpty(initialHash)) { _input.Text = initialHash; _searchOnOpen = true; }
        Name = "MediaHashSearchDialog";
        // Modals plan MD2: a modal list dialog on the list step; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        // Draft and Search in one row under the label; scope, generation and page range are quiet meta lines above the result rows, which
        // scroll in the body. The request status stands at the left of the footer (rule 2.1), paging leading, Close on the right.
        foreach (TextBlock meta in new[] { _scope, _generation, _page, _status }) { meta.Classes.Add("workspace-meta"); meta.Classes.Add("tnum"); }
        _inputLabel.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(_input, _inputLabel);
        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        Grid.SetColumn(_search, 1);
        _search.VerticalAlignment = VerticalAlignment.Center;
        inputRow.Children.Add(_input); inputRow.Children.Add(_search);
        var header = new StackPanel { Spacing = WorkspaceMetrics.Space4 };
        header.Children.Add(_inputLabel); header.Children.Add(inputRow);
        _search.Classes.Add("primary");
        var body = new StackPanel { Spacing = WorkspaceMetrics.Space8 };
        body.Children.Add(_scope); body.Children.Add(_generation);
        body.Children.Add(_page); body.Children.Add(_rows); body.Children.Add(_empty);
        var buttons = DialogFooter.Build(_search, new Control[] { _close }, status: _status, leading: new Control[] { _previous, _next });
        var frame = DialogFrame.Build(header, DialogFrame.Body(body), buttons);
        // The caption bar sits outside the frame; the window keeps cycling Tab through both.
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Continue);
        DialogWindow.Frame(this, frame, modal: true, captionName: "MediaHashSearchChrome");
        _search.Click += OnSearch; _previous.Click += OnPrevious; _next.Click += OnNext; _close.Click += OnClose;
        // I1b: the tools carry a catalog icon before their text (the primary Close stays text).
        MeowChan.Desktop.Controls.IconButtons.WithText(_search, "search"); MeowChan.Desktop.Controls.IconButtons.WithText(_previous, "chevron-left"); MeowChan.Desktop.Controls.IconButtons.WithText(_next, "chevron-right");
        _input.PropertyChanged += OnInputChanged;
        _operation.Changed += OnOperationChanged;
        Opened += OnOpened; Closed += OnClosed; KeyDown += OnKeyDown;
        DialogEscape.Attach(this);
        Texts.Changed += OnTextsChanged;
        Refresh();
    }
    private static TextBlock Label(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };
    // Opaque IDs are not paths/URLs. Unsafe display values are omitted, never shortened
    // into a different identity; the exact underlying reference still stays intact.
    internal static string DisplayToken(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128) return MediaHashSearchCatalog.T("mediahash.omitted");
        foreach (char c in value)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
                return MediaHashSearchCatalog.T("mediahash.omitted");
        return value;
    }
    internal static string RowLabel(MediaAssetReference asset) => MediaHashSearchCatalog.T("mediahash.row",
        DisplayToken(asset.AssetId), DisplayToken(asset.MediaIdentifier), DisplayToken(asset.Variant),
        MediaHashSearchCatalog.T(asset.IsCurrent ? "mediahash.yes" : "mediahash.no"));
    private void OnOpened(object? sender, EventArgs e)
    {
        if (_closed) return;
        _input.Focus();
        if (_searchOnOpen && _search.IsEnabled) _ = _operation.SearchAsync(_input.Text);
    }
    private void OnOperationChanged() => Dispatcher.UIThread.Post(Refresh);
    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private void Refresh()
    {
        if (_closed) return;
        var view = _operation.Current;
        Title = MediaHashSearchCatalog.T("mediahash.title");
        _scope.Text = MediaHashSearchCatalog.T("mediahash.scope");
        _inputLabel.Text = MediaHashSearchCatalog.T("mediahash.input");
        string placeholder = Texts.T("search.scope.hash.placeholder");
        if (_input.PlaceholderText != placeholder) _input.PlaceholderText = placeholder;
        AutomationProperties.SetName(_input, _inputLabel.Text);
        _generation.Text = MediaHashSearchCatalog.T("mediahash.generation", view.Generation == null
            ? MediaHashSearchCatalog.T("mediahash.unavailable") : DisplayToken(view.Generation));
        void ButtonText(Button button, string key)
        { button.Content = MediaHashSearchCatalog.T(key); AutomationProperties.SetName(button, (string)button.Content!); }
        ButtonText(_search, "mediahash.search"); ButtonText(_previous, "mediahash.previous");
        ButtonText(_next, "mediahash.next");
        _close.Content = Texts.T("action.close"); AutomationProperties.SetName(_close, (string)_close.Content);
        _search.IsEnabled = view.Status is not (MediaHashSearchOperation.Status.Searching or MediaHashSearchOperation.Status.Closed);
        string key = view.Status switch
        {
            MediaHashSearchOperation.Status.Invalid => "invalid",
            MediaHashSearchOperation.Status.Searching => "searching",
            MediaHashSearchOperation.Status.Missing => "missing",
            MediaHashSearchOperation.Status.Corrupt => "corrupt",
            MediaHashSearchOperation.Status.NoMeasurements => "noMeasurements",
            MediaHashSearchOperation.Status.Failed => "failed",
            MediaHashSearchOperation.Status.Canceled => "canceled",
            MediaHashSearchOperation.Status.Available => view.Count == 0 ? "noMatches" : "matches",
            _ => "ready"
        };
        _status.Text = MediaHashSearchCatalog.T("mediahash." + key, view.Count);
        _page.Text = view.Page.Length == 0 ? "" : MediaHashSearchCatalog.T("mediahash.page",
            view.Offset + 1, view.Offset + view.Page.Length, view.Count);
        _previous.IsEnabled = view.Status == MediaHashSearchOperation.Status.Available && view.Offset > 0;
        _next.IsEnabled = view.Status == MediaHashSearchOperation.Status.Available && (long)view.Offset + _operation.EffectivePageSize < view.Count;
        _rows.Children.Clear();
        for (int index = 0; index < view.Page.Length; index++)
        {
            int capturedIndex = index;
            // A result row reads like a list row: its text starts at the left edge, not centred in a full-width button (polish 05.12.).
            var button = new Button { Content = new TextBlock { Text = RowLabel(view.Page[index]), TextWrapping = TextWrapping.Wrap },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, RowLabel(view.Page[index]));
            button.Click += (_, _) =>
            {
                if (_closed) return;
                MediaAssetReference? selected = _operation.Select(view.Request, view.Offset, capturedIndex);
                if (selected != null) Close(selected); // Root explicitly navigates later; never here.
            };
            _rows.Children.Add(button);
        }
        bool none = view.Status == MediaHashSearchOperation.Status.Available && view.Count == 0;
        _empty.IsVisible = none;
        if (none) _empty.Show(_status.Text ?? "");
    }
    private async void OnSearch(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await _operation.SearchAsync(_input.Text);
    private void OnInputChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // TextChanged can be deferred by the framework; revoke old row authority at
        // the Text property change itself, before any queued click/refresh.
        if (!_closed && e.Property == TextBox.TextProperty) { _operation.Invalidate(); Refresh(); }
    }
    private void OnPrevious(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { _operation.MovePage(-1); Refresh(); }
    private void OnNext(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { _operation.MovePage(1); Refresh(); }
    private void OnClose(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Escape is the dialog policy (DialogEscape). Enter in the hash box is the keyboard form of the explicit search button.
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, _input) && _search.IsEnabled)
        { e.Handled = true; OnSearch(sender, new Avalonia.Interactivity.RoutedEventArgs()); }
    }
    private void OnClosed(object? sender, EventArgs e) => _ = TerminateAsync();
    internal Task TerminateAsync()
    {
        if (!_closed)
        {
            _closed = true;
            Texts.Changed -= OnTextsChanged; _operation.Changed -= OnOperationChanged;
            _input.PropertyChanged -= OnInputChanged;
            _search.Click -= OnSearch; _previous.Click -= OnPrevious; _next.Click -= OnNext; _close.Click -= OnClose;
            Opened -= OnOpened; Closed -= OnClosed; KeyDown -= OnKeyDown;
        }
        return _operation.TerminateAsync();
    }
}
