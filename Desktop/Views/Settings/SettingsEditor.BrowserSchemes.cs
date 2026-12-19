using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private const string SchemeKey = "settings.browserLinks.";
    private readonly List<SchemeRow> _schemeRows = [];
    private bool _loadingSchemes;

    private sealed class SchemeRow
    {
        internal readonly TextBox Name = new() { CornerRadius = new(0) };
        internal readonly ComboBoxItem Open = new(), Add = new();
        internal readonly ComboBox Action = new() { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new(0) };
        internal readonly Button Remove = new() { CornerRadius = new(0) };
        internal readonly TextBlock Error = new() { Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, MinHeight = 20 };
        internal readonly StackPanel Panel = new();
        internal BrowserLinkScheme Value => new(Name.Text ?? "", Action.SelectedIndex == 1 ? "add" : "open");

        internal SchemeRow(BrowserLinkScheme scheme)
        {
            Name.Text = scheme.Name;
            Action.Items.Add(Open);
            Action.Items.Add(Add);
            Action.SelectedIndex = scheme.Action == "add" ? 1 : 0;
            Grid.SetColumn(Action, 1);
            Grid.SetColumn(Remove, 2);
            Panel.Children.Add(new Grid
            {
                ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8, Children = { Name, Action, Remove }
            });
            Panel.Children.Add(Error);
            AutomationProperties.SetLiveSetting(Error, AutomationLiveSetting.Polite);
            UpdateLabels();
        }

        internal void UpdateLabels()
        {
            Name.PlaceholderText = Texts.T(SchemeKey + "name");
            AutomationProperties.SetName(Name, Name.PlaceholderText);
            AutomationProperties.SetName(Action, Texts.T(SchemeKey + "action"));
            Open.Content = Texts.T("reader.link.open");
            Add.Content = Texts.T("action.add");
            Remove.Content = Texts.T(SchemeKey + "remove");
        }
    }

    private bool BrowserSchemesChanged => MeowChanInput.IsChecked != _config.EnableMeowChan ||
        MeowOpenInput.IsChecked != _config.EnableMeowOpen || MeowAddInput.IsChecked != _config.EnableMeowAdd ||
        NumberDraftChanged(CustomSchemeCountInput, CustomSchemeCountInput.Value, _config.CustomSchemeCount) ||
        NumberDraftChanged(CustomSchemeLengthInput, CustomSchemeLengthInput.Value, _config.CustomSchemeLength) ||
        !_schemeRows.Select(row => row.Value).SequenceEqual(_config.CustomBrowserSchemes);

    private void LoadBrowserSchemes(Config config)
    {
        _loadingSchemes = true;
        MeowChanInput.IsChecked = config.EnableMeowChan;
        MeowOpenInput.IsChecked = config.EnableMeowOpen;
        MeowAddInput.IsChecked = config.EnableMeowAdd;
        CustomSchemeCountInput.Minimum = Config.CustomSchemeCountMinimum;
        CustomSchemeCountInput.Maximum = Config.CustomSchemeCountMaximum;
        CustomSchemeLengthInput.Minimum = Config.CustomSchemeLengthMinimum;
        CustomSchemeLengthInput.Maximum = Config.CustomSchemeLengthMaximum;
        ResetNumber(CustomSchemeCountInput, config.CustomSchemeCount);
        ResetNumber(CustomSchemeLengthInput, config.CustomSchemeLength);
        BrowserSchemeRows.Children.Clear();
        _schemeRows.Clear();
        foreach (var item in config.CustomBrowserSchemes) AddSchemeRow(item);
        BrowserSchemeEditor.IsVisible = !OperatingSystem.IsMacOS();
        BrowserSchemeMacHint.IsVisible = OperatingSystem.IsMacOS();
        _loadingSchemes = false;
        UpdateBrowserSchemeLabels();
    }

    private void ApplyBrowserSchemes(Config candidate)
    {
        candidate.EnableMeowChan = MeowChanInput.IsChecked == true;
        candidate.EnableMeowOpen = MeowOpenInput.IsChecked == true;
        candidate.EnableMeowAdd = MeowAddInput.IsChecked == true;
        candidate.CustomSchemeCount = (int)(CustomSchemeCountInput.Value ?? Config.CustomSchemeCountDefault);
        candidate.CustomSchemeLength = (int)(CustomSchemeLengthInput.Value ?? Config.CustomSchemeLengthDefault);
        candidate.CustomBrowserSchemes = _schemeRows.Select(row => row.Value)
            .Select(item => item with { Name = item.Name.ToLowerInvariant() }).ToArray();
    }

    private void UpdateBrowserSchemeLabels()
    {
        BrowserSchemeMacHint.Text = Texts.T(SchemeKey + "mac");
        CustomSchemeCountFieldLabel.Text = Texts.T(SchemeKey + "count");
        CustomSchemeLengthFieldLabel.Text = Texts.T(SchemeKey + "maxLength");
        CustomSchemeCountHint.Text = DefaultAndRange(Config.CustomSchemeCountDefault, Config.CustomSchemeCountMinimum, Config.CustomSchemeCountMaximum);
        CustomSchemeLengthHint.Text = DefaultAndRange(Config.CustomSchemeLengthDefault, Config.CustomSchemeLengthMinimum, Config.CustomSchemeLengthMaximum);
        AddBrowserScheme.Content = Texts.T(SchemeKey + "create");
        foreach (var row in _schemeRows) row.UpdateLabels();
        UpdateBrowserSchemeDraft();
    }

    private void OnAddBrowserScheme(object? sender, RoutedEventArgs args)
    {
        if (!AddBrowserScheme.IsEnabled || OperatingSystem.IsMacOS()) return;
        var row = AddSchemeRow(new("", "open"));
        BrowserSchemeEdited();
        row.Name.Focus();
    }

    private SchemeRow AddSchemeRow(BrowserLinkScheme scheme)
    {
        SchemeRow row = new(scheme);
        _schemeRows.Add(row);
        BrowserSchemeRows.Children.Add(row.Panel);
        row.Name.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) BrowserSchemeEdited();
        };
        row.Action.SelectionChanged += (_, _) => BrowserSchemeEdited();
        row.Remove.Click += (_, _) =>
        {
            int index = _schemeRows.IndexOf(row);
            _schemeRows.Remove(row);
            BrowserSchemeRows.Children.Remove(row.Panel);
            BrowserSchemeEdited();
            if (_schemeRows.Count > 0) _schemeRows[Math.Min(index, _schemeRows.Count - 1)].Name.Focus();
            else AddBrowserScheme.Focus();
        };
        return row;
    }

    private void OnBrowserSchemeChanged(object? sender, RoutedEventArgs args) => BrowserSchemeEdited();

    private void BrowserSchemeEdited()
    {
        if (_loadingSchemes || !_draftReady || _isClosed) return;
        _draftRevision++;
        RetireSavedStatus();
        _destinationWait?.Cancel();
        UpdateBrowserSchemeDraft();
        NotifyDraftStatusChanged();
    }

    private Control? UpdateBrowserSchemeDraft()
    {
        decimal count = CustomSchemeCountInput.Value ?? 0;
        int length = (int)Math.Clamp(CustomSchemeLengthInput.Value ?? 0, 0, Config.CustomSchemeLengthMaximum);
        AddBrowserScheme.IsEnabled = _schemeRows.Count < count;
        BrowserSchemeLimit.Text = AddBrowserScheme.IsEnabled
            ? $"{Texts.Number(_schemeRows.Count)} / {Texts.Number(count)}" : Texts.T(SchemeKey + "limit", count);
        string? first = MeowChanInput.IsChecked == true ? UrlCommandParser.LegacyScheme :
            MeowOpenInput.IsChecked == true ? UrlCommandParser.OpenScheme :
            MeowAddInput.IsChecked == true ? UrlCommandParser.AddScheme : null;
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        Control? invalid = null;
        for (int i = 0; i < _schemeRows.Count; i++)
        {
            SchemeRow row = _schemeRows[i];
            string name = row.Value.Name;
            string? problem = i >= count ? "limit" : BrowserLinkNames.Error(name, length);
            if (problem == null && !names.Add(name)) problem = "duplicate";
            row.Error.Text = problem switch
            {
                null => "",
                "limit" => Texts.T(SchemeKey + "limit", count),
                "length" => Texts.T(SchemeKey + "length", length),
                _ => Texts.T(SchemeKey + problem)
            };
            AutomationProperties.SetHelpText(row.Name, row.Error.Text);
            if (problem != null) invalid ??= row.Name;
            else if (!OperatingSystem.IsMacOS()) first ??= name.ToLowerInvariant();
        }
        BrowserSchemeExample.Text = first == null ? Texts.T(SchemeKey + "none") : first + "://example.org/b/";
        RaiseBrowserLinkRegistration();
        return invalid;
    }
}
