using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>UIX-16: platform manners table, dialog button order, opt-in system accent and system font, texts and settings wiring.</summary>
[Collection("Theme runtime")]
public sealed class PlatformMannersTests
{
    private static readonly string[] PackCodes = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
    private static readonly string[] Keys =
    [
        "settings.platform.systemAccent", "settings.platform.systemAccent.hint", "settings.platform.systemAccent.source.windows",
        "settings.platform.systemAccent.source.macos", "settings.platform.systemAccent.source.portal",
        "settings.platform.systemFont", "settings.platform.systemFont.hint",
    ];

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", "..", path));

    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => values.Where(v => v.Name == name).Select(v => v.Value).FirstOrDefault();

    // ---- table -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, false, false, "Windows")]
    [InlineData(false, true, false, "MacOS")]
    [InlineData(false, false, false, "LinuxOther")]
    public void OsFlagsPickTheProfile(bool windows, bool mac, bool linux, string expected) =>
        Assert.Equal(Enum.Parse<PlatformDesktop>(expected), PlatformManners.DetectDesktop(windows, mac, linux, Env()));

    [Theory]
    [InlineData("GNOME", "LinuxGnome")]
    [InlineData("ubuntu:GNOME", "LinuxGnome")]
    [InlineData("KDE", "LinuxKde")]
    [InlineData("kde-plasma", "LinuxKde")]
    [InlineData("X-Cinnamon", "LinuxOther")]
    [InlineData("", "LinuxOther")]
    public void LinuxDesktopFollowsXdgCurrentDesktop(string value, string expected) =>
        Assert.Equal(Enum.Parse<PlatformDesktop>(expected), PlatformManners.DetectDesktop(false, false, true, Env(("XDG_CURRENT_DESKTOP", value))));

    [Fact]
    public void LinuxFallsBackToSessionVariables()
    {
        Assert.Equal(PlatformDesktop.LinuxKde, PlatformManners.DetectDesktop(false, false, true, Env(("DESKTOP_SESSION", "plasmawayland"))));
        Assert.Equal(PlatformDesktop.LinuxKde, PlatformManners.DetectDesktop(false, false, true, Env(("KDE_FULL_SESSION", "true"))));
        Assert.Equal(PlatformDesktop.LinuxGnome, PlatformManners.DetectDesktop(false, false, true, Env(("GNOME_DESKTOP_SESSION_ID", "this-is-deprecated"))));
        Assert.Equal(PlatformDesktop.LinuxOther, PlatformManners.DetectDesktop(false, false, true, Env(("KDE_FULL_SESSION", "0"))));
    }

    [Fact]
    public void EveryDesktopHasExactlyOneRowAndTheDesignTableHolds()
    {
        foreach (PlatformDesktop desktop in Enum.GetValues<PlatformDesktop>())
            Assert.Equal(desktop, PlatformManners.For(desktop).Desktop);
        Assert.Equal(Enum.GetValues<PlatformDesktop>().Length, PlatformManners.Table.Count);

        // Dialog buttons: Windows and KDE primary left of Cancel, macOS and GNOME primary right-most.
        Assert.True(PlatformManners.For(PlatformDesktop.Windows).PrimaryActionLeft);
        Assert.True(PlatformManners.For(PlatformDesktop.LinuxKde).PrimaryActionLeft);
        Assert.False(PlatformManners.For(PlatformDesktop.MacOS).PrimaryActionLeft);
        Assert.False(PlatformManners.For(PlatformDesktop.LinuxGnome).PrimaryActionLeft);
        Assert.False(PlatformManners.For(PlatformDesktop.LinuxOther).PrimaryActionLeft);

        // Windows and Linux outer windows are square; macOS keeps its native corners (the one documented exception).
        Assert.All(new[] { PlatformDesktop.Windows, PlatformDesktop.LinuxGnome, PlatformDesktop.LinuxKde, PlatformDesktop.LinuxOther },
            desktop => Assert.True(PlatformManners.For(desktop).SquareOuterWindow));
        Assert.False(PlatformManners.For(PlatformDesktop.MacOS).SquareOuterWindow);
        Assert.Equal(Avalonia.Controls.Win32Properties.WindowCornerPreference.DoNotRound, WindowChrome.CornerPreference(PlatformManners.For(PlatformDesktop.Windows).WindowCorners));
        Assert.Equal(Avalonia.Controls.Win32Properties.WindowCornerPreference.Default, WindowChrome.CornerPreference(PlatformManners.For(PlatformDesktop.MacOS).WindowCorners));

        Assert.Equal(SystemAccentSource.WindowsSystemAccent, PlatformManners.For(PlatformDesktop.Windows).SystemAccent);
        Assert.Equal(SystemAccentSource.MacControlAccentColor, PlatformManners.For(PlatformDesktop.MacOS).SystemAccent);
        Assert.Equal(SystemAccentSource.LinuxPortalAccentColor, PlatformManners.For(PlatformDesktop.LinuxKde).SystemAccent);
        Assert.All(PlatformManners.Table.Values, manner => Assert.True(manner.HairlineOnePhysicalPixel));
    }

