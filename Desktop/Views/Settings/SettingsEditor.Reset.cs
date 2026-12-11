using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

/// <summary>
/// Draft-only reset actions for the settings page. Every assignment is explicit:
/// the reset surface never copies hidden runtime state, consent, packs or shortcut
/// bindings, and it never writes or applies a Config.
/// </summary>
public partial class SettingsEditor
{
    internal enum SettingsResetScope
    {
        Interface,
        ReadingMedia,
        Downloads,
        DownloadsPerformance,
        WorkerBudgets,
        LimitsCatalogs,
        LimitsLists,
        LimitsPreviews,
        LimitsImport,
        LimitsFolderSources,
        LimitsArchiveIndex,
        LimitsLocalTagger,
        LimitsQuickTag,
        LimitsBackgroundPolicy,
        LimitsWorkerBudgets,
        LimitsMascot,
        BooruAccounts,
        Updates,
        Notifications,
        Behavior,
        All,
    }

    private SettingsDefaults? _resetDefaults;
    private Flyout? _resetConfirmation;
    private ConfirmPopover? _resetConfirmationPopover;
    private Button? _resetConfirmationOrigin;
    private SettingsResetScope _resetConfirmationScope = SettingsResetScope.All;
    private ContextMenu? _sectionResetMenu;
    private Button? _downloadsSectionMenuButton;
    private Button? _workerBudgetsSectionMenuButton;
    private bool _resetStatusVisible;

    private SettingsDefaults ResetDefaults => _resetDefaults ??= new SettingsDefaults();
    internal ContextMenu? OpenSectionResetMenuForTests => _sectionResetMenu is { IsOpen: true } menu ? menu : null;

    /// <summary>The names of the section "Reset" buttons (one per settings section; the draft-only reset of that section).</summary>
    internal static readonly string[] SectionResetButtonNames =
    [
        "ResetInterfaceButton", "ResetReadingMediaButton", "ResetDownloadsButton", "ResetWorkerBudgetsButton",
        "ResetBooruAccountsButton", "ResetUpdatesButton", "ResetNotificationsButton", "ResetBehaviorButton"
    ];

    /// <summary>The names of the per-group "Reset group…" buttons inside Downloads and Storage &amp; limits.</summary>
    internal static readonly string[] GroupResetButtonNames =
    [
        "DownloadsPerformanceGroupResetButton",
        "LimitsCatalogsGroupResetButton",
        "LimitsListsGroupResetButton",
        "LimitsPreviewsGroupResetButton",
        "LimitsImportGroupResetButton",
        "LimitsFolderSourcesGroupResetButton",
        "LimitsArchiveIndexGroupResetButton",
        "LimitsLocalTaggerGroupResetButton",
        "LimitsQuickTagGroupResetButton",
        "LimitsBackgroundPolicyGroupResetButton",
        "LimitsWorkerBudgetsGroupResetButton",
        "LimitsMascotGroupResetButton",
    ];

    // I1b: every section's and group's Reset carries the rotate-ccw icon before its text (the same icon the "Reset all" menu entry has). The text stays
    // the bound content, so the label, the per-section accessible name and the tooltip are unchanged; the content template draws the icon.
    // A-SE: group resets move out of inline subheadings into each section's header menu, naming the section and every group explicitly.
    private void InitializeResetIcons()
    {
        foreach (string name in SectionResetButtonNames.Concat(GroupResetButtonNames))
            if (this.FindControl<Button>(name) is { } button) CommandBindings.EnsureIconBeforeText(button, "rotate-ccw", opensMenu: true);
        foreach (string name in GroupResetButtonNames)
            if (this.FindControl<Button>(name) is { } button) button.IsVisible = false;
        ResetDownloadsButton.IsVisible = false;
        ResetWorkerBudgetsButton.IsVisible = false;
        _downloadsSectionMenuButton = AttachSectionResetMenuButton(ResetDownloadsButton, "DownloadsSectionMenuButton", SettingsResetScope.Downloads);
        _workerBudgetsSectionMenuButton = AttachSectionResetMenuButton(ResetWorkerBudgetsButton, "WorkerBudgetsSectionMenuButton", SettingsResetScope.WorkerBudgets);
        SettingsDownloadsPage.PropertyChanged += OnSectionResetPagePropertyChanged;
        SettingsWorkerBudgetsPage.PropertyChanged += OnSectionResetPagePropertyChanged;
    }

