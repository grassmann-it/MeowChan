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

        Window window = DialogWindow.Create(Texts.T("marketplace.settings"), DialogSize.M, modal: true, maximize: false);
        TextBox sources = new()
        {
            Name = "MarketplaceSources", AcceptsReturn = true, MinHeight = 104,
            MaxLength = MarketplaceSettings.SourceRange.Maximum * (MarketplaceSettings.MaximumSourceLength + "\r\n".Length),
            Text = string.Join(Environment.NewLine, settings.Sources), TextWrapping = TextWrapping.Wrap
        };
        TextBlock sourceLabel = Label("marketplace.sources", sources);
        TextBlock help = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        SettingsNumberInput sourceLimit = Number(settings.SourceLimit, MarketplaceSettings.SourceRange);
        sourceLimit.Name = "MarketplaceSourceLimit";
        TextBlock sourceError = new()
        {
            Name = "MarketplaceSourceLimitError", Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false
        };
        AutomationProperties.SetLiveSetting(sourceError, AutomationLiveSetting.Assertive);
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
            Spacing = 8,
            Children =
            {
                sourceLabel, help, sources, Label("marketplace.sourceLimit", sourceLimit), sourceLimit, sourceError,
                Label("marketplace.indexLimit", index), index,
                Label("marketplace.entryLimit", entries), entries, Label("marketplace.downloadLimit", download), download
            }
        };
        // Without a header the frame already leaves one inset below the title bar: a body margin of its own doubled it to 32.
        // A failure is the local error strip, so the footer carries no status of its own.
        DialogWindow.Frame(window, DialogFrame.Build(null, DialogFrame.Body(fields), DialogFooter.Build(save, [cancel]), DialogFrame.ErrorStrip(status)), modal: true);
        DialogEscape.Attach(window);
        UpdateSourceLimit();
        sources.TextChanged += (_, _) => UpdateSourceLimit();
        sourceLimit.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.TextProperty) UpdateSourceLimit();
        };
        window.Opened += (_, _) => sources.Focus(NavigationMethod.Tab);
        cancel.Click += (_, _) => window.Close();
        save.Click += (_, _) =>
        {
            try
            {
                status.Text = null;
                string[] repositories = ReadSources();
                int limit = Read(sourceLimit);
                if (!ShowSourceLimit(limit, repositories.Length)) return;
                session.SaveSettings(new(1, repositories, Read(index), Read(entries), Read(download), limit), CancellationToken.None);
                window.Close();
            }
            catch (Exception error) when (MarketplaceStore.IsDataError(error) || error is InvalidOperationException)
            {
                status.Text = Texts.T(error is ArgumentException ? "marketplace.settingsInvalid" : "marketplace.settingsError");
            }
        };
        await window.ShowDialog(owner);

        string[] ReadSources() =>
            (sources.Text ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        void UpdateSourceLimit() =>
            ShowSourceLimit(TryRead(sourceLimit, out int limit) ? limit : null, ReadSources().Length);

        bool ShowSourceLimit(int? limit, int count)
        {
            help.Text = Texts.T("marketplace.sourceHint", limit ?? settings.SourceLimit);
            AutomationProperties.SetHelpText(sources, help.Text);
            bool conflict = limit is int maximum && count > maximum;
            sourceError.IsVisible = conflict;
            sourceError.Text = conflict ? Texts.T("marketplace.sourceLimitConflict", count, limit) : null;
            return !conflict;
        }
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

    private static bool TryRead(SettingsNumberInput input, out int value) =>
        int.TryParse(input.Text, NumberStyles.Integer, input.NumberFormat, out value) && value >= input.Minimum && value <= input.Maximum;

    private static int Read(SettingsNumberInput input) =>
        TryRead(input, out int value)
            ? value : throw new ArgumentException("Invalid marketplace limit.");
}
