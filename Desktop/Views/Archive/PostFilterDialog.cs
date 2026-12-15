using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

/// <summary>
/// "Post filters…" (plan P2): the rules (add, edit, switch on and off, remove) and the individually hidden posts (show again,
/// placeholder or hide completely). A code dialog like the hash search; all logic is in <see cref="PostFilterDialogModel"/>.
/// </summary>
internal sealed class PostFilterDialog : Window
{
    private static readonly PostFilterField[] Fields = { PostFilterField.Text, PostFilterField.Subject, PostFilterField.Filename, PostFilterField.Md5 };
    private static readonly PostFilterMatch[] Matches = { PostFilterMatch.Contains, PostFilterMatch.Exact };
    private static readonly PostFilterAction[] Actions = { PostFilterAction.Stub, PostFilterAction.Hide, PostFilterAction.Highlight };
    private static readonly HiddenPostsAction[] HiddenActions = { HiddenPostsAction.Stub, HiddenPostsAction.Hide };

    private readonly PostFilterDialogModel _model;
    private readonly CancellationToken _lifetime;
    private readonly TextBlock _hint = Label("PostFilterHint");
    private readonly TextBlock _notice = Label("PostFilterNotice");
    private readonly Button _recover = new() { Name = "PostFilterRecover" };
    private readonly TextBlock _status = Label("PostFilterStatus");
    private readonly TextBlock _error = Label("PostFilterError");
    private readonly TabControl _tabs = new() { Name = "PostFilterTabs" };
    private readonly TabItem _rulesTab = new() { Name = "PostFilterRulesTab", Focusable = true, IsTabStop = true };
    private readonly TabItem _postsTab = new() { Name = "PostFilterPostsTab", Focusable = true, IsTabStop = true };
    private readonly TextBlock _fieldLabel = Label("PostFilterFieldLabel");
    private readonly ComboBox _field = new() { Name = "PostFilterField", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _matchLabel = Label("PostFilterMatchLabel");
    private readonly ComboBox _match = new() { Name = "PostFilterMatch", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _patternLabel = Label("PostFilterPatternLabel");
    private readonly TextBox _pattern = new() { Name = "PostFilterPattern", MaxLength = 2 * PostFilterRules.MaximumPatternCodepoints };
    private readonly TextBlock _patternHint = Label("PostFilterPatternHint");
    private readonly TextBlock _draftError = Label("PostFilterDraftError");
    private readonly TextBlock _actionLabel = Label("PostFilterActionLabel");
    private readonly ComboBox _action = new() { Name = "PostFilterAction", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _repliesLabel = Label("PostFilterRepliesLabel");
    private readonly CheckBox _replies = new()
    {
        Name = "PostFilterReplies",
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        VerticalContentAlignment = VerticalAlignment.Center,
        MinHeight = WorkspaceMetrics.InputHeight
    };
    private readonly TextBlock _scopeLabel = Label("PostFilterScopeLabel");
    private readonly ComboBox _scope = new() { Name = "PostFilterScope", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _editing = Label("PostFilterEditing");
    private readonly Button _add = new() { Name = "PostFilterAdd", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button _save = new() { Name = "PostFilterSave" };
    private readonly Button _cancelEdit = new() { Name = "PostFilterCancelEdit" };
    private readonly EqualWidthWrapPanel _editActions = new()
    {
        Name = "PostFilterEditActions",
        FillLine = false,
        MinColumns = 2,
        BalanceRows = true,
        HorizontalAlignment = HorizontalAlignment.Right,
        IsVisible = false
    };
    private readonly StackPanel _rules = new() { Name = "PostFilterRules", Spacing = 8 };
    private readonly TextBlock _hiddenActionLabel = Label("PostFilterHiddenActionLabel");
    private readonly ComboBox _hiddenAction = new() { Name = "PostFilterHiddenAction", MinWidth = 200 };
    private readonly StackPanel _posts = new() { Name = "PostFilterPosts", Spacing = 8 };
    private readonly Button _close = new() { Name = "PostFilterClose" };
    private readonly List<(ToggleSwitch Switch, QuickSettingsSessionItem Option)> _sessionSwitches = [];
    private readonly Button? _resetSession;
    private bool _syncSession;
    private bool _refreshing;
    private bool _closed;

    internal void RefreshSessionOptions()
    {
        _syncSession = true;
        try
        {
            foreach (var (toggle, option) in _sessionSwitches)
            {
                toggle.IsChecked = option.IsChecked?.Invoke() == true;
                toggle.IsEnabled = option.IsEnabled();
            }
            if (_resetSession != null) _resetSession.IsEnabled = _sessionSwitches.Any(entry => entry.Switch.IsChecked == true);
        }
        finally { _syncSession = false; }
    }

    internal PostFilterDialogModel Model => _model;

    internal PostFilterDialog(PostFilterDialogModel model, CancellationToken lifetime = default,
        IReadOnlyList<QuickSettingsSessionItem>? sessionOptions = null, Action? resetSession = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _lifetime = lifetime;
        Name = "PostFilterDialog";
        // Modals plan MD2: a modal list-step dialog; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        DialogSections.Subtitle(_hint);
        _patternLabel.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(_pattern, _patternLabel);
        _add.Classes.Add("primary");
        _add.Classes.Add("stretch-action");
        _add.Classes.Add("wrap-action-text");
        _save.Classes.Add("primary");
        _save.Classes.Add("stretch-action");
        _save.Classes.Add("wrap-action-text");
        _cancelEdit.Classes.Add("stretch-action");
        _cancelEdit.Classes.Add("wrap-action-text");
        _replies.Content = _repliesLabel;
        _patternHint.Classes.Add("muted");
        _draftError.Classes.Add("workspace-error");
        _editing.Classes.Add("muted");
        AutomationProperties.SetLiveSetting(_editing, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_draftError, AutomationLiveSetting.Assertive);

        // The notice sits on a calm info surface that shows only while it says something.
        Border noticeCard = DialogSections.InfoCard(_notice);
        noticeCard.IsVisible = false;
        _notice.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) noticeCard.IsVisible = _notice.IsVisible; };
        StackPanel header = new() { Spacing = WorkspaceMetrics.Space8 };
        header.Children.Add(_hint);
        header.Children.Add(noticeCard); header.Children.Add(_recover);

        if (sessionOptions is { Count: > 0 })
        {
            StackPanel session = new() { Name = "PostFilterSessionOptions", Spacing = WorkspaceMetrics.Space4 };
            foreach (QuickSettingsSessionItem option in sessionOptions)
            {
                TextBlock label = new() { Text = CommandCatalog.Label(option.CommandId), VerticalAlignment = VerticalAlignment.Center };
                ToggleSwitch toggle = new() { OnContent = null, OffContent = null, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetAutomationId(toggle, option.CommandId);
                AutomationProperties.SetLabeledBy(toggle, label);
                toggle.IsCheckedChanged += (_, _) => { if (!_syncSession) option.Invoke(); };
                Grid line = new() { ColumnDefinitions = new("*,Auto"), MinHeight = 32, Children = { label, toggle } };
                Grid.SetColumn(toggle, 1);
                session.Children.Add(line);
                _sessionSwitches.Add((toggle, option));
            }
            if (resetSession != null)
            {
                _resetSession = new Button
                {
                    Name = "PostFilterSessionReset",
                    Content = Texts.T("quicksettings.reader.resetView"),
                    Classes = { "link" },
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                ToolTip.SetTip(_resetSession, Texts.T("quicksettings.reader.resetView.tip"));
                _resetSession.Click += (_, _) => resetSession();
                session.Children.Add(_resetSession);
            }
            header.Children.Add(DialogSections.Section(Texts.T("quicksettings.reader.section.view"), session));
            RefreshSessionOptions();
        }

        Grid formGrid = new()
        {
            Name = "PostFilterFormGrid",
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space12,
            RowSpacing = WorkspaceMetrics.Space12,
            // Keep the three fractional tracks within the same right edge as the full-width pattern field.
            UseLayoutRounding = false
        };
        StackPanel scopePair = Pair(_scopeLabel, _scope);
        scopePair.VerticalAlignment = VerticalAlignment.Bottom;
        PlaceCell(formGrid, Pair(_fieldLabel, _field), 0, 0);
        PlaceCell(formGrid, Pair(_matchLabel, _match), 0, 1);
        PlaceCell(formGrid, Pair(_actionLabel, _action), 0, 2);
        PlaceCell(formGrid, scopePair, 1, 0);
        PlaceCell(formGrid, _replies, 1, 1);
        PlaceCell(formGrid, _add, 1, 2);
        _editActions.Children.Add(_cancelEdit);
        _editActions.Children.Add(_save);
        StackPanel draft = new() { Spacing = WorkspaceMetrics.Space8 };
        draft.Children.Add(_editing); draft.Children.Add(_patternLabel); draft.Children.Add(_pattern); draft.Children.Add(_patternHint); draft.Children.Add(_draftError);
        draft.Children.Add(formGrid); draft.Children.Add(_editActions);
        Control draftCard = DialogSections.Section(null, draft);
        draftCard.Name = "PostFilterDraftCard";
        StackPanel rulesPage = new() { Spacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        rulesPage.Children.Add(draftCard); rulesPage.Children.Add(_rules);
        _rulesTab.Content = rulesPage;
        StackPanel postsPage = new() { Spacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        postsPage.Children.Add(Pair(_hiddenActionLabel, _hiddenAction)); postsPage.Children.Add(_posts);
        _postsTab.Content = postsPage;
        _tabs.Items.Add(_rulesTab); _tabs.Items.Add(_postsTab);
        Grid frame = DialogFrame.Build(header, DialogFrame.Body(_tabs), DialogFooter.Build(_close, status: _status), DialogFrame.ErrorStrip(_error));
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Continue);
        DialogWindow.Frame(this, frame, modal: true, captionName: "PostFilterChrome");

        _field.SelectionChanged += (_, _) => { if (!_refreshing && _field.SelectedIndex >= 0) { _model.Field = Fields[_field.SelectedIndex]; Refresh(); } };
        _match.SelectionChanged += (_, _) => { if (!_refreshing && _match.SelectedIndex >= 0) { _model.Match = Matches[_match.SelectedIndex]; Refresh(); } };
        _action.SelectionChanged += (_, _) => { if (!_refreshing && _action.SelectedIndex >= 0) { _model.Action = Actions[_action.SelectedIndex]; Refresh(); } };
        _scope.SelectionChanged += (_, _) => { if (!_refreshing && _scope.SelectedIndex >= 0) { _model.Scope = _model.Scopes[_scope.SelectedIndex]; Refresh(); } };
        _hiddenAction.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _hiddenAction.SelectedIndex >= 0) _ = _model.SetHiddenActionAsync(HiddenActions[_hiddenAction.SelectedIndex], _lifetime);
        };
        _replies.IsCheckedChanged += (_, _) => { if (!_refreshing) _model.Replies = _replies.IsChecked == true; };
        _pattern.PropertyChanged += OnPatternChanged;
        _add.Click += async (_, _) => await AddAsync();
        _save.Click += async (_, _) => await SaveAsync();
        _cancelEdit.Click += (_, _) => CancelEdit();
        _recover.Click += async (_, _) => await _model.RecoverAsync(_lifetime);
        _close.Click += (_, _) => Close();
        _model.Changed += OnModelChanged;
        Texts.Changed += OnTextsChanged;
        KeyDown += OnKeyDown;
        GotFocus += OnGotFocus;
        // Escape first leaves the edit of a rule (back to adding one), and only then closes the dialog.
        DialogEscape.Attach(this, () =>
        {
            if (!_model.IsEditing) return false;
            CancelEdit(); return true;
        });
        Opened += (_, _) => { if (!_closed) _pattern.Focus(); };
        Closed += (_, _) => Detach();
        Refresh();
    }

    private static TextBlock Label(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    private static void PlaceCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static StackPanel Pair(TextBlock label, Control input)
    {
        label.Classes.Add("workspace-field-label");
        StackPanel pair = new() { Classes = { "workspace-field" } };
        pair.Children.Add(label); pair.Children.Add(input);
        AutomationProperties.SetLabeledBy(input, label);
        return pair;
    }

    private async Task AddAsync()
    {
        if (await _model.AddAsync(_lifetime) && !_closed) { _pattern.Text = string.Empty; _pattern.Focus(); }
    }

    private async Task SaveAsync()
    {
        if (await _model.SaveEditAsync(_lifetime) && !_closed) _pattern.Focus();
    }

    private void CancelEdit()
    {
        _model.CancelEdit();
        if (!_closed) _pattern.Focus();
    }

    private void BeginEdit(Guid id)
    {
        if (!_model.BeginEdit(id) || _closed) return;
        _tabs.SelectedItem = _rulesTab;
        _pattern.Focus();
        _pattern.CaretIndex = _pattern.Text?.Length ?? 0;
    }

    private void OnPatternChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_refreshing || e.Property != TextBox.TextProperty) return;
        _model.Pattern = _pattern.Text ?? string.Empty;
        RefreshDraft();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Enter in the search text is the keyboard form of "Add rule", or of "Save changes" while a rule is edited.
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, _pattern))
        {
            if (_model.CanSave) { e.Handled = true; _ = SaveAsync(); }
            else if (_model.CanAdd) { e.Handled = true; _ = AddAsync(); }
        }
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);

    private static void Fill<T>(ComboBox box, IEnumerable<T> values, Func<T, string> label, int selected)
    {
        string[] items = values.Select(label).ToArray();
        if (box.ItemsSource is not string[] current || !current.SequenceEqual(items)) box.ItemsSource = items;
        if (box.SelectedIndex != selected) box.SelectedIndex = selected;
    }

    private static void ButtonText(Button button, string text)
    {
        if (!Equals(button.Content, text)) button.Content = text;
        AutomationProperties.SetName(button, text);
    }

    private void RefreshDraft()
    {
        string? error = _model.DraftError;
        _draftError.Text = error ?? string.Empty;
        _draftError.IsVisible = error != null;
        bool editing = _model.IsEditing;
        _add.IsVisible = !editing;
        _add.IsEnabled = _model.CanAdd;
        _editActions.IsVisible = editing;
        _save.IsVisible = editing;
        _save.IsEnabled = _model.CanSave;
        _cancelEdit.IsVisible = editing;
        _cancelEdit.IsEnabled = !_model.IsBusy;
    }

    internal void Refresh()
    {
        if (_closed) return;
        _refreshing = true;
        try
        {
            Title = Texts.T("postFilter.title");
            _hint.Text = Texts.T("postFilter.hint");
            string? notice = _model.StoreNotice;
            _notice.Text = notice ?? string.Empty;
            _notice.IsVisible = notice != null;
            _notice.Classes.Set("workspace-error", notice != null);
            ButtonText(_recover, Texts.T("postFilter.recovery.restore"));
            _recover.IsVisible = _model.CanRecover;
            _error.Text = _model.StatusIsError ? _model.Status ?? string.Empty : string.Empty;
            _status.Text = _model.StatusIsError ? string.Empty : _model.Status ?? string.Empty;
            _status.IsVisible = _status.Text.Length > 0;

            _fieldLabel.Text = Texts.T("postFilter.field");
            Fill(_field, Fields, PostFilterDialogModel.FieldLabel, Array.IndexOf(Fields, _model.Field));
            _matchLabel.Text = Texts.T("postFilter.match");
            Fill(_match, Matches, PostFilterDialogModel.MatchLabel, _model.MatchSelectable ? Array.IndexOf(Matches, _model.Match) : 1);
            _match.IsEnabled = _model.MatchSelectable;
            _patternLabel.Text = Texts.T("postFilter.pattern");
            AutomationProperties.SetName(_pattern, _patternLabel.Text);
            _patternHint.Text = Texts.T("postFilter.pattern.hint");
            AutomationProperties.SetHelpText(_pattern, _patternHint.Text);
            if (_pattern.Text != _model.Pattern) _pattern.Text = _model.Pattern;
            _actionLabel.Text = Texts.T("postFilter.action");
            Fill(_action, Actions, PostFilterDialogModel.ActionLabel, Array.IndexOf(Actions, _model.Action));
            _scopeLabel.Text = Texts.T("postFilter.scope");
            Fill(_scope, _model.Scopes, _model.ScopeLabel, Math.Max(0, _model.Scopes.ToList().IndexOf(_model.Scope)));
            _repliesLabel.Text = Texts.T("postFilter.replies");
            AutomationProperties.SetName(_replies, _repliesLabel.Text);
            _replies.IsChecked = _model.Replies && _model.RepliesSelectable;
            _replies.IsEnabled = _model.RepliesSelectable;
            ButtonText(_add, Texts.T("postFilter.add"));
            ButtonText(_save, Texts.T("postFilter.save"));
            ButtonText(_cancelEdit, Texts.T("postFilter.cancelEdit"));
            string? editingLabel = _model.EditingLabel;
            _editing.Text = editingLabel == null ? string.Empty : Texts.T("postFilter.editing", editingLabel);
            _editing.IsVisible = editingLabel != null;
            RefreshDraft();
            bool idle = !_model.IsBusy && _model.CanWrite;
            RenderRules(idle);

            _hiddenActionLabel.Text = Texts.T("postFilter.hiddenAction");
            Fill(_hiddenAction, HiddenActions, action => Texts.T(action == HiddenPostsAction.Hide ? "postFilter.hiddenAction.hide" : "postFilter.hiddenAction.stub"),
                Array.IndexOf(HiddenActions, _model.HiddenAction));
            _hiddenAction.IsEnabled = idle;
            RenderPosts(idle);
            ButtonText(_close, Texts.T("action.close"));
        }
        finally { _refreshing = false; }
    }

    // The two lists keep one line (and its controls) per rule / hidden post, found again by identity on every refresh. A model or
    // language change then updates the lines in place, so the control a keyboard user is on is never replaced; only a line
    // whose rule or post is gone is removed, and the keyboard focus moves on to a predictable place (RestoreRowFocus).
    private sealed class RuleLine
    {
        internal required Guid Id;
        internal required Grid Line;
        internal required CheckBox Enabled;
        internal required TextBlock Label;
        internal required TextBlock Details;
        internal required Button Edit;
        internal required Button Remove;
        internal Control[] Actions => new Control[] { Enabled, Edit, Remove };
    }

    private sealed class PostLine
    {
        internal required string Key;
        internal required HiddenPost Post;
        internal required Grid Line;
        internal required TextBlock Label;
        internal required Button Show;
        internal Control[] Actions => new Control[] { Show };
    }

    // Where the keyboard was last in a list: the list, the line and which of its actions (check box / edit / remove / show).
    private readonly record struct RowFocus(bool Rules, string Key, int Slot);

    private readonly Dictionary<Guid, RuleLine> _ruleLines = new();
    private readonly Dictionary<string, PostLine> _postLines = new();
    private TextBlock? _noRules, _noPosts;
    private RowFocus? _rowFocus;

    private static string PostKey(HiddenPost post) => post.Thread.Source + "/" + post.Thread.Board + "/" + post.Thread.Thread + "/" + post.Post;

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        RowFocus? found = null;
        foreach (RuleLine line in _ruleLines.Values)
        {
            int slot = Array.IndexOf(line.Actions, e.Source);
            if (slot >= 0) found = new RowFocus(true, line.Id.ToString("N"), slot);
        }
        foreach (PostLine line in _postLines.Values)
        {
            int slot = Array.IndexOf(line.Actions, e.Source);
            if (slot >= 0) found = new RowFocus(false, line.Key, slot);
        }
        _rowFocus = found;
    }

