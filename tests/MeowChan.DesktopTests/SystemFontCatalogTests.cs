using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-23b: installed-font catalog, "System font" resolution per platform (macOS Helvetica trap), only-the-primary-head rule,
// lazy catalog loading and the texts of the three pickers in every language pack. Rendering is smoke/hardware evidence.
[Collection("Localization")]
public sealed class SystemFontCatalogTests
{
    private static readonly string[] FontKeys =
    [
        "settings.font.default", "settings.font.system", "settings.font.ui", "settings.font.uiHint", "settings.font.reading",
        "settings.font.readingHint", "settings.font.mono", "settings.font.monoHint", "settings.font.note"
    ];

    [Fact]
    public void TheCatalogIsSortedDistinctAndWithoutNamesTheProfileCannotStore()
    {
        IReadOnlyList<string> names = SystemFontCatalog.Normalize(
        [
            "Zeta", "alpha", "Alpha", " Beta ", null, "", ".SF NS", "@Hidden", "Bad,Name", "Bad:Name", "Bad/Name", "Bad\u0007Name",
            "Bad\u2028Name", "Bad\u2029Name",
            new string('x', PersonalAppearance.FontFamilyMaxLength + 1), "Gamma"
        ]);
        Assert.Equal(["alpha", "Beta", "Gamma", "Zeta"], names);
    }

    [Fact]
    public void TheCatalogNeverListsMoreThanItsCap()
    {
        string[] installed = Enumerable.Range(0, 5000).Select(i => "Font " + i.ToString("D5")).Reverse().ToArray();
        IReadOnlyList<string> names = SystemFontCatalog.Normalize(installed);
        Assert.Equal(2048, names.Count);
        Assert.Equal("Font 00000", names[0]);
        Assert.Equal(512, SystemFontCatalog.Normalize(installed, 512).Count);
        Assert.Equal(128, SystemFontCatalog.Normalize(installed, 0).Count);
        Assert.Equal(4096, SystemFontCatalog.Normalize(installed, int.MaxValue).Count);
    }

    [Fact]
    public void TheSystemChoiceIsStorableButCanNeverBeARealFamilyName()
    {
        Assert.False(SystemFontCatalog.IsPickableName(SystemFontCatalog.SystemChoice));
        Assert.True(SystemFontCatalog.IsSystemChoice(SystemFontCatalog.SystemChoice));
        Assert.False(SystemFontCatalog.IsSystemChoice("Inter"));
        PersonalAppearance kept = new PersonalAppearance { UiFontFamily = SystemFontCatalog.SystemChoice, MonoFontFamily = "Fira Code" }.Normalize();
        Assert.Equal(SystemFontCatalog.SystemChoice, kept.UiFontFamily);
        Assert.Equal("Fira Code", kept.MonoFontFamily);
        Assert.True(kept.Has(PersonalAppearanceArea.Font));
    }

    [Fact]
    public void TheHelveticaTrapIsRejectedAndTheSystemFontNameIsAccepted()
    {
        Assert.True(SystemFontCatalog.IsSilentSubstitute("SF Pro", "Helvetica"));
        Assert.True(SystemFontCatalog.IsSilentSubstitute(".AppleSystemUIFont", "Helvetica Neue"));
        Assert.True(SystemFontCatalog.IsSilentSubstitute("SF Pro", null));
        Assert.False(SystemFontCatalog.IsSilentSubstitute("Helvetica", "Helvetica"));
        Assert.False(SystemFontCatalog.IsSilentSubstitute(".AppleSystemUIFont", "SF Pro"));

        // Every macOS request falls back to Helvetica: nothing verifies, so the built-in head applies instead of Helvetica.
        IReadOnlyList<string> mac = SystemFontCatalog.SystemCandidates(FontSlot.Ui, ReaderFonts.FontPlatform.MacOS);
        Assert.Null(SystemFontCatalog.FirstVerified(mac, _ => "Helvetica"));
        // CoreText answers the system name with the SF face; the system name itself is the head.
        Assert.Equal(".AppleSystemUIFont", SystemFontCatalog.FirstVerified(mac, name => name == ".AppleSystemUIFont" ? "SF Pro" : "Helvetica"));
        // The system name is unknown but a named SF family exists.
        Assert.Equal("SF Pro Text", SystemFontCatalog.FirstVerified(mac, name => name == "SF Pro Text" ? "SF Pro Text" : "Helvetica"));
        Assert.Equal("SF Pro Text", SystemFontCatalog.FirstVerified(mac, name => name switch
        {
            ".AppleSystemUIFont" => throw new InvalidOperationException("Font manager failed"),
            "SF Pro Text" => "SF Pro Text",
            _ => "Helvetica"
        }));
        Assert.Null(SystemFontCatalog.FirstVerified(mac, _ => "Tahoma"));
    }

