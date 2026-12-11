using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

// TS-40: the theme studio. The cadence, rollback and gate rules are tested on the pure classes with a fake clock; the samples and the tab
// frame are tested on the real controls. Colours keep their own tests (ThemeTrialSessionTests, ThemeConfiguratorTests).
[Collection("Localization")]
public sealed class ThemeStudioTests : IDisposable
{
    public ThemeStudioTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static Color C(string hex) => ThemeCustomization.ParseHex(hex);

    private sealed class Clock
    {
        private Action? _callback;
        public List<int> Delays { get; } = [];
        public bool IsArmed => _callback != null;
        public Action Schedule(int milliseconds, Action callback)
        {
            Delays.Add(milliseconds);
            _callback = callback;
            return () => { if (_callback == callback) _callback = null; };
        }
        public void Fire() { Action? callback = _callback; _callback = null; callback?.Invoke(); }
    }

    private static (ThemeStudioDraft Draft, ThemeStudioTrial Trial, List<ThemeStudioDimensions> Applied, Clock Clock) Studio(
        ThemeStudioDimensions? saved = null, Func<bool>? canShow = null)
    {
        ThemeStudioDraft draft = new(saved ?? ThemeStudioDimensions.Default);
        List<ThemeStudioDimensions> applied = [];
        Clock clock = new();
        ThemeStudioTrial trial = new(() => draft.Draft, () => draft.Saved, applied.Add, canShow, clock.Schedule);
        draft.Changed += trial.DraftChanged;
        return (draft, trial, applied, clock);
    }

    // ---- cadence ------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCadenceIs120MillisecondsForColoursAndTwoHundredFiftyForStructuralTokens()
    {
        Assert.Equal(120, ThemeTrialSession.CoalesceMilliseconds);
        Assert.Equal(250, ThemeStudioTrial.StructuralMilliseconds);
    }

    [Fact]
    public void NothingReachesTheWindowWhileTryInWindowIsOff()
    {
        var (draft, trial, applied, _) = Studio();
        draft.Edit(d => d with { UiTextPercent = 130 }, ThemeChangeKind.Structural);
        trial.Close();
        Assert.Empty(applied);
        Assert.False(trial.IsOn || trial.IsShowing);
    }

    [Fact]
    public void StructuralChangesCollapseToOneApplyPerIntervalAndTheNewestAlwaysArrives()
    {
        var (draft, trial, applied, clock) = Studio();
        trial.SetOn(true);
        Assert.Single(applied); // switching on shows the draft at once
        draft.Edit(d => d with { UiTextPercent = 110 }, ThemeChangeKind.Structural);
        Assert.Equal(2, applied.Count); // the first change applies at once ...
        Assert.Equal(250, clock.Delays[^1]);
        for (int percent = 111; percent <= 120; percent++) draft.Edit(d => d with { UiTextPercent = percent }, ThemeChangeKind.Structural);
        Assert.Equal(2, applied.Count); // ... the rest waits inside the interval
        Assert.True(trial.HasPending);
        clock.Fire();
        Assert.Equal(3, applied.Count);
        Assert.Equal(120, applied[^1].UiTextPercent);
        clock.Fire();
        Assert.Equal(3, applied.Count);
    }

    [Fact]
    public void DensityIsNotShownWhileTheControlIsDraggedAndFollowsOnRelease()
    {
        var (draft, trial, applied, _) = Studio();
        trial.SetOn(true);
        int before = applied.Count;
        trial.BeginDrag();
        for (int percent = 100; percent <= 125; percent += 5) draft.Edit(d => d with { DensityPercent = percent }, ThemeChangeKind.Density);
        Assert.Equal(before, applied.Count);
        Assert.True(trial.HasPending);
        trial.EndDrag();
        Assert.Equal(before + 1, applied.Count);
        Assert.Equal(125, applied[^1].DensityPercent);
        Assert.False(trial.HasPending);
    }

    [Fact]
    public void ADensityPresetChosenWithoutADragAppliesAtOnce()
    {
        var (draft, trial, applied, _) = Studio();
        trial.SetOn(true);
        draft.Edit(d => d with { Density = DensityPreset.Compact }, ThemeChangeKind.Density);
        Assert.Equal(DensityPreset.Compact, applied[^1].Density);
    }

    [Fact]
    public void ReleasingWithoutAChangeAppliesNothing()
    {
        var (_, trial, applied, _) = Studio();
        trial.SetOn(true);
        int before = applied.Count;
        trial.BeginDrag();
        trial.EndDrag();
        Assert.Equal(before, applied.Count);
    }

    // ---- gate ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void WhileTheColourGateRefusesTheDraftNoDimensionReachesTheWindowAndItFollowsWhenTheGateOpens()
    {
        bool open = false;
        var (draft, trial, applied, _) = Studio(canShow: () => open);
        trial.SetOn(true);
        draft.Edit(d => d with { ShapePercent = 0 }, ThemeChangeKind.Structural);
        Assert.Empty(applied);
        trial.Resume();
        Assert.Empty(applied);
        open = true;
        trial.Resume();
        Assert.Equal(0, Assert.Single(applied).ShapePercent);
    }

    // ---- rollback -----------------------------------------------------------------------------------------------------

