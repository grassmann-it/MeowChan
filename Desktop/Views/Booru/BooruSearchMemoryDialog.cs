using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruSearchMemoryDialog
{
    private readonly Window _window;
    private readonly ListBox _list = new()
    {
        ItemTemplate = new FuncDataTemplate<string>((entry, _) => new TextBlock { Text = entry, TextWrapping = TextWrapping.Wrap })
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _tag = new() { MaxLength = DanbooruTagQuery.MaximumTermUtf8Bytes };
    private readonly Button _use;
    private readonly Button _remove;
    private readonly Button _pin;
    private readonly Button _clear;
    private readonly Button _close;
    private readonly BooruSearchMemoryStore _store;
    private readonly BooruSearchMemoryScope _scope;
    private readonly bool _pins;
    private readonly Func<string, bool> _valid;
    private readonly Func<bool> _canUse;
    private bool _ready;
    private bool _confirmingClear;
    private bool _busy;
    private bool _closed;

    internal BooruSearchMemoryDialog(BooruSearchMemoryStore store, BooruSearchMemoryScope scope, string sourceName, bool pins,
        Func<string, bool> valid, Func<bool> canUse, string? tagDraft)
    {
        (_store, _scope, _pins, _valid, _canUse) = (store, scope, pins, valid, canUse);
        string prefix = pins ? "BooruPinnedSearchTags" : "BooruSearchHistory";
        string title = Texts.T(pins ? "booru.searchMemory.pins" : "booru.searchMemory.history");
        _window = DialogWindow.Create(title, DialogSize.S, modal: true, maximize: true);
        Identify(_window, prefix + "Dialog", title);
        Identify(_list, prefix + "List", title);
        Identify(_status, prefix + "Status", title);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _list.MinHeight = 120;
        _use = IconButtons.WithText(Action("Use", Texts.T(pins ? "booru.searchMemory.useTag" : "booru.searchMemory.useQuery")), pins ? "tag" : "search");
        _use.Classes.Add("primary");
        _remove = IconButtons.WithText(Action("Remove", Texts.T(pins ? "booru.searchMemory.unpin" : "booru.searchMemory.remove")), "minus");
        _clear = IconButtons.WithText(Action("Clear", Texts.T("booru.searchMemory.clear")), "x-circle");
        _close = Action("Close", Texts.T("savedSearch.close"));
        _pin = IconButtons.WithText(Action("Pin", Texts.T("booru.searchMemory.pin")), "tag");
        _tag.Text = tagDraft;
        _tag.Watermark = Texts.T("booru.searchMemory.tag");
        Identify(_tag, prefix + "Tag", Texts.T("booru.searchMemory.tag"));

        Button confirm = Action("ClearConfirm", Texts.T("booru.searchMemory.clear"));
        confirm.Classes.Add("danger");
        Button cancel = Action("ClearCancel", Texts.T("settings.cancel"));
        StackPanel confirmPanel = new()
        {
            IsVisible = false, Spacing = 8,
            Children =
            {
                new TextBlock { Text = Texts.T("booru.searchMemory.clearPrompt"), TextWrapping = TextWrapping.Wrap },
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { cancel, confirm } }
            }
        };
        void ConfirmClear(bool show)
        {
            _confirmingClear = confirmPanel.IsVisible = show;
            RefreshActions();
            if (show) cancel.Focus();
        }

        bool CancelClearConfirmation()
        {
            if (!_confirmingClear) return false;
            ConfirmClear(false);
            _clear.Focus();
            return true;
        }

        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(16, 0) };
        body.Children.Add(_status);
        if (pins)
        {
            DockPanel editor = new() { LastChildFill = true, Children = { _pin, _tag } };
            DockPanel.SetDock(_pin, Dock.Right);
            _pin.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetRow(editor, 1);
            body.Children.Add(editor);
        }
        Grid.SetRow(_list, 2);
        body.Children.Add(_list);
        Grid.SetRow(confirmPanel, 3);
        body.Children.Add(confirmPanel);
        Control[] leading = pins ? [_remove] : [_remove, _clear];
        DialogWindow.Frame(_window, DialogFrame.Build(new TextBlock { Text = Texts.T("archive.sourceChip", sourceName), TextWrapping = TextWrapping.Wrap },
            body, DialogFooter.Build(_use, [_close], leading: leading), fillBody: true), modal: true);
        DialogEscape.Attach(_window, tryCancelLocal: CancelClearConfirmation);

        _window.Opened += async (_, _) =>
        {
            if (pins) _tag.Focus(); else _list.Focus();
            var rows = await LoadAsync(() => _store.ReadAsync(_scope, _pins));
            if (rows is { Length: > 0 } && !_closed) _list.SelectedIndex = 0;
        };
        _window.Closed += (_, _) => _closed = true;
        _list.SelectionChanged += (_, _) => RefreshActions();
        _list.AddHandler(InputElement.KeyDownEvent, OnUseSelectionKeyDown, RoutingStrategies.Tunnel);
        _tag.TextChanged += (_, _) => RefreshActions();
        _tag.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !_pin.IsEnabled) return;
            e.Handled = true;
            await PinAsync();
        };
        _use.Click += (_, _) => Use();
        _close.Click += (_, _) => Close();
        _pin.Click += async (_, _) => await PinAsync();
        _remove.Click += async (_, _) =>
        {
            if (_remove.IsEnabled && _list.SelectedItem is string entry)
                await LoadAsync(() => _store.RemoveAsync(_scope, _pins, entry));
        };
        _clear.Click += (_, _) => { if (_clear.IsEnabled) ConfirmClear(true); };
        cancel.Click += (_, _) => CancelClearConfirmation();
        confirm.Click += async (_, _) =>
        {
            if (_busy || !confirmPanel.IsVisible) return;
            ConfirmClear(false);
            await LoadAsync(() => _store.ClearHistoryAsync(_scope));
        };
        ShowStatus(Texts.T("savedSearch.working"));
        RefreshActions();

        Button Action(string suffix, string label)
        {
            Button button = new() { Content = label };
            Identify(button, prefix + suffix, label);
            return button;
        }
    }

    internal Task<T> ShowDialog<T>(Window owner) => DialogWindow.ShowActiveDialogAsync<T>(_window, owner);
    internal void Close() { if (!_closed) _window.Close(); }

    private void OnUseSelectionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !_use.IsEnabled) return;
        e.Handled = true;
        Use();
    }

    private static void Identify(Control control, string id, string label)
    {
        control.Name = id;
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, label);
    }

    private void Use()
    {
        if (_use.IsEnabled && _canUse() && _list.SelectedItem is string entry && _valid(entry)) _window.Close(entry);
    }

    private async Task PinAsync()
    {
        string draft = _tag.Text ?? string.Empty;
        string tag = draft.Trim();
        if (!_pin.IsEnabled || !_valid(tag)) return;
        IInputElement? focus = _window.FocusManager?.GetFocusedElement();
        if (await LoadAsync(() => _store.PinAsync(_scope, tag)) is not { } entries || _closed) return;
        if (string.Equals(_tag.Text, draft, StringComparison.Ordinal)) _tag.Text = string.Empty;
        _list.SelectedItem = entries.FirstOrDefault(entry => string.Equals(entry, tag, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(_window.FocusManager?.GetFocusedElement(), focus)) _tag.Focus();
    }

    private async Task<string[]?> LoadAsync(Func<Task<string[]>> load)
    {
        if (_busy || _closed) return null;
        _busy = true;
        RefreshActions();
        try
        {
            string[] entries = await load();
            if (_closed) return null;
            string? selected = _list.SelectedItem as string;
            _list.ItemsSource = entries;
            if (selected is not null && entries.Contains(selected)) _list.SelectedItem = selected;
            _ready = true;
            _status.Text = entries.Length == 0 ? Texts.T(_pins ? "booru.searchMemory.noPins" : "booru.searchMemory.noHistory") : string.Empty;
            _status.IsVisible = entries.Length == 0;
            return entries;
        }
        catch (BooruPinnedTagLimitException limit)
        {
            ShowStatus(Texts.T(limit.Scopes ? "booru.searchMemory.pinScopeLimit" : "booru.searchMemory.pinLimit", limit.Limit));
            return null;
        }
        catch (Exception error) when (BooruSearchMemoryStore.IsStoreError(error))
        {
            ShowStatus(Texts.T("booru.searchMemory.failed"));
            return null;
        }
        finally { _busy = false; if (!_closed) RefreshActions(); }
    }

    private void ShowStatus(string text)
    {
        if (_closed) return;
        _status.Text = text;
        _status.IsVisible = true;
    }

    private void RefreshActions()
    {
        bool ready = _ready && !_busy && !_confirmingClear;
        _use.IsEnabled = ready && _canUse() && _list.SelectedItem is string entry && _valid(entry);
        _remove.IsEnabled = ready && _list.SelectedItem is string;
        _clear.IsEnabled = ready && _list.ItemCount > 0;
        _pin.IsEnabled = ready && _valid(_tag.Text?.Trim() ?? string.Empty);
    }
}