    [Fact]
    public void ANamedCandidateOnlyVerifiesWhenThePlatformAnsweredWithThatFamily()
    {
        IReadOnlyList<string> windows = SystemFontCatalog.SystemCandidates(FontSlot.Reading, ReaderFonts.FontPlatform.Windows);
        Assert.Equal(["Segoe UI Variable Text", "Segoe UI"], windows);
        Assert.Equal("Segoe UI", SystemFontCatalog.FirstVerified(windows, name => name == "Segoe UI" ? "segoe ui" : "Tahoma"));
        Assert.Null(SystemFontCatalog.FirstVerified(windows, _ => "Tahoma"));
    }

    [Theory]
    [InlineData("Linux")]
    [InlineData("Windows")]
    [InlineData("MacOS")]
    public void TheMonoSystemFontUsesThePlatformMonoList(string platformName)
    {
        ReaderFonts.FontPlatform platform = Enum.Parse<ReaderFonts.FontPlatform>(platformName);
        Assert.Equal(ReaderFonts.MonoFamilies(platform), SystemFontCatalog.SystemCandidates(FontSlot.Mono, platform));
    }

    [Theory]
    [InlineData("[Settings]\ngtk-font-name=Cantarell 11\n", "Cantarell")]
    [InlineData("[Settings]\ngtk-font-name = Noto Sans Bold Italic 10\n", "Noto Sans")]
    [InlineData("[Settings]\ngtk-font-name=\"Inter Variable 9.5\"\n", "Inter Variable")]
    [InlineData("[Settings]\n# gtk-font-name=Old 11\ngtk-font-name=Ubuntu Light 11\n", "Ubuntu")]
    [InlineData("[Other]\ngtk-font-name=Wrong 11\n", null)]
    [InlineData("[Settings]\ngtk-theme-name=Adwaita\n", null)]
    [InlineData("[Settings]\ngtk-font-name=Bad/Name 11\n", null)]
    [InlineData("", null)]
    public void GtkSettingsGiveTheBareFamily(string ini, string? expected) =>
        Assert.Equal(expected, SystemFontCatalog.FamilyFromGtkSettings(ini, "gtk-font-name"));

    [Theory]
    [InlineData("[General]\nfont=Noto Sans,10,-1,5,50,0,0,0,0,0\n", "font", "Noto Sans")]
    [InlineData("[General]\nfixed=Hack,10,-1,5,50,0,0,0,0,0\nfont=Oxygen,9\n", "fixed", "Hack")]
    [InlineData("[KDE]\nfont=Wrong,10\n", "font", null)]
    public void KdeGlobalsGiveTheFamilyBeforeTheFirstComma(string ini, string key, string? expected) =>
        Assert.Equal(expected, SystemFontCatalog.FamilyFromKdeGlobals(ini, key));

