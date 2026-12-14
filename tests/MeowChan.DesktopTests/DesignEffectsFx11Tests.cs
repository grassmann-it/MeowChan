using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DesignEffectsFx11Tests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public DesignEffectsFx11Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        DesignEffectsPolicy.ResetForTests();
    }

    public void Dispose()
    {
        DesignEffectsPolicy.ResetForTests();
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void ElevationLevelsProgressFromDockToPopupToDialogAndPopupMatchesOverlay(string theme)
    {
        XElement dict = Theme(theme);
        BoxShadows dock = BoxShadows.Parse(Entry(dict, WorkspaceTokens.ShadowDock).Value.Trim());
        BoxShadows popup = BoxShadows.Parse(Entry(dict, WorkspaceTokens.ShadowPopup).Value.Trim());
        BoxShadows dialog = BoxShadows.Parse(Entry(dict, WorkspaceTokens.ShadowDialog).Value.Trim());
        BoxShadows overlay = BoxShadows.Parse(Entry(dict, ThemeTokens.ShadowSeed).Value.Trim());

        Assert.Equal(overlay, popup);
        Assert.True(dock[0].OffsetY < popup[0].OffsetY && popup[0].OffsetY < dialog[0].OffsetY);
        Assert.True(dock[0].Blur < popup[0].Blur && popup[0].Blur < dialog[0].Blur);
        Assert.True(dock[0].Color.A < popup[0].Color.A && popup[0].Color.A < dialog[0].Color.A);
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void FocusAndHoverGlowTokensUseAccentColorWithSpread(string theme)
    {
        XElement dict = Theme(theme);
        Color accent = Color.Parse(Entry(dict, "Workspace.Accent").Value.Trim());
        BoxShadows focus = BoxShadows.Parse(Entry(dict, WorkspaceTokens.ShadowFocusGlow).Value.Trim());
        BoxShadows hover = BoxShadows.Parse(Entry(dict, WorkspaceTokens.ShadowHoverGlow).Value.Trim());

        Assert.True(focus[0].Spread > 0 && focus[0].Blur > 0);
        Assert.True(hover[0].Spread > 0 && hover[0].Blur > 0);
        Assert.True(focus[0].Spread >= hover[0].Spread && focus[0].Color.A > hover[0].Color.A);
        Assert.Equal((accent.R, accent.G, accent.B), (focus[0].Color.R, focus[0].Color.G, focus[0].Color.B));
        Assert.Equal((accent.R, accent.G, accent.B), (hover[0].Color.R, hover[0].Color.G, hover[0].Color.B));
    }

    [Fact]
    public void EveryFx11StyleIsOptInAndNoGalleryItemsOrCardsReceiveBoxShadows()
    {
        XElement root = StylesRoot();
        XElement[] boxShadowStyles = root.Elements(A + "Style")
            .Where(style => style.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "BoxShadow"))
            .ToArray();

        Assert.NotEmpty(boxShadowStyles);
        XElement modalStyle = Assert.Single(boxShadowStyles,
            style => (string?)style.Attribute("Selector") == "Border.workspace-modal-card");
        XElement modalShadow = Assert.Single(modalStyle.Elements(A + "Setter"),
            setter => (string?)setter.Attribute("Property") == "BoxShadow");
        Assert.Equal("{DynamicResource Workspace.Shadow.Overlay}", (string?)modalShadow.Attribute("Value"));

        // Workplace design §2.10, §2.11 and §2.15 specify the popup token on these surfaces.
        string[] popupSelectors =
        [
            "Border.panel-drag-symbol",
            "FlyoutPresenter.dock-layout-menu /template/ Border",
            "FlyoutPresenter.gallery-overflow /template/ Border",
            "FlyoutPresenter.admission-results /template/ Border",
            "FlyoutPresenter.reading-history /template/ Border",
            "FlyoutPresenter.quick-tag-popover /template/ Border",
            "FlyoutPresenter.quick-settings /template/ Border",
            "FlyoutPresenter.reader-thread-info /template/ Border",
            "FlyoutPresenter.theme-color-picker /template/ Border",
            "FlyoutPresenter.help-popover /template/ Border",
            "FlyoutPresenter.workspace-popover /template/ Border",
            "FlyoutPresenter.confirm-popover /template/ Border",
            "MenuFlyoutPresenter.dock-layout-menu /template/ Border",
            "Border.dock-media-flyout-frame",
            "ContextMenu.thread-status-menu /template/ Border"
        ];
        static string[] Selectors(XElement style) => ((string)style.Attribute("Selector")!).Split(',', StringSplitOptions.TrimEntries);
        XElement[] popupStyles = boxShadowStyles.Where(style => Selectors(style).Any(popupSelectors.Contains)).ToArray();
        Assert.Equal(popupSelectors.Order(StringComparer.Ordinal), popupStyles.SelectMany(Selectors).Order(StringComparer.Ordinal));
        foreach (XElement style in popupStyles)
            Assert.Equal("{DynamicResource Workspace.Shadow.Popup}", (string?)Assert.Single(style.Elements(A + "Setter"),
                setter => (string?)setter.Attribute("Property") == "BoxShadow").Attribute("Value"));

        string prefix = ":is(TopLevel)." + DesignEffectsPolicy.ActiveClass + " ";
        XElement[] effectStyles = boxShadowStyles.Except(popupStyles).Where(style => style != modalStyle).ToArray();
        Assert.NotEmpty(effectStyles);
        foreach (XElement style in effectStyles)
        {
            foreach (string selector in Selectors(style))
                Assert.StartsWith(prefix, selector, StringComparison.Ordinal);
        }

        // Gallery items, cards, tiles, and in-window overlays never get non-empty BoxShadows.
        foreach (string forbidden in new[]
        {
            "Border.workspace-card", "Border.workspace-overlay", "Border.booru-tile",
            "ToggleButton.tile-favorite", "ListBox.workspace-selection-bar", "ListBox.inspector-media-grid"
        })
        {
            Assert.DoesNotContain(effectStyles, style =>
            {
                string selector = (string)style.Attribute("Selector")!;
                if (!selector.Contains(forbidden, StringComparison.Ordinal)) return false;
                XElement setter = style.Elements(A + "Setter").First(s => (string?)s.Attribute("Property") == "BoxShadow");
                return (string?)setter.Attribute("Value") != "none";
            });
        }

        // Virtualized containers and filmstrip explicitly clear BoxShadow on nested buttons.
        string[] cleared =
        [
            "ListBoxItem Button", "ListBoxItem ToggleButton",
            "DataGridRow Button", "DataGridRow ToggleButton",
            "Border.booru-tile Button", "Border.booru-tile ToggleButton",
            "controls|GalleryFilmstrip Button"
        ];
        foreach (string target in cleared)
        {
            XElement style = Assert.Single(effectStyles,
                s => ((string)s.Attribute("Selector")!).Contains(target, StringComparison.Ordinal));
            XElement setter = Assert.Single(style.Elements(A + "Setter"), s => (string?)s.Attribute("Property") == "BoxShadow");
            Assert.Equal("none", (string?)setter.Attribute("Value"));
        }

        // Image tiles draw focus on their own inset ring.
        XElement inspectorItem = Assert.Single(root.Elements(A + "Style"),
            s => (string?)s.Attribute("Selector") == "ListBox.inspector-media-grid:not(.inspector-media-rows) > ListBoxItem");
        Assert.Equal("{x:Null}",
            (string?)inspectorItem.Elements(A + "Setter").Single(s => (string?)s.Attribute("Property") == "FocusAdorner").Attribute("Value"));

        // Never animate BoxShadows.
        Assert.DoesNotContain("BoxShadowsTransition", File.ReadAllText(Root("Desktop/WorkspaceStyles.axaml")));
    }

    [Theory]
    // optIn, disableBatteryRdp, battery, rdp, highContrast, fullScreen, env -> active
    [InlineData(false, true, false, false, false, false, null, false)]
    [InlineData(true, true, false, false, false, false, null, true)]
    [InlineData(true, true, true, false, false, false, null, false)]
    [InlineData(true, false, true, false, false, false, null, true)]
    [InlineData(true, true, false, true, false, false, null, false)]
    [InlineData(true, false, false, true, false, false, null, true)]
    [InlineData(true, false, false, false, true, false, null, false)]
    [InlineData(true, false, false, false, false, true, null, false)]
    [InlineData(true, false, false, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false, true, true)]
    [InlineData(false, true, true, false, false, false, true, false)]
    public void PolicyResolutionRespectsOptInBatteryRdpHighContrastFullscreenAndEnvironment(
        bool optIn, bool disableBatteryRdp, bool battery, bool rdp, bool highContrast, bool fullScreen, bool? env, bool expected)
    {
        Assert.Equal(expected, DesignEffectsPolicy.Resolve(optIn, disableBatteryRdp, battery, rdp, highContrast, fullScreen, env));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("off", false)]
    [InlineData("OFF", false)]
    [InlineData("0", false)]
    [InlineData("on", true)]
    [InlineData("1", true)]
    [InlineData("junk", null)]
    public void EnvironmentOverrideParsesCleanly(string? raw, bool? expected)
    {
        Assert.Equal(expected, DesignEffectsPolicy.FromEnvironment(name => name == "MEOWCHAN_EFFECTS" ? raw : null));
    }

    [Theory]
    [InlineData("RDP-Tcp#0", null, true)]
    [InlineData("rdp-tcp#3", null, true)]
    [InlineData("Console", null, false)]
    [InlineData(null, "1", true)]
    [InlineData(null, null, false)]
    public void RdpEnvironmentDetectionHandlesWindowsAndXrdpSignals(string? sessionName, string? xrdp, bool expected)
    {
        bool actual = DesignEffectsPolicy.IsRdpFromEnvironment(name => name switch
        {
            "SESSIONNAME" => sessionName,
            "XRDP_SESSION" => xrdp,
            _ => null
        });
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void LinuxPowerSupplyDetectionDistinguishesBatteryDischargeFromAcMains()
    {
        using TempDirectory root = new();
        string ac = Directory.CreateDirectory(Path.Combine(root.Path, "AC")).FullName;
        string bat = Directory.CreateDirectory(Path.Combine(root.Path, "BAT0")).FullName;
        File.WriteAllText(Path.Combine(ac, "type"), "Mains\n");
        File.WriteAllText(Path.Combine(ac, "online"), "0\n");
        File.WriteAllText(Path.Combine(bat, "type"), "Battery\n");
        File.WriteAllText(Path.Combine(bat, "status"), "Discharging\n");
        Assert.True(DesignEffectsPolicy.ReadLinuxOnBattery(root.Path));

        File.WriteAllText(Path.Combine(ac, "online"), "1\n");
        Assert.False(DesignEffectsPolicy.ReadLinuxOnBattery(root.Path));

        File.WriteAllText(Path.Combine(ac, "online"), "0\n");
        File.WriteAllText(Path.Combine(bat, "status"), "Full\n");
        Assert.False(DesignEffectsPolicy.ReadLinuxOnBattery(root.Path));
    }

    [Fact]
    public void PortableSettingsExportCarriesGlowOnAndBatteryGuardOff()
    {
        Config source = new() { ElevationAndFocusGlow = true, DisableEffectsOnBatteryOrRdp = false };
        string json = SettingsTransfer.Export(source, "1.2.0").ToJsonString();
        Config restored = System.Text.Json.JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.True(restored.ElevationAndFocusGlow);
        Assert.False(restored.DisableEffectsOnBatteryOrRdp);
    }

    [Theory]
    [InlineData("Now drawing from 'Battery Power'\n -InternalBattery-0 (id=1) 80%; discharging", true)]
    [InlineData("Now drawing from 'AC Power'\n -InternalBattery-0 (id=1) 80%; charging", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MacPowerSourceParserDetectsBatteryButNotAcOrDesktops(string? output, bool expected) =>
        Assert.Equal(expected, DesignEffectsPolicy.ParseMacPowerSource(output));

    [Fact]
    public void DisabledEffectDoesNotObserveSystemSignals() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Assert.NotNull(Application.Current!.PlatformSettings);
        DesignEffectsPolicy.Install();
        try
        {
            DesignEffectsPolicy.SetSettings(false, true);
            Assert.False(DesignEffectsPolicy.IsObservingSystemSignals);
            DesignEffectsPolicy.SetSettings(true, true);
            Assert.True(DesignEffectsPolicy.IsObservingSystemSignals);
            DesignEffectsPolicy.SetSettings(false, true);
            Assert.False(DesignEffectsPolicy.IsObservingSystemSignals);
        }
        finally { DesignEffectsPolicy.ResetForTests(); }
    });

    [Fact]
    public void ConfigDefaultsAreOptInOffAndBatteryRdpGuardOnAndRoundTripThroughSerializationAndCopies()
    {
        Config config = new();
        Assert.False(config.ElevationAndFocusGlow);
        Assert.True(config.DisableEffectsOnBatteryOrRdp);

        config.ElevationAndFocusGlow = true;
        config.DisableEffectsOnBatteryOrRdp = false;
        Config cloned = config.Clone();
        Assert.True(cloned.ElevationAndFocusGlow);
        Assert.False(cloned.DisableEffectsOnBatteryOrRdp);

        Config copied = new();
        copied.CopyFrom(config);
        Assert.True(copied.ElevationAndFocusGlow);
        Assert.False(copied.DisableEffectsOnBatteryOrRdp);

        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(config);
        Assert.True(settingsCopied.ElevationAndFocusGlow);
        Assert.False(settingsCopied.DisableEffectsOnBatteryOrRdp);

        using TempDirectory directory = new();
        config.DownloadPath = directory.Path;
        config.SaveConfig(directory.Path);
        Config reloaded = Config.LoadConfig(directory.Path);
        Assert.True(reloaded.ElevationAndFocusGlow);
        Assert.False(reloaded.DisableEffectsOnBatteryOrRdp);
    }

    [Fact]
    public void Fx11KeysExistInEnglishGermanAndEveryBundledLanguagePack()
    {
        string[] keys =
        [
            "settings.elevationFocusGlow",
            "settings.elevationFocusGlow.hint",
            "settings.effectsBatteryRdp",
            "settings.effectsBatteryRdp.hint",
        ];

        foreach (string key in keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
            Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        }

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument doc = JsonDocument.Parse(stream);
            JsonElement strings = doc.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement val), $"{code}: missing {key}");
                string text = val.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), $"{code}: empty {key}");
                Assert.NotEqual(BuiltInCatalog.English[key], text);
            }
        }
    }

    private static XElement StylesRoot() => XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;

    private static XElement Theme(string theme) => StylesRoot().Descendants()
        .Single(element => element.Name.LocalName == "ResourceDictionary" && (string?)element.Attribute(X + "Key") == theme);

    private static XElement Entry(XElement scope, string key) => scope.Descendants()
        .Single(element => (string?)element.Attribute(X + "Key") == key);

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}