    [Fact]
    public void OnlyMacUsesCommandGlyphsAndTheMetaModifier()
    {
        foreach (PlatformManner manner in PlatformManners.Table.Values)
        {
            bool mac = manner.Desktop == PlatformDesktop.MacOS;
            Assert.Equal(mac, manner.UsesAppleShortcutGlyphs);
            Assert.Equal(mac ? KeyModifiers.Meta : KeyModifiers.Control, manner.PrimaryKeyModifier);
        }
        // The shortcut display of the command layer agrees with the table: ⌘ and no "+" on macOS, text modifiers elsewhere.
        ShortcutGesture gesture = ShortcutGesture.Parse("Primary+Shift+P");
        Assert.Equal(["⇧", "⌘", "P"], gesture.DisplayParts(ShortcutPlatform.MacOS));
        IReadOnlyList<string> other = gesture.DisplayParts(ShortcutPlatform.Windows);
        Assert.Equal(3, other.Count);
        Assert.DoesNotContain("⌘", other);
        Assert.DoesNotContain("⌘", gesture.DisplayParts(ShortcutPlatform.Linux));
    }

    [Fact]
    public void TheOverrideIsScopedAndRestoresTheDetectedDesktop()
    {
        PlatformDesktop detected = PlatformManners.DetectDesktop(
            OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable);
        Assert.Equal(detected, PlatformManners.CurrentDesktop);
        PlatformDesktop other = detected == PlatformDesktop.Windows ? PlatformDesktop.MacOS : PlatformDesktop.Windows;
        using (PlatformManners.OverrideForTests(other))
            Assert.Equal(other, PlatformManners.CurrentDesktop);
        Assert.Equal(detected, PlatformManners.CurrentDesktop);
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(1.25, 0.8)]
    [InlineData(1.5, 2.0 / 3.0)]
    [InlineData(2.0, 0.5)]
    [InlineData(0.0, 1.0)]
    [InlineData(double.NaN, 1.0)]
    public void HairlinesAreOnePhysicalPixel(double scaling, double expected) =>
        Assert.Equal(expected, PlatformManners.HairlineThickness(scaling), 6);

    [Fact]
    public void DescribeHasNoPathsOrNames()
    {
        string text = PlatformManners.Describe(PlatformManners.For(PlatformDesktop.LinuxKde));
        Assert.Contains("dialogButtons=PrimaryLeft", text);
        Assert.DoesNotContain("/home", text);
    }

    // ---- dialog button order -----------------------------------------------------------------------------------------