    private static void Sync(Panel panel, IReadOnlyList<Control> wanted)
    {
        for (int index = panel.Children.Count - 1; index >= 0; index--)
            if (!wanted.Contains(panel.Children[index])) panel.Children.RemoveAt(index);
        for (int index = 0; index < wanted.Count; index++)
        {
            if (index < panel.Children.Count && ReferenceEquals(panel.Children[index], wanted[index])) continue;
            int at = panel.Children.IndexOf(wanted[index]);
            if (at >= 0) panel.Children.Move(at, index);
            else panel.Children.Insert(index, wanted[index]);
        }
    }

    private void RenderRules(bool idle)
    {
        List<string> before = _rules.Children.OfType<Grid>().Select(line => ((RuleLine)line.Tag!).Id.ToString("N")).ToList();
        IReadOnlyList<PostFilterDialogModel.RuleRow> rows = _model.Rules;
        SetTabHeader(_rulesTab, "postFilter.tab.rules", rows.Count);
        Guid? editingId = _model.EditingRule?.Id;
        List<Control> wanted = new();
        HashSet<Guid> live = new();
        foreach (PostFilterDialogModel.RuleRow row in rows)
        {
            Guid id = row.Rule.Id;
            live.Add(id);
            if (!_ruleLines.TryGetValue(id, out RuleLine? line)) _ruleLines[id] = line = NewRuleLine(id);
            line.Label.Text = row.Label;
            line.Details.Text = row.Details;
            line.Enabled.IsChecked = row.Supported && row.Rule.Enabled;
            line.Enabled.IsEnabled = idle && row.Supported && !_model.IsEditingRule(id);
            AutomationProperties.SetName(line.Enabled, Texts.T("postFilter.enabled") + ": " + row.Label);
            line.Edit.Content = Texts.T("postFilter.edit");
            line.Edit.IsEnabled = idle && row.Supported && editingId != id;
            AutomationProperties.SetName(line.Edit, Texts.T("postFilter.edit") + ": " + row.Label);
            if (!row.Supported)
            {
                // Read-only rule: the disabled button says why, for the pointer and for screen readers.
                ToolTip.SetTip(line.Edit, Texts.T("postFilter.editUnsupported"));
                AutomationProperties.SetHelpText(line.Edit, Texts.T("postFilter.editUnsupported"));
            }
            else
            {
                line.Edit.ClearValue(ToolTip.TipProperty);
                line.Edit.ClearValue(AutomationProperties.HelpTextProperty);
            }
            line.Remove.Content = Texts.T("postFilter.remove");
            line.Remove.IsEnabled = idle;
            AutomationProperties.SetName(line.Remove, Texts.T("postFilter.remove") + ": " + row.Label);
            wanted.Add(line.Line);
        }
        foreach (Guid gone in _ruleLines.Keys.Where(id => !live.Contains(id)).ToList()) _ruleLines.Remove(gone);
        if (rows.Count == 0)
        {
            _noRules ??= new TextBlock { Classes = { "muted" } };
            _noRules.Text = Texts.T("postFilter.noRules");
            wanted.Add(_noRules);
        }
        Sync(_rules, wanted);
        RestoreRowFocus(true, before, rows.Select(row => row.Rule.Id.ToString("N")).ToList());
    }

