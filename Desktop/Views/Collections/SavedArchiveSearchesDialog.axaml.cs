using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "Closed disposes the lifetime, router, registrations and row menu at the end of the window lifetime.")]
public partial class SavedArchiveSearchesDialog : Window
{
    internal const double ErrorSummaryMaxHeight = 64;

    private enum EditKind { None, Create, Rename, Replace, Delete, Apply, Recover, Discard }
    private readonly DesktopSessionHost _host;
    private readonly ArchivePage _page;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<IDisposable> _registrations = new();
    private readonly CommandRouter _router;
    private readonly TextBlock _error;
    private readonly DialogFrame.ErrorDetails _errorDetails;
    private DialogErrorText? _failure;
    private SavedArchiveSearchSnapshot? _snapshot;
    private EditKind _edit;
    private Guid _target;
    private long _revision;
    private ArchiveSearchSpec? _definition;
    // Tag filters store IDs; names come from the current tag index and may be gone.
    private string? TagName(Guid id) => _host.GetPublishedPrivateTagSnapshot().Snapshot?.Find(new MeowChan.Tags.TagId(id))?.Name.Display;
    private string _initialName = "";
    private bool _working;
    private bool _closed;
    private bool _closingAccepted;
    private bool _discardCloses;
    private bool? _footerBrowsing;
    private bool _initialFocusEligible = true;
    private bool _initialFocusQueued;
    private bool _initialFocusWasActive;
    private Control? _initialFocusTarget;
    private EditKind _initialFocusEdit;
    private readonly ArchiveSearchSpec? _initialDefinition;
    private ListBox List => this.FindControl<ListBox>("SavedSearchList")!;
    private TextBox NameInput => this.FindControl<TextBox>("SavedSearchName")!;
    private SavedArchiveSearch? Selected => List.SelectedItem as SavedArchiveSearch;
    internal bool Applied { get; private set; }

