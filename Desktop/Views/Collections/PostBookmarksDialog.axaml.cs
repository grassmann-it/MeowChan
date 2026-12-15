using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

internal sealed partial class PostBookmarksDialog : Window, IDisposable
{
    private readonly DesktopSessionHost _owner;
    private readonly Func<PostBookmarkKey, CancellationToken, Task<bool>> _open;
    private readonly Func<MediaPostReadingOptions?> _titleOptions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private PostBookmarkSnapshot? _snapshot;
    private PostBookmarkKey? _key;
    private string _original = "";
    private bool _exists, _busy, _switching, _confirming, _conflicted, _orphanDraft;
    private int _resolveGeneration;
    private bool _targetAvailable;
    private Vector? _overviewOffset;
    private Window? _overviewOwner;
    private Size? _overviewClientSize;
    private readonly SemaphoreSlim _rowResolves = new(4);
    private int _activeRowResolves;
    private bool _closed;
    private bool _windowClosed;
    private event Action? AvailabilityChanged;
    private event Action? RowLanguageChanged;
    private string? _statusKey;
    private bool _restoreConflictAfterValidation;
    private bool _actionError;
    private object?[] _statusArguments = [];
    private (bool Stacked, bool ScrollBody, double ListMax, double NoteMax)? _workspaceLayout;
    private readonly List<IDisposable> _registrations = new();
    private readonly CommandRouter _router;
    private ListBox List => this.FindControl<ListBox>("Bookmarks")!;
    private TextBox NoteInput => this.FindControl<TextBox>("Note")!;
    private TextBlock StatusText => this.FindControl<TextBlock>("Status")!;
    private Button B(string name) => this.FindControl<Button>(name)!;
    private bool Dirty
    {
        get
        {
            try { return PostBookmarkStore.NormalizeNote(NoteInput.Text ?? "") != _original; }
            catch (ArgumentException) { return true; }
        }
    }

