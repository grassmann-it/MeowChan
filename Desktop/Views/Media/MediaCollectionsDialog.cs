using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

[SuppressMessage("Design", "CA1001", Justification = "Closed disposes the row menu at the end of the window lifetime.")]
internal sealed class MediaCollectionsDialog : Window
{
    private readonly DialogContentSize _contentSize = new();
    private enum Edit { None, Save, Rename, Replace, Delete }

    private readonly MediaCollectionStore _store;
    private readonly MediaCollectionDefinition? _currentFilters;
    private readonly string? _saveDisabledReason;
    private readonly CancellationToken _lifetime;
    private readonly bool _checkingDrop;
    private readonly Func<MediaCollectionDefinition, string> _describe;
    private readonly ListBox _list = new();
    private readonly ContextMenuHost _rowMenu;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty;
    private readonly TextBlock _prompt = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _name = new() { MaxLength = 240 };
    private readonly StackPanel _editor = new() { Spacing = WorkspaceMetrics.Space8, IsVisible = false };
    private readonly Border _footer = new() { Classes = { "workspace-dialog-footer" } };
    private readonly TextBlock _error = new() { Name = "MediaCollectionsError", TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _manage = new() { Name = "MediaCollectionsManage", Classes = { "workspace-tool-group" } };
    private bool _languageSubscribed;
    private readonly Button _save = IconButtons.WithText(Action("SaveCurrent", "media.collections.saveCurrent"), "save");
    private readonly Button _open = IconButtons.WithText(Action("Open", "media.collections.open"), "search");
    private readonly Button _rename = IconButtons.WithText(Action("Rename", "media.collections.rename"), "edit-2");
    private readonly ScrollViewer _comparison = new() { IsVisible = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _replace = IconButtons.WithText(Action("Replace", "media.collections.replace"), "refresh-cw");
    private readonly Button _delete = IconButtons.WithText(Action("Delete", "media.collections.delete"), "x-circle");
    private readonly Button _close = Action("Close", "action.close");
    private readonly Button _cancel = Action("Cancel", "action.cancel");
    private readonly Button _confirm = Action("Confirm", "settings.save");
    private MediaCollectionSnapshot? _snapshot;
    private Edit _edit;
    private bool? _footerBrowsing;
    private Guid? _editId;
    private bool _busy;
    private bool _closed;

    internal MediaCollectionsDialog(MediaCollectionStore store, MediaCollectionDefinition? currentFilters, string? saveDisabledReason,
        CancellationToken lifetime, Func<MediaCollectionDefinition, string> describe, bool checkingDrop = false)
    {
        (_store, _currentFilters, _saveDisabledReason, _lifetime, _describe) = (store, currentFilters, saveDisabledReason, lifetime, describe);
        _checkingDrop = checkingDrop;
        Title = Texts.T(checkingDrop ? "drop.collection.check" : "media.collections.title");
        _empty = WorkspaceEmptyState.Create("MediaCollectionsEmpty",
            Texts.T(checkingDrop ? "drop.collection.empty" : "media.collections.empty"), sentenceName: "MediaCollectionsEmptyText");
        Identify(this, "Dialog", Title);
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        Identify(_list, "List", Title);
        _list.ItemTemplate = new FuncDataTemplate<SavedMediaCollection>((item, _) => BuildCollectionRow(item));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        Identify(_editor, "Editor", Title);
        Identify(_status, "Status", Title);
        Identify(_prompt, "Prompt", Title);
        Identify(_name, "Name", Texts.T("media.collections.name"));
        _name.Watermark = Texts.T("media.collections.name");
        _open.Classes.Add("primary");
        _confirm.Classes.Add("primary");
        _close.Classes.Add("subtle");
        _cancel.Classes.Add("subtle");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        if (saveDisabledReason is not null)
        {
            ToolTip.SetTip(_save, saveDisabledReason);
            ToolTip.SetShowOnDisabled(_save, true);
            AutomationProperties.SetHelpText(_save, saveDisabledReason);
            ToolTip.SetTip(_replace, saveDisabledReason);
            ToolTip.SetShowOnDisabled(_replace, true);
            AutomationProperties.SetHelpText(_replace, saveDisabledReason);
        }
        _editor.Children.Add(_prompt);
        _editor.Children.Add(_name);
        _delete.Classes.Add("danger");
        AutomationProperties.SetAutomationId(_manage, _manage.Name!);
        AutomationProperties.SetAutomationId(_error, _error.Name!);
        foreach (Button manage in new[] { _save, _rename, _replace, _delete }) _manage.Children.Add(manage);
        // The managing actions sit with the list they act on; the footer keeps only status, Close/Cancel and Open/Confirm.
        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        body.Children.Add(_manage);
        foreach (Control stage in new Control[] { _list, _empty, _comparison }) { Grid.SetRow(stage, 1); body.Children.Add(stage); }
        _empty.IsVisible = false;
        Grid.SetRow(_editor, 2);
        body.Children.Add(_editor);
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), _footer,
            errorStrip: DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        DialogEscape.Attach(this, () =>
        {
            if (_edit == Edit.None || _busy) return false;
            EndEdit();
            return true;
        }, isBusy: () => _busy);
        _save.Click += (_, _) => BeginEdit(Edit.Save);
        _rename.Click += (_, _) => BeginEdit(Edit.Rename);
        _replace.Click += (_, _) => BeginEdit(Edit.Replace);
        _delete.Click += (_, _) => BeginEdit(Edit.Delete);
        _cancel.Click += (_, _) => EndEdit();
        _close.Click += (_, _) => Close();
        _open.Click += (_, _) => OpenSelected();
        _confirm.Click += async (_, _) => await CommitAsync();
        _list.SelectionChanged += (_, _) => RefreshActions();
        _name.TextChanged += (_, _) => RefreshActions();
        ListRowActions.OnActivate(_list, OpenSelected);
        _rowMenu = ListRowActions.AttachMenu(_list, ComposeRowMenu);
        Opened += async (_, _) => await ReadAsync();
        Texts.Changed += OnLanguageChanged;
        _languageSubscribed = true;
        Closed += (_, _) =>
        {
            if (_languageSubscribed) { Texts.Changed -= OnLanguageChanged; _languageSubscribed = false; }
            _closed = true;
            _rowMenu.Dispose();
        };
        SetStatus(Texts.T("savedSearch.working"));
        RefreshActions();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Localize();
    });

