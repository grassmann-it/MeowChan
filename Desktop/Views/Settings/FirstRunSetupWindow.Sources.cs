using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal partial class FirstRunSetupWindow
{
    private readonly List<(BundledSourceInfo Source, CheckBox Toggle)> _sourceToggles = new();
    private Func<Window, Task>? _openContentSettings;
    private bool _sourcesSkipped;
    private bool _contentSettingsAvailable = true;
    private bool _openingContentSettings;

    internal bool HasSourceStep => _sourceToggles is { Count: > 0 };
    internal bool SourcesSkipped => _sourcesSkipped;

    private void InitializeSourceStep(IReadOnlyList<BundledSourceInfo>? bundledSources, Func<Window, Task>? openContentSettings)
    {
        _openContentSettings = openContentSettings;
        _sourceToggles.Clear();
        SetupChanSourcesList.Children.Clear();
        SetupChanSourcesList.RowDefinitions.Clear();
        SetupBooruSourcesList.Children.Clear();
        SetupBooruSourcesList.RowDefinitions.Clear();
        if (bundledSources is not { Count: > 0 })
        {
            SetupSourcesSection.IsVisible = false;
            return;
        }
        foreach (BundledSourceInfo source in bundledSources)
        {
            CheckBox toggle = new()
            {
                IsChecked = source.IsEnabledNow,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = source
            };
            toggle.IsCheckedChanged += OnSourceToggleChanged;
            AutomationProperties.SetAutomationId(toggle, "SetupSourceToggle:" + source.SourceId);
            _sourceToggles.Add((source, toggle));
            Grid list = source.Kind == BundledSourceKind.Booru ? SetupBooruSourcesList : SetupChanSourcesList;
            int index = list.Children.Count;
            int columns = list.ColumnDefinitions.Count;
            if (index % columns == 0) list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(toggle, index / columns);
            Grid.SetColumn(toggle, index % columns);
            list.Children.Add(toggle);
        }
        CommandBindings.ShowIconBeforeText(SetupSourcesAllButton, "check-square", wrapLabel: true);
        CommandBindings.ShowIconBeforeText(SetupSourcesSettingsLink, "settings", wrapLabel: true);
        bool hasChanSources = SetupChanSourcesList.Children.Count > 0;
        bool hasBooruSources = SetupBooruSourcesList.Children.Count > 0;
        SetupChanSourcesGroup.IsVisible = hasChanSources;
        SetupBooruSourcesGroup.IsVisible = hasBooruSources;
        const double TwoColumnContentWidth = 600;
        bool hasBothGroups = hasChanSources && hasBooruSources;
        SetupSourcesGroups.Columns = hasBothGroups ? 2 : 1;
        SetupSourcesGroups.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) SetupSourcesGroups.Columns = hasBothGroups && e.NewSize.Width >= TwoColumnContentWidth ? 2 : 1;
        };
        SetupSourcesSection.IsVisible = true;
        SetupSourcesSettingsLink.IsVisible = _openContentSettings != null;
        SetupGelbooruAccountHint.IsVisible = bundledSources.Any(source =>
            source.Kind == BundledSourceKind.Booru && source.RequiresAccount && source.SourceId == "gelbooru");
        RefreshSourcesAllButtonState();
    }

    private void RefreshSourceStepLabels()
    {
        if (!HasSourceStep) return;
        SetupSourcesHeading.Text = Texts.T("setup.sources.heading");
        SetActionLabel(SetupSourcesAllButton, "setup.sources.enableRegular");
        string sourceActionIcon = _sourcesSkipped ? "list" : "skip-forward";
        if (IconButtons.KeyOf(SetupSourcesSkipButton) != sourceActionIcon)
            CommandBindings.ShowIconBeforeText(SetupSourcesSkipButton, sourceActionIcon, wrapLabel: true);
        SetActionLabel(SetupSourcesSkipButton, _sourcesSkipped ? "setup.sources.customize" : "setup.sources.skip");
        SetupSourcesContentWarning.Text = Texts.T("setup.sources.explicitWarning");
        SetupGelbooruAccountHint.Text = Texts.T("setup.sources.gelbooruAccount");
        SetActionLabel(SetupSourcesSettingsLink, "setup.sources.openContentSettings");
        SetupChanSourcesLabel.Text = Texts.T("setup.sources.chanGroup");
        SetupBooruSourcesLabel.Text = Texts.T("setup.sources.booruGroup");
        SetupSourcesLaterHint.Text = Texts.T("setup.sources.laterHint");
        SetupSourcesGroups.IsVisible = !_sourcesSkipped;
        SetupSourcesAllButton.IsVisible = !_sourcesSkipped;
        RefreshSourcesAllButtonState();
        AutomationProperties.SetName(SetupSourcesHeading, SetupSourcesHeading.Text);
        foreach ((BundledSourceInfo source, CheckBox toggle) in _sourceToggles)
        {
            string label = source.RequiresAccount ? Texts.T("booru.accounts.required", source.DisplayName) : source.DisplayName;
            var text = new TextBlock { Text = label, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            string note = source.IsExperimental ? " · " + Texts.T("sources.maturity.experimental") : string.Empty;
            if (source.IsExperimental)
            {
                var maturity = new Run(note);
                maturity[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");
                text.Inlines = new InlineCollection { new Run(label), maturity };
            }
            toggle.Content = text;
            ToolTip.SetTip(toggle, label + note);
            AutomationProperties.SetName(toggle, label + note);
            AutomationProperties.SetHelpText(toggle, Texts.T("setup.sources.toggleHint", source.DisplayName));
        }
    }

    private IReadOnlyList<FirstRunSourceChoice>? CaptureSourceChoices()
    {
        if (!HasSourceStep || _sourcesSkipped) return null;
        return _sourceToggles
            .Where(item => item.Source.IsEnabledNow != (item.Toggle.IsChecked == true))
            .Select(item => new FirstRunSourceChoice(item.Source.PluginId, item.Source.SourceId, item.Toggle.IsChecked == true))
            .ToArray();
    }

    private void OnSourceToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (!_closed) RefreshSourcesAllButtonState();
    }

    private void RefreshSourcesAllButtonState() =>
        SetupSourcesAllButton.IsEnabled = _sourceToggles.Any(item => item.Source.CanEnableInBulk && item.Toggle.IsChecked != true);

    private void OnSetupSourcesAllClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        _sourcesSkipped = false;
        bool hadFocus = SetupSourcesAllButton.IsFocused;
        foreach ((BundledSourceInfo source, CheckBox toggle) in _sourceToggles)
            if (source.CanEnableInBulk) toggle.IsChecked = true;
        RefreshSourceStepLabels();
        // Move focus when the bulk action disables itself.
        if (hadFocus && !SetupSourcesAllButton.IsEnabled)
        {
            Control? next = SetupSourcesSkipButton.IsEffectivelyVisible && SetupSourcesSkipButton.IsEffectivelyEnabled
                ? SetupSourcesSkipButton
                : _sourceToggles.Select(item => (Control)item.Toggle)
                    .FirstOrDefault(toggle => toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled);
            next?.Focus(NavigationMethod.Tab);
        }
    }

    private void OnSetupSourcesSkipClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        _sourcesSkipped = !_sourcesSkipped;
        if (_sourcesSkipped)
            foreach ((BundledSourceInfo source, CheckBox toggle) in _sourceToggles) toggle.IsChecked = source.IsEnabledNow;
        RefreshSourceStepLabels();
    }

    private void OnSetupSourcesSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed || !SetupSourcesSettingsLink.IsEnabled || _openContentSettings is not { } open) return;
        _hasAction = true;
        _openingContentSettings = true;
        SetContentSettingsAvailable(_contentSettingsAvailable);
        OpenActions.Start(async () =>
        {
            try { if (!_closed) await open(this); }
            finally
            {
                _openingContentSettings = false;
                SetContentSettingsAvailable(_contentSettingsAvailable);
            }
        }, "setup.sources.settings");
    }

    internal void SetContentSettingsAvailable(bool available)
    {
        if (_closed) return;
        _contentSettingsAvailable = available;
        SetupSourcesSettingsLink.IsEnabled = available && !_openingContentSettings;
    }
}
