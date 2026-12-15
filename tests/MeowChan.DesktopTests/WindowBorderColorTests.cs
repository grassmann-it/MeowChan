using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WindowBorderColorTests
{
    [Theory]
    [InlineData(false, 26100, false)]
    [InlineData(true, 19045, false)]
    [InlineData(true, 21999, false)]
    [InlineData(true, 22000, true)]
    [InlineData(true, 26100, true)]
    public void NativeBorderIsOnlyAvailableOnWindows11(bool windows, int build, bool expected) =>
        Assert.Equal(expected, WindowBorderColorPreference.IsSupported(windows, build));

    [Theory]
    [InlineData("Standard", true, 0xFFFFFFFFu)]
    [InlineData("Standard", false, 0xFFFFFFFFu)]
    [InlineData("Accent", true, 0x00563412u)]
    [InlineData("Accent", false, 0xFFFFFFFFu)]
    [InlineData("None", true, 0xFFFFFFFEu)]
    [InlineData("None", false, 0xFFFFFFFEu)]
    public void FocusChangesOnlyAccentAndWindowsColorrefHasBgrOrder(string preference, bool active, uint expected) =>
        Assert.Equal(expected, WindowBorderColorPreference.Resolve(preference, active, Color.FromArgb(128, 0x12, 0x34, 0x56),
            fullscreen: false, highContrast: false, suppressOnBatteryOrRemote: true, onBatteryOrSaver: false, remote: false));

    [Theory]
    [InlineData(true, false, false, false, false, 0xFFFFFFFFu)] // fullscreen
    [InlineData(false, true, false, false, false, 0xFFFFFFFFu)] // high contrast
    [InlineData(false, false, true, true, false, 0xFFFFFFFFu)] // battery/energy saver
    [InlineData(false, false, true, false, true, 0xFFFFFFFFu)] // RDP
    [InlineData(false, false, false, true, true, 0xFFFFFFFEu)] // explicitly allow effects
    public void SuppressionRestoresTheSystemBorderEvenForNone(bool fullscreen, bool highContrast,
        bool suppressOnBatteryOrRemote, bool onBatteryOrSaver, bool remote, uint expected) =>
        Assert.Equal(expected, WindowBorderColorPreference.Resolve("None", true, Colors.Purple,
            fullscreen, highContrast, suppressOnBatteryOrRemote, onBatteryOrSaver, remote));

    [Fact]
    public void OlderProfilesDefaultToStandardAndToSuppressingEffects()
    {
        Config config = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal("Standard", config.WindowBorderColor);
        Assert.True(config.DisableEffectsOnBatteryOrRdp);
        config.WindowBorderColor = "unknown";
        Assert.Equal("Standard", config.WindowBorderColor);
    }

    [Theory]
    [InlineData(" accent ", "Accent")]
    [InlineData("none", "None")]
    public void ProfileValuesSurviveCloneLiveSettingsApplyAndPortableExport(string value, string expected)
    {
        Config config = JsonSerializer.Deserialize($$"""
            { "WindowBorderColor": "{{value}}", "DisableEffectsOnBatteryOrRemoteDesktop": false }
            """, ConfigJsonContext.Default.Config)!;
        Config copy = new();
        copy.CopyFrom(config.Clone());
        Config saved = new();
        saved.CopySettingsFieldsFrom(copy);
        Config portable = JsonSerializer.Deserialize(SettingsTransfer.Export(saved).ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(expected, portable.WindowBorderColor);
        Assert.False(portable.DisableEffectsOnBatteryOrRdp);
    }

    [Theory]
    [InlineData("""{"DisableEffectsOnBatteryOrRemoteDesktop":false}""", false)]
    [InlineData("""{"DisableEffectsOnBatteryOrRemoteDesktop":false,"DisableEffectsOnBatteryOrRdp":true}""", true)]
    [InlineData("""{"DisableEffectsOnBatteryOrRdp":true,"DisableEffectsOnBatteryOrRemoteDesktop":false}""", true)]
    public void TheSharedSettingTakesPrecedenceAndTheLegacyKeyIsReadOnly(string json, bool expected)
    {
        Config profile = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(json).Settings);
        Assert.Equal(expected, profile.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(expected, imported.DisableEffectsOnBatteryOrRdp);
        Assert.DoesNotContain("DisableEffectsOnBatteryOrRemoteDesktop", JsonSerializer.Serialize(profile, ConfigJsonContext.Default.Config));
        Assert.False(SettingsTransfer.Export(imported).ContainsKey("DisableEffectsOnBatteryOrRemoteDesktop"));
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryBundledLocaleHasAllEffectsTexts(string code)
    {
        using Stream? pack = Texts.OpenBundledPack(code);
        Assert.NotNull(pack);
        using JsonDocument document = JsonDocument.Parse(pack);
        JsonElement strings = document.RootElement.GetProperty("strings");
        var keys = BuiltInCatalog.English.Keys.Where(key => key.StartsWith("settings.effects.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(keys);
        Assert.All(keys, key =>
        {
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
            Assert.True(strings.TryGetProperty(key, out JsonElement text), $"Missing {code}/{key}");
            Assert.False(string.IsNullOrWhiteSpace(text.GetString()));
        });
    }

    [Fact]
    public void EffectsChoicesHaveAnAvailabilityReasonAndKeepTheirDraftOnLanguageChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Texts.Initialize();
        Texts.SetLanguage("en");
        Config config = new() { DownloadPath = profile.Path, WindowBorderColor = "Accent" };
        using SettingsEditor editor = new(config) { IsAvailable = true };
        Window window = new() { Content = editor };
        try
        {
            // No native Windows HWND on the headless backend, even on Win11.
            WindowsShellBorderColor.Apply(window, config);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox input = editor.FindControl<ComboBox>("WindowBorderColorInput")!;
            Assert.Equal(WindowsShellBorderColor.IsSupported, input.IsEnabled);
            if (!input.IsEnabled) Assert.Equal(Texts.T("settings.effects.borderUnavailable"), editor.WindowBorderColorHint);
            Assert.Equal("Accent", editor.SelectedWindowBorderColor?.Value);

            input.SelectedItem = editor.WindowBorderColorChoices.Single(choice => choice.Value == "None");
            editor.DisableEffectsOnBatteryOrRdp = false;
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("None", editor.SelectedWindowBorderColor?.Value);
            Assert.Equal("Keine", editor.SelectedWindowBorderColor?.Label);
            Assert.False(editor.DisableEffectsOnBatteryOrRdp);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal("Standard", editor.SelectedWindowBorderColor?.Value);
            Assert.True(editor.DisableEffectsOnBatteryOrRdp);
            Assert.Equal("Accent", config.WindowBorderColor);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });
}