    internal PostBookmarksDialog(DesktopSessionHost owner, Func<PostBookmarkKey, CancellationToken, Task<bool>> open,
        Func<MediaPostReadingOptions?>? titleOptions = null)
    {
        _lifetimeToken = _lifetime.Token;
        AvaloniaXamlLoader.Load(this);
        // I1b: secondary tools carry a catalog icon before their text; destructive Remove stays text.
        MeowChan.Desktop.Controls.IconButtons.WithText(B("OpenTarget"), "external-link"); MeowChan.Desktop.Controls.IconButtons.WithText(B("Reload"), "refresh-cw");
        // Also shown modeless (bookmark list beside the reader), so it keeps minimize (modals plan MD3: L step, factory caption).
        MeowChan.Desktop.Controls.DialogWindow.Configure(this, DialogSize.L, modal: false);
        MeowChan.Desktop.Controls.DialogWindow.Wrap(this, modal: false);
        MeowChan.Desktop.Controls.DialogFooter.Fill(this.FindControl<Border>("DialogFrameFooter")!, B("Save"),
            new Control[] { B("Cancel") }, this.FindControl<ScrollViewer>("StatusHost"), statusAbove: true,
            leading: new Control[] { B("Reload") });
        _owner = owner; _open = open;
        _titleOptions = titleOptions ?? (() => new(CompiledPostFilters.Empty, default, ReaderSpoilerMode.Hide));
        Title = Texts.T("bookmarks.title");
        this.FindControl<TextBlock>("Intro")!.Text = Texts.T("bookmarks.select");
        TextBlock noteLabel = this.FindControl<TextBlock>("NoteLabel")!;
        noteLabel.Text = Texts.T("bookmarks.note");
        this.FindControl<TextBlock>("BookmarksEmptyText")!.Text = Texts.T("bookmarks.empty");
        AutomationProperties.SetLabeledBy(NoteInput, noteLabel);
        AutomationProperties.SetName(NoteInput, Texts.T("bookmarks.note"));
        AutomationProperties.SetName(List, Title);
        AutomationProperties.SetLiveSetting(StatusText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(this.FindControl<TextBlock>("StatusError")!, AutomationLiveSetting.Assertive);
        List.ItemTemplate = new FuncDataTemplate<PostBookmark>((entry, _) => entry == null ? new TextBlock() : CreateRow(entry));
        List.SelectionChanged += async (_, _) =>
        {
            if (_switching || List.SelectedItem is not PostBookmark selected || selected.Key == _key) return;
            if (_busy || !await CanDiscardAsync()) { if (!_closed) SelectKey(); return; }
            SetEditor(selected.Key); await ResolveAsync();
        };
        NoteInput.TextChanged += (_, _) =>
        {
            if (_closed) return;
            if (!_switching && _key != null)
            {
                if (!ValidNote) SetStatus("bookmarks.invalidNote");
                else if (_statusKey == "bookmarks.invalidNote")
                    SetStatus(_conflicted ? "bookmarks.conflict"
                        : _orphanDraft ? "bookmarks.removedDraft"
                        : _restoreConflictAfterValidation ? "bookmarks.conflict" : null);
            }
            Refresh();
        };
        Bind("Save", "post-bookmarks.save", SaveAsync, () => CanSave, () => UnavailableReason("post-bookmarks.save"));
        Bind("Remove", "post-bookmarks.remove", RemoveAsync, () => CanRemove, () => UnavailableReason("post-bookmarks.remove"));
        Bind("OpenTarget", "post-bookmarks.open-target", OpenAsync, () => CanOpen, () => UnavailableReason("post-bookmarks.open-target"));
        // Dead-affordance audit: a double click or Enter on a bookmark opens its exact local post (the "Open" button); a right-click, Menu key or
        // Shift+F10 offers Open and Remove, the buttons' own actions.
        MeowChan.Desktop.Controls.ListRowActions.OnActivate(List, () => { if (CanOpen) OpenActions.Start(OpenAsync, "post-bookmarks.open-target"); });
        _rowMenu = MeowChan.Desktop.Controls.ListRowActions.AttachMenu(List, ComposeRowMenu);
        B("Reload").Content = Texts.T("bookmarks.retry");
        B("Reload").Click += async (_, _) => await ReloadAsync(preserveDraft: true);
        B("Cancel").Content = Texts.T("action.close");
        B("Cancel").Click += async (_, _) => await RequestCloseAsync();
        Closing += (_, e) =>
        {
            if (_closed) return;
            e.Cancel = true;
            if (!_busy) _ = RequestCloseAsync();
        };
        _router = new CommandRouter(this);
        void Register(string id, Func<bool> allowed, Func<Task> execute) => _registrations.Add(_router.Register(
            new CommandRegistration(id, this, () => IsVisible && IsActive && !_confirming,
                allowed, async () => await execute(), Priority: 300)));
        Register("post-bookmarks.save", () => CanSave, SaveAsync);
        Register("post-bookmarks.remove", () => CanRemove, RemoveAsync);
        Register("post-bookmarks.open-target", () => CanOpen, OpenAsync);
        KeyDown += (_, e) => _router.Route(e);
        // Bubble handler lets native text/IME handling consume Escape first; never while busy or asking (the dialog policy).
        MeowChan.Desktop.Controls.DialogEscape.Attach(this, isBusy: () => _busy || _confirming, close: () => _ = RequestCloseAsync());
        Opened += (_, _) => { if (_key != null) NoteInput.Focus(); else if (IsOverviewEmpty) B("Cancel").Focus(); else List.Focus(); };
        SizeChanged += OnSizeChanged;
        ArrangeWorkspace();
        Refresh();
        Texts.Changed += OnLanguageChanged;
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => ArrangeWorkspace();

    private void ArrangeWorkspace()
    {
        Grid populated = this.FindControl<Grid>("BookmarksPopulated")!;
        Border detail = this.FindControl<Border>("BookmarksDetail")!;
        ScrollViewer body = this.FindControl<ScrollViewer>("DialogFrameBody")!;
        bool hasError = this.FindControl<Border>("DialogFrameErrorStrip")?.IsVisible == true;
        Size preferred = WorkspaceMetrics.DialogPreferredSize(DialogSize.L);
        double width = ClientSize.Width > 0 ? ClientSize.Width : double.IsFinite(Width) ? Width : preferred.Width;
        double height = ClientSize.Height > 0 ? ClientSize.Height : double.IsFinite(Height) ? Height : preferred.Height;
        bool stacked = width < 560;
        // Stacked splits 2:3 between list and detail; at short heights (including the 480x400 minimum)
        // the frame body scrolls instead of collapsing the 3-line note onto its label.
        bool scrollBody = stacked ? height < (hasError ? 640 : 560) : height < (hasError ? 560 : 480);
        double listMax = scrollBody
            ? stacked ? Math.Max(84, Math.Floor(Math.Max(0, height - 200) * 0.4)) : Math.Max(160, Math.Floor(Math.Max(0, height - 180)))
            : double.PositiveInfinity;
        double noteMax = scrollBody
            ? Math.Max(96, Math.Floor(Math.Max(0, height - 200) * 0.6))
            : double.PositiveInfinity;
        var layout = (stacked, scrollBody, listMax, noteMax);
        if (_workspaceLayout == layout) return;
        _workspaceLayout = layout;

        body.VerticalScrollBarVisibility = scrollBody ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        populated.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "1.1*,*");
        populated.RowDefinitions = stacked
            ? scrollBody
                ? new RowDefinitions { new RowDefinition(2, GridUnitType.Star) { MaxHeight = listMax }, new RowDefinition(3, GridUnitType.Star) }
                : new RowDefinitions("2*,3*")
            : new RowDefinitions("*");
        List.MaxHeight = listMax;
        NoteInput.MaxHeight = noteMax;
        Grid.SetColumn(detail, stacked ? 0 : 1);
        Grid.SetRow(detail, stacked ? 1 : 0);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        if (_closed) return;
        Title = Texts.T("bookmarks.title");
        this.FindControl<TextBlock>("Intro")!.Text = Texts.T("bookmarks.select");
        TextBlock noteLabel = this.FindControl<TextBlock>("NoteLabel")!;
        noteLabel.Text = Texts.T("bookmarks.note");
        this.FindControl<TextBlock>("BookmarksEmptyText")!.Text = Texts.T("bookmarks.empty");
        AutomationProperties.SetLabeledBy(NoteInput, noteLabel);
        AutomationProperties.SetName(NoteInput, Texts.T("bookmarks.note"));
        AutomationProperties.SetName(List, Title);
        CommandBindings.Apply(B("Save"), "post-bookmarks.save", () => UnavailableReason("post-bookmarks.save"));
        CommandBindings.Apply(B("Remove"), "post-bookmarks.remove", () => UnavailableReason("post-bookmarks.remove"));
        CommandBindings.Apply(B("OpenTarget"), "post-bookmarks.open-target", () => UnavailableReason("post-bookmarks.open-target"));
        B("Reload").Content = Texts.T("bookmarks.retry"); B("Cancel").Content = Texts.T("action.close");
        RenderStatus();
        RowLanguageChanged?.Invoke();
        Refresh();
    }

    // Resolve only materialized list rows. Detached/recycled rows cancel their local reads.
    private Control CreateRow(PostBookmark entry)
    {
        TextBlock availability = new() { Text = Texts.T("bookmarks.loading"), TextWrapping = TextWrapping.Wrap };
        availability.Classes.Add("muted");
        TextBlock anchorStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = entry.TextAnchor != null };
        StackPanel row = new() { Spacing = 4, Margin = new Thickness(4, 8), Children =
        {
            new TextBlock { Text = entry.Key.ToString(), TextWrapping = TextWrapping.Wrap }, availability,
            anchorStatus,
            new TextBlock { Text = Preview(entry.Note), TextWrapping = TextWrapping.Wrap, IsVisible = entry.Note.Length > 0 }
        } };
        string rowStatusKey = "bookmarks.loading";
        object?[] rowStatusArguments = [];
        void RenderRowStatus()
        {
            availability.Text = Texts.T(rowStatusKey, rowStatusArguments);
            if (anchorStatus.IsVisible) anchorStatus.Text = Texts.T("bookmarks.textAttached");
        }
        void SetRowStatus(string key, params object?[] arguments)
        { rowStatusKey = key; rowStatusArguments = arguments; RenderRowStatus(); }
        CancellationTokenSource? current = null;
        int generation = 0;
        async void ResolveRow()
        {
            if (_closed) return;
            current?.Cancel();
            if (_closed) return;
            var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
            current = request;
            int ownGeneration = ++generation;
            bool entered = false;
            ++_activeRowResolves;
            try
            {
                await _rowResolves.WaitAsync(request.Token); entered = true;
                await using ArchiveReader reader = await _owner.OpenArchiveReaderAsync(request.Token);
                PostBookmarkTarget? target = await PostBookmarkTarget.ResolveAsync(reader, entry.Key, request.Token);
                string? title = target == null ? null : await DisplayThreadTitleAsync(target.View, request.Token);
                if (!_closed && !request.IsCancellationRequested && ownGeneration == generation)
                {
                    if (target == null) SetRowStatus("bookmarks.missing");
                    else SetRowStatus("bookmarks.available", title);
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (!_closed && !request.IsCancellationRequested && ownGeneration == generation)
                {
                    if (error is FileNotFoundException) SetRowStatus("bookmarks.missing");
                    else SetRowStatus("bookmarks.failed", error.Message);
                }
            }
            finally
            {
                if (entered) _rowResolves.Release();
                if (ReferenceEquals(current, request)) current = null;
                request.Dispose();
                // Rows and close run on the UI thread. Count waiters as well
                // as admitted reads until their final semaphore use ends.
                if (--_activeRowResolves == 0 && _closed) _rowResolves.Dispose();
            }
        }
        row.AttachedToVisualTree += (_, _) =>
        {
            if (_closed) return;
            AvailabilityChanged += ResolveRow; RowLanguageChanged += RenderRowStatus;
            RenderRowStatus(); ResolveRow();
        };
        row.DetachedFromVisualTree += (_, _) => { AvailabilityChanged -= ResolveRow; RowLanguageChanged -= RenderRowStatus; ++generation; current?.Cancel(); };
        return row;
    }

    private static string Preview(string text)
    {
        // Never split a surrogate pair in the bounded plain-text preview.
        string first = string.Concat(text.EnumerateRunes().Take(100).Select(rune => rune.ToString()));
        return first.Replace('\n', ' ') + (first.Length < text.Length ? "…" : "");
    }
    private void Bind(string name, string id, Func<Task> execute, Func<bool> available, Func<string?> unavailableReason)
    {
        Button button = B(name);
        CommandBindings.Apply(button, id, unavailableReason);
        ToolTip.SetShowOnDisabled(button, true);
        button.Command = new DelegateCommand(async () => await execute(), available);
    }
    private readonly MeowChan.Desktop.Controls.ContextMenuHost _rowMenu;
    /// <summary>The menu host of the bookmark list; read by tests.</summary>
    internal MeowChan.Desktop.Controls.ContextMenuHost? RowMenuHost => _rowMenu;
    /// <summary>The menu of the selected bookmark as it would open now (null without one); also the test seam.</summary>
    internal MeowChan.Desktop.Controls.ContextMenuBuilder? ComposeRowMenu() => _closed || _key == null || _confirming ? null
        : new MeowChan.Desktop.Controls.ContextMenuBuilder().Named(Title ?? string.Empty)
            .Command("post-bookmarks.open-target", () => OpenActions.Start(OpenAsync, "post-bookmarks.open-target"), CanOpen)
            .Section()
            .Command("post-bookmarks.remove", () => _ = RemoveAsync(), CanRemove);
    private bool CanSave => !_closed && !_busy && !_conflicted && !_orphanDraft && _snapshot != null && _key != null && ValidNote;
    private bool CanRemove => !_closed && !_busy && !_conflicted && _snapshot != null && _key != null && _exists;
    private bool CanOpen => !_closed && !_busy && _key != null && _targetAvailable;
    private bool ValidNote
    {
        get { try { PostBookmarkStore.NormalizeNote(NoteInput.Text ?? ""); return true; } catch (ArgumentException) { return false; } }
    }
    private bool IsOverviewEmpty => _snapshot is { Bookmarks.Count: 0 } && _key == null && !_orphanDraft;
    private string? UnavailableReason(string id)
    {
        if (_closed) return null;
        return id switch
        {
            "post-bookmarks.open-target" => CanOpen ? null
                : _busy ? Texts.T("menu.unavailable.busy")
                : _key == null ? Texts.T("bookmarks.select")
                : _statusKey == "bookmarks.loading" ? Texts.T("bookmarks.loading")
                : Texts.T("bookmarks.missing"),
            "post-bookmarks.save" => CanSave ? null
                : _busy ? Texts.T("menu.unavailable.busy")
                : _conflicted ? Texts.T("bookmarks.conflict")
                : _orphanDraft ? Texts.T("bookmarks.removedDraft")
                : _key == null ? Texts.T("bookmarks.select")
                : !ValidNote ? Texts.T("bookmarks.invalidNote")
                : Texts.T("menu.unavailable.target"),
            "post-bookmarks.remove" => CanRemove ? null
                : _busy ? Texts.T("menu.unavailable.busy")
                : _conflicted ? Texts.T("bookmarks.conflict")
                : _key == null ? Texts.T("bookmarks.select")
                : Texts.T("menu.unavailable.target"),
            _ => null
        };
    }
    private void UpdateActionTooltip(string name, string id)
    {
        Button button = B(name);
        string tip = CommandBindings.Tooltip(id, button.IsEnabled ? null : UnavailableReason(id));
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, tip);
    }
    private void Refresh()
    {
        CommandBindings.Refresh(B("Save")); CommandBindings.Refresh(B("Remove")); CommandBindings.Refresh(B("OpenTarget"));
        UpdateActionTooltip("Save", "post-bookmarks.save");
        UpdateActionTooltip("Remove", "post-bookmarks.remove");
        UpdateActionTooltip("OpenTarget", "post-bookmarks.open-target");
        B("Reload").IsEnabled = !_busy; B("Cancel").IsEnabled = !_busy;
        bool empty = IsOverviewEmpty;
        this.FindControl<MeowChan.Desktop.Controls.WorkspaceEmptyState>("BookmarksEmpty")!.IsVisible = empty;
        this.FindControl<Grid>("BookmarksPopulated")!.IsVisible = !empty;
        NoteInput.IsEnabled = !_busy && _key != null; List.IsEnabled = !_busy;
        UpdateStatusHostVisibility();
    }
    private void SetStatus(string? key, params object?[] arguments)
    {
        // A reloaded draft can still show a conflict notice without blocking Save.
        _restoreConflictAfterValidation = key == "bookmarks.invalidNote"
            && (_statusKey == "bookmarks.conflict" || _restoreConflictAfterValidation);
        _actionError = false; _statusKey = key; _statusArguments = arguments; RenderStatus();
    }
    // States that need the user's action are shown in the local error strip between header and body;
    // Status keeps the same text for its existing readers, other states stay in the footer status line.
    private static readonly HashSet<string> ErrorStatusKeys =
        ["bookmarks.failed", "bookmarks.conflict", "bookmarks.invalidNote", "bookmarks.removedDraft"];
    private void RenderStatus()
    {
        StatusText.Text = _statusKey == null ? "" : Texts.T(_statusKey, _statusArguments);
        bool error = _statusKey != null && ErrorStatusKeys.Contains(_statusKey);
        this.FindControl<TextBlock>("StatusError")!.Text = error ? StatusText.Text : "";
        this.FindControl<Border>("DialogFrameErrorStrip")!.IsVisible = error;
        UpdateStatusHostVisibility();
        ArrangeWorkspace();
    }
    private void UpdateStatusHostVisibility()
    {
        bool error = _statusKey != null && ErrorStatusKeys.Contains(_statusKey);
        bool duplicateEmpty = _statusKey == "bookmarks.empty" && IsOverviewEmpty;
        this.FindControl<ScrollViewer>("StatusHost")!.IsVisible = !error && !duplicateEmpty && !string.IsNullOrEmpty(StatusText.Text);
    }
    private void ShowError(Exception error)
    { SetStatus("bookmarks.failed", error.Message); _actionError = true; }
    private void SetAvailabilityStatus(string key, params object?[] arguments)
    {
        // Availability can finish after an edit, conflict or failed write. Its
        // result must not hide the action needed to recover the user's draft.
        if (_conflicted) SetStatus("bookmarks.conflict");
        else if (_orphanDraft) SetStatus("bookmarks.removedDraft");
        else if (!ValidNote) SetStatus("bookmarks.invalidNote");
        else if (!_actionError) SetStatus(key, arguments);
    }