    [Fact]
    public void CloseRestoresShapeDensityTextMotionDepthReaderAndMascot()
    {
        ThemeStudioDimensions saved = new() { UiTextPercent = 100, ReaderScheme = "Yotsuba", Mascot = null };
        var (draft, trial, applied, _) = Studio(saved);
        trial.SetOn(true);
        draft.Edit(d => d with
        {
            ShapePercent = 0, DensityPercent = 90, Density = DensityPreset.Compact, UiTextPercent = 140, MotionPercent = 0,
            OverlayDepth = 0, ReaderScheme = "Photon", Mascot = "pack:mascots/square-cat", Icons = "pack:icons/line"
        }, ThemeChangeKind.Structural);
        Assert.True(trial.IsShowing);
        Assert.Equal("pack:mascots/square-cat", applied[^1].Mascot);
        trial.Close();
        Assert.Equal(saved.Normalized(), applied[^1]);
        Assert.False(trial.IsShowing);
        Assert.Null(applied[^1].Mascot);
        Assert.Equal("Yotsuba", applied[^1].ReaderScheme);
    }

    [Fact]
    public void ClosingWhileAnIntervalIsWaitingDropsTheWaitingDraftAndRestoresAtOnce()
    {
        var (draft, trial, applied, clock) = Studio();
        trial.SetOn(true);
        draft.Edit(d => d with { UiTextPercent = 110 }, ThemeChangeKind.Structural);
        draft.Edit(d => d with { UiTextPercent = 120 }, ThemeChangeKind.Structural);
        trial.Close();
        Assert.False(clock.IsArmed);
        Assert.Equal(ThemeStudioDimensions.Default, applied[^1]);
        int count = applied.Count;
        clock.Fire();
        Assert.Equal(count, applied.Count);
    }

    [Fact]
    public void SwitchingOffRestoresAndCloseAfterApplyChangesNothing()
    {
        var (draft, trial, applied, _) = Studio();
        trial.SetOn(true);
        draft.Edit(d => d with { MotionPercent = 50 }, ThemeChangeKind.Structural);
        trial.SetOn(false);
        Assert.Equal(ThemeStudioDimensions.Default, applied[^1]);
        trial.SetOn(true);
        draft.Edit(d => d with { MotionPercent = 70 }, ThemeChangeKind.Structural);
        draft.MarkSaved(draft.Draft); // Apply: the draft is what is saved now
        trial.Close();
        Assert.Equal(70, applied[^1].MotionPercent);
    }

    // ---- values -------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryValueIsNormalizedIntoItsBoundsAndADraftIsAlwaysValid()
    {
        ThemeStudioDimensions wild = new()
        {
            ShapePercent = 900, DensityPercent = 5, UiTextPercent = 1, MotionPercent = 1000, OverlayDepth = 9, ReaderScheme = "nonsense"
        };
        ThemeStudioDimensions fitted = wild.Normalized();
        Assert.Equal(((int?)150, (int?)80, 90, 150, 2, ReaderPalette.AppTheme),
            (fitted.ShapePercent, fitted.DensityPercent, fitted.UiTextPercent, fitted.MotionPercent, fitted.OverlayDepth, fitted.ReaderScheme));
        ThemeStudioDraft draft = new(ThemeStudioDimensions.Default);
        Assert.True(draft.Edit(d => d with { ShapePercent = -40 }, ThemeChangeKind.Structural));
        Assert.Equal(0, draft.Draft.ShapePercent);
    }

    [Fact]
    public void ADefaultValueStaysUnsetSoTheThemesOwnValueWins()
    {
        Assert.Equal(PersonalDesignOverrides.Empty, ThemeStudioDimensions.Default.ToPersonal(PersonalDesignOverrides.Empty));
        PersonalDesignOverrides personal = new ThemeStudioDimensions { ShapePercent = 0, UiTextPercent = 120, Density = DensityPreset.Compact }
            .ToPersonal(PersonalDesignOverrides.Empty);
        Assert.Equal(0d, personal.ShapeScale);
        Assert.Equal(1.2, personal.TypePersonalScale);
        Assert.Equal(DensityPreset.Compact, personal.DensityPreset);
        Assert.Null(personal.MotionScale);
    }