    internal SavedArchiveSearchesDialog(DesktopSessionHost host, ArchivePage page, ArchiveSearchSpec? initialDefinition = null)
    {
        InitializeComponent();
        _error = this.FindControl<TextBlock>("SavedSearchError")!;
        Border errorHost = this.FindControl<Border>("DialogFrameErrorStrip")!;
        errorHost.Child = null;
        DialogFrame.AttachErrorStrip(errorHost, DialogFrame.ErrorStrip(_error, out _errorDetails, maxHeight: ErrorSummaryMaxHeight));
        // I1b: the secondary tools carry a catalog icon before their text (Delete, Close and the name editor stay text).
        IconButtons.WithText(Button("SavedSearchRename"), "edit-2", wrapLabel: true);
        IconButtons.WithText(Button("SavedSearchReplace"), "search", wrapLabel: true);
        IconButtons.WithText(Button("SavedSearchReload"), "refresh-cw");
        IconButtons.WithText(Button("SavedSearchCreate"), CommandCatalog.Get("archive.saved-searches.save-current").Icon, wrapLabel: true);
        IconButtons.WithText(Button("SavedSearchApply"), CommandCatalog.Get("archive.saved-searches.apply").Icon);
        IconButtons.WithText(Button("SavedSearchRecover"), "rotate-ccw");
        // R15 modal pass + B6: L-step modal dialog; list management sits above the list, and the footer swaps between
        // list actions (Reload/Recover + Close/Apply) and editor actions (Cancel/Confirm without a second Close).
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        DialogWindow.Wrap(this, modal: true);
        UpdateFooter(browsing: true);
        AutomationProperties.SetLabeledBy(NameInput, this.FindControl<TextBlock>("SavedSearchNameLabel")!);
        _host = host; _page = page; _initialDefinition = initialDefinition;
        _router = new CommandRouter(this);
        List.ItemTemplate = new FuncDataTemplate<SavedArchiveSearch>((entry, _) =>
        {
            string detail = entry == null ? "" : entry.Definition is { } spec ? SavedArchiveSearchDescription.Describe(spec, TagName) : Texts.T("savedSearch.unsupported");
            var label = new TextBlock { Text = entry?.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            label.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            var panel = new Border
            {
                Padding = new Avalonia.Thickness(WorkspaceMetrics.Space4, 0),
                Child = label
            };
            panel[!MinHeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.SizeInput);
            AutomationProperties.SetName(panel, entry?.Name + ". " + detail);
            ToolTip.SetTip(panel, entry?.Name + "\n" + detail);
            return panel;
        });
        Wire("SavedSearchCreate", "save-current", () => Begin(EditKind.Create), CanCapture);
        Wire("SavedSearchApply", "apply", () => Begin(EditKind.Apply), () => Selected?.CanApply == true && !_page.IsBusy);
        Wire("SavedSearchRename", "rename", () => Begin(EditKind.Rename), CanEditSelection);
        Wire("SavedSearchReplace", "replace", () => Begin(EditKind.Replace), () => CanEditSelection() && CanCapture());
        Wire("SavedSearchDelete", "delete", () => Begin(EditKind.Delete), CanEditSelection);
        // Dead-affordance audit: a double click or Enter on a saved search applies it (the "Apply" button); a right-click, Menu key or Shift+F10 offers the
        // footer's own actions for the selected search. Each runs the button's command, so it is refused exactly when the button is disabled.
        ListRowActions.OnActivate(List, () => Invoke("SavedSearchApply"));
        _rowMenu = ListRowActions.AttachMenu(List, ComposeRowMenu);
        Button("SavedSearchConfirm").Click += async (_, _) => await ConfirmAsync();
        Button("SavedSearchCancelEdit").Click += (_, _) => CancelEdit();
        Button("SavedSearchReload").Click += async (_, _) => await ReloadAsync();
        Button("SavedSearchRecover").Click += (_, _) => Begin(EditKind.Recover);
        Button("SavedSearchClose").Click += (_, _) => Close();
        List.SelectionChanged += (_, _) => Refresh();
        NameInput.TextChanged += (_, _) => Refresh();
        _page.SearchStateChanged += OnPageStateChanged;
        _host.StateChanged += OnHostStateChanged;
        Texts.Changed += OnLanguageChanged;
        KeyDown += (_, e) =>
        {
            if (_router.Route(e)) return;
            // Enter in the name field is the keyboard form of the primary button (save or rename).
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && (_edit is EditKind.Create or EditKind.Rename)
                && ReferenceEquals(e.Source, NameInput) && Button("SavedSearchConfirm").IsEnabled)
            { e.Handled = true; _ = ConfirmAsync(); }
        };
        // Escape leaves the editor first (a local cancel), then closes the dialog.
        DialogEscape.Attach(this, tryCancelLocal: () =>
        {
            if (_edit == EditKind.None) return false;
            CancelEdit();
            return true;
        });
        AddHandler(PointerPressedEvent, OnInitialFocusPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnInitialFocusKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, OnInitialFocusChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        Activated += OnInitialFocusActivated;
        Deactivated += OnInitialFocusDeactivated;
        LayoutUpdated += OnInitialFocusLayout;
        PropertyChanged += OnInitialFocusVisibility;
        Opened += async (_, _) =>
        {
            await ReloadAsync();
            if (_closed) return;
            if (_initialDefinition != null && _snapshot?.CanWrite == true)
            {
                Begin(EditKind.Create, _initialDefinition, focusEditor: false);
                PrepareInitialFocus(NameInput, EditKind.Create);
            }
            else PrepareInitialFocus(List, EditKind.None);
        };
        Closing += (_, e) =>
        {
            CancelInitialFocus();
            if (_closingAccepted) return;
            if (_working) { _lifetime.Cancel(); return; }
            if (HasNameChanges()) { e.Cancel = true; _discardCloses = true; ShowDiscard(); return; }
            // Canceling a dialog also cancels its pending apply/write before publication.
            _lifetime.Cancel();
        };
        Closed += (_, _) =>
        {
            _closed = true; _lifetime.Cancel(); CancelInitialFocus();
            _page.SearchStateChanged -= OnPageStateChanged; _host.StateChanged -= OnHostStateChanged; Texts.Changed -= OnLanguageChanged;
            foreach (IDisposable registration in _registrations) registration.Dispose();
            _router.Dispose(); _rowMenu?.Dispose();
            _lifetime.Dispose();
        };
        SizeChanged += (_, _) => ArrangeWorkspace();
        Localize(); Refresh(); ArrangeWorkspace();
    }
    // Initial focus belongs to this opening only. Opened/Reload can complete before
    // native activation or the newly rendered editor's first layout has completed.
    private void PrepareInitialFocus(Control target, EditKind edit)
    {
        if (!_initialFocusEligible) return;
        _initialFocusTarget = target; _initialFocusEdit = edit;
        QueueInitialFocus();
    }
    private void OnInitialFocusPointer(object? sender, PointerPressedEventArgs args) => CancelInitialFocus();
    private void OnInitialFocusKey(object? sender, KeyEventArgs args) => CancelInitialFocus();
    private void OnInitialFocusChanged(object? sender, FocusChangedEventArgs args)
    {
        if (FocusManager?.GetFocusedElement() is Control focused
            && !ReferenceEquals(focused, this) && ReferenceEquals(TopLevel.GetTopLevel(focused), this)
            && (_initialFocusTarget == null || !_initialFocusTarget.IsKeyboardFocusWithin))
            CancelInitialFocus();
    }
    private void OnInitialFocusActivated(object? sender, EventArgs args)
    {
        _initialFocusWasActive = true;
        QueueInitialFocus();
    }
    private void OnInitialFocusDeactivated(object? sender, EventArgs args)
    {
        if (_initialFocusWasActive) CancelInitialFocus();
    }
    private void OnInitialFocusLayout(object? sender, EventArgs args) => QueueInitialFocus();
    private void OnInitialFocusVisibility(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == IsVisibleProperty && !IsVisible) CancelInitialFocus();
    }
    private bool InitialFocusReady()
    {
        if (!_initialFocusEligible || _initialFocusTarget is not { } target) return false;
        if (_closed || _lifetime.IsCancellationRequested || !Ready || !IsVisible || _edit != _initialFocusEdit
            || OwnedWindows.Any(window => window.IsVisible))
        {
            CancelInitialFocus(); return false;
        }
        if (target.IsKeyboardFocusWithin) { CancelInitialFocus(); return false; }
        // Native activation may focus the window itself. A focus selection on a
        // control inside the dialog takes precedence over the pending initial target.
        if (FocusManager?.GetFocusedElement() is Control focused
            && !ReferenceEquals(focused, this) && ReferenceEquals(TopLevel.GetTopLevel(focused), this))
        {
            CancelInitialFocus(); return false;
        }
        return IsActive && !_working && IsEnabled && IsMeasureValid && IsArrangeValid
            && target.Focusable && target.IsEffectivelyVisible && target.IsEffectivelyEnabled
            && ReferenceEquals(TopLevel.GetTopLevel(target), this)
            && target.IsMeasureValid && target.IsArrangeValid && target.Bounds.Width > 0 && target.Bounds.Height > 0;
    }
    private void QueueInitialFocus()
    {
        if (_initialFocusQueued || !InitialFocusReady()) return;
        _initialFocusQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _initialFocusQueued = false;
            if (!InitialFocusReady()) return;
            Control target = _initialFocusTarget!;
            // Consume before focusing: this can never become a recurring focus trap.
            CancelInitialFocus();
            if (target.Focus() && ReferenceEquals(target, NameInput)) NameInput.SelectAll();
        }, DispatcherPriority.Loaded);
    }
    private void CancelInitialFocus()
    {
        _initialFocusEligible = false; _initialFocusTarget = null;
        RemoveHandler(PointerPressedEvent, OnInitialFocusPointer);
        RemoveHandler(KeyDownEvent, OnInitialFocusKey);
        RemoveHandler(GotFocusEvent, OnInitialFocusChanged);
        Activated -= OnInitialFocusActivated; Deactivated -= OnInitialFocusDeactivated;
        LayoutUpdated -= OnInitialFocusLayout; PropertyChanged -= OnInitialFocusVisibility;
    }
    private void ArrangeWorkspace()
    {
        // Workspace and editor share the fillBody host; Refresh shows exactly one of them.
        double width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        bool stacked = width < 580;
        Grid split = this.FindControl<Grid>("SavedSearchSplit")!;
        split.ColumnDefinitions = new(stacked ? "*" : "1.1*,*");
        split.RowDefinitions = new(stacked ? "*,*" : "*");
        Border detail = this.FindControl<Border>("SavedSearchSelectionCard")!;
        Grid.SetColumn(detail, stacked ? 0 : 1); Grid.SetRow(detail, stacked ? 1 : 0);
        Control state = this.FindControl<WorkspaceEmptyState>("SavedSearchSelectionState")!;
        Grid.SetRow(state, Grid.GetRow(detail));
        Grid.SetColumn(state, Grid.GetColumn(detail));
    }
    internal void CloseForLifetime() { if (_closed) return; _closingAccepted = true; _lifetime.Cancel(); Close(); }
    private Button Button(string name) => this.FindControl<Button>(name)!;
    private ContextMenuHost? _rowMenu;
    /// <summary>The menu host of the saved searches list; read by tests.</summary>
    internal ContextMenuHost? RowMenuHost => _rowMenu;

    private bool CanInvoke(string name) => Button(name).Command is { } command && command.CanExecute(null);
    private void Invoke(string name)
    {
        if (Button(name).Command is { } command && command.CanExecute(null)) command.Execute(null);
    }

    /// <summary>The menu of the selected saved search as it would open now (null without one, or while an editor is open); also the test seam.</summary>
    internal ContextMenuBuilder? ComposeRowMenu()
    {
        if (_closed || Selected == null || _edit != EditKind.None) return null;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Title ?? string.Empty);
        void Entry(string id, string name) => menu.Command(id, () => Invoke(name), CanInvoke(name));
        Entry("archive.saved-searches.apply", "SavedSearchApply");
        menu.Section();
        Entry("archive.saved-searches.rename", "SavedSearchRename");
        Entry("archive.saved-searches.replace", "SavedSearchReplace");
        menu.Section();
        Entry("archive.saved-searches.delete", "SavedSearchDelete");
        return menu;
    }

    private void Wire(string name, string suffix, Action execute, Func<bool> canExecute)
    {
        string id = "archive.saved-searches." + suffix;
        bool Available() => !_closed && !_working && _edit == EditKind.None && Ready && canExecute();
        Button button = Button(name);
        button.Command = new DelegateCommand(execute, Available);
        CommandBindings.Apply(button, id);
        _registrations.Add(_router.Register(new CommandRegistration(id, this, () => !_closed && IsVisible,
            Available, execute, Priority: 300)));
    }
    private bool Ready => _host.State == DesktopSessionState.Ready;
    private bool CanCapture() => _snapshot?.CanWrite == true && _page.CanSaveCurrentSearch;
    // A disabled action explains itself: why nothing can be saved, or that a search must be selected first.
    private string? UnavailableReason(string suffix) => UnavailableReason(_snapshot, suffix, Selected != null,
        _page.CanSaveCurrentSearch, _page.AppliedSearchSpec != null);

    // The store's own state comes first: with damaged, read-only or recovery-pending storage every write action is
    // unavailable, and that is the reason, whatever is or is not selected. Applying a saved search needs no write.
    internal static string? UnavailableReason(SavedArchiveSearchSnapshot? snapshot, string suffix, bool hasSelection,
        bool canSaveCurrent, bool hasAppliedSearch)
    {
        if (snapshot == null) return null;
        if (!snapshot.CanWrite && suffix is not "apply")
            return ReadOnlyError(snapshot).Render();
        bool needsCapture = suffix is "save-current" or "replace";
        bool needsSelection = suffix is not "save-current";
        if (needsSelection && !hasSelection) return Texts.T("savedSearch.choose");
        if (needsCapture && !canSaveCurrent)
            return Texts.T(hasAppliedSearch ? "savedSearch.captureBlocked" : "savedSearch.noApplied");
        return null;
    }
    private void UpdateUnavailableHints()
    {
        foreach ((string id, string suffix) in new[] { ("SavedSearchCreate", "save-current"), ("SavedSearchApply", "apply"),
            ("SavedSearchRename", "rename"), ("SavedSearchReplace", "replace"), ("SavedSearchDelete", "delete") })
        {
            Button button = Button(id);
            string tip = CommandBindings.Tooltip("archive.saved-searches." + suffix, button.IsEnabled ? null : UnavailableReason(suffix));
            ToolTip.SetTip(button, tip);
            ToolTip.SetShowOnDisabled(button, true);
            AutomationProperties.SetHelpText(button, tip);
        }
    }
    private bool CanEditSelection() => _snapshot?.CanWrite == true && Selected != null;
    private bool HasNameChanges() => (_edit is EditKind.Create or EditKind.Rename || _edit == EditKind.Discard && (_discardedEdit is EditKind.Create or EditKind.Rename)) && (NameInput.Text ?? "") != _initialName;
    private void Begin(EditKind kind, ArchiveSearchSpec? frozen = null, bool focusEditor = true)
    {
        if (_closed || _working || _edit != EditKind.None || _snapshot == null || !Ready) return;
        if (kind is EditKind.Create or EditKind.Replace)
        {
            frozen ??= _page.CaptureAppliedSearch();
            if (frozen == null || !_snapshot.CanWrite) return;
        }
        if ((kind is EditKind.Apply or EditKind.Rename or EditKind.Replace or EditKind.Delete) && Selected == null) return;
        _edit = kind; _conflict = false; _target = kind == EditKind.Create ? Guid.NewGuid() : Selected?.Id ?? Guid.Empty;
        _revision = _snapshot.Revision; _definition = frozen ?? Selected?.Definition;
        _initialName = kind == EditKind.Create ? "" : Selected?.Name ?? "";
        NameInput.Text = _initialName;
        RenderEditor();
        if (kind == EditKind.Apply && !_page.HasUnappliedSearchDraft) { _ = ConfirmAsync(); return; }
        if (!focusEditor) return;
        if (kind is EditKind.Create or EditKind.Rename) { NameInput.Focus(); NameInput.SelectAll(); }
        else Button("SavedSearchConfirm").Focus();
    }
    private void RenderEditor()
    {
        if (_initialFocusTarget != null && _edit != _initialFocusEdit) CancelInitialFocus();
        this.FindControl<StackPanel>("SavedSearchEditor")!.IsVisible = _edit != EditKind.None;
        bool showName = _edit is EditKind.Create or EditKind.Rename;
        NameInput.IsVisible = showName;
        this.FindControl<StackPanel>("SavedSearchNameField")!.IsVisible = showName;
        Button("SavedSearchConfirm").Classes.Set("danger", _edit is EditKind.Delete or EditKind.Discard);
        Button("SavedSearchConfirm").Classes.Set("primary", _edit is not (EditKind.Delete or EditKind.Discard));
        this.FindControl<TextBlock>("SavedSearchPrompt")!.Text = Texts.T("savedSearch.prompt." + _edit, _initialName);
        this.FindControl<TextBlock>("SavedSearchDefinition")!.Text = _edit == EditKind.Discard ? "" : _definition is { } spec ? SavedArchiveSearchDescription.Describe(spec, TagName) : "";
        ToolTip.SetTip(this.FindControl<TextBlock>("SavedSearchDefinition")!, this.FindControl<TextBlock>("SavedSearchDefinition")!.Text);
        Button("SavedSearchConfirm").Content = Texts.T("savedSearch.confirm." + _edit);
        RenderConflict();
        Refresh();
    }
    private void RenderConflict()
    {
        bool show = _conflict && _edit != EditKind.None && _edit != EditKind.Discard && _snapshot != null;
        this.FindControl<StackPanel>("SavedSearchConflictPanel")!.IsVisible = show;
        this.FindControl<Border>("SavedSearchConflictCard")!.IsVisible = show;
        if (!show) return;
        this.FindControl<TextBlock>("SavedSearchConflictTitle")!.Text = Texts.T("savedSearch.conflictTitle");
        SavedArchiveSearch? current = _edit == EditKind.Create ? null : _snapshot!.Searches.FirstOrDefault(x => x.Id == _target);
        this.FindControl<TextBlock>("SavedSearchConflictCurrent")!.Text = _edit == EditKind.Create || _edit == EditKind.Recover
            ? Texts.Count("savedSearch.conflictList", _snapshot!.Searches.Count)
            : current == null ? Texts.T("savedSearch.conflictDeleted")
            : Texts.T("savedSearch.conflictCurrent", current.Name,
                current.Definition is { } spec ? SavedArchiveSearchDescription.Describe(spec, TagName) : Texts.T("savedSearch.unsupported"));
    }
    private void CancelEdit()
    {
        if (_working) { _lifetime.Cancel(); _closingAccepted = true; Close(); return; }
        if (_edit == EditKind.Discard) { _edit = _discardedEdit; _discardCloses = false; RenderEditor(); NameInput.Focus(); return; }
        if (HasNameChanges()) { _discardCloses = false; ShowDiscard(); return; }
        _edit = EditKind.None; RenderEditor(); List.Focus();
    }
    private EditKind _discardedEdit;
    // Set after a revision conflict: the editor then shows the current stored state next to the frozen draft.
    private bool _conflict;
    private bool TargetDeletedByConflict => _conflict && _edit is EditKind.Rename or EditKind.Replace or EditKind.Delete
        && _snapshot?.Searches.All(x => x.Id != _target) == true;
    private void ShowDiscard()
    {
        if (_edit != EditKind.Discard) _discardedEdit = _edit;
        _edit = EditKind.Discard; RenderEditor(); Button("SavedSearchConfirm").Focus();
    }
    private async Task ConfirmAsync()
    {
        if (_closed || _working || !Ready || _edit == EditKind.None) return;
        if (_edit == EditKind.Discard) { _edit = EditKind.None; if (_discardCloses) { _closingAccepted = true; _lifetime.Cancel(); Close(); } else { RenderEditor(); List.Focus(); } return; }
        EditKind kind = _edit; Guid target = _target; long revision = _revision;
        string name = NameInput.Text ?? ""; ArchiveSearchSpec? definition = _definition;
        IInputElement? writeOrigin = FocusManager?.GetFocusedElement();
        bool restoreListFocus = false;
        _working = true; Refresh(); Status(Texts.T("savedSearch.working"));
        try
        {
            if (kind == EditKind.Apply)
            {
                if (definition == null) return;
                bool applied = await _page.ApplySearchSpecAsync(definition, _lifetime.Token);
                if (_closed || _lifetime.IsCancellationRequested || !Ready) return;
                if (!applied) { _edit = EditKind.None; RenderEditor(); ShowFailure(new("savedSearch.applyFailed")); return; }
                Applied = true; _closingAccepted = true; Close(); return;
            }
            SavedArchiveSearchSnapshot result = kind switch
            {
                EditKind.Create => await _host.CreateSavedArchiveSearchAsync(target, name, definition!, revision, _lifetime.Token),
                EditKind.Rename => await _host.RenameSavedArchiveSearchAsync(target, name, revision, _lifetime.Token),
                EditKind.Replace => await _host.ReplaceSavedArchiveSearchAsync(target, definition!, revision, _lifetime.Token),
                EditKind.Delete => await _host.DeleteSavedArchiveSearchAsync(target, revision, _lifetime.Token),
                EditKind.Recover => await _host.RecoverSavedArchiveSearchesAsync(revision, _lifetime.Token),
                _ => throw new InvalidOperationException()
            };
            if (_closed || !Ready) return;
            int previous = List.SelectedIndex;
            _snapshot = result; _edit = EditKind.None;
            Render(target, previous); RenderEditor(); Status(Texts.T("savedSearch.saved"));
            restoreListFocus = true;
        }
        catch (SavedSearchRevisionException error)
        {
            if (_closed) return;
            _snapshot = error.Current; Render(target); _conflict = true; RenderEditor();
            ShowFailure(new("savedSearch.conflict", DialogErrorText.Diagnostic(error)));
            // Preserve frozen target/name/definition. Retry is explicitly against the reviewed revision.
            _revision = error.Current.Revision;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) ShowFailure(DialogErrorText.FromException("savedSearch.error", error)); }
        finally
        {
            if (!_closed)
            {
                IInputElement? currentFocus = FocusManager?.GetFocusedElement();
                _working = false; Refresh();
                // The list is enabled only now. A newer deliberate focus target wins.
                if (restoreListFocus && (currentFocus == null || ReferenceEquals(currentFocus, writeOrigin)))
                {
                    if (List.ItemCount > 0) List.Focus(); else Button("SavedSearchCreate").Focus();
                }
            }
        }
    }
    private async Task ReloadAsync()
    {
        if (_closed || _working || _edit != EditKind.None) return;
        _working = true; Refresh();
        Guid? selected = Selected?.Id;
        try
        {
            SavedArchiveSearchSnapshot result = await _host.LoadSavedArchiveSearchesAsync(_lifetime.Token);
            if (_closed || !Ready) return;
            _snapshot = result; Render(selected);
            // A clean load says nothing in the footer: the header already shows the hint, the footer repeated it word for word (polish 05.12.).
            if (result.CanWrite) Status("");
            else ShowFailure(ReadOnlyError(result));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) ShowFailure(DialogErrorText.FromException("savedSearch.loadFailed", error)); }
        finally { if (!_closed) { _working = false; Refresh(); } }
    }
    private void Render(Guid? selected = null, int previous = -1)
    {
        List.ItemsSource = _snapshot?.Searches;
        List.SelectedItem = _snapshot?.Searches.FirstOrDefault(x => x.Id == selected);
        if (List.SelectedItem == null && List.ItemCount > 0 && previous >= 0) List.SelectedIndex = Math.Min(previous, List.ItemCount - 1);
        Button("SavedSearchRecover").IsVisible = _edit == EditKind.None && _snapshot?.State == SavedSearchStoreState.RecoveryAvailable;
    }
    private void UpdateFooter(bool browsing)
    {
        if (_footerBrowsing == browsing) return;
        if (browsing)
            DialogFooter.Fill(this.FindControl<Border>("DialogFrameFooter")!, Button("SavedSearchApply"),
                [Button("SavedSearchClose")], this.FindControl<ScrollViewer>("SavedSearchStatusHost"), statusAbove: true,
                leading: [Button("SavedSearchReload"), Button("SavedSearchRecover")]);
        else
            DialogFooter.Fill(this.FindControl<Border>("DialogFrameFooter")!, Button("SavedSearchConfirm"),
                [Button("SavedSearchCancelEdit")], this.FindControl<ScrollViewer>("SavedSearchStatusHost"), statusAbove: true);
        _footerBrowsing = browsing;
    }
    private void Refresh()
    {
        bool browsing = _edit == EditKind.None;
        this.FindControl<ScrollViewer>("SavedSearchEditorScroll")!.IsVisible = !browsing;
        this.FindControl<Grid>("SavedSearchWorkspace")!.IsVisible = browsing;
        ArrangeWorkspace();
        UpdateFooter(browsing);
        this.FindControl<TextBlock>("SavedSearchSelectionName")!.Text = Selected?.Name ?? "";
        TextBlock definition = this.FindControl<TextBlock>("SavedSearchSelectionDefinition")!;
        WorkspaceEmptyState state = this.FindControl<WorkspaceEmptyState>("SavedSearchSelectionState")!;
        bool missing = Selected == null;
        definition.Text = Selected is { } selected
            ? selected.Definition is { } spec ? SavedArchiveSearchDescription.Describe(spec, TagName) : Texts.T("savedSearch.unsupported")
            : _snapshot == null || (_snapshot.Searches.Count == 0 && !_snapshot.CanWrite) ? ""
            : Texts.T(_snapshot.Searches.Count == 0 ? "savedSearch.empty" : "savedSearch.choose");
        state.IsVisible = missing && !string.IsNullOrEmpty(definition.Text);
        if (state.IsVisible) state.Show(definition.Text!);
        definition.IsVisible = !missing;
        foreach (string id in new[] { "SavedSearchCreate", "SavedSearchApply", "SavedSearchRename", "SavedSearchReplace", "SavedSearchDelete" })
        {
            Button(id).IsVisible = browsing;
            CommandBindings.Refresh(Button(id));
        }
        Button("SavedSearchReload").IsVisible = browsing;
        Button("SavedSearchRecover").IsVisible = browsing && _snapshot?.State == SavedSearchStoreState.RecoveryAvailable;
        Button("SavedSearchClose").IsVisible = browsing;
        Button("SavedSearchCancelEdit").IsVisible = !browsing;
        Button("SavedSearchConfirm").IsVisible = !browsing;
        bool idle = !_working && Ready;
        List.IsEnabled = idle && browsing;
        NameInput.IsEnabled = idle;
        Button("SavedSearchReload").IsEnabled = idle && browsing;
        Button("SavedSearchRecover").IsEnabled = idle && browsing;
        Button("SavedSearchConfirm").IsEnabled = idle && !browsing && !TargetDeletedByConflict && (_edit == EditKind.Apply || _edit == EditKind.Discard || _snapshot?.CanWrite == true || _edit == EditKind.Recover && _snapshot?.State == SavedSearchStoreState.RecoveryAvailable);
        Button("SavedSearchCancelEdit").Content = Texts.T(_working ? "savedSearch.cancelOperation" : _edit == EditKind.Discard ? "savedSearch.keepEditing" : "savedSearch.cancel");
        UpdateErrorDetails();
        UpdateUnavailableHints();
    }
    // Failures go to the local error strip between header and body; SavedSearchStatus keeps the
    // same text for its existing readers, other outcomes stay in the footer status line.
    internal static DialogErrorText ReadOnlyError(SavedArchiveSearchSnapshot snapshot) =>
        new("savedSearch.readonly", snapshot.Error, snapshot.State switch
        {
            SavedSearchStoreState.RecoveryAvailable => "savedSearch.readonly.recover",
            SavedSearchStoreState.Unsupported => "savedSearch.readonly.newer",
            _ => "savedSearch.readonly.reload"
        });

    private void Status(string text)
    {
        _failure = null;
        RenderStatus(text);
    }

    private void ShowFailure(DialogErrorText failure)
    {
        _failure = failure;
        RenderStatus(failure.Render());
    }

    private void RenderStatus(string text)
    {
        this.FindControl<TextBlock>("SavedSearchStatus")!.Text = text;
        _error.Text = _failure == null ? "" : text;
        UpdateErrorDetails();
        this.FindControl<ScrollViewer>("SavedSearchStatusHost")!.IsVisible = _failure == null && text.Length > 0;
    }

    private void UpdateErrorDetails()
    {
        string? details = _failure?.Details;
        if (_failure?.Key == "savedSearch.readonly" && Selected?.UnsupportedReason is { } reason)
            details = details == null ? reason : details + "\n" + reason;
        _errorDetails.Update(details);
    }
    private void OnPageStateChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) Refresh(); });
    private void OnHostStateChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) { if (!Ready) { CloseForLifetime(); } else Refresh(); } });
    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (!_closed) { Localize(); Render(Selected?.Id); if (_edit != EditKind.None) RenderEditor(); } });
    private void Localize()
    {
        if (_failure is { } failure) RenderStatus(failure.Render());
        Title = Texts.T("savedSearch.title");
        this.FindControl<TextBlock>("SavedSearchHint")!.Text = Texts.T("savedSearch.hint");
        this.FindControl<TextBlock>("SavedSearchNameLabel")!.Text = Texts.T("savedSearch.name");
        foreach (var pair in new[] { ("SavedSearchCreate", "save-current"), ("SavedSearchApply", "apply"), ("SavedSearchRename", "rename"), ("SavedSearchReplace", "replace"), ("SavedSearchDelete", "delete") }) CommandBindings.Apply(Button(pair.Item1), "archive.saved-searches." + pair.Item2);
        Button("SavedSearchReload").Content = Texts.T("savedSearch.reload"); Button("SavedSearchRecover").Content = Texts.T("savedSearch.recover"); Button("SavedSearchClose").Content = Texts.T("savedSearch.close");
        AutomationProperties.SetName(List, Texts.T("savedSearch.title")); AutomationProperties.SetName(NameInput, Texts.T("savedSearch.name"));
        UpdateUnavailableHints();
    }
}
