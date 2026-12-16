using System.Text.Json;
using Avalonia;
using Avalonia.Controls.Notifications;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>
/// f-H3: the six toast and tile-hover feedback limits — config bounds and persistence, the safe
/// ToastDuration decision (including min > max), the configurable hover preview size/delay, the
/// settings editor registration and the texts in English, German and every bundled pack.
/// </summary>
[Collection("Localization")]
public sealed class FeedbackLimitSettingsTests : IDisposable
{
    public FeedbackLimitSettingsTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static Config.FeedbackLimitOptions Options(int action = 10, int warning = 6, int minimum = 3,
        int maximum = 8, int delay = 400, int edge = 480) => new(action, warning, minimum, maximum, delay, edge);

    // ---- ToastDuration ------------------------------------------------------------------------------------

    [Fact]
    public void DefaultsKeepThePreviousFixedDurations()
    {
        Config config = new();
        Config.FeedbackLimitOptions options = config.GetFeedbackLimitOptions().Clamped();
        Assert.Equal(TimeSpan.FromSeconds(10), ToastDuration.For(NotificationType.Information, 10, true, options));
        Assert.Equal(TimeSpan.FromSeconds(6), ToastDuration.For(NotificationType.Warning, 300, false, options));
        Assert.Equal(TimeSpan.FromSeconds(3), ToastDuration.For(NotificationType.Information, 20, false, options));
        Assert.Equal(TimeSpan.FromSeconds(8), ToastDuration.For(NotificationType.Information, 5000, false, options));
        // The decision matches the untouched static-fields overload at the defaults.
        Assert.Equal(ToastDuration.For(NotificationType.Information, 140, false),
            ToastDuration.For(NotificationType.Information, 140, false, options));
        // Errors stay open like before.
        Assert.Null(ToastDuration.For(NotificationType.Error, 10, false, options));
    }

    [Fact]
    public void CustomOptionsReachEveryToastKindExceptErrors()
    {
        Assert.Equal(TimeSpan.FromSeconds(45), ToastDuration.For(NotificationType.Information, 10, true, Options(action: 45)));
        Assert.Equal(TimeSpan.FromSeconds(20), ToastDuration.For(NotificationType.Warning, 20, false, Options(warning: 20)));
        // The reading time follows the configured minimum and maximum exactly.
        Assert.Equal(TimeSpan.FromSeconds(9), ToastDuration.For(NotificationType.Success, 20, false, Options(minimum: 9)));
        Assert.Equal(TimeSpan.FromSeconds(12), ToastDuration.For(NotificationType.Success, 5000, false, Options(maximum: 12)));
        Assert.Null(ToastDuration.For(NotificationType.Error, 500, false, Options(action: 45, minimum: 9)));
    }

    [Fact]
    public void AMinimumAboveTheMaximumDoesNotThrowAndStaysAtTheMinimum()
    {
        Config.FeedbackLimitOptions crossed = Options(minimum: 10, maximum: 8);
        TimeSpan? duration = ToastDuration.For(NotificationType.Success, 5000, false, crossed);
        Assert.Equal(TimeSpan.FromSeconds(10), duration!.Value);
        Assert.Equal(TimeSpan.FromSeconds(10), ToastDuration.For(NotificationType.Information, 20, false, crossed));
    }

    // ---- TileHoverPreview ---------------------------------------------------------------------------------

    [Fact]
    public void PlacementHonoursAConfiguredMaximumEdge()
    {
        Size window = new(1100, 620), picture = new(300, 225);
        Rect anchor = new(50, 200, 190, 190);
        Rect defaultEdge = TileHoverPreview.Placement(anchor, window, picture)!.Value;
        Rect smallEdge = TileHoverPreview.Placement(anchor, window, picture, 240)!.Value;
        // The 300 px picture scales up to the 2×tile ceiling (380) by default, and down to 240 with the option.
        Assert.Equal(380, defaultEdge.Width - 10, 6);
        Assert.True(defaultEdge.Width > smallEdge.Width);
        Assert.Equal(250, smallEdge.Width, 6);
        Assert.Equal(4d / 3d, (smallEdge.Width - 10) / (smallEdge.Height - 10), 6);
    }

