using System;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Collections.Generic;
using System.Linq;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop;

namespace MeowChan;

public partial class SettingsEditor
{
    private SectionNavigationController? _sectionNavigation;
    private string _selectedCategoryId = "settings.interface";

    // Pages keep their editors and draft for this editor's entire lifetime.
    private IEnumerable<(string Id, Control Page)> CategoryPages()
    {
        yield return ("settings.interface", SettingsInterfacePage);
        yield return ("settings.reading-media", SettingsReadingMediaPage);
        yield return ("settings.downloads", SettingsDownloadsPage);
        yield return ("settings.worker-budgets", SettingsWorkerBudgetsPage);
        if (_booruAccountSource != null) yield return ("settings.booru-accounts", SettingsBooruAccountsPage);
        yield return ("settings.updates", SettingsUpdatesPage);
        yield return ("settings.notifications", SettingsNotificationsSection);
        yield return ("settings.behavior", SettingsBehaviorPage);
        yield return ("settings.workviews", SettingsWorkViewsPage);
        yield return ("settings.shortcuts", ShortcutsEditor);
    }

    internal void SelectCategory(string id, bool resetWorkViewOverview = true)
    {
        if (!CategoryPages().Any(item => item.Id == id)) return;
        bool changed = _selectedCategoryId != id;
        _selectedCategoryId = id;
        foreach (var item in CategoryPages()) item.Page.IsVisible = item.Id == id;
        foreach (ToggleButton button in SettingsCategoryLinks.Children.OfType<ToggleButton>())
        {
            bool selected = Equals(button.Tag, id);
            button.IsChecked = selected;
        }
        if (id == "settings.workviews") EnsureWorkViewOverview();
        if (id == "settings.worker-budgets") EnsureMediaFolders();
        if (id == "settings.booru-accounts") RefreshBooruAccounts();
        // A regular category entry is not WV12 Details: leave no stale diff, page or text restriction behind.
        if (id == "settings.workviews" && resetWorkViewOverview) _workViewOverview?.SetDifferenceFilter(null);
        if (changed) SettingsScrollViewer.Offset = default;
        RefreshModifiedFilterOnCategoryChanged();
    }

    private void SelectCategoryContaining(Control input)
    {
        foreach (var item in CategoryPages())
        {
            // Logical as well as visual: a collapsed group's content may not have a visual parent yet.
            if (!ReferenceEquals(input, item.Page) && !input.GetVisualAncestors().Contains(item.Page)
                && !input.GetLogicalAncestors().Contains(item.Page)) continue;
            SelectCategory(item.Id);
            return;
        }
    }
    private long _sectionFocusTransferRevision;
    private (TopLevel Owner, object? Focus, string? SectionId)? _pendingSectionFocusTransfer;