    [Fact]
    public void TheProfileValuesRoundTripThroughTheDimensions()
    {
        Config config = new()
        {
            CompactDensity = true, UiTextPercent = 125, MotionDurationPercent = 40, OverlayDepth = 1, ReaderColorScheme = "Photon",
            MotionEasing = "linear",
            PersonalAppearance = new PersonalAppearance
            {
                ShapePercent = 100, DensityPercent = 100, ReaderFontDip = 20, ReaderLineHeightPercent = 170,
                UiFontFamily = "Fira Sans", ReadingFontFamily = "Noto Serif", MonoFontFamily = "Fira Code"
            }
        };
        ThemeStudioDimensions dimensions = ThemeStudioDimensions.From(config);
        Assert.Equal((DensityPreset.Compact, 125, 40, 1, "Photon"),
            (dimensions.Density, dimensions.UiTextPercent, dimensions.MotionPercent, dimensions.OverlayDepth, dimensions.ReaderScheme));
        Config other = new()
        {
            MotionEasing = config.MotionEasing,
            PersonalAppearance = config.PersonalAppearance with { ShapePercent = null, DensityPercent = null }
        };
        dimensions.WriteTo(other);
        Assert.Equal((true, 125, 40, 1, "Photon"),
            (other.CompactDensity, other.UiTextPercent, other.MotionDurationPercent, other.OverlayDepth, other.ReaderColorScheme));
        Assert.Equal(config.PersonalAppearance, other.PersonalAppearance);
        Assert.Equal(config.PersonalDesignTokens, dimensions.ToPersonal(config.PersonalDesignTokens));

        PersonalDesignOverrides inherited = (dimensions with { ShapePercent = null, DensityPercent = null }).ToPersonal(config.PersonalDesignTokens);
        Assert.Equal(config.PersonalDesignTokens with { ShapeScale = null, DensityScale = null }, inherited);
        Assert.Equal(1d, config.PersonalDesignTokens.ShapeScale);
        Assert.Equal(1d, config.PersonalDesignTokens.DensityScale);
        Dictionary<string, string> empty = [];
        ThemeTokenDocument theme = new(2, 1, new ThemePackageMetadata("example.density", "Density example", "1.0.0"), ThemeTokenTheme.Dark,
            new Dictionary<ThemeTokenTheme, ThemeVariantLayer>
            {
                [ThemeTokenTheme.Dark] = new(empty, empty, Shape: new(0.7), Density: new(DensityPreset.Comfortable, 1.15))
            });
        ResolvedDesignTokens explicitTokens = ThemeTokenResolver.Resolve(theme, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!;
        ResolvedDesignTokens inheritedTokens = ThemeTokenResolver.Resolve(theme, ThemeTokenTheme.Dark, inherited).Tokens!;
        Assert.Equal(1d, explicitTokens.Shape.Scale);
        Assert.Equal(0.7, inheritedTokens.Shape.Scale);
        Assert.Equal(DensityPreset.Compact, explicitTokens.Layout.Preset);
        Assert.Equal(1d, explicitTokens.Layout.DensityScale);
        Assert.Equal(0.85, inheritedTokens.Layout.DensityScale);
        ResolvedDesignTokens themeDensity = ThemeTokenResolver.Resolve(theme, ThemeTokenTheme.Dark, inherited with { DensityPreset = null }).Tokens!;
        Assert.Equal(DensityPreset.Comfortable, themeDensity.Layout.Preset);
        Assert.Equal(1.15, themeDensity.Layout.DensityScale);
    }

    [Fact]
    public void ResetAllReturnsEveryDimensionToTheDefaultAndMarkSavedMovesTheBaseline()
    {
        ThemeStudioDraft draft = new(new ThemeStudioDimensions { UiTextPercent = 130 });
        Assert.False(draft.IsDirty);
        Assert.True(draft.ResetAll());
        Assert.Equal(ThemeStudioDimensions.Default, draft.Draft);
        Assert.True(draft.IsDirty);
        draft.MarkSaved(draft.Draft);
        Assert.False(draft.IsDirty);
        Assert.False(draft.Edit(d => d, ThemeChangeKind.Structural));
    }

    // ---- contrast: fix button and sentence ---------------------------------------------------------------------------

    private static ThemeConfiguratorModel BlockedModel(ThemeTokenTheme theme)
    {
        ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
        model.SetRole(theme, ThemeUserColors.Text, model.Preview(theme).Palette.Colors["Workspace.Panel"]);
        return model;
    }

    [Theory]
    [InlineData((int)ThemeTokenTheme.Dark)]
    [InlineData((int)ThemeTokenTheme.Light)]
    public void FixContrastMakesARefusedDraftApplicableAndTouchesNothingElse(int themeValue)
    {
        ThemeTokenTheme theme = (ThemeTokenTheme)themeValue;
        ThemeConfiguratorModel model = BlockedModel(theme);
        Assert.NotNull(model.Block);
        Color panel = model.Preview(theme).Palette.Colors["Workspace.Panel"];
        int raised = 0;
        model.Changed += (_, _) => raised++;
        Assert.True(model.FixContrast() > 0);
        Assert.Equal(1, raised);
        Assert.Null(model.Block);
        Assert.True(model.CanApply);
        Assert.Equal(panel, model.Preview(theme).Palette.Colors["Workspace.Panel"]);
        ThemeTokenTheme other = theme == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
        Assert.Empty(model.Draft.For(other));
    }

    [Fact]
    public void FixContrastWithAnAcceptedDraftChangesNothing()
    {
        ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
        model.SetRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, C("#6DC793"));
        ThemeColorOverrides before = model.Draft;
        Assert.Equal(0, model.FixContrast());
        Assert.Same(before, model.Draft);
    }

    [Fact]
    public void FixContrastReachesTheTextMinimumNotJustAnyChange()
    {
        ThemeConfiguratorModel model = BlockedModel(ThemeTokenTheme.Dark);
        model.FixContrast();
        ThemeRoleView text = model.Role(ThemeTokenTheme.Dark, ThemeUserColors.Text);
        Assert.True(text.PairPasses);
        Assert.True(text.Ratio >= ContrastGate.TextMinimum);
    }

    [Fact]
    public void TheRefusalNamesTheVariantTheTextRoleTheSurfaceTheMeasuredRatioAndTheRequiredOne()
    {
        ThemeConfiguratorModel model = BlockedModel(ThemeTokenTheme.Dark);
        ThemeApplyBlock block = Assert.IsType<ThemeApplyBlock>(model.Block);
        ThemeContrastIssue issue = Assert.IsType<ThemeContrastIssue>(block.Issue);
        string text = ThemeColorsText.BlockText(block)!;
        Assert.Contains("Dark", text);
        Assert.Contains("“Text”", text);
        Assert.Contains(ThemeColorsText.KeyName(ThemeTokenTheme.Dark, issue.Background), text);
        Assert.Contains(ThemeColorsText.Ratio(issue.Ratio!.Value) + " : 1", text);
        Assert.Contains("4.5 : 1", text);
        Assert.True(issue.Ratio < ContrastGate.TextMinimum);
    }

    [Fact]
    public void ABlockWithoutAPairKeepsTheOlderSentence()
    {
        Assert.Equal("Can’t apply yet: some text colors in Light are too weak.",
            ThemeColorsText.BlockText(new ThemeApplyBlock(ThemeTokenTheme.Light, null, 3)));
    }

    // ---- samples ------------------------------------------------------------------------------------------------------

    private static ThemeColorPreviewCard Card(ThemeStudioDimensions dimensions)
    {
        ThemeColorPreviewCard card = new();
        card.Show(ThemePalette.Build(ThemePaletteTests.Base(ThemeTokenTheme.Dark)), "Dark");
        card.ShowDimensions(dimensions);
        return card;
    }

