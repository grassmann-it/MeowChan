using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record MediaPersonEditorRow(MediaPersonOccurrence? Occurrence, string Label, bool Included);

internal sealed class MediaPersonEditor : Window
{
    private readonly DesktopSessionHost _host;
    private readonly Func<bool> _current;
    private readonly CancellationToken _token;
    private readonly List<(MediaPersonEditorRow Row, CheckBox Box)> _occurrences = new();
    private readonly SearchBox _search = new() { Name = "MediaPersonSearch" };
    private readonly ListBox _results = new() { Name = "MediaPersonResults" };
    private readonly WorkspaceEmptyState _resultsEmpty = WorkspaceEmptyState.Create("MediaPersonResultsEmpty", string.Empty,
        sentenceName: "MediaPersonResultsEmptyText");
    private readonly Button _clearSearch = new() { Name = "MediaPersonClearSearch" };
    private readonly TextBlock _coverage = new() { Name = "MediaPersonCoverage", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    private readonly TextBlock _status = new() { Name = "MediaPersonStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _footerStatus = new() { Name = "MediaPersonFooterStatus", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _new = new() { Name = "MediaPersonNew" };
    private readonly Button _edit = new() { Name = "MediaPersonEdit" };
    private readonly Button _add = new() { Name = "MediaPersonAddMissing" };
    private readonly Button _remove = new() { Name = "MediaPersonRemove" };
    private readonly Button _undo = new() { Name = "MediaPersonUndo" };
    private readonly Button _close = new() { Name = "MediaPersonClose" };
    private readonly TextBox _name = new() { Name = "MediaPersonName", MaxLength = PrivateTagName.MaximumUtf16CodeUnits };
    private readonly TextBox _qualifier = new() { Name = "MediaPersonQualifier", MaxLength = PrivateTagName.MaximumUtf16CodeUnits };
    private readonly TextBox _aliases = new() { Name = "MediaPersonAliases", AcceptsReturn = true, MinHeight = 64, MaxHeight = 104 };
    private readonly TextBlock _nameLabel = new() { Classes = { "workspace-field-label" } };
    private readonly TextBlock _qualifierLabel = new() { Classes = { "workspace-field-label" } };
    private readonly TextBlock _aliasesLabel = new() { Classes = { "workspace-field-label" } };
    private readonly Button _save = new() { Name = "MediaPersonSave" };
    private readonly Button _cancel = new() { Name = "MediaPersonCancel" };
    private readonly StackPanel _form;
    private readonly Control _formCard;
    private readonly Expander _occurrenceExpander = new() { Name = "MediaPersonOccurrencesExpander" };
    private MediaPersonSnapshot? _snapshot;
    private MediaPersonUndo? _lastChange;
    private Guid? _editing;
    private string? _message;
    private bool _busy;
    private bool _closed;
    private bool _stale;

    internal static async Task ShowAsync(Window owner, DesktopSessionHost host, IReadOnlyList<MediaPersonEditorRow> occurrences,
        Func<bool> current, CancellationToken scope = default, bool showOccurrences = true)
    {
        if (!current() || scope.IsCancellationRequested) return;
        MediaPersonSnapshot? snapshot;
        try { snapshot = await Task.Run(host.GetMediaPersonSnapshot, scope); }
        catch (OperationCanceledException) when (scope.IsCancellationRequested) { return; }
        catch (ObjectDisposedException) { return; }
        if (!current() || scope.IsCancellationRequested || !owner.IsVisible) return;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope);
        MediaPersonEditor dialog = new(host, snapshot, occurrences, current, lifetime.Token, showOccurrences);
        dialog.Closed += (_, _) => lifetime.Cancel();
        using CancellationTokenRegistration closeOnScopeEnd = scope.Register(() =>
            Dispatcher.UIThread.Post(() => { if (!dialog._closed) dialog.Close(); }));
        await dialog.ShowDialog(owner);
    }

    internal static MediaPersonEditorRow RowOf(GalleryEntry entry, MediaTagSubject subject, string label) =>
        new(new(MediaTagSubjects.WithoutRegistration(subject), entry.Manifest.Directory, entry.Asset.AssetId), label, true);

    internal static MediaPersonEditorRow[] RowsOf(MediaSelectionTagSession session, Func<MediaTagCandidate, string> describe) =>
        session.Candidates.Select((candidate, index) => new MediaPersonEditorRow(
            candidate.Subject is { } subject ? new(subject, candidate.Entry.Directory, candidate.Entry.AssetId) : null,
            describe(candidate), session.IsChosen(index))).ToArray();

    internal MediaPersonEditor(DesktopSessionHost host, MediaPersonSnapshot? snapshot, IReadOnlyList<MediaPersonEditorRow> rows, Func<bool> current,
        CancellationToken token, bool showOccurrences)
    {
        _host = host;
        _current = current;
        _token = token;
        _snapshot = snapshot;
        Name = "MediaPersonEditor";
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        ScrollViewer.SetHorizontalScrollBarVisibility(_results, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        StackPanel choices = new() { Spacing = 4 };
        foreach (MediaPersonEditorRow row in rows)
        {
            CheckBox box = new()
            {
                Name = "MediaPersonOccurrence:" + _occurrences.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Content = new TextBlock { Text = row.Label, TextWrapping = TextWrapping.Wrap },
                IsEnabled = row.Occurrence != null,
                IsChecked = row.Occurrence != null && row.Included
            };
            AutomationProperties.SetName(box, row.Label);
            box.IsCheckedChanged += (_, _) => RefreshControls();
            choices.Children.Add(box);
            _occurrences.Add((row, box));
        }
        _occurrenceExpander.Content = new ScrollViewer { Content = choices, MaxHeight = 120 };
        _occurrenceExpander.IsVisible = showOccurrences;

        _save.Classes.Add("primary");
        AutomationProperties.SetLiveSetting(_footerStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLabeledBy(_name, _nameLabel);
        AutomationProperties.SetLabeledBy(_qualifier, _qualifierLabel);
        AutomationProperties.SetLabeledBy(_aliases, _aliasesLabel);
        WrapPanel formActions = new() { Classes = { "workspace-actions" } };
        foreach (Control action in DialogFooter.Order(_save, [_cancel])) formActions.Children.Add(action);
        _form = new StackPanel
        {
            IsVisible = false,
            Spacing = WorkspaceMetrics.Space8,
            Children =
            {
                new StackPanel { Classes = { "workspace-field" }, Children = { _nameLabel, _name } },
                new StackPanel { Classes = { "workspace-field" }, Children = { _qualifierLabel, _qualifier } },
                new StackPanel { Classes = { "workspace-field" }, Children = { _aliasesLabel, _aliases } },
                formActions
            }
        };
        _formCard = DialogSections.Section(null, _form);
        _formCard.IsVisible = false;
        _form.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) _formCard.IsVisible = _form.IsVisible;
        };
        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        body.Children.Add(_search);
        body.Children.Add(_results); Grid.SetRow(_results, 1);
        _resultsEmpty.IsVisible = false;
        body.Children.Add(_resultsEmpty); Grid.SetRow(_resultsEmpty, 1);
        StackPanel assignment = new() { Spacing = WorkspaceMetrics.Space4, Children = { _coverage, Actions(_add, _remove, _new, _edit) } };
        body.Children.Add(assignment); Grid.SetRow(assignment, 2);
        body.Children.Add(_formCard); Grid.SetRow(_formCard, 3);
        body.Children.Add(_occurrenceExpander); Grid.SetRow(_occurrenceExpander, 4);
        Control? header = showOccurrences || rows.Count == 0 ? null : DialogSections.Subtitle(rows[0].Label);
        var frame = DialogFrame.Build(header, DialogFrame.Body(body), DialogFooter.Build(_close, status: _footerStatus, leading: [_undo]), DialogFrame.ErrorStrip(_status), fillBody: true);
        DialogWindow.Frame(this, frame, modal: true, captionName: "MediaPersonEditorChrome");

        _search.TextChanged += (_, _) => RefreshResults();
        _results.SelectionChanged += (_, _) => RefreshControls();
        ListRowActions.OnActivate(_results, ActivateSelected);
        _clearSearch.Click += (_, _) => _search.ClearAndFocus();
        _name.KeyDown += OnFormFieldKeyDown;
        _qualifier.KeyDown += OnFormFieldKeyDown;
        _new.Click += (_, _) => OpenForm(null);
        _edit.Click += (_, _) => { if (Selected is { } person) OpenForm(person); };
        _add.Click += async (_, _) => { if (Selected is { } person) await AssignAsync(person.PersonId, null, true); };
        _remove.Click += async (_, _) => { if (Selected is { } person) await AssignAsync(person.PersonId, null, false); };
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => DismissForm();
        _undo.Click += async (_, _) => await UndoAsync();
        _close.Click += (_, _) => Close();
        DialogEscape.Attach(this, tryCancelLocal: () => !_busy && DismissForm(), isBusy: () => _busy);
        Opened += (_, _) => { if (!_search.Focus()) _close.Focus(); };
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnLanguageChanged;
        };
        Texts.Changed += OnLanguageChanged;
        Localize();
        RefreshResults();
    }

