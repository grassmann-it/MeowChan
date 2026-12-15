using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class SettingsEditor
{
    private readonly List<Expander> _settingsDisclosures = new();
    private readonly List<GroupSlot> _topicDrafts = new();
    private readonly HashSet<string> _enteredSettingsSections = new(StringComparer.Ordinal);

    public bool MarketplaceSettingsAvailable => _marketplaceEnabled;
    public string BackgroundTopicLabel => Texts.T("settings.topic.background");
    public string BoardsTopicLabel => Texts.T("settings.topic.boards");
    public string BooruTopicLabel => Texts.T("settings.topic.booru");
    public string BooruToolsTopicLabel => Texts.T("settings.topic.booruTools");
    public string DanbooruTopicLabel => Texts.T("settings.topic.danbooru");
    public string DestinationTopicLabel => Texts.T("settings.topic.destination");
    public string GalleryTopicLabel => Texts.T("settings.topic.gallery");
    public string GeneralTopicLabel => Texts.T("settings.topic.general");
    public string HeaderTopicLabel => Texts.T("settings.topic.header");
    public string HistoryTopicLabel => Texts.T("settings.topic.history");
    public string RetryTopicLabel => Texts.T("settings.topic.retry");
    public string SessionTopicLabel => Texts.T("settings.topic.session");
    public string ToastsTopicLabel => Texts.T("settings.topic.toasts");
    public string TypographyTopicLabel => Texts.T("settings.topic.typography");
    public string VideoTopicLabel => Texts.T("settings.topic.video");
    public string VideoPlaybackTopicLabel => Texts.T("settings.topic.videoPlayback");
    public string WindowOptionsTopicLabel => Texts.T("settings.topic.windowOptions");
    public string MotionTopicLabel => Texts.T("settings.topic.motion");
    public string ShowMoreSettingsLabel => Texts.T("settings.disclosure.more");
    public string ShowLessSettingsLabel => Texts.T("settings.disclosure.less");
    public string MascotModeShortHint => Texts.T("settings.topic.mascotMode");
    public string MascotIndividualLabel => Texts.T("settings.topic.individual");
    public string MascotTrayLabel => Texts.T("settings.topic.tray");
    public string MascotLicenseShortHint => Texts.T("settings.topic.license");
    public string MascotPicturesShortHint => Texts.T("settings.topic.pictures");

    internal static IEnumerable<ILogical> SettingsChildren(ILogical node) =>
        node is Expander { Content: Control body } ? [body] : node.GetLogicalChildren();

    internal static IEnumerable<Control> SettingsControls(Control root)
    {
        foreach (Control child in SettingsChildren(root).OfType<Control>())
        {
            yield return child;
            foreach (Control descendant in SettingsControls(child)) yield return descendant;
        }
    }

    internal IEnumerable<Control> SettingsFormControls() =>
        CategoryPages(includeUnavailable: true).SelectMany(page => SettingsControls(page.Page));

    private void InitializeSettingsTopics()
    {
        foreach (Expander group in SettingsFormControls().OfType<Expander>()
            .Union((_groupSlots ?? []).Select(slot => slot.Expander))
            .Where(group => group.Classes.Contains("settings-disclosure")))
        {
            _settingsDisclosures.Add(group);
            group.AddHandler(KeyDownEvent, OnTopicKeyDown, RoutingStrategies.Tunnel);
            group.Collapsed += OnTopicCollapsed;
            if (group.Tag is string id && group != SettingsDownloadsPerformanceGroup && group != SettingsBackgroundPolicyGroup
                && CreateSlot(group, id) is { } draft)
                _topicDrafts.Add(draft);
        }
        ConfigureSettingsHelp();
        ResetTopicBaselines();
    }

    private void EndSettingsTopics()
    {
        foreach (Expander group in _settingsDisclosures)
        {
            group.RemoveHandler(KeyDownEvent, OnTopicKeyDown);
            group.Collapsed -= OnTopicCollapsed;
        }
        _settingsDisclosures.Clear();
        _topicDrafts.Clear();
    }

    private void RefreshTopicLanguage() =>
        Raise([
            nameof(BackgroundTopicLabel),
            nameof(BoardsTopicLabel),
            nameof(BooruTopicLabel),
            nameof(BooruToolsTopicLabel),
            nameof(DanbooruTopicLabel),
            nameof(DestinationTopicLabel),
            nameof(GalleryTopicLabel),
            nameof(GeneralTopicLabel),
            nameof(HeaderTopicLabel),
            nameof(HistoryTopicLabel),
            nameof(RetryTopicLabel),
            nameof(SessionTopicLabel),
            nameof(ToastsTopicLabel),
            nameof(TypographyTopicLabel),
            nameof(VideoTopicLabel),
            nameof(VideoPlaybackTopicLabel),
            nameof(WindowOptionsTopicLabel),
            nameof(MotionTopicLabel),
            nameof(ShowMoreSettingsLabel),
            nameof(ShowLessSettingsLabel),
            nameof(MascotModeShortHint),
            nameof(MascotIndividualLabel),
            nameof(MascotTrayLabel),
            nameof(MascotLicenseShortHint),
            nameof(MascotPicturesShortHint),
        ]);

    private void ResetTopicBaselines()
    {
        foreach (GroupSlot slot in _topicDrafts)
        {
            slot.Baseline = slot.Inputs.Select(ValueOf).ToArray();
            slot.LastChanged = 0;
            slot.HadError = HasGroupError(slot);
        }
    }

    private void SweepTopicDrafts()
    {
        foreach (GroupSlot slot in _topicDrafts)
        {
            int changed = ChangedCount(slot);
            bool error = HasGroupError(slot);
            if (SettingsGroupRules.ShouldOpen(slot.LastChanged, changed, slot.HadError, error))
                OpenSettingsPath(slot.Expander);
            slot.LastChanged = changed;
            slot.HadError = error;
        }
    }

    private void ConfigureSettingsHelp()
    {
        AddHelp(DownloadPathFieldLabel, () => [DestinationScopeHint, DestinationPolicyHint]);
        AddHelp(MascotModeFieldLabel, () => [MascotModeHint, MascotExeHint]);
        AddHelp(MascotLicenseFieldLabel, () => [MascotLicenseHint]);
        AddHelp(MascotPicturesFieldLabel, () => [MascotPicturesHint]);

        foreach (Expander group in _settingsDisclosures)
        {
            if (group.Content is not Panel body || body.Children.FirstOrDefault() is not Grid intro
                || !intro.Classes.Contains("settings-expander-actions")) continue;
            if (intro.Children.OfType<TextBlock>().FirstOrDefault(block => block.Classes.Contains("workspace-help")) is not { } text)
                continue;
            text.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
            text.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            AddHelp(text, () => [text.Text ?? string.Empty], () => group.Header as string ?? string.Empty);
        }

        static void AddHelp(TextBlock label, Func<IReadOnlyList<string>> details, Func<string>? title = null)
        {
            Control labelPart = label.Parent is DockPanel marker ? marker : label;
            if (labelPart.Parent is not Panel parent) return;
            int index = parent.Children.IndexOf(labelPart);
            using var context = labelPart.SetValue(DataContextProperty, labelPart.DataContext, Avalonia.Data.BindingPriority.Style);
            parent.Children.RemoveAt(index);
            var help = new HelpButton { Source = () => new HelpContent(title?.Invoke() ?? label.Text ?? string.Empty, details(), []) };
            parent.Children.Insert(index, new LabelHelpPanel { Spacing = 8, Children = { labelPart, help } });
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