    private void Localize()
    {
        Title = Texts.T(_checkingDrop ? "drop.collection.check" : "media.collections.title");
        AutomationProperties.SetName(this, Title);
        AutomationProperties.SetName(_list, Title);
        _name.Watermark = Texts.T("media.collections.name");
        AutomationProperties.SetName(_name, _name.Watermark);
        _empty.Show(Texts.T(_checkingDrop ? "drop.collection.empty" : "media.collections.empty"));
        Relabel(_save, "media.collections.saveCurrent");
        Relabel(_open, "media.collections.open");
        Relabel(_rename, "media.collections.rename");
        Relabel(_replace, "media.collections.replace");
        Relabel(_delete, "media.collections.delete");
        Relabel(_close, "action.close");
        Relabel(_cancel, "action.cancel");
        if (_edit == Edit.None) Relabel(_confirm, "settings.save");
        if (_snapshot is { } snapshot) ShowSnapshot(snapshot, Selected?.Id);
        RefreshActions();
    }

    private static void Relabel(Button button, string key)
    {
        string label = Texts.T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
    }

    internal ContextMenuHost RowMenuHost => _rowMenu;

    internal ContextMenuBuilder? ComposeRowMenu()
    {
        if (_closed || _busy || _edit != Edit.None || _snapshot is null || Selected is null || _lifetime.IsCancellationRequested)
            return null;
        var menu = new ContextMenuBuilder()
            .Named(Title ?? string.Empty)
            .Item("media.collections.open", Texts.T("media.collections.open"), OpenSelected,
                available: _open.IsEnabled, icon: "search");
        if (_checkingDrop) return menu;
        return menu.Section()
            .Item("media.collections.rename", Texts.T("media.collections.rename"), () => BeginEdit(Edit.Rename),
                available: _rename.IsEnabled, icon: "edit-2")
            .Item("media.collections.replace", Texts.T("media.collections.replace"), () => BeginEdit(Edit.Replace),
                available: _replace.IsEnabled, reason: _replace.IsEnabled ? null : _saveDisabledReason, icon: "refresh-cw")
            .Section()
            .Item("media.collections.delete", Texts.T("media.collections.delete"), () => BeginEdit(Edit.Delete),
                available: _delete.IsEnabled, icon: "x-circle", dangerous: true);
    }