    [Fact]
    public void FooterOrdersByPlatform()
    {
        Button primary = new() { Name = "Primary" }, cancel = new() { Name = "Cancel" }, other = new() { Name = "Other" };
        Control[] secondary = [cancel, primary, other];
        Assert.Equal(new Control[] { primary, cancel, other }, DialogFooter.Order(primary, secondary, DialogButtonOrder.PrimaryLeft));
        Assert.Equal(new Control[] { cancel, other, primary }, DialogFooter.Order(primary, secondary, DialogButtonOrder.PrimaryRight));
        Assert.Equal(new Control[] { cancel }, DialogFooter.Order(null, [cancel], DialogButtonOrder.PrimaryLeft));
        Assert.Equal(new Control[] { primary }, DialogFooter.Order(primary, null, DialogButtonOrder.PrimaryLeft));
    }

    [Theory]
    [InlineData("Windows", true)]
    [InlineData("LinuxKde", true)]
    [InlineData("MacOS", false)]
    [InlineData("LinuxGnome", false)]
    public void FooterFollowsTheRunningProfile(string desktop, bool primaryFirst)
    {
        Button primary = new(), cancel = new();
        using IDisposable scope = PlatformManners.OverrideForTests(Enum.Parse<PlatformDesktop>(desktop));
        IReadOnlyList<Control> order = DialogFooter.Order(primary, [cancel]);
        Assert.Same(primaryFirst ? primary : cancel, order[0]);
        Assert.Same(primaryFirst ? cancel : primary, order[1]);
    }

    [Fact]
    public void NoDialogHardcodesTheOrderOfItsPrimaryAction()
    {
        // Rows that used to add Cancel then Confirm by hand now go through DialogFooter.Order.
        Assert.Contains("ConfirmPopover popover = new(ResetScopeActionTitle(scope),", File.ReadAllText(Source("Desktop/Views/Settings/SettingsEditor.Reset.cs")));
        Assert.Contains("DialogFooter.Order(ConfirmButton, [CancelButton], order)", File.ReadAllText(Source("Desktop/Controls/ConfirmPopover.cs")));
        Assert.Contains("DialogFooter.Order(", File.ReadAllText(Source("Desktop/Views/Settings/SettingsEditor.ThemeColors.cs")));
        Assert.Contains("DialogFooter.Order(", File.ReadAllText(Source("Desktop/Views/Collections/TagManagerDialog.cs")));
        Assert.Contains("DialogFooter.Order(", File.ReadAllText(Source("Desktop/Views/Shortcuts/ShortcutBindingsEditor.cs")));
        Assert.Contains("DialogFooter.Order(", File.ReadAllText(Source("Desktop/Views/Booru/BooruWorkbenchView.cs")));
        Assert.Contains("DialogFooter.Build(_select, new Control[] { _close }", File.ReadAllText(Source("Desktop/Views/Archive/FilenameSearchDialog.cs")));
    }

    // ---- system accent -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, "#101040")]
    [InlineData(false, "#FFF59D")]
    [InlineData(true, "#3584E4")]
    [InlineData(false, "#3584E4")]
    public void SystemAccentIsFittedToTheContrastGate(bool dark, string hex)
    {
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        ThemePaletteBase basis = ThemePaletteTests.Base(theme);
        SystemAccentFitResult fit = SystemAccentPolicy.FitAccent(basis, null, Color.Parse(hex));
        if (fit.FallbackToBuiltIn) { Assert.Null(fit.Accent); return; }
        Assert.NotNull(fit.Accent);
        ThemePreview preview = ThemeCustomization.Preview(basis, new Dictionary<string, Color> { ["Workspace.Accent"] = fit.Accent!.Value });
        Assert.DoesNotContain(ThemeCustomization.ForRole(preview.Contrast, theme, ThemeUserColors.Accent), issue => issue.Severity == ThemeContrastSeverity.Error);
    }

    [Fact]
    public void TransparentAccentFallsBackAndNullKeepsTheStoredOverrides()
    {
        ThemePaletteBase basis = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        Assert.True(SystemAccentPolicy.FitAccent(basis, null, Color.FromArgb(0, 10, 20, 30)).FallbackToBuiltIn);
        Dictionary<string, Color> stored = new() { ["Workspace.Accent"] = Color.Parse("#AA3300") };
        IReadOnlyDictionary<string, Color> same = SystemAccentPolicy.ApplySystemAccent(basis, stored, null, out SystemAccentFitResult none);
        Assert.Same(stored, same);
        Assert.Null(none.Accent);
    }