    [Fact]
    public void ShapeZeroMakesEverySampleSquareExceptTheTagPillAndAFullShapeKeepsTheRoleRadii() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorPreviewCard square = Card(new ThemeStudioDimensions { ShapePercent = 0 });
        foreach (Border sample in new[] { square.PanelBorder, square.AccentButton, square.FocusButton, square.Table, square.Dialog, square.ReaderPost, square.Toast, square.ErrorSurface })
            Assert.Equal(new CornerRadius(0), sample.CornerRadius);
        ThemeColorPreviewCard standard = Card(ThemeStudioDimensions.Default);
        Assert.Equal(new CornerRadius(ThemeColorPreviewCard.RadiusControl), standard.AccentButton.CornerRadius);
        Assert.Equal(new CornerRadius(ThemeColorPreviewCard.RadiusCard), standard.PanelBorder.CornerRadius);
        Assert.Equal(new CornerRadius(ThemeColorPreviewCard.RadiusPopup), standard.Dialog.CornerRadius);
        ThemeColorPreviewCard round = Card(new ThemeStudioDimensions { ShapePercent = 150 });
        Assert.Equal(new CornerRadius(ThemeColorPreviewCard.RadiusControl * 1.5), round.AccentButton.CornerRadius);
    });

    [Fact]
    public void ARadiusNeverExceedsHalfTheElementHeight() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorPreviewCard card = Card(new ThemeStudioDimensions { ShapePercent = 150 });
        Assert.All(new[] { card.AccentButton, card.FocusButton, card.Toast }, sample =>
            Assert.True(sample.CornerRadius.TopLeft <= ThemeColorPreviewCard.RowCompact * 1.25 / 2));
    });

    [Theory]
    [InlineData(DensityPreset.Compact, 100, 28)]
    [InlineData(DensityPreset.Normal, 100, 32)]
    [InlineData(DensityPreset.Comfortable, 100, 40)]
    [InlineData(DensityPreset.Compact, 80, 28)] // 22.4 would be below the 28 DIP hit area
    [InlineData(DensityPreset.Comfortable, 125, 50)]
    public void TableRowsFollowDensityAndNeverDropBelowTheHitArea(DensityPreset preset, int percent, double expected) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeColorPreviewCard card = Card(new ThemeStudioDimensions { Density = preset, DensityPercent = percent });
            Assert.All(card.TableRows, row => Assert.Equal(expected, row.Height));
        });

    [Fact]
    public void ShadowsAppearOnlyOnSurfacesOfTheirOwnAndFollowTheProfile() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorPreviewCard flat = Card(new ThemeStudioDimensions { OverlayDepth = 0 });
        Assert.Equal(0, flat.Dialog.BoxShadow.Count);
        Assert.Equal(0, flat.Toast.BoxShadow.Count);
        ThemeColorPreviewCard standard = Card(ThemeStudioDimensions.Default);
        ThemeColorPreviewCard subtle = Card(new ThemeStudioDimensions { OverlayDepth = 1 });
        Assert.Equal(24, standard.Dialog.BoxShadow[0].Blur);
        Assert.Equal(12, subtle.Dialog.BoxShadow[0].Blur);
        // Never on cards, rows, the post or the in-window overlay (D6).
        foreach (Border noShadow in new[] { standard.PanelBorder, standard.Table, standard.ReaderPost, standard.Overlay, standard.ErrorSurface })
            Assert.Equal(0, noShadow.BoxShadow.Count);
    });

    [Fact]
    public void TheReaderPostFollowsTheChosenSchemeAndAppThemeUsesTheThemesOwnColours() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemePalette palette = ThemePalette.Build(ThemePaletteTests.Base(ThemeTokenTheme.Dark));
        ThemeColorPreviewCard app = Card(ThemeStudioDimensions.Default);
        Assert.Equal(palette.Colors["Workspace.Card"], ((ISolidColorBrush)app.ReaderPost.Background!).Color);
        ThemeColorPreviewCard photon = Card(new ThemeStudioDimensions { ReaderScheme = "Photon" });
        Assert.Equal(ThemeCustomization.ParseHex(ReaderPalette.Find("Photon")!.Card), ((ISolidColorBrush)photon.ReaderPost.Background!).Color);
    });

    [Fact]
    public void TheSamplesAreDrawnFromTheDraftPaletteAndCoverButtonFocusTableDialogReaderAndOverlay() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemePalette palette = ThemePalette.Build(ThemePaletteTests.Base(ThemeTokenTheme.Light));
        ThemeColorPreviewCard card = new();
        card.Show(palette, "Light");
        Assert.Equal(palette.Colors["Workspace.Accent"], ((ISolidColorBrush)card.FocusButton.BorderBrush!).Color);
        Assert.Equal(2, card.FocusButton.BorderThickness.Left);
        Assert.Equal(3, card.TableRows.Count);
        Assert.Equal(palette.Colors["Workspace.Overlay"], ((ISolidColorBrush)card.Dialog.Background!).Color);
        Assert.Equal(palette.Colors["Workspace.Scrim"], ((ISolidColorBrush)card.Overlay.Background!).Color);
        Assert.NotNull(card.AccentButton.Background);
    });

    [Fact]
    public void TextSizeScalesTheSampleTextAndNeverTheWindowFrame() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorPreviewCard card = Card(new ThemeStudioDimensions { UiTextPercent = 150 });
        Assert.Equal(ThemeColorPreviewCard.BaseFontSize * 1.5, card.FocusText.FontSize);
        Assert.Equal(150, card.Dimensions.UiTextPercent);
        Assert.Equal(new CornerRadius(0), Card(new ThemeStudioDimensions { UiTextPercent = 150, ShapePercent = 0 }).CornerRadius);
    });

    // ---- the studio frame ---------------------------------------------------------------------------------------------

    private static ThemeColorsDialog Dialog(out List<ThemeStudioDimensions> applied, out List<ThemeColorOverrides> colors,
        ThemeStudioDimensions? saved = null, Func<string?, ThemeColorOverrides?, ThemeStudioEdit?, Task>? commit = null, Config? assets = null)
    {
        List<ThemeStudioDimensions> appliedDimensions = [];
        List<ThemeColorOverrides> liveColors = [];
        applied = appliedDimensions;
        colors = liveColors;
        ThemeStudioHost host = new(saved ?? ThemeStudioDimensions.Default, new ThemeStudioCapabilities(), appliedDimensions.Add, AssetConfig: assets);
        ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
        return new ThemeColorsDialog(model, ThemeTokenTheme.Dark, commit ?? ((_, _, _) => Task.CompletedTask), null, liveColors.Add, null, null, host);
    }

    [Fact]
    public void TheStudioHasTheSevenTabsInOrderEachWithItsOwnPage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorsDialog dialog = Dialog(out _, out _, assets: new Config());
        Assert.Equal(new[] { "colors", "shape", "type", "depth", "motion", "assets", "reader" }, ThemeColorsDialog.StudioTabIds);
        Assert.Equal(7, dialog.StudioTabs!.Items.Count);
        foreach (string id in ThemeColorsDialog.StudioTabIds) Assert.NotNull(dialog.StudioPage(id));
        Assert.Equal(new[] { "Colors", "Shape & density", "Text", "Depth & material", "Motion", "Icons & mascot", "Reader" },
            dialog.StudioTabs.Items.Cast<TabItem>().Select(item => item.Header?.ToString()).ToArray());
    });

    [Fact]
    public void AssetsTabPreviewsTheChosenMascotAndIconPackWithoutEditingSavedPreferences() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Config profile = new();
            ThemeColorsDialog dialog = Dialog(out _, out _, assets: profile);
            dialog.Show();
            try
            {
                dialog.StudioTabs!.SelectedIndex = Array.IndexOf(ThemeColorsDialog.StudioTabIds, "assets");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                ComboBox mascot = AssetControl<ComboBox>(dialog, "ThemeStudioMascotMode");
                ComboBox icons = AssetControl<ComboBox>(dialog, "ThemeStudioIconPack");
                Image preview = AssetControl<Image>(dialog, "ThemeStudioMascotPreview");
                Assert.Equal(SettingsEditor.BuildMascotModeChoices(), mascot.Items.OfType<SettingsEditor.SettingsChoice>());
                Assert.Equal(SettingsEditor.BuildIconPackChoices(profile), icons.Items.OfType<SettingsEditor.SettingsChoice>());
                Assert.Same(ThemeLogo.BuiltInBitmapFor(Avalonia.Styling.ThemeVariant.Dark), preview.Source);
                Assert.True(preview.IsEffectivelyVisible && preview.Bounds.Width > 0 && preview.Bounds.Height > 0);

                mascot.SelectedIndex = 2;
                Assert.Equal(Config.MascotModeHidden, dialog.StudioDraft!.Draft.Mascot);
                Assert.False(preview.IsVisible);
                icons.SelectedIndex = 1;
                Assert.Equal(IconRuntime.Feather, dialog.StudioDraft.Draft.Icons);
                StackPanel iconPreview = AssetControl<StackPanel>(dialog, "ThemeStudioIconPreview");
                Assert.Equal(3, iconPreview.Children.Count);
                Assert.All(iconPreview.Children, icon =>
                {
                    Border sample = Assert.IsType<Border>(icon);
                    Assert.True(sample.IsEffectivelyVisible);
                    Assert.NotNull(Assert.IsType<ImageBrush>(sample.OpacityMask).Source);
                    Assert.True(sample.Bounds.Width > 0);
                });
                Assert.Equal(Config.MascotModeBuiltin, profile.MascotMode);
                Assert.Equal(IconRuntime.UseTheme, profile.IconPreference);
            }
            finally
            {
                dialog.CloseWithOwner();
            }
        });

    private static T AssetControl<T>(ThemeColorsDialog dialog, string name) where T : Control =>
        Assert.Single(dialog.StudioPage("assets")!.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    [Fact]
    public void WithoutAHostTheDialogIsThePlainColourDialog() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
        ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Dark, _ => Task.CompletedTask);
        Assert.Null(dialog.StudioTabs);
        Assert.Null(dialog.StudioDraft);
    });

    [Theory]
    [InlineData("built-in")]
    [InlineData("edit")]
    [InlineData("create")]
    public void ApplyPublishesColorsAndDimensionsOnceAndKeepsBothDraftsOnSaveFailure(string kind) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        FieldInfo runtimeHost = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = runtimeHost.GetValue(null);
        string previousMascotMode = MascotStore.Mode;
        runtimeHost.SetValue(null, null);
        try
        {
            ThemeRuntime.Install(Application.Current!);
            Assert.True(ThemeRuntime.IsInstalled);
            Config config = new() { Theme = ThemePreference.Dark, DownloadPath = Path.Combine(profile.Path, "media") };
            config.PersonalAppearance = new PersonalAppearance
            {
                ShapePercent = 75, DensityPercent = 90, UiFontFamily = "Fira Sans", ReaderFontDip = 20, ReaderLineHeightPercent = 170
            };
            PersonalAppearance savedAppearance = config.PersonalAppearance;
            UserTheme? existing = null;
            if (kind == "edit")
            {
                Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Existing", ThemeTokenTheme.Dark, ThemeColorOverrides.Empty,
                    out UserThemeLibrary library, out existing));
                config.UserThemes = library;
                config.Theme = existing!.Preference;
            }
            config.SaveConfig(profile.Path);
            ThemeStudioDimensions savedDimensions = ThemeStudioDimensions.From(config);
            string savedTheme = config.Theme;
            List<Config> attempts = [];
            bool fail = true;
            SettingsWindow owner = new(config, candidate =>
            {
                attempts.Add(candidate);
                if (fail && candidate.UiTextPercent == 130) throw new IOException("Simulated settings write failure");
                candidate.SaveConfig(profile.Path);
                return Task.CompletedTask;
            });
            owner.Show();
            try
            {
                NumericUpDown densityInput = owner.Editor.FindControl<NumericUpDown>("DensityPercentInput")!;
                densityInput.SetCurrentValue(NumericUpDown.TextProperty, "115");
                owner.Editor.SelectedMonoFont = owner.Editor.MonoFontChoices.Single(choice => choice.Value == SystemFontCatalog.SystemChoice);
                string button = kind == "create" ? "CreateThemeButton" : "ThemeColorsButton";
                owner.Editor.FindControl<Button>(button)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ThemeColorsDialog dialog = Assert.IsType<ThemeColorsDialog>(owner.Editor.ThemeColorsWindow);
                if (kind == "create") dialog.ThemeNameInput.Text = "New theme";
                dialog.Model.SetRole(dialog.Variant, ThemeUserColors.Accent, C("#6DC793"));
                dialog.ShapeSlider.Slider.Value = 100;
                dialog.TypeSlider.Slider.Value = 130;
                dialog.MotionSlider.Slider.Value = 50;
                AssetControl<ComboBox>(dialog, "ThemeStudioMascotMode").SelectedIndex = 2;
                AssetControl<ComboBox>(dialog, "ThemeStudioIconPack").SelectedIndex = 1;
                ThemeColorOverrides colors = dialog.Model.Draft;
                ThemeStudioDraft draft = Assert.IsType<ThemeStudioDraft>(dialog.StudioDraft);
                ThemeStudioDimensions dimensions = draft.Draft;
                Assert.Equal(Config.MascotModeHidden, dimensions.Mascot);
                Assert.Equal(IconRuntime.Feather, dimensions.Icons);
                Assert.True(dialog.ApplyButton.IsEnabled);

                await dialog.ApplyNowAsync();

                Assert.Equal(Texts.T("theme.colors.saveFailed"), dialog.ErrorText.Text);
                Assert.True(dialog.IsVisible);
                Assert.True(dialog.Model.IsDirty);
                Assert.True(draft.IsDirty);
                Assert.Equal(ThemeColorOverrides.Empty, dialog.Model.Saved);
                Assert.Equal(savedDimensions, draft.Saved);
                Assert.Equal(colors, dialog.Model.Draft);
                Assert.Equal(dimensions, draft.Draft);
                foreach (Config unchanged in new[] { config, Config.LoadConfig(profile.Path) })
                {
                    Assert.Equal(savedTheme, unchanged.Theme);
                    Assert.Equal(existing, unchanged.ActiveUserTheme);
                    Assert.Equal(existing == null ? 0 : 1, unchanged.UserThemes.Themes.Length);
                    Assert.Equal(ThemeColorOverrides.Empty, unchanged.EffectiveThemeOverrides);
                    Assert.Equal(savedDimensions, ThemeStudioDimensions.From(unchanged));
                    Assert.Equal(savedAppearance, unchanged.PersonalAppearance);
                }
                Config attempted = Assert.Single(attempts);
                Assert.Equal(colors, attempted.EffectiveThemeOverrides);
                Assert.Equal(dimensions, ThemeStudioDimensions.From(attempted));
                Assert.Equal(savedAppearance with { ShapePercent = 100 }, attempted.PersonalAppearance);

                fail = false;
                await dialog.ApplyNowAsync();

                Assert.False(dialog.IsVisible);
                Assert.False(dialog.Model.IsDirty);
                Assert.False(draft.IsDirty);
                Assert.Equal(2, attempts.Count);
                Assert.Equal("115", densityInput.Text);
                Assert.Equal(SystemFontCatalog.SystemChoice, owner.Editor.SelectedMonoFont?.Value);
                Assert.Equal(Config.MascotModeHidden, owner.Editor.SelectedMascotMode?.Value);
                Assert.Equal(IconRuntime.Feather, owner.Editor.SelectedIconPack?.Value);
                foreach (Config saved in new[] { config, Config.LoadConfig(profile.Path) })
                {
                    Assert.Equal(colors, saved.EffectiveThemeOverrides);
                    Assert.Equal(dimensions, ThemeStudioDimensions.From(saved));
                    Assert.Equal(savedAppearance with { ShapePercent = 100 }, saved.PersonalAppearance);
                    Assert.Equal(kind == "create" ? "New theme" : existing?.Name, saved.ActiveUserTheme?.Name);
                    Assert.Equal(kind == "built-in" ? 0 : 1, saved.UserThemes.Themes.Length);
                    Assert.Equal(config.Theme, saved.Theme);
                }
            }
            finally
            {
                owner.Editor.ThemeColorsWindow?.CloseWithOwner();
                owner.CloseWithoutAsking();
            }
        }
        finally
        {
            MascotStore.SetMode(previousMascotMode);
            runtimeHost.SetValue(null, previousHost);
        }
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    [InlineData("owner")]
    public void DismissingTheStudioRestoresColorsAndDimensionsTogether(string dismiss) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeStudioDimensions saved = new() { UiTextPercent = 110, ReaderScheme = "Yotsuba" };
        int commits = 0;
        ThemeColorsDialog dialog = Dialog(out var applied, out var colors, saved,
            (_, _, _) => { commits++; return Task.CompletedTask; });
        dialog.Show();
        try
        {
            dialog.Model.ApplyPreset(ThemeAccentPresets.Find("green")!);
            dialog.TypeSlider.Slider.Value = 130;
            dialog.MotionSlider.Slider.Value = 50;
            dialog.StudioDraft!.Edit(d => d with { ReaderScheme = "Photon" }, ThemeChangeKind.Structural);
            Assert.Empty(applied);
            Assert.Empty(colors);
            dialog.TryCheckBox.IsChecked = true;
            Assert.True(dialog.StudioTrial!.IsShowing);
            Assert.Equal(dialog.StudioDraft.Draft, applied[^1]);
            Assert.Equal(dialog.Model.Draft, colors[^1]);

            if (dismiss == "owner") dialog.CloseWithOwner();
            else
            {
                if (dismiss == "escape")
                {
                    KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                    dialog.RaiseEvent(escape);
                    Assert.True(escape.Handled);
                }
                else if (dismiss == "cancel") dialog.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else dialog.Close();

                Assert.True(dialog.IsVisible);
                Window prompt = Assert.Single(dialog.OwnedWindows, window => window.IsVisible);
                Button discard = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, Texts.T("dialog.discardChanges")));
                discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await BooruTestSupport.WaitAsync(() => !dialog.IsVisible, "the studio to close after discarding its drafts");

            Assert.Equal(saved, applied[^1]);
            Assert.Equal(dialog.Model.Saved, colors[^1]);
            Assert.Equal(0, commits);
        }
        finally { if (dialog.IsVisible) dialog.CloseWithOwner(); }
    });

    [Fact]
    public void ApplyCommitsDimensionsOnceWhenColorsAreUnchanged() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        List<(ThemeColorOverrides? Colors, ThemeStudioEdit? Dimensions)> commits = [];
        ThemeColorsDialog dialog = Dialog(out _, out _, commit: (_, colors, dimensions) =>
        {
            commits.Add((colors, dimensions));
            return Task.CompletedTask;
        });
        dialog.Show();
        try
        {
            dialog.TypeSlider.Slider.Value = 120;
            Assert.True(dialog.ApplyButton.IsEnabled);
            await dialog.ApplyNowAsync();

            var (colors, dimensions) = Assert.Single(commits);
            Assert.Null(colors);
            ThemeStudioEdit edit = Assert.IsType<ThemeStudioEdit>(dimensions);
            Assert.Equal(ThemeStudioDimensions.Default, edit.Baseline);
            Assert.Equal(120, edit.Draft.UiTextPercent);
            Assert.False(dialog.StudioDraft!.IsDirty);
        }
        finally { if (dialog.IsVisible) dialog.CloseWithOwner(); }
    });

    [Fact]
    public void AControlCannotLeaveItsBoundsThroughTheStudio() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorsDialog dialog = Dialog(out _, out _);
        Assert.Equal(Config.UiTextPercentMinimum, dialog.TypeSlider.Slider.Minimum);
        Assert.Equal(Config.UiTextPercentMaximum, dialog.TypeSlider.Slider.Maximum);
        Assert.Equal(Config.MotionDurationPercentMaximum, dialog.MotionSlider.Slider.Maximum);
        Assert.Equal((double)ThemeStudioDimensions.ShapeMaximum, dialog.ShapeSlider.Slider.Maximum);
        dialog.TypeSlider.Slider.Value = 400;
        Assert.Equal(Config.UiTextPercentMaximum, dialog.StudioDraft!.Draft.UiTextPercent);
    });

    [Fact]
    public void ControlsWhoseOwnerPackageIsNotThereYetAreDisabledWithAnExplanation() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorsDialog dialog = Dialog(out _, out _);
        Assert.False(dialog.ShapeSlider.Enabled);
        Assert.False(dialog.DensitySlider.Enabled);
        Assert.Null(dialog.StudioPage("assets"));
        Assert.Equal(new[] { "Colors", "Shape & density", "Text", "Depth & material", "Motion", "Reader" },
            dialog.StudioTabs!.Items.Cast<TabItem>().Select(item => item.Header?.ToString()).ToArray());
        Assert.Contains(Texts.T("theme.studio.unavailable"), dialog.ShapeSlider.HintText.Text);
        Assert.True(dialog.TypeSlider.Enabled);
    });

    [Fact]
    public void TheShapeAndDensityControlsDistinguishInheritanceFromAnExplicitHundredPercent() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeStudioHost host = new(ThemeStudioDimensions.Default, new ThemeStudioCapabilities(Shape: true, DensityFactor: true), _ => { });
        ThemeColorsDialog dialog = new(new ThemeConfiguratorModel(ThemeColorOverrides.Empty, ThemePaletteTests.Base),
            ThemeTokenTheme.Dark, (_, _, _) => Task.CompletedTask, null, null, null, null, host);
        Assert.True(dialog.ShapeInheritBox.IsChecked == true && dialog.DensityInheritBox.IsChecked == true);
        Assert.Equal(2, dialog.DensityPresetBox.Items.Count);
        dialog.ShapeInheritBox.IsChecked = false;
        dialog.DensityInheritBox.IsChecked = false;
        Assert.True(dialog.ShapeSlider.Enabled && dialog.DensitySlider.Enabled);
        Assert.Equal(100, dialog.StudioDraft!.Draft.ShapePercent);
        Assert.Equal(100, dialog.StudioDraft.Draft.DensityPercent);
        dialog.DensityPresetBox.SelectedIndex = 0;
        Assert.Equal(DensityPreset.Compact, dialog.StudioDraft.Draft.Density);
        Assert.Equal(100, dialog.StudioDraft.Draft.DensityPercent);
        dialog.DensityInheritBox.IsChecked = true;
        Assert.Null(dialog.StudioDraft.Draft.DensityPercent);
        Assert.Equal(DensityPreset.Compact, dialog.StudioDraft.Draft.Density);
    });

    [Theory]
    [InlineData("default")]
    [InlineData("compact")]
    [InlineData("imported")]
    public void LiveTrialEscapeAndColorApplyPreservePersonalAppearance(string profileKind) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        FieldInfo runtimeHost = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = runtimeHost.GetValue(null);
        runtimeHost.SetValue(null, null);
        try
        {
            Config config = profileKind switch
            {
                "compact" => JsonSerializer.Deserialize("""{"CompactDensity":true,"ReadingFontSize":"Large"}""", ConfigJsonContext.Default.Config)!,
                "imported" => Assert.IsType<Config>(SettingsTransfer.TryImport("""
                    {"CompactDensity":true,"MotionEasing":"linear","ReaderColorScheme":"Sepia","PersonalAppearance":
                        {"ShapePercent":65,"DensityPercent":110,"UiFontFamily":"Fira Sans","ReadingFontFamily":"Noto Serif",
                        "MonoFontFamily":"Fira Code","ReaderFontDip":20,"ReaderLineHeightPercent":170}}
                    """).Settings),
                _ => new Config()
            };
            config.Theme = ThemePreference.Dark;
            config.DownloadPath = Path.Combine(profile.Path, "media");
            config.SaveConfig(profile.Path);
            PersonalAppearance savedAppearance = config.PersonalAppearance;
            ThemeStudioDimensions savedDimensions = ThemeStudioDimensions.From(config);
            ThemeRuntime.Install(Application.Current!);
            Assert.True(ThemeRuntime.TryApplyConfiguration(config, out _));
            ResolvedDesignTokens savedTokens = ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!;
            SettingsWindow owner = new(config, candidate => { candidate.SaveConfig(profile.Path); return Task.CompletedTask; });
            owner.Show();
            try
            {
                ThemeColorsDialog OpenStudio()
                {
                    owner.Editor.FindControl<Button>("ThemeColorsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return Assert.IsType<ThemeColorsDialog>(owner.Editor.ThemeColorsWindow);
                }

                ThemeColorsDialog dialog = OpenStudio();
                Assert.Equal(savedDimensions, dialog.StudioDraft!.Saved);
                dialog.ShapeInheritBox.IsChecked = false;
                dialog.ShapeSlider.Slider.Value = 45;
                dialog.TryCheckBox.IsChecked = true;
                ResolvedDesignTokens live = ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!;
                Assert.Equal(0.45, live.Shape.Scale);
                Assert.Equal(savedTokens.Layout, live.Layout);
                Assert.Equal(savedTokens.Typography, live.Typography);
                Assert.Equal(savedTokens.Motion, live.Motion);
                dialog.TryCheckBox.IsChecked = false;
                Assert.Equal(savedTokens.Shape, ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Shape);

                dialog.TryCheckBox.IsChecked = true;
                KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(escape);
                Assert.True(escape.Handled);
                Window prompt = Assert.Single(dialog.OwnedWindows, window => window.IsVisible);
                Button discard = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, Texts.T("dialog.discardChanges")));
                discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => owner.Editor.ThemeColorsWindow == null, "the studio to close after Escape");
                Assert.Equal(savedTokens.Shape, ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Shape);
                Assert.Equal(savedAppearance, config.PersonalAppearance);

                dialog = OpenStudio();
                dialog.Model.SetRole(dialog.Variant, ThemeUserColors.Accent, C("#6DC793"));
                dialog.TryCheckBox.IsChecked = true;
                Assert.Equal(savedTokens.Typography, ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Typography);
                await dialog.ApplyNowAsync();

                Assert.False(dialog.IsVisible);
                foreach (Config saved in new[] { config, Config.LoadConfig(profile.Path) })
                {
                    Assert.False(saved.ThemeOverrides.IsEmpty);
                    Assert.Equal(savedAppearance, saved.PersonalAppearance);
                    Assert.Equal(savedDimensions, ThemeStudioDimensions.From(saved));
                    Assert.Equal(config.PersonalDesignTokens, saved.PersonalDesignTokens);
                }
                Assert.Equal(savedTokens.Layout, ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Layout);
                Assert.Equal(savedTokens.Typography, ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Typography);
            }
            finally
            {
                owner.Editor.ThemeColorsWindow?.CloseWithOwner();
                owner.CloseWithoutAsking();
            }
        }
        finally { runtimeHost.SetValue(null, previousHost); }
    });

    [Fact]
    public void ResetAllResetsTheDimensionsToo() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorsDialog dialog = Dialog(out _, out _, new ThemeStudioDimensions { UiTextPercent = 140 });
        Assert.True(dialog.ResetAllButton.IsEnabled);
        dialog.ResetAllButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ThemeStudioDimensions.Default, dialog.StudioDraft!.Draft);
    });

    [Fact]
    public void FixContrastIsOnlyEnabledWhileTheGateRefusesTheDraft() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeColorsDialog dialog = Dialog(out _, out _);
        Assert.False(dialog.FixContrastButton.IsEnabled);
        dialog.Model.SetRole(ThemeTokenTheme.Dark, ThemeUserColors.Text, dialog.Model.Preview(ThemeTokenTheme.Dark).Palette.Colors["Workspace.Panel"]);
        Assert.True(dialog.FixContrastButton.IsEnabled);
        Assert.False(dialog.ApplyButton.IsEnabled);
        dialog.FixContrastButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(dialog.FixContrastButton.IsEnabled);
        Assert.True(dialog.ApplyButton.IsEnabled);
    });
}
