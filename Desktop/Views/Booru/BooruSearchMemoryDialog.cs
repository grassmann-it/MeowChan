using System;
using System.Collections.Generic;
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
        string title = Texts.T(pins ? "booru.searchMemory.pins" : "booru.searchMemory.history");
        _window = DialogWindow.Create(title, DialogSize.S, modal: true, maximize: true);
        Identify(_window, prefix + "Dialog", title);
        Identify(_list, prefix + "List", title);
        Identify(_status, prefix + "Status", title);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _empty = WorkspaceEmptyState.Create(prefix + "Empty", string.Empty, sentenceName: prefix + "EmptyText");
        _empty.IsVisible = false;
        _list.MinHeight = 120;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _use = IconButtons.WithText(Action("Use", Texts.T(pins ? "booru.searchMemory.useTag" : "booru.searchMemory.useQuery")), pins ? "tag" : "search");
        _use.Classes.Add("primary");
        _remove = IconButtons.WithText(Action("Remove", Texts.T(pins ? "booru.searchMemory.unpin" : "booru.searchMemory.remove")), "minus");
        _clear = IconButtons.WithText(Action("Clear", Texts.T("booru.searchMemory.clear")), "x-circle");
        _clear.Classes.Add("danger");
        _close = Action("Close", Texts.T("action.close"));
        _close.Classes.Add("subtle");
        _pin = IconButtons.WithText(Action("Pin", Texts.T("booru.searchMemory.pin")), "tag");
        _tag.Text = tagDraft;
        _tag.Watermark = Texts.T("booru.searchMemory.tag");
        Identify(_tag, prefix + "Tag", Texts.T("booru.searchMemory.tag"));

        Button confirm = Action("ClearConfirm", Texts.T("booru.searchMemory.clear"));
        confirm.Classes.Add("danger");
        Button cancel = Action("ClearCancel", Texts.T("action.cancel"));
        TextBlock confirmQuestion = new() { Text = Texts.T("booru.searchMemory.clearPrompt"), TextWrapping = TextWrapping.Wrap };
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
        TextBlock source = new() { Text = Texts.T("archive.sourceChip", sourceName) };
        // The body brings no inset of its own; the frame's body inset is the only one (16 at the sides and the bottom).
        DialogWindow.Frame(_window, DialogFrame.Build(DialogSections.Subtitle(source), DialogFrame.Body(body),
            DialogFooter.Build(_use, [_close], _working, leading: leading), DialogFrame.ErrorStrip(_status), fillBody: true), modal: true);
        // Escape first dismisses the inline "clear everything?" question; only then does it close the dialog.
        DialogEscape.Attach(_window, tryCancelLocal: CancelClearConfirmation);
        _textUpdates.Add(() =>
        {
            string windowTitle = Texts.T(pins ? "booru.searchMemory.pins" : "booru.searchMemory.history");
            _window.Title = windowTitle;
            Identify(_window, prefix + "Dialog", windowTitle);
            Identify(_list, prefix + "List", windowTitle);
            Identify(_status, prefix + "Status", windowTitle);
            Identify(_use, prefix + "Use", Texts.T(pins ? "booru.searchMemory.useTag" : "booru.searchMemory.useQuery"));
            Identify(_remove, prefix + "Remove", Texts.T(pins ? "booru.searchMemory.unpin" : "booru.searchMemory.remove"));
            Identify(_clear, prefix + "Clear", Texts.T("booru.searchMemory.clear"));
            Identify(_close, prefix + "Close", Texts.T("action.close"));
            Identify(_pin, prefix + "Pin", Texts.T("booru.searchMemory.pin"));
            Identify(_tag, prefix + "Tag", Texts.T("booru.searchMemory.tag"));
            Identify(confirm, prefix + "ClearConfirm", Texts.T("booru.searchMemory.clear"));
            Identify(cancel, prefix + "ClearCancel", Texts.T("action.cancel"));
            confirmQuestion.Text = Texts.T("booru.searchMemory.clearPrompt");
            source.Text = Texts.T("archive.sourceChip", sourceName);
            _tag.Watermark = Texts.T("booru.searchMemory.tag");
            _empty.Show(Texts.T(_pins ? "booru.searchMemory.noPins" : "booru.searchMemory.noHistory"));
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
        // The read in flight is a neutral footer status; only a failure goes to the local error strip.
        _working.Text = Texts.T("savedSearch.working");
        RefreshActions();

        Button Action(string suffix, string label)
        {
            Button button = new() { Content = label };
            Identify(button, prefix + suffix, label);
            return button;
        }
    }

    private readonly List<Action> _textUpdates = new();

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        foreach (Action update in _textUpdates) update();
        RefreshActions();
    });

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
        finally { _busy = false; _working.Text = string.Empty; if (!_closed) RefreshActions(); }
    }

    private void ShowStatus(string text)
    {
        if (_closed) return;
        _status.Text = text;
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
