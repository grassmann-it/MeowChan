using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class SourceOnboardingSmokeChecks
{
    private static readonly BundledSourceInfo[] SampleBundledSources =
    [
        new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, true, false),
        new("meowchan.official.8kun", "8kun", "8kun", BundledSourceKind.Chan, true, false),
        new("meowchan.source.vichan", "lainchan", "Lainchan", BundledSourceKind.Chan, true, true),
        new("meowchan.source.kohlchan", "kohlchan", "Kohlchan", BundledSourceKind.Chan, true, false),
        new("meowchan.source.endchan", "endchan", "Endchan", BundledSourceKind.Chan, true, false),
        new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, true),
        new("meowchan.official.danbooru", "aibooru", "AIBooru", BundledSourceKind.Booru, true, true),
        new("meowchan.official.e621", "e621", "e621", BundledSourceKind.Booru, true, true),
        new("meowchan.official.e621", "e926", "e926", BundledSourceKind.Booru, true, true),
        new("meowchan.official.gelbooru02", "safebooruorg", "Safebooru (safebooru.org)", BundledSourceKind.Booru, true, true),
        new("meowchan.official.gelbooru02", "gelbooru", "Gelbooru (gelbooru.com)", BundledSourceKind.Booru, false, true),
        new("meowchan.official.moebooru", "konachan", "Konachan (konachan.com)", BundledSourceKind.Booru, true, true),
        new("meowchan.official.moebooru", "yandere", "yande.re", BundledSourceKind.Booru, true, true),
        new("meowchan.official.philomena", "derpibooru", "Derpibooru", BundledSourceKind.Booru, true, true)
    ];

    internal static async Task RunDownloadsIntakeAsync(MainWindow window)
    {
        string? shotDir = Environment.GetEnvironmentVariable("MEOWCHAN_ONBOARD_SHOTS");
        string originalLanguage = Texts.Language;
        string originalTheme = window.SessionHost.Config.Theme;
        var originalFinder = window.FindDisabledSourceForUrlOverrideForTests;
        var originalEnabler = window.SetSourceEnabledOverrideForTests;
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        Border bar = window.FindControl<Border>("DownloadsDisabledSourceBar")!;
        Button activate = window.FindControl<Button>("DownloadsDisabledSourceActivate")!;
        TextBlock error = window.FindControl<TextBlock>("DownloadsDisabledSourceError")!;
        try
        {
            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                Directory.CreateDirectory(shotDir);
                Texts.SetLanguage("de");
                await CaptureFirstRunSetupSourcesAsync(window, shotDir);
            }

            bool enabled = false;
            bool failFirst = true;
            window.FindDisabledSourceForUrlOverrideForTests = url => !enabled && url.Contains("boards.4chan.org", StringComparison.OrdinalIgnoreCase)
                ? new DisabledSourceMatch("meowchan.official.4chan", "4chan", "4chan", IsBooru: false, IsExperimental: false, MatchedUrl: url)
                : null;
            window.SetSourceEnabledOverrideForTests = (_, _, next) =>
            {
                if (failFirst)
                {
                    failFirst = false;
                    return Task.FromResult(new SourceToggleResult(false, Texts.T("sources.inline.unavailable")));
                }
                enabled = next;
                return Task.FromResult(new SourceToggleResult(true));
            };

            input.Text = "https://boards.4chan.org/g/thread/12345";
            await Program.WaitUntilAsync(() => bar.IsEffectivelyVisible && activate.IsEffectivelyEnabled);
            if (input.Classes.Contains("workspace-invalid"))
                throw new InvalidOperationException("Disabled known source marked the URL field invalid.");

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    await WorkViewCaptures.SetThemeAsync(window, theme);
                    ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
                    await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant);
                    await WorkViewCaptures.SettleAsync(window, "downloads");
                    Program.CaptureWindow(window, $"downloads-inline-enable-{theme.ToLowerInvariant()}.png", shotDir);
                }
            }

            SmokeActionClick.Execute(activate);
            await Program.WaitUntilAsync(() => error.IsEffectivelyVisible);
            SmokeActionClick.Execute(activate);
            await Program.WaitUntilAsync(() => enabled && !bar.IsEffectivelyVisible);
            Console.WriteLine("SMOKE downloads inline disabled-source activation: hint shown without error, failure surfaced, click enabled and adopted URL.");
        }
        finally
        {
            window.FindDisabledSourceForUrlOverrideForTests = originalFinder;
            window.SetSourceEnabledOverrideForTests = originalEnabler;
            input.Text = string.Empty;
            Texts.SetLanguage(originalLanguage);
            await WorkViewCaptures.SetThemeAsync(window, originalTheme);
        }
    }

    internal static async Task RunBooruInlineEnableAsync(MainWindow owner)
    {
        string? shotDir = Environment.GetEnvironmentVariable("MEOWCHAN_ONBOARD_SHOTS");
        string originalLanguage = Texts.Language;
        ThemeVariant? originalTheme = Application.Current?.RequestedThemeVariant;
        BooruUiHarness fixture = new();
        SourceDescription konachan = new("konachan", "Konachan (konachan.com)", new Uri("https://konachan.com/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia, [],
            [new("konachan.com", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
            new SettingsSchema("1", []), PostOrderKind.DecimalPostId);
        SourceDescription safebooru = new("safebooruorg", "Safebooru (safebooru.org)", new Uri("https://safebooru.org/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia, [],
            [new("safebooru.org", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
            new SettingsSchema("1", []), PostOrderKind.DecimalPostId);
        BooruDisabledSourceInfo[] installed =
        [
            new(konachan, "meowchan.official.moebooru"),
            new(safebooru, "meowchan.official.gelbooru02")
        ];
        using BooruPage page = new(fixture.Services, [fixture.Services], installedSources: installed);
        bool enabledRequested = false;
        page.View.EnableDisabledSource = (_, _, _, _) =>
        {
            enabledRequested = true;
            return Task.FromResult(new SourceToggleResult(true));
        };
        Window host = new() { Content = page, Width = 1120, Height = 760, Title = page.View.TitleText };
        try
        {
            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                Directory.CreateDirectory(shotDir);
                Texts.SetLanguage("de");
            }
            host.Show(owner);
            await Program.WaitUntilAsync(() => host.IsVisible);
            ComboBox picker = page.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BooruSourcePicker");
            ComboBoxItem[] items = (ComboBoxItem[])picker.ItemsSource!;
            ComboBoxItem konachanItem = items.Single(item => item.Tag is BooruDisabledSourceInfo info && info.Source.SourceId == "konachan");
            if (!konachanItem.IsEnabled || konachanItem.Opacity >= 1.0)
                throw new InvalidOperationException("Disabled Booru source in picker must be selectable and visually muted.");
            picker.SelectedItem = konachanItem;
            Border panel = page.GetVisualDescendants().OfType<Border>().Single(c => c.Name == BooruWorkbenchView.DisabledSourcePanelName);
            Button enableButton = page.GetVisualDescendants().OfType<Button>().Single(c => c.Name == BooruWorkbenchView.DisabledSourceEnableName);
            await Program.WaitUntilAsync(() => panel.IsEffectivelyVisible && enableButton.IsEffectivelyEnabled);

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    if (Application.Current != null) Application.Current.RequestedThemeVariant = theme;
                    host.RequestedThemeVariant = theme;
                    await Program.WaitUntilAsync(() => host.ActualThemeVariant == theme);
                    host.UpdateLayout();
                    await Task.Delay(80);
                    Program.CaptureWindow(host, $"booru-inline-enable-{theme.ToString().ToLowerInvariant()}.png", shotDir);
                }
            }

            SmokeActionClick.Execute(enableButton);
            await Program.WaitUntilAsync(() => enabledRequested);
            Console.WriteLine("SMOKE booru workbench inline disabled-source activation: disabled source selectable, inline enable panel shown and triggered.");
        }
        finally
        {
            host.Close();
            Texts.SetLanguage(originalLanguage);
            if (Application.Current != null) Application.Current.RequestedThemeVariant = originalTheme;
        }
    }

    private static async Task CaptureFirstRunSetupSourcesAsync(MainWindow owner, string shotDir)
    {
        ThemeVariant? originalTheme = Application.Current?.RequestedThemeVariant;
        Config baseline = owner.SessionHost.Config.Clone();
        FirstRunSetupWindow dialog = new(
            baseline,
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            bundledSources: SampleBundledSources,
            openContentSettings: _ => Task.CompletedTask);
        try
        {
            dialog.Show(owner);
            await Program.WaitUntilAsync(() => dialog.IsVisible);
            Border sourcesSection = dialog.FindControl<Border>("SetupSourcesSection")!;
            await Program.WaitUntilAsync(() => sourcesSection.IsEffectivelyVisible);
            sourcesSection.BringIntoView();
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                if (Application.Current != null) Application.Current.RequestedThemeVariant = theme;
                dialog.RequestedThemeVariant = theme;
                await Program.WaitUntilAsync(() => dialog.ActualThemeVariant == theme);
                dialog.UpdateLayout();
                sourcesSection.BringIntoView();
                await Task.Delay(80);
                Program.CaptureWindow(dialog, $"setup-sources-{theme.ToString().ToLowerInvariant()}.png", shotDir);
            }
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            if (Application.Current != null) Application.Current.RequestedThemeVariant = originalTheme;
        }
    }
}
