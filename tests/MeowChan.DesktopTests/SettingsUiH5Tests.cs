using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsUiH5Tests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void AllSettingsRowsUseUniform340ColumnAndThemeButtonsDoNotWrap(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Texts.Initialize();
        Texts.SetLanguage(language);
        Config config = new() { DownloadPath = profile.Path };
        Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Ocean", ThemeTokenTheme.Dark, ThemeColorOverrides.Empty,
            out UserThemeLibrary library, out UserTheme? customTheme));
        config.UserThemes = library;
        using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("The layout check must not save."))
        {
            IsAvailable = true
        };
        Window window = new() { Width = 1100, Height = 800, Content = editor };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // Every settings row uses the uniform *,340 column (no theme-actions-row exception).
            foreach (Grid row in editor.GetLogicalDescendants().OfType<Grid>().Where(row => row.Classes.Contains("settings-row")))
            {
                Assert.Equal(2, row.ColumnDefinitions.Count);
                Assert.True(row.ColumnDefinitions[0].Width.IsStar);
                Assert.True(row.ColumnDefinitions[1].Width.IsAbsolute);
                Assert.Equal(340, row.ColumnDefinitions[1].Width.Value);
            }

            // Both library actions fill the same column as the colour editor.
            Button colors = editor.FindControl<Button>("ThemeColorsButton")!;
            Button create = editor.FindControl<Button>("CreateThemeButton")!;
            Button import = editor.FindControl<Button>("ImportThemeButton")!;
            Assert.True(colors.IsEffectivelyVisible);
            Assert.True(create.IsEffectivelyVisible);
            Assert.True(import.IsEffectivelyVisible);

            Rect colorsBox = Box(colors, window), createBox = Box(create, window), importBox = Box(import, window);
            foreach (Rect action in new[] { createBox, importBox })
            {
                Assert.Equal(colorsBox.Left, action.Left, precision: 1);
                Assert.Equal(colorsBox.Right, action.Right, precision: 1);
            }
            Assert.Equal(8d, importBox.Top - createBox.Bottom, precision: 1);

            // Import label is fully inside the button (no wrap).
            TextBlock importLabel = Assert.Single(import.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == editor.ImportThemeLabel);
            Point importOrigin = importLabel.TranslatePoint(default, import)!.Value;
            Assert.False(Assert.Single(importLabel.TextLayout.TextLines).HasCollapsed);
            Assert.InRange(importOrigin.X + importLabel.TextLayout.Width, 0, import.Bounds.Width + 1);
            Assert.InRange(importOrigin.Y + importLabel.TextLayout.Height, 0, import.Bounds.Height + 1);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }

        static Rect Box(Control control, Window window) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });

    [Fact]
    public void FirstFooterUpButtonIsDisabledForPinnedDownloads() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        var editor = new FooterLayoutEditor();
        string[] pages = editor.ShownNumbering.ToArray();
        Assert.Equal("navigation.downloads", pages[0]);

        // The first row is Downloads, which is pinned and can never move up.
        Button firstUp = editor.MoveButtonOf(pages[0], up: true)!;
        Assert.False(firstUp.IsEnabled);

        // The last row cannot move down.
        Button lastDown = editor.MoveButtonOf(pages[^1], up: false)!;
        Assert.False(lastDown.IsEnabled);

        // A middle row can move up.
        Button secondUp = editor.MoveButtonOf(pages[1], up: true)!;
        Assert.True(secondUp.IsEnabled);
    });

    [Fact]
    public void SubheadingsCategoryHoverAndOpacitySliderDisplayMatchContract() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Texts.Initialize();
        Texts.SetLanguage("en");
        Config config = new() { DownloadPath = profile.Path };
        using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("The layout check must not save."))
        {
            IsAvailable = true
        };
        Window window = new() { Width = 1100, Height = 800, Content = editor };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // No settings-row may fall back to 280 DIP.
            Grid[] rows = editor.GetLogicalDescendants().OfType<Grid>().Where(row => row.Classes.Contains("settings-row")).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, row =>
            {
                Assert.Equal(2, row.ColumnDefinitions.Count);
                Assert.True(row.ColumnDefinitions[1].Width.IsAbsolute);
                Assert.Equal(340, row.ColumnDefinitions[1].Width.Value);
            });

            // The three subsection headings use settings-subheading (H3) instead of section-title (H2).
            TextBlock windowMaterialHeading = Assert.Single(editor.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Classes.Contains("settings-subheading")
                    && text.Text == editor.WindowMaterialEffectsLabel);
            TextBlock galleryPlaybackHeading = editor.FindControl<TextBlock>("SettingsGalleryPlaybackHeading")!;
            TextBlock systemNotificationsHeading = editor.FindControl<TextBlock>("SettingsSystemNotificationsHeading")!;
            foreach (TextBlock heading in new[] { windowMaterialHeading, galleryPlaybackHeading, systemNotificationsHeading })
            {
                Assert.Contains("settings-subheading", heading.Classes);
                Assert.Contains("workspace-field-label", heading.Classes);
                Assert.DoesNotContain("section-title", heading.Classes);
            }

            // Category toggle buttons sit on the 32 DIP height grid.
            StackPanel categories = editor.FindControl<StackPanel>("SettingsCategoryLinks")!;
            ToggleButton[] categoryButtons = categories.Children.OfType<ToggleButton>().ToArray();
            Assert.NotEmpty(categoryButtons);
            Assert.All(categoryButtons, button => Assert.Equal(32, button.MinHeight));

            // Both percent displays use tabular numerals and WindowMaterialOpacityDisplay tracks the slider live.
            Slider opacitySlider = editor.FindControl<Slider>("WindowMaterialOpacityInput")!;
            TextBlock opacityDisplay = editor.FindControl<TextBlock>("WindowMaterialOpacityDisplay")!;
            Assert.Contains("tnum", opacityDisplay.Classes);
            Assert.Equal(Texts.T("theme.colors.picker.percent", config.WindowMaterialOpacity), opacityDisplay.Text);

            opacitySlider.Value = 65;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(65, editor.WindowMaterialOpacity);
            Assert.Equal(Texts.T("theme.colors.picker.percent", 65), opacityDisplay.Text);

            Texts.SetLanguage("ja");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("theme.colors.picker.percent", 65), opacityDisplay.Text);

            Slider backdropSlider = editor.FindControl<Slider>("ViewerBackdropIntensityPercentInput")!;
            Grid backdropGrid = Assert.IsType<Grid>(backdropSlider.Parent);
            TextBlock backdropDisplay = Assert.Single(backdropGrid.Children.OfType<TextBlock>());
            Assert.Contains("tnum", backdropDisplay.Classes);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });
}
