using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop.Distribution;

internal static class MarketplaceSettingsWindow
{
    internal static async Task ShowAsync(Window owner, MarketplaceSession session, Func<bool> canShow)
    {
        MarketplaceSettings settings;
        try { settings = await session.ReadSettingsAsync(CancellationToken.None); }
        catch (Exception error) when (MarketplaceStore.IsDataError(error))
        {
            if (canShow())
                await DialogPrompt.BuildNotice(Texts.T("marketplace.settings"), Texts.T("marketplace.catalogError"), Texts.T("action.close"))
                    .ShowDialog(owner);
            return;
        }
        if (!canShow()) return;

        Window window = DialogWindow.Create(Texts.T("marketplace.settings"), DialogSize.M, modal: true);
        TextBox sources = new()
        {
            Name = "MarketplaceSources", AcceptsReturn = true, MinHeight = 104, MaxLength = MarketplaceSettings.MaximumSources * 241,
            Text = string.Join(Environment.NewLine, settings.Sources), TextWrapping = TextWrapping.Wrap
        };
        TextBlock sourceLabel = Label("marketplace.sources", sources);
        TextBlock help = new() { Text = Texts.T("marketplace.sourceHint", MarketplaceSettings.MaximumSources), TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        AutomationProperties.SetHelpText(sources, help.Text);
        SettingsNumberInput index = Number(settings.IndexKiB, MarketplaceSettings.IndexRange);
        SettingsNumberInput entries = Number(settings.Entries, MarketplaceSettings.EntryRange);
        SettingsNumberInput download = Number(settings.DownloadMiB, MarketplaceSettings.DownloadRange);
        Button save = new() { Name = "MarketplaceSettingsSave", Classes = { "primary" } };
        Button cancel = new();
        MarketplaceWindow.TextButton(save, "settings.save");
        MarketplaceWindow.TextButton(cancel, "action.cancel");
        TextBlock status = new() { Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        StackPanel fields = new()
        {
            Margin = new Thickness(WorkspaceMetrics.SectionInset), Spacing = 8,
            Children =
            {
                sourceLabel, help, sources, Label("marketplace.indexLimit", index), index,
                Label("marketplace.entryLimit", entries), entries, Label("marketplace.downloadLimit", download), download
            }
        };
        DialogWindow.Frame(window, DialogFrame.Build(null, fields, DialogFooter.Build(save, [cancel], status, statusAbove: true)), modal: true);
        DialogEscape.Attach(window);
        window.Opened += (_, _) => sources.Focus(NavigationMethod.Tab);
        cancel.Click += (_, _) => window.Close();
        save.Click += (_, _) =>
        {
            try
            {
                string[] repositories = (sources.Text ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                session.SaveSettings(new(1, repositories, Read(index), Read(entries), Read(download)), CancellationToken.None);
                window.Close();
            }
            catch (Exception error) when (MarketplaceStore.IsDataError(error) || error is InvalidOperationException)
            {
                status.Text = Texts.T(error is ArgumentException ? "marketplace.settingsInvalid" : "marketplace.settingsError");
            }
        };
        await window.ShowDialog(owner);
    }

    private static TextBlock Label(string key, Control input)
    {
        TextBlock label = new() { Text = Texts.T(key), Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLabeledBy(input, label);
        AutomationProperties.SetName(input, label.Text);
        return label;
    }

    private static SettingsNumberInput Number(int value, TagSuggestionSettingRange range)
    {
        SettingsNumberInput input = new()
        {
            Minimum = range.Minimum, Maximum = range.Maximum, Increment = 1, Value = value, FormatString = "0",
            ParsingNumberStyle = NumberStyles.Integer
        };
        AutomationProperties.SetHelpText(input, Texts.T("marketplace.range", range.Minimum, range.Maximum, range.Default));
        return input;
    }

    private static int Read(SettingsNumberInput input) =>
        int.TryParse(input.Text, NumberStyles.Integer, input.NumberFormat, out int value) && value >= input.Minimum && value <= input.Maximum
            ? value : throw new ArgumentException("Invalid marketplace limit.");
}
