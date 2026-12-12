using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// Per-row modified-from-default indicators (with inline draft reset) and the "Modified only" filter toggle
/// in the settings header. All controls are attached at runtime to preserve the AXAML uniform-row and header contracts.
/// </summary>
public partial class SettingsEditor
{
    private sealed class ModifiedRowSlot
    {
        public required DefaultSetting Setting;
        public required Control Input;
        public required Control Row;
        public required StackPanel LabelHost;
        public required bool InsertAfterFieldLabel;
        public StackPanel? Badge;
        public TextBlock? BadgeText;
        public Button? ResetButton;
        public bool IsModified;
        public required bool FeatureEnabled;
        public required string Category;
    }

    private sealed class ModifiedRefreshBatchScope(SettingsEditor owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._suppressModifiedRefresh = false;
            owner.RefreshModifiedRows();
        }
    }

    private sealed class EmptyModifiedDisposable : IDisposable
    {
        internal static readonly EmptyModifiedDisposable Instance = new();
        public void Dispose() { }
    }

    private readonly List<ModifiedRowSlot> _modifiedRows = new();
    private readonly Dictionary<Control, ModifiedRowSlot[]> _modifiedRowsByContainer = new();
    private readonly Dictionary<Control, IDisposable> _modifiedFilterHidden = new();
    private readonly Dictionary<Expander, bool> _modifiedSavedExpanders = new();
    private readonly List<(Control Control, EventHandler<AvaloniaPropertyChangedEventArgs> Handler)> _modifiedInputSubscriptions = new();
    private ToggleButton? _modifiedOnlyToggle;
    private ToggleButton? _modifiedOnlyWidthReserve;
    private WorkspaceEmptyState? _modifiedEmptyState;
    private bool _modifiedFilterActive;
    private bool _suppressModifiedRefresh;
    private int _modifiedCount;

    internal bool IsModifiedFilterActive => _modifiedOnlyToggle?.IsChecked == true;
    internal int ModifiedSettingsCount => _modifiedCount;

    private readonly record struct IndexedInputMeta(string Category, Control Input, Border? DividerRow, StackPanel? WideRow, bool FeatureEnabled);

    private void CollectModifiedRowInputs(string category, ILogical node, Border? dividerRow, StackPanel? wideRow, bool underLocalTagger, bool underMarketplace,
        Dictionary<string, IndexedInputMeta> inputsByName, Dictionary<Border, StackPanel> dividerLabelHosts)
    {
        if (node is Control control)
        {
            if (control == MinimizeToTrayRow && !_showMinimizeToTray) return;
            if (ReferenceEquals(control, SettingsLocalTaggerLimits)) underLocalTagger = true;
            if (ReferenceEquals(control, MarketplaceSettingsRow)) underMarketplace = true;
            if (control is Border border && border.Classes.Contains(SettingsRowFactory.DividerClass))
                dividerRow = border;
            else if (control is StackPanel panel)
            {
                if (dividerRow != null && panel.Classes.Contains(SettingsRowFactory.LabelClass))
                    dividerLabelHosts.TryAdd(dividerRow, panel);
                if (panel.Classes.Contains("settings-wide"))
                    wideRow = panel;
            }
            if (!string.IsNullOrEmpty(control.Name) && IsSettingInput(control))
            {
                bool featureEnabled = (_localTaggerEnabled || !underLocalTagger) && (_marketplaceEnabled || !underMarketplace);
                inputsByName.TryAdd(control.Name, new IndexedInputMeta(category, control, dividerRow, wideRow, featureEnabled));
            }
        }
        foreach (ILogical child in node.GetLogicalChildren())
            CollectModifiedRowInputs(category, child, dividerRow, wideRow, underLocalTagger, underMarketplace, inputsByName, dividerLabelHosts);
    }

    private void InitializeModifiedRows()
    {
        Dictionary<string, IndexedInputMeta> inputsByName = new(StringComparer.Ordinal);
        Dictionary<Border, StackPanel> dividerLabelHosts = new();
        foreach ((string id, Control page) in CategoryPages())
        {
            if (id == "settings.workviews" || page is ShortcutEditor) continue;
            CollectModifiedRowInputs(id, page, null, null, underLocalTagger: false, underMarketplace: false, inputsByName, dividerLabelHosts);
        }

        foreach (DefaultSetting setting in DefaultSettings().Values)
        {
            if (!inputsByName.TryGetValue(setting.Input, out IndexedInputMeta meta)) continue;
            Control? row = meta.DividerRow;
            StackPanel? labelHost = null;
            bool insertAfterFieldLabel = false;
            if (meta.DividerRow != null)
            {
                dividerLabelHosts.TryGetValue(meta.DividerRow, out labelHost);
            }
            else if (meta.WideRow is { } wideRow)
            {
                row = wideRow;
                labelHost = wideRow;
                insertAfterFieldLabel = true;
            }
            if (row == null || labelHost == null) continue;
            var slot = new ModifiedRowSlot
            {
                Setting = setting,
                Input = meta.Input,
                Row = row,
                LabelHost = labelHost,
                InsertAfterFieldLabel = insertAfterFieldLabel,
                Category = meta.Category,
                FeatureEnabled = meta.FeatureEnabled
            };
            _modifiedRows.Add(slot);
        }

        void SubscribeDirectInput(Control input, AvaloniaProperty first, AvaloniaProperty? second = null)
        {
            EventHandler<AvaloniaPropertyChangedEventArgs> handler = (_, change) =>
            {
                if (_isClosed || _suppressModifiedRefresh) return;
                if (change.Property != first && change.Property != second) return;
                RefreshModifiedRows();
            };
            input.PropertyChanged += handler;
            _modifiedInputSubscriptions.Add((input, handler));
        }

        // Some rows contain several settings. The filter and its counter both operate on rows.
        foreach (var group in _modifiedRows.GroupBy(slot => slot.Row))
        {
            _modifiedRowsByContainer.Add(group.Key, group.ToArray());
            if (SettingsConditional.IsConditionalRow(group.Key))
                SubscribeDirectInput(group.Key, SettingsConditional.WhenProperty, SettingsConditional.RevealedProperty);
        }

        foreach (LimitRow row in _catalogLimitRows) SubscribeDirectInput(row.Input, NumericUpDown.ValueProperty, NumericUpDown.TextProperty);
        foreach (ToggleRow row in _catalogToggleRows) SubscribeDirectInput(row.Input, ToggleButton.IsCheckedProperty);
        foreach (BooruListField field in _booruListFields) SubscribeDirectInput(field.Input, NumericUpDown.ValueProperty, NumericUpDown.TextProperty);
        foreach (BoardSuggestionField field in _boardSuggestionFields) SubscribeDirectInput(field.Input, NumericUpDown.ValueProperty, NumericUpDown.TextProperty);

        PropertyChanged += OnModifiedPropertyChanged;
        ShortcutsEditor.DraftEdited += OnModifiedShortcutsEdited;

        _modifiedOnlyToggle = new ToggleButton
        {
            Name = "SettingsModifiedOnlyToggle",
            Classes = { "subtle", "filter-toggle" },
            VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetAutomationId(_modifiedOnlyToggle, "SettingsModifiedOnlyToggle");
        CommandBindings.EnsureIconBeforeText(_modifiedOnlyToggle, "sliders");
        _modifiedOnlyToggle.IsCheckedChanged += OnModifiedOnlyToggleChanged;

        // Keep the search field steady as the count changes or Work views hides the filter.
        _modifiedOnlyWidthReserve = new ToggleButton
        {
            Classes = { "subtle", "filter-toggle" },
            Opacity = 0,
            IsHitTestVisible = false,
            Focusable = false,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetAccessibilityView(_modifiedOnlyWidthReserve, AccessibilityView.Raw);
        CommandBindings.EnsureIconBeforeText(_modifiedOnlyWidthReserve, "sliders");
        Grid filterSlot = new() { Children = { _modifiedOnlyWidthReserve, _modifiedOnlyToggle } };

        SettingsSearchActions.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
        Grid.SetColumn(SettingsSearchHost, 0);
        Grid.SetColumn(filterSlot, 1);
        Grid.SetColumn(SettingsMoreButton, 2);
        SettingsSearchActions.Children.Insert(1, filterSlot);

        _modifiedEmptyState = WorkspaceEmptyState.Create("SettingsModifiedEmpty", Texts.T("settings.modified.empty"));
        AutomationProperties.SetAutomationId(_modifiedEmptyState, "SettingsModifiedEmpty");
        _modifiedEmptyState.IsVisible = false;
        int errorIndex = SettingsContent.Children.IndexOf(SettingsErrorBanner);
        if (errorIndex >= 0) SettingsContent.Children.Insert(errorIndex, _modifiedEmptyState);
        else SettingsContent.Children.Add(_modifiedEmptyState);

        RefreshModifiedRows();
    }

    private IDisposable BeginModifiedRefreshBatch()
    {
        if (_suppressModifiedRefresh) return EmptyModifiedDisposable.Instance;
        _suppressModifiedRefresh = true;
        return new ModifiedRefreshBatchScope(this);
    }

    private void OnModifiedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed || _refreshingLanguageLabels || _suppressModifiedRefresh) return;
        if (e.PropertyName is nameof(NormalizedDestination) or nameof(ShowNormalizedDestinationPreview)
            or nameof(DestinationStatusText) or nameof(HasDestinationStatus)
            or nameof(BusyStatusMessage) or nameof(StatusMessage) or nameof(ErrorMessage)
            or nameof(HasError) or nameof(ErrorDetails) or nameof(CanForgetReadingPosition)
            or nameof(ParallelEffectiveText) or nameof(CanEditDraft) or nameof(CanApplySettings)
            or nameof(CanCommit) or nameof(IsAvailable) or nameof(PostFilterRuleLimitHint)
            or nameof(PostFilterRuleLimitHelp) or nameof(BooruTabSourcePrefixHint)) return;
        if (e.PropertyName == nameof(IsEditable))
        {
            UpdateModifiedResetAvailability();
            return;
        }
        RefreshModifiedRows();
    }

    private void OnModifiedShortcutsEdited(object? sender, EventArgs e)
    {
        if (_isClosed || _suppressModifiedRefresh) return;
        RefreshModifiedRows();
    }

    private void UpdateModifiedResetAvailability()
    {
        bool editable = IsEditable;
        foreach (ModifiedRowSlot slot in _modifiedRows)
            if (slot.ResetButton != null)
                slot.ResetButton.IsEnabled = editable;
    }

    private void RefreshModifiedRows()
    {
        if (_isClosed || _modifiedOnlyToggle == null || _suppressModifiedRefresh) return;
        Config defaults = ResetDefaults.Values;
        int count = 0;
        foreach (ModifiedRowSlot slot in _modifiedRows)
        {
            bool modified = !slot.Setting.IsAtDefault(defaults);
            slot.IsModified = modified;
            if (modified && slot.FeatureEnabled)
                count++;
            if (modified)
            {
                EnsureModifiedBadge(slot);
                slot.Badge!.IsVisible = true;
                if (slot.ResetButton != null) slot.ResetButton.IsEnabled = IsEditable;
            }
            else if (slot.Badge != null)
            {
                slot.Badge.IsVisible = false;
            }
        }
        if (HasModifiedShortcuts())
            count += ShortcutsEditor.Session.CustomCount + (ShortcutsEditor.Draft.SingleKeyShortcuts ? 0 : 1);
        _modifiedCount = count;
        UpdateModifiedTogglePresentation();
        if (_modifiedFilterActive)
            ApplyModifiedFilter();
    }

    private bool HasModifiedShortcuts() =>
        ShortcutsEditor.Session.CustomCount > 0 || !ShortcutsEditor.Draft.SingleKeyShortcuts;

    private void EnsureModifiedBadge(ModifiedRowSlot slot)
    {
        if (slot.Badge != null) return;
        var statusText = new TextBlock
        {
            Name = "SettingModifiedStatus",
            Classes = { "workspace-meta" },
            Text = Texts.T("settings.modified.badge"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var resetButton = new Button
        {
            Name = "SettingModifiedResetButton",
            Classes = { "subtle" },
            Content = Texts.T("settings.modified.reset"),
            IsEnabled = IsEditable,
            VerticalAlignment = VerticalAlignment.Center
        };
        CommandBindings.EnsureIconBeforeText(resetButton, "rotate-ccw");
        ApplyModifiedResetAccessibility(slot, resetButton);
        resetButton.Click += (_, _) =>
        {
            if (_isClosed || !IsEditable) return;
            using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
            slot.Setting.Apply(ResetDefaults.Values);
            ShowDraftResetStatus();
        };
        var badge = new StackPanel
        {
            Name = "SettingModifiedBadge",
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { statusText, resetButton }
        };
        if (slot.InsertAfterFieldLabel)
        {
            int labelIndex = -1;
            for (int index = 0; index < slot.LabelHost.Children.Count; index++)
            {
                if (slot.LabelHost.Children[index] is TextBlock block && block.Classes.Contains("workspace-field-label"))
                {
                    labelIndex = index;
                    break;
                }
            }
            if (labelIndex >= 0) slot.LabelHost.Children.Insert(labelIndex + 1, badge);
            else slot.LabelHost.Children.Add(badge);
        }
        else
        {
            slot.LabelHost.Children.Add(badge);
        }
        slot.Badge = badge;
        slot.BadgeText = statusText;
        slot.ResetButton = resetButton;
    }

    private static void ApplyModifiedResetAccessibility(ModifiedRowSlot slot, Button resetButton)
    {
        string rowLabel = RowLabelOf(slot);
        string resetName = Texts.T("settings.reset.section", rowLabel);
        AutomationProperties.SetAutomationId(resetButton, "SettingModifiedResetButton:" + slot.Setting.Input);
        AutomationProperties.SetName(resetButton, resetName);
        ToolTip.SetTip(resetButton, resetName);
    }

    private static string RowLabelOf(ModifiedRowSlot slot)
    {
        string? name = AutomationProperties.GetName(slot.Input);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        TextBlock? fieldLabel = slot.LabelHost.GetSelfAndLogicalDescendants().OfType<TextBlock>()
            .FirstOrDefault(block => block.Classes.Contains("workspace-field-label") && !string.IsNullOrWhiteSpace(block.Text));
        if (fieldLabel != null) return fieldLabel.Text!;
        return SettingsFieldId.FromInputName(slot.Setting.Input) ?? slot.Setting.Input;
    }

    private static bool MatchesModifiedFilter(Control row, ModifiedRowSlot[] slots) =>
        slots.Any(slot => slot.FeatureEnabled && slot.IsModified)
        && (!SettingsConditional.IsConditionalRow(row)
            || SettingsConditional.IsShown(SettingsConditional.GetWhen(row), SettingsConditional.GetRevealed(row)));

    private void UpdateModifiedTogglePresentation()
    {
        if (_modifiedOnlyToggle == null) return;
        _modifiedOnlyToggle.IsVisible = _selectedCategoryId != "settings.workviews";
        int matches = _selectedCategoryId == "settings.shortcuts"
            ? ShortcutsEditor.Session.CustomCount + (ShortcutsEditor.Draft.SingleKeyShortcuts ? 0 : 1)
            : _modifiedRowsByContainer.Count(pair => pair.Value[0].Category == _selectedCategoryId
                && MatchesModifiedFilter(pair.Key, pair.Value));
        string baseLabel = Texts.T("settings.modified.only");
        string reservedLabel = baseLabel + " (888)";
        if (_modifiedOnlyWidthReserve is { } reserve && !Equals(reserve.Content, reservedLabel))
            reserve.Content = reservedLabel;
        string label = matches > 0
            ? baseLabel + " (" + matches.ToString(CultureInfo.CurrentCulture) + ")"
            : baseLabel;
        if (!Equals(_modifiedOnlyToggle.Content, label))
            _modifiedOnlyToggle.Content = label;
        AutomationProperties.SetName(_modifiedOnlyToggle, label);
        ToolTip.SetTip(_modifiedOnlyToggle, label);
    }

    private void OnModifiedOnlyToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (_isClosed || _modifiedOnlyToggle == null) return;
        bool active = _modifiedOnlyToggle.IsChecked == true;
        if (active == _modifiedFilterActive) return;
        _modifiedFilterActive = active;
        if (active)
        {
            CaptureExpanderStates();
            RefreshModifiedRows();
        }
        else
        {
            ReleaseModifiedFilter();
        }
    }

    private void RefreshModifiedFilterOnCategoryChanged()
    {
        if (_isClosed) return;
        UpdateModifiedTogglePresentation();
        RefreshModifiedFilter();
    }

    private void RefreshModifiedFilter()
    {
        if (_isClosed || !_modifiedFilterActive) return;
        ApplyModifiedFilter();
    }

    private bool IsHiddenByModifiedFilter(Control element) =>
        element.GetSelfAndLogicalAncestors().OfType<Control>().Any(control => _modifiedFilterHidden.ContainsKey(control));

    private void SetModifiedFilterActive(bool active)
    {
        if (_modifiedOnlyToggle == null) return;
        _modifiedOnlyToggle.IsChecked = active;
    }

    private void CaptureExpanderStates()
    {
        _modifiedSavedExpanders.Clear();
        foreach ((string id, Control page) in CategoryPages())
        {
            if (id == "settings.workviews" || page is ShortcutEditor) continue;
            foreach (Expander expander in page.GetSelfAndLogicalDescendants().OfType<Expander>())
                _modifiedSavedExpanders.TryAdd(expander, expander.IsExpanded);
        }
    }

    private void ApplyModifiedFilter()
    {
        if (_isClosed || !_modifiedFilterActive) return;
        bool currentPageHasModified = false;
        bool currentPageIsFiltered = false;

        foreach ((string id, Control page) in CategoryPages())
        {
            if (id == "settings.workviews") continue;
            bool isCurrent = string.Equals(id, _selectedCategoryId, StringComparison.Ordinal);
            if (page is ShortcutEditor)
            {
                bool shortcutsModified = HasModifiedShortcuts();
                if (shortcutsModified) UnhideFromFilter(page);
                else HideForFilter(page);
                if (isCurrent)
                {
                    currentPageIsFiltered = true;
                    currentPageHasModified = shortcutsModified;
                }
                continue;
            }
            if (page is not Panel panel) continue;
            bool any = FilterPanel(panel, isPageRoot: true);
            if (isCurrent)
            {
                currentPageIsFiltered = true;
                currentPageHasModified = any;
            }
        }

        if (_modifiedEmptyState != null)
            _modifiedEmptyState.IsVisible = currentPageIsFiltered && !currentPageHasModified;
    }

    private bool FilterPanel(Panel panel, bool isPageRoot)
    {
        bool anyModified = false;
        List<Control> panelHeaderControls = new();
        List<Control> currentGroupHeader = new();
        bool currentGroupHasModified = false;
        bool inGroupHeaderIntro = false;
        bool seenAnyContent = false;

        void FlushSubgroup()
        {
            if (currentGroupHeader.Count == 0) return;
            foreach (Control header in currentGroupHeader)
            {
                if (currentGroupHasModified) UnhideFromFilter(header);
                else HideForFilter(header);
            }
            currentGroupHeader.Clear();
            currentGroupHasModified = false;
            inGroupHeaderIntro = false;
        }

        foreach (Control child in panel.Children)
        {
            if (ReferenceEquals(child, SettingsLocalTaggerLimits) && !_localTaggerEnabled)
                continue;
            if (ReferenceEquals(child, MarketplaceSettingsRow) && !_marketplaceEnabled)
                continue;
            if (child == MinimizeToTrayRow && !_showMinimizeToTray)
                continue;

            if (child is Grid headerGrid && (headerGrid.Classes.Contains("settings-section-header")
                || headerGrid.Classes.Contains("settings-expander-actions")))
            {
                panelHeaderControls.Add(child);
                continue;
            }

            if (IsSubgroupHeader(child))
            {
                FlushSubgroup();
                currentGroupHeader.Add(child);
                currentGroupHasModified = false;
                inGroupHeaderIntro = true;
                seenAnyContent = true;
                continue;
            }

            if (_modifiedRowsByContainer.TryGetValue(child, out ModifiedRowSlot[]? slots))
            {
                inGroupHeaderIntro = false;
                seenAnyContent = true;
                if (MatchesModifiedFilter(child, slots))
                {
                    UnhideFromFilter(child);
                    anyModified = true;
                    currentGroupHasModified = true;
                }
                else
                {
                    HideForFilter(child);
                }
                continue;
            }

            if (child is Expander expander)
            {
                inGroupHeaderIntro = false;
                seenAnyContent = true;
                bool selfContainedGroup = expander.Content is Panel expPanel
                    && expPanel.Children.Any(item => item is Grid grid && grid.Classes.Contains("settings-expander-actions"));
                if (selfContainedGroup) FlushSubgroup();

                bool expanderHasModified = false;
                if (expander.Content is Panel innerPanel)
                    expanderHasModified = FilterPanel(innerPanel, isPageRoot: false);

                if (expanderHasModified)
                {
                    _modifiedSavedExpanders.TryAdd(expander, expander.IsExpanded);
                    UnhideFromFilter(expander);
                    if (expander.Content is Panel innerContent) UnhideFromFilter(innerContent);
                    expander.IsExpanded = true;
                    anyModified = true;
                    if (!selfContainedGroup) currentGroupHasModified = true;
                }
                else
                {
                    HideForFilter(expander);
                }
                continue;
            }

            if (child is Panel nestedPanel)
            {
                inGroupHeaderIntro = false;
                seenAnyContent = true;
                bool startsWithGroupHeader = nestedPanel.Children.FirstOrDefault() is Grid firstGrid
                    && firstGrid.Classes.Contains("settings-group-header");
                if (startsWithGroupHeader) FlushSubgroup();

                bool nestedHasModified = FilterPanel(nestedPanel, isPageRoot: false);
                if (nestedHasModified)
                {
                    UnhideFromFilter(nestedPanel);
                    anyModified = true;
                    if (!startsWithGroupHeader) currentGroupHasModified = true;
                }
                else
                {
                    HideForFilter(nestedPanel);
                }
                continue;
            }

            if (child is TextBlock)
            {
                if (inGroupHeaderIntro)
                {
                    currentGroupHeader.Add(child);
                }
                else if (!seenAnyContent && !isPageRoot)
                {
                    panelHeaderControls.Add(child);
                }
                else
                {
                    HideForFilter(child);
                }
                continue;
            }

            inGroupHeaderIntro = false;
            HideForFilter(child);
        }

        FlushSubgroup();

        foreach (Control header in panelHeaderControls)
        {
            if (anyModified) UnhideFromFilter(header);
            else HideForFilter(header);
        }

        return anyModified;
    }

    private static bool IsSubgroupHeader(Control control) =>
        control is Grid grid && grid.Classes.Contains("settings-group-header")
        || control is TextBlock block && IsSearchHeading(block);

    private void HideForFilter(Control control)
    {
        if (_modifiedFilterHidden.ContainsKey(control)) return;
        if (control.SetValue(Visual.IsVisibleProperty, false, BindingPriority.Animation) is { } handle)
            _modifiedFilterHidden[control] = handle;
    }

    private void UnhideFromFilter(Control control)
    {
        if (!_modifiedFilterHidden.Remove(control, out IDisposable? handle)) return;
        handle.Dispose();
        if (SettingsConditional.IsConditionalRow(control))
        {
            bool expected = SettingsConditional.IsShown(SettingsConditional.GetWhen(control), SettingsConditional.GetRevealed(control));
            if (control.IsVisible != expected) control.IsVisible = expected;
        }
    }

    private void ReleaseModifiedFilter()
    {
        foreach ((Control control, IDisposable handle) in _modifiedFilterHidden.ToArray())
        {
            _modifiedFilterHidden.Remove(control);
            handle.Dispose();
            if (SettingsConditional.IsConditionalRow(control))
            {
                bool expected = SettingsConditional.IsShown(SettingsConditional.GetWhen(control), SettingsConditional.GetRevealed(control));
                if (control.IsVisible != expected) control.IsVisible = expected;
            }
        }
        foreach ((Expander expander, bool wasExpanded) in _modifiedSavedExpanders.ToArray())
        {
            if (expander.IsExpanded != wasExpanded)
                expander.IsExpanded = wasExpanded;
        }
        _modifiedSavedExpanders.Clear();
        if (_modifiedEmptyState != null)
            _modifiedEmptyState.IsVisible = false;
    }

    private void RefreshModifiedRowsLanguage()
    {
        if (_isClosed) return;
        string badgeLabel = Texts.T("settings.modified.badge");
        string resetLabel = Texts.T("settings.modified.reset");
        foreach (ModifiedRowSlot slot in _modifiedRows)
        {
            if (slot.BadgeText != null) slot.BadgeText.Text = badgeLabel;
            if (slot.ResetButton != null)
            {
                slot.ResetButton.Content = resetLabel;
                ApplyModifiedResetAccessibility(slot, slot.ResetButton);
            }
        }
        _modifiedEmptyState?.Show(Texts.T("settings.modified.empty"));
        UpdateModifiedTogglePresentation();
    }

    private void EndModifiedRowsLifetime()
    {
        PropertyChanged -= OnModifiedPropertyChanged;
        ShortcutsEditor.DraftEdited -= OnModifiedShortcutsEdited;
        foreach ((Control control, EventHandler<AvaloniaPropertyChangedEventArgs> handler) in _modifiedInputSubscriptions)
            control.PropertyChanged -= handler;
        _modifiedInputSubscriptions.Clear();
        if (_modifiedOnlyToggle != null)
            _modifiedOnlyToggle.IsCheckedChanged -= OnModifiedOnlyToggleChanged;
        _modifiedFilterActive = false;
        ReleaseModifiedFilter();
    }
}