    private void QueueSectionNavigationFocus(TopLevel owner, Control? origin, bool categories, string? sectionId)
    {
        if (!categories) SettingsSections.IsExpanded = true;
        object? focusAtRequest = owner.FocusManager?.GetFocusedElement();
        long request = _sectionFocusTransferRevision;
        _pendingSectionFocusTransfer = (owner, focusAtRequest, sectionId);
        bool superseded = false;
        // This single deferred transfer must not overtake a newer keyboard,
        // pointer or focus decision, even when the hidden origin cleared focus.
        void Supersede()
        {
            superseded = true;
            if (request != _sectionFocusTransferRevision) return;
            _sectionFocusTransferRevision++;
            _pendingSectionFocusTransfer = null;
        }
        EventHandler<KeyEventArgs> onKey = (_, _) => Supersede();
        EventHandler<PointerPressedEventArgs> onPointer = (_, _) => Supersede();
        EventHandler<FocusChangedEventArgs> onFocus = (_, _) => Supersede();
        EventHandler onDeactivate = (_, _) => Supersede();
        Window? ownerWindow = owner as Window;
        void StopObserving()
        {
            owner.RemoveHandler(KeyDownEvent, onKey);
            owner.RemoveHandler(PointerPressedEvent, onPointer);
            owner.RemoveHandler(GotFocusEvent, onFocus);
            if (ownerWindow != null) ownerWindow.Deactivated -= onDeactivate;
        }
        owner.AddHandler(KeyDownEvent, onKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(PointerPressedEvent, onPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(GotFocusEvent, onFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        if (ownerWindow != null) ownerWindow.Deactivated += onDeactivate;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                object? currentFocus = owner.FocusManager?.GetFocusedElement();
                bool sameFocus = ReferenceEquals(currentFocus, focusAtRequest)
                    || currentFocus == null && origin?.IsEffectivelyVisible == false;
                if (superseded || request != _sectionFocusTransferRevision || !sameFocus || _isClosed
                    || !ReferenceEquals(TopLevel.GetTopLevel(this), owner) || !IsEffectivelyVisible || !IsEditable
                    || owner is Window { IsActive: false } || SettingsCategories.IsVisible != categories) return;
                // Do not classify this bounded transfer as a newer user focus.
                StopObserving();
                // The new presentation now has a real layout/focus target.
                if (categories)
                    (SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, sectionId))
                        ?? SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault())?.Focus();
                else SettingsSections.OpenNavigation();
            }
            finally
            {
                StopObserving();
                if (request == _sectionFocusTransferRevision) _pendingSectionFocusTransfer = null;
            }
        }, DispatcherPriority.Loaded);
    }
    public bool CanOpenSectionNavigation => IsEditable && _sectionNavigation?.IsAvailable == true;
    public string? SelectedSectionId => SettingsCategoryLinks.Children.OfType<Button>()
        .FirstOrDefault(button => button.IsKeyboardFocusWithin)?.Tag as string
        ?? (SettingsSections.IsKeyboardFocusWithin ? SettingsSections.SelectedSectionId : null) ?? _selectedCategoryId;
    public void OpenSectionNavigation()
    {
        if (!CanOpenSectionNavigation) return;
        if (!SettingsCategories.IsVisible)
        {
            SettingsSections.OpenNavigation();
            return;
        }
        (SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, _selectedCategoryId))
            ?? SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault())?.Focus();
    }
    public bool CanGoToSection(string id) => IsEditable
        && (SettingsSections.IsExpanded || SettingsCategories.IsVisible && SettingsCategories.IsKeyboardFocusWithin)
        && _sectionNavigation?.CanNavigate(id) == true;
    public void GoToSection(string id) { if (CanGoToSection(id)) SettingsSections.Navigate(id); }

    internal bool TryDismissSectionNavigation()
    {
        if (!SettingsSections.IsEffectivelyVisible || !SettingsSections.IsExpanded || !SettingsSections.IsKeyboardFocusWithin) return false;
        CloseSectionNavigation();
        return true;
    }

    private void CloseSectionNavigation()
    {
        SettingsSections.IsExpanded = false;
        FocusSettingsContent();
    }

    internal void ToggleSectionNavigation()
    {
        if (!CanOpenSectionNavigation) return;
        if (!SettingsCategories.IsVisible && SettingsSections.IsExpanded) CloseSectionNavigation();
        else OpenSectionNavigation();
    }

    private void InitializeSectionNavigation()
    {
        Desktop.WorkViews.WorkViewMoreSurface.PrepareKeyboardToggle(SettingsMoreButton);
        CommandBindings.BindExisting(SettingsMoreButton, MoreActionsCommandId);
        AutomationProperties.SetAutomationId(SettingsSections, SettingsSections.Name);
        SettingsSections.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutService.IsCapturing || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None
                || e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<ComboBox>().Any(box => box.IsDropDownOpen)) return;
            e.Handled = TryDismissSectionNavigation();
        }, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutService.IsCapturing
                || CommandRouter.IsNativeInput(e.Source, e.Key) && !CommandBindings.IsTextSafeChord(e)) return;
            if (IsEditable && ShortcutService.Current.Matches(e, MoreActionsCommandId)) ToggleSettingsMore();
            else if (!SettingsCategories.IsVisible && CanOpenSectionNavigation
                && ShortcutService.Current.Matches(e, "sections.open-navigation")) ToggleSectionNavigation();
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _sectionNavigation = new SectionNavigationController(SettingsScrollViewer, () => !_isClosed && IsEditable);
        _sectionNavigation.Navigating += () => { _suppressPassiveErrorReveal = true; _errorRevealRevision++; };
        SettingsSections.Connect(_sectionNavigation);
        RefreshSectionNavigation();
        AttachedToVisualTree += (_, _) => RefreshSectionNavigation();
        DetachedFromVisualTree += (_, _) => { _sectionFocusTransferRevision++; _pendingSectionFocusTransfer = null; };
    }

    private void RefreshCategoryLinks(IReadOnlyList<SectionDescriptor> sections)
    {
        // Both presentations share the controller, targets and explicit navigation.
        // A refresh updates labels only; it never materializes or replaces editors.
        string? focused = SettingsCategoryLinks.Children.OfType<Button>()
            .FirstOrDefault(button => button.IsKeyboardFocusWithin)?.Tag as string;
        SettingsCategoryLinks.Children.Clear();
        foreach (SectionDescriptor section in sections)
        {
            var button = new ToggleButton { Tag = section.Id, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = section.Title, TextWrapping = Avalonia.Media.TextWrapping.Wrap } };
            button.Classes.Add("settings-category");
            AutomationProperties.SetName(button, section.Title);
            CommandBindings.BindExisting(button, "sections.go-to");
            // A later Tab/focus back into navigation supersedes an older queued
            // section-target reveal. Normal activation focuses before Click.
            button.GotFocus += (_, _) => _sectionNavigation?.CancelPendingNavigation();
            button.Click += (_, _) => SettingsSections.Navigate(section.Id);
            SettingsCategoryLinks.Children.Add(button);
        }
        // Rebuilding labels must not turn an already-open WV12 Details visit into a normal entry.
        SelectCategory(_selectedCategoryId, resetWorkViewOverview: false);
        if (focused != null && SettingsCategories.IsVisible)
            SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, focused))?.Focus();
    }

    // Scroll to the complete section or group header, not the title TextBlock. This keeps
    // adjacent actions (especially Reset) visible after a category or search jump.
    private static Control SectionHeaderTarget(Control target)
    {
        static bool IsHeaderGrid(Grid grid) => grid.Classes.Contains("settings-section-header") || grid.Classes.Contains("settings-group-header");
        Grid? visualHeader = target.GetVisualAncestors().OfType<Grid>().FirstOrDefault(IsHeaderGrid);
        if (visualHeader != null) return visualHeader;

        Grid? logicalHeader = target.GetLogicalAncestors().OfType<Grid>().FirstOrDefault(IsHeaderGrid);
        return logicalHeader ?? target;
    }

    private void RefreshSectionNavigation()
    {
        if (_sectionNavigation == null || _isClosed) return;
        var sections = new List<SectionDescriptor>
        {
            new("settings.interface", InterfaceTitle, () => SectionHeaderTarget(SettingsInterfaceHeading), () => SelectCategory("settings.interface"), () => SettingsInterfaceHeading),
            new("settings.reading-media", ReadingMediaTitle, () => SectionHeaderTarget(SettingsReadingMediaHeading), () => SelectCategory("settings.reading-media"), () => SettingsReadingMediaHeading),
            new("settings.downloads", DownloadsTitle, () => SectionHeaderTarget(SettingsDownloadsHeading), () => SelectCategory("settings.downloads"), () => SettingsDownloadsHeading),
            new("settings.worker-budgets", StorageLimitsLabel, () => SectionHeaderTarget(SettingsWorkerBudgetsPageTitle),
                () => { SelectCategory("settings.worker-budgets"); SettingsLimitsGroup.IsExpanded = true; SettingsWorkerBudgetsHeading.IsExpanded = true; }, () => SettingsWorkerBudgetsPageTitle),
            new("settings.updates", UpdatesTitle, () => SectionHeaderTarget(SettingsUpdatesHeading), () => SelectCategory("settings.updates"), () => SettingsUpdatesHeading)
        };
        if (_booruAccountSource != null)
            sections.Insert(4, new("settings.booru-accounts", BooruAccountsLabel, () => SettingsBooruAccountsHeading,
                () => SelectCategory("settings.booru-accounts"), () => SettingsBooruAccountsHeading));
        AddOptional("settings.notifications", "SettingsNotificationsHeading");
        sections.Add(new("settings.behavior", BehaviorTitle, () => SectionHeaderTarget(SettingsBehaviorHeading), () => SelectCategory("settings.behavior"), () => SettingsBehaviorHeading));
        sections.Add(new("settings.workviews", WorkViewsTitle, () => SectionHeaderTarget(SettingsWorkViewsHeading), () => SelectCategory("settings.workviews"), () => SettingsWorkViewsHeading));
        AddOptional("settings.shortcuts", "ShortcutsEditor");
        _sectionNavigation.SetSections(sections);
        SettingsSections.Refresh();
        SettingsSections.IsVisible = !SettingsCategories.IsVisible;
        RefreshCategoryLinks(sections);
        SearchLanguageRefreshed();

        void AddOptional(string id, string name)
        {
            Control? target = this.FindControl<Control>(name);
            if (target == null) return;
            string title = target is TextBlock text ? text.Text ?? id
                : MeowChan.Desktop.Localization.Texts.T("shortcuts.title");
            sections.Add(new SectionDescriptor(id, title, () =>
            {
                Control? current = this.FindControl<Control>(name);
                return name == "ShortcutsEditor"
                    ? SectionHeaderTarget((current as MeowChan.Desktop.Commands.ShortcutEditor)?.SectionHeading ?? current)
                    : SectionHeaderTarget(current);
            }, () => SelectCategory(id), () =>
            {
                Control? current = this.FindControl<Control>(name);
                return name == "ShortcutsEditor"
                    ? (current as MeowChan.Desktop.Commands.ShortcutEditor)?.SectionHeading ?? current
                    : current;
            }));
        }
    }
}
