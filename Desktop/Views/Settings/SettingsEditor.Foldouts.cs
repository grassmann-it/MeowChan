using System;
using System.Collections.Generic;
using System.Linq;

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private sealed record SettingsTopic(string Id, string Category);
    private readonly Dictionary<Expander, SettingsTopic> _settingsTopics = new();
    private readonly HashSet<string> _enteredSettingsSections = new(StringComparer.Ordinal);

    private void InitializeSettingsTopics()
    {
        foreach ((string category, Control page) in CategoryPages(includeUnavailable: true))
            RegisterSettingsTopics(category, page);
    }

    private void RegisterSettingsTopics(string category, Control page)
    {
        foreach (Expander group in page.GetLogicalDescendants().OfType<Expander>())
        {
            if (group.Tag is not string id || !id.StartsWith("settings.topic.", StringComparison.Ordinal)
                || !_settingsTopics.TryAdd(group, new(id, category))) continue;
            group.AddHandler(KeyDownEvent, OnTopicKeyDown, RoutingStrategies.Tunnel);
            group.Collapsed += OnTopicCollapsed;
            _searchGroups.SetBase(group, group.IsExpanded);
        }
    }

    private void EndSettingsTopics()
    {
        foreach (Expander group in _settingsTopics.Keys)
        {
            group.RemoveHandler(KeyDownEvent, OnTopicKeyDown);
            group.Collapsed -= OnTopicCollapsed;
        }
        _settingsTopics.Clear();
    }

    private static string TopicTitle(SettingsTopic topic) => Texts.T(topic.Id);

    private void EnterSection(string category)
    {
        SelectCategory(category);
        if (!_enteredSettingsSections.Add(category)) return;
        Expander? wrapper = category switch
        {
            "settings.reading-media" => SettingsReadingMediaGroup,
            "settings.worker-budgets" => SettingsLimitsGroup,
            "settings.behavior" => SettingsBehaviorGroup,
            _ => null
        };
        if (wrapper?.Content is Control) _searchGroups.SetBase(wrapper, true);
    }

    private void OpenSettingsPath(Control target)
    {
        foreach (Expander group in target.GetSelfAndLogicalAncestors().OfType<Expander>().Reverse())
            _searchGroups.SetBase(group, true);
    }

    private static ToggleButton? TopicHeader(Expander group) =>
        group.GetVisualDescendants().OfType<ToggleButton>()
            .FirstOrDefault(button => button.TemplatedParent == group && button.Name == "ExpanderHeader");

    private void OnTopicKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Expander group || e.KeyModifiers != KeyModifiers.None
            || e.Key is not (Key.Left or Key.Right) || TopicHeader(group)?.IsKeyboardFocusWithin != true) return;
        group.SetCurrentValue(Expander.IsExpandedProperty, e.Key == Key.Right);
        e.Handled = true;
    }

    private void OnTopicCollapsed(object? sender, RoutedEventArgs e)
    {
        if (sender is Expander group && ReferenceEquals(e.Source, group) && group.IsKeyboardFocusWithin)
            TopicHeader(group)?.Focus();
    }
}
