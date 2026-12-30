using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed class SavedFilterDialog : Window
{
    private readonly CancellationToken _lifetime;
    private readonly ListBox _list = new() { Name = "SavedFilterList" };
    private readonly TextBox _name = new() { Name = "SavedFilterName", MaxLength = SavedFilterStore.MaximumNameLength };
    private readonly Button _save = new() { Name = "SavedFilterSave" };
    private readonly Button _delete = new() { Name = "SavedFilterDelete" };
    private readonly Button _load = new() { Name = "SavedFilterLoad" };
    private readonly TextBlock _error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("SavedFilterEmpty", string.Empty, sentenceName: "SavedFilterEmptyText");
    private bool _busy;
    private bool _closed;

    internal SavedFilterDialog(SavedFilterSnapshot snapshot,
        Func<string, CancellationToken, Task<SavedFilterSnapshot>>? save,
        Func<Guid, CancellationToken, Task<SavedFilterSnapshot>> delete,
        Func<SavedFilter, bool> load, CancellationToken lifetime)
    {
        _lifetime = lifetime;
        Name = "SavedFilterDialog";
        Title = Texts.T("media.savedFilters.title");
        DialogWindow.Configure(this, DialogSize.M, modal: true);

        _list.ItemTemplate = new FuncDataTemplate<SavedFilter>((filter, _) =>
        {
            var text = new TextBlock { Text = filter?.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            if (!string.IsNullOrEmpty(filter?.Name)) ToolTip.SetTip(text, filter.Name);
            return text;
        });
        _list.ItemsSource = snapshot.Filters;
        AutomationProperties.SetName(_list, Title);

        _name.Watermark = Texts.T("media.savedFilters.placeholder");
        AutomationProperties.SetName(_name, Texts.T("media.savedFilters.placeholder"));
        _save.Content = Texts.T("media.savedFilters.save");
        _delete.Content = Texts.T("media.savedFilters.delete");
        _load.Content = Texts.T("media.savedFilters.load");
        _load.Classes.Add("primary");
        _delete.Classes.Add("danger");

        TextBlock saveLabel = new() { Text = Texts.T("media.savedFilters.save"), Classes = { "workspace-field-label" } };
        AutomationProperties.SetLabeledBy(_name, saveLabel);

        Grid body = new() { RowDefinitions = new("*,Auto"), RowSpacing = WorkspaceMetrics.Space12 };
        body.Children.Add(_list); Grid.SetRow(_list, 0);
        _empty.IsVisible = snapshot.Filters.Count == 0;
        body.Children.Add(_empty); Grid.SetRow(_empty, 0);

        if (save is not null)
        {
            Grid editor = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
            editor.Children.Add(_name);
            Grid.SetColumn(_save, 1);
            editor.Children.Add(_save);

            StackPanel saveField = new() { Spacing = WorkspaceMetrics.Space4, Children = { saveLabel, editor } };
            Control saveSection = DialogSections.Section(null, saveField);
            body.Children.Add(saveSection); Grid.SetRow(saveSection, 1);

            _save.Click += async (_, _) =>
            {
                if (await ChangeAsync(token => save(_name.Text ?? string.Empty, token))) _name.Text = string.Empty;
            };
            _name.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _save.IsEnabled)
                {
                    e.Handled = true;
                    if (await ChangeAsync(token => save(_name.Text ?? string.Empty, token))) _name.Text = string.Empty;
                }
            };
        }

        else
        {
            // Without a saveable view (an album, checked media, a fixed set) the editor is gone: say why instead of leaving a bare list.
            TextBlock why = new()
            {
                Name = "SavedFilterSaveUnavailable", Text = Texts.T("media.savedFilters.saveUnavailable"),
                TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" }
            };
            body.Children.Add(why); Grid.SetRow(why, 1);
        }

        Button close = new() { Name = "SavedFilterClose", Content = Texts.T("action.close") };
        close.Classes.Add("subtle");
        close.Click += (_, _) => Close();
        _list.SelectionChanged += (_, _) => RefreshActions();
        _name.TextChanged += (_, _) =>
        {
            RefreshActions();
            if (!string.IsNullOrWhiteSpace(_error.Text)) _error.Text = string.Empty;
        };
        _load.Click += (_, _) => OpenSelected();
        _list.DoubleTapped += (_, _) => OpenSelected();
        _delete.Click += async (_, _) =>
        {
            if (_list.SelectedItem is SavedFilter selected) await ChangeAsync(token => delete(selected.Id, token));
        };
        Closing += (_, args) => args.Cancel = _busy && !_lifetime.IsCancellationRequested;
        Closed += (_, _) => _closed = true;

        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(_load, [close], leading: [_delete]), DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        DialogEscape.Attach(this, () => false, isBusy: () => _busy);
        SetListStatus(snapshot);
        RefreshActions();

        void OpenSelected()
        {
            if (_busy || _list.SelectedItem is not SavedFilter selected) return;
            if (load(selected)) Close();
            else _error.Text = Texts.T("media.savedFilters.loadFailed");
        }
    }

    private void RefreshActions()
    {
        _load.IsEnabled = _delete.IsEnabled = !_busy && _list.SelectedItem is SavedFilter;
        _name.IsEnabled = !_busy;
        _save.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_name.Text);
    }

    private void SetListStatus(SavedFilterSnapshot snapshot)
    {
        bool empty = snapshot.Filters.Count == 0;
        _empty.Show(Texts.T("media.savedFilters.empty"));
        _empty.IsVisible = empty;
        _list.IsVisible = !empty;
    }

    private async Task<bool> ChangeAsync(Func<CancellationToken, Task<SavedFilterSnapshot>> change)
    {
        if (_busy || _lifetime.IsCancellationRequested) return false;
        _busy = true;
        RefreshActions();
        try
        {
            SavedFilterSnapshot snapshot = await change(_lifetime);
            if (_closed) return false;
            _list.ItemsSource = snapshot.Filters;
            SetListStatus(snapshot);
            _error.Text = string.Empty;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (SavedFilterStoreException error)
        {
            string key = error.Error switch
            {
                SavedFilterStoreError.DuplicateName => "media.savedFilters.duplicate",
                SavedFilterStoreError.InvalidName => "media.savedFilters.invalidName",
                SavedFilterStoreError.LimitReached => "media.savedFilters.limit",
                _ => "media.savedFilters.writeFailed"
            };
            _error.Text = Texts.T(key);
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            _error.Text = Texts.T("media.savedFilters.writeFailed");
            return false;
        }
        finally
        {
            _busy = false;
            if (!_closed) RefreshActions();
        }
    }
}
