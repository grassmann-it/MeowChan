using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SkiaMemoryPolicyTests
{
    private static readonly (string Name, int Default, int Minimum, int Maximum, Func<Config, int> Get, Action<Config, int> Set)[] Settings =
    [
        (nameof(Config.SkiaResourceCacheMiB), Config.SkiaResourceCacheMiBDefault, Config.SkiaResourceCacheMiBMinimum, Config.SkiaResourceCacheMiBMaximum,
            config => config.SkiaResourceCacheMiB, (config, value) => config.SkiaResourceCacheMiB = value),
        (nameof(Config.SkiaFontCacheMiB), Config.SkiaFontCacheMiBDefault, Config.SkiaFontCacheMiBMinimum, Config.SkiaFontCacheMiBMaximum,
            config => config.SkiaFontCacheMiB, (config, value) => config.SkiaFontCacheMiB = value),
    ];

    [Fact]
    public void SkiaCacheSettingsHavePlannedDefaultsRangesAndSurviveCopyCloneAndTransfer()
    {
        Assert.Equal((16, 4, 256), (Config.SkiaResourceCacheMiBDefault, Config.SkiaResourceCacheMiBMinimum, Config.SkiaResourceCacheMiBMaximum));
        Assert.Equal((2, 1, 64), (Config.SkiaFontCacheMiBDefault, Config.SkiaFontCacheMiBMinimum, Config.SkiaFontCacheMiBMaximum));

        foreach (var setting in Settings)
        {
            Assert.Equal(setting.Default, setting.Get(JsonSerializer.Deserialize<Config>("{}")!));
            Assert.Equal(setting.Default, setting.Get(new Config()));

            foreach (int value in new[] { setting.Minimum, setting.Maximum, setting.Default + 1 })
            {
                Config original = new();
                setting.Set(original, value);
                original.Validate();
                Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
                Config applied = new();
                applied.CopySettingsFieldsFrom(imported);
                Config copied = new();
                copied.CopyFrom(applied);
                foreach (Config copy in new[] { imported, applied, copied, copied.Clone() })
                    Assert.Equal(value, setting.Get(copy));
            }

            foreach ((int invalid, int clamped) in new[] { (setting.Minimum - 1, setting.Minimum), (setting.Maximum + 1, setting.Maximum), (int.MinValue, setting.Minimum) })
            {
                Config draft = new();
                setting.Set(draft, invalid);
                Assert.Equal(setting.Name, Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);
                Config loaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(draft))!;
                Assert.Equal(clamped, setting.Get(loaded));
                loaded.Validate();
            }
        }
    }

    [Fact]
    public void ApplyClampsAndUpdatesSkiaNativeResourceAndFontLimits()
    {
        long previousResource = SKGraphics.GetResourceCacheTotalByteLimit();
        long previousFont = SKGraphics.GetFontCacheLimit();
        try
        {
            SkiaMemoryPolicy.Apply(12, 4);
            Assert.Equal(12L * SkiaMemoryPolicy.BytesPerMiB, SkiaMemoryPolicy.AppliedResourceCacheBytes);
            Assert.Equal(4L * SkiaMemoryPolicy.BytesPerMiB, SkiaMemoryPolicy.AppliedFontCacheBytes);
            Assert.Equal(12L * SkiaMemoryPolicy.BytesPerMiB, SKGraphics.GetResourceCacheTotalByteLimit());
            Assert.Equal(4L * SkiaMemoryPolicy.BytesPerMiB, SKGraphics.GetFontCacheLimit());

            SkiaMemoryPolicy.Apply(0, 999);
            Assert.Equal(Config.SkiaResourceCacheMiBMinimum * SkiaMemoryPolicy.BytesPerMiB, SkiaMemoryPolicy.AppliedResourceCacheBytes);
            Assert.Equal(Config.SkiaFontCacheMiBMaximum * SkiaMemoryPolicy.BytesPerMiB, SkiaMemoryPolicy.AppliedFontCacheBytes);
            Assert.Equal(Config.SkiaResourceCacheMiBMinimum * SkiaMemoryPolicy.BytesPerMiB, SKGraphics.GetResourceCacheTotalByteLimit());
            Assert.Equal(Config.SkiaFontCacheMiBMaximum * SkiaMemoryPolicy.BytesPerMiB, SKGraphics.GetFontCacheLimit());
        }
        finally
        {
            SKGraphics.SetResourceCacheTotalByteLimit(previousResource);
            SKGraphics.SetFontCacheLimit(previousFont);
        }
    }

    [Fact]
    public void HiddenMemoryTrimPurgesSkiaCachesBeforeTrimmingNativeHeapAndPostBurstSkipsPurge()
    {
        List<string> order = [];
        HiddenMemoryTrim.Run(() => true, () => order.Add("skia"), () => order.Add("malloc_trim"));
        Assert.Equal(["skia", "malloc_trim"], order);

        long purgesBefore = SkiaMemoryPolicy.PurgeRuns;
        long hiddenBefore = HiddenMemoryTrim.Runs;
        Assert.True(HiddenMemoryTrim.Run(() => true));
        Assert.Equal(purgesBefore + 1, SkiaMemoryPolicy.PurgeRuns);
        Assert.Equal(hiddenBefore + 1, HiddenMemoryTrim.Runs);

        long purgesAfterHidden = SkiaMemoryPolicy.PurgeRuns;
        HiddenMemoryTrim.RunPostBurstTrim();
        Assert.Equal(purgesAfterHidden, SkiaMemoryPolicy.PurgeRuns);
    }

    [Fact]
    public void SettingsEditorShowsValidatesSavesAndResetsSkiaCacheLimits() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        Config? saved = null;
        Config config = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            SkiaResourceCacheMiB = 64,
            SkiaFontCacheMiB = 8
        };
        SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            NumericUpDown resourceInput = FindNumber(editor, nameof(Config.SkiaResourceCacheMiB) + "Input");
            NumericUpDown fontInput = FindNumber(editor, nameof(Config.SkiaFontCacheMiB) + "Input");
            Assert.Equal((4m, 256m, (decimal?)64m), (resourceInput.Minimum, resourceInput.Maximum, resourceInput.Value));
            Assert.Equal((1m, 64m, (decimal?)8m), (fontInput.Minimum, fontInput.Maximum, fontInput.Value));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(resourceInput)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(fontInput)));

            resourceInput.Text = "257";
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            ResetRow(editor, resourceInput);
            ResetRow(editor, fontInput);
            Assert.Equal((decimal)Config.SkiaResourceCacheMiBDefault, resourceInput.Value);
            Assert.Equal((decimal)Config.SkiaFontCacheMiBDefault, fontInput.Value);

            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the Skia cache limits to save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Config committed = Assert.IsType<Config>(saved);
            Assert.Equal(Config.SkiaResourceCacheMiBDefault, committed.SkiaResourceCacheMiB);
            Assert.Equal(Config.SkiaFontCacheMiBDefault, committed.SkiaFontCacheMiB);
        }
        finally { editor.EndLifetime(); }
    });

    [Fact]
    public void SkiaCacheTextsExistInBuiltInCatalogsAndAllBundledLanguagePacks()
    {
        string[] keys =
        [
            "budgets.skiaResourceCacheMiB",
            "budgets.skiaResourceCacheMiBHint",
            "budgets.skiaFontCacheMiB",
            "budgets.skiaFontCacheMiBHint"
        ];

        foreach (string key in keys)
        {
            string english = BuiltInCatalog.English[key];
            string german = BuiltInCatalog.German[key];
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.False(string.IsNullOrWhiteSpace(german));
            Assert.Contains(BackgroundPolicyCatalog.Entries, entry => entry.Key == key);
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                AssertFormat(english);
                AssertFormat(german);
            }
        }

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                string value = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(value), code + "/" + key);
                Assert.NotEqual(BuiltInCatalog.English[key], value);
                if (key.EndsWith("Hint", StringComparison.Ordinal)) AssertFormat(value);
            }
        }

        static void AssertFormat(string template)
        {
            Assert.Contains("{0}", template);
            Assert.Contains("{1}", template);
            Assert.Contains("{2}", template);
            string formatted = string.Format(CultureInfo.InvariantCulture, template, 16, 4, 256);
            Assert.Contains("16", formatted);
            Assert.Contains("4", formatted);
            Assert.Contains("256", formatted);
        }
    }

    private static NumericUpDown FindNumber(SettingsEditor editor, string automationId) =>
        Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
            control => AutomationProperties.GetAutomationId(control) == automationId);

    private static void ResetRow(SettingsEditor editor, Control input) =>
        editor.ComposeRowMenu(input)!.ToModel().Entries
            .Single(entry => entry.CommandId == "settings.reset-default").Invoke!();

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
