using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

public sealed class WindowMaterialTests
{
    [Theory]
    [InlineData("Off", "Windows", "None")]
    [InlineData("Automatic", "Windows", "Mica,AcrylicBlur,Blur,Transparent,None")]
    [InlineData("Mica", "Windows", "Mica,AcrylicBlur,Blur,Transparent,None")]
    [InlineData("MicaAlt", "Windows", "Mica,AcrylicBlur,Blur,Transparent,None")]
    [InlineData("Acrylic", "Windows", "AcrylicBlur,Blur,Transparent,None")]
    [InlineData("Blur", "Windows", "Blur,Transparent,None")]
    [InlineData("Transparent", "Windows", "Transparent,None")]
    [InlineData("Automatic", "Mac", "AcrylicBlur,Transparent,None")]
    [InlineData("Blur", "Mac", "AcrylicBlur,Transparent,None")]
    [InlineData("Transparent", "Mac", "Transparent,None")]
    [InlineData("MicaAlt", "Linux", "Blur,Transparent,None")]
    [InlineData("Acrylic", "Linux", "Blur,Transparent,None")]
    [InlineData("Automatic", "Other", "Transparent,None")]
    public void OrderedHintsAndVideoOverride(string mode, string platform, string expected)
    {
        var requested = Enum.Parse<WindowMaterialMode>(mode);
        var system = Enum.Parse<WindowMaterialPlatform>(platform);
        Assert.Equal(expected, string.Join(",", WindowMaterialPolicy.Hints(requested, system, hasVideo: false)));
        Assert.Equal(WindowTransparencyLevel.None, Assert.Single(WindowMaterialPolicy.Hints(requested, system, hasVideo: true)));
    }

    [Fact]
    public void ActualLevelDistinguishesUnavailableMicaAltAndNativeMacBlur()
    {
        Assert.False(WindowMaterialPolicy.IsFallback(WindowMaterialMode.Mica, WindowMaterialPlatform.Windows, WindowTransparencyLevel.Mica));
        Assert.True(WindowMaterialPolicy.IsFallback(WindowMaterialMode.MicaAlt, WindowMaterialPlatform.Windows, WindowTransparencyLevel.Mica));
        Assert.False(WindowMaterialPolicy.IsFallback(WindowMaterialMode.Blur, WindowMaterialPlatform.Mac, WindowTransparencyLevel.AcrylicBlur));
        Assert.True(WindowMaterialPolicy.IsFallback(WindowMaterialMode.Acrylic, WindowMaterialPlatform.Mac, WindowTransparencyLevel.AcrylicBlur));
        Assert.True(WindowMaterialPolicy.IsFallback(WindowMaterialMode.Automatic, WindowMaterialPlatform.Linux, WindowTransparencyLevel.Transparent));
        Assert.True(WindowMaterialPolicy.IsFallback(WindowMaterialMode.Transparent, WindowMaterialPlatform.Linux, WindowTransparencyLevel.None));
        Assert.False(WindowMaterialPolicy.IsTranslucent(WindowTransparencyLevel.None));
    }

    [Fact]
    public void TintChangesShellColorNotContentOpacity()
    {
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, 30);
        Assert.Equal(Color.FromArgb(204, 60, 30, 0), WindowMaterialPolicy.ShellTint(Colors.Black, Color.FromRgb(200, 100, 0), settings));
        Assert.Equal(Colors.Black, WindowMaterialPolicy.ShellTint(Colors.Black, Colors.Red, settings with { Tint = 0, Opacity = 100 }));
    }

    [Theory]
    [InlineData("{}", "Off", 90, 8)]
    [InlineData("""{"WindowMaterial":" micaALT ","WindowMaterialOpacity":0,"WindowMaterialTint":999}""", "MicaAlt", 80, 30)]
    [InlineData("""{"WindowMaterial":"2","WindowMaterialOpacity":101,"WindowMaterialTint":-1}""", "Off", 100, 0)]
    [InlineData("""{"WindowMaterial":{},"WindowMaterialOpacity":null,"WindowMaterialTint":"15","VideoVolume":59}""", "Off", 90, 8)]
    public void ConfigDefaultsAndNormalizesWithoutInvalidatingTheProfile(string json, string mode, int opacity, int tint)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(mode, config.WindowMaterial);
        Assert.Equal(opacity, config.WindowMaterialOpacity);
        Assert.Equal(tint, config.WindowMaterialTint);
        if (json.Contains("VideoVolume", StringComparison.Ordinal)) Assert.Equal(59, config.VideoVolume);
    }

    [Fact]
    public void MaterialSurvivesAllConfigCopiesAndPortableExport()
    {
        var expected = new WindowMaterialPreferences(WindowMaterialMode.Blur, 87, 12);
        Config source = new();
        expected.ApplyTo(source);
        Config fullCopy = new(), settingsCopy = new();
        fullCopy.CopyFrom(source);
        settingsCopy.CopySettingsFieldsFrom(source);
        Config serialized = JsonSerializer.Deserialize(JsonSerializer.Serialize(source, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Config portable = SettingsTransfer.Export(source, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
        foreach (Config copy in new[] { source.Clone(), fullCopy, settingsCopy, serialized, portable })
            Assert.Equal(expected, WindowMaterialPreferences.FromConfig(copy));
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryWindowMaterialTextIsTranslatedInEachPack(string code)
    {
        using Stream stream = Texts.OpenBundledPack(code)!;
        using JsonDocument pack = JsonDocument.Parse(stream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        var keys = BuiltInCatalog.English.Keys.Where(key => key.StartsWith(WindowMaterialTexts.Prefix, StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            Assert.NotEqual(BuiltInCatalog.English[key], strings.GetProperty(key).GetString());
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        }
    }
}

[Collection("Gallery viewer construction")]
public sealed class WindowMaterialEditorTests
{
    [Fact]
    public void DraftIsLiveWithoutMutatingConfigAndSurvivesLocalizationUntilDiscarded() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            Config config = new() { WindowMaterial = "Blur", WindowMaterialOpacity = 87, WindowMaterialTint = 12 };
            using SettingsEditor editor = new(config) { IsAvailable = true };
            int changes = 0;
            editor.WindowMaterialDraftChanged += () => changes++;
            editor.SelectedWindowMaterial = editor.WindowMaterialChoices.Single(choice => choice.Value == "MicaAlt");
            editor.WindowMaterialOpacity = 95;
            editor.WindowMaterialTint = 20;
            Assert.Equal(3, changes);
            Assert.True(editor.HasUnsavedChanges);
            Assert.Equal("Blur", config.WindowMaterial);
            editor.ShowWindowMaterialLevel(WindowTransparencyLevel.Transparent, hasVideo: false);
            Assert.Equal("Active: Transparent (fallback)", editor.WindowMaterialStatus);
            editor.ShowWindowMaterialLevel(WindowTransparencyLevel.Transparent, hasVideo: true);
            Assert.Equal("Opaque for video · Avalonia reports: Transparent", editor.WindowMaterialStatus);

            Texts.SetLanguage("de");
            Assert.Equal(3, changes);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.MicaAlt, 95, 20), editor.WindowMaterialDraft);
            Assert.Contains("Für Video deckend", editor.WindowMaterialStatus);
            editor.CancelChanges();
            Assert.Equal(WindowMaterialPreferences.FromConfig(config), editor.WindowMaterialDraft);
            Assert.False(editor.HasUnsavedChanges);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal(WindowMaterialPreferences.FromConfig(new Config()), editor.WindowMaterialDraft);
        }
        finally { Texts.Initialize(); Texts.SetLanguage("en"); }
    });
}
