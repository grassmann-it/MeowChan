using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThemeColorPickerContractTests : IDisposable
{
    public ThemeColorPickerContractTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void CuratedPalettesAreOpaqueIncludeAllAccentPresetsAndValidateBounds(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemeColorPalette palette = ThemeColorPalette.For(theme);

        Assert.Equal(8, palette.ColorCount);
        Assert.Equal(5, palette.ShadeCount);
        Assert.Equal(40, palette.AllColors.Count);
        Assert.All(palette.AllColors, color => Assert.Equal(byte.MaxValue, color.A));

        ThemePaletteBase builtIn = ThemePaletteTests.Base(theme);
        Color builtInAccent = builtIn.Colors["Workspace.Accent"];
        Assert.Contains(builtInAccent, palette.AllColors);
        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            Color expected = preset.For(theme) ?? builtInAccent;
            Assert.Contains(expected, palette.AllColors);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => palette.GetColor(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => palette.GetColor(palette.ColorCount, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => palette.GetColor(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => palette.GetColor(0, palette.ShadeCount));
    }

    [Fact]
    public void WcagContrastClassificationFollowsCutRatioAndAaAaaThresholds()
    {
        Assert.Equal(WcagContrastLevel.Fail, ThemeColorMath.WcagLevel(4.46, ContrastGate.TextMinimum));
        Assert.Equal(WcagContrastLevel.Aa, ThemeColorMath.WcagLevel(4.5, ContrastGate.TextMinimum));
        Assert.Equal(WcagContrastLevel.Aa, ThemeColorMath.WcagLevel(6.99, ContrastGate.TextMinimum));
        Assert.Equal(WcagContrastLevel.Aaa, ThemeColorMath.WcagLevel(7.0, ContrastGate.TextMinimum));
        Assert.Equal(WcagContrastLevel.Aaa, ThemeColorMath.WcagLevel(21.0, ContrastGate.TextMinimum));

        Assert.Equal(WcagContrastLevel.Fail, ThemeColorMath.WcagLevel(2.99, ContrastGate.GraphicMinimum));
        Assert.Equal(WcagContrastLevel.Aa, ThemeColorMath.WcagLevel(3.0, ContrastGate.GraphicMinimum));
        Assert.Equal(WcagContrastLevel.Aa, ThemeColorMath.WcagLevel(7.5, ContrastGate.GraphicMinimum));

        Color blue = ThemeCustomization.ParseHex("#074E85");
        Assert.Equal("RGB 7, 78, 133", ThemeColorMath.FormatRgb(blue));
        Assert.Equal((206, 95, 52), ThemeColorMath.RoundHsv(blue));
    }

    [Fact]
    public void PickerContrastAndAgainstSentencesFormatInEnglishAndGerman()
    {
        Color surface = ThemeCustomization.ParseHex("#EFECE6");
        Assert.Equal("7.5 : 1 – WCAG AAA (very good)", ThemeColorsText.PickerContrast(7.58, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("4.8 : 1 – WCAG AA (good)", ThemeColorsText.PickerContrast(4.87, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("3.2 : 1 – below WCAG AA (minimum 4.5 : 1)", ThemeColorsText.PickerContrast(3.29, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("2.4 : 1 – below WCAG AA (minimum 3.0 : 1)", ThemeColorsText.PickerContrast(2.49, ContrastGate.GraphicMinimum, isTextPair: false));
        Assert.Equal("Measured against: Surface (#EFECE6)", ThemeColorsText.PickerAgainst(ThemeColorsText.RoleName(ThemeUserColors.Surface), surface));

        Texts.SetLanguage("de");
        Assert.Equal("7,5 : 1 – WCAG AAA (sehr gut)", ThemeColorsText.PickerContrast(7.58, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("4,8 : 1 – WCAG AA (gut)", ThemeColorsText.PickerContrast(4.87, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("3,2 : 1 – unter WCAG AA (mindestens 4,5 : 1)", ThemeColorsText.PickerContrast(3.29, ContrastGate.TextMinimum, isTextPair: true));
        Assert.Equal("2,4 : 1 – unter WCAG AA (mindestens 3,0 : 1)", ThemeColorsText.PickerContrast(2.49, ContrastGate.GraphicMinimum, isTextPair: false));
        Assert.Equal("Verglichen mit: Fläche (#EFECE6)", ThemeColorsText.PickerAgainst(ThemeColorsText.RoleName(ThemeUserColors.Surface), surface));
    }

    [Fact]
    public void AllNewColorPickerKeysExistInAllTwelveLanguagesWithMatchingPlaceholders()
    {
        string[] keys =
        [
            "settings.accentColor.label",
            "settings.accentColor.hint",
            "settings.accentColor.sepiaHint",
            "settings.accentColor.classicHint",
            "theme.classicDark",
            "theme.classicLight",
            "settings.accentColor.choose",
            "theme.colors.picker.tabSpectrum",
            "theme.colors.picker.tabPalette",
            "theme.colors.picker.tabComponents",
            "theme.colors.picker.hexInput",
            "theme.colors.picker.reset",
            "theme.colors.picker.contrastAaa",
            "theme.colors.picker.contrastAa",
            "theme.colors.picker.contrastFailText",
            "theme.colors.picker.contrastFailMark",
            "theme.colors.picker.against",
        ];

        string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string english = BuiltInCatalog.English[key];
                string translated = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(translated), $"{code} {key}");
                Assert.NotEqual(key, translated);
                if (code != "en") Assert.NotEqual(english, translated);
                foreach (string placeholder in new[] { "{0}", "{1}" })
                    Assert.Equal(english.Contains(placeholder, StringComparison.Ordinal), translated.Contains(placeholder, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void ProjectAppStylesAndLegalNoticesRegisterAvaloniaAndSemiColorPicker()
    {
        string csproj = File.ReadAllText(ThemePaletteTests.Root("MeowChan.csproj"));
        string appAxaml = File.ReadAllText(ThemePaletteTests.Root("App.axaml"));

        Assert.Contains("Include=\"Avalonia.Controls.ColorPicker\" Version=\"$(MeowChanAvaloniaVersion)\"", csproj, StringComparison.Ordinal);
        Assert.Contains("Include=\"Semi.Avalonia.ColorPicker\" Version=\"$(SemiAvaloniaVersion)\"", csproj, StringComparison.Ordinal);
        Assert.Contains("<semi:ColorPickerSemiTheme />", appAxaml, StringComparison.Ordinal);

        OfflineLegalCatalog catalog = OfflineLegalCatalog.Load(ThemePaletteTests.Root(""));
        Assert.Null(catalog.Error);
        OfflineLegalCatalog.Entry avaloniaPicker = Assert.Single(catalog.Entries, e => e.Name == "Avalonia.Controls.ColorPicker");
        Assert.Equal("12.2.1", avaloniaPicker.Version);
        Assert.Contains("MIT License", avaloniaPicker.FullText);
        Assert.DoesNotContain("Section missing", avaloniaPicker.FullText);

        OfflineLegalCatalog.Entry semiPicker = Assert.Single(catalog.Entries, e => e.Name == "Semi.Avalonia.ColorPicker");
        Assert.Equal("12.1.0.2", semiPicker.Version);
        Assert.Contains("THE SOFTWARE IS PROVIDED", semiPicker.FullText);
        Assert.DoesNotContain("Section missing", semiPicker.FullText);
    }
}

[Collection("Avalonia global state")]
public sealed class ThemeColorPickerUiTests
{
    [Fact]
    public void ThemeColorPickerConfiguresSemiThemedColorViewWithPaletteHexRgbHsvWcagContrastAndReset() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            ThemeColorPicker picker = new();
            Window window = new() { Width = 440, Height = 560, Content = picker };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.False(picker.ColorView.IsAlphaEnabled);
                Assert.False(picker.ColorView.IsAlphaVisible);
                Assert.True(picker.ColorView.IsColorSpectrumVisible);
                Assert.True(picker.ColorView.IsColorPaletteVisible);
                Assert.True(picker.ColorView.IsColorComponentsVisible);
                Assert.True(picker.ColorView.IsColorModelVisible);
                Assert.True(picker.ColorView.IsHexInputVisible);
                Assert.Same(ThemeColorPalette.Light, picker.ColorView.Palette);
                Assert.Equal(8, picker.ColorView.PaletteColumnCount);
                Assert.Equal(40, picker.ColorView.PaletteColors!.Count());

                picker.SetPalette(ThemeTokenTheme.Dark);
                Assert.Same(ThemeColorPalette.Dark, picker.ColorView.Palette);

                picker.ColorView.ColorModel = ColorModel.Rgba;
                Assert.Equal(ColorModel.Rgba, picker.ColorView.ColorModel);
                picker.ColorView.ColorModel = ColorModel.Hsva;
                Assert.Equal(ColorModel.Hsva, picker.ColorView.ColorModel);
                picker.ColorView.SelectedIndex = (int)ColorViewTab.Palette;
                Assert.Equal((int)ColorViewTab.Palette, picker.ColorView.SelectedIndex);
                picker.ColorView.SelectedIndex = (int)ColorViewTab.Components;
                Assert.Equal((int)ColorViewTab.Components, picker.ColorView.SelectedIndex);

                int colorChanges = 0;
                int resets = 0;
                picker.ColorChanged += (_, _) => colorChanges++;
                picker.ResetRequested += (_, _) => resets++;

                Color surface = ThemeCustomization.ParseHex("#EFECE6");
                Color darkBlue = ThemeCustomization.ParseHex("#074E85");
                picker.Color = darkBlue;
                picker.SetContrast(surface, ThemeUserColors.Surface, ContrastGate.TextMinimum);
                Assert.Equal(0, colorChanges);
                Assert.Equal("#074E85", picker.HexText.Text);
                Assert.Contains("RGB 7, 78, 133", picker.ComponentsText.Text);
                Assert.Contains("HSV", picker.ComponentsText.Text);
                Assert.True(picker.ContrastCard.IsVisible);
                Assert.Contains("WCAG AAA", picker.ContrastText.Text);
                Assert.DoesNotContain("workspace-error", picker.ContrastText.Classes);
                Assert.Equal("Measured against: Surface (#EFECE6)", picker.ContrastAgainstText.Text);

                // Simulated user pick: translucent color is coerced opaque and contrast turns failing.
                picker.ColorView.Color = Color.FromArgb(0x80, surface.R, surface.G, surface.B);
                Assert.Equal(1, colorChanges);
                Assert.Equal(byte.MaxValue, picker.Color.A);
                Assert.Equal("#EFECE6", picker.HexText.Text);
                Assert.Contains("below WCAG AA", picker.ContrastText.Text);
                Assert.Contains("workspace-error", picker.ContrastText.Classes);

                Assert.False(picker.ResetButton.IsEnabled);
                picker.CanReset = true;
                Assert.True(picker.ResetButton.IsEnabled);
                picker.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, resets);

                Texts.SetLanguage("de");
                picker.ApplyTexts();
                Assert.Equal("Zurücksetzen", picker.ResetButton.Content);
                Assert.Equal("Fertig", picker.DoneButton.Content);
                Assert.Contains("unter WCAG AA", picker.ContrastText.Text);
                Assert.Equal("Verglichen mit: Fläche (#EFECE6)", picker.ContrastAgainstText.Text);
            }
            finally
            {
                window.Close();
                Texts.SetLanguage("en");
            }
        });

    [Fact]
    public void ThemeColorsDialogRowPickerEditsBlocksWeakContrastAndResetsRole() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Light, _ => Task.CompletedTask);
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                ThemeColorRow accent = dialog.Rows[0];
                Assert.Equal(ThemeUserColors.Accent, accent.Role.Id);

                accent.SetPickerOpen(true);
                Dispatcher.UIThread.RunJobs();
                Assert.True(accent.IsPickerOpen);
                PopupContentAssertions.Rendered(accent.PickerFlyout.Popup, "Theme color row picker");
                Assert.Same(ThemeColorPalette.Light, accent.Picker.ColorView.Palette);
                Assert.False(accent.Picker.CanReset);
                Assert.True(accent.Picker.ContrastCard.IsVisible);
                Assert.Contains("WCAG", accent.Picker.ContrastText.Text);

                Color green = ThemeCustomization.ParseHex("#1C5C36");
                accent.Picker.ColorView.Color = green;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(green, model.Role(ThemeTokenTheme.Light, ThemeUserColors.Accent).Color);
                Assert.Equal("#1C5C36", accent.HexBox.Text);
                Assert.True(accent.Picker.CanReset);
                Assert.True(dialog.ApplyButton.IsEnabled);
                Assert.Equal(green, dialog.Preview.Palette!.Colors["Workspace.Accent"]);

                Color panel = model.Preview(ThemeTokenTheme.Light).Palette.Colors["Workspace.Panel"];
                accent.Picker.ColorView.Color = panel;
                Dispatcher.UIThread.RunJobs();
                Assert.False(dialog.ApplyButton.IsEnabled);
                Assert.Contains("workspace-error", accent.Picker.ContrastText.Classes);
                Assert.Contains("below WCAG AA", accent.Picker.ContrastText.Text);

                accent.Picker.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(model.BuiltInAccent(ThemeTokenTheme.Light), model.Role(ThemeTokenTheme.Light, ThemeUserColors.Accent).Color);
                Assert.False(accent.Picker.CanReset);
                Assert.DoesNotContain("workspace-error", accent.Picker.ContrastText.Classes);

                accent.SetPickerOpen(false);
                Dispatcher.UIThread.RunJobs();
                Assert.False(accent.IsPickerOpen);
            }
            finally
            {
                dialog.CloseWithOwner();
                Texts.SetLanguage("en");
            }
        });

    [Fact]
    public void SettingsEditorAccentColorPickerAppliesValidAccentBlocksWeakContrastAndResets() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Texts.Initialize();
            Texts.SetLanguage("en");

            Config config = new() { Theme = ThemePreference.Light, DownloadPath = profile.Path };
            Config? committed = null;
            using SettingsEditor editor = new(config, candidate =>
            {
                committed = candidate;
                return Task.CompletedTask;
            })
            {
                IsAvailable = true
            };
            Window window = new() { Width = 1100, Height = 820, Content = editor };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button pickerButton = editor.FindControl<Button>("AccentColorPickerButton")!;
                Button resetButton = editor.FindControl<Button>("AccentColorResetButton")!;
                Assert.True(pickerButton.IsEffectivelyVisible);
                Assert.True(pickerButton.IsEnabled);
                Assert.False(resetButton.IsEnabled);
                Assert.Equal("#803B06", editor.AccentColorHex);
                Assert.True(editor.HasAccentColorContrast);
                Assert.Contains("WCAG", editor.AccentColorContrast);

                editor.AccentColorFlyout!.ShowAt(pickerButton);
                Dispatcher.UIThread.RunJobs();
                Assert.True(editor.AccentColorFlyout.IsOpen);
                Assert.Same(ThemeColorPalette.Light, editor.AccentColorPicker!.ColorView.Palette);
                Assert.False(editor.AccentColorApplyButton!.IsEnabled);

                // Weak contrast against Light surface (#EFECE6) blocks Apply.
                editor.AccentColorPicker.ColorView.Color = ThemeCustomization.ParseHex("#EFECE6");
                Dispatcher.UIThread.RunJobs();
                Assert.False(editor.AccentColorApplyButton.IsEnabled);
                Assert.True(editor.AccentColorStatusText!.IsVisible);
                Assert.Contains("workspace-error", editor.AccentColorPicker.ContrastText.Classes);

                // WCAG-passing green accent enables Apply and commits through the settings path.
                editor.AccentColorPicker.ColorView.Color = ThemeCustomization.ParseHex("#1C5C36");
                Dispatcher.UIThread.RunJobs();
                Assert.True(editor.AccentColorApplyButton.IsEnabled);
                Assert.False(editor.AccentColorStatusText.IsVisible);

                await editor.ApplyAccentColorAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(committed);
                Assert.Equal("#1C5C36", committed!.ThemeOverrides.Light["Workspace.Accent"]);
                Assert.Equal("#1C5C36", editor.AccentColorHex);
                Assert.True(editor.CanResetAccentColor);
                Assert.True(resetButton.IsEnabled);
                Assert.False(editor.AccentColorFlyout.IsOpen);

                // Reset restores the built-in Light accent.
                await editor.ResetAccentColorAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.False(committed.ThemeOverrides.Light.ContainsKey("Workspace.Accent"));
                Assert.Equal("#803B06", editor.AccentColorHex);
                Assert.False(editor.CanResetAccentColor);

                // Sepia uses a fixed palette and disables direct accent editing honestly.
                ComboBox themeInput = editor.FindControl<ComboBox>("ThemeInput")!;
                themeInput.SelectedItem = editor.ThemeChoices.Single(choice => choice.Value == ThemePreference.Sepia);
                Dispatcher.UIThread.RunJobs();
                Assert.False(editor.CanEditAccentColor);
                Assert.False(editor.CanResetAccentColor);
                Assert.Equal(Texts.T("settings.accentColor.sepiaHint"), editor.AccentColorHint);

                // Both Klassisch themes are fixed palettes too, with their own hint and their own base swatch.
                foreach ((string preference, string accent) in new[] { (ThemePreference.ClassicDark, "#82B3FF"), (ThemePreference.ClassicLight, "#803B06") })
                {
                    themeInput.SelectedItem = editor.ThemeChoices.Single(choice => choice.Value == preference);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(editor.CanEditAccentColor);
                    Assert.False(editor.CanResetAccentColor);
                    Assert.Equal(accent, editor.AccentColorHex);
                    Assert.Equal(Texts.T("settings.accentColor.classicHint"), editor.AccentColorHint);
                }
            }
            finally
            {
                window.Close();
                Texts.SetLanguage("en");
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AccentFlyoutKeepsItsOpeningBoundsAndFooterAsTheDraftChanges(bool nearWindowEdge) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
            using TempDirectory profile = new();
            Texts.Initialize();
            Texts.SetLanguage("en");
            using SettingsEditor editor = new(new Config { Theme = ThemePreference.Light, DownloadPath = profile.Path },
                _ => Task.CompletedTask) { IsAvailable = true };
            Window window = new() { Width = 1100, Height = 800, Content = editor };
            try
            {
                window.Show();
                Layout();
                Assert.Equal(800d, window.ClientSize.Height);
                Button anchor = editor.FindControl<Button>("AccentColorPickerButton")!;
                Point originalAnchor = BoundsInWindow(anchor).BottomLeft;
                Point openingAnchor = nearWindowEdge ? new Point(1000, 680) : new Point(480, 160);
                anchor.RenderTransform = new TranslateTransform(openingAnchor.X - originalAnchor.X, openingAnchor.Y - originalAnchor.Y);
                Layout();
                Rect anchorBounds = BoundsInWindow(anchor);
                Flyout flyout = editor.AccentColorFlyout!;
                flyout.ShowAt(anchor);
                Layout();

                Assert.True(flyout.IsOpen);
                Assert.True(flyout.Popup.IsUsingOverlayLayer);
                Control presenter = PopupContentAssertions.Rendered(flyout.Popup, "Accent color picker");
                ThemeColorPicker picker = editor.AccentColorPicker!;
                TextBlock status = editor.AccentColorStatusText!;
                Control statusSlot = status.GetVisualParent<Control>()!;
                Button apply = editor.AccentColorApplyButton!;
                Button cancel = presenter.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "AccentColorPickerCancel");
                ContentPresenter applyFace = Assert.Single(apply.GetVisualDescendants().OfType<ContentPresenter>(),
                    part => part.Name == "PART_ContentPresenter");
                ScrollViewer scroll = picker.FindAncestorOfType<ScrollViewer>()!;

                Rect popupBounds = BoundsInWindow(presenter);
                Rect applyBounds = BoundsInWindow(apply);
                Rect cancelBounds = BoundsInWindow(cancel);
                Rect statusBounds = BoundsInWindow(statusSlot);
                Assert.True(new Rect(window.ClientSize).Contains(popupBounds));
                Assert.True(popupBounds.Contains(applyBounds));
                Assert.True(popupBounds.Contains(cancelBounds));
                Assert.True(apply.IsEffectivelyVisible && cancel.IsEffectivelyVisible);
                Assert.True(applyBounds.Height > 0 && cancelBounds.Height > 0);
                Assert.Equal(status.LineHeight * 2, statusBounds.Height, 1);
                Assert.True(BoundsInWindow(scroll).Bottom <= Math.Min(applyBounds.Top, cancelBounds.Top));
                if (nearWindowEdge)
                {
                    Assert.True(popupBounds.Left < anchorBounds.Left);
                    Assert.True(popupBounds.Top < anchorBounds.Bottom);
                    Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                    scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height);
                    Layout();
                    Assert.True(scroll.Offset.Y > 0);
                    AssertStableBounds();
                    scroll.Offset = default;
                    Layout();
                }
                else
                {
                    Assert.Equal(anchorBounds.Left, popupBounds.Left, 0.5);
                    Assert.Equal(anchorBounds.Bottom, popupBounds.Top, 0.5);
                }

                Size hexSize = picker.HexText.DesiredSize;
                Size componentsSize = picker.ComponentsText.DesiredSize;
                Assert.Contains("tnum", picker.HexText.Classes);
                Assert.Contains("tnum", picker.ComponentsText.Classes);
                foreach ((string hex, bool blocked) in new[]
                {
                    ("#EFECE6", true), ("#1C5C36", false), ("#FFFFFF", true), ("#1C5C36", false)
                })
                {
                    picker.ColorView.Color = ThemeCustomization.ParseHex(hex);
                    Assert.True(presenter.IsMeasureValid && presenter.IsArrangeValid);
                    Layout();

                    Assert.Equal(hex, picker.HexText.Text);
                    Assert.Equal(blocked, status.IsVisible);
                    Assert.Equal(!blocked, apply.IsEnabled);
                    Assert.Equal(new Thickness(1), applyFace.BorderThickness);
                    Assert.Equal(hexSize, picker.HexText.DesiredSize);
                    Assert.Equal(componentsSize, picker.ComponentsText.DesiredSize);
                    if (blocked)
                    {
                        Assert.Equal(2, status.MaxLines);
                        Assert.Equal(TextTrimming.CharacterEllipsis, status.TextTrimming);
                        Assert.Equal(status.Text, ToolTip.GetTip(status));
                    }
                    AssertStableBounds();
                }

                anchor.RenderTransform = new TranslateTransform(380 - originalAnchor.X, 160 - originalAnchor.Y);
                Layout();
                AssertStableBounds();
                flyout.Hide();
                flyout.ShowAt(anchor);
                Layout();
                Assert.Equal(BoundsInWindow(anchor).Left, BoundsInWindow(presenter).Left, 0.5);
                Assert.Equal(BoundsInWindow(anchor).Bottom, BoundsInWindow(presenter).Top, 0.5);

                void AssertStableBounds()
                {
                    Assert.Equal(popupBounds, BoundsInWindow(presenter));
                    Assert.Equal(statusBounds, BoundsInWindow(statusSlot));
                    Assert.Equal(applyBounds, BoundsInWindow(apply));
                    Assert.Equal(cancelBounds, BoundsInWindow(cancel));
                }

                Rect BoundsInWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

                void Layout()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }
            finally
            {
                window.Close();
                Texts.SetLanguage("en");
            }
        });
}