    internal async Task InitializeAsync()
    {
        if (_closed) return;
        await ReloadAsync(false);
        if (!_closed && IsOverviewEmpty) B("Cancel").Focus();
    }
    private async Task ReloadAsync(bool preserveDraft)
    {
        if (_closed || _busy) return;
        _busy = true; Refresh();
        string raw = NoteInput.Text ?? "";
        bool retain = preserveDraft && (Dirty || _conflicted || _orphanDraft);
        bool previouslyExisted = _exists || _orphanDraft;
        int previousIndex = _snapshot?.Bookmarks.ToList().FindIndex(item => item.Key == _key) ?? 0;
        try
        {
            PostBookmarkSnapshot result = await _owner.ReadPostBookmarksAsync(_lifetimeToken);
            if (_closed) return;
            _snapshot = result; _conflicted = false;
            _switching = true; List.ItemsSource = result.Bookmarks; _switching = false;
            _key ??= result.Bookmarks.FirstOrDefault()?.Key;
            bool removed = previouslyExisted && result.Bookmarks.All(item => item.Key != _key);
            if (!retain && removed)
                _key = result.Bookmarks.ElementAtOrDefault(Math.Clamp(previousIndex, 0, Math.Max(0, result.Bookmarks.Count - 1)))?.Key;
            SetEditor(_key);
            if (retain)
            {
                NoteInput.Text = raw;
                _orphanDraft = previouslyExisted && !_exists;
                SetStatus(_orphanDraft ? "bookmarks.removedDraft" : "bookmarks.conflict");
            }
            else SetStatus(removed ? "bookmarks.removedDraft"
                : result.Bookmarks.Count == 0 && _key == null ? "bookmarks.empty" : null);
            // A removed selection may have been replaced by an existing neighbour above.
            // Resolve that new exact key; only retained/orphan drafts stay unavailable.
            if (!retain && _key != null && !_orphanDraft) await ResolveAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _snapshot = null;
            if (!_closed) ShowError(error);
        }
        finally { _busy = false; if (!_closed) Refresh(); }
    }
    private void SelectKey()
    {
        _switching = true;
        List.SelectedItem = _snapshot?.Bookmarks.FirstOrDefault(entry => entry.Key == _key);
        _switching = false;
    }
    private void SetEditor(PostBookmarkKey? key)
    {
        ++_resolveGeneration; _targetAvailable = false; _orphanDraft = false;
        if (key != _key) SetStatus(null); // A failure belongs to its previous exact editor target.
        _key = key;
        PostBookmark? entry = _snapshot?.Bookmarks.FirstOrDefault(item => item.Key == key);
        _exists = entry != null; _original = entry?.Note ?? ""; NoteInput.Text = _original;
        this.FindControl<TextBlock>("Target")!.Text = key?.ToString() ?? "";
        SelectKey(); Refresh();
    }
    internal void InvalidateAvailability()
    {
        if (_closed) return;
        ++_resolveGeneration; _targetAvailable = false; Refresh();
        AvailabilityChanged?.Invoke();
        if (IsVisible) _ = ResolveAsync();
    }
    private async Task ResolveAsync()
    {
        PostBookmarkKey? key = _key;
        if (_closed || key == null) return;
        int generation = ++_resolveGeneration;
        bool IsCurrent() => !_closed && generation == _resolveGeneration && key == _key;
        SetAvailabilityStatus("bookmarks.loading");
        try
        {
            await using ArchiveReader reader = await _owner.OpenArchiveReaderAsync(_lifetimeToken);
            PostBookmarkTarget? target = await PostBookmarkTarget.ResolveAsync(reader, key, _lifetimeToken);
            string? title = target == null ? null : await DisplayThreadTitleAsync(target.View, _lifetimeToken);
            if (!IsCurrent()) return;
            _targetAvailable = target != null;
            if (_targetAvailable) SetAvailabilityStatus("bookmarks.available", title);
            else SetAvailabilityStatus("bookmarks.missing");
        }
        catch (FileNotFoundException) { if (IsCurrent()) SetAvailabilityStatus("bookmarks.missing"); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (IsCurrent()) SetAvailabilityStatus("bookmarks.failed", error.Message); }
        finally { if (IsCurrent()) Refresh(); }
    }

