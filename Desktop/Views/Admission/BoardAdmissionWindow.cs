using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Data;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Admission;
using MeowChan.Boards.Base;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

internal sealed record BoardAdmissionSelection(IReadOnlyDictionary<string, BoardAdmissionPolicy> Policies, bool DirectFuture,
    IReadOnlyDictionary<string, string[]>? Reactivations = null);

/// <summary>A detached draft. Only its caller may commit the returned selection.</summary>
internal sealed partial class BoardAdmissionWindow : Window, IDisposable
{
    private sealed record Choice<T>(T Value, string Label) { public override string ToString() => Label; }
    private sealed class Draft
    {
        public required string Url;
        public required BoardAdmissionPolicy Initial;
        public List<RuleEditor> Editors = new();
        public Dictionary<string, ThreadAdmissionException> Exceptions = new(StringComparer.Ordinal);
        public HashSet<string> Reactivated = new(StringComparer.Ordinal);
        public List<PreviewRow> Rows = new();
        public required StackPanel RulePanel;
        public required Button Add;
        public required Button Clear;
        public Expander? RulesSection; // only where the view folds the text rules (Barebones)
        public required TextBlock Summary;
        public required Grid MatchesRow;
        public required TextBlock Matches;
        public required Button Reinclude;
        public required TextBlock Status;
        public required ListBox List;
        public required Button Retry;
        public Exception? Failure;
        public bool Loaded;
        public bool Loading;
        public SuggestionPanel? Suggestions;
        public required WorkspaceBanner NarrowingWarning;
        public required WatcherFields Watcher;
    }
    private sealed record RuleEditor(ComboBox Field, ComboBox Action, TextBox Text, Button Remove, Control Control);
    private sealed class PreviewRow : INotifyPropertyChanged
    {
        public required BoardCatalogThread Thread;
        public required Action<bool> Choose;
        public required Action Reset;
        private bool _included;
        private string _reasonKey = string.Empty;
        public bool Included { get => _included; set { if (_included != value) Choose(value); } }
        public string Title => "#" + Thread.Id + " · " + Thread.Title
            + (Thread.AlreadyWatching ? " · " + Texts.T(Thread.ManuallyWatching ? "wizard.manualWatch" : "wizard.existingWatch") : string.Empty);
        public string OpeningPost => Thread.OpeningPost.Length > 350 ? Thread.OpeningPost[..350] + "…" : Thread.OpeningPost;
        public string Reason => Texts.T(_reasonKey);
        public string ResetLabel => Texts.T("wizard.resetChoice");
        public string ResetName => Texts.T("wizard.resetChoiceForThread", Title);
        public string ResetHint => Texts.T("wizard.resetChoiceHint");
        // "Use rules again" belongs to a thread with an individual choice of its own; on a row the text rules (or the
        // defaults) decide there is nothing to take back. The control keeps its place, only quiet and out of reach, so the
        // list does not jump when a choice is made or reset.
        public bool ShowReset => _reasonKey == "wizard.reason.manual";
        public double ResetWidth => ShowReset ? double.NaN : 0;
        public double ResetOpacity => ShowReset ? 1 : 0;
        public AccessibilityView ResetAccessibility => ShowReset ? AccessibilityView.Default : AccessibilityView.Raw;
        public void RefreshTexts() => PropertyChanged?.Invoke(this, new(string.Empty));
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update(BoardAdmissionDecision decision)
        {
            _included = decision.Included;
            _reasonKey = "wizard.reason." + decision.Reason;
            RefreshTexts();
        }
    }
    private readonly List<Draft> _drafts = new();
    private readonly DialogContentSize _catalogSize = new();
    private readonly WorkView _view;
    private readonly Func<string, CancellationToken, Task<BoardAdmissionPreview>> _preview;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Button _apply;
    private readonly CheckBox _direct;
    private readonly TextBlock _total = new() { Name = "BoardAdmissionTotal", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly List<Action> _textUpdates = new();
    private bool _applyingTexts;
    private bool _disposed;
    private bool _closing;

    /// <summary>
    /// <paramref name="view"/> is the work view the dialog opens in (plan AP5 §1.14): only the text rules fold, and only in
    /// Barebones; the board list, the preview with its counts and reasons and Apply/Cancel never change. The default is
    /// the unreduced layout.
    /// </summary>
    public BoardAdmissionWindow(IEnumerable<string> urls, Func<string, BoardAdmissionPolicy> readPolicy,
        Func<string, CancellationToken, Task<BoardAdmissionPreview>> preview, bool showWizard, WorkView view = WorkView.Simple,
        Func<string, CancellationToken, Task<BoardTitleSuggestions>>? suggest = null, bool alreadyWatching = false,
        int defaultWatcherInterval = Config.BoardWatcherIntervalMinutesDefault, bool allowPreferenceChange = true)
    {
        _preview = preview;
        _view = view;
        Title = Texts.T("wizard.title");
        // Modals plan MD3: a modal assistant on the XL step (size, centring, screen fit, no taskbar entry, no minimize).
        MeowChan.Desktop.Controls.DialogWindow.Configure(this, DialogSize.XL, modal: true);
        // The board tabs and batch actions stay fixed. The active tab scrolls its board controls and catalog list independently.
        var selectionHelp = new HelpButton
        {
            Name = "BoardAdmissionHelpButton", HelpKey = "help.admissionRules",
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, TabIndex = 0
        };
        var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8 };
        var tabs = new TabControl
        {
            Name = "BoardAdmissionTabs", TabIndex = 1,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        tabs.Styles.Add(new Style(selector => selector.OfType<TabControl>().Template().OfType<ItemsPresenter>().Name("PART_ItemsPresenter"))
        { Setters = { new Setter(Layoutable.MarginProperty, new Thickness(0, 0, WorkspaceMetrics.InputHeight + WorkspaceMetrics.Space8, 0)) } });
        var items = new List<TabItem>();
        foreach (string url in urls.Distinct(StringComparer.Ordinal))
        {
            var rulePanel = new StackPanel { Spacing = 8 };
            var summary = new TextBlock { Name = "BoardAdmissionSummary", Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
            var matches = Help(string.Empty); matches.Name = "BoardAdmissionMatches"; matches.IsVisible = false; matches.VerticalAlignment = VerticalAlignment.Center;
            var reinclude = new Button { Name = "BoardAdmissionReinclude", IsEnabled = false, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            var matchesRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, IsVisible = false };
            matchesRow.Children.Add(matches);
            Grid.SetColumn(reinclude, 1);
            matchesRow.Children.Add(reinclude);
            var status = Help(Texts.T("wizard.loading")); status.Name = "BoardAdmissionStatus";
            var list = Localized(new ListBox { Name = "BoardAdmissionPreview", ItemTemplate = MakeTemplate(), MinHeight = 64 },
                c => AutomationProperties.SetName(c, Texts.T("wizard.previewTitle")));
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
            { Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
            var retry = Localized(new Button { Name = "BoardAdmissionRetry", IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left }, c => c.Content = Texts.T("wizard.retry"));
            var add = Localized(new Button { Name = "BoardAdmissionAddRule" }, c =>
            {
                c.Content = Texts.T("wizard.ruleAdd");
                RefreshCommandHelp(c, "admission.add-rule");
            });
            IconButtons.WithText(add, CommandCatalog.Get("admission.add-rule").Icon);
            var clear = Localized(new Button { Name = "BoardAdmissionClearTextRules" }, c =>
            {
                c.Content = Texts.T("wizard.clearTextRules");
                AutomationProperties.SetName(c, Texts.T("wizard.clearTextRules"));
                AutomationProperties.SetHelpText(c, Texts.T("wizard.clearTextRulesHint"));
                ToolTip.SetTip(c, Texts.T("wizard.clearTextRulesHint"));
            });
            ToolTip.SetShowOnDisabled(clear, true);
            IconButtons.WithText(clear, "x");
            BoardAdmissionPolicy initial = readPolicy(url);
            var draft = new Draft { Url = url, Initial = initial, RulePanel = rulePanel, Add = add, Clear = clear, Summary = summary,
                Status = status, List = list, MatchesRow = matchesRow, Matches = matches, Reinclude = reinclude, Retry = retry,
                Suggestions = suggest == null ? null : CreateSuggestionPanel(), NarrowingWarning = CreateNarrowingWarning(alreadyWatching),
                Watcher = CreateWatcherFields(initial, !alreadyWatching && ReferenceEquals(initial, BoardAdmissionPolicy.All), defaultWatcherInterval) };
            AutomationProperties.SetAutomationId(summary, "BoardAdmissionSummary");
            AutomationProperties.SetAutomationId(status, "BoardAdmissionStatus");
            AutomationProperties.SetAutomationId(retry, "BoardAdmissionRetry");
            reinclude.Click += (_, _) => ReincludeMatches(draft);
            draft.Exceptions = new(draft.Initial.Exceptions, StringComparer.Ordinal);
            _drafts.Add(draft);
            var header = new StackPanel { Spacing = 8 };
            if (draft.Suggestions is { } suggestions) header.Children.Add(suggestions.View);
            header.Children.Add(draft.NarrowingWarning);
            header.Children.Add(draft.Watcher.View);
            // The rules block (title + add/clear toolbar, rule rows). Where the view folds it, the title becomes the section header.
            var rulesBlock = new StackPanel { Spacing = 8 };
            bool foldRules = WorkViewPolicy.Resolve(RulesSectionId, _view) == Presence.Collapsed;
            add.Click += (_, _) => AddRule(draft, new(ThreadTextField.TitleAndOpeningPost, ThreadTextAction.Exclude, string.Empty));
            clear.Click += (_, _) => ClearTextRules(draft);
            var ruleActions = new WrapPanel { Orientation = Orientation.Horizontal, Classes = { "workspace-toolbar" } };
            if (!foldRules)
                ruleActions.Children.Add(Localized(new TextBlock
                {
                    Classes = { "section-title" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0)
                }, c => c.Text = Texts.T("wizard.rulesTitle")));
            ruleActions.Children.Add(add); ruleActions.Children.Add(clear);
            rulesBlock.Children.Add(ruleActions);
            rulesBlock.Children.Add(rulePanel);
            if (foldRules)
            {
                // R6: rules already in use (a saved policy) open the section; it is closed only when there is nothing to see.
                var section = new Expander { Name = "BoardAdmissionTextRules", Content = rulesBlock, HorizontalAlignment = HorizontalAlignment.Stretch };
                WorkViewElement.SetId(section, RulesSectionId);
                draft.RulesSection = section;
                WorkViewPresenter.ApplyExpander(section, _view, viewChanged: true, nonDefaultState: draft.Initial.Rules.Count > 0);
                header.Children.Add(section);
            }
            else header.Children.Add(rulesBlock);
            var previewHeader = new StackPanel { Spacing = 4 };
            previewHeader.Children.Add(status); previewHeader.Children.Add(summary); previewHeader.Children.Add(matchesRow);
            retry.Click += async (_, _) =>
            {
                await LoadAsync(draft);
                await LoadSuggestionCatalogCountsAsync(draft);
            };
            previewHeader.Children.Add(retry);
            var divider = new Border
            {
                Height = 1, IsHitTestVisible = false,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Divider")
            };
            var headerScroll = new ScrollViewer
            {
                Name = "BoardAdmissionHeaderScroll", Content = header,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            // Count the preview summary or retry controls at their measured height before sharing space with the rules.
            var content = new CappedAutoRowGrid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), CappedRow = 0,
                RowSpacing = 8, Margin = new Thickness(0, 8, 0, 0)
            };
            content.RowDefinitions[3].MinHeight = list.MinHeight;
            retry.PropertyChanged += (_, change) =>
            {
                if (change.Property != IsVisibleProperty) return;
                // With no catalogue, give the rules the spare height and keep a minimal preview slot.
                content.RowDefinitions[3].Height = retry.IsVisible ? new GridLength(list.MinHeight) : GridLength.Star;
                _catalogSize.Update(this, _drafts.All(item => item.Retry.IsVisible),
                    new Size(ClientSize.Width, WorkspaceMetrics.DialogMinimumSize(DialogSize.XL).Height));
            };
            content.Children.Add(headerScroll);
            Grid.SetRow(divider, 1);
            content.Children.Add(divider);
            Grid.SetRow(previewHeader, 2);
            content.Children.Add(previewHeader);
            Grid.SetRow(list, 3);
            content.Children.Add(list);
            var tab = new TabItem
            {
                Header = new Uri(url).Host + new Uri(url).AbsolutePath, Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            ToolTip.SetTip(tab, url);
            items.Add(tab);
            foreach (var rule in draft.Initial.Rules) AddRule(draft, rule);
        }
        tabs.ItemsSource = items;
        body.Children.Add(tabs);
        body.Children.Add(selectionHelp);
        // The apply rules are the Apply button's accessible help (RefreshTotal); the footer shows only the joint total, so the dialog does
        // not explain itself twice (UX round 3). The direct-future choice stays fixed below the preview.
        _direct = Localized(new CheckBox { Name = "BoardAdmissionDirectFuture", IsChecked = !showWizard, IsVisible = allowPreferenceChange, TabIndex = 2 }, c =>
        {
            c.Content = Wrapped(Texts.T("wizard.directFuture"));
            AutomationProperties.SetName(c, Texts.T("wizard.directFuture"));
        });
        Grid.SetRow(_direct, 1);
        body.Children.Add(_direct);
        var cancel = Localized(new Button { Name = "BoardAdmissionCancel" }, c =>
        {
            c.Content = Texts.T("action.cancel");
            RefreshCommandHelp(c, "admission.cancel");
        });
        AutomationProperties.SetAutomationId(cancel, "BoardAdmissionCancel");
        cancel.Click += (_, _) => Close();
        _apply = Localized(new Button { Name = "BoardAdmissionApply", IsEnabled = false }, c =>
        {
            c.Content = Texts.T("wizard.apply");
            AutomationProperties.SetName(c, Texts.T("wizard.apply"));
        });
        ToolTip.SetShowOnDisabled(_apply, true);
        AutomationProperties.SetAutomationId(_apply, "BoardAdmissionApply");
        _apply.Classes.Add("primary"); _apply.Click += (_, _) => Accept();
        // Apply is the primary action right-most; the joint total keeps the full width above. Catalog failures stay tab-local next
        // to their Retry, so the frame needs no error strip of its own.
        MeowChan.Desktop.Controls.DialogWindow.Frame(this, DialogFrame.Build(header: null,
            DialogFrame.Body(body),
            MeowChan.Desktop.Controls.DialogFooter.Build(_apply, new Control[] { cancel }, _total, statusAbove: true),
            fillBody: true), modal: true);
        Opened += async (_, _) => await LoadPreviewsAsync();
        if (suggest != null) Opened += async (_, _) => await LoadSuggestionsAsync(suggest);
        Texts.Changed += OnTextsChanged;
        ApplyTexts();
        Closed += (_, _) => Dispose();
        Closing += (_, _) => { if (!_disposed) { _closing = true; Texts.Changed -= OnTextsChanged; _cancel.Cancel(); } };
        KeyDown += (_, e) =>
        {
            if (e.Handled || MeowChan.Desktop.Commands.ShortcutService.IsCapturing) return;
            if (e.Key != Avalonia.Input.Key.Escape) MeowChan.Desktop.Commands.CommandBindings.RouteVisibleActions(this, e);
        };
        // Escape is the fixed dismissal of the dialog policy, never while a shortcut is being recorded.
        MeowChan.Desktop.Controls.DialogEscape.Attach(this, tryCancelLocal: () => MeowChan.Desktop.Commands.ShortcutService.IsCapturing);
        Opened += (_, _) =>
        {
            MeowChan.Desktop.Commands.LegacyCommandAdapters.Register(this);
            MeowChan.Desktop.Commands.CommandBindings.ObservePresentation(_apply, RefreshTotal);
            RefreshTotal();
        };
    }
    private T Localized<T>(T control, Action<T> update) where T : Control
    {
        update(control);
        _textUpdates.Add(() => update(control));
        return control;
    }

    private static void RefreshCommandHelp(Control control, string id, bool preserveHelp = false)
    {
        // BindExisting (used by LegacyCommandAdapters) skips already registered
        // controls. Reuse its tooltip formatter without registering another action
        // or presentation observer; Localized reapplies this on language changes.
        string tip = MeowChan.Desktop.Commands.CommandBindings.Tooltip(id);
        ToolTip.SetTip(control, tip);
        if (!preserveHelp) AutomationProperties.SetHelpText(control, tip);
    }

    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing && !_disposed)
            ApplyTexts();
    });

