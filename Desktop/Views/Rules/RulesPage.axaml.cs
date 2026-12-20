using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Rules;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public sealed record RuleScopeChoice(MediaRuleScope Scope, string Label);

public sealed partial class RulesPage : UserControl, INotifyPropertyChanged, IAsyncDisposable
{
    // The limit is typed in MiB, like every other size of the app (1 MiB = 1024 * 1024 bytes); the rule stores whole bytes.
    private const decimal BytesPerMebibyte = 1_048_576m;
    private readonly Func<MediaRuleSet> _getRules;
    private readonly Func<IEnumerable<MediaRule>, string, Task<MediaRuleSet>> _saveRules;
    private readonly Dictionary<MediaRuleScope, RuleDraft> _drafts = new Dictionary<MediaRuleScope, RuleDraft>();
    private MediaRuleSet _confirmed = MediaRuleSet.Default;
    private RuleDraft _draft = new RuleDraft(MediaRuleScope.Global, MediaRuleSet.Default);
    private RuleScopeChoice? _selectedScope;
    private bool _refreshingScopeChoices;
    private bool _refreshingChoiceLabels;
    private EffectiveMediaRule? _preview;
    private bool _hasConfirmed;
    private bool _available;
    private bool _rulesReadable;
    private bool _pluginsReady = true;
    private bool _earlyStateActive;
    private string? _earlyRulesLoadError;
    private bool _busy;
    private bool _ended;
    private string? _validationKey;
    private string? _saveRejectedKey;
    private string? _operationErrorKey;
    private string? _operationErrorDetail;
    private string? _statusKey;
    private int _newScopeKind;
    private string _newSourceId = string.Empty;
    private string _newBoardId = string.Empty;
    private string _newThreadId = string.Empty;

    public new event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? BusyChanged;

    public RulesPage() : this(() => MediaRuleSet.Default,
        (_, _) => Task.FromException<MediaRuleSet>(new InvalidOperationException("No rule store is attached."))) { }