[Collection("Gallery viewer construction")]
public sealed class DesignEffectsFx11HostTests
{
    [Fact]
    public void AttachedTopLevelTogglesActiveClassWithOptInFullscreenAndBatterySignals() => BooruComponentDispatcher.Run(() =>
    {
        string? savedEnv = Environment.GetEnvironmentVariable("MEOWCHAN_EFFECTS");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Window window = new() { Width = 300, Height = 200 };
        try
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_EFFECTS", null);
            DesignEffectsPolicy.ResetForTests();
            int beforeSubs = DesignEffectsPolicy.Subscribers;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            DesignEffectsPolicy.Attach(window);
            Assert.Equal(beforeSubs + 1, DesignEffectsPolicy.Subscribers);
            Assert.DoesNotContain(DesignEffectsPolicy.ActiveClass, window.Classes);

            DesignEffectsPolicy.SetSettings(elevationAndFocusGlow: true, disableOnBatteryOrRdp: true);
            Assert.Contains(DesignEffectsPolicy.ActiveClass, window.Classes);

            window.WindowState = WindowState.FullScreen;
            Assert.DoesNotContain(DesignEffectsPolicy.ActiveClass, window.Classes);
            window.WindowState = WindowState.Normal;
            Assert.Contains(DesignEffectsPolicy.ActiveClass, window.Classes);

            DesignEffectsPolicy.SetSignalsForTests(onBattery: true, rdpSession: false, highContrast: false);
            Assert.DoesNotContain(DesignEffectsPolicy.ActiveClass, window.Classes);

            DesignEffectsPolicy.SetSettings(elevationAndFocusGlow: true, disableOnBatteryOrRdp: false);
            Assert.Contains(DesignEffectsPolicy.ActiveClass, window.Classes);

            DesignEffectsPolicy.SetSignalsForTests(onBattery: false, rdpSession: false, highContrast: true);
            Assert.DoesNotContain(DesignEffectsPolicy.ActiveClass, window.Classes);

            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(beforeSubs, DesignEffectsPolicy.Subscribers);
        }
        finally
        {
            if (window.IsVisible) window.Close();
            Environment.SetEnvironmentVariable("MEOWCHAN_EFFECTS", savedEnv);
            DesignEffectsPolicy.ResetForTests();
        }
    });

    [Fact]
    public void SettingsEditorLoadsResetsAndTracksDesignEffectsDraft() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();

        Config config = new() { ElevationAndFocusGlow = true, DisableEffectsOnBatteryOrRdp = false };
        SettingsEditor editor = new(config);
        try
        {
            ToggleSwitch glow = editor.FindControl<ToggleSwitch>("ElevationAndFocusGlowInput")!;
            ToggleSwitch guard = editor.FindControl<ToggleSwitch>("DisableEffectsOnBatteryOrRdpInput")!;
            Assert.True(glow.IsChecked);
            Assert.False(guard.IsChecked);
            Assert.False(editor.HasUnsavedChanges);

            glow.IsChecked = false;
            Assert.True(editor.HasUnsavedChanges);

            editor.CancelChanges();
            Assert.True(glow.IsChecked);
            Assert.False(guard.IsChecked);
            Assert.False(editor.HasUnsavedChanges);

            editor.IsAvailable = true;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.False(glow.IsChecked);
            Assert.True(guard.IsChecked);
        }
        finally
        {
            editor.Dispose();
        }
    });
}