    private void SetTabHeader(TabItem tab, string key, int count)
    {
        string label = Texts.T(key);
        if (_model.CanWrite) label += $" ({count.ToString("N0", Texts.Culture)})";
        tab.Header = label;
        AutomationProperties.SetName(tab, label);
    }

    private RuleLine NewRuleLine(Guid id)
    {
        CheckBox enabled = new() { Tag = id };
        TextBlock label = new() { TextWrapping = TextWrapping.Wrap };
        enabled.Content = label;
        enabled.IsCheckedChanged += (_, _) => { if (!_refreshing) _ = _model.SetEnabledAsync(id, enabled.IsChecked == true, _lifetime); };
        Button edit = new() { Tag = id, Classes = { "stretch-action", "wrap-action-text" } };
        edit.Click += (_, _) => BeginEdit(id);
        Button remove = new() { Tag = id, Classes = { "stretch-action", "wrap-action-text" } };
        remove.Click += async (_, _) => await _model.RemoveAsync(id, _lifetime);
        EqualWidthWrapPanel buttons = new()
        {
            Name = "PostFilterRuleActions",
            FillLine = false,
            MinColumns = 2,
            BalanceRows = true,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { edit, remove }
        };
        TextBlock details = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        StackPanel text = new() { MinWidth = WorkspaceMetrics.FormFieldMinWidth, Spacing = WorkspaceTokens.Space(2) };
        text.Children.Add(enabled); text.Children.Add(details);
        MinLineWrapPanel row = new()
        {
            // Edit and Remove stand on one right-hand edge for every rule, whatever the length of its text.
            KeepPairOnOneLine = true, AlignPairToEdges = true, ItemSpacing = WorkspaceMetrics.Space16, LineSpacing = WorkspaceMetrics.Space4,
            Children = { text, buttons }
        };
        Grid grid = new() { Children = { row } };
        RuleLine line = new() { Id = id, Line = grid, Enabled = enabled, Label = label, Details = details, Edit = edit, Remove = remove };
        grid.Tag = line;
        return line;
    }