    internal RulesPage(Func<MediaRuleSet> getRules, Func<IEnumerable<MediaRule>, string, Task<MediaRuleSet>> saveRules,
        bool deferInitialLoad = false)
    {
        _getRules = getRules ?? throw new ArgumentNullException(nameof(getRules));
        _saveRules = saveRules ?? throw new ArgumentNullException(nameof(saveRules));
        _earlyStateActive = deferInitialLoad;
        // Every key of the page runs in the "rules" context (S3 P2-4): a default that a saved binding took away only elsewhere (a partial yield) stays
        // active here (EffectiveShortcutBindings.EnterKeyContext).
        _pageKeyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "rules");
        InitializeComponent();
        RuleMegabytesHelpButton.Source = () => new HelpContent(
            Texts.T("rules.megabytes"),
            [Texts.T("rules.megabytesDetails")],
            []);
        InitializeWorkViewPresentation();
        InitializeRuleSuggestions();
        InitializeRuleRowEdges();
        _drafts.Add(_draft.Scope, _draft);
        RuleExtensionsInput.Edited += DraftChanged;
        // The empty state is placed in the scroll viewport's free height; the viewport changes with the window and the footer bar.
        RulesScroll.PropertyChanged += (_, e) => { if (e.Property == ScrollViewer.ViewportProperty) ApplyOverviewEmptyLayout(); };
        _discardConfirmation = new(DiscardRuleButton);
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Avalonia.Input.Key.Escape || e.KeyModifiers != Avalonia.Input.KeyModifiers.None
                || Desktop.Commands.ShortcutService.IsCapturing) return;
            if (EscapeBelongsToSuggestions(e.Source)) return;
            if (TryDismissRuleDecision()) e.Handled = true;
            // Esc leaves the wizard for the overview (the draft stays); open decisions above are dismissed first.
            else if (_wizard.IsOpen && IsEditable) { CloseWizard(); e.Handled = true; }
        };
        RefreshChoiceLabels();
        if (!deferInitialLoad) RefreshConfirmedRules();
        DataContext = this;
        ApplyCommandIcons();
        SynchronizeModeSelections();
        Texts.Changed += OnLanguageChanged;
    }

    // Escape dismisses a suggestion surface, not an ordinary editor. Preserve wizard Escape
    // from text/number fields and closed selectors rather than treating every text input alike.
    internal static bool EscapeBelongsToSuggestions(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().Any(node => PointerFocusReclaim.IsTextInput(node)
            && node is not (TextBox or NumericUpDown or ComboBox { IsDropDownOpen: false }));

    public bool IsAvailable
    {
        get => _available;
        set
        {
            if (_ended || _available == value) return;
            _available = value;
            if (value) { _rulesReadable = true; _pluginsReady = true; RefreshConfirmedRules(); OpenActions.Start(LoadTemplatesAsync, "rules.templates.load"); }
            RaiseAll();
        }
    }
    /// <summary>True once local <c>media_rules.json</c> loaded cleanly (full authoritative rule set with revision).</summary>
    public bool IsRulesReadable => _rulesReadable && _hasConfirmed;
    /// <summary>True when saving, toggling, deleting rules, or saving templates is admitted (session Ready).</summary>
    public bool CanPersistRules => !_ended && _available && _hasConfirmed && !_busy;
    public bool IsBusy => _busy;
    public bool IsEditable => !_ended && (_available || _rulesReadable) && _hasConfirmed && !_busy;
    // Save stays available while a field is invalid: the click validates, moves focus to the first invalid
    // field and explains in the footer. A silently disabled button gave no reason and no way to the field.
    public bool CanSave => CanPersistRules && _draft.Dirty && !_draft.Stale;
    public bool HasPreview => _preview != null && !_draft.Stale;
    public bool HasValidationError => _draft.Stale || _validationKey != null;
    /// <summary>The banner below "Effective after saving" is only for errors that belong to no single field.</summary>
    public bool HasValidationBanner => _draft.Stale || (_validationKey != null && !HasExtensionsError && !HasMegabytesError);
    public bool HasPreviewBlocked => !_draft.Stale && FieldErrorLabel != null;
    public string PreviewBlockedLabel => FieldErrorLabel is { } label ? Texts.T("rules.previewBlocked", label) : string.Empty;
    public string GoToFieldLabel => Texts.T("rules.goToField");
    public string? ValidationMessage => _draft.Stale ? RulesPluginsEarlyCatalog.T("rules.early.draftPreservedConflict") : _validationKey == null ? null : Texts.T(_validationKey);
    public string? ErrorMessage => _operationErrorKey == null ? null : RulesPluginsEarlyCatalog.T(_operationErrorKey, _operationErrorDetail);
    public bool HasError => ErrorMessage != null;
    public bool HasStatus => !HasError;
    public string StatusMessage => !_wizard.IsOpen ? OverviewStatusMessage
        // Step 1 has no draft yet; its saved-rules count lives in "Rules and drafts", so the footer only speaks for unavailable, early draft mode, or saving.
        : !_wizard.HasScope ? (!_hasConfirmed ? RulesLoadingOrUnavailableText() : _busy ? Texts.T("rules.saving") : !_available ? RulesPluginsEarlyCatalog.T("rules.early.saveWhenReady") : string.Empty)
        : SaveRejected && InvalidFieldLabel is { } invalid ? Texts.T("rules.saveRejected", invalid)
        : !_hasConfirmed ? RulesLoadingOrUnavailableText()
        : _busy ? Texts.T("rules.saving")
        : _draft.Stale ? RulesPluginsEarlyCatalog.T("rules.early.draftPreservedConflict")
        : !_available ? RulesPluginsEarlyCatalog.T("rules.early.saveWhenReady")
        : Texts.T(_statusKey ?? (_draft.Dirty ? "rules.unsaved" :
            FindRule(_confirmed, _draft.Scope) == null ? "rules.inherited" : "rules.confirmed"));

    /// <summary>
    /// Updates early startup readiness without dropping in-progress drafts. A corrupt rules file enters an explicit
    /// error state and never fabricates an empty saveable rule set.
    /// </summary>
    internal void SetEarlyState(bool rulesReadable, bool pluginsReady, bool sessionReady, string? rulesLoadError = null)
    {
        if (_ended) return;
        bool becamePluginsReady = !_pluginsReady && pluginsReady;
        bool hadRulesReadable = _rulesReadable && _hasConfirmed;
        _earlyStateActive = true;
        _earlyRulesLoadError = string.IsNullOrWhiteSpace(rulesLoadError) ? null : rulesLoadError;
        _rulesReadable = _earlyRulesLoadError == null && (rulesReadable || sessionReady);
        _pluginsReady = pluginsReady || sessionReady;
        _available = sessionReady;

        if (_earlyRulesLoadError != null)
        {
            _hasConfirmed = false;
            _operationErrorKey = "rules.loadFailed";
            _operationErrorDetail = _earlyRulesLoadError;
            UpdatePreview();
            RefreshScopeChoices();
            RaiseAll();
            return;
        }

        if (_rulesReadable || _available)
        {
            RefreshConfirmedRules();
            if (!hadRulesReadable || _templates == null) OpenActions.Start(LoadTemplatesAsync, "rules.templates.load");
            if (_pluginsReady && (becamePluginsReady || _pluginProfile == null) && _pluginServices != null)
                OpenActions.Start(RefreshPluginFiltersAsync, "rules.filters.refresh");
            else
            {
                _filterRenderedDraft = null;
                RaiseAll();
            }
        }
        else
        {
            _hasConfirmed = false;
            if (_operationErrorKey == "rules.loadFailed") ClearOperationError();
            UpdatePreview();
            RefreshScopeChoices();
            RaiseAll();
        }
    }

    private string RulesLoadingOrUnavailableText() =>
        _earlyStateActive && !_rulesReadable && !_available && _earlyRulesLoadError == null
            ? RulesPluginsEarlyCatalog.T("rules.early.loading")
            : Texts.T("rules.unavailable");
    // A refused save is announced assertively once; ordinary status changes stay polite.
    public Avalonia.Automation.AutomationLiveSetting StatusLiveSetting => SaveRejected && InvalidFieldLabel != null
        ? Avalonia.Automation.AutomationLiveSetting.Assertive : Avalonia.Automation.AutomationLiveSetting.Polite;
    private bool SaveRejected => IsEditable && !_draft.Stale && _saveRejectedKey != null && _saveRejectedKey == _validationKey;
    /// <summary>Name of the field the current validation error belongs to, or null for errors without a field.</summary>
    private string? InvalidFieldLabel => FieldErrorLabel ?? (_validationKey == "plugins.invalidFilterSettings" ? Texts.T("plugins.ruleFilter") : null);
    private string? FieldErrorLabel => HasExtensionsError ? ExtensionsLabel : HasMegabytesError ? MegabytesLabel : null;

    public IReadOnlyList<RuleScopeChoice> ScopeChoices { get; private set; } = Array.Empty<RuleScopeChoice>();
    public IReadOnlyList<string> ScopeKindChoices { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> TypesModeChoices { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> SizeModeChoices { get; private set; } = Array.Empty<string>();
    public RuleScopeChoice? SelectedScopeChoice
    {
        get => _selectedScope;
        set
        {
            if (_refreshingScopeChoices || ReferenceEquals(_selectedScope, value)) return;
            _selectedScope = value;
            Raise(nameof(SelectedScopeChoice));
        }
    }

    public int NewScopeKind
    {
        get => _newScopeKind;
        set { if (_refreshingChoiceLabels || value < 0 || value > 3 || _newScopeKind == value) return; _newScopeKind = value; ClearInvalidScopeParts(); RaiseAll(); }
    }
    public string NewSourceId { get => _newSourceId; set { _newSourceId = value ?? string.Empty; NewScopePartChanged(NewRuleSourceInput, nameof(NewSourceId)); } }
    public string NewBoardId { get => _newBoardId; set { _newBoardId = value ?? string.Empty; NewScopePartChanged(NewRuleBoardInput, nameof(NewBoardId)); } }
    public string NewThreadId { get => _newThreadId; set { _newThreadId = value ?? string.Empty; NewScopePartChanged(NewRuleThreadInput, nameof(NewThreadId)); } }

    /// <summary>
    /// One rule per scope: Next on a scope that already has a saved rule opens that rule for editing. Step 1 says so while the
    /// entered scope (complete and valid) matches a saved rule, before Next is pressed.
    /// </summary>
    public bool HasExistingScopeRule => _wizard.IsOpen && !_wizard.HasScope && TryEnteredScope(out MediaRuleScope? scope) && FindRule(_confirmed, scope!) != null;
    public string ExistingScopeRuleNote => Texts.T("rules.wizard.scopeExists");

    private void NewScopePartChanged(Control? input, string property)
    {
        // Typing into a field marked by a refused Next clears its mark; the footer error stays until the next attempt.
        input?.Classes.Remove(InvalidClass);
        Raise(property);
        Raise(nameof(HasExistingScopeRule));
    }

    /// <summary>The scope the step-1 fields describe, when every needed part is present and valid (no exception, no side effects).</summary>
    private bool TryEnteredScope(out MediaRuleScope? scope)
    {
        scope = null;
        string source = _newSourceId.Trim(), board = _newBoardId.Trim(), thread = _newThreadId.Trim();
        if ((NeedsSource && InvalidScopePart(source)) || (NeedsBoard && InvalidScopePart(board)) || (NeedsThread && InvalidScopePart(thread))) return false;
        try { scope = new MediaRuleScope((MediaRuleScopeKind)_newScopeKind, NeedsSource ? source : null, NeedsBoard ? board : null, NeedsThread ? thread : null); }
        catch (ArgumentException) { return false; }
        return true;
    }
    public bool NeedsSource => NewScopeKind >= 1;
    public bool NeedsBoard => NewScopeKind >= 2;
    public bool NeedsThread => NewScopeKind >= 3;
    public bool RuleEnabled { get => _draft.Enabled; set { if (_draft.Enabled == value) return; _draft.Enabled = value; DraftChanged(); } }
    public int TypesMode
    {
        get => (int)_draft.TypesMode;
        set
        {
            if (_refreshingChoiceLabels || value < 0 || value > 2 || TypesMode == value) return;
            _draft.TypesMode = (MediaTypeSelectionMode)value;
            DraftChanged();
        }
    }
    public string ExtensionsText
    {
        get => string.Join(", ", _draft.ExtensionInput.Tags.Concat(string.IsNullOrEmpty(_draft.ExtensionInput.Rest) ? Array.Empty<string>() : new[] { _draft.ExtensionInput.Rest }));
        set { string text = value ?? string.Empty; if (ExtensionsText == text) return; _draft.ExtensionInput.Tags.Clear(); _draft.ExtensionInput.Rest = text; DraftChanged(); }
    }
    public int SizeMode
    {
        get => (int)_draft.SizeMode;
        set
        {
            if (_refreshingChoiceLabels || value < 0 || value > 2 || SizeMode == value) return;
            _draft.SizeMode = (MediaSizeLimitMode)value;
            DraftChanged();
        }
    }
    public string MegabytesText
    {
        get => _draft.Megabytes;
        set
        {
            string text = value ?? string.Empty;
            if (_draft.Megabytes == text) return;
            _draft.Megabytes = text;
            _draft.NumberCulture = Texts.Culture;
            DraftChanged();
        }
    }
    public bool HasExtensionsError => _draft.TypesMode == MediaTypeSelectionMode.Selected && _validationKey == "rules.invalidTypes";
    public string ExtensionsError => HasExtensionsError ? Texts.T("rules.invalidTypes") : string.Empty;
    public bool HasMegabytesError => _draft.SizeMode == MediaSizeLimitMode.Limited && _validationKey == "rules.invalidSize";
    public string MegabytesError => HasMegabytesError ? Texts.T("rules.invalidSize") : string.Empty;
    public bool HasTypeSelection => _draft.TypesMode == MediaTypeSelectionMode.Selected;
    public bool HasSizeLimit => _draft.SizeMode == MediaSizeLimitMode.Limited;

    public string Title => Texts.T("nav.rules");
    public string PrecedenceHint => Texts.T("rules.precedence.hint");
    public string SavedScopesLabel => Texts.T("rules.savedScopes");
    public string ScopeCountLabel => Texts.Count("rules.changedScopes", _confirmed.Rules.Count);
    public string OpenLabel => Texts.T("rules.open");
    public string NewScopeLabel => Texts.T("rules.newScope");
    public string ScopeKindLabel => Texts.T("rules.scopeKind");
    public string SourceIdLabel => Texts.T("rules.sourceId");
    public string BoardIdLabel => Texts.T("rules.boardId");
    public string ThreadIdLabel => Texts.T("rules.threadId");
    public string IdentityHint => Texts.T("rules.identityHint");
    public string EnabledLabel => Texts.T("rules.enabled");
    public string EnabledHint => Texts.T("rules.enabledHint");
    public string TypesLabel => Texts.T("rules.types");
    public string ExtensionsLabel => Texts.T("rules.extensions");
    public string ExtensionsHint => Texts.T("rules.extensionsHint");
    public string SizeLabel => Texts.T("rules.size");
    public string MegabytesLabel => Texts.T("rules.megabytes");
    public string MegabytesHint => Texts.T("rules.megabytesHint");
    public string FutureHint => Texts.T("rules.futureHint");
    public string UnknownHint => Texts.T("rules.unknownHint");
    public string PreviewTitle => Texts.T("r08d.rules.preview");
    public string DiscardLabel => Texts.T("rules.discard");
    public string SaveLabel => Texts.T("rules.save");
    public string RuleStatusLabel => Texts.T("detail.status");
    public string EffectiveStatusLabel => Texts.T(RuleEnabled ? "rules.overview.active" : "rules.overview.disabled");
    public string ImageFilterLabel => Texts.T("plugins.ruleFilter");
    public string EffectiveFilterLabel => _preview == null ? string.Empty : _preview.ImageFilter.Mode == MediaImageFilterMode.Plugin
        ? FilterDisplayName(_preview.ImageFilter) : Texts.T("plugins.filterDisabled");
    public string FilterOriginLabel => _preview == null ? string.Empty : Texts.T("rules.origin", FormatOrigin(_preview.ImageFilterOrigin));
    public string EffectiveTypesLabel => _preview == null ? string.Empty : _preview.Types.Mode == MediaTypeSelectionMode.All
        ? Texts.T("rules.allTypes") : _preview.Types.Extensions.Count == 0 ? Texts.T("rules.noMedia") : string.Join(", ", _preview.Types.Extensions);
    public string EffectiveSizeLabel => _preview == null ? string.Empty : _preview.SizeLimit.Mode == MediaSizeLimitMode.Unlimited
        ? Texts.T("rules.unlimited") : Texts.T("rules.sizeValue", FormatMegabytes(_preview.SizeLimit.Bytes!.Value, Texts.Culture));
    public string TypesOriginLabel => _preview == null ? string.Empty : Texts.T("rules.origin", FormatOrigin(_preview.TypesOrigin));
    public string SizeOriginLabel => _preview == null ? string.Empty : Texts.T("rules.origin", FormatOrigin(_preview.SizeLimitOrigin));

    public MediaRuleScope ActiveScope => _draft.Scope;
    public MediaRuleScope? ParentScope => ParentOf(_draft.Scope);
    public bool CanOpenParent => IsEditable && ParentScope != null;
    public bool CanOpenTypesOrigin => IsEditable && _preview?.TypesOrigin.Scope != null;
    public bool CanOpenSizeOrigin => IsEditable && _preview?.SizeLimitOrigin.Scope != null;
    public string ParentScopeLabel => CommandCatalog.Label("rules.open-parent")
        + (ParentScope is MediaRuleScope parent ? " · " + FormatScope(parent) : string.Empty);
    public string OpenTypesOriginLabel => OriginActionLabel(TypesLabel, _preview?.TypesOrigin.Scope);
    public string OpenSizeOriginLabel => OriginActionLabel(SizeLabel, _preview?.SizeLimitOrigin.Scope);

    private static string OriginActionLabel(string field, MediaRuleScope? scope) =>
        CommandCatalog.Label("rules.open-origin") + " · " + field + " · "
        + (scope == null ? Texts.T("rules.builtin") : FormatScope(scope));

    private void OnOpenParentScope(object? sender, RoutedEventArgs e)
    {
        if (CanOpenParent && ParentScope is MediaRuleScope scope) OpenNavigatedScope(scope);
    }
    private void OnOpenTypesOrigin(object? sender, RoutedEventArgs e)
    {
        if (CanOpenTypesOrigin && _preview?.TypesOrigin.Scope is MediaRuleScope scope) OpenNavigatedScope(scope);
    }
    private void OnOpenSizeOrigin(object? sender, RoutedEventArgs e)
    {
        if (CanOpenSizeOrigin && _preview?.SizeLimitOrigin.Scope is MediaRuleScope scope) OpenNavigatedScope(scope);
    }

    private void OpenNavigatedScope(MediaRuleScope scope)
    {
        EditScope(scope);
        if (!IsEditable || _draft.Scope != scope) return;
        RuleEnabledInput.Focus();
        RuleEnabledInput.BringIntoView();
    }

    private readonly IDisposable _pageKeyContext;

    public ValueTask DisposeAsync()
    {
        EndLifetime();
        return ValueTask.CompletedTask;
    }

    public void EndLifetime()
    {
        if (_ended) return;
        _discardConfirmation.Close(); _templateDeleteConfirmation?.Close(); _templateEditorConfirmation?.Close();
        foreach (Desktop.Controls.DraftDiscardConfirmation confirmation in _overviewConfirmations) confirmation.Close();
        _ended = true;
        _pageKeyContext.Dispose();
        EndRuleSuggestions();
        IsEnabled = false;
        _available = false;
        _rulesReadable = false;
        _pluginsReady = false;
        Texts.Changed -= OnLanguageChanged;
        _filterLifetime.Cancel(); _filterLifetime.Dispose();
    }

    /// <summary>Refreshes confirmed values while preserving dirty drafts and detecting conflicting edits.</summary>
    public void RefreshConfirmedRules()
    {
        if (_ended || _busy) return;
        if (_earlyRulesLoadError != null)
        {
            _hasConfirmed = false;
            _operationErrorKey = "rules.loadFailed";
            _operationErrorDetail = _earlyRulesLoadError;
            UpdatePreview();
            RefreshScopeChoices();
            RaiseAll();
            return;
        }
        if (_earlyStateActive && !_rulesReadable && !_available)
        {
            _hasConfirmed = false;
            UpdatePreview();
            RefreshScopeChoices();
            RaiseAll();
            return;
        }
        try
        {
            MediaRuleSet live = _getRules() ?? throw new InvalidOperationException("Rules are not loaded.");
            AcceptConfirmed(live);
            if (_operationErrorKey == "rules.loadFailed") ClearOperationError();
        }
        catch (Exception exception)
        {
            _hasConfirmed = false;
            _operationErrorKey = "rules.loadFailed";
            _operationErrorDetail = exception.Message;
        }
        UpdatePreview();
        RefreshScopeChoices();
        RaiseAll();
    }

    /// <summary>
    /// Explicitly adopts the current confirmed revision for a conflicted stale draft while preserving
    /// every user-edited field so the user can review and save consciously.
    /// </summary>
    internal bool RebaseStaleDraftToConfirmed()
    {
        if (_ended || !IsEditable || !_hasConfirmed || !_draft.Stale) return false;
        _draft.Baseline = _confirmed;
        _draft.Stale = false;
        _draft.Dirty = true;
        _draft.Generation++;
        ClearOperationError();
        _statusKey = null;
        UpdatePreview();
        RefreshScopeChoices();
        RaiseAll();
        return true;
    }

    /// <summary>Opens the same retained editor (wizard step 2) from a thread, board or source context action or the overview.</summary>
    public void EditScope(MediaRuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!SelectScope(scope)) return;
        EnterWizardForScope();
        RaiseAll();
    }

    /// <summary>Makes <paramref name="scope"/>'s retained draft the current one (creating it from the saved rule) without opening the wizard.</summary>
    private bool SelectScope(MediaRuleScope scope)
    {
        if (_ended || _busy) return false;
        RefreshConfirmedRules();
        if (!_hasConfirmed) return false;
        if (!_drafts.TryGetValue(scope, out RuleDraft? draft))
        {
            draft = new RuleDraft(scope, _confirmed);
            _drafts.Add(scope, draft);
        }
        DeactivateRuleDecisions();
        _draft = draft;
        _selectedScope = null;
        _statusKey = null; _saveRejectedKey = null; _overviewStatus = null;
        ClearOperationError();
        UpdatePreview();
        RefreshScopeChoices();
        return _draft.Scope == scope;
    }

    private void AcceptConfirmed(MediaRuleSet confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        _confirmed = confirmed;
        _hasConfirmed = true;
        MediaRuleScope active = _draft.Scope;
        foreach (KeyValuePair<MediaRuleScope, RuleDraft> entry in _drafts.ToArray())
        {
            RuleDraft draft = entry.Value;
            if (draft.Baseline.Revision != confirmed.Revision && draft.TemplateUndo != null) { draft.TemplateUndo = null; draft.TemplateUndoInvalidated = true; }
            // A preview captures this draft's identity. Re-reading the same immutable
            // revision must not invalidate a clean target; a new revision still does.
            if (!draft.Dirty && draft.Baseline.Revision != confirmed.Revision) _drafts[entry.Key] = new RuleDraft(entry.Key, confirmed);
            else if (!RulesEqual(FindRule(draft.Baseline, entry.Key), FindRule(confirmed, entry.Key))) draft.Stale = true;
            else { draft.Baseline = confirmed; draft.Stale = false; }
        }
        _draft = _drafts[active];
    }

    private void DraftChanged()
    {
        if (_ended) return;
        _discardConfirmation.Close();
        _templatePreview = null;
        _draft.Generation++;
        if (_draft.TemplateUndo != null) _draft.TemplateUndoInvalidated = true;
        _draft.TemplateUndo = null;
        bool wasDirty = _draft.Dirty;
        _draft.Dirty = true;
        _statusKey = null;
        ClearOperationError();
        UpdatePreview();
        if (!wasDirty) RefreshScopeChoices();
        RaiseAll();
    }

    private void UpdatePreview()
    {
        _preview = null;
        _validationKey = null;
        if (!_hasConfirmed || _draft.Stale) return;
        try
        {
            MediaRule rule = BuildDraft();
            MediaRuleSet proposed = new MediaRuleSet(_draft.Baseline.Revision,
                _draft.Baseline.Rules.Where(item => item.Scope != _draft.Scope).Append(rule));
            _preview = new MediaRuleResolver(proposed).Resolve(_draft.Scope);
        }
        catch (RuleInputException exception) { _validationKey = exception.Key; }
    }

    private MediaRule BuildDraft() => BuildDraft(_draft);
    private MediaRule BuildDraft(RuleDraft draft)
    {
        MediaTypeSelection types;
        try
        {
            types = draft.ExtensionInput.Build(draft.TypesMode);
        }
        catch (ArgumentException) { throw new RuleInputException("rules.invalidTypes"); }
        long? maximum = null;
        if (draft.SizeMode == MediaSizeLimitMode.Limited)
        {
            if (!draft.TryReadBytes(out long bytes))
                throw new RuleInputException("rules.invalidSize");
            maximum = bytes;
        }
        return new MediaRule(draft.Scope, draft.Enabled, types, new MediaSizeLimit(draft.SizeMode, maximum)) { ImageFilter = BuildImageFilter(draft) };
    }

    private static bool TryReadMegabytes(string text, CultureInfo culture, out long bytes)
    {
        bytes = 0;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite |
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, culture, out decimal megabytes) || megabytes < 0)
            return false;
        try
        {
            decimal value = Math.Round(megabytes * BytesPerMebibyte, 0, MidpointRounding.AwayFromZero);
            if (value > long.MaxValue) return false;
            bytes = decimal.ToInt64(value);
            return true;
        }
        catch (OverflowException) { return false; }
    }

    /// <summary>Saves the current draft. True only when the catalog took it; a refusal or failure stays in the editor.</summary>
    internal async Task<bool> SaveCurrentAsync()
    {
        if (!CanPersistRules) return false;
        RuleExtensionsInput.FlushPendingText();
        RefreshConfirmedRules();
        if (!CanPersistRules || _draft.Stale) return false;
        MediaRule rule;
        try { rule = BuildDraft(); }
        catch (RuleInputException exception)
        {
            _validationKey = exception.Key; _saveRejectedKey = exception.Key; RaiseAll();
            if (exception.Key == "plugins.invalidFilterSettings") FocusFilterSettingError(); else FocusInvalidField();
            return false;
        }
        if (!_draft.Dirty) return false;
        MediaRule[] proposed = _draft.Baseline.Rules.Where(item => item.Scope != _draft.Scope).Append(rule).ToArray();
        string revision = _draft.Baseline.Revision;
        MediaRuleScope scope = _draft.Scope;
        ClearOperationError();
        _statusKey = null;
        bool saveSucceeded = false;
        SetBusy(true);
        try
        {
            if (!await ValidateRuleFilterAsync(rule)) return false;
            MediaRuleSet saved = await _saveRules(proposed, revision);
            if (_ended) return false;
            _drafts[scope] = new RuleDraft(scope, saved);
            _draft = _drafts[scope];
            AcceptConfirmed(saved);
            _statusKey = "rules.saved"; _saveRejectedKey = null;
            saveSucceeded = true;
        }
        catch (Exception exception)
        {
            if (_ended) return false;
            _operationErrorKey = "rules.saveFailed";
            _operationErrorDetail = exception.Message;
            try { AcceptConfirmed(_getRules()); } catch (Exception) { }
        }
        finally
        {
            SetBusy(false);
            if (!_ended) { UpdatePreview(); RefreshScopeChoices(); RaiseAll(); }
        }
        return saveSucceeded;
    }

    internal void DiscardCurrentDraft()
    {
        if (!IsEditable) return;
        try
        {
            MediaRuleScope scope = _draft.Scope;
            AcceptConfirmed(_getRules());
            _drafts[scope] = new RuleDraft(scope, _confirmed);
            _draft = _drafts[scope];
            _statusKey = null; _saveRejectedKey = null;
            ClearOperationError();
            UpdatePreview();
            RefreshScopeChoices();
        }
        catch (Exception exception) { _operationErrorKey = "rules.loadFailed"; _operationErrorDetail = exception.Message; }
        RaiseAll();
    }

    private async void OnSaveRule(object? sender, RoutedEventArgs e) => await SaveAndReturnToOverviewAsync();
    private void OnGoToInvalidField(object? sender, RoutedEventArgs e) => FocusInvalidField();

    /// <summary>Moves focus to the field the current error belongs to. A disabled rule cannot take focus in its fields, so the
    /// checkbox that enables them receives it instead.</summary>
    private void FocusInvalidField()
    {
        if (_wizard.IsOpen && _wizard.Step != RuleWizardStep.Settings && (HasExtensionsError || HasMegabytesError))
        {
            // The fields live in step 2: show it, then focus once its controls are laid out.
            ShowWizardStep(RuleWizardStep.Settings, focus: false);
            RuleDraft draft = _draft;
            Dispatcher.UIThread.Post(() => { if (!_ended && ReferenceEquals(draft, _draft)) FocusInvalidFieldNow(); }, DispatcherPriority.Loaded);
            return;
        }
        FocusInvalidFieldNow();
    }

    private void FocusInvalidFieldNow()
    {
        if (HasExtensionsError && RuleExtensionsInput.IsEffectivelyEnabled) RuleExtensionsInput.FocusInput();
        else if (HasMegabytesError && RuleMegabytesInput.IsEffectivelyEnabled) { RuleMegabytesInput.Focus(); RuleMegabytesInput.BringIntoView(); }
        else if (HasExtensionsError || HasMegabytesError) { RuleEnabledInput.Focus(); RuleEnabledInput.BringIntoView(); }
    }
    private void OnDiscardDraft(object? sender, RoutedEventArgs e) => RequestDiscardCurrentDraft();
    private void OnOpenSavedScope(object? sender, RoutedEventArgs e)
    {
        if (IsEditable && _selectedScope != null) OpenRuleFromOverview(_selectedScope.Scope);
    }
    private const string InvalidClass = "workspace-invalid";

    private void ClearInvalidScopeParts()
    {
        foreach (Control? input in new Control?[] { NewRuleSourceInput, NewRuleBoardInput, NewRuleThreadInput }) input?.Classes.Remove(InvalidClass);
    }

    /// <summary>A refused Next marks each missing or invalid ID field and moves focus to the first; the footer names the problem.</summary>
    private void MarkInvalidScopeParts()
    {
        (bool Needed, string Value, Control Input)[] parts =
        {
            (NeedsSource, _newSourceId.Trim(), NewRuleSourceInput), (NeedsBoard, _newBoardId.Trim(), NewRuleBoardInput),
            (NeedsThread, _newThreadId.Trim(), NewRuleThreadInput)
        };
        Control[] invalid = parts.Where(part => part.Needed && InvalidScopePart(part.Value)).Select(part => part.Input).ToArray();
        // A part the scope itself refused (no single field to blame) marks every needed field.
        if (invalid.Length == 0) invalid = parts.Where(part => part.Needed).Select(part => part.Input).ToArray();
        foreach (var (_, _, input) in parts) input.Classes.Set(InvalidClass, invalid.Contains(input));
        if (invalid.Length > 0) FocusTemplateControl(invalid[0], () => _wizard.IsOpen && _wizard.Step == RuleWizardStep.Scope);
    }

    private void OnOpenNewScope(object? sender, RoutedEventArgs e)
    {
        if (!IsEditable) return;
        try
        {
            string source = _newSourceId.Trim();
            string board = _newBoardId.Trim();
            string thread = _newThreadId.Trim();
            if ((NeedsSource && InvalidScopePart(source)) || (NeedsBoard && InvalidScopePart(board)) || (NeedsThread && InvalidScopePart(thread)))
                throw new ArgumentException();
            MediaRuleScope scope = new MediaRuleScope((MediaRuleScopeKind)_newScopeKind,
                NeedsSource ? source : null, NeedsBoard ? board : null, NeedsThread ? thread : null);
            ClearInvalidScopeParts();
            EditScope(scope);
            if (_draft.Scope != scope) return;
            _wizardReturnScope = scope;
            if (FindRule(_confirmed, scope) == null) DraftChanged();
            FocusFirstWizardField();
        }
        catch (ArgumentException) { _operationErrorKey = "rules.invalidScope"; _operationErrorDetail = null; RaiseAll(); MarkInvalidScopeParts(); }
    }

    private static bool InvalidScopePart(string value) => string.IsNullOrWhiteSpace(value) || value.Contains("://", StringComparison.Ordinal)
        || value.Any(char.IsControl);

    private void RefreshChoiceLabels()
    {
        // Replacing translated label arrays resets ComboBox selections. Publish every
        // ItemsSource before reasserting the unchanged indices, and ignore temporary
        // TwoWay feedback so a language change cannot alter the rule or scope draft.
        _refreshingChoiceLabels = true;
        try
        {
            ScopeKindChoices = new[] { Texts.T("rules.global"), Texts.T("rules.source"), Texts.T("rules.board"), Texts.T("rules.thread") };
            TypesModeChoices = new[] { Texts.T("rules.inherit"), Texts.T("rules.allTypes"), Texts.T("rules.selectedTypes") };
            SizeModeChoices = new[] { Texts.T("rules.inherit"), Texts.T("rules.unlimited"), Texts.T("rules.limited") };
            Raise(nameof(ScopeKindChoices));
            Raise(nameof(TypesModeChoices));
            Raise(nameof(SizeModeChoices));
            Raise(nameof(NewScopeKind));
            Raise(nameof(TypesMode));
            Raise(nameof(SizeMode));
        }
        finally { _refreshingChoiceLabels = false; }
        RefreshScopeChoices();
    }

    private void RefreshScopeChoices()
    {
        RebuildRuleSuggestions();
        MediaRuleScope selected = _selectedScope?.Scope ?? _draft.Scope;
        RuleScopeChoice[] choices = _confirmed.Rules.Select(rule => rule.Scope).Concat(_drafts.Keys).Append(MediaRuleScope.Global).Distinct()
            .OrderBy(scope => scope.Kind).ThenBy(scope => scope.Source, StringComparer.Ordinal)
            .ThenBy(scope => scope.Board, StringComparer.Ordinal).ThenBy(scope => scope.Thread, StringComparer.Ordinal)
            .Select(scope => new RuleScopeChoice(scope, FormatScope(scope) + " · " + Texts.T(
                _drafts.TryGetValue(scope, out RuleDraft? draft) && draft.Dirty ? "rules.unsaved"
                : FindRule(_confirmed, scope) == null ? "rules.notSaved" : "rules.confirmed"))).ToArray();
        // Replacing ItemsSource can synchronously write a transient selection back through
        // the ComboBox's TwoWay binding. Publish the collection first, then its matching
        // selected item, while retaining the chosen scope identity throughout that reset.
        _refreshingScopeChoices = true;
        try
        {
            ScopeChoices = choices;
            Raise(nameof(ScopeChoices));
            _selectedScope = choices.FirstOrDefault(choice => choice.Scope == selected) ?? choices[0];
            Raise(nameof(SelectedScopeChoice));
        }
        finally { _refreshingScopeChoices = false; }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        void Refresh()
        {
            if (_ended) return;
            foreach (RuleDraft draft in _drafts.Values)
            {
                draft.ReformatInitialNumber(Texts.Culture);
                if (draft.TryReadBytes(out long bytes)) draft.SetLimit(bytes, Texts.Culture);
            }
            ReformatTemplateEditor();
            RefreshChoiceLabels();
            _filterRenderedDraft = null;
            UpdatePreview();
            RaiseAll();
            ApplyCommandIcons();
        }
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private void ApplyCommandIcons()
    {
        CommandBindings.ApplyLabeled(OpenSavedRuleButton, "rules.open-scope", OpenLabel);
        CommandBindings.ApplyLabeled(DiscardRuleButton, "rules.discard", DiscardLabel, describe: null, wrapLabel: true);
        CommandBindings.ApplyLabeled(SaveRuleButton, "rules.save", SaveLabel, describe: null, wrapLabel: true);
        CommandBindings.ApplyLabeled(OpenParentRuleButton, "rules.open-parent", CommandCatalog.Label("rules.open-parent"));
        CommandBindings.ApplyLabeled(OpenTypesOriginButton, "rules.open-origin", CommandCatalog.Label("rules.open-origin"));
        CommandBindings.ApplyLabeled(OpenSizeOriginButton, "rules.open-origin", CommandCatalog.Label("rules.open-origin"));
        RefreshOriginActionLabels();
        ApplyWizardLabels();
    }

    private void OnRulesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        double width = Math.Min(880, Math.Max(0, e.NewSize.Width - 60));
        RulesContent.Width = width;
        RulesHeader.Width = width;
        // The footer content shares the 880 dip column of the body: status starts and the buttons end on its edges.
        RulesFooter.Width = width;
        bool narrowChanged = _narrowRules != width < 700;
        _narrowRules = width < 700;
        ApplyRuleRowLayout();
        if (narrowChanged) RefreshOverview();
    }

    private bool _narrowRules;

    // The rows of the scope and settings cards come and go with the scope kind and the modes; the last visible one carries no divider.
    private void InitializeRuleRowEdges()
    {
        foreach (StackPanel rows in new[] { NewRuleScopeRows, RuleSettingsRows })
            foreach (Control row in rows.Children)
                row.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) MarkLastRuleRows(rows); };
        MarkLastRuleRows(NewRuleScopeRows);
        MarkLastRuleRows(RuleSettingsRows);
    }

    private static void MarkLastRuleRows(StackPanel rows)
    {
        Control? last = rows.Children.LastOrDefault(child => child.IsVisible);
        foreach (Control row in rows.Children) row.Classes.Set("rule-row-last", ReferenceEquals(row, last));
    }
    // Rows inside a folded block exist only once it opened, so this also runs when a block opens.
    private void ApplyRuleRowLayout()
    {
        if (_ended) return;
        foreach (Grid row in RulesContent.GetVisualDescendants().OfType<Grid>().Where(row => row.Classes.Contains("rule-row")))
            ApplyRuleRowLayout(row);
    }

    // The wide row keeps the Settings form gap (Workspace.Form.Gap, 24 dip) between label and control; the stacked row puts the
    // label (and its hint) 8 dip above the control, the gap between a label and its field.
    private void ApplyRuleRowLayout(Grid row)
    {
        bool narrow = _narrowRules;
        double gap = this.TryFindResource("Workspace.Form.Gap", out object? token) && token is double value ? value : 24;
        row.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 280);
        row.ColumnSpacing = narrow ? 0 : gap;
        row.RowSpacing = narrow ? 8 : 0;
        row.Classes.Set("rule-row-stacked", narrow);
        Control editor = row.Children[1];
        Grid.SetColumn(editor, narrow ? 0 : 1);
        Grid.SetRow(editor, narrow ? 1 : 0);
    }

    /// <summary>
    /// The code-built twin of a rule row in the markup (folded blocks build their content in code): the label cell on the left,
    /// <paramref name="editor"/> in the 280 dip control column, laid out for the current width.
    /// </summary>
    private Grid RuleRow(Control editor, params Control[] labelCell)
    {
        StackPanel cell = new();
        cell.Classes.Add("rule-label");
        foreach (Control child in labelCell) cell.Children.Add(child);
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,280"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        row.Classes.Add("rule-row");
        row.Children.Add(cell);
        row.Children.Add(editor);
        ApplyRuleRowLayout(row);
        return row;
    }

    private void SetBusy(bool busy)
    {
        if (_busy == busy) return;
        if (busy) { _discardConfirmation.Close(); _templatePreview = null; }
        _busy = busy;
        RaiseAll();
        if (!_ended) BusyChanged?.Invoke(this, EventArgs.Empty);
    }
    private void ClearOperationError() { _operationErrorKey = null; _operationErrorDetail = null; }
    private void RaiseAll()
    {
        Raise(string.Empty);
        SynchronizeModeSelections();
        RuleMegabytesInput.Classes.Set("workspace-invalid", HasMegabytesError);
        RuleExtensionsInput.Classes.Set("workspace-invalid", HasExtensionsError);
        RefreshOriginActionLabels();
        RefreshFilterEditor();
        RuleExtensionsInput.Bind(_draft.ExtensionInput);
        RefreshBreadcrumb();
        RefreshTemplatesPanel();
        RefreshWizardPresentation();
        RefreshWorkViewPresentation();
        RefreshOverview();
    }
    private void RefreshOriginActionLabels()
    {
        if (_ended) return;
        Avalonia.Automation.AutomationProperties.SetName(OpenParentRuleButton, ParentScopeLabel);
        Avalonia.Automation.AutomationProperties.SetName(OpenTypesOriginButton, OpenTypesOriginLabel);
        Avalonia.Automation.AutomationProperties.SetName(OpenSizeOriginButton, OpenSizeOriginLabel);
        ToolTip.SetTip(OpenParentRuleButton, ParentScopeLabel);
        ToolTip.SetTip(OpenTypesOriginButton, OpenTypesOriginLabel);
        ToolTip.SetTip(OpenSizeOriginButton, OpenSizeOriginLabel);
    }
    private void SynchronizeModeSelections()
    {
        if (_ended || !ReferenceEquals(DataContext, this)) return;
        // A translated ItemsSource may clear SelectedIndex even when the bound enum
        // value did not change. The binding can suppress that unchanged value, so
        // restore the control state after notifications without replacing its binding.
        bool refreshing = _refreshingChoiceLabels;
        _refreshingChoiceLabels = true;
        try
        {
            NewRuleScopeKindInput.SetCurrentValue(ComboBox.SelectedIndexProperty, NewScopeKind);
            RuleTypesModeInput.SetCurrentValue(ComboBox.SelectedIndexProperty, TypesMode);
            RuleSizeModeInput.SetCurrentValue(ComboBox.SelectedIndexProperty, SizeMode);
        }
        finally { _refreshingChoiceLabels = refreshing; }
    }
    private void Raise(string property) { if (!_ended) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property)); }
    internal static string FormatMebibytes(long bytes, CultureInfo culture) => FormatMegabytes(bytes, culture);
    private static string FormatMegabytes(long bytes, CultureInfo culture)
    {
        decimal mebibytes = bytes / BytesPerMebibyte;
        // The display is rounded to three decimals (an old 11 MB rule reads 10.49 MiB, not 10.49041748046875). A limit
        // below 0.0005 MiB would round to 0, which means "empty files only", so it keeps six. The rounding is display
        // only: an untouched field keeps its exact byte count (ExactMebibytes), so opening and saving never moves it.
        decimal shown = Math.Round(mebibytes, 3, MidpointRounding.AwayFromZero);
        if (shown == 0 && bytes > 0) return Math.Round(mebibytes, 6, MidpointRounding.AwayFromZero).ToString("0.######", culture);
        return shown.ToString("0.###", culture);
    }

    /// <summary>A byte limit with the rounded text shown for it. While the field still holds that text (and the number format), the byte count is exact.</summary>
    internal readonly record struct ExactMebibytes(long Bytes, string Text, string Culture)
    {
        internal static ExactMebibytes Of(long bytes, CultureInfo culture) => new(bytes, FormatMegabytes(bytes, culture), culture.Name);
        internal static bool TryRead(ExactMebibytes? exact, string text, CultureInfo culture, out long bytes)
        {
            if (exact is { } known && known.Text == text && known.Culture == culture.Name) { bytes = known.Bytes; return true; }
            return TryReadMegabytes(text, culture, out bytes);
        }
    }
    private static string FormatOrigin(MediaRuleOrigin? origin) => origin?.Scope == null ? Texts.T("rules.builtin") : FormatScope(origin.Scope);
    private static string FormatScope(MediaRuleScope scope) => MeowChan.Desktop.Plugins.PluginGrantPresentation.ScopeLabel(scope);
    private static MediaRule? FindRule(MediaRuleSet set, MediaRuleScope scope) => set.Rules.FirstOrDefault(rule => rule.Scope == scope);
    private static bool RulesEqual(MediaRule? first, MediaRule? second) => ReferenceEquals(first, second) || first != null && second != null
        && first.Enabled == second.Enabled && first.Scope == second.Scope && first.Types.Mode == second.Types.Mode
        && first.Types.Extensions.SequenceEqual(second.Types.Extensions) && first.SizeLimit == second.SizeLimit
        && ImageFiltersEqual(first.ImageFilter, second.ImageFilter);

    private sealed class RuleInputException(string key) : Exception { internal string Key { get; } = key; }

    internal sealed partial class RuleDraft
    {
        internal MediaRuleScope Scope { get; }
        internal MediaRuleSet Baseline { get; set; }
        internal bool Enabled { get; set; }
        internal MediaTypeSelectionMode TypesMode { get; set; }
        internal MeowChan.Desktop.Controls.ExtensionTagDraft ExtensionInput { get; set; } = new();
        internal MediaSizeLimitMode SizeMode { get; set; }
        internal string Megabytes { get; set; }
        internal ExactMebibytes? Exact { get; set; }
        internal CultureInfo NumberCulture { get; set; }
        internal bool TryReadBytes(out long bytes) => ExactMebibytes.TryRead(Exact, Megabytes, NumberCulture, out bytes);
        internal void SetLimit(long bytes, CultureInfo culture)
        {
            NumberCulture = culture;
            Exact = ExactMebibytes.Of(bytes, culture);
            Megabytes = Exact.Value.Text;
        }
        internal MediaImageFilterRule ImageFilter { get; set; }
        internal bool FilterSchemaAcknowledged { get; set; }
        internal System.Collections.Generic.IReadOnlyList<MeowChan.PluginSdk.FieldValidationError> FilterValidationErrors { get; set; } = Array.Empty<MeowChan.PluginSdk.FieldValidationError>();
        internal MediaImageFilterRule? LastPluginFilter { get; set; }
        internal MeowChan.Desktop.Plugins.PluginSettingsDraft? FilterParameters { get; set; }
        internal bool Dirty { get; set; }
        internal bool Stale { get; set; }

        internal RuleDraft(MediaRuleScope scope, MediaRuleSet baseline)
        {
            Scope = scope;
            Baseline = baseline;
            MediaRule rule = FindRule(baseline, scope) ?? new MediaRule(scope);
            Enabled = rule.Enabled;
            ImageFilter = rule.ImageFilter;
            TypesMode = rule.Types.Mode;
            ExtensionInput.Tags.AddRange(rule.Types.Extensions);
            SizeMode = rule.SizeLimit.Mode;
            NumberCulture = Texts.Culture;
            Megabytes = "10";
            if (rule.SizeLimit.Bytes is long limit) SetLimit(limit, NumberCulture);
            CaptureInitial();
        }
    }
}
