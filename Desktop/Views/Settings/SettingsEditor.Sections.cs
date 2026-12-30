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
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop;

namespace MeowChan;

public partial class SettingsEditor
{
    private SectionNavigationController? _sectionNavigation;
    private string _selectedCategoryId = "settings.interface";
    private Control? _mountedCategory;
    private (string Id, string Title)[] _lastSectionSignature = Array.Empty<(string, string)>();
    private string? _lastSectionLanguage;

    // Pages keep their editors and draft for this editor's entire lifetime.
    private IEnumerable<(string Id, Control Page)> CategoryPages(bool includeUnavailable = false)
    {
        yield return ("settings.interface", SettingsInterfacePage);
        yield return ("settings.reading-media", SettingsReadingMediaPage);
        yield return ("settings.downloads", SettingsDownloadsPage);
        yield return ("settings.worker-budgets", SettingsWorkerBudgetsPage);
        if (includeUnavailable || _booruAccountSource != null) yield return ("settings.booru-accounts", SettingsBooruAccountsPage);
        yield return ("settings.updates", SettingsUpdatesPage);
        yield return ("settings.notifications", SettingsNotificationsSection);
        yield return ("settings.behavior", SettingsBehaviorPage);
        yield return ("settings.workviews", SettingsWorkViewsPage);
        yield return ("settings.shortcuts", ShortcutsEditor);
    }

    private void DetachInactiveCategories()
    {
        foreach (var (id, page) in CategoryPages(includeUnavailable: true))
        {
            // Draft bindings and search labels stay current while the page is outside the tree.
            page.DataContext = this;
            if (id == _selectedCategoryId) _mountedCategory = page;
            else if (page == SettingsWorkViewsPage) SettingsContentLayout.Children.Remove(page);
            else SettingsContent.Children.Remove(page);
        }
    }

    internal void SelectCategory(string id, bool resetWorkViewOverview = true)
    {
        Control? page = CategoryPages().FirstOrDefault(item => item.Id == id).Page;
        if (page is null) return;
        bool changed = _selectedCategoryId != id;
        _selectedCategoryId = id;
        // The overview's table scrolls internally and needs the finite height of the page.
        bool showOverview = id == "settings.workviews";
        SettingsContentLayout.RowDefinitions[0].Height = showOverview ? GridLength.Star : GridLength.Auto;
        SettingsScrollViewer.VerticalScrollBarVisibility = showOverview ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        if (!ReferenceEquals(page, _mountedCategory))
        {
            if (_mountedCategory is { } previous)
            {
                previous.IsVisible = false;
                // Every page left in the tree keeps its styled controls alive, together several hundred MiB. The page object keeps its
                // editors and draft; a rejected raw text is put back by QueueInvalidFieldFocus after the page returns.
                Panel left = previous == SettingsWorkViewsPage ? SettingsContentLayout : SettingsContent;
                left.Children.Remove(previous);
            }
            Panel host = showOverview ? SettingsContentLayout : SettingsContent;
            if (!host.Children.Contains(page))
                host.Children.Insert(0, page);
            page.IsVisible = true;
            _mountedCategory = page;
        }
        foreach (Grid header in SettingsSectionHeaders.Children.OfType<Grid>()) header.IsVisible = Equals(header.Tag, id);
        SyncCategorySelection();
        if (id == "settings.workviews") EnsureWorkViewOverview();
        if (id == "settings.worker-budgets")
        {
            EnsureMediaFolders();
        }
        if (id == "settings.booru-accounts") RefreshBooruAccounts();
        if (id == "settings.behavior" && changed) OpenActions.Start(() => RefreshBrowserLinkRegistrationAsync(), "browser-links.status");
        // A regular category entry is not WV12 Details: leave no stale diff, page or text restriction behind.
        if (id == "settings.workviews" && resetWorkViewOverview) _workViewOverview?.SetDifferenceFilter(null);
        if (changed)
        {
            _searchJumpRevision++;
            _errorRevealRevision++;
            SettingsScrollViewer.Offset = default;
        }
        ApplyActiveCategoryLayoutIfNeeded();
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
        _sectionNavigation.Navigating += () =>
        {
            _suppressPassiveErrorReveal = true;
            _errorRevealRevision++;
            _searchJumpRevision++;
        };
        SettingsSections.Connect(_sectionNavigation);
        RefreshSectionNavigation();
        AttachedToVisualTree += (_, _) => RefreshSectionNavigation();
        DetachedFromVisualTree += (_, _) => { _sectionFocusTransferRevision++; _pendingSectionFocusTransfer = null; };
    }

    private void ActivateCategory(string id)
    {
        if (!IsEditable) return;
        EnterSection(id);
        SettingsSections.Navigate(id);
        SyncCategorySelection();
    }

    private void SyncCategorySelection()
    {
        foreach (ToggleButton button in SettingsCategoryLinks.Children.OfType<ToggleButton>())
        {
            if (button is SettingsCategoryButton category) category.SyncSelection();
            else button.IsChecked = Equals(button.Tag, _selectedCategoryId);
        }
    }

    private sealed class SettingsCategoryButton : ToggleButton
    {
        private readonly Func<bool> _isSelected;
        private readonly Action _activate;
        private bool _syncingSelection;
        private bool _inClick;