    [Fact]
    public void LinuxPrefersGtkFourThenGtkThreeThenKdeAndNeverReadsOutsideTheConfigHome()
    {
        string configHome = System.IO.Path.GetFullPath("font-config-fixture");
        string configPrefix = configHome + System.IO.Path.DirectorySeparatorChar;
        string gtkFour = System.IO.Path.Combine(configHome, "gtk-4.0", "settings.ini");
        Dictionary<string, string> files = new()
        {
            [gtkFour] = "[Settings]\ngtk-font-name=Four 10",
            [System.IO.Path.Combine(configHome, "gtk-3.0", "settings.ini")] = "[Settings]\ngtk-font-name=Three 10",
            [System.IO.Path.Combine(configHome, "kdeglobals")] = "[General]\nfont=Kde,10\nfixed=KdeMono,10"
        };
        List<string> read = [];
        string? Files(string path)
        {
            read.Add(path);
            return files.GetValueOrDefault(path);
        }

        IEnumerable<string> Ui() => SystemFontCatalog.LinuxCandidates(FontSlot.Ui, 64, () => "Default", configHome, Files);
        Assert.Equal(["Four", "Three", "Kde", "Default"], Ui());
        Assert.Equal("Kde", SystemFontCatalog.FirstVerified(Ui(), name => name == "Kde" ? name : "Substitute"));
        Assert.Equal("Default", SystemFontCatalog.FirstVerified(Ui(), name => name == "Default" ? name : "Substitute"));
        IEnumerable<string> mono = SystemFontCatalog.LinuxCandidates(FontSlot.Mono, 64, () => "Default", configHome, Files);
        Assert.Equal(ReaderFonts.MonoFamilies(ReaderFonts.FontPlatform.Linux).Prepend("KdeMono"), mono);
        Assert.Contains(gtkFour, read);

        files.Clear();
        Assert.Equal("Default", Assert.Single(SystemFontCatalog.LinuxCandidates(FontSlot.Reading, 64, () => "Default", configHome, Files)));
        Assert.All(read, path => Assert.StartsWith(configPrefix, System.IO.Path.GetFullPath(path), StringComparison.Ordinal));
    }

    [Fact]
    public void BothCatalogLimitsArePersistedClampedAndUsedForReading()
    {
        using TempDirectory temp = new();
        using TempDirectory fontConfig = new();
        string file = System.IO.Path.Combine(fontConfig.Path, "kdeglobals");
        string contents = "[General]\nfont=System,10\n" + new string(' ', 18 * 1024);
        File.WriteAllText(file, contents);
        var config = new Config { SystemFontFamilyLimit = 200, SystemFontConfigKiB = 24 };
        config.SaveConfig(temp.Path);
        Config saved = Config.LoadConfig(temp.Path);
        Assert.Equal(200, saved.SystemFontFamilyLimit);
        Assert.Equal(24, saved.PersonalDesignTokens.SystemFontConfigKiB);
        Assert.Equal(contents, SystemFontCatalog.ReadSmallFile(file, saved.SystemFontConfigKiB));
        saved.SystemFontConfigKiB = 0;
        saved.SystemFontFamilyLimit = int.MaxValue;
        Assert.Equal(16, saved.SystemFontConfigKiB);
        Assert.Equal(4096, saved.SystemFontFamilyLimit);
        Assert.Null(SystemFontCatalog.ReadSmallFile(file, saved.SystemFontConfigKiB));
    }

    [Fact]
    public void OnlyThePrimaryHeadIsReplacedAndTheChainStaysBehindIt()
    {
        Assert.Equal("Fira Code", ReaderFonts.ResolveFamilyHead("Fira Code", null, null, FontSlot.Mono));
        Assert.Equal("Theme Sans, Backup", ReaderFonts.ResolveFamilyHead(null, new ThemeFontReference("family", "Theme Sans", ["Backup"], null), null, FontSlot.Ui));
        Assert.Null(ReaderFonts.ResolveFamilyHead("Bad,Name", null, null, FontSlot.Ui));

        var resources = new Avalonia.Controls.ResourceDictionary();
        var defaults = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark).Tokens!.Typography;
        foreach (string language in new[] { "ja", "zh-Hans", "de" })
        {
            ReaderFonts.WriteThemeFamilies(resources, defaults with
            {
                UiFamilyHead = "Fira Sans", ReadingFamilyHead = "Source Serif", MonoFamilyHead = "Fira Code"
            }, language);
            Check(ReaderFonts.UiFamilyResource, "Fira Sans, " + ReaderFonts.UiFamily(language));
            Check(ReaderFonts.ReadingFamilyResource, "Source Serif, " + ReaderFonts.ReadingFamily(language));
            Check(ReaderFonts.MonoFamilyResource, "Fira Code, " + ReaderFonts.MonoFamily(language));
            ReaderFonts.WriteThemeFamilies(resources, defaults with
            {
                UiFamilyHead = null, ReadingFamilyHead = null, MonoFamilyHead = null
            }, language);
            Check(ReaderFonts.UiFamilyResource, ReaderFonts.UiFamily(language));
            Check(ReaderFonts.ReadingFamilyResource, ReaderFonts.ReadingFamily(language));
            Check(ReaderFonts.MonoFamilyResource, ReaderFonts.MonoFamily());
        }

