using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;

namespace MeowChan.DesktopTests;

/// <summary>
/// The three download limits that had no maximum (bandwidth, requested parallel downloads, free-space reserve) now have
/// one, like every other limit: the field, the validation and the range sentence agree, the sentence is readable, a
/// settings file an older version saved with a larger value stays loadable, and the first-run parser uses the same
/// bounds.
/// </summary>
[Collection("Localization")]
public sealed class DownloadLimitSettingsTests
{
    private static readonly string[] Languages = { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" };

    [Fact]
    public void TheMaximaAreTheEffectiveOrSensibleBoundsAndValidationUsesThem()
    {
        Assert.Equal(DownloadQueue.MaximumParallelDownloadsSafetyLimit, Config.MaxParallelDownloadsMaximum);
        Assert.Equal(256, Config.MaxParallelDownloadsMaximum);
        Assert.Equal(100_000, Config.BandwidthLimiterMaximumMiB);
        Assert.Equal(100_000L * 1024 * 1024, Config.BandwidthLimiterMaximumBytes);
        Assert.Equal((0, 65_536), (Config.MinimumFreeSpaceGiBMinimum, Config.MinimumFreeSpaceGiBMaximum));

        Config defaults = new();
        defaults.Validate();
        foreach ((Action<Config> valid, Action<Config> invalid) in new (Action<Config>, Action<Config>)[]
        {
            (c => c.MaxParallelDownloads = Config.MaxParallelDownloadsMaximum, c => c.MaxParallelDownloads = Config.MaxParallelDownloadsMaximum + 1),
            (c => c.MaxParallelDownloads = 1, c => c.MaxParallelDownloads = 0),
            (c => c.BandwidthLimiter = Config.BandwidthLimiterMaximumBytes, c => c.BandwidthLimiter = Config.BandwidthLimiterMaximumBytes + 1),
            (c => c.BandwidthLimiter = 0, c => c.BandwidthLimiter = -1),
            (c => c.MinimumFreeSpaceGiB = Config.MinimumFreeSpaceGiBMaximum, c => c.MinimumFreeSpaceGiB = Config.MinimumFreeSpaceGiBMaximum + 1),
            (c => c.MinimumFreeSpaceGiB = 0, c => c.MinimumFreeSpaceGiB = -1),
        })
        {
            Config accepted = defaults.Clone();
            valid(accepted);
            accepted.Validate();
            new Config().CopySettingsFieldsFrom(accepted);
            Config rejected = defaults.Clone();
            invalid(rejected);
            Assert.Throws<ArgumentOutOfRangeException>(() => rejected.Validate());
            Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopySettingsFieldsFrom(rejected));
        }
    }

    [Fact]
    public void ExplicitUnlimitedRoundTripsAndOlderProfilesRetainTheirBandwidth()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(Path.Combine(directory.Path, "saved_urls.json"), "{}");
        Assert.Equal(1_048_576L, Config.LoadConfig(directory.Path).BandwidthLimiter);

        File.WriteAllText(path, "{}");
        Assert.Equal(1_048_576L, Config.LoadConfig(directory.Path).BandwidthLimiter);

        File.WriteAllText(path, "{\"BandwidthLimiter\":1048576}");
        Assert.Equal(1_048_576L, Config.LoadConfig(directory.Path).BandwidthLimiter);

        File.WriteAllText(path, "{\"BandwidthLimiter\":2621441}");
        Config config = Config.LoadConfig(directory.Path);
        Assert.Null(config.LoadWarning);
        Assert.Equal(2_621_441L, config.BandwidthLimiter);