    private void OnSectionResetPagePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && e.NewValue is false)
        {
            CloseSectionResetMenu();
            _rowMenu?.Close();
        }
    }

    private Button AttachSectionResetMenuButton(Button sectionResetButton, string name, SettingsResetScope sectionScope)
    {
        Button button = new()
        {
            Name = name,
            Classes = { "subtle" },
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = IsEditable
        };
        Grid.SetColumn(button, 1);
        WorkViewMoreSurface.PrepareKeyboardToggle(button);
        AutomationProperties.SetAutomationId(button, name);
        CommandBindings.EnsureIconBeforeText(button, "rotate-ccw", opensMenu: true);
        UpdateSectionResetMenuButtonPresentation(button, sectionScope);
        button.Click += (_, _) => ToggleSectionResetMenu(button, sectionScope);
        if (sectionResetButton.Parent is Grid header) header.Children.Add(button);
        return button;
    }

    private void UpdateSectionResetMenuButtonPresentation(Button? button, SettingsResetScope sectionScope)
    {
        if (button == null) return;
        string scopeLabel = ResetScopeActionTitle(sectionScope);
        button.Content = ResetLabel;
        AutomationProperties.SetName(button, scopeLabel);
        ToolTip.SetTip(button, scopeLabel);
        AutomationProperties.SetHelpText(button, ResetQuestion(sectionScope));
    }

    private void UpdateResetControlsAvailability()
    {
        bool editable = IsEditable;
        if (_downloadsSectionMenuButton != null) _downloadsSectionMenuButton.IsEnabled = editable;
        if (_workerBudgetsSectionMenuButton != null) _workerBudgetsSectionMenuButton.IsEnabled = editable;
        if (!editable) CloseSectionResetMenu();
    }

    internal IReadOnlyList<(SettingsResetScope Scope, string Label, string AutomationId)> SectionResetMenuItems(SettingsResetScope sectionScope)
    {
        List<(SettingsResetScope Scope, string Label, string AutomationId)> items =
        [
            (sectionScope, ResetScopeActionTitle(sectionScope), sectionScope == SettingsResetScope.Downloads
                ? "settings.reset.downloads" : "settings.reset.worker-budgets")
        ];
        foreach (SettingsResetScope groupScope in GroupScopesForSection(sectionScope))
            items.Add((groupScope, ResetScopeActionTitle(groupScope), GroupResetAutomationId(groupScope)));
        return items;
    }

    private IEnumerable<SettingsResetScope> GroupScopesForSection(SettingsResetScope sectionScope)
    {
        if (sectionScope == SettingsResetScope.Downloads)
        {
            yield return SettingsResetScope.DownloadsPerformance;
            yield break;
        }
        if (sectionScope != SettingsResetScope.WorkerBudgets) yield break;
        yield return SettingsResetScope.LimitsCatalogs;
        yield return SettingsResetScope.LimitsLists;
        yield return SettingsResetScope.LimitsPreviews;
        yield return SettingsResetScope.LimitsMascot;
        yield return SettingsResetScope.LimitsImport;
        yield return SettingsResetScope.LimitsFolderSources;
        yield return SettingsResetScope.LimitsArchiveIndex;
        if (_localTaggerEnabled) yield return SettingsResetScope.LimitsLocalTagger;
        yield return SettingsResetScope.LimitsQuickTag;
        yield return SettingsResetScope.LimitsBackgroundPolicy;
        yield return SettingsResetScope.LimitsWorkerBudgets;
    }

    private static string GroupResetAutomationId(SettingsResetScope scope) => scope switch
    {
        SettingsResetScope.DownloadsPerformance => "settings.group-reset.downloads-performance",
        SettingsResetScope.LimitsCatalogs => "settings.group-reset.limits-catalogs",
        SettingsResetScope.LimitsLists => "settings.group-reset.limits-lists",
        SettingsResetScope.LimitsPreviews => "settings.group-reset.limits-previews",
        SettingsResetScope.LimitsMascot => "settings.group-reset.limits-mascot",
        SettingsResetScope.LimitsImport => "settings.group-reset.limits-import",
        SettingsResetScope.LimitsFolderSources => "settings.group-reset.limits-folder-sources",
        SettingsResetScope.LimitsArchiveIndex => "settings.group-reset.limits-archive-index",
        SettingsResetScope.LimitsLocalTagger => "settings.group-reset.limits-local-tagger",
        SettingsResetScope.LimitsQuickTag => "settings.group-reset.limits-quick-tag",
        SettingsResetScope.LimitsBackgroundPolicy => "settings.group-reset.limits-background-policy",
        SettingsResetScope.LimitsWorkerBudgets => "settings.group-reset.limits-worker-budgets",
        _ => "settings.reset.section"
    };

    private void ToggleSectionResetMenu(Button origin, SettingsResetScope sectionScope)
    {
        if (_isClosed || !IsEditable || !origin.IsEffectivelyVisible) return;
        if (PopupToggle.ConsumeActivation(origin)) return;
        CloseOpenMenus();
        IReadOnlyList<(SettingsResetScope Scope, string Label, string AutomationId)> entries = SectionResetMenuItems(sectionScope);
        ContextMenu menu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
        AutomationProperties.SetName(menu, ResetScopeActionTitle(sectionScope));
        bool invoked = false;
        MenuItem? firstItem = null;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i == 1) menu.Items.Add(new Separator());
            (SettingsResetScope targetScope, string label, string automationId) = entries[i];
            MenuItem item = new() { Header = label, Icon = CommandBindings.NamedIcon("rotate-ccw") };
            AutomationProperties.SetAutomationId(item, automationId);
            AutomationProperties.SetName(item, label);
            string question = ResetQuestion(targetScope);
            ToolTip.SetTip(item, question);
            AutomationProperties.SetHelpText(item, question);
            item.Click += (_, _) =>
            {
                invoked = true;
                menu.Close();
                OpenResetConfirmation(origin, targetScope);
            };
            menu.Items.Add(item);
            firstItem ??= item;
        }
        _sectionResetMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_sectionResetMenu, menu)) _sectionResetMenu = null;
            if (!invoked && !_isClosed && IsEffectivelyVisible && IsEditable && origin.IsEffectivelyVisible)
                origin.Focus();
        };
        PopupToggle.Track(origin, menu);
        menu.Open(origin);
        if (firstItem != null)
            Dispatcher.UIThread.Post(() => { if (menu.IsOpen) firstItem.Focus(NavigationMethod.Tab); }, DispatcherPriority.Loaded);
    }

    private void CloseSectionResetMenu()
    {
        ContextMenu? menu = _sectionResetMenu;
        _sectionResetMenu = null;
        menu?.Close();
    }

    public string ResetLabel => Texts.T("settings.reset");
    public string ResetGroupLabel => Texts.T("settings.reset.group");
    public string ResetAllLabel => Texts.T("settings.reset.all");
    public string ResetInterfaceLabel => Texts.T("settings.reset.section", InterfaceTitle);
    public string ResetReadingMediaLabel => Texts.T("settings.reset.section", ReadingMediaTitle);
    public string ResetDownloadsLabel => Texts.T("settings.reset.section", DownloadsTitle);
    public string ResetDownloadsPerformanceGroupLabel => Texts.T("settings.reset.section", DownloadsPerformanceTitle);
    public string ResetWorkerBudgetsLabel => Texts.T("settings.reset.section", StorageLimitsLabel);
    public string ResetBooruAccountsLabel => Texts.T("settings.reset.section", BooruAccountsLabel);
    public string ResetCatalogsGroupLabel => Texts.T("settings.reset.section", CatalogsGroupLabel);
    public string ResetListsGroupLabel => Texts.T("settings.reset.section", ListsGroupLabel);
    public string ResetPreviewsGroupLabel => Texts.T("settings.reset.section", PreviewsGroupLabel);
    public string ResetImportGroupLabel => Texts.T("settings.reset.section", ImportGroupLabel);
    public string ResetFolderSourcesGroupLabel => Texts.T("settings.reset.section", FolderSourcesGroupLabel);
    public string ResetArchiveIndexGroupLabel => Texts.T("settings.reset.section", ArchiveIndexGroupLabel);
    public string ResetLocalTaggerGroupLabel => Texts.T("settings.reset.section", LocalTaggerLimitsLabel);
    public string ResetQuickTagGroupLabel => Texts.T("settings.reset.section", QuickTagGroupLabel);
    public string ResetBackgroundPolicyGroupLabel => Texts.T("settings.reset.section", BackgroundPolicyGroupLabel);
    public string ResetWorkerBudgetsGroupLabel => Texts.T("settings.reset.section", AdvancedBudgetsLabel);
    public string ResetMascotGroupLabel => Texts.T("settings.reset.section", MascotGroupLabel);
    public string ResetUpdatesLabel => Texts.T("settings.reset.section", UpdatesTitle);
    public string ResetNotificationsLabel => Texts.T("settings.reset.section", NotificationsTitle);
    public string ResetBehaviorLabel => Texts.T("settings.reset.section", BehaviorTitle);

    private string ResetScopeActionTitle(SettingsResetScope scope) => scope == SettingsResetScope.All
        ? ResetAllLabel
        : Texts.T("settings.reset.section", ResetScopeTitle(scope));

    private string ResetQuestion(SettingsResetScope scope) => scope switch
    {
        SettingsResetScope.All => Texts.T("settings.reset.allQuestion"),
        SettingsResetScope.BooruAccounts => Texts.T("booru.accounts.resetQuestion"),
        _ => Texts.T("settings.reset.question", ResetScopeTitle(scope)),
    };

    private string ResetScopeTitle(SettingsResetScope scope) => scope switch
    {
        SettingsResetScope.Interface => InterfaceTitle,
        SettingsResetScope.ReadingMedia => ReadingMediaTitle,
        SettingsResetScope.Downloads => DownloadsTitle,
        SettingsResetScope.DownloadsPerformance => DownloadsPerformanceTitle,
        SettingsResetScope.WorkerBudgets => StorageLimitsLabel,
        SettingsResetScope.BooruAccounts => BooruAccountsLabel,
        SettingsResetScope.LimitsCatalogs => CatalogsGroupLabel,
        SettingsResetScope.LimitsLists => ListsGroupLabel,
        SettingsResetScope.LimitsPreviews => PreviewsGroupLabel,
        SettingsResetScope.LimitsImport => ImportGroupLabel,
        SettingsResetScope.LimitsFolderSources => FolderSourcesGroupLabel,
        SettingsResetScope.LimitsArchiveIndex => ArchiveIndexGroupLabel,
        SettingsResetScope.LimitsLocalTagger => LocalTaggerLimitsLabel,
        SettingsResetScope.LimitsQuickTag => QuickTagGroupLabel,
        SettingsResetScope.LimitsBackgroundPolicy => BackgroundPolicyGroupLabel,
        SettingsResetScope.LimitsWorkerBudgets => AdvancedBudgetsLabel,
        SettingsResetScope.LimitsMascot => MascotGroupLabel,
        SettingsResetScope.Updates => UpdatesTitle,
        SettingsResetScope.Notifications => NotificationsTitle,
        SettingsResetScope.Behavior => BehaviorTitle,
        _ => SettingsTitle,
    };

    private void RaiseResetTextsChanged()
    {
        if (_isClosed) return;
        foreach (string property in new[]
        {
            nameof(ResetLabel), nameof(ResetGroupLabel), nameof(ResetAllLabel),
            nameof(ResetInterfaceLabel), nameof(ResetReadingMediaLabel),
            nameof(ResetDownloadsLabel), nameof(ResetDownloadsPerformanceGroupLabel),
            nameof(ResetWorkerBudgetsLabel), nameof(ResetBooruAccountsLabel), nameof(ResetCatalogsGroupLabel), nameof(ResetListsGroupLabel),
            nameof(ResetPreviewsGroupLabel), nameof(ResetImportGroupLabel), nameof(ResetFolderSourcesGroupLabel),
            nameof(ResetArchiveIndexGroupLabel), nameof(ResetLocalTaggerGroupLabel), nameof(ResetQuickTagGroupLabel),
            nameof(ResetBackgroundPolicyGroupLabel), nameof(ResetWorkerBudgetsGroupLabel),
            nameof(ResetMascotGroupLabel),
            nameof(ResetUpdatesLabel), nameof(ResetNotificationsLabel), nameof(ResetBehaviorLabel)
        })
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
        UpdateSectionResetMenuButtonPresentation(_downloadsSectionMenuButton, SettingsResetScope.Downloads);
        UpdateSectionResetMenuButtonPresentation(_workerBudgetsSectionMenuButton, SettingsResetScope.WorkerBudgets);
        CloseSectionResetMenu();
        if (_resetStatusVisible) SettingsResetStatus.Text = Texts.T("settings.reset.done");
        if (_resetConfirmationPopover is { IsOpen: true })
            _resetConfirmationPopover.SetTexts(ResetScopeActionTitle(_resetConfirmationScope), ResetQuestion(_resetConfirmationScope),
                Texts.T("settings.reset.confirm"), Texts.T("settings.reset.cancel"));
    }

    private void OnResetCategoryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id || !TryGetResetScope(id, out SettingsResetScope scope)) return;
        OpenResetConfirmation(button, scope);
    }

    private static bool TryGetResetScope(string id, out SettingsResetScope scope)
    {
        scope = id switch
        {
            "settings.interface" => SettingsResetScope.Interface,
            "settings.reading-media" => SettingsResetScope.ReadingMedia,
            "settings.downloads" => SettingsResetScope.Downloads,
            "settings.group-reset.downloads-performance" => SettingsResetScope.DownloadsPerformance,
            "settings.worker-budgets" => SettingsResetScope.WorkerBudgets,
            "settings.booru-accounts" => SettingsResetScope.BooruAccounts,
            "settings.group-reset.limits-catalogs" => SettingsResetScope.LimitsCatalogs,
            "settings.group-reset.limits-lists" => SettingsResetScope.LimitsLists,
            "settings.group-reset.limits-previews" => SettingsResetScope.LimitsPreviews,
            "settings.group-reset.limits-import" => SettingsResetScope.LimitsImport,
            "settings.group-reset.limits-folder-sources" => SettingsResetScope.LimitsFolderSources,
            "settings.group-reset.limits-archive-index" => SettingsResetScope.LimitsArchiveIndex,
            "settings.group-reset.limits-local-tagger" => SettingsResetScope.LimitsLocalTagger,
            "settings.group-reset.limits-quick-tag" => SettingsResetScope.LimitsQuickTag,
            "settings.group-reset.limits-background-policy" => SettingsResetScope.LimitsBackgroundPolicy,
            "settings.group-reset.limits-worker-budgets" => SettingsResetScope.LimitsWorkerBudgets,
            "settings.group-reset.limits-mascot" => SettingsResetScope.LimitsMascot,
            "settings.updates" => SettingsResetScope.Updates,
            "settings.notifications" => SettingsResetScope.Notifications,
            "settings.behavior" => SettingsResetScope.Behavior,
            _ => SettingsResetScope.All,
        };
        return scope != SettingsResetScope.All;
    }

    private Button ResolveResetConfirmationAnchor(Button origin, SettingsResetScope scope)
    {
        if (origin.IsEffectivelyVisible) return origin;
        Button? sectionAnchor = scope switch
        {
            SettingsResetScope.Downloads or SettingsResetScope.DownloadsPerformance => _downloadsSectionMenuButton,
            SettingsResetScope.WorkerBudgets or SettingsResetScope.LimitsCatalogs or SettingsResetScope.LimitsLists
                or SettingsResetScope.LimitsPreviews or SettingsResetScope.LimitsImport or SettingsResetScope.LimitsFolderSources
                or SettingsResetScope.LimitsArchiveIndex or SettingsResetScope.LimitsLocalTagger or SettingsResetScope.LimitsQuickTag
                or SettingsResetScope.LimitsBackgroundPolicy or SettingsResetScope.LimitsWorkerBudgets
                or SettingsResetScope.LimitsMascot => _workerBudgetsSectionMenuButton,
            _ => null
        };
        if (sectionAnchor is { IsEffectivelyVisible: true }) return sectionAnchor;
        return SettingsMoreButton.IsEffectivelyVisible ? SettingsMoreButton : origin;
    }

    private void OpenResetConfirmation(Button origin, SettingsResetScope scope)
    {
        if (_isClosed || !IsEditable) return;
        CloseOpenMenus();
        EndResetLifetime();
        Button anchor = ResolveResetConfirmationAnchor(origin, scope);
        _resetConfirmationOrigin = anchor;
        _resetConfirmationScope = scope;

        // The shared confirmation (R15 E4): header with × naming the exact scope, the question, Cancel (calm, first focus) and the one danger button in the platform's order.
        ConfirmPopover popover = new(ResetScopeActionTitle(scope), ResetQuestion(scope), Texts.T("settings.reset.confirm"),
            Texts.T("settings.reset.cancel"), "settings.reset.confirm", "settings.reset.cancel");
        Flyout flyout = popover.Flyout;
        _resetConfirmation = flyout;
        _resetConfirmationPopover = popover;
        popover.Confirmed += () =>
        {
            ResetDraft(scope);
            flyout.Hide();
        };
        popover.Closed += () =>
        {
            popover.Content.IsVisible = false;
            if (!ReferenceEquals(_resetConfirmation, flyout)) return;
            _resetConfirmation = null;
            _resetConfirmationPopover = null;
            NavigationMethod method = WorkspaceFocusInput.Current;
            if (IsEffectivelyVisible && !_isClosed && !anchor.Focus(method)) FocusSettingsContent(method);
        };
        popover.Show(anchor);
    }

    // Internal for the tests (SettingsResetCoverageTests): they run every scope against the real controls.
    internal void ResetDraft(SettingsResetScope scope)
    {
        if (_isClosed || IsBusy || !CanEditDraft) return;
        if (scope == SettingsResetScope.BooruAccounts)
        {
            _booruAccountsPanel?.ResetDraft();
            _danbooruUserAgentPanel?.ResetDraft();
            return;
        }
        using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
        bool sectionOrAll = true;
        switch (scope)
        {
            case SettingsResetScope.Interface: ResetInterfaceDraft(); break;
            case SettingsResetScope.ReadingMedia: ResetReadingMediaDraft(); break;
            case SettingsResetScope.Downloads: ResetDownloadsDraft(); break;
            case SettingsResetScope.DownloadsPerformance: ResetDownloadsPerformanceGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.WorkerBudgets: ResetWorkerBudgetsDraft(); break;
            case SettingsResetScope.LimitsCatalogs: ResetLimitsCatalogsGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsLists: ResetLimitsListsGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsPreviews: ResetLimitsPreviewsGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsImport: ResetLimitsImportGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsFolderSources: ResetLimitsFolderSourcesGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsArchiveIndex: ResetLimitsArchiveIndexGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsLocalTagger: ResetLimitsLocalTaggerGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsQuickTag: ResetLimitsQuickTagGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsBackgroundPolicy: ResetLimitsBackgroundPolicyGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsWorkerBudgets: ResetLimitsWorkerBudgetsGroupDraft(); sectionOrAll = false; break;
            case SettingsResetScope.LimitsMascot: ResetCatalogRows(SettingsResetScope.LimitsMascot, ResetDefaults.Values); sectionOrAll = false; break;
            case SettingsResetScope.Updates: ResetUpdatesDraft(); break;
            case SettingsResetScope.Notifications: ResetNotificationsDraft(); break;
            case SettingsResetScope.Behavior: ResetBehaviorDraft(); break;
            case SettingsResetScope.All:
                _importedBooruViewPreferences = default;
                ResetInterfaceDraft();
                ResetReadingMediaDraft();
                ResetDownloadsDraft();
                ResetWorkerBudgetsDraft();
                ResetUpdatesDraft();
                ResetNotificationsDraft();
                ResetBehaviorDraft();
                break;
        }

        // A section/all reset returns every affected numeric text to a valid draft; a group reset clears only its own fields' errors.
        if (sectionOrAll) ClearFieldErrors();
        ShowDraftResetStatus();
    }

    private void ShowDraftResetStatus()
    {
        SetStatusMessage("settings.reset.done");
        _resetStatusVisible = true;
        SettingsResetStatus.Text = Texts.T("settings.reset.done");
        SettingsResetStatus.IsVisible = true;
        SweepGroups();
        RefreshModifiedRows();
        UpdateGoToFieldButton();
        NotifyDraftStatusChanged();
    }

    /// <summary>
    /// The reset confirmation ("defaults loaded into the draft") stops being true with the next edit, discard or save: those
    /// write or replace the draft's values, so the header line must not keep claiming that the defaults are still in it.
    /// </summary>
    private void HideDraftResetStatus()
    {
        if (!_resetStatusVisible && !SettingsResetStatus.IsVisible) return;
        _resetStatusVisible = false;
        SettingsResetStatus.Text = string.Empty;
        SettingsResetStatus.IsVisible = false;
    }

    private void ResetInterfaceDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        SelectedTheme = Choice(ThemeChoices, defaults.Theme) ?? ThemeChoices.FirstOrDefault();
        SelectedIconPack = Choice(IconPackChoices, defaults.IconPreference);
        LoadEffectsDraft(defaults, captureBaseline: false);
        LoadWindowMaterialDraft(defaults);
        LoadPlatformMannersDraft(defaults);
        LoadDesignEffectsDraft(defaults);
        SelectedAnimations = Choice(AnimationsChoices, defaults.Animations) ?? AnimationsChoices.FirstOrDefault();
        LanguageInfo? selectedLanguage = LanguageChoices.FirstOrDefault(item => string.Equals(item.Code, defaults.Language, StringComparison.OrdinalIgnoreCase));
        if (selectedLanguage == null && source != null && !string.IsNullOrWhiteSpace(defaults.Language))
        {
            List<LanguageInfo> languages = new(LanguageChoices)
            {
                new LanguageInfo(defaults.Language, Texts.T("settings.unavailableLanguage", defaults.Language))
            };
            LanguageChoices = languages;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(LanguageChoices)));
            selectedLanguage = languages[^1];
        }
        SelectedLanguage = selectedLanguage;
        SelectedWorkspaceMode = Choice(WorkspaceChoices, defaults.WorkspaceMode) ?? WorkspaceChoices.FirstOrDefault();
        if (source != null)
            SetCompactDensityWithoutDraftEdit(source.CompactDensity);
        else
        {
            ResetPersonalAppearanceDraft(PersonalAppearanceArea.Shape);
            if (!ResetPersonalAppearanceDraft(PersonalAppearanceArea.Density))
                CompactDensity = defaults.CompactDensity;
            ResetPersonalAppearanceDraft(PersonalAppearanceArea.Font);
        }
        ShrinkWindowForBarebones = defaults.ShrinkWindowForBarebones;
        ResetFooterDraft(source);
        // The header tagline (mode and fixed quip) and the header monitor switch are shown in this section. The monitor switch and the
        // "Header graph" choice of the Behavior section are one stored setting, so the graph choice is reset here too.
        RefreshHeaderTaglineChoices(defaults.HeaderTagline, defaults.HeaderTaglineFixedId);
        LoadHeaderTaglineIntervalDraft(defaults.HeaderTaglineIntervalMinutes);
        RefreshStatsHeaderGraphChoices(defaults.StatsHeaderGraph);
        ResetViewerBackdropInterfaceDraft(defaults);
        LoadAccentEffectsDraft(defaults);
        ResetMascotInterfaceDraft(defaults);
        ResetCatalogRows(SettingsResetScope.Interface, defaults); // UIX-11: the page header title room
    }

    private void ResetReadingMediaDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        if (source != null)
        {
            SetReadingFontSizeChoiceWithoutDraftEdit(Choice(ReadingFontSizeChoices, source.EffectiveReadingFontSizeChoice));
            LoadReaderTypographyDraft(source);
        }
        else
        {
            if (!ResetPersonalAppearanceDraft(PersonalAppearanceArea.Reader))
                SelectedReadingFontSize = Choice(ReadingFontSizeChoices, defaults.ReadingFontSize);
            SetReaderFontDip(PersonalAppearance.ReaderFontDipDefault);
            SetReaderLineHeightPercent(PersonalAppearance.ReaderLineHeightPercentDefault);
        }
        SelectedReaderPostWidth = Choice(ReaderPostWidthChoices, defaults.ReaderPostWidth);
        SelectVideoDecoding(defaults.VideoHardwareDecoding);
        VideoAutoplay = defaults.VideoAutoplay;
        VideoStartMuted = defaults.VideoStartMuted;
        VideoVolume = defaults.VideoVolume;
        ResetNumber(VideoVolumeInput, defaults.VideoVolume);
        RememberReadingPosition = defaults.RememberReadingPosition;
        ShowShortcutHelp = defaults.ShowShortcutHelp;

        LoadReaderDraft(defaults);
        ReaderFindHistoryLimit = defaults.ReaderFindHistoryLimit;
        ResetNumber(ReaderFindHistoryLimitInput, defaults.ReaderFindHistoryLimit);
        ReaderTagQuickSuggestionLimit = defaults.ReaderTagQuickSuggestionLimit;
        ResetNumber(ReaderTagQuickSuggestionLimitInput, defaults.ReaderTagQuickSuggestionLimit);
        LoadBooruSearchDraft(defaults);
        GalleryPlaybackPreferences playback = GalleryPlaybackPreferences.FromConfig(defaults);
        SelectedGalleryPlaybackMode = Choice(GalleryPlaybackModeChoices, playback.Mode.ToString());
        GallerySlideshowSeconds = playback.ImageSeconds;
        ResetNumber(GallerySlideshowSecondsInput, playback.ImageSeconds);
        GalleryMediaFocus = playback.MediaFocus;
        GalleryOverlayControls = playback.OverlayControls;
        GalleryOverlayPostContext = playback.OverlayPostContext;
        LoadGalleryVideoDraft(playback);
        LoadViewerDraft(defaults, layoutReset: source == null, captureBaseline: false);
        // The tagging group is shown here (after the gallery). Draft only: "start in the card mode" keeps its loaded baseline.
        LoadTaggingDraft(defaults, captureBaseline: false);
    }

    private void ResetDownloadsDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        ResetCatalogRows(SettingsResetScope.DownloadsPerformance, defaults);
        DownloadPath = defaults.DownloadPath;
        if (source != null) _downloadRootReselected = DestinationPathChanged(defaults.DownloadPath);
        ExportFilenameTemplate = defaults.ExportFilenameTemplate;
        RecheckTimer = defaults.RecheckTimer;
        LoadAdaptiveRecheckDraft(defaults);
        LoadMediaVerificationDraft(defaults);
        LoadArchiveThumbnailsDraft(defaults);
        LoadBulkRetryDraft(defaults);
        MaxParallelDownloads = defaults.MaxParallelDownloads;
        ParallelDownloadsSafetyLimit = defaults.ParallelDownloadsSafetyLimit;
        ParallelDownloadsPerSource = defaults.ParallelDownloadsPerSource;
        BandwidthLimiterMB = source == null ? ResetDefaults.BandwidthLimiterMiB : defaults.BandwidthLimiter / (1024m * 1024m);
        ResetNumber(RecheckTimerInput, defaults.RecheckTimer);
        ResetNumber(ParallelDownloadsInput, defaults.MaxParallelDownloads);
        ResetNumber(ParallelDownloadsSafetyInput, defaults.ParallelDownloadsSafetyLimit);
        ResetNumber(ParallelDownloadsPerSourceInput, defaults.ParallelDownloadsPerSource);
        ResetNumber(BandwidthInput, BandwidthLimiterMB.Value);
        _destinationStatus = null;
        NotifyDestinationPreviewChanged();
        NotifyDestinationStatusChanged();
    }

    private void ResetGroupNumber(NumericUpDown input, decimal value)
    {
        ResetNumber(input, value);
        ClearResetNumberError(input);
    }

    private void ResetDownloadsPerformanceGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        ResetCatalogRows(SettingsResetScope.DownloadsPerformance, defaults);
        ParallelDownloadsSafetyLimit = defaults.ParallelDownloadsSafetyLimit;
        ParallelDownloadsPerSource = defaults.ParallelDownloadsPerSource;
        LoadMediaVerificationDraft(defaults);
        LoadBulkRetryDraft(defaults);
        ClearResetNumberError(BulkRetryConfirmTargetsInput);
        ResetGroupNumber(ParallelDownloadsSafetyInput, defaults.ParallelDownloadsSafetyLimit);
        ResetGroupNumber(ParallelDownloadsPerSourceInput, defaults.ParallelDownloadsPerSource);
        ClearResetNumberError(CompletedMediaVerificationHoursInput);
        ClearResetNumberError(CompletedMediaVerificationsPerMinuteInput);
        ClearResetNumberError(MediaVerificationHistoryLimitInput);
        ClearResetNumberError(WriterManifestCacheMiBInput);
    }

    private void ResetLimitsCatalogsGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        ResetCatalogRows(SettingsResetScope.LimitsCatalogs, defaults);
        BooruCatalogMiB = defaults.BooruCatalogLimitMiB;
        BooruRetryAfterCooldownHours = defaults.BooruRetryAfterCooldownHours;
        PrivateTagLimit = defaults.PrivateTagLimit;
        PrivateTagFileMiB = defaults.PrivateTagFileLimitMiB;
        PrivateTagCustomKindLimit = defaults.PrivateTagCustomKindLimit;
        PrivateTagParentLimit = defaults.PrivateTagParentLimit;
        SavedMediaFilterLimit = defaults.SavedMediaFilterLimit;
        MediaIndexCacheMiB = defaults.MediaIndexCacheLimitMiB;
        JournalStartupCacheMiB = defaults.JournalStartupCacheMiB;
        ClipboardUrlLimit = defaults.ClipboardUrlLimit;
        ClipboardTextLimitKiB = defaults.ClipboardTextLimitKiB;
        ResetGroupNumber(BooruCatalogMiBInput, defaults.BooruCatalogLimitMiB);
        ResetGroupNumber(BooruRetryAfterCooldownHoursInput, defaults.BooruRetryAfterCooldownHours);
        ResetGroupNumber(PrivateTagLimitInput, defaults.PrivateTagLimit);
        ResetGroupNumber(PrivateTagFileMiBInput, defaults.PrivateTagFileLimitMiB);
        ResetGroupNumber(PrivateTagCustomKindLimitInput, defaults.PrivateTagCustomKindLimit);
        ResetGroupNumber(PrivateTagParentLimitInput, defaults.PrivateTagParentLimit);
        ResetGroupNumber(SavedMediaFilterLimitInput, defaults.SavedMediaFilterLimit);
        ResetGroupNumber(MediaIndexCacheMiBInput, defaults.MediaIndexCacheLimitMiB);
        ResetGroupNumber(JournalStartupCacheMiBInput, defaults.JournalStartupCacheMiB);
        ResetGroupNumber(ClipboardUrlLimitInput, defaults.ClipboardUrlLimit);
        ResetGroupNumber(ClipboardTextLimitKiBInput, defaults.ClipboardTextLimitKiB);
    }

    private void ResetLimitsListsGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        FavoriteEntryLimit = defaults.FavoriteEntryLimit;
        FavoriteFileLimitMiB = defaults.FavoriteFileLimitMiB;
        PostBookmarkLimit = defaults.PostBookmarkLimit;
        SavedSearchLimit = defaults.SavedSearchLimit;
        ReaderGroupLimit = defaults.ReaderGroupLimit;
        ProfileRegistryLimit = defaults.ProfileRegistryLimit;
        SourcesWatchPreviewRows = defaults.SourcesWatchPreviewRows;
        PostFilterRuleLimit = defaults.PostFilterRuleLimit;
        HiddenPostLimit = defaults.HiddenPostLimit;
        ResetGroupNumber(FavoriteEntryLimitInput, defaults.FavoriteEntryLimit);
        ResetGroupNumber(FavoriteFileLimitMiBInput, defaults.FavoriteFileLimitMiB);
        ResetGroupNumber(PostBookmarkLimitInput, defaults.PostBookmarkLimit);
        ResetGroupNumber(SavedSearchLimitInput, defaults.SavedSearchLimit);
        ResetGroupNumber(ReaderGroupLimitInput, defaults.ReaderGroupLimit);
        ResetGroupNumber(ProfileRegistryLimitInput, defaults.ProfileRegistryLimit);
        ResetGroupNumber(SourcesWatchPreviewRowsInput, defaults.SourcesWatchPreviewRows);
        ResetGroupNumber(PostFilterRuleLimitInput, defaults.PostFilterRuleLimit);
        ResetGroupNumber(HiddenPostLimitInput, defaults.HiddenPostLimit);
        LoadTagQueueDraft(defaults, captureBaseline: false);
        LoadBooruGalleryDraft(defaults);
        LoadBooruListDraft(defaults);
        foreach (var field in TagQueueNumericFields()) ClearResetNumberError(field.Input);
        foreach (var field in BooruGalleryNumericFields()) ClearResetNumberError(field.Input);
        foreach (var field in BooruListNumericFields()) ClearResetNumberError(field.Input);
    }

    private void ResetLimitsPreviewsGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        ResetCatalogRows(SettingsResetScope.LimitsPreviews, defaults);
        ExportConfirmFiles = defaults.ExportConfirmFiles;
        ExportConfirmGiB = defaults.ExportConfirmGiB;
        PosterCacheLimitMiB = defaults.PosterCacheLimitMiB;
        PosterCacheFileLimit = defaults.PosterCacheFileLimit;
        AudioProbeCacheLimitMiB = defaults.AudioProbeCacheLimitMiB;
        AudioProbeCacheEntries = defaults.AudioProbeCacheEntries;
        ThumbnailCacheTiles = defaults.ThumbnailCacheTiles;
        GalleryImageCacheMiB = defaults.GalleryImageCacheMiB;
        GalleryPreloadAhead = defaults.GalleryPreloadAhead;
        GalleryPreloadBehind = defaults.GalleryPreloadBehind;
        ImageTileDiskCacheMiB = defaults.ImageTileDiskCacheMiB;
        PixelBufferReleaseSeconds = defaults.PixelBufferReleaseSeconds;
        ResetGroupNumber(ExportConfirmFilesInput, defaults.ExportConfirmFiles);
        ResetGroupNumber(ExportConfirmGiBInput, defaults.ExportConfirmGiB);
        ResetGroupNumber(PosterCacheLimitMiBInput, defaults.PosterCacheLimitMiB);
        ResetGroupNumber(PosterCacheFileLimitInput, defaults.PosterCacheFileLimit);
        ResetGroupNumber(AudioProbeCacheLimitMiBInput, defaults.AudioProbeCacheLimitMiB);
        ResetGroupNumber(AudioProbeCacheEntriesInput, defaults.AudioProbeCacheEntries);
        ResetGroupNumber(ThumbnailCacheTilesInput, defaults.ThumbnailCacheTiles);
        ResetGroupNumber(GalleryImageCacheMiBInput, defaults.GalleryImageCacheMiB);
        ResetGroupNumber(GalleryPreloadAheadInput, defaults.GalleryPreloadAhead);
        ResetGroupNumber(GalleryPreloadBehindInput, defaults.GalleryPreloadBehind);
        ResetGroupNumber(ImageTileDiskCacheMiBInput, defaults.ImageTileDiskCacheMiB);
        ResetGroupNumber(PixelBufferReleaseSecondsInput, defaults.PixelBufferReleaseSeconds);
        ResetViewerBackdropCacheGroupDraft(defaults);
    }

    private void ResetLimitsImportGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        ResetCatalogRows(SettingsResetScope.LimitsImport, defaults);
        ImportMaxFilesPerBatch = defaults.ImportMaxFilesPerBatch;
        ImportMaxBatchGiB = defaults.ImportMaxBatchGiB;
        ImportMaxFileMiB = defaults.ImportMaxFileMiB;
        ImportMaxTotalFiles = defaults.ImportMaxTotalFiles;
        ImportCatalogLimitMiB = defaults.ImportCatalogLimitMiB;
        ImportMaxTagsPerBatch = defaults.ImportMaxTagsPerBatch;
        ImportMaxBatches = defaults.ImportMaxBatches;
        ResetGroupNumber(ImportMaxFilesPerBatchInput, defaults.ImportMaxFilesPerBatch);
        ResetGroupNumber(ImportMaxBatchGiBInput, defaults.ImportMaxBatchGiB);
        ResetGroupNumber(ImportMaxFileMiBInput, defaults.ImportMaxFileMiB);
        ResetGroupNumber(ImportMaxTotalFilesInput, defaults.ImportMaxTotalFiles);
        ResetGroupNumber(ImportCatalogLimitMiBInput, defaults.ImportCatalogLimitMiB);
        ResetGroupNumber(ImportMaxTagsPerBatchInput, defaults.ImportMaxTagsPerBatch);
        ResetGroupNumber(ImportMaxBatchesInput, defaults.ImportMaxBatches);
        ResetYtDlpDraft(defaults);
    }

    private void ResetLimitsFolderSourcesGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        FolderSourceMaxFiles = defaults.FolderSourceMaxFiles;
        FolderSourceMaxRoots = defaults.FolderSourceMaxRoots;
        FolderSourceHashParallelism = defaults.FolderSourceHashParallelism;
        FolderSourceHashMaxFileGiB = defaults.FolderSourceHashMaxFileGiB;
        FolderSourceRescanMinutes = defaults.FolderSourceRescanMinutes;
        FolderSourceCatalogLimitMiB = defaults.FolderSourceCatalogLimitMiB;
        FolderSourceGalleryHashWindow = defaults.FolderSourceGalleryHashWindow;
        FolderSourceBackgroundHashing = defaults.FolderSourceBackgroundHashing;
        ResetGroupNumber(FolderSourceMaxFilesInput, defaults.FolderSourceMaxFiles);
        ResetGroupNumber(FolderSourceMaxRootsInput, defaults.FolderSourceMaxRoots);
        ResetGroupNumber(FolderSourceHashParallelismInput, defaults.FolderSourceHashParallelism);
        ResetGroupNumber(FolderSourceHashMaxFileGiBInput, defaults.FolderSourceHashMaxFileGiB);
        ResetGroupNumber(FolderSourceRescanMinutesInput, defaults.FolderSourceRescanMinutes);
        ResetGroupNumber(FolderSourceCatalogLimitMiBInput, defaults.FolderSourceCatalogLimitMiB);
        ResetGroupNumber(FolderSourceGalleryHashWindowInput, defaults.FolderSourceGalleryHashWindow);
        ResetCatalogRows(SettingsResetScope.LimitsFolderSources, defaults);
    }

    private void ResetLimitsArchiveIndexGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        MediaIndexMaxEntries = defaults.MediaIndexMaxEntries;
        MediaIndexMaxThreads = defaults.MediaIndexMaxThreads;
        ArchiveTagFilterTagsPerList = defaults.ArchiveTagFilterTagsPerList;
        UrlTextExportLimitMiB = defaults.UrlTextExportLimitMiB;
        ExportHistorySizeMiB = defaults.ExportHistorySizeMiB;
        ExportHistoryEntryLimit = defaults.ExportHistoryEntryLimit;
        BoardAdmissionSizeMiB = defaults.BoardAdmissionSizeMiB;
        SlashTagSuggestionCount = defaults.SlashTagSuggestionCount;
        VideoScrubCacheLimitMiB = defaults.VideoScrubCacheLimitMiB;
        ResetGroupNumber(MediaIndexMaxEntriesInput, defaults.MediaIndexMaxEntries);
        ResetGroupNumber(MediaIndexMaxThreadsInput, defaults.MediaIndexMaxThreads);
        ResetGroupNumber(ArchiveTagFilterTagsPerListInput, defaults.ArchiveTagFilterTagsPerList);
        ResetGroupNumber(UrlTextExportLimitMiBInput, defaults.UrlTextExportLimitMiB);
        ResetGroupNumber(ExportHistorySizeMiBInput, defaults.ExportHistorySizeMiB);
        ResetGroupNumber(ExportHistoryEntryLimitInput, defaults.ExportHistoryEntryLimit);
        ResetGroupNumber(BoardAdmissionSizeMiBInput, defaults.BoardAdmissionSizeMiB);
        ResetGroupNumber(SlashTagSuggestionCountInput, defaults.SlashTagSuggestionCount);
        ResetGroupNumber(VideoScrubCacheLimitMiBInput, defaults.VideoScrubCacheLimitMiB);
        ResetCatalogRows(SettingsResetScope.LimitsArchiveIndex, defaults);
    }

    private void ResetLimitsLocalTaggerGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        TagSuggestionConfidencePercent = defaults.TagSuggestionConfidencePercent;
        TagSuggestionStoreMiB = defaults.TagSuggestionStoreMiB;
        LocalTaggerManifestKiB = defaults.LocalTaggerManifestKiB;
        LocalTaggerWeightsMiB = defaults.LocalTaggerWeightsMiB;
        LocalTaggerInputTensorMiB = defaults.LocalTaggerInputTensorMiB;
        ResetGroupNumber(TagSuggestionConfidencePercentInput, defaults.TagSuggestionConfidencePercent);
        ResetGroupNumber(TagSuggestionStoreMiBInput, defaults.TagSuggestionStoreMiB);
        ResetGroupNumber(LocalTaggerManifestKiBInput, defaults.LocalTaggerManifestKiB);
        ResetGroupNumber(LocalTaggerWeightsMiBInput, defaults.LocalTaggerWeightsMiB);
        ResetGroupNumber(LocalTaggerInputTensorMiBInput, defaults.LocalTaggerInputTensorMiB);
    }

    private void ResetLimitsQuickTagGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        LoadQuickTagDraft(defaults);
        foreach (var field in QuickTagNumericFields()) ClearResetNumberError(field.Input);
    }

    private void ResetLimitsBackgroundPolicyGroupDraft() =>
        ResetCatalogRows(SettingsResetScope.LimitsBackgroundPolicy, ResetDefaults.Values);

    private void ResetLimitsWorkerBudgetsGroupDraft()
    {
        Config defaults = ResetDefaults.Values;
        ProductionWorkers = defaults.PluginMaximumProductionWorkers;
        WorkerIdleMinutes = defaults.PluginWorkerIdleMinutes;
        SourceHeapMiB = defaults.PluginSourceHeapMiB;
        FilterHeapMiB = defaults.PluginFilterHeapMiB;
        ResetGroupNumber(ProductionWorkersInput, defaults.PluginMaximumProductionWorkers);
        ResetGroupNumber(WorkerIdleMinutesInput, defaults.PluginWorkerIdleMinutes);
        ResetGroupNumber(SourceHeapMiBInput, defaults.PluginSourceHeapMiB);
        ResetGroupNumber(FilterHeapMiBInput, defaults.PluginFilterHeapMiB);
        ResetCatalogRows(SettingsResetScope.LimitsWorkerBudgets, defaults);
    }

    private void ResetWorkerBudgetsDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        // The budgets, caches, imports and folder-source limits come from the loader that the start, the discard and the save use too.
        LoadBudgetsDraft(defaults);
        // Shown in this section although the reader loader owns them.
        PostFilterRuleLimit = defaults.PostFilterRuleLimit;
        HiddenPostLimit = defaults.HiddenPostLimit;
        ResetNumber(PostFilterRuleLimitInput, defaults.PostFilterRuleLimit);
        ResetNumber(HiddenPostLimitInput, defaults.HiddenPostLimit);
        LoadQuickTagDraft(defaults);
        LoadLimitNumbersDraft(defaults, includeDownloads: false);
        // The tagging queue limits and the media-page widths; the widths keep their loaded baseline (the merge on save compares with it).
        LoadTagQueueDraft(defaults, captureBaseline: false);
        LoadBooruGalleryDraft(defaults);
        LoadBooruListDraft(defaults);
        ResetYtDlpDraft(defaults);
    }

    private void ResetUpdatesDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        AutomaticUpdateChecks = defaults.AutomaticUpdateChecks;
        IncludePrereleaseUpdates = defaults.IncludePrereleaseUpdates;
        LoadUpdateScheduleDraft(defaults);
    }

    private void ResetNotificationsDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        ShowInformationNotifications = defaults.ShowInformationNotifications;
        ShowWarningNotifications = defaults.ShowWarningNotifications;
        ShowErrorNotifications = defaults.ShowErrorNotifications;
        WorkViewSwitchNoticeSeconds = defaults.WorkViewSwitchNoticeSeconds;
        ResetNumber(WorkViewSwitchNoticeSecondsInput, defaults.WorkViewSwitchNoticeSeconds);
        LoadToastDraft(defaults);
        LoadSystemNotificationsDraft(defaults);
    }

    private void ResetBehaviorDraft(Config? source = null)
    {
        Config defaults = source ?? ResetDefaults.Values;
        SaveUrlsOnExit = defaults.SaveUrlsOnExit;
        ShowBoardAdmissionWizard = defaults.ShowBoardAdmissionWizard;
        LoadBoardSuggestionDraft(defaults);
        MonitorClipboardUrls = defaults.MonitorClipboardUrls;
        SubmitUrlsOnPaste = defaults.SubmitUrlsOnPaste;
        MinimizeToTray = defaults.MinimizeToTray;
        CloseToTray = defaults.CloseToTray;
        StartInTray = defaults.StartInTray;
        LoadShutdownLimitDraft(defaults);
        LoadStatisticsDraft(defaults);
        StatsHeaderIcons = defaults.StatsHeaderIcons;
        RefreshStatsHeaderGraphChoices(defaults.StatsHeaderGraph);
    }

    private static SettingsChoice? Choice(System.Collections.Generic.IReadOnlyList<SettingsChoice> choices, string? value) =>
        choices.FirstOrDefault(item => string.Equals(item.Value, value, StringComparison.Ordinal));

    private void EndResetLifetime()
    {
        CloseSectionResetMenu();
        Flyout? confirmation = _resetConfirmation;
        _resetConfirmation = null;
        _resetConfirmationPopover = null;
        _resetConfirmationOrigin = null;
        confirmation?.Hide();
    }
}