        void Check(string key, string expected) =>
            Assert.Equal(new Avalonia.Media.FontFamily(expected).FamilyNames.ToArray(),
                Assert.IsType<Avalonia.Media.FontFamily>(resources[key]).FamilyNames.ToArray());

        Assert.Contains("FontSlot.Ui, fonts?.Head(theme, FontSlot.Ui), personal.SystemFontConfigKiB)",
            File.ReadAllText(Path("Desktop/Theming/ThemeTokenResolver.cs")));
    }

    [Fact]
    public void TheCatalogIsReadWhenAPickerOpensAndNotWhileTheDialogLoads()
    {
        string typography = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.Typography.cs"));
        string load = Section(typography, "private void LoadFontPickerDraft", "/// <summary>Language change");
        Assert.DoesNotContain("SystemFontCatalog.Families(", load);
        Assert.Contains("SystemFontCatalog.Families(limit)", Section(typography, "private void OnFontPickerDropDownOpened", "private void RebuildFontChoices"));
        string xaml = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.axaml"));
        foreach (string name in new[] { "UiFontInput", "ReadingFontInput", "MonoFontInput" })
        {
            int at = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(at > 0, name);
            Assert.Contains("DropDownOpened=\"OnFontPickerDropDownOpened\"", xaml[at..xaml.IndexOf('>', at)]);
        }
        foreach (string file in Directory.EnumerateFiles(Path("Desktop"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.EndsWith("SystemFontCatalog.cs", StringComparison.Ordinal) || file.EndsWith("SettingsEditor.Typography.cs", StringComparison.Ordinal)) continue;
            Assert.DoesNotContain("SystemFontCatalog.Families(", File.ReadAllText(file));
        }
    }

    [Fact]
    public void ThePickersAreWiredIntoSaveResetSearchAndTheDraftGuard()
    {
        Assert.Contains("candidate.PersonalAppearance = WithFontPickerDraft(", File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.DesignTokens.cs")));
        string effects = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.Effects.cs"));
        Assert.Contains("LoadFontPickerDraft(config)", effects);
        Assert.Contains("RefreshFontPickerTexts()", effects);
        string menu = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        foreach (string input in new[] { "UiFontInput", "ReadingFontInput", "MonoFontInput" })
            Assert.Contains($"Choice({input},", menu);
        string aliases = File.ReadAllText(Path("Desktop/Views/Settings/SettingsSearchAliases.cs"));
        foreach (string key in new[] { "UiFont", "ReadingFont", "MonoFont" })
            Assert.Contains($"[\"{key}\"]", aliases);
        string editor = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.axaml.cs"));
        Assert.Contains("bool rebindingChoice = _refreshingLanguageLabels &&", editor, StringComparison.Ordinal);
        Assert.Contains("(typeof(T) == typeof(SettingsChoice) || typeof(T) == typeof(LanguageInfo));", editor, StringComparison.Ordinal);
        string typography = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.Typography.cs"));
        Assert.Contains("public SettingsChoice? SelectedUiFont", typography, StringComparison.Ordinal);
        Assert.Contains("public SettingsChoice? SelectedReadingFont", typography, StringComparison.Ordinal);
        Assert.Contains("public SettingsChoice? SelectedMonoFont", typography, StringComparison.Ordinal);
        Assert.Contains("_refreshingLanguageLabels = true;", typography, StringComparison.Ordinal);
    }

    [Fact]
    public void LanguageSwitchKeepsFontChoicesAndCleanDraftState() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new()
        {
            PersonalAppearance = new PersonalAppearance
            {
                UiFontFamily = SystemFontCatalog.SystemChoice,
                ReadingFontFamily = "Draft Reading",
                MonoFontFamily = null
            }
        };
        using SettingsEditor editor = new(config);
        Dispatcher.UIThread.RunJobs();
        FieldInfo draftRevisionField = typeof(SettingsEditor).GetField("_draftRevision", BindingFlags.Instance | BindingFlags.NonPublic)!;
        long initialRevision = (long)draftRevisionField.GetValue(editor)!;

        string englishSystemLabel = Texts.T("settings.font.system");
        string englishDefaultLabel = Texts.T("settings.font.default");
        Assert.False(editor.HasUnsavedChanges);
        Assert.Null(editor.BusyStatusMessage);
        Assert.Equal(SystemFontCatalog.SystemChoice, editor.SelectedUiFont?.Value);
        Assert.Equal(englishSystemLabel, editor.SelectedUiFont?.Label);
        Assert.Equal("Draft Reading", editor.SelectedReadingFont?.Value);
        Assert.Equal(string.Empty, editor.SelectedMonoFont?.Value);
        Assert.Equal(englishDefaultLabel, editor.SelectedMonoFont?.Label);

        Texts.SetLanguage("de");
        Dispatcher.UIThread.RunJobs();

        Assert.NotEqual(englishSystemLabel, Texts.T("settings.font.system"));
        Assert.NotEqual(englishDefaultLabel, Texts.T("settings.font.default"));
        Assert.Equal(SystemFontCatalog.SystemChoice, editor.SelectedUiFont?.Value);
        Assert.Equal(Texts.T("settings.font.system"), editor.SelectedUiFont?.Label);
        Assert.Equal("Draft Reading", editor.SelectedReadingFont?.Value);
        Assert.Equal(string.Empty, editor.SelectedMonoFont?.Value);
        Assert.Equal(Texts.T("settings.font.default"), editor.SelectedMonoFont?.Label);
        Assert.Equal(initialRevision, (long)draftRevisionField.GetValue(editor)!);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Null(editor.BusyStatusMessage);
        Assert.Equal(0, Assert.Single(editor.GroupStates(), group => group.Id == "settings.group.interface-more").Changed);

        // A genuine edit after the language switch marks the draft dirty and survives another language change.
        editor.SelectedMonoFont = editor.MonoFontChoices.Single(item => item.Value == SystemFontCatalog.SystemChoice);
        Dispatcher.UIThread.RunJobs();
        long editedRevision = (long)draftRevisionField.GetValue(editor)!;
        Assert.True(editedRevision > initialRevision);
        Assert.True(editor.HasUnsavedChanges);
        Assert.Equal(Texts.T("settings.unsaved"), editor.BusyStatusMessage);

        Texts.SetLanguage("en");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SystemFontCatalog.SystemChoice, editor.SelectedUiFont?.Value);
        Assert.Equal("Draft Reading", editor.SelectedReadingFont?.Value);
        Assert.Equal(SystemFontCatalog.SystemChoice, editor.SelectedMonoFont?.Value);
        Assert.Equal(englishSystemLabel, editor.SelectedMonoFont?.Label);
        Assert.Equal(editedRevision, (long)draftRevisionField.GetValue(editor)!);
        Assert.True(editor.HasUnsavedChanges);
        Assert.Equal(Texts.T("settings.unsaved"), editor.BusyStatusMessage);
    });

    [Fact]
    public void EveryPickerTextExistsInEnglishGermanAndAllTenPacks()
    {
        string catalog = File.ReadAllText(Path("Desktop/Localization/R08dSettingsCatalog.cs"));
        foreach (string key in FontKeys) Assert.Contains($"(\"{key}\"", catalog);
        string[] packs = Directory.GetFiles(Path("Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string pack in packs)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(pack));
            JsonElement root = document.RootElement.TryGetProperty("strings", out JsonElement nested) ? nested : document.RootElement;
            foreach (string key in FontKeys)
            {
                Assert.True(root.TryGetProperty(key, out JsonElement value), System.IO.Path.GetFileName(pack) + ": " + key);
                Assert.False(string.IsNullOrWhiteSpace(value.GetString()), System.IO.Path.GetFileName(pack) + ": " + key);
            }
        }
    }

    private static string Section(string text, string from, string to)
    {
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, from);
        int end = text.IndexOf(to, start, StringComparison.Ordinal);
        Assert.True(end > start, to);
        return text[start..end];
    }

    private static string Path(string relative, [CallerFilePath] string sourcePath = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