    private async Task<string> DisplayThreadTitleAsync(ArchivedThreadView view, CancellationToken token)
    {
        MediaPostReadingOptions? options = _titleOptions();
        string opening = await Task.Run(() => ThreadTitlePresentation.OpeningText(view, options, token), token);
        return ThreadTitlePresentation.Display(view.Summary.Id, view.Summary.Title, _titleOptions() == options ? opening : null);
    }
    private async Task SaveAsync()
    {
        if (!CanSave) return;
        _busy = true; Refresh();
        try
        {
            PostBookmarkKey key = _key!;
            PostBookmarkSnapshot result = await _owner.SavePostBookmarkAsync(key, NoteInput.Text ?? "", _snapshot!.Revision, _exists, _lifetimeToken);
            if (_closed) return;
            _snapshot = result; _switching = true; List.ItemsSource = result.Bookmarks; _switching = false;
            SetEditor(key); SetStatus("bookmarks.saved");
            // SetEditor invalidates availability. Re-read the exact local target after commit,
            // including the case where an archive deletion made the old availability obsolete.
            await ResolveAsync();
            if (_closed) return;
            List.ScrollIntoView(List.SelectedItem!); List.Focus();
        }
        catch (PostBookmarkConflictException)
        { if (!_closed) { _conflicted = true; SetStatus("bookmarks.conflict"); } }
        catch (Exception error) when (error is not OutOfMemoryException) { if (!_closed) ShowError(error); }
        finally { _busy = false; if (!_closed) Refresh(); }
    }
    private async Task RemoveAsync()
    {
        if (!CanRemove || !await ConfirmAsync(Texts.T("bookmarks.deleteExplain"), Texts.T("bookmarks.remove"))) return;
        _busy = true; Refresh();
        try
        {
            int index = _snapshot!.Bookmarks.ToList().FindIndex(entry => entry.Key == _key);
            PostBookmarkSnapshot result = await _owner.RemovePostBookmarkAsync(_key!, _snapshot.Revision, _lifetimeToken);
            if (_closed) return;
            _snapshot = result; _switching = true; List.ItemsSource = result.Bookmarks; _switching = false;
            SetEditor(result.Bookmarks.ElementAtOrDefault(Math.Min(index, result.Bookmarks.Count - 1))?.Key);
            SetStatus(result.Bookmarks.Count == 0 ? "bookmarks.empty" : null);
            if (_key != null) await ResolveAsync();
            if (_closed) return;
            if (List.SelectedItem != null) { List.ScrollIntoView(List.SelectedItem); List.Focus(); }
            else if (IsOverviewEmpty) B("Cancel").Focus();
            else List.Focus();
        }
        catch (PostBookmarkConflictException)
        { if (!_closed) { _conflicted = true; SetStatus("bookmarks.conflict"); } }
        catch (Exception error) when (error is not OutOfMemoryException) { if (!_closed) ShowError(error); }
        finally { _busy = false; if (!_closed) Refresh(); }
    }
    private async Task OpenAsync()
    {
        if (!CanOpen || !await CanDiscardAsync()) return;
        if (Dirty)
        {
            bool available = _targetAvailable;
            SetEditor(_key); _targetAvailable = available;
        }
        _busy = true; Refresh();
        try
        {
            _overviewOffset = List.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset;
            _overviewOwner = Owner as Window;
            _overviewClientSize = WindowState == WindowState.Normal ? ClientSize : null;
            Hide();
            bool opened = await _open(_key!, _lifetimeToken);
            if (!opened && !_closed) { ShowOverview(); SetStatus("bookmarks.missing"); }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!_closed) { ShowOverview(); ShowError(error); } }
        finally { _busy = false; if (!_closed) Refresh(); }
    }
    private void ShowOverview()
    {
        // Avalonia detaches the native owner when a window is hidden.
        if (_overviewOwner is { IsVisible: true } owner) Show(owner);
        else Show();
        _overviewOwner = null;
        if (_overviewClientSize is not { } clientSize) return;
        _overviewClientSize = null;
        // A remap can make the old client size the new frame size with drawn decorations.
        // Restore the user's client request through the regular monitor fit and window layout.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && IsVisible) DialogFit.Apply(this, clientSize);
        }, DispatcherPriority.Background);
    }

    internal async void ReturnFromReader()
    {
        if (_closed) return;
        ShowOverview(); Activate();
        await ReloadAsync(preserveDraft: true);
        if (_closed) return;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (_closed) return;
        if (_overviewOffset is { } offset && List.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
            scroll.Offset = offset;
        if (IsOverviewEmpty) B("Cancel").Focus();
        else List.Focus();
    }
    internal async Task<bool> PrepareToCloseAsync() => _closed || !_busy && !_confirming && await CanDiscardAsync();

    protected override void OnClosed(EventArgs e)
    {
        _windowClosed = true;
        try { Dispose(); }
        finally { base.OnClosed(e); }
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closed) return;

        // Closing and row continuations share the dispatcher. If any row still
        // owns or waits for a permit, the last continuation disposes the semaphore.
        bool rowsDrained = _activeRowResolves == 0;
        _closed = true;
        SizeChanged -= OnSizeChanged;
        Texts.Changed -= OnLanguageChanged;
        AvailabilityChanged = null;
        RowLanguageChanged = null;
        try { _lifetime.Cancel(); }
        finally
        {
            try
            {
                _lifetime.Dispose();
                if (rowsDrained) _rowResolves.Dispose();
                foreach (IDisposable registration in _registrations) registration.Dispose();
                _registrations.Clear();
                _router.Dispose();
                _rowMenu.Dispose();
            }
            finally
            {
                if (!_windowClosed) Close();
                GC.SuppressFinalize(this);
            }
        }
    }

    internal void CloseForProfileEnd() => Dispose();
    private async Task<bool> CanDiscardAsync() =>
        !_closed && (!Dirty || await ConfirmAsync(Texts.T("bookmarks.discard"), Texts.T("bookmarks.discardConfirm")));
    private async Task RequestCloseAsync()
    {
        if (_closed || _busy || _confirming || !await CanDiscardAsync()) return;
        Dispose();
    }
    private async Task<bool> ConfirmAsync(string explanation, string action)
    {
        if (_closed || _confirming) return false;
        _confirming = true;
        try
        {
            bool accepted = await MeowChan.Desktop.Controls.DialogPrompt.ConfirmAsync(
                this, Title ?? string.Empty, explanation, action, Texts.T("bookmarks.keepEditing"), danger: true);
            return !_closed && accepted;
        }
        finally { _confirming = false; }
    }
}