    [Fact]
    public void SystemAccentReplacesTheManualAccentButKeepsOtherOverrides()
    {
        ThemePaletteBase basis = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        Dictionary<string, Color> stored = new() { ["Workspace.Accent"] = Color.Parse("#AA3300"), ["Workspace.Background"] = Color.Parse("#F0F0F0") };
        IReadOnlyDictionary<string, Color> merged = SystemAccentPolicy.ApplySystemAccent(basis, stored, Color.Parse("#2A5FA8"), out SystemAccentFitResult fit);
        if (fit.Accent is null) { Assert.Same(stored, merged); return; }
        Assert.Equal(fit.Accent.Value, merged["Workspace.Accent"]);
        Assert.Equal(Color.Parse("#F0F0F0"), merged["Workspace.Background"]);
        Assert.Equal(Color.Parse("#AA3300"), stored["Workspace.Accent"]); // the stored map is never changed
    }

    [Fact]
    public void TheRuntimeHostLaysTheSystemAccentOverTheOverridesAndRemovesItAgain() => BooruComponentDispatcher.Run(() =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark), light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = new(resources, dark, light);
        Color storedAccent = Color.Parse("#6DC793");
        ThemeColorOverrides stored = ThemeColorOverrides.Empty.WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, storedAccent);
        Assert.True(host.ApplyOverrides(stored).Accepted);
        AssertAccent(storedAccent);

        Color os = Color.Parse("#70C896");
        Color fitted = Assert.IsType<Color>(SystemAccentPolicy.FitAccent(dark, stored.ColorsFor(ThemeTokenTheme.Dark), os).Accent);
        Assert.NotEqual(storedAccent, fitted);
        ThemeOverridesApplyResult applied = host.ApplyOverrides(stored, os);
        Assert.True(applied.Changed && applied.Accepted);
        AssertAccent(fitted);
        ResourceDictionary published = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        Assert.False(host.ApplyOverrides(stored, os).Changed);
        Assert.Same(published, Assert.Single(resources.MergedDictionaries));

        Assert.True(host.ApplyOverrides(stored).Changed);
        AssertAccent(storedAccent);
        Assert.Equal("#6DC793", stored.Dark["Workspace.Accent"]);

        void AssertAccent(Color expected)
        {
            Assert.Equal(expected, host.Current(ThemeTokenTheme.Dark)!.Colors["Workspace.Accent"]);
            Assert.True(resources.TryGetResource("Workspace.Accent", ThemeVariant.Dark, out object? brush));
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color);
        }
    });

    [Fact]
    public void SystemAccentStateFollowsHighContrastAndAvailability()
    {
        Assert.Equal(SystemAccentState.PausedHighContrast, SystemAccentService.Evaluate(Color.Parse("#336699"), true, "t").State);
        Assert.Equal(SystemAccentState.Unavailable, SystemAccentService.Evaluate(null, false, "t").State);
        Assert.Equal(SystemAccentState.Unavailable, SystemAccentService.Evaluate(Color.FromArgb(0, 1, 2, 3), false, "t").State);
        SystemAccentSnapshot active = SystemAccentService.Evaluate(Color.FromArgb(128, 51, 102, 153), false, "t");
        Assert.Equal(SystemAccentState.Active, active.State);
        Assert.Equal(Color.FromRgb(51, 102, 153), active.RawColor);
    }

    [Fact]
    public void WhileOffNothingIsSubscribedAndTheServiceStaysOff()
    {
        Assert.False(SystemAccentService.IsEnabled);
        Assert.False(SystemFontService.IsEnabled);
        Assert.Equal(SystemAccentSnapshot.Off, SystemAccentService.Snapshot);
        Assert.Null(ReaderFonts.SystemUiFamilies);
    }

    // ---- portal / font parsing ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1.0,0.5,0.0", true)]
    [InlineData("1.2,0.5,0.0", false)]
    [InlineData("NaN,0.5,0.0", false)]
    public void PortalRgbMustBeInUnitRange(string triplet, bool valid)
    {
        double[] v = triplet.Split(',').Select(p => double.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(valid, LinuxAppearancePortal.TryParsePortalRgb(v[0], v[1], v[2], out Color color));
        if (valid) Assert.Equal(Color.FromRgb(255, 128, 0), color);
    }

    [Theory]
    [InlineData("blue", true)]
    [InlineData("Purple", true)]
    [InlineData("chartreuse", false)]
    [InlineData("", false)]
    public void GnomeAccentNamesMapToThePalette(string name, bool known) =>
        Assert.Equal(known, LinuxAppearancePortal.TryParseGnomeAccentName(name, out _));

    [Theory]
    [InlineData("Cantarell 11", "Cantarell")]
    [InlineData("Adwaita Sans Bold 11", "Adwaita Sans")]
    [InlineData("'Inter Semi-Bold 10'", "Inter")]
    [InlineData("Noto Sans CJK JP 10", "Noto Sans CJK JP")]
    [InlineData("", null)]
    [InlineData("a,b 11", null)]
    public void GnomeFontNamesLoseSizeAndStyle(string value, string? expected) => Assert.Equal(expected, SystemFontPolicy.ParseGnomeFont(value));

    [Theory]
    [InlineData("Noto Sans,10,-1,5,400,0,0,0,0,0,0,0,0,0,0,1", "Noto Sans")]
    [InlineData("Segoe UI", "Segoe UI")]
    [InlineData(",10", null)]
    public void KdeFontStringsKeepTheFirstField(string value, string? expected) => Assert.Equal(expected, SystemFontPolicy.ParseKdeFont(value));

    [Fact]
    public void FamilyNamesAreSanitized()
    {
        Assert.Null(SystemFontPolicy.SanitizeFamily(new string('x', 65)));
        Assert.Null(SystemFontPolicy.SanitizeFamily("evil/../path"));
        Assert.Null(SystemFontPolicy.SanitizeFamily("avares://x/y#z"));
        Assert.Null(SystemFontPolicy.SanitizeFamily("a\nb"));
        Assert.Equal("Inter", SystemFontPolicy.SanitizeFamily("  \"Inter\" "));
    }

    [Fact]
    public void SystemFontPicksTheDesktopFont()
    {
        Assert.Equal(SystemFontPolicy.WindowsFamilies, SystemFontPolicy.Families(PlatformDesktop.Windows, "x 10", "y,10", "z"));
        Assert.Equal("Cantarell", SystemFontPolicy.Families(PlatformDesktop.LinuxGnome, "Cantarell 11", "Noto Sans,10", "Sans"));
        Assert.Equal("Noto Sans", SystemFontPolicy.Families(PlatformDesktop.LinuxKde, "Cantarell 11", "Noto Sans,10", "Sans"));
        Assert.Equal("Sans", SystemFontPolicy.Families(PlatformDesktop.LinuxOther, null, null, "Sans"));
        Assert.Null(SystemFontPolicy.Families(PlatformDesktop.MacOS, null, null, null));
    }

    [Fact]
    public void TheUiFamilyKeepsInterAndCjkBehindTheSystemFont()
    {
        string bundled = ReaderFonts.UiFamily("de", null);
        Assert.StartsWith(ReaderFonts.InterFamily, bundled);
        string system = ReaderFonts.UiFamily("de", "Cantarell");
        Assert.StartsWith("Cantarell, " + ReaderFonts.InterFamily, system);
        Assert.EndsWith(bundled, system);
        Assert.Equal(bundled, ReaderFonts.UiFamily("de", "  "));
    }

    // ---- config, texts, settings UI ----------------------------------------------------------------------------------

    [Fact]
    public void BothOptionsAreOffByDefaultAndRoundTrip()
    {
        Config config = new();
        Assert.False(config.UseSystemAccent);
        Assert.False(config.UseSystemFont);
        Config loaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(new Config { UseSystemAccent = true, UseSystemFont = true }))!;
        Assert.True(loaded.UseSystemAccent);
        Assert.True(loaded.UseSystemFont);
        foreach (string json in new[] { "{}", "{\"UseSystemAccent\":null,\"UseSystemFont\":null}", "{\"UseSystemAccent\":\"bad\",\"UseSystemFont\":7}" })
        {
            Config legacy = JsonSerializer.Deserialize<Config>(json)!;
            Assert.False(legacy.UseSystemAccent);
            Assert.False(legacy.UseSystemFont);
        }
    }

    [Fact]
    public void BothOptionsTravelWithSettingsTransferAndCopies()
    {
        string transfer = File.ReadAllText(Source("Desktop/Settings/SettingsTransfer.cs"));
        string config = File.ReadAllText(Source("Desktop/Config.cs"));
        Assert.Contains("UseSystemAccent = source.UseSystemAccent", transfer);
        Assert.Contains("UseSystemFont = source.UseSystemFont", transfer);
        Assert.Equal(1, config.Split("UseSystemAccent = UseSystemAccent,").Length - 1);
        Assert.Equal(2, config.Split("UseSystemAccent = source.UseSystemAccent;").Length - 1);
        Assert.Equal(2, config.Split("UseSystemFont = source.UseSystemFont;").Length - 1);
    }

    [Fact]
    public void TheTextsExistInEveryLanguage()
    {
        Texts.Initialize();
        try
        {
            foreach (string key in Keys)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), key);
                Assert.NotEqual(en, de);
                foreach (string code in PackCodes)
                {
                    using Stream stream = Texts.OpenBundledPack(code);
                    using JsonDocument pack = JsonDocument.Parse(stream);
                    Assert.True(pack.RootElement.GetProperty("strings").TryGetProperty(key, out JsonElement value), $"{key} missing in {code}");
                    Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{key} empty in {code}");
                    Assert.NotEqual(en, value.GetString());
                    if (key.EndsWith("systemAccent.hint", StringComparison.Ordinal)) Assert.Contains("{0}", value.GetString());
                }
            }
            foreach (string code in new[] { "en", "de" }.Concat(PackCodes))
            {
                Texts.SetLanguage(code);
                string hint = Texts.T("settings.platform.systemAccent.hint", "SOURCE");
                Assert.Contains("SOURCE", hint);
                Assert.DoesNotContain("{0}", hint);
            }
        }
        finally { Texts.SetLanguage("en"); }
    }

    [Fact]
    public void TheSettingsPageHasBothSwitchesWithDefaultsLabelsAndReset()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument document = XDocument.Load(Source("Desktop/Views/Settings/SettingsEditor.axaml"));
        foreach (string name in new[] { "UseSystemAccent", "UseSystemFont" })
        {
            XElement toggle = Assert.Single(document.Descendants(), e => (string?)e.Attribute(x + "Name") == name + "Input");
            Assert.Equal("{Binding " + name + ", Mode=TwoWay}", (string?)toggle.Attribute("IsChecked"));
            Assert.Contains(document.Descendants(), e => (string?)e.Attribute(x + "Name") == name + "FieldLabel");
        }
        Assert.Contains("LoadPlatformMannersDraft(defaults)", File.ReadAllText(Source("Desktop/Views/Settings/SettingsEditor.Reset.cs")));
        Assert.Contains("UseSystemAccentInput", File.ReadAllText(Source("Desktop/Views/Settings/SettingsEditor.RowMenu.cs")));
        Assert.Contains("ApplyPlatformMannersDraft(candidate)", File.ReadAllText(Source("Desktop/Views/Settings/SettingsEditor.axaml.cs")));
    }
}