    private void RenderPosts(bool idle)
    {
        List<string> before = _posts.Children.OfType<Grid>().Select(line => ((PostLine)line.Tag!).Key).ToList();
        IReadOnlyList<PostFilterDialogModel.HiddenRow> rows = _model.HiddenPosts;
        SetTabHeader(_postsTab, "postFilter.tab.posts", rows.Count);
        List<Control> wanted = new();
        HashSet<string> live = new();
        foreach (PostFilterDialogModel.HiddenRow row in rows)
        {
            string key = PostKey(row.Post);
            live.Add(key);
            if (!_postLines.TryGetValue(key, out PostLine? line)) _postLines[key] = line = NewPostLine(key, row.Post);
            line.Post = row.Post;
            line.Label.Text = row.Label;
            line.Show.Content = Texts.T("command.post.unhide");
            line.Show.IsEnabled = idle;
            AutomationProperties.SetName(line.Show, Texts.T("command.post.unhide") + ": " + row.Label);
            wanted.Add(line.Line);
        }
        foreach (string gone in _postLines.Keys.Where(key => !live.Contains(key)).ToList()) _postLines.Remove(gone);
        if (rows.Count == 0)
        {
            _noPosts ??= new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
            _noPosts.Text = Texts.T("postFilter.noPosts");
            wanted.Add(_noPosts);
        }
        Sync(_posts, wanted);
        RestoreRowFocus(false, before, rows.Select(row => PostKey(row.Post)).ToList());
    }