        internal SettingsCategoryButton(string id, string title, Func<bool> isSelected, Action activate)
        {
            _isSelected = isSelected;
            _activate = activate;
            Tag = id;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Left;
            Content = new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Classes.Add("settings-category");
            AutomationProperties.SetName(this, title);
            CommandBindings.BindExisting(this, "sections.go-to");
            SyncSelection();
        }

        protected override Type StyleKeyOverride => typeof(ToggleButton);
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        internal void SyncSelection()
        {
            if (_isSelected is null) return;
            bool selected = _isSelected();
            if (IsChecked == selected) return;
            _syncingSelection = true;
            try { IsChecked = selected; }
            finally { _syncingSelection = false; }
        }

        // SettingsEditor owns which category is selected; never flip IsChecked locally on click or Toggle().
        protected override void Toggle()
        {
            if (!_inClick) ActivateFromToggle();
            else SyncSelection();
        }

        protected override void OnClick()
        {
            _inClick = true;
            try { base.OnClick(); }
            finally { _inClick = false; }
            SyncSelection();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (!_syncingSelection && change.Property == IsCheckedProperty) SyncSelection();
        }

        private void ActivateFromToggle()
        {
            _activate();
            SyncSelection();
        }

        private sealed class Peer(SettingsCategoryButton owner) : ToggleButtonAutomationPeer(owner), IToggleProvider
        {
            void IToggleProvider.Toggle()
            {
                EnsureEnabled();
                owner.ActivateFromToggle();
            }
        }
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
            string sectionId = section.Id;
            var button = new SettingsCategoryButton(
                sectionId,
                section.Title,
                () => string.Equals(_selectedCategoryId, sectionId, StringComparison.Ordinal),
                () => ActivateCategory(sectionId));
            // A later Tab/focus back into navigation supersedes an older queued
            // section-target reveal. Normal activation focuses before Click.
            button.GotFocus += (_, _) => _sectionNavigation?.CancelPendingNavigation();
            button.Click += (_, _) => ActivateCategory(sectionId);
            SettingsCategoryLinks.Children.Add(button);
        }
        // Rebuilding labels must not turn an already-open WV12 Details visit into a normal entry.
        SelectCategory(_selectedCategoryId, resetWorkViewOverview: false);
        if (focused != null && SettingsCategories.IsVisible)
            SettingsCategoryLinks.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, focused))?.Focus();
    }

    private void RefreshSectionNavigation()
    {
        if (_sectionNavigation == null || _isClosed) return;
        var sections = new List<SectionDescriptor>
        {
            PinnedSection("settings.interface", InterfaceTitle, SettingsInterfaceHeading),
            PinnedSection("settings.reading-media", ReadingMediaTitle, SettingsReadingMediaHeading),
            PinnedSection("settings.downloads", DownloadsTitle, SettingsDownloadsHeading),
            PinnedSection("settings.worker-budgets", StorageLimitsLabel, SettingsWorkerBudgetsPageTitle),
            PinnedSection("settings.updates", UpdatesTitle, SettingsUpdatesHeading)
        };
        if (_booruAccountSource != null)
            sections.Insert(4, PinnedSection("settings.booru-accounts", BooruAccountsLabel, SettingsBooruAccountsHeading));
        sections.Add(PinnedSection("settings.notifications", NotificationsTitle, SettingsNotificationsHeading));
        sections.Add(PinnedSection("settings.behavior", BehaviorTitle, SettingsBehaviorHeading));
        sections.Add(new("settings.workviews", WorkViewsTitle, () => SettingsContentLayout,
            () => SelectCategory("settings.workviews"), () => SettingsWorkViewsHeading));
        sections.Add(new("settings.shortcuts", MeowChan.Desktop.Localization.Texts.T("shortcuts.title"),
            () => ShortcutsEditor.SectionHeading, () => SelectCategory("settings.shortcuts")));
        _sectionNavigation.SetSections(sections);
        SettingsSections.Refresh();
        SettingsSections.IsVisible = !SettingsCategories.IsVisible;
        string language = MeowChan.Desktop.Localization.Texts.Language;
        bool signatureChanged = !string.Equals(_lastSectionLanguage, language, StringComparison.Ordinal)
            || _lastSectionSignature.Length != sections.Count
            || sections.Where((section, index) => section.Id != _lastSectionSignature[index].Id
                || !string.Equals(section.Title, _lastSectionSignature[index].Title, StringComparison.Ordinal)).Any();
        if (signatureChanged || SettingsCategoryLinks.Children.Count != sections.Count)
        {
            _lastSectionLanguage = language;
            _lastSectionSignature = sections.Select(section => (section.Id, section.Title)).ToArray();
            RefreshCategoryLinks(sections);
            if (signatureChanged) SearchLanguageRefreshed();
        }
        else
        {
            SyncCategorySelection();
        }

        // The form starts at the scroll target while focus goes to the heading above the viewport.
        SectionDescriptor PinnedSection(string id, string title, Control heading) =>
            new(id, title, () => SettingsContent, () => EnterSection(id), () => heading);
    }
}
