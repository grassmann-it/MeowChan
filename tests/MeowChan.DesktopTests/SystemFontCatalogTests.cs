using System.Runtime.CompilerServices;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-23b: installed-font catalog, "System font" resolution per platform (macOS Helvetica trap), only-the-primary-head rule,
// lazy catalog loading and the texts of the three pickers in every language pack. Rendering is smoke/hardware evidence.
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
            new string('x', PersonalAppearance.FontFamilyMaxLength + 1), "Gamma"
        ]);
        Assert.Equal(["alpha", "Beta", "Gamma", "Zeta"], names);
    }

    [Fact]
    public void TheCatalogNeverListsMoreThanItsCap()
    {
        IReadOnlyList<string> names = SystemFontCatalog.Normalize(Enumerable.Range(0, SystemFontCatalog.MaxFamilies + 500).Select(i => "Font " + i.ToString("D5")));
        Assert.Equal(SystemFontCatalog.MaxFamilies, names.Count);
        Assert.Equal("Font 00000", names[0]);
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
    public void TheMonoSystemFontIsThePlatformMonoListAndAConfiguredFontComesFirst(string platformName)
    {
        ReaderFonts.FontPlatform platform = Enum.Parse<ReaderFonts.FontPlatform>(platformName);
        Assert.Equal(ReaderFonts.MonoFamilies(platform), SystemFontCatalog.SystemCandidates(FontSlot.Mono, platform));
        IReadOnlyList<string> configured = SystemFontCatalog.SystemCandidates(FontSlot.Mono, platform, "Hack");
        Assert.Equal("Hack", configured[0]);
        Assert.Equal(ReaderFonts.MonoFamilies(platform).Count + 1, configured.Count);
    }

    [Fact]
    public void LinuxHasNoNamedSystemFontWithoutAConfiguredOne()
    {
        Assert.Empty(SystemFontCatalog.SystemCandidates(FontSlot.Ui, ReaderFonts.FontPlatform.Linux));
        Assert.Equal(["Cantarell"], SystemFontCatalog.SystemCandidates(FontSlot.Ui, ReaderFonts.FontPlatform.Linux, "Cantarell"));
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
        List<string> read = [];
        string? Files(string path)
        {
            read.Add(path);
            return path switch
            {
                "/cfg/gtk-3.0/settings.ini" => "[Settings]\ngtk-font-name=Three 10",
                "/cfg/kdeglobals" => "[General]\nfont=Kde,10\nfixed=KdeMono,10",
                _ => null
            };
        }

        Assert.Equal("Three", SystemFontCatalog.LinuxConfiguredFamily(false, "/cfg", Files));
        Assert.Equal("KdeMono", SystemFontCatalog.LinuxConfiguredFamily(true, "/cfg", Files));
        Assert.All(read, path => Assert.StartsWith("/cfg/", path));
        Assert.Contains("/cfg/gtk-4.0/settings.ini", read);
        Assert.Null(SystemFontCatalog.LinuxConfiguredFamily(false, "/empty", _ => null));
    }

    [Fact]
    public void OnlyThePrimaryHeadIsReplacedAndTheChainStaysBehindIt()
    {
        Assert.Equal("Fira Code", ReaderFonts.ResolveFamilyHead("Fira Code", null, null, FontSlot.Mono));
        Assert.Equal("Theme Sans, Backup", ReaderFonts.ResolveFamilyHead(null, new ThemeFontReference("family", "Theme Sans", ["Backup"], null), null, FontSlot.Ui));
        Assert.Null(ReaderFonts.ResolveFamilyHead("Bad,Name", null, null, FontSlot.Ui));

        string source = File.ReadAllText(Path("Desktop/ReaderFonts.cs"));
        Assert.Contains("type.UiFamilyHead is { } ui ? new FontFamily(ui + \", \" + UiFamily(uiLanguage))", source);
        Assert.Contains("new FontFamily(reading + \", \" + ReadingFamily(uiLanguage))", source);
        Assert.Contains("new FontFamily(mono + \", \" + MonoFamily() + \", \" + UiFamily(uiLanguage))", source);
        Assert.Contains("ResolveFamilyHead(personal.UiFontFamily, themeSection?.Ui, themeSection?.UiFontFamily, FontSlot.Ui)",
            File.ReadAllText(Path("Desktop/Theming/ThemeTokenResolver.cs")));
    }

    [Fact]
    public void TheCatalogIsReadWhenAPickerOpensAndNotWhileTheDialogLoads()
    {
        string typography = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.Typography.cs"));
        string load = Section(typography, "private void LoadFontPickerDraft", "/// <summary>Language change");
        Assert.DoesNotContain("SystemFontCatalog.Families()", load);
        Assert.Contains("SystemFontCatalog.Families()", Section(typography, "private void OnFontPickerDropDownOpened", "private void RebuildFontChoices"));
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
            Assert.DoesNotContain("SystemFontCatalog.Families()", File.ReadAllText(file));
        }
    }

    [Fact]
    public void ThePickersAreWiredIntoSaveResetSearchAndTheDraftGuard()
    {
        Assert.Contains("ApplyFontPickerDraft(candidate)", File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.DesignTokens.cs")));
        string effects = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.Effects.cs"));
        Assert.Contains("LoadFontPickerDraft(config)", effects);
        Assert.Contains("RefreshFontPickerTexts()", effects);
        string menu = File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        foreach (string input in new[] { "UiFontInput", "ReadingFontInput", "MonoFontInput" })
            Assert.Contains($"Choice({input},", menu);
        string aliases = File.ReadAllText(Path("Desktop/Views/Settings/SettingsSearchAliases.cs"));
        foreach (string key in new[] { "UiFont", "ReadingFont", "MonoFont" })
            Assert.Contains($"[\"{key}\"]", aliases);
        Assert.Contains("nameof(SelectedUiFont) or nameof(SelectedReadingFont) or nameof(SelectedMonoFont)",
            File.ReadAllText(Path("Desktop/Views/Settings/SettingsEditor.axaml.cs")));
    }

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
