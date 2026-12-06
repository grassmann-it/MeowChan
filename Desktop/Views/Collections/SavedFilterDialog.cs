using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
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
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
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
        _list.ItemTemplate = new FuncDataTemplate<SavedFilter>((filter, _) => new TextBlock { Text = filter?.Name });
        _list.ItemsSource = snapshot.Filters;
        AutomationProperties.SetName(_list, Title);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _name.Watermark = Texts.T("media.savedFilters.placeholder");
        AutomationProperties.SetName(_name, Texts.T("media.savedFilters.placeholder"));
        _save.Content = Texts.T("media.savedFilters.save");
        _delete.Content = Texts.T("media.savedFilters.delete");
        _load.Content = Texts.T("media.savedFilters.load");

        Grid body = new() { Margin = new Thickness(16, 0), RowDefinitions = new("*,Auto"), RowSpacing = 8 };
        body.Children.Add(_list);
        if (save is not null)
        {
            Grid editor = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
            editor.Children.Add(_name);
            Grid.SetColumn(_save, 1);
            editor.Children.Add(_save);
            Grid.SetRow(editor, 1);
            body.Children.Add(editor);
            _save.Click += async (_, _) =>
            {
                if (await ChangeAsync(token => save(_name.Text ?? string.Empty, token))) _name.Text = string.Empty;
            };
        }
        Button close = new() { Name = "SavedFilterClose", Content = Texts.T("action.close") };
        close.Click += (_, _) => Close();
        _list.SelectionChanged += (_, _) => RefreshActions();
        _name.TextChanged += (_, _) => RefreshActions();
        _load.Click += (_, _) => OpenSelected();
        _list.DoubleTapped += (_, _) => OpenSelected();
        _delete.Click += async (_, _) =>
        {
            if (_list.SelectedItem is SavedFilter selected) await ChangeAsync(token => delete(selected.Id, token));
        };
        Closing += (_, args) => args.Cancel = _busy && !_lifetime.IsCancellationRequested;
        Closed += (_, _) => _closed = true;
        DialogWindow.Frame(this, DialogFrame.Build(null, body, DialogFooter.Build(_load, [close, _delete], _status,
            statusAbove: true), fillBody: true), modal: true);
        DialogEscape.Attach(this, () => false, isBusy: () => _busy);
        SetListStatus(snapshot);
        RefreshActions();

        void OpenSelected()
        {
            if (_busy || _list.SelectedItem is not SavedFilter selected) return;
            if (load(selected)) Close();
            else _status.Text = Texts.T("media.savedFilters.loadFailed");
        }
    }

    private void RefreshActions()
    {
        _load.IsEnabled = _delete.IsEnabled = !_busy && _list.SelectedItem is SavedFilter;
        _name.IsEnabled = !_busy;
        _save.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_name.Text);
    }

    private void SetListStatus(SavedFilterSnapshot snapshot) =>
        _status.Text = snapshot.Filters.Count == 0 ? Texts.T("media.savedFilters.empty") : null;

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
            _status.Text = Texts.T(key);
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = Texts.T("media.savedFilters.writeFailed");
            return false;
        }
        finally
        {
            _busy = false;
            if (!_closed) RefreshActions();
        }
    }
}