    private MediaPerson? Selected => (_results.SelectedItem as PersonResult)?.Person;

    private MediaPersonOccurrence[] Included() => _occurrences
        .Where(item => item.Box.IsChecked == true).Select(item => item.Row.Occurrence).OfType<MediaPersonOccurrence>().ToArray();

    private void RefreshResults(Guid? keep = null)
    {
        keep ??= Selected?.PersonId;
        MediaPerson[] matches = FindMatches(_snapshot, _search.Text);
        PersonResult[] results = matches.Select(person => new PersonResult(person, _snapshot!.Label(person)))
            .OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Person.PersonId).ToArray();
        _results.ItemsSource = results;
        _results.SelectedItem = results.FirstOrDefault(item => item.Person.PersonId == keep);
        RefreshControls();
    }

    internal static MediaPerson[] FindMatches(MediaPersonSnapshot? snapshot, string? search)
    {
        if (snapshot == null) return [];
        if (string.IsNullOrWhiteSpace(search)) return snapshot.Persons.ToArray();
        if (!PrivateTagName.TryCreate(search, out PrivateTagName? term, out _)) return [];
        MediaPerson[] exact = snapshot.Resolve(search).ToArray();
        if (exact.Length != 0) return exact;

        bool Matches(string? value) => PrivateTagName.TryCreate(value, out PrivateTagName? name, out _)
            && name!.Key.Contains(term!.Key, StringComparison.Ordinal);

        return snapshot.Persons.Where(person => Matches(person.DisplayName) || person.Aliases.Any(Matches)).ToArray();
    }

    private void RefreshControls()
    {
        bool ready = _snapshot != null && !_busy && !_stale;
        bool browsing = ready && !_form.IsVisible;
        int available = _occurrences.Count(item => item.Row.Occurrence != null);
        MediaPersonOccurrence[] included = Included();
        MediaPerson? selected = Selected;
        int carried = selected == null || _snapshot == null ? 0
            : included.Count(item => _snapshot.Carries(selected.PersonId, item.Subject));

        _search.IsEnabled = _results.IsEnabled = browsing;
        _new.IsEnabled = browsing && included.Length > 0;
        _edit.IsEnabled = browsing && selected != null;
        _add.IsEnabled = browsing && selected != null && carried < included.Length;
        _remove.IsEnabled = browsing && selected != null && carried > 0;
        _form.IsEnabled = ready;
        _save.IsEnabled = _editing != null || included.Length > 0;
        _undo.IsEnabled = browsing && _lastChange != null;
        _close.IsEnabled = !_busy;
        foreach (var item in _occurrences)
            item.Box.IsEnabled = ready && item.Row.Occurrence != null;

        bool empty = _snapshot != null && _results.ItemCount == 0;
        bool filteredEmpty = empty && !string.IsNullOrWhiteSpace(_search.Text);
        if (empty)
            _resultsEmpty.Show(Texts.T(filteredEmpty ? "archive.noResults" : "readerThreadInfo.empty"), filteredEmpty ? _clearSearch : null);
        _resultsEmpty.IsVisible = empty;
        _results.IsVisible = !empty;
        _clearSearch.IsEnabled = browsing;

        _occurrenceExpander.Header = Texts.T("media.selection.tag.occurrences", included.Length, _occurrences.Count);
        _coverage.IsVisible = selected != null && included.Length > 0;
        _coverage.Text = Texts.T(carried == 0 ? "media.persons.none" : carried == included.Length ? "media.persons.all" : "media.persons.some");
        string error = _snapshot == null ? Texts.T("media.persons.unavailable")
            : _message != null ? Texts.T(_message) : string.Empty;
        _status.Text = error;
        _status.IsVisible = error.Length > 0;
        string note = error.Length == 0 && included.Length == 0 ? Texts.T("media.persons.noTargets") : string.Empty;
        _footerStatus.Text = note;
        _footerStatus.IsVisible = note.Length > 0;
        _occurrenceExpander.IsEnabled = available > 0;
    }

    private void ActivateSelected()
    {
        if (Selected is not { } person) return;
        if (_add.IsEnabled) OpenActions.Start(() => AssignAsync(person.PersonId, null, true), "media.persons.assign");
        else if (_edit.IsEnabled) OpenForm(person);
    }

    private void OnFormFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Enter or Key.Return) || e.KeyModifiers != KeyModifiers.None
            || !_form.IsVisible || !_save.IsEffectivelyEnabled || FieldIsComposing(sender))
            return;
        e.Handled = true;
        OpenActions.Start(SaveAsync, "media.persons.save");
    }

    private static bool FieldIsComposing(object? field) => field is Visual visual
        && visual.GetSelfAndVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    private void OpenForm(MediaPerson? person)
    {
        _editing = person?.PersonId;
        _name.Text = person?.DisplayName ?? string.Empty;
        _qualifier.Text = person?.Qualifier ?? string.Empty;
        _aliases.Text = person == null ? string.Empty : string.Join(Environment.NewLine, person.Aliases);
        _form.IsVisible = true;
        _occurrenceExpander.IsExpanded = false;
        _message = null;
        SetSaveLabel();
        RefreshControls();
        _name.Focus();
    }

    private bool DismissForm()
    {
        if (!_form.IsVisible) return false;
        _form.IsVisible = false;
        _message = null;
        RefreshControls();
        Control origin = _editing == null ? _new : _edit;
        if (!origin.Focus() && !_search.Focus()) _close.Focus();
        return true;
    }

    private async Task SaveAsync()
    {
        if (!_form.IsVisible || !_save.IsEffectivelyEnabled) return;
        string? qualifier = string.IsNullOrWhiteSpace(_qualifier.Text) ? null : _qualifier.Text;
        string[] aliases = (_aliases.Text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(item => !string.IsNullOrWhiteSpace(item)).ToArray();
        if (!PrivateTagName.TryCreate(_name.Text, out PrivateTagName? name, out _) ||
            qualifier != null && !PrivateTagName.TryCreate(qualifier, out _, out _) ||
            aliases.Any(alias => !PrivateTagName.TryCreate(alias, out _, out _)))
        {
            _message = "media.persons.invalidName";
            RefreshControls();
            return;
        }

        MediaPerson person = new(_editing ?? Guid.NewGuid(), name!.Display, qualifier, aliases);
        if (_editing == null) await AssignAsync(person.PersonId, person, true);
        else if (_snapshot is { } snapshot)
            await WriteAsync(() => _host.UpdateMediaPersonAsync(person, snapshot.Revision, _current, _token),
                commit =>
                {
                    if (commit.Changed) _lastChange = null;
                    FinishForm();
                }, person.PersonId);
    }

    private async Task AssignAsync(Guid id, MediaPerson? create, bool assigned)
    {
        if (_snapshot is not { } snapshot) return;
        MediaPersonOccurrence[] confirmed = Included().Select(item => item.Freeze(snapshot)).ToArray();
        if (confirmed.Length == 0) return;
        await WriteAsync(() => _host.SetMediaPersonAsync(id, create, confirmed, assigned, snapshot.Revision, _current, _token),
            commit =>
            {
                _lastChange = MediaPersonUndo.For(commit, confirmed) ?? _lastChange;
                if (create != null) FinishForm();
            }, id);
    }

    private void FinishForm()
    {
        _form.IsVisible = false;
        _search.Text = string.Empty;
    }

    private async Task UndoAsync()
    {
        if (_lastChange is not { } undo) return;
        await WriteAsync(() => _host.UndoMediaPersonAsync(undo, _current, _token), _ => _lastChange = null, Selected?.PersonId);
    }

    private async Task WriteAsync(Func<Task<MediaPersonCommit>> write, Action<MediaPersonCommit> completed, Guid? selectedId)
    {
        if (_busy || _stale || _token.IsCancellationRequested) return;
        _busy = true;
        _message = null;
        RefreshControls();
        try
        {
            MediaPersonCommit commit = await write();
            if (_closed) return;
            _snapshot = commit.Snapshot;
            completed(commit);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (InvalidDataException)
        {
            _snapshot = null;
        }
        catch (PrivateTagStoreException error)
        {
            _stale = error.Error is PrivateTagStoreError.StaleRevision or PrivateTagStoreError.StaleTarget
                or PrivateTagStoreError.TargetUnavailable or PrivateTagStoreError.UnknownTag;
            _message = _stale ? "media.persons.conflict" : error.Error == PrivateTagStoreError.InvalidName
                ? "media.persons.invalidName" : "media.persons.failed";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            _message = "media.persons.failed";
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                RefreshResults(selectedId);
                Control focus = _form.IsVisible ? _name : _results;
                if (!focus.IsKeyboardFocusWithin && !focus.Focus()) _close.Focus();
            }
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) { Localize(); RefreshControls(); }
    });

    private void Localize()
    {
        Title = Texts.T("media.persons.title");
        _search.PlaceholderText = Texts.T("media.persons.search");
        AutomationProperties.SetName(_search, _search.PlaceholderText);
        AutomationProperties.SetName(_results, Title);
        _new.Content = Texts.T("media.persons.new");
        _edit.Content = Texts.T("media.persons.editDetails");
        _add.Content = Texts.T("media.persons.addMissing");
        _remove.Content = Texts.T("media.persons.remove");
        _undo.Content = Texts.T("media.persons.undo");
        _close.Content = Texts.T("action.close");
        _cancel.Content = Texts.T("action.cancel");
        string clearSearch = Texts.T("search.clear");
        _clearSearch.Content = clearSearch;
        AutomationProperties.SetName(_clearSearch, clearSearch);
        Label(_name, _nameLabel, "media.persons.name");
        Label(_qualifier, _qualifierLabel, "media.persons.qualifier");
        Label(_aliases, _aliasesLabel, "media.persons.aliases");
        SetSaveLabel();
    }

    private void SetSaveLabel() => _save.Content = Texts.T(_editing == null ? "media.persons.create" : "settings.save");

    private static void Label(TextBox field, TextBlock label, string key)
    {
        label.Text = Texts.T(key);
        AutomationProperties.SetName(field, label.Text);
    }

    private static WrapPanel Actions(params Button[] buttons)
    {
        WrapPanel panel = new() { Classes = { "workspace-tool-group" } };
        panel.Children.AddRange(buttons);
        return panel;
    }

    private sealed record PersonResult(MediaPerson Person, string Label)
    {
        public override string ToString() => Label;
    }
}
