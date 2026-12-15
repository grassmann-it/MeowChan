using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class UserThemeLibraryTests
{
    private static readonly TimeSpan HostTimeout = TimeSpan.FromSeconds(15);

    private static ThemeColorOverrides BuiltInColors() => ThemeColorOverrides.Create(
        [new("Workspace.Accent", "#234567")], [new("Workspace.Accent", "#ABCDEF")]);

    private static UserTheme Add(Config config, string name, ThemeTokenTheme @base, ThemeColorOverrides overrides)
    {
        Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd(name, @base, overrides, out UserThemeLibrary saved, out UserTheme? theme));
        config.UserThemes = saved;
        return Assert.IsType<UserTheme>(theme);
    }

    [Fact]
    public void NamedThemesAreIndependentOfEachOtherAndOfBothBuiltInPalettes()
    {
        ThemeColorOverrides builtIn = BuiltInColors();
        Config config = new() { ThemeOverrides = builtIn };
        UserTheme night = Add(config, " Storm ", ThemeTokenTheme.Dark, config.EffectiveThemeOverrides);
        UserTheme day = Add(config, "Tea", ThemeTokenTheme.Light, config.EffectiveThemeOverrides);

        Assert.Equal("Storm", night.Name);
        Assert.NotEqual(night.Id, day.Id);
        Assert.Empty(night.Overrides.Light);
        Assert.Empty(day.Overrides.Dark);
        Assert.Equal(UserThemeError.DuplicateName, config.UserThemes.ValidateName(" sTORM "));
        Assert.Equal(UserThemeError.InvalidName, config.UserThemes.ValidateName("\n "));
        Assert.Equal(UserThemeError.InvalidName, config.UserThemes.ValidateName("Two\u2028lines"));
        Assert.Equal(UserThemeError.InvalidName, config.UserThemes.ValidateName("Broken \uD800"));
        Assert.Equal(UserThemeError.DuplicateName, config.UserThemes.TryAdd("TEA", ThemeTokenTheme.Dark, builtIn,
            out UserThemeLibrary unchanged, out UserTheme? duplicate));
        Assert.Same(config.UserThemes, unchanged);
        Assert.Null(duplicate);

        config.Theme = day.Preference;
        Assert.Equal(ThemeVariant.Light, ThemePreference.Variant(config));
        Assert.Equal(day.Overrides, config.EffectiveThemeOverrides);
        config.Theme = night.Preference;
        Assert.Equal(ThemeVariant.Dark, ThemePreference.Variant(config));
        Assert.Equal(night.Overrides, config.EffectiveThemeOverrides);

        Config draft = config.Clone();
        draft.UserThemes = draft.UserThemes.Update(night, ThemeColorOverrides.Empty);
        Assert.Equal(night.Id, draft.ActiveUserTheme?.Id);
        Assert.True(draft.EffectiveThemeOverrides.IsEmpty);
        Assert.Equal(night.Overrides, config.EffectiveThemeOverrides);
        Assert.Equal(day, draft.UserThemes.Find(day.Preference));

        config.CopySettingsFieldsFrom(draft);
        Assert.True(config.EffectiveThemeOverrides.IsEmpty);
        config.Theme = "Light";
        Assert.Equal(builtIn, config.EffectiveThemeOverrides);
        config.Theme = "Dark";
        Assert.Equal(builtIn, config.EffectiveThemeOverrides);

        draft.UserThemes = draft.UserThemes.Remove(night);
        Assert.Null(draft.ActiveUserTheme);
        Assert.Equal("Dark", draft.Theme);
        Assert.Equal(builtIn, draft.EffectiveThemeOverrides);
        Assert.Equal(day, Assert.Single(draft.UserThemes.Themes));
    }

    [Fact]
    public void BothNamedThemesAndActiveIdSurviveSaveLoadCopiesAndPortableSettings()
    {
        using TempDirectory directory = new();
        Config source = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"), VideoVolume = 37, ThemeOverrides = BuiltInColors()
        };
        UserTheme night = Add(source, "Storm", ThemeTokenTheme.Dark, source.ThemeOverrides);
        UserTheme day = Add(source, "猫 🐈", ThemeTokenTheme.Light, source.ThemeOverrides);
        source.Theme = day.Preference.ToUpperInvariant();

        Config copied = new();
        copied.CopyFrom(source.Clone());
        copied.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Config imported = JsonSerializer.Deserialize(SettingsTransfer.Export(copied, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        foreach (Config candidate in new[] { source, copied, loaded, imported })
        {
            Assert.Null(candidate.LoadWarning);
            Assert.Equal(37, candidate.VideoVolume);
            Assert.Equal(day.Preference, candidate.Theme);
            Assert.Equal(day, candidate.ActiveUserTheme);
            Assert.Equal(day.Overrides, candidate.EffectiveThemeOverrides);
            Assert.Equal(new[] { night, day }, candidate.UserThemes.Themes);
            Assert.Equal(source.ThemeOverrides, candidate.ThemeOverrides);
        }
    }

    [Fact]
    public void LibrariesWithMoreThanSixtyFourThemesRoundTripWithoutDroppingEntries()
    {
        using TempDirectory directory = new();
        Config source = new() { DownloadPath = Path.Combine(directory.Path, "media") };
        ThemeColorOverrides colors = BuiltInColors();
        const int themeCount = 83;
        for (int i = 0; i < themeCount; i++)
            Add(source, $"Theme {i}", i % 2 == 0 ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light, colors);
        source.Theme = source.UserThemes.Themes[^1].Preference;

        source.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);

        Assert.Null(loaded.LoadWarning);
        Assert.Equal(themeCount, loaded.UserThemes.Themes.Length);
        Assert.Equal(source.UserThemes.Themes.ToArray(), loaded.UserThemes.Themes.ToArray());
        Assert.Equal(source.Theme, loaded.Theme);
        Assert.Equal(source.ActiveUserTheme, loaded.ActiveUserTheme);
    }

    [Fact]
    public void SwitchingPalettesRestoresBuiltInColorsEvenWhenTheVariantStaysDark() => BooruComponentDispatcher.Run(() =>
    {
        const string accent = "Workspace.Accent";
        ThemeRuntimeHost host = new(new ResourceDictionary(), ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        Config config = new() { ThemeOverrides = ThemeColorOverrides.Create(null, [new(accent, "#6DC793")]) };
        UserTheme night = Add(config, "Storm", ThemeTokenTheme.Dark, ThemeColorOverrides.Create(null, [new(accent, "#4CC38A")]));

        string Apply()
        {
            Assert.True(host.ApplyOverrides(config.EffectiveThemeOverrides).Accepted);
            return ThemePalette.Hex(host.Current(ThemeTokenTheme.Dark)!.Colors[accent]);
        }

        Assert.Equal("#6DC793", Apply());
        config.Theme = night.Preference;
        Assert.Equal(ThemeVariant.Dark, ThemePreference.Variant(config));
        Assert.Equal("#4CC38A", Apply());
        config.Theme = "Dark";
        Assert.Equal(ThemeVariant.Dark, ThemePreference.Variant(config));
        Assert.Equal("#6DC793", Apply());
    });

    [Fact]
    public void DamagedLibraryKeepsValidThemesAndAStaleSelectionFallsBackToDark()
    {
        Config source = new() { ThemeOverrides = BuiltInColors(), VideoVolume = 41 };
        UserTheme night = Add(source, "Storm", ThemeTokenTheme.Dark, source.ThemeOverrides);
        UserTheme day = Add(source, "Tea", ThemeTokenTheme.Light, source.ThemeOverrides);
        source.Theme = night.Preference;
        JsonObject document = JsonSerializer.SerializeToNode(source, ConfigJsonContext.Default.Config)!.AsObject();
        JsonArray library = document[nameof(Config.UserThemes)]!.AsArray();
        library[0]!["Base"] = "System";
        library[1]!["Seeds"]!["Workspace.Scrim"] = "#00000000";
        library.Add(library[1]!.DeepClone());
        library.Add(42);

        Config loaded = JsonSerializer.Deserialize(document.ToJsonString(), ConfigJsonContext.Default.Config)!;

        Assert.Equal(41, loaded.VideoVolume);
        Assert.Equal("Dark", loaded.Theme);
        Assert.Null(loaded.ActiveUserTheme);
        Assert.Equal(source.ThemeOverrides, loaded.EffectiveThemeOverrides);
        Assert.Equal(day, Assert.Single(loaded.UserThemes.Themes));
    }

    [Fact]
    public void ApplyingAnOlderUnrelatedSettingsDraftKeepsTheNewLibraryColorsAndSelection() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory directory = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(directory.Path, "media") }.SaveConfig(directory.Path);
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(HostTimeout);
        Config unrelated = host.Config.Clone();
        unrelated.ShowBoardAdmissionWizard = !unrelated.ShowBoardAdmissionWizard;
        Config changed = host.Config.Clone();
        changed.ThemeOverrides = BuiltInColors();
        UserTheme theme = Add(changed, "Tea", ThemeTokenTheme.Light, changed.ThemeOverrides);
        changed.Theme = theme.Preference;

        await host.ApplySettingsAsync(changed).WaitAsync(HostTimeout);
        await host.ApplySettingsAsync(unrelated).WaitAsync(HostTimeout);

        foreach (Config saved in new[] { host.Config, Config.LoadConfig(directory.Path) })
        {
            Assert.Equal(unrelated.ShowBoardAdmissionWizard, saved.ShowBoardAdmissionWizard);
            Assert.Equal(changed.ThemeOverrides, saved.ThemeOverrides);
            Assert.Equal(theme, Assert.Single(saved.UserThemes.Themes));
            Assert.Equal(theme, saved.ActiveUserTheme);
        }
    });

    [Fact]
    public void OlderThemeDraftsCanEditDifferentEntriesButCannotOverwriteTheSameSavedTheme() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory directory = new();
        Config initial = new() { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(directory.Path, "media") };
        UserTheme day = Add(initial, "Tea", ThemeTokenTheme.Light, ThemeColorOverrides.Empty);
        UserTheme night = Add(initial, "Storm", ThemeTokenTheme.Dark, ThemeColorOverrides.Empty);
        initial.Theme = day.Preference;
        initial.SaveConfig(directory.Path);
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(HostTimeout);

        ThemeColorOverrides colors = BuiltInColors();
        Config dayEdit = host.Config.Clone();
        dayEdit.UserThemes = dayEdit.UserThemes.Update(day, colors);
        Config nightEdit = host.Config.Clone();
        nightEdit.UserThemes = nightEdit.UserThemes.Update(night, colors);
        nightEdit.Theme = night.Preference;
        Config conflict = host.Config.Clone();
        conflict.UserThemes = conflict.UserThemes.Update(day, ThemeColorOverrides.Create([new("Workspace.Accent", "#1C5C36")], null));

        await host.ApplySettingsAsync(dayEdit).WaitAsync(HostTimeout);
        await host.ApplySettingsAsync(nightEdit).WaitAsync(HostTimeout);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ApplySettingsAsync(conflict).WaitAsync(HostTimeout));

        Config saved = Config.LoadConfig(directory.Path);
        Assert.Equal(dayEdit.UserThemes.Find(day.Preference), saved.UserThemes.Find(day.Preference));
        Assert.Equal(nightEdit.UserThemes.Find(night.Preference), saved.ActiveUserTheme);
        Assert.Equal(night.Preference, host.Config.Theme);
    });
}
