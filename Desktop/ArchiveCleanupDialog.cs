using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Archive inventory and review of files to move to the media trash.</summary>
internal sealed partial class ArchiveCleanupDialog : Window
{
    private readonly Func<IReadOnlyCollection<ResourceId>, CancellationToken, Task<ArchiveCleanupPreview>> _preview;
    private readonly Func<IReadOnlyCollection<ResourceId>> _openThreads;
    private readonly Action<string>? _openFolder;
    private readonly CancellationTokenSource _lifetime;
    private readonly ArchiveCleanupSelection _selection = new();
    private readonly TextBlock _scope = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _selectionSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _selectionTotals = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _selectionBar = new() { ItemSpacing = 8, LineSpacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _errorReason = new() { Classes = { "workspace-error" }, IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly MeowChan.Desktop.Controls.SearchBox _search = new();
    private readonly ComboBox _filter = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center
    };
    private readonly ListBox _list = new();
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("ArchiveCleanupEmpty", string.Empty, sentenceName: "ArchiveCleanupEmptyText");
    private readonly Button _resetFilters = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly IDataTemplate _inventoryRowTemplate;
    private readonly IDataTemplate _inspectionRowTemplate;
    private readonly StackPanel _inventoryControls = new() { Spacing = 8 };
    private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 100 };
    private readonly Expander _detailsSection = new() { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
    private readonly TextBlock _candidatesHeading = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _selectedHeading = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _statusHost;
    private readonly Button _refresh = new(), _clear = new();
    private readonly Button _selectShown = new() { Classes = { "stretch-action" } };
    private readonly Button _inspectSelection = new();
    private readonly Button _back = new(), _cancel = new(), _close = new();
    private readonly Button _folder = new() { Classes = { "stretch-action" } };
    private CancellationTokenSource? _operation;
    private bool _busy, _closed, _closeWhenIdle, _localizing;
    private bool _inspectingSelection;
    private int _generation, _focusGeneration;

    internal bool ArchiveChanged => MoveResult?.Moved.Count > 0;
    internal bool ShowInTrashRequested { get; private set; }
    internal ArchiveCleanupTrashResult? MoveResult { get; private set; }

    internal ArchiveCleanupDialog(DesktopSessionHost host, Func<IReadOnlyCollection<ResourceId>> openThreads,
        Action<string>? openFolder = null, CancellationToken lifetime = default, Func<Task>? releaseReaders = null)
        : this((ids, token) => host.PrepareArchiveCleanupAsync(ids, token), openThreads, openFolder, lifetime)
    {
        _trashHost = host;
        _releaseReaders = releaseReaders;
        _selection.CanMoveFiles = row => _trashInventory?.Files.ContainsKey(row.Id) == true;
        Localize();
        void Changed() => Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && host.State != DesktopSessionState.Ready) InvalidatePreview();
        });
        host.StateChanged += Changed;
        Closed += (_, _) => host.StateChanged -= Changed;
    }

    // Source compatibility for existing fixtures. Only the inventory delegate is used.
    internal ArchiveCleanupDialog(
        Func<IReadOnlyCollection<ResourceId>, CancellationToken, Task<ArchiveCleanupPreview>> preview,
        Func<ArchiveCleanupPreview, IReadOnlyCollection<ResourceId>, CancellationToken, Task<ArchiveCleanupExecutionPlan>> prepare,
        Func<ArchiveCleanupExecutionPlan, CancellationToken, Task<ArchiveCleanupExecutionResult>> execute,
        Func<IReadOnlyCollection<ResourceId>> openThreads, Action<string>? openFolder = null,
        CancellationToken lifetime = default)
        : this(preview, openThreads, openFolder, lifetime)
    {
    }

    private ArchiveCleanupDialog(Func<IReadOnlyCollection<ResourceId>, CancellationToken, Task<ArchiveCleanupPreview>> preview,
        Func<IReadOnlyCollection<ResourceId>> openThreads, Action<string>? openFolder = null,
        CancellationToken lifetime = default)
    {
        _preview = preview;
        _openThreads = openThreads; _openFolder = openFolder;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        // Modals plan MD2: the list step of the dialog factory (modal, fitted to the screen); the title stands in the title bar only.
        Name = "ArchiveCleanupDialog";
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        NameScope names = new(); NameScope.SetNameScope(this, names);
        T Named<T>(T control, string suffix) where T : Control
        { string name = "ArchiveCleanup" + suffix; control.Name = name; names.Register(name, control); return control; }
        Named(_scope, "Scope"); Named(_selectionSummary, "SelectionSummary"); Named(_status, "Status"); Named(_error, "Error");
        Named(_errorReason, "ErrorReason");
        Named(_search, "Search"); Named(_filter, "Filter"); Named(_list, "List"); Named(_details, "Details");
        Named(_empty, "Empty"); Named(_resetFilters, "ResetFilters");
        Named(_refresh, "Refresh");
        Named(_selectShown, "SelectShown"); Named(_clear, "ClearSelection");
        Named(_inspectSelection, "InspectSelection");
        Named(_move, "Move"); Named(_showInTrash, "ShowInTrash"); Named(_includeProtected, "IncludeProtected");
        Named(_reviewFiles, "ReviewFiles"); Named(_moveSummary, "MoveSummary"); Named(_selectFiles, "SelectFiles"); Named(_clearFiles, "ClearFiles");
        Named(_back, "Back"); Named(_cancel, "Cancel"); Named(_close, "Close"); Named(_folder, "OpenFolder");
        _error.Classes.Add("workspace-error");
        _hint.Classes.Add("workspace-help"); _scope.Classes.Add("workspace-meta");
        _candidatesHeading.Classes.Add("section-title");
        _selectedHeading.Classes.Add("section-title");
        _selectionTotals.Classes.Add("section-title");
        MeowChan.Desktop.Controls.IconButtons.WithText(_refresh, "refresh-cw"); MeowChan.Desktop.Controls.IconButtons.WithText(_selectShown, "check-square"); MeowChan.Desktop.Controls.IconButtons.WithText(_clear, "x");
        IconButtons.WithText(_inspectSelection, "eye");
        CommandBindings.EnsureIconBeforeText(_folder, "folder", wrapLabel: true);
        IconButtons.WithText(_resetFilters, "rotate-ccw");
        _back.Classes.Add("subtle"); _close.Classes.Add("subtle");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_selectionSummary, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(_empty.Sentence!, AutomationLiveSetting.Polite);
        _search.TextChanged += (_, _) => RenderRows();
        _filter.SelectionChanged += (_, _) => { if (!_localizing) RenderRows(); };
        _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        { Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
        _list.SelectionChanged += (_, _) => UpdateDetails();
        _inventoryRowTemplate = new FuncDataTemplate<ArchiveCleanupPreviewRow>((row, _) => row == null ? new TextBlock() : BuildRow(row, editable: true));
        _inspectionRowTemplate = new FuncDataTemplate<ArchiveCleanupPreviewRow>((row, _) => row == null ? new TextBlock() : BuildRow(row, editable: false));
        _refresh.Click += async (_, _) => await RefreshAsync();
        _selectShown.Click += (_, _) =>
        {
            foreach (ArchiveCleanupPreviewRow row in VisibleRows()) _selection.SetSelected(row.Id, true);
            RenderRows(); _selectShown.Focus();
        };
        _clear.Click += (_, _) =>
        {
            _selection.Clear(); RenderRows();
            if (!_selectShown.Focus()) _search.Focus();
        };
        _resetFilters.Click += (_, _) => ResetFilters();
        _inspectSelection.Click += (_, _) => InspectSelection();
        _move.Click += async (_, _) => await MoveToTrashAsync();
        _showInTrash.Click += (_, _) => { ShowInTrashRequested = true; RequestClose(); };
        _includeProtected.IsCheckedChanged += (_, _) => ToggleProtectedFiles();
        _selectFiles.Click += (_, _) => SelectReviewFiles(select: true);
        _clearFiles.Click += (_, _) => SelectReviewFiles(select: false);
        _back.Click += (_, _) => GoBack();
        _cancel.Click += (_, _) => CancelOperation();
        _close.Click += (_, _) => RequestClose();
        _folder.Click += (_, _) =>
        {
            if (_busy || _list.SelectedItem is not ArchiveCleanupPreviewRow row) return;
            try
            {
                string directory = row.Summary.MediaDirectory;
                if (row.Media.SavedAssetCount == null)
                    directory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory)) ?? directory;
                _openFolder?.Invoke(directory);
            }
            catch (Exception error)
            {
                SetError(Texts.T("archive.cleanup.error.openFolder"),
                    UserFacingError.Report(error, "Opening an archive folder"));
            }
        };
        Named(_hint, "Hint");
        // Fixed header: task, protection rules and archive scope stay in view while the inventory scrolls.
        StackPanel header = new() { Spacing = 12 };
        header.Children.Add(_hint); header.Children.Add(_scope);
        _inventoryControls.Children.Add(_candidatesHeading);
        _inventoryControls.Children.Add(_search);
        _inventoryControls.Children.Add(_filter);
        _inventoryControls.Children.Add(_selectShown);
        StackPanel detailsContent = new() { Spacing = 8 };
        detailsContent.Children.Add(_details); detailsContent.Children.Add(_folder);
        _detailsSection.Content = detailsContent;
        StackPanel bottom = new() { Spacing = WorkspaceMetrics.Space12 };
        _selectionSummary.VerticalAlignment = VerticalAlignment.Center;
        _selectionBar.Children.Add(_inspectSelection); _selectionBar.Children.Add(_selectionSummary); _selectionBar.Children.Add(_clear);
        // The selection summary stands directly under the list it summarises, not in the footer.
        bottom.Children.Add(_selectionBar); bottom.Children.Add(_selectionTotals); bottom.Children.Add(_moveSummary); bottom.Children.Add(_detailsSection);
        _statusHost = new() { Content = _status, MaxHeight = 120, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsVisible = false };
        _status.PropertyChanged += (_, e) =>
        { if (e.Property == TextBlock.TextProperty) UpdateStatusVisibility(); };
        Border footer = DialogFooter.Build(_move, [_close, _cancel, _back, _showInTrash], _statusHost, statusAbove: true, leading: [_refresh]);
        // Inventory controls, the list (filling the free height, so it grows when maximised) and the selection summary with details.
        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space12 };
        body.Children.Add(_inventoryControls);
        _reviewControls.Children.Add(_selectedHeading);
        _fileControls.Children.Add(_includeProtected); _fileControls.Children.Add(_selectFiles); _fileControls.Children.Add(_clearFiles);
        _reviewControls.Children.Add(_fileControls);
        body.Children.Add(_reviewControls);
        body.Children.Add(_list); Grid.SetRow(_list, 1);
        body.Children.Add(_reviewFiles); Grid.SetRow(_reviewFiles, 1);
        _empty.IsVisible = false;
        body.Children.Add(_empty); Grid.SetRow(_empty, 1);
        body.Children.Add(bottom); Grid.SetRow(bottom, 2);
        _list.MinHeight = 100;
        DialogWindow.Frame(this, DialogFrame.Build(header, DialogFrame.Body(body), footer,
            DialogFrame.ErrorStrip(_error, reason: _errorReason), fillBody: true), modal: true);
        names.Complete();
        Localize();
        // Escape cancels the running operation or returns to the inventory before closing the dialog.
        DialogEscape.Attach(this, () =>
        {
            if (_busy) { CancelOperation(); return true; }
            if (!_inspectingSelection) return false;
            GoBack(); return true;
        }, close: RequestClose);
        Closing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true; CancelOperation();
        };
        Closed += (_, _) => { _closed = true; _lifetime.Cancel(); _operation?.Cancel(); Texts.Changed -= OnLanguageChanged; _lifetime.Dispose(); };
        Texts.Changed += OnLanguageChanged;
        Opened += async (_, _) => { _refresh.Focus(); await RefreshAsync(); };
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Localize); return; }
        Localize();
    }
    private void Localize()
    {
        if (_closed) return;
        Title = Texts.T(_trashHost == null ? "archive.cleanup.inventory" : "archive.cleanup.title").TrimEnd('…');
        _candidatesHeading.Text = Texts.T("archive.preview");
        _selectedHeading.Text = Texts.T("archive.cleanup.selection.heading");
        _detailsSection.Header = Texts.T("archive.cleanup.details.heading");
        _hint.Text = Texts.T(_trashHost == null ? "archive.cleanup.hint" : "archive.cleanup.trash.hint");
        _move.Content = Texts.T("media.managed.park");
        _showInTrash.Content = Texts.T("archive.cleanup.trash.show");
        _includeProtected.Content = Texts.T("archive.cleanup.trash.includeProtected");
        _selectFiles.Content = Texts.T("command.selection.select-all");
        _clearFiles.Content = Texts.T("archive.cleanup.clearSelection");
        if (ReviewingFiles) RenderReviewFiles();
        _search.PlaceholderText = Texts.T("archive.cleanup.search");
        AutomationProperties.SetName(_search, _search.PlaceholderText);
        AutomationProperties.SetName(_filter, Texts.T("archive.cleanup.filter.label"));
        AutomationProperties.SetName(_details, Texts.T("archive.cleanup.details.label"));
        int filter = Math.Max(0, _filter.SelectedIndex);
        _localizing = true;
        try
        {
            _filter.ItemsSource = new[] { Texts.T("archive.cleanup.filter.all"), Texts.T("archive.cleanup.filter.candidates"),
                Texts.T("archive.cleanup.state.protected"), Texts.T("archive.cleanup.filter.active"),
                Texts.T("archive.cleanup.filter.unknown"), Texts.T("archive.cleanup.filter.kept") };
            _filter.SelectedIndex = filter;
        }
        finally { _localizing = false; }
        _refresh.Content = Texts.T("archive.cleanup.refresh");
        _selectShown.Content = Texts.T("archive.cleanup.selectShown");
        AutomationProperties.SetName(_selectShown, (string)_selectShown.Content);
        _clear.Content = Texts.T("archive.cleanup.clearSelection");
        _inspectSelection.Content = Texts.T("archive.cleanup.selection.inspect");
        _back.Content = Texts.T("archive.cleanup.back");
        _cancel.Content = Texts.T("archive.cleanup.cancelOperation"); _close.Content = Texts.T("action.close");
        _resetFilters.Content = Texts.T("archive.resetFilters");
        AutomationProperties.SetName(_resetFilters, (string)_resetFilters.Content);
        RenderRows();
    }

    private IReadOnlyList<ArchiveCleanupPreviewRow> VisibleRows()
    {
        string query = _search.Text?.Trim() ?? string.Empty;
        return _selection.Preview?.Rows.Where(row => (_filter.SelectedIndex switch
        {
            1 => _trashHost == null ? row.Eligibility == ArchiveCleanupEligibility.Candidate
                : _trashInventory?.Files.ContainsKey(row.Id) == true,
            2 => row.Eligibility == ArchiveCleanupEligibility.Protected,
            3 => row.Eligibility == ArchiveCleanupEligibility.Active,
            4 => row.Eligibility == ArchiveCleanupEligibility.Unknown,
            5 => row.Eligibility == ArchiveCleanupEligibility.Kept,
            _ => true
        }) && (query.Length == 0 || ArchiveCleanupText.Identity(row.Id).Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Title.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray() ?? Array.Empty<ArchiveCleanupPreviewRow>();
    }

    private Control BuildRow(ArchiveCleanupPreviewRow row, bool editable)
    {
        StackPanel text = new() { Spacing = 4 };
        text.Children.Add(new TextBlock { Text = row.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        TextBlock identity = new() { Text = ArchiveCleanupText.Identity(row.Id), TextWrapping = TextWrapping.Wrap };
        identity.Classes.Add("workspace-meta"); text.Children.Add(identity);
        StackPanel state = new() { Spacing = 4 };
        state.Children.Add(new TextBlock { Text = row.Media.SavedAssetCount is int count
            ? Texts.Count("archive.cleanup.row.versions", count)
            : Texts.T("archive.cleanup.row.versionsUnknown"), TextWrapping = TextWrapping.Wrap });
        TextBlock protection = new() { Text = ArchiveCleanupText.State(row.Eligibility)
            + (row.Reasons.Count > 0 ? " · " + ArchiveCleanupText.Reasons(row) : ""), TextWrapping = TextWrapping.Wrap };
        protection.Classes.Add("workspace-meta"); state.Children.Add(protection);
        Grid content = new() { ColumnDefinitions = new ColumnDefinitions(editable ? "Auto,2*,*" : "2*,*"),
            ColumnSpacing = 12, Margin = new Thickness(0, 8) };
        if (editable)
        {
            CheckBox choice = new() { Name = "ArchiveCleanupChoose", VerticalAlignment = VerticalAlignment.Top,
                IsEnabled = _selection.CanSelect(row), IsChecked = _selection.IsSelected(row.Id) };
            AutomationProperties.SetName(choice, ArchiveCleanupText.Identity(row.Id) + " · " + ArchiveCleanupText.State(row.Eligibility) + " · " + ArchiveCleanupText.Media(row));
            choice.IsCheckedChanged += (_, _) => { _selection.SetSelected(row.Id, choice.IsChecked == true); UpdateSummary(); UpdateActions(); };
            content.Children.Add(choice);
        }
        Grid.SetColumn(text, content.Children.Count);
        content.Children.Add(text);
        Grid.SetColumn(state, content.Children.Count);
        content.Children.Add(state);
        return content;
    }

    private void RenderRows()
    {
        if (_closed || _localizing) return;
        ResourceId? lead = (_list.SelectedItem as ArchiveCleanupPreviewRow)?.Id;
        var rows = _inspectingSelection ? _selection.SelectedRows : VisibleRows();
        _list.ItemTemplate = _inspectingSelection ? _inspectionRowTemplate : _inventoryRowTemplate;
        _list.ItemsSource = rows;
        _list.SelectedItem = rows.FirstOrDefault(row => row.Id == lead);
        UpdateDetails(); UpdateSummary(); UpdateActions();
    }
    private void UpdateDetails()
    {
        ArchiveCleanupPreviewRow? row = _list.SelectedItem as ArchiveCleanupPreviewRow;
        _details.Text = row == null ? "" : ArchiveCleanupText.Identity(row.Id) + "\n" + row.Title + "\n"
            + ArchiveCleanupText.Media(row) + "\n" + ArchiveCleanupText.Reasons(row) + "\n" + row.Summary.MediaDirectory
            + (row.Media.Error == null ? "" : "\n" + row.Media.Error);
        _detailsSection.IsVisible = row != null;
        _details.IsVisible = row != null;
        _folder.Content = Texts.T(row?.Media.SavedAssetCount == null
            ? "archive.cleanup.openParentFolder"
            : "archive.cleanup.openFolder");
        _folder.IsVisible = row != null && _openFolder != null; UpdateActions();
    }
    private void UpdateSummary()
    {
        var preview = _selection.Preview;
        _scope.Text = preview == null ? Texts.T("archive.cleanup.scope.unchecked")
            : Texts.T("archive.cleanup.scope.whole", preview.Rows.Count,
                preview.Rows.Count(row => _trashHost == null ? row.Eligibility == ArchiveCleanupEligibility.Candidate
                    : _trashInventory?.Files.ContainsKey(row.Id) == true))
                + (!preview.Complete ? Texts.T("archive.cleanup.scope.incomplete")
                    : _selection.Invalidated || preview.IsStale ? ArchiveCleanupText.Stale : Texts.T("archive.cleanup.scope.nothingSelected"));
        var selected = _selection.SelectedRows;
        if (!_inspectingSelection)
        {
            int shown = _list.Items.OfType<ArchiveCleanupPreviewRow>().Count(row => _selection.IsSelected(row.Id));
            _selectionSummary.Text = Texts.T("archive.cleanup.selection.visibility", selected.Count, selected.Count - shown);
        }
        _selectionTotals.Text = Texts.T("archive.cleanup.selection.summaryWithSize", selected.Count,
            selected.Sum(row => (long)row.PostCount), selected.Sum(row => (long)(row.Media.SavedAssetCount ?? 0)),
            SizeText.Format(selected.Sum(row => row.Media.VerifiedBytes)));
    }
    private void ResetFilters()
    {
        if (_busy || _closed) return;
        _localizing = true;
        try
        {
            _search.SetTextSilently(string.Empty);
            _filter.SelectedIndex = 0;
        }
        finally { _localizing = false; }
        RenderRows();
        _search.Focus();
    }

    private void UpdateActions()
    {
        bool inventory = !_inspectingSelection;
        bool choosing = !_busy && inventory && !_closed;
        bool hasSelection = _selection.SelectedRows.Count > 0;
        _hint.IsVisible = _inventoryControls.IsVisible = inventory;
        _scope.IsVisible = !_inspectingSelection;
        _reviewControls.IsVisible = _inspectingSelection;
        _fileControls.IsVisible = ReviewingFiles;
        _reviewFiles.IsVisible = ReviewingFiles;
        _reviewFiles.IsEnabled = ReviewingFiles && !_busy;
        _showInTrash.IsVisible = !_busy && MoveResult?.Moved.Count > 0;
        UpdateMoveActions();
        bool hasArchiveRows = _selection.Preview is { Rows.Count: > 0 };
        bool showEmpty = inventory && !_busy && _selection.Preview is { } preview && _list.ItemCount == 0
            && (hasArchiveRows || (preview.Complete && !_selection.Invalidated));
        if (showEmpty)
            _empty.Show(Texts.T(hasArchiveRows ? "diagnostics.noMatch" : "archive.empty"),
                hasArchiveRows ? _resetFilters : null);
        _empty.IsVisible = showEmpty;
        _resetFilters.IsEnabled = choosing;
        _list.IsVisible = !showEmpty && !ReviewingFiles;
        _selectionBar.IsVisible = inventory && hasSelection;
        _selectionTotals.IsVisible = hasSelection && !ReviewingFiles;
        UpdateStatusVisibility();
        AutomationProperties.SetName(_list, _inspectingSelection ? _selectedHeading.Text : Texts.T("archive.cleanup.list.label"));
        _detailsSection.IsVisible = _details.IsVisible = !ReviewingFiles && _list.SelectedItem is ArchiveCleanupPreviewRow;
        _folder.IsVisible = _details.IsVisible && _openFolder != null;
        _list.IsEnabled = !_busy && _selection.CanChoose;
        _search.IsEnabled = _filter.IsEnabled = choosing;
        _refresh.IsVisible = inventory;
        _refresh.IsEnabled = choosing;
        _selectShown.IsEnabled = choosing && _selection.CanChoose && VisibleRows().Any(_selection.CanSelect);
        _clear.IsEnabled = choosing && hasSelection;
        _inspectSelection.IsEnabled = choosing && _selection.CanChoose && hasSelection;
        _back.IsVisible = _inspectingSelection;
        _back.IsEnabled = !_busy;
        _cancel.IsVisible = _busy; _cancel.IsEnabled = _busy && _operation?.IsCancellationRequested == false;
        _close.IsVisible = !_busy; _close.IsEnabled = !_busy; _folder.IsEnabled = !_busy;
    }

    private void UpdateStatusVisibility() => _statusHost.IsVisible = !string.IsNullOrEmpty(_status.Text);

    private void SetError(string summary, string? reason = null)
    {
        _errorReason.Text = reason == null ? null : Texts.T("error.detail", reason);
        _errorReason.IsVisible = reason != null;
        AutomationProperties.SetHelpText(_error, _errorReason.Text);
        _error.Text = summary;
    }

    private CancellationTokenSource BeginOperation()
    {
        ++_focusGeneration;
        _busy = true; SetError("");
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); UpdateActions();
        return _operation;
    }
    private void EndOperation(CancellationTokenSource operation)
    {
        if (ReferenceEquals(_operation, operation)) _operation = null;
        operation.Dispose(); _busy = false;
        if (_closed) return;
        UpdateSummary(); UpdateActions();
        if (_closeWhenIdle) Close();
    }
    private async Task RefreshAsync()
    {
        if (_busy || _closed || _inspectingSelection) return;
        int generation = ++_generation;
        _selection.Invalidate(); RenderRows();
        var operation = BeginOperation();
        _status.Text = Texts.T("archive.cleanup.status.checking");
        try
        {
            ResourceId[] open = _openThreads().Distinct().ToArray();
            var inventory = _trashHost == null ? null : await Task.Run(
                () => _trashHost.PrepareArchiveCleanupTrashAsync(open, operation.Token), operation.Token);
            var preview = inventory?.Preview ?? await Task.Run(() => _preview(open, operation.Token), operation.Token);
            if (_closed || generation != _generation) return;
            operation.Token.ThrowIfCancellationRequested();
            _trashInventory = inventory;
            _selection.Load(preview); RenderRows();
            SetError(string.Join("\n", preview.Errors));
            _status.Text = preview.IsStale ? ArchiveCleanupText.Stale : string.Empty;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { if (!_closed) _status.Text = Texts.T("archive.cleanup.status.checkCanceled"); }
        catch (Exception error)
        {
            if (!_closed)
            {
                _status.Text = string.Empty;
                SetError(Texts.T("archive.cleanup.error.inventory"),
                    UserFacingError.Report(error, "Reading the archive cleanup inventory"));
            }
        }
        finally
        {
            EndOperation(operation);
            if (!_closed)
            {
                RenderRows();
                FocusAfterLayout(_refresh, _statusHost.IsVisible ? _statusHost : null);
            }
        }
    }
    private void InspectSelection()
    {
        if (!_inspectSelection.IsEnabled) return;
        _inspectingSelection = true;
        if (_trashInventory != null) BeginFileReview();
        RenderRows();
        FocusAfterLayout(_back, ReviewingFiles ? _reviewFiles : _list);
    }
    private void GoBack()
    {
        if (_busy || !_inspectingSelection) return;
        _inspectingSelection = false;
        RenderRows();
        FocusAfterLayout(_inspectSelection);
    }
    private void FocusAfterLayout(Control target, Control? reveal = null)
    {
        int request = ++_focusGeneration;
        bool Current() => !_closed && !_busy && request == _focusGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (!Current()) return;
            UpdateLayout();
            if (!target.IsEffectivelyVisible || !target.IsEffectivelyEnabled) return;
            target.Focus(); (reveal ?? target).BringIntoView();
            Dispatcher.UIThread.Post(() =>
            {
                if (Current() && ReferenceEquals(FocusManager?.GetFocusedElement(), target))
                    (reveal ?? target).BringIntoView(); // Reveal again after the outer scroll viewport has remeasured.
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }
    internal void InvalidatePreview()
    {
        if (_closed) return;
        ++_generation; _selection.Invalidate();
        bool wasInspecting = _inspectingSelection;
        _inspectingSelection = false;
        _operation?.Cancel(); _status.Text = ArchiveCleanupText.Stale; RenderRows();
        if (wasInspecting) FocusAfterLayout(_refresh, _statusHost);
    }
    private void CancelOperation()
    {
        if (!_busy || _operation == null) return;
        _operation.Cancel();
        _status.Text = Texts.T("archive.cleanup.status.canceling");
        UpdateActions();
    }
    /// <summary>The app is quitting: the running operation is cancelled (as the dialog's Cancel does); the dialog stays until it is closed.</summary>
    internal void CancelForShutdown() => CancelOperation();

    internal void RequestClose()
    {
        if (_busy) { _closeWhenIdle = true; CancelOperation(); }
        else Close();
    }
}
