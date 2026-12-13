using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private sealed record SettingsTopic(string Id, string Category, TextBlock Summary);
    private readonly Dictionary<Expander, SettingsTopic> _settingsTopics = new();
    private readonly HashSet<string> _enteredSettingsSections = new(StringComparer.Ordinal);

    public bool MarketplaceSettingsAvailable => _marketplaceEnabled;
    public string MotionTopicLabel => Texts.T("settings.topic.motion");
    public string MascotIndividualLabel => Texts.T("settings.topic.individual");
    public string MascotTrayLabel => Texts.T("settings.topic.tray");
    public string MascotLicenseShortHint => Texts.T("settings.topic.license");
    public string MascotPicturesShortHint => Texts.T("settings.topic.pictures");

    private void InitializeSettingsTopics()
    {
        foreach ((string category, Control page) in CategoryPages(includeUnavailable: true))
            RegisterSettingsTopics(category, page);
        ConfigureMascotHelp();
        RefreshTopicSummaries();
        PropertyChanged += OnTopicDraftChanged;
    }

    private void RegisterSettingsTopics(string category, Control page)
    {
        foreach (Expander group in page.GetLogicalDescendants().OfType<Expander>())
        {
            if (group.Tag is not string id || !id.StartsWith("settings.topic.", StringComparison.Ordinal)
                || _settingsTopics.ContainsKey(group)) continue;
            var summary = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var registration = new SettingsTopic(id, category, summary);
            _settingsTopics.Add(group, registration);
            if (group.Header == null && !group.IsSet(HeaderedContentControl.HeaderProperty)) group.Header = Texts.T(id);
            group.HeaderTemplate = new FuncDataTemplate<string>((title, _) =>
            {
                var label = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
                var value = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                value.Bind(TextBlock.TextProperty, summary.GetObservable(TextBlock.TextProperty));
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340"), RowDefinitions = new RowDefinitions("Auto,Auto"),
                    Children = { label, value } };
                header.SizeChanged += (_, e) =>
                {
                    bool inline = e.NewSize.Width >= SettingsRowFactory.Layout.InlineFrom - 24;
                    header.ColumnDefinitions[1].Width = new GridLength(inline ? 340 : 0);
                    header.ColumnSpacing = inline ? 24 : 0;
                    header.RowSpacing = inline ? 0 : 4;
                    Grid.SetColumn(value, inline ? 1 : 0);
                    Grid.SetRow(value, inline ? 0 : 1);
                };
                return header;
            });
            group.AddHandler(KeyDownEvent, OnTopicKeyDown, RoutingStrategies.Tunnel);
            group.Collapsed += OnTopicCollapsed;
            _searchGroups.SetBase(group, group.IsExpanded);
        }
    }

    private void EndSettingsTopics()
    {
        PropertyChanged -= OnTopicDraftChanged;
        foreach (Expander group in _settingsTopics.Keys)
        {
            group.RemoveHandler(KeyDownEvent, OnTopicKeyDown);
            group.Collapsed -= OnTopicCollapsed;
        }
        _settingsTopics.Clear();
    }

    private static string TopicTitle(Expander group, SettingsTopic topic) => group.Header as string ?? Texts.T(topic.Id);

    private void OnTopicDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SelectedWorkspaceMode) or nameof(SelectedLanguage) or nameof(SelectedTheme)
            or nameof(SelectedMascotMode) or nameof(SelectedWindowMaterial)) RefreshTopicSummaries();
    }

    private void RefreshTopicLanguage()
    {
        Raise([nameof(MotionTopicLabel), nameof(MascotIndividualLabel), nameof(MascotTrayLabel),
            nameof(MascotLicenseShortHint), nameof(MascotPicturesShortHint)]);
        foreach ((Expander group, SettingsTopic topic) in _settingsTopics)
            if (Texts.T(topic.Id) is { } title && title != topic.Id)
                group.Header = title;
        RefreshTopicSummaries();
    }

    private void RefreshTopicSummaries()
    {
        foreach ((Expander group, SettingsTopic topic) in _settingsTopics)
        {
            string? lead = topic.Id switch
            {
                "settings.topic.general" => string.Join(" / ", new[] { SelectedWorkspaceMode?.Label, SelectedLanguage?.Code?.ToUpperInvariant() }.OfType<string>()),
                "settings.topic.appearance" => SelectedTheme?.Label,
                "settings.topic.mascot" => SelectedMascotMode?.Label,
                "settings.topic.windowMaterial" => SelectedWindowMaterial?.Content as string,
                "settings.topic.footer" when _footerEditor != null => Texts.T("settings.topic.visible", _footerEditor.ShownNumbering.Count),
                _ => null
            };
            bool error = group.GetLogicalDescendants().OfType<TextBlock>()
                .Any(block => block.Classes.Contains("workspace-error") && block.IsVisible && !string.IsNullOrEmpty(block.Text));
            int changes = lead == null && !error ? _modifiedRows.Count(row => row.IsModified
                && row.Category == topic.Category && group.IsLogicalAncestorOf(row.Row)) : 0;
            string summary = error ? Texts.T("status.error") : lead ?? (changes > 0
                ? Texts.T("workview.collapsedChanged", changes) : Texts.T("theme.colors.state.default"));
            topic.Summary.Text = summary;
            AutomationProperties.SetName(group, TopicTitle(group, topic));
            AutomationProperties.SetHelpText(group, summary);
        }
    }

    private void ConfigureMascotHelp()
    {
        AddHelp(MascotModeFieldLabel, () => [MascotModeHint, MascotExeHint]);
        AddHelp(MascotLicenseFieldLabel, () => [MascotLicenseHint]);
        AddHelp(MascotPicturesFieldLabel, () => [MascotPicturesHint]);

        static void AddHelp(TextBlock label, Func<IReadOnlyList<string>> details)
        {
            if (label.Parent is not StackPanel parent) return;
            int index = parent.Children.IndexOf(label);
            parent.Children.RemoveAt(index);
            var help = new HelpButton { Source = () => new HelpContent(label.Text ?? string.Empty, details(), []) };
            parent.Children.Insert(index, new LabelHelpPanel { Spacing = 8, Children = { label, help } });
        }
    }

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
