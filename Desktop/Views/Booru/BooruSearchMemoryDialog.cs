using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruSearchMemoryDialog
{
    private readonly Window _window;
    private readonly ListBox _list = new()
    {
        ItemTemplate = new FuncDataTemplate<string>((entry, _) => new TextBlock
        {
            Text = entry,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(WorkspaceMetrics.Space4)
        })
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _working = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    private readonly WorkspaceEmptyState _empty;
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
        _window = DialogWindow.Create(string.Empty, DialogSize.S, modal: true, maximize: true);
        Identify(_window, prefix + "Dialog");
        Identify(_list, prefix + "List");
        Identify(_status, prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _empty = WorkspaceEmptyState.Create(prefix + "Empty", string.Empty, sentenceName: prefix + "EmptyText");
        _empty.IsVisible = false;
        _list.MinHeight = 120;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _use = IconButtons.WithText(Action("Use"), pins ? "tag" : "search");
        _use.Classes.Add("primary");
        _remove = IconButtons.WithText(Action("Remove"), "minus");
        _clear = IconButtons.WithText(Action("Clear"), "x-circle");
        _clear.Classes.Add("danger");
        _close = Action("Close");
        _close.Classes.Add("subtle");
        _pin = IconButtons.WithText(Action("Pin"), "tag");
        _tag.Text = tagDraft;
        Identify(_tag, prefix + "Tag");

        Button confirm = Action("ClearConfirm");
        confirm.Classes.Add("danger");
        Button cancel = Action("ClearCancel");
        TextBlock confirmQuestion = new() { TextWrapping = TextWrapping.Wrap };
        WrapPanel confirmActions = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
        foreach (Control control in DialogFooter.Order(confirm, [cancel])) confirmActions.Children.Add(control);
        Border confirmPanel = DialogSections.WarningCard(new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { confirmQuestion, confirmActions }
        });
        confirmPanel.IsVisible = false;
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

        Grid body = new()
        {
            RowDefinitions = new RowDefinitions(pins ? "Auto,*,Auto" : "*,Auto"),
            RowSpacing = WorkspaceMetrics.Space8
        };
        int listRow = pins ? 1 : 0;
        if (pins)
        {
            DockPanel editor = new() { LastChildFill = true, Children = { _pin, _tag } };
            DockPanel.SetDock(_pin, Dock.Right);
            _pin.Margin = new Thickness(WorkspaceMetrics.Space8, 0, 0, 0);
            Grid.SetRow(editor, 0);
            body.Children.Add(editor);
        }
        Grid.SetRow(_list, listRow);
        body.Children.Add(_list);
        Grid.SetRow(_empty, listRow);
        body.Children.Add(_empty);
        Grid.SetRow(confirmPanel, listRow + 1);
        body.Children.Add(confirmPanel);
        Control[] leading = pins ? [_remove] : [_remove, _clear];
        TextBlock source = new();
        // The body brings no inset of its own; the frame's body inset is the only one (16 at the sides and the bottom).
        DialogWindow.Frame(_window, DialogFrame.Build(DialogSections.Subtitle(source), DialogFrame.Body(body),
            DialogFooter.Build(_use, [_close], _working, leading: leading), DialogFrame.ErrorStrip(_status), fillBody: true), modal: true);
        // Escape first dismisses the inline "clear everything?" question; only then does it close the dialog.
        DialogEscape.Attach(_window, tryCancelLocal: CancelClearConfirmation);
        void ApplyTexts()
        {
            _window.Title = Texts.T(pins ? "booru.searchMemory.pins" : "booru.searchMemory.history");
            AutomationProperties.SetName(_window, _window.Title);
            AutomationProperties.SetName(_list, _window.Title);
            AutomationProperties.SetName(_status, _window.Title);
            SetActionText(_use, pins ? "booru.searchMemory.useTag" : "booru.searchMemory.useQuery");
            SetActionText(_remove, pins ? "booru.searchMemory.unpin" : "booru.searchMemory.remove");
            SetActionText(_clear, "booru.searchMemory.clear");
            SetActionText(_close, "action.close");
            SetActionText(_pin, "booru.searchMemory.pin");
            SetActionText(confirm, "booru.searchMemory.clear");
            SetActionText(cancel, "action.cancel");
            confirmQuestion.Text = Texts.T("booru.searchMemory.clearPrompt");
            source.Text = Texts.T("archive.sourceChip", sourceName);
            string tagLabel = Texts.T("booru.searchMemory.tag");
            _tag.Watermark = tagLabel;
            AutomationProperties.SetName(_tag, tagLabel);
            _empty.Show(Texts.T(_pins ? "booru.searchMemory.noPins" : "booru.searchMemory.noHistory"));
        }
        void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            ApplyTexts();
            RefreshActions();
        });
        _window.Closed += (_, _) => { _closed = true; Texts.Changed -= OnLanguageChanged; };
        Texts.Changed += OnLanguageChanged;

        _window.Opened += async (_, _) =>
        {
            if (pins) _tag.Focus(); else _list.Focus();
            var rows = await LoadAsync(() => _store.ReadAsync(_scope, _pins));
            if (rows is { Length: > 0 } && !_closed) _list.SelectedIndex = 0;
        };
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
        ApplyTexts();
        RefreshActions();

        Button Action(string suffix)
        {
            Button button = new();
            Identify(button, prefix + suffix);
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

    private static void Identify(Control control, string id)
    {
        control.Name = id;
        AutomationProperties.SetAutomationId(control, id);
    }

    private static void SetActionText(Button button, string key)
    {
        string label = Texts.T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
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
            _status.Text = string.Empty;
            _empty.Show(Texts.T(_pins ? "booru.searchMemory.noPins" : "booru.searchMemory.noHistory"));
            _empty.IsVisible = entries.Length == 0;
            _list.IsVisible = entries.Length > 0;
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
    }

    private void RefreshActions()
    {
        _working.Text = _busy ? Texts.T("savedSearch.working") : string.Empty;
        bool ready = _ready && !_busy && !_confirmingClear;
        _use.IsEnabled = ready && _canUse() && _list.SelectedItem is string entry && _valid(entry);
        _remove.IsEnabled = ready && _list.SelectedItem is string;
        _clear.IsEnabled = ready && _list.ItemCount > 0;
        _pin.IsEnabled = ready && _valid(_tag.Text?.Trim() ?? string.Empty);
    }
}