    private PostLine NewPostLine(string key, HiddenPost post)
    {
        Button show = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock label = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(label);
        grid.Children.Add(show); Grid.SetColumn(show, 1);
        PostLine line = new() { Key = key, Post = post, Line = grid, Label = label, Show = show };
        show.Click += async (_, _) => await _model.UnhideAsync(line.Post, _lifetime);
        grid.Tag = line;
        return line;
    }

    // The keyboard stays where the user was. Refreshing never replaces a line that is still there; if a line is gone, its action
    // moves to the next line (which took its place), else the previous one, and with no line left to the tab. While the dialog is
    // busy the lines are disabled (the focused control then loses the focus); the focus returns on the refresh that enables them.
    // A line can disappear during that busy time (the model reports the stored change before it is idle again), so the successor
    // is chosen on the refresh that removes the line and kept as the wanted place; the refresh that ends the busy time applies it.
    private void RestoreRowFocus(bool rules, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        if (_rowFocus is not { } wanted || wanted.Rules != rules) return;
        if (wanted.Key.Length > 0 && IndexOfKey(after, wanted.Key) < 0)
        {
            if (after.Count == 0) wanted = new RowFocus(rules, string.Empty, wanted.Slot);
            else
            {
                int removedAt = Math.Max(0, IndexOfKey(before, wanted.Key));
                wanted = new RowFocus(rules, after[Math.Min(removedAt, after.Count - 1)], wanted.Slot);
            }
            _rowFocus = wanted;
        }
        if (_model.IsBusy || !_model.CanWrite) return;
        IInputElement? focused = FocusManager?.GetFocusedElement();
        bool lost = focused == null || ReferenceEquals(focused, this)
            || focused is Visual visual && (!visual.IsAttachedToVisualTree() || focused is InputElement { IsEffectivelyEnabled: false });
        if (!lost) return;
        string key = wanted.Key;
        if (key.Length == 0)
        {
            // The list was emptied: the tab, unless lines came back meanwhile (then nothing is left to restore).
            _rowFocus = null;
            if (after.Count == 0) (rules ? _rulesTab : _postsTab).Focus();
            return;
        }
        Control[] actions = rules ? _ruleLines[Guid.ParseExact(key, "N")].Actions : _postLines[key].Actions;
        Control? target = actions.ElementAtOrDefault(wanted.Slot) is { IsEffectivelyEnabled: true } same ? same
            : actions.FirstOrDefault(action => action.IsEffectivelyEnabled);
        if (target == null) return;
        target.Focus();
        _rowFocus = new RowFocus(rules, key, Array.IndexOf(actions, target));
    }

    private static int IndexOfKey(IReadOnlyList<string> keys, string key)
    {
        for (int index = 0; index < keys.Count; index++)
            if (string.Equals(keys[index], key, StringComparison.Ordinal)) return index;
        return -1;
    }

    private void Detach()
    {
        if (_closed) return;
        _closed = true;
        _model.Changed -= OnModelChanged;
        Texts.Changed -= OnTextsChanged;
        _pattern.PropertyChanged -= OnPatternChanged;
        KeyDown -= OnKeyDown;
        GotFocus -= OnGotFocus;
    }
}