        config.BandwidthLimiter = 0;
        config.SaveConfig(directory.Path);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(0L, saved.RootElement.GetProperty(nameof(Config.BandwidthLimiter)).GetInt64());
        Config reopened = Config.LoadConfig(directory.Path);
        Assert.Null(reopened.LoadWarning);
        Assert.Equal(0L, reopened.BandwidthLimiter);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("-1", "settings.bandwidthRange")]
    [InlineData("0.000000001", "settings.bandwidthRange")]
    [InlineData("0.000000000000000000000000000000001", "settings.bandwidthRange")]
    [InlineData("100001", "settings.bandwidthRange")]
    [InlineData("unlimited", "settings.fieldNumber")]
    public void SettingsBandwidthDraftAcceptsNumericZeroButNotInvalidOrSubByteRates(string raw, string? error)
    {
        Assert.Equal(error, SettingsEditor.NumericDraftError(raw, NumberStyles.Number, CultureInfo.InvariantCulture,
            false, 0m, Config.BandwidthLimiterMinimumMiB, Config.BandwidthLimiterMaximumMiB, integer: false));
    }

    [Fact]
    public void ASettingsFileSavedWithFormerlyUnboundedValuesStaysLoadableAndIsReducedToTheMaximum()
    {
        using TempDirectory directory = new();
        new Config { AutomaticUpdateChecks = false, DownloadPath = Path.Combine(directory.Path, "media") }.SaveConfig(directory.Path);
        string path = Path.Combine(directory.Path, "settings.json");
        string json = File.ReadAllText(path);
        json = Regex.Replace(json, "\"MaxParallelDownloads\":\\s*\\d+", "\"MaxParallelDownloads\": 1000");
        json = Regex.Replace(json, "\"BandwidthLimiter\":\\s*\\d+", "\"BandwidthLimiter\": 9223372036854775807");
        json = Regex.Replace(json, "\"MinimumFreeSpaceGiB\":\\s*\\d+", "\"MinimumFreeSpaceGiB\": 2147483647");
        Assert.Contains("1000", json);
        File.WriteAllText(path, json);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(Config.MaxParallelDownloadsMaximum, loaded.MaxParallelDownloads);
        Assert.Equal(Config.BandwidthLimiterMaximumBytes, loaded.BandwidthLimiter);
        Assert.Equal(Config.MinimumFreeSpaceGiBMaximum, loaded.MinimumFreeSpaceGiB);
        loaded.Validate();
    }

    [Theory]
    [InlineData("1", "256", true)]
    [InlineData("100000", "1", true)]
    [InlineData("1", "257", false)]
    [InlineData("1", "1000", false)]
    [InlineData("100000.5", "1", false)]
    [InlineData("99999999", "1", false)]
    public void TheFirstRunParserUsesTheSameBounds(string bandwidth, string parallel, bool accepted)
    {
        Assert.Equal(accepted, FirstRunSetupCoordinator.TryParseLimits(bandwidth, parallel, CultureInfo.InvariantCulture, out long bytes, out int count));
        if (!accepted) return;
        Assert.InRange(bytes, 1, Config.BandwidthLimiterMaximumBytes);
        Assert.InRange(count, Config.MaxParallelDownloadsMinimum, Config.MaxParallelDownloadsMaximum);
    }

    [Fact]
    public void TheRangeSentencesAreReadableAndNameTheBoundsInEveryLanguage()
    {
        Texts.Initialize(); // With the bundled packs, whatever an earlier test of the collection left loaded.
        string previous = Texts.Language;
        try
        {
            foreach (string language in Languages)
            {
                Texts.SetLanguage(language);
                string bandwidthRange = Texts.T("settings.bandwidthRange", Texts.T("settings.bandwidth"), Config.BandwidthLimiterMaximumMiB);
                Assert.Contains("100000", bandwidthRange);
                Assert.DoesNotMatch("[0-9]{7,}", bandwidthRange);
                string bandwidthHint = Texts.T("settings.bandwidthHint", Config.BandwidthLimiterDefaultMiB, Config.BandwidthLimiterMinimumMiB, Config.BandwidthLimiterMaximumMiB);
                Assert.Contains("100000", bandwidthHint);
                Assert.Contains("5 MiB/s", bandwidthHint);
                Assert.Matches("0[–～~]100000", bandwidthHint);
                Assert.StartsWith("0 = ", Texts.T("settings.bandwidthUnlimited"));
                Assert.Contains(Texts.T("settings.bandwidthUnlimited"), bandwidthHint);
                Assert.Contains("256", Texts.T("settings.parallelHint", new Config().MaxParallelDownloads, Config.MaxParallelDownloadsMinimum, Config.MaxParallelDownloadsMaximum));
                Assert.Contains("65536", Texts.T("budgets.reserveHint", new Config().MinimumFreeSpaceGiB, Config.MinimumFreeSpaceGiBMinimum, Config.MinimumFreeSpaceGiBMaximum));
                Assert.Contains("256", Texts.T("setup.positiveLimits"));
                Assert.Contains("100000", Texts.T("setup.positiveLimits"));
                foreach (string key in new[] { "settings.bandwidthHint", "settings.bandwidthUnlimited", "settings.parallelHint" })
                    Assert.NotEqual(key, Texts.T(key));
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void TheFreeSpaceWaitNamesTheReserveSettingAndItsPageInEveryLanguage()
    {
        Texts.Initialize(); // With the bundled packs, whatever an earlier test of the collection left loaded.
        string previous = Texts.Language;
        try
        {
            foreach (string language in Languages)
            {
                Texts.SetLanguage(language);
                string wait = Texts.T("targets.freeSpace");
                Assert.Contains(Texts.T("budgets.reserve"), wait);
                Assert.Contains(Texts.T("settings.storageLimits"), wait);
                Assert.Contains(Texts.T("settings.title"), wait);
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void TheMarkupBoundsMatchTheConfigurationAndTheHintsAreShown()
    {
        XDocument markup = XDocument.Load(Path.Combine(RepositoryRoot(), "Desktop/Views/Settings/SettingsEditor.axaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Field(string name) => Assert.Single(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == name);
        Assert.Equal(Config.BandwidthLimiterMaximumMiB.ToString(), (string?)Field("BandwidthInput").Attribute("Maximum"));
        Assert.Equal(Config.BandwidthLimiterMinimumMiB.ToString(), (string?)Field("BandwidthInput").Attribute("Minimum"));
        Assert.DoesNotContain(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == "BandwidthUnlimitedStatus");
        XElement bandwidthHint = Field("BandwidthHintText");
        Assert.Equal("{Binding BandwidthHint}", (string?)bandwidthHint.Attribute("Text"));
        Assert.Equal("workspace-help", (string?)bandwidthHint.Attribute("Classes"));
        foreach (XElement zeroInput in markup.Descendants().Where(e =>
            e.Name.LocalName == "SettingsNumberInput" && (string?)e.Attribute("Minimum") == "0"))
        {
            XElement parent = zeroInput.Parent!;
            Assert.DoesNotContain(parent.Elements(), sibling =>
                sibling.Name.LocalName == "TextBlock"
                && !((string?)sibling.Attribute("Classes") ?? string.Empty).Contains("workspace-error", StringComparison.Ordinal));
        }
        Assert.Equal(Config.MaxParallelDownloadsMaximum.ToString(), (string?)Field("ParallelDownloadsInput").Attribute("Maximum"));
        Assert.Equal(Config.MaxParallelDownloadsMinimum.ToString(), (string?)Field("ParallelDownloadsInput").Attribute("Minimum"));
        Assert.Equal(Config.MinimumFreeSpaceGiBMaximum.ToString(), (string?)Field("ReserveInput").Attribute("Maximum"));
        Assert.Equal(Config.MinimumFreeSpaceGiBMinimum.ToString(), (string?)Field("ReserveInput").Attribute("Minimum"));
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute("Text") == "{Binding BandwidthHint}");
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ParallelHint}");
        Assert.DoesNotContain(markup.Descendants(), e => (string?)e.Attribute("Maximum") == int.MaxValue.ToString());
    }

    [Fact]
    public void BandwidthZeroUnlimitedHintLivesInFieldDescriptionAndAccessibilityHelpWithoutLooseLine() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previous = Texts.Language;
        using TempDirectory folder = new();
        try
        {
            using SettingsEditor editor = new(new Config { DownloadPath = folder.Path, BandwidthLimiter = 5L * 1024 * 1024 });
            FirstRunSetupWindow setup = new(new Config { DownloadPath = folder.Path },
                _ => throw new InvalidOperationException("The layout check must not commit."));
            try
            {
                setup.Show();
                Assert.Null(editor.FindControl<TextBlock>("BandwidthUnlimitedStatus"));
                Assert.Null(setup.FindControl<TextBlock>("SetupBandwidthUnlimited"));
                SettingsNumberInput settingsInput = editor.FindControl<SettingsNumberInput>("BandwidthInput")!;
                TextBlock settingsHint = editor.FindControl<TextBlock>("BandwidthHintText")!;
                DockPanel value = Assert.IsType<DockPanel>(settingsInput.Parent);
                Assert.Equal(2, value.Children.Count);
                Border resetSlot = Assert.IsType<Border>(value.Children[0]);
                Assert.Equal("SettingModifiedResetButton", Assert.IsType<Button>(resetSlot.Child).Name);
                Assert.Same(settingsInput, value.Children[1]);
                StackPanel settingsEditorCell = Assert.IsType<StackPanel>(value.Parent);
                Assert.Equal(2, settingsEditorCell.Children.Count);
                Assert.Same(value, settingsEditorCell.Children[0]);
                Assert.Equal("BandwidthInputError", settingsEditorCell.Children[1].Name);

                TextBox setupInput = setup.FindControl<TextBox>("SetupBandwidthInput")!;
                TextBlock setupHint = setup.FindControl<TextBlock>("SetupBandwidthHint")!;

                foreach (string language in new[] { "en", "de" })
                {
                    Texts.SetLanguage(language);
                    Dispatcher.UIThread.RunJobs();
                    string zeroUnlimited = Texts.T("settings.bandwidthUnlimited");
                    Assert.Contains(zeroUnlimited, settingsHint.Text ?? string.Empty);
                    string settingsHelp = AutomationProperties.GetHelpText(settingsInput) ?? string.Empty;
                    Assert.Contains(zeroUnlimited, settingsHelp);
                    Assert.Equal(settingsHelp.IndexOf(zeroUnlimited, StringComparison.Ordinal),
                        settingsHelp.LastIndexOf(zeroUnlimited, StringComparison.Ordinal));

                    Assert.Contains(zeroUnlimited, setupHint.Text ?? string.Empty);
                    string setupHelp = AutomationProperties.GetHelpText(setupInput) ?? string.Empty;
                    Assert.Contains(zeroUnlimited, setupHelp);
                    Assert.Equal(setupHelp.IndexOf(zeroUnlimited, StringComparison.Ordinal),
                        setupHelp.LastIndexOf(zeroUnlimited, StringComparison.Ordinal));
                }

                editor.BandwidthLimiterMB = 0;
                Assert.Equal(0m, editor.BandwidthLimiterMB);
                Assert.Null(editor.FindControl<TextBlock>("BandwidthUnlimitedStatus"));
            }
            finally { setup.Close(); }
        }
        finally { Texts.SetLanguage(previous); }
    });

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