    [Fact]
    public void ConfigureTakesClampedDelayAndEdge()
    {
        TileHoverPreview preview = new();
        Assert.Equal(TileHoverPreview.DelayMilliseconds, preview.ConfiguredDelayMilliseconds);
        preview.Configure(true, 150, 300);
        Assert.True(preview.Enabled);
        Assert.Equal(150, preview.ConfiguredDelayMilliseconds);
        Assert.Equal(300, preview.ConfiguredMaximumEdge);
        // Out-of-range values are clamped to the setting bounds, not rejected.
        preview.Configure(true, 1, 5000);
        Assert.Equal(Config.TileHoverDelayMillisecondsMinimum, preview.ConfiguredDelayMilliseconds);
        Assert.Equal(Config.TileHoverMaximumEdgePixelsMaximum, preview.ConfiguredMaximumEdge);
        preview.Configure(false);
        Assert.False(preview.Enabled);
        Assert.Equal(Config.TileHoverDelayMillisecondsMinimum, preview.ConfiguredDelayMilliseconds);
    }

    // ---- Config bounds, cloning and persistence -----------------------------------------------------------

    [Theory]
    [InlineData(nameof(Config.ToastActionSeconds), 10, 1, 60)]
    [InlineData(nameof(Config.ToastWarningSeconds), 6, 1, 60)]
    [InlineData(nameof(Config.ToastMinimumSeconds), 3, 1, 30)]
    [InlineData(nameof(Config.ToastMaximumSeconds), 8, 1, 60)]
    [InlineData(nameof(Config.TileHoverDelayMilliseconds), 400, 50, 3000)]
    [InlineData(nameof(Config.TileHoverMaximumEdgePixels), 480, 160, 1200)]
    [InlineData(nameof(Config.GridArrowDebounceMilliseconds), 150, 0, 1000)]
    public void EveryFeedbackLimitHasItsDefaultMinimumAndMaximum(string property, int expectedDefault, int minimum, int maximum)
    {
        Config config = new();
        Assert.Equal(expectedDefault, (int)typeof(Config).GetProperty(property)!.GetValue(config)!);
        Assert.Equal(minimum, (int)typeof(Config).GetField(property + "Minimum",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetRawConstantValue()!);
        Assert.Equal(maximum, (int)typeof(Config).GetField(property + "Maximum",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetRawConstantValue()!);
    }

    [Fact]
    public void ClampedOptionsRestrictEveryFieldToItsBounds()
    {
        Config.FeedbackLimitOptions clamped = Options(0, 61, 0, 61, 1, 100).Clamped();
        Assert.Equal(new Config.FeedbackLimitOptions(1, 60, 1, 60, 50, 160), clamped);
        Assert.Equal(new Config.FeedbackLimitOptions(60, 60, 30, 60, 3000, 1200),
            Options(100, 100, 100, 100, 5000, 5000).Clamped());
        Assert.Equal(0, new Config { GridArrowDebounceMilliseconds = -25 }.ClampedGridArrowDebounceMilliseconds);
        Assert.Equal(1000, new Config { GridArrowDebounceMilliseconds = 2500 }.ClampedGridArrowDebounceMilliseconds);
    }

    [Theory]
    [InlineData(nameof(Config.ToastActionSeconds), 0)]
    [InlineData(nameof(Config.ToastActionSeconds), 61)]
    [InlineData(nameof(Config.ToastWarningSeconds), 0)]
    [InlineData(nameof(Config.ToastWarningSeconds), 61)]
    [InlineData(nameof(Config.ToastMinimumSeconds), 0)]
    [InlineData(nameof(Config.ToastMinimumSeconds), 31)]
    [InlineData(nameof(Config.ToastMaximumSeconds), 0)]
    [InlineData(nameof(Config.ToastMaximumSeconds), 61)]
    [InlineData(nameof(Config.TileHoverDelayMilliseconds), 49)]
    [InlineData(nameof(Config.TileHoverDelayMilliseconds), 3001)]
    [InlineData(nameof(Config.TileHoverMaximumEdgePixels), 159)]
    [InlineData(nameof(Config.TileHoverMaximumEdgePixels), 1201)]
    [InlineData(nameof(Config.GridArrowDebounceMilliseconds), -1)]
    [InlineData(nameof(Config.GridArrowDebounceMilliseconds), 1001)]
    public void ValidateRefusesEveryIndividualBoundViolation(string property, int value)
    {
        Config config = new();
        typeof(Config).GetProperty(property)!.SetValue(config, value);
        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Fact]
    public void ValidateAcceptsAMinimumAboveTheMaximumBecauseTheReadingTimeStaysSafe()
    {
        Config config = new() { ToastMinimumSeconds = 10, ToastMaximumSeconds = 8 };
        config.Validate(); // no cross-field error; ToastDuration.For treats the minimum as the effective maximum
        Assert.Equal(TimeSpan.FromSeconds(10), ToastDuration.For(NotificationType.Success, 5000, false, config.GetFeedbackLimitOptions().Clamped()));
    }

    [Fact]
    public void FeedbackLimitsSurviveCloneCopyFromCopySettingsFieldsFromAndExport()
    {
        Config source = new()
        {
            ToastActionSeconds = 20, ToastWarningSeconds = 12, ToastMinimumSeconds = 5,
            ToastMaximumSeconds = 40, TileHoverDelayMilliseconds = 250, TileHoverMaximumEdgePixels = 800,
            GridArrowDebounceMilliseconds = 320
        };
        source.Validate();

        Config clone = source.Clone();
        Assert.Equal(20, clone.ToastActionSeconds);
        Assert.Equal(12, clone.ToastWarningSeconds);
        Assert.Equal(5, clone.ToastMinimumSeconds);
        Assert.Equal(40, clone.ToastMaximumSeconds);
        Assert.Equal(250, clone.TileHoverDelayMilliseconds);
        Assert.Equal(800, clone.TileHoverMaximumEdgePixels);
        Assert.Equal(320, clone.GridArrowDebounceMilliseconds);

        Config copy = new();
        copy.CopyFrom(clone);
        Assert.Equal(800, copy.TileHoverMaximumEdgePixels);
        Assert.Equal(250, copy.TileHoverDelayMilliseconds);
        Assert.Equal(320, copy.GridArrowDebounceMilliseconds);

        Config settings = new();
        settings.CopySettingsFieldsFrom(clone);
        Assert.Equal(20, settings.ToastActionSeconds);
        Assert.Equal(5, settings.ToastMinimumSeconds);
        Assert.Equal(320, settings.GridArrowDebounceMilliseconds);

        // The portable export carries the values and they read back as a config.
        string exported = SettingsTransfer.Export(clone, "1.2.0").ToJsonString();
        Assert.Contains("\"ToastActionSeconds\":20", exported);
        Assert.Contains("\"TileHoverMaximumEdgePixels\":800", exported);
        Assert.Contains("\"GridArrowDebounceMilliseconds\":320", exported);
        Config imported = JsonSerializer.Deserialize(exported, ConfigJsonContext.Default.Config)!;
        Assert.Equal(12, imported.ToastWarningSeconds);
        Assert.Equal(40, imported.ToastMaximumSeconds);
        Assert.Equal(320, imported.GridArrowDebounceMilliseconds);
    }

    [Fact]
    public void AnEmptySettingsFileReadsThePreviousFixedDefaults()
    {
        Config missing = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(10, missing.ToastActionSeconds);
        Assert.Equal(6, missing.ToastWarningSeconds);
        Assert.Equal(3, missing.ToastMinimumSeconds);
        Assert.Equal(8, missing.ToastMaximumSeconds);
        Assert.Equal(400, missing.TileHoverDelayMilliseconds);
        Assert.Equal(480, missing.TileHoverMaximumEdgePixels);
        Assert.Equal(150, missing.GridArrowDebounceMilliseconds);
    }

    // ---- Settings editor registration ---------------------------------------------------------------------

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    [Fact]
    public void TheSettingsEditorRegistersAllSixLimitsWithTheirUnits()
    {
        string limits = Source("Desktop/Views/Settings/SettingsEditor.Limits.cs");
        (string Property, string Unit)[] rows =
        [
            (nameof(Config.ToastActionSeconds), "settings.unitSeconds"),
            (nameof(Config.ToastMinimumSeconds), "settings.unitSeconds"),
            (nameof(Config.ToastMaximumSeconds), "settings.unitSeconds"),
            (nameof(Config.TileHoverDelayMilliseconds), "settings.unitMilliseconds"),
            (nameof(Config.TileHoverMaximumEdgePixels), "settings.unitPixels"),
            (nameof(Config.GridArrowDebounceMilliseconds), "settings.unitMilliseconds"),
        ];
        foreach ((string property, string unit) in rows)
        {
            Assert.Contains($"AddCatalogLimitRow(nameof(Config.{property}), \"budgets.{ToCamel(property)}\",", limits);
            Assert.Contains($", \"{unit}\");", limits);
            Assert.Contains($"Config.{property}Default, Config.{property}Minimum, Config.{property}Maximum", limits);
        }
        Assert.DoesNotContain("AddCatalogLimitRow(nameof(Config.ToastWarningSeconds)", limits);
        string aliases = Source("Desktop/Views/Settings/SettingsSearchAliases.cs");
        foreach ((string property, _) in rows)
            Assert.Contains($"[\"{property}\"] =", aliases);
        Assert.DoesNotContain("[\"ToastWarningSeconds\"] =", aliases);
    }

    private static string ToCamel(string property) =>
        char.ToLowerInvariant(property[0]) + property[1..];

    // ---- Localisation --------------------------------------------------------------------------------------

    internal static readonly string[] Keys =
    [
        "settings.unitPixels",
        "budgets.toastActionSeconds", "budgets.toastActionSecondsHint",
        "budgets.toastWarningSeconds", "budgets.toastWarningSecondsHint",
        "budgets.toastMinimumSeconds", "budgets.toastMinimumSecondsHint",
        "budgets.toastMaximumSeconds", "budgets.toastMaximumSecondsHint",
        "budgets.tileHoverDelayMilliseconds", "budgets.tileHoverDelayMillisecondsHint",
        "budgets.tileHoverMaximumEdgePixels", "budgets.tileHoverMaximumEdgePixelsHint",
        "budgets.gridArrowDebounceMilliseconds", "budgets.gridArrowDebounceMillisecondsHint",
    ];

    [Fact]
    public void EnglishAndGermanCarryAllTextsWithTheRangePlaceholders()
    {
        foreach (string key in Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(Texts.T(key)));
            Assert.NotEqual(key, Texts.T(key));
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                Assert.Contains("{0}", Texts.T(key));
                Assert.Contains("{1}", Texts.T(key));
                Assert.Contains("{2}", Texts.T(key));
                string formatted = Texts.T(key, 10, 1, 60);
                Assert.DoesNotContain("{0}", formatted);
            }
            else Assert.DoesNotContain("{", Texts.T(key));
        }
        Texts.SetLanguage("de");
        foreach (string key in Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(Texts.T(key)));
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                Assert.Contains("{0}", Texts.T(key));
                Assert.Contains("{1}", Texts.T(key));
                Assert.Contains("{2}", Texts.T(key));
            }
        }
    }

    [Fact]
    public void EveryBundledPackCarriesTranslatedTextsWithTheRangePlaceholders()
    {
        foreach (string code in Texts.BundledPackCodes())
        {
            using System.IO.Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in Keys)
            {
                string value = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key} is empty");
                Assert.NotEqual(Texts.T(key), value); // genuinely translated, not the English text
                if (key.EndsWith("Hint", StringComparison.Ordinal))
                {
                    Assert.Contains("{0}", value);
                    Assert.Contains("{1}", value);
                    Assert.Contains("{2}", value);
                }
            }
        }
    }
}