    private void ApplyTexts()
    {
        if (_closing || _disposed) return;
        Title = Texts.T("wizard.title");
        _applyingTexts = true;
        try
        {
            foreach (var update in _textUpdates) update();
            foreach (var draft in _drafts)
            {
                foreach (var editor in draft.Editors) ApplyEditorTexts(editor);
                foreach (var row in draft.Rows) row.RefreshTexts();
                RefreshCommandHelp(draft.Retry, "admission.retry-catalog");
                RefreshCommandHelp(draft.Reinclude, "admission.reinclude");
                draft.Status.Text = draft.Failure != null ? CatalogFailureText(draft.Failure)
                    : !draft.Loaded ? Texts.T("wizard.loading")
                    : draft.Rows.Count == 0 ? Texts.T("wizard.empty") : Texts.T("wizard.previewLoaded");
                // Refresh even hidden materialized action text.
                draft.Reinclude.Content = Texts.Count("wizard.reinclude", 0);
            }
        }
        finally { _applyingTexts = false; }
        foreach (var draft in _drafts) Refresh(draft);
        RefreshCommandHelp(_apply, "admission.apply", preserveHelp: true);
        // Reset controls are materialized by the list template, not owned by the
        // static label callbacks. Never overwrite their per-thread name/help bindings.
        foreach (var reset in this.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Name == "BoardAdmissionResetChoice"))
            RefreshCommandHelp(reset, "admission.reset-choice", preserveHelp: true);
        RefreshTotal();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closing = true;
        Texts.Changed -= OnTextsChanged;
        _cancel.Cancel();
        _cancel.Dispose();
    }

    private static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Help(string text) => new() { Text = text, Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
    private static FuncDataTemplate<PreviewRow> MakeTemplate() => new((row, _) =>
    {
        if (row == null) return new TextBlock();
        var panel = new StackPanel { Spacing = 2, DataContext = row };
        var title = Wrapped(string.Empty);
        title.Bind(TextBlock.TextProperty, new Binding(nameof(PreviewRow.Title)));
        var include = new CheckBox { Name = "BoardAdmissionInclude", Content = title, VerticalAlignment = VerticalAlignment.Center };
        include.Bind(AutomationProperties.NameProperty, new Binding(nameof(PreviewRow.Title)));
        include.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(PreviewRow.Included)) { Mode = BindingMode.TwoWay });
        var reason = Help(row.Reason);
        reason.Bind(TextBlock.TextProperty, new Binding(nameof(PreviewRow.Reason)));
        var decision = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        reason.VerticalAlignment = VerticalAlignment.Center;
        var reset = new Button
        {
            Name = "BoardAdmissionResetChoice",
            MinWidth = 0,
            Padding = new Thickness(8, 4),
            [!Layoutable.MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        }.CaptionText();
        reset.Classes.Add("ghost"); // a repeated per-row action: quiet at rest, outlined on hover or focus
        reset.Bind(ContentControl.ContentProperty, new Binding(nameof(PreviewRow.ResetLabel)));
        reset.Bind(AutomationProperties.NameProperty, new Binding(nameof(PreviewRow.ResetName)));
        reset.Bind(AutomationProperties.HelpTextProperty, new Binding(nameof(PreviewRow.ResetHint)));
        reset.Bind(Layoutable.WidthProperty, new Binding(nameof(PreviewRow.ResetWidth)));
        reset.Bind(Visual.OpacityProperty, new Binding(nameof(PreviewRow.ResetOpacity)));
        reset.Bind(InputElement.IsHitTestVisibleProperty, new Binding(nameof(PreviewRow.ShowReset)));
        reset.Bind(InputElement.FocusableProperty, new Binding(nameof(PreviewRow.ShowReset)));
        reset.Bind(AutomationProperties.AccessibilityViewProperty, new Binding(nameof(PreviewRow.ResetAccessibility)));
        // Initialize the tooltip at materialization time. The richer Name/HelpText
        // bindings remain owned by the row; the adapter only owns the tooltip.
        MeowChan.Desktop.Commands.CommandBindings.BindExisting(reset, "admission.reset-choice", preserveHelp: true);
        reset.Click += (_, _) =>
        {
            // The button goes quiet once the choice is gone: keyboard focus moves to the thread's own checkbox first.
            if (reset.IsKeyboardFocusWithin) include.Focus(Avalonia.Input.NavigationMethod.Tab);
            row.Reset();
        };
        decision.Children.Add(include);
        Grid.SetColumn(reason, 1); decision.Children.Add(reason);
        Grid.SetColumn(reset, 2); decision.Children.Add(reset);
        panel.Children.Add(decision);
        if (!string.IsNullOrWhiteSpace(row.OpeningPost))
        {
            var openingPost = new TextBlock
            {
                Text = row.OpeningPost, Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(openingPost, row.Thread.OpeningPost);
            panel.Children.Add(openingPost);
        }
        return panel;
    });
    private void AddRule(Draft draft, ThreadTextRule rule, SuggestionEditor? suggestion = null)
    {
        var fields = new[] { new Choice<ThreadTextField>(ThreadTextField.Title, Texts.T("wizard.titleField")), new Choice<ThreadTextField>(ThreadTextField.OpeningPost, Texts.T("wizard.opField")), new Choice<ThreadTextField>(ThreadTextField.TitleAndOpeningPost, Texts.T("wizard.bothField")) };
        var actions = new[] { new Choice<ThreadTextAction>(ThreadTextAction.Include, Texts.T("wizard.include")), new Choice<ThreadTextAction>(ThreadTextAction.Exclude, Texts.T("wizard.exclude")) };
        var field = new ComboBox { ItemsSource = fields, SelectedItem = fields.First(item => item.Value == rule.Field), MinWidth = 145 };
        var action = new ComboBox { ItemsSource = actions, SelectedItem = actions.First(item => item.Value == rule.Action), MinWidth = 110 };
        var text = new TextBox { Name = "BoardAdmissionRuleText", Text = rule.Contains, PlaceholderText = Texts.T("wizard.contains") };
        AutomationProperties.SetAutomationId(field, "BoardAdmissionRuleField");
        AutomationProperties.SetAutomationId(action, "BoardAdmissionRuleAction");
        AutomationProperties.SetAutomationId(text, "BoardAdmissionRuleText");
        AutomationProperties.SetName(field, Texts.T("wizard.ruleField"));
        AutomationProperties.SetName(action, Texts.T("wizard.ruleAction"));
        AutomationProperties.SetName(text, Texts.T("wizard.ruleText"));
        var remove = new Button { Name = "BoardAdmissionRemoveRule" }; WorkspaceIcons.MakeSquare(remove, WorkspaceIcons.Close, Texts.T("wizard.removeRule"), subtle: false);
        RefreshCommandHelp(remove, "admission.remove-rule");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8 };
        grid.Children.Add(field); Grid.SetColumn(action, 1); grid.Children.Add(action); Grid.SetColumn(text, 2); grid.Children.Add(text); Grid.SetColumn(remove, 3); grid.Children.Add(remove);
        bool stacked = false;
        grid.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 560;
            if (narrow == stacked) return;
            stacked = narrow;
            grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*,*,Auto" : "Auto,Auto,*,Auto");
            grid.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
            grid.RowSpacing = narrow ? 8 : 0;
            field.MinWidth = narrow ? 0 : 145;
            action.MinWidth = narrow ? 0 : 110;
            Grid.SetRow(text, narrow ? 1 : 0);
            Grid.SetColumn(text, narrow ? 0 : 2);
            Grid.SetColumnSpan(text, narrow ? 2 : 1);
            Grid.SetRow(remove, narrow ? 1 : 0);
            Grid.SetColumn(remove, narrow ? 2 : 3);
        };
        var editor = new RuleEditor(field, action, text, remove, grid); draft.Editors.Add(editor); draft.RulePanel.Children.Add(grid);
        if (suggestion != null) suggestion.Editor = editor;
        field.SelectionChanged += (_, _) => Refresh(draft); action.SelectionChanged += (_, _) => Refresh(draft);
        text.TextChanged += (_, _) => Refresh(draft);
        remove.Click += (_, _) => RemoveRule(draft, editor);
        if (_apply != null) Refresh(draft);
    }
    private void RemoveRule(Draft draft, RuleEditor editor)
    {
        draft.Editors.Remove(editor);
        draft.RulePanel.Children.Remove(editor.Control);
        Refresh(draft);
    }

    private static void ApplyEditorTexts(RuleEditor editor)
    {
        // Capture semantic values before replacing choices; SelectionChanged must not
        // evaluate a partially refreshed editor or change any user-authored text.
        var field = ((Choice<ThreadTextField>)editor.Field.SelectedItem!).Value;
        var action = ((Choice<ThreadTextAction>)editor.Action.SelectedItem!).Value;
        var fields = new[] { new Choice<ThreadTextField>(ThreadTextField.Title, Texts.T("wizard.titleField")), new Choice<ThreadTextField>(ThreadTextField.OpeningPost, Texts.T("wizard.opField")), new Choice<ThreadTextField>(ThreadTextField.TitleAndOpeningPost, Texts.T("wizard.bothField")) };
        var actions = new[] { new Choice<ThreadTextAction>(ThreadTextAction.Include, Texts.T("wizard.include")), new Choice<ThreadTextAction>(ThreadTextAction.Exclude, Texts.T("wizard.exclude")) };
        editor.Field.ItemsSource = fields;
        editor.Field.SelectedItem = fields.First(item => item.Value == field);
        editor.Action.ItemsSource = actions;
        editor.Action.SelectedItem = actions.First(item => item.Value == action);
        editor.Text.PlaceholderText = Texts.T("wizard.contains");
        AutomationProperties.SetName(editor.Field, Texts.T("wizard.ruleField"));
        AutomationProperties.SetName(editor.Action, Texts.T("wizard.ruleAction"));
        AutomationProperties.SetName(editor.Text, Texts.T("wizard.ruleText"));
        AutomationProperties.SetName(editor.Remove, Texts.T("wizard.removeRule"));
        RefreshCommandHelp(editor.Remove, "admission.remove-rule");
    }

    private void ClearTextRules(Draft draft)
    {
        // Once all text rules are cleared, the clear action disables itself: move keyboard focus to Add rule first.
        if (draft.Clear.IsKeyboardFocusWithin) draft.Add.Focus(NavigationMethod.Tab);
        draft.Editors.Clear();
        draft.RulePanel.Children.Clear();
        Refresh(draft);
    }
    private static bool RulesValid(Draft draft) => draft.Editors.All(editor => !string.IsNullOrWhiteSpace(editor.Text.Text));
    private bool CanApply => _drafts.All(draft => draft.Loaded && RulesValid(draft) && ReadWatcherInterval(draft.Watcher.Interval.Text, out _));
    private static ThreadTextRule ReadRule(RuleEditor editor) => new(((Choice<ThreadTextField>)editor.Field.SelectedItem!).Value,
        ((Choice<ThreadTextAction>)editor.Action.SelectedItem!).Value, editor.Text.Text ?? string.Empty);
    private static BoardAdmissionPolicy Policy(Draft draft) => new(draft.Editors.Select(ReadRule), draft.Exceptions);
    private const string RulesSectionId = "dialogs.board-admission.text-rules";

    // The folded text-rules section names how many rules it holds (R6) and opens by itself when a rule needs attention.
    private void RefreshRulesSection(Draft draft, bool valid)
    {
        if (draft.RulesSection is not { } section) return;
        int count = draft.Editors.Count;
        section.Header = Texts.T("wizard.rulesTitle") + (count > 0 ? " · " + Texts.Count("workview.activeCount", count) : string.Empty);
        if (!valid) section.IsExpanded = true;
    }

    private void Refresh(Draft draft)
    {
        if (_applyingTexts || _closing || _disposed) return;
        bool hasRules = draft.Editors.Count > 0;
        if (!hasRules && draft.Clear.IsKeyboardFocusWithin) draft.Add.Focus(NavigationMethod.Tab);
        draft.Clear.IsEnabled = hasRules;
        bool valid = RulesValid(draft);
        RefreshRulesSection(draft, valid);
        RefreshSuggestions(draft);
        RefreshWatcherName(draft);
        foreach (RuleEditor editor in draft.Editors)
        {
            bool invalid = string.IsNullOrWhiteSpace(editor.Text.Text);
            editor.Text.Classes.Set("workspace-invalid", invalid);
            AutomationProperties.SetHelpText(editor.Text, invalid ? Texts.T("wizard.invalid") : string.Empty);
        }
        // "Preview loaded" only matters while there is nothing else to say: the board summary below replaces it.
        draft.Status.IsVisible = !(draft.Loaded && draft.Failure == null && draft.Rows.Count > 0);
        draft.Summary.Classes.Set("workspace-error", !valid);
        draft.Summary.IsVisible = !valid || draft.Loaded;
        bool showMatches = valid && draft.Loaded;
        draft.MatchesRow.IsVisible = showMatches;
        draft.Matches.IsVisible = showMatches;
        draft.Reinclude.IsVisible = showMatches;
        if (!valid) { draft.Summary.Text = Texts.T("wizard.invalid"); draft.Matches.Text = string.Empty; draft.Reinclude.IsEnabled = false; }
        else if (!draft.Loaded)
        {
            draft.Summary.Text = string.Empty; draft.Matches.Text = string.Empty; draft.Reinclude.IsEnabled = false;
        }
        else
        {
            var policy = Policy(draft); int included = 0;
            // Explain text matching separately from persisted exclusions. A matching
            // removed thread must remain visible and explicitly reactivatable.
            var rulesOnly = new BoardAdmissionPolicy(policy.Rules);
            bool Matches(PreviewRow row) => rulesOnly.Evaluate(row.Thread, honorSuppression: false).Included;
            foreach (var row in draft.Rows)
            {
                var decision = policy.Evaluate(row.Thread, !draft.Reactivated.Contains(row.Thread.Url)); row.Update(decision);
                if (decision.Included) included++;
            }
            // One count line per board; the footer only adds the preview progress and the joint total.
            draft.Summary.Text = Texts.Count("wizard.boardSummary", draft.Rows.Count, draft.Rows.Count, included, draft.Rows.Count - included);
            int removedMatches = draft.Rows.Count(row => Matches(row) && PreviouslyExcluded(draft, row));
            draft.Matches.Text = Texts.T("wizard.matches", draft.Rows.Count(Matches), removedMatches);
            draft.Reinclude.Content = Texts.Count("wizard.reinclude", removedMatches);
            draft.Reinclude.IsEnabled = removedMatches > 0;
            // With nothing to include again the action is not shown ("include 0 matches"), but it keeps its
            // place: the list must not jump under the pointer when the last excluded match is ticked.
            SetReincludeShown(draft.Reinclude, removedMatches > 0);
            PreviewRow[] ordered = draft.Rows.OrderByDescending(Matches).ThenByDescending(row => row.Included).ToArray();
            if (draft.List.ItemsSource is not IEnumerable<PreviewRow> current || !current.SequenceEqual(ordered))
                draft.List.ItemsSource = ordered;
        }
        RefreshTotal();
    }
    private void RefreshTotal()
    {
        if (_closing || _disposed) return;
        bool ready = CanApply;
        _apply.IsEnabled = ready;
        int loaded = _drafts.Count(draft => draft.Loaded);
        int invalidIntervals = _drafts.Count(draft => !ReadWatcherInterval(draft.Watcher.Interval.Text, out _));
        int invalid = _drafts.Count(draft => !RulesValid(draft) || !ReadWatcherInterval(draft.Watcher.Interval.Text, out _));
        string pending = Texts.T("wizard.batchPending", loaded, _drafts.Count, invalid);
        if (invalidIntervals > 0)
            pending += " · " + Texts.T("wizard.watcher.interval") + ": " + Texts.T("wizard.watcher.intervalInvalid",
                Config.BoardWatcherIntervalMinutesMinimum, Config.BoardWatcherIntervalMinutesMaximum);
        _total.Text = ready
            ? BatchReadyText(loaded, _drafts.Count, _drafts.Sum(draft => draft.Rows.Count(row => row.Included)))
            : pending;
        ToolTip.SetTip(_apply, CommandBindings.Tooltip("admission.apply", ready ? null : _total.Text));
        AutomationProperties.SetHelpText(_apply, ready ? Texts.T("wizard.applyHint") : _total.Text + " " + Texts.T("wizard.applyHint"));
    }
    private static void SetReincludeShown(Button button, bool shown)
    {
        button.Opacity = shown ? 1 : 0;
        button.IsHitTestVisible = shown;
        button.Focusable = shown;
        AutomationProperties.SetAccessibilityView(button, shown ? AccessibilityView.Default : AccessibilityView.Raw);
    }
    internal static string BatchReadyText(int loaded, int boards, int watched) =>
        Texts.Count("wizard.batchReady", watched, loaded, boards, watched);
    private static bool PreviouslyExcluded(Draft draft, PreviewRow row) =>
        row.Thread.Suppressed && !draft.Reactivated.Contains(row.Thread.Url)
        || draft.Exceptions.TryGetValue(row.Thread.Url, out var choice) && choice == ThreadAdmissionException.Exclude;

    private void ReincludeMatches(Draft draft)
    {
        if (draft.Reinclude.IsKeyboardFocusWithin) draft.List.Focus(NavigationMethod.Tab);
        var rulesOnly = new BoardAdmissionPolicy(Policy(draft).Rules);
        foreach (var row in draft.Rows.Where(row => PreviouslyExcluded(draft, row)
            && rulesOnly.Evaluate(row.Thread, honorSuppression: false).Included))
        {
            draft.Exceptions[row.Thread.Url] = ThreadAdmissionException.Include;
            draft.Reactivated.Add(row.Thread.Url);
        }
        Refresh(draft);
    }

    private async Task LoadPreviewsAsync()
    {
        var counts = new List<Task>();
        foreach (Draft draft in _drafts)
        {
            if (_closing) break;
            await LoadAsync(draft);
            counts.Add(LoadSuggestionCatalogCountsAsync(draft));
        }
        await Task.WhenAll(counts);
    }

    private async Task LoadAsync(Draft draft)
    {
        if (draft.Loading || _closing) return;
        draft.Loading = true;
        draft.Failure = null;
        if (draft.Suggestions is { } suggestions) suggestions.CatalogCounts = null;
        draft.Loaded = false; draft.Status.Text = Texts.T("wizard.loading");
        draft.Status.Classes.Set("workspace-error", false);
        Refresh(draft);
        draft.Retry.IsEnabled = false; draft.List.IsEnabled = false;
        try
        {
            var preview = await _preview(draft.Url, _cancel.Token);
            if (_closing) return;
            draft.Watcher.BoardCode = preview.BoardCode ?? new Uri(draft.Url).AbsolutePath.Trim('/');
            draft.Watcher.Name.PlaceholderText = preview.Name;
            draft.Rows = preview.Threads.Select(thread => new PreviewRow
            {
                Thread = thread,
                Choose = include => { draft.Exceptions[thread.Url] = include ? ThreadAdmissionException.Include : ThreadAdmissionException.Exclude; if (include) draft.Reactivated.Add(thread.Url); else draft.Reactivated.Remove(thread.Url); Refresh(draft); },
                Reset = () => { draft.Exceptions.Remove(thread.Url); draft.Reactivated.Remove(thread.Url); Refresh(draft); }
            }).ToList();
            draft.List.ItemsSource = draft.Rows;
            draft.Loaded = true;
            draft.Status.Text = draft.Rows.Count == 0 ? Texts.T("wizard.empty") : Texts.T("wizard.previewLoaded");
            draft.Retry.IsVisible = false; draft.List.IsEnabled = true;
            Refresh(draft);
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_closing)
            {
                draft.Failure = exception;
                draft.Status.Text = CatalogFailureText(exception);
                draft.Status.Classes.Set("workspace-error", true);
                draft.Retry.IsVisible = true;
                RefreshTotal();
            }
        }
        finally { draft.Loading = false; if (!_closing && !_disposed) draft.Retry.IsEnabled = true; }
    }

    private static string CatalogFailureText(Exception exception)
    {
        if (exception is SourceCheckDeferredException deferred)
            return Texts.T("wizard.catalogDeferred", TimestampText.Detail(deferred.RetryAt));

        string message = exception.Message.TrimEnd();
        if (message.Length == 0 || !".!?…。！？".Contains(message[^1]))
            return Texts.T("wizard.failed", message);

        string format = Texts.T("wizard.failed").Replace("{0}.", "{0}", StringComparison.Ordinal)
            .Replace("{0}。", "{0}", StringComparison.Ordinal);
        return string.Format(Texts.Culture, format, message);
    }

    private void Accept()
    {
        if (!CanApply) return;
        Close(new BoardAdmissionSelection(_drafts.ToDictionary(draft => draft.Url, WatcherPolicy, StringComparer.Ordinal), _direct.IsChecked == true,
            _drafts.ToDictionary(draft => draft.Url, draft => draft.Reactivated.ToArray(), StringComparer.Ordinal)));
    }
}