    private Control BuildCollectionRow(SavedMediaCollection? item)
    {
        string name = item?.Name ?? string.Empty;
        string detail = item is null ? string.Empty : _describe(item.Definition) ?? string.Empty;
        string preview = FormatCollectionPreview(detail);
        TextBlock title = new() { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        StackPanel panel = new()
        {
            Spacing = WorkspaceMetrics.Space2,
            Margin = new Thickness(0, WorkspaceMetrics.Space2),
            Children = { title }
        };
        if (preview.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Name = "MediaCollectionsItemDescription",
                Text = preview,
                Classes = { "workspace-meta" },
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        AutomationProperties.SetName(panel, preview.Length > 0 ? name + ". " + preview : name);
        ToolTip.SetTip(panel, detail.Length > 0 ? name + "\n" + detail : name);
        return panel;
    }

    private static string FormatCollectionPreview(string detail) => string.IsNullOrWhiteSpace(detail)
        ? string.Empty
        : string.Join(" · ", detail.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static Button Action(string suffix, string key)
    {
        string label = Texts.T(key);
        Button button = new() { Content = label };
        Identify(button, suffix, label);
        return button;
    }

    private static void Identify(Control control, string suffix, string label)
    {
        control.Name = "MediaCollections" + suffix;
        AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetName(control, label);
    }

    private SavedMediaCollection? Selected => _list.SelectedItem as SavedMediaCollection;

    private void OpenSelected()
    {
        if (!_lifetime.IsCancellationRequested && _open.IsEnabled && Selected is { } selected) Close(selected.Definition);
    }

    private void BeginEdit(Edit edit)
    {
        if (_checkingDrop || _snapshot is null || _busy || _edit != Edit.None || _lifetime.IsCancellationRequested) return;
        SavedMediaCollection? selected = Selected;
        if (edit == Edit.Save ? _currentFilters is null : selected is null) return;
        if (edit == Edit.Replace && _currentFilters is null) return;
        _edit = edit;
        _editId = edit == Edit.Save ? null : selected?.Id;
        _prompt.Text = edit switch
        {
            Edit.Rename => Texts.T("savedSearch.prompt.Rename", selected!.Name),
            Edit.Delete => Texts.T("media.collections.deletePrompt", selected!.Name),
            Edit.Replace => Texts.T("media.collections.replacePrompt", selected!.Name),
            _ => Texts.T("media.collections.savePrompt")
        };
        _name.Text = edit == Edit.Rename ? selected!.Name : string.Empty;
        if (edit == Edit.Replace)
        {
            _comparison.Content = new StackPanel
            {
                Spacing = WorkspaceMetrics.Space8,
                Children =
                {
                    DefinitionHeading("media.collections.before"),
                    DefinitionText(_describe(selected!.Definition)),
                    DefinitionHeading("media.collections.after"),
                    DefinitionText(_describe(_currentFilters!))
                }
            };
            _comparison.Offset = default;
        }
        string confirm = Texts.T(edit switch
        {
            Edit.Delete => "media.collections.deleteConfirm",
            Edit.Replace => "media.collections.replaceConfirm",
            _ => "settings.save"
        });
        _confirm.Content = confirm;
        AutomationProperties.SetName(_confirm, confirm);
        _confirm.Classes.Set("danger", edit == Edit.Delete);
        _confirm.Classes.Set("primary", edit != Edit.Delete);
        SetStatus(null);
        RefreshActions();
        if (edit is Edit.Delete or Edit.Replace) _cancel.Focus();
        else { _name.Focus(); _name.SelectAll(); }
    }

    private static TextBlock DefinitionHeading(string key) =>
        new() { Text = Texts.T(key), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };

    private static TextBlock DefinitionText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private void EndEdit()
    {
        _edit = Edit.None;
        _editId = null;
        _comparison.Content = null;
        SetStatus(null);
        RefreshActions();
        FocusList();
    }

    private void ShowSnapshot(MediaCollectionSnapshot snapshot, Guid? selection)
    {
        _snapshot = snapshot;
        SavedMediaCollection[] searches = snapshot.Searches.OrderBy(search => search.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _list.ItemsSource = searches;
        _list.SelectedItem = searches.FirstOrDefault(search => search.Id == selection) ?? searches.FirstOrDefault();
    }

    private async Task ReadAsync()
    {
        _busy = true;
        RefreshActions();
        try
        {
            MediaCollectionSnapshot snapshot = await _store.ReadAsync(_lifetime);
            if (_closed) return;
            ShowSnapshot(snapshot, selection: null);
            EndEdit();
        }
        catch (Exception error) when (IsReadError(error)) { if (!_closed) SetError(Texts.T("media.collections.failed")); }
        finally { _busy = false; if (!_closed) { RefreshActions(); FocusList(); } }
    }

    private async Task CommitAsync()
    {
        if (_snapshot is not { } expected || !_confirm.IsEnabled || _closed || _lifetime.IsCancellationRequested) return;
        string name = _name.Text ?? string.Empty;
        Guid? edited = _editId;
        _busy = true;
        SetStatus(Texts.T("savedSearch.working"));
        RefreshActions();
        try
        {
            MediaCollectionSnapshot snapshot = _edit switch
            {
                Edit.Save => await _store.CreateAsync(expected, name, _currentFilters!, _lifetime),
                Edit.Rename => await _store.RenameAsync(expected, edited!.Value, name, _lifetime),
                Edit.Replace => await _store.ReplaceDefinitionAsync(expected, edited!.Value, _currentFilters!, _lifetime),
                Edit.Delete => await _store.DeleteAsync(expected, edited!.Value, _lifetime),
                _ => throw new InvalidOperationException("No collection edit is active.")
            };
            if (_closed) return;
            if (_edit == Edit.Save) edited = snapshot.Searches.Last().Id;
            string message = Texts.T(_edit == Edit.Delete ? "media.collections.deleted" : "savedSearch.saved");
            ShowSnapshot(snapshot, edited);
            EndEdit();
            SetStatus(message);
        }
        catch (MediaCollectionRevisionException changed)
        {
            if (_closed) return;
            bool deleted = edited.HasValue && !changed.Snapshot.Searches.Any(search => search.Id == edited.Value);
            ShowSnapshot(changed.Snapshot, edited);
            if (_edit == Edit.Replace)
            {
                if (deleted) _list.SelectedItem = null;
                EndEdit();
            }
            SetError(Texts.T(deleted ? "media.collections.conflictDeleted" : "savedSearch.conflict"));
        }
        catch (InvalidDataException error) when (PrivateStoreLimit.TryDescribe(error, out _, out long limit))
        {
            if (!_closed) SetError(Texts.T("media.collections.limit", limit));
        }
        catch (Exception error) when (IsReadError(error)) { if (!_closed) SetError(Texts.T("media.collections.failed")); }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                RefreshActions();
                if (_edit == Edit.None) FocusList();
                else if (_edit is Edit.Save or Edit.Rename) _name.Focus();
            }
        }
    }

    private static bool IsReadError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or OperationCanceledException or OverflowException;

    private void RefreshActions()
    {
        bool browsing = _edit == Edit.None;
        bool ready = !_busy && !_lifetime.IsCancellationRequested && _snapshot is not null;
        bool empty = browsing && _snapshot is not null && _list.ItemCount == 0;
        if (ready) _contentSize.Empty(this, empty);
        _editor.IsVisible = !browsing;
        _comparison.IsVisible = _edit == Edit.Replace;
        _empty.IsVisible = empty;
        _list.IsVisible = !_comparison.IsVisible && !empty;
        _list.IsEnabled = browsing && ready;
        _manage.IsVisible = browsing;
        _open.IsVisible = _close.IsVisible = browsing;
        _save.IsVisible = _rename.IsVisible = _replace.IsVisible = _delete.IsVisible = browsing && !_checkingDrop;
        _cancel.IsVisible = _confirm.IsVisible = !browsing;
        _name.IsVisible = _edit is Edit.Save or Edit.Rename;
        _name.IsEnabled = ready;
        _save.IsEnabled = browsing && ready && _currentFilters is not null;
        _open.IsEnabled = browsing && ready && Selected is not null;
        _rename.IsEnabled = _delete.IsEnabled = !_checkingDrop && _open.IsEnabled;
        _replace.IsEnabled = !_checkingDrop && _open.IsEnabled && _currentFilters is not null;
        _cancel.IsEnabled = !_busy;
        _confirm.IsEnabled = ready && !browsing && (!_name.IsVisible || ValidName())
            && (_editId is not { } id || _snapshot!.Searches.Any(search => search.Id == id));
        _confirm.IsDefault = _name.IsVisible;

        if (_footerBrowsing != browsing)
        {
            if (browsing)
                DialogFooter.Fill(_footer, primary: _open, secondary: [_close], status: _status);
            else
                DialogFooter.Fill(_footer, primary: _confirm, secondary: [_cancel], status: _status);
            _footerBrowsing = browsing;
        }
    }

    private bool ValidName()
    {
        try { _ = SavedArchiveSearchStore.ValidateName(_name.Text ?? string.Empty); return true; }
        catch (ArgumentException) { return false; }
    }

    private void FocusList()
    {
        if (_list.ItemCount > 0) _list.Focus();
        else if (_save.IsEnabled) _save.Focus();
        else _close.Focus();
    }

    private void SetError(string text)
    {
        _status.Text = null;
        _status.IsVisible = false;
        _error.Text = text;
    }

    private void SetStatus(string? text)
    {
        _error.Text = null;
        _status.Text = text;
        _status.IsVisible = !string.IsNullOrEmpty(text);
    }
}
