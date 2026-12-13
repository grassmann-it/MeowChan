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
    [InlineData("en", 960)]
    [InlineData("de", 960)]
    [InlineData("ru", 960)]
    [InlineData("en", 1380)]
    [InlineData("de", 1920)]
    public void FormFieldsAndThemeActionsStayCompact(string language, int width) => BooruComponentDispatcher.Run(() =>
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
        Window window = new() { Width = width, Height = 800, Content = editor };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Grid[] rows = editor.GetLogicalDescendants().OfType<Grid>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("settings-row")).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, row => AssertCompactRow(row, row.Bounds.Width >= 760));

            Button colors = editor.FindControl<Button>("ThemeColorsButton")!;
            Button create = editor.FindControl<Button>("CreateThemeButton")!;
            Button import = editor.FindControl<Button>("ImportThemeButton")!;
            Assert.True(colors.IsEffectivelyVisible);
            Assert.True(create.IsEffectivelyVisible);
            Assert.True(import.IsEffectivelyVisible);

            Rect colorsBox = Box(colors, window), createBox = Box(create, window), importBox = Box(import, window);
            Assert.Equal(colorsBox.Left, createBox.Left, precision: 1);
            Assert.Equal(createBox.Top, importBox.Top, precision: 1);
            Assert.Equal(8d, importBox.Left - createBox.Right, precision: 1);

            // Import label is fully inside the button (no wrap).
            TextBlock importLabel = Assert.Single(import.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == editor.ImportThemeLabel);
            Point importOrigin = importLabel.TranslatePoint(default, import)!.Value;
            Assert.False(Assert.Single(importLabel.TextLayout.TextLines).HasCollapsed);
            Assert.InRange(importOrigin.X + importLabel.TextLayout.Width, 0, import.Bounds.Width + 1);
            Assert.InRange(importOrigin.Y + importLabel.TextLayout.Height, 0, import.Bounds.Height + 1);

            var pages = editor.FindControl<StackPanel>("SettingsContent")!;
            var categoryLinks = editor.FindControl<StackPanel>("SettingsCategoryLinks")!;
            var checkedRows = new HashSet<Grid>();
            foreach (string category in categoryLinks.Children.OfType<ToggleButton>().Select(button => (string)button.Tag!))
            {
                editor.SelectCategory(category);
                Control? currentPage = pages.Children.FirstOrDefault(page => page.IsVisible);
                if (currentPage == null) continue;
                Control[] controls = SettingsEditor.SettingsControls(currentPage).ToArray();
                foreach (Expander group in controls.OfType<Expander>().Where(group => group.IsVisible))
                    group.IsExpanded = true;
                ContextGestures.Settle(window);
                foreach (Grid row in controls.OfType<Grid>().Where(row => row.Classes.Contains("settings-row")))
                {
                    bool pairedText = row.Children[1].GetLogicalDescendants().OfType<TextBox>()
                        .Any(text => text.Parent is Grid pair && !pair.Classes.Contains("settings-row") && pair.ColumnDefinitions.Count > 1);
                    double indentation = row.GetLogicalAncestors().OfType<Border>().Where(border => border.Classes.Contains("settings-conditional"))
                        .Sum(border => border.Margin.Left + border.Padding.Left);
                    double formWidth = editor.FindControl<Grid>("SettingsContentLayout")!.Bounds.Width;
                    AssertCompactRow(row, !pairedText && formWidth - indentation >= 760);
                    checkedRows.Add(row);
                }
            }
            Assert.All(pages.GetLogicalDescendants().OfType<Grid>()
                .Where(row => row.Classes.Contains("settings-row") && !row.GetLogicalAncestors()
                    .OfType<Control>().Any(control => control.Name == "SettingsBooruAccountsPage")),
                row => Assert.Contains(row, checkedRows));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }

        static Rect Box(Control control, Window window) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });

    private static void AssertCompactRow(Grid row, bool inline = false)
    {
        Assert.Equal(2, row.ColumnDefinitions.Count);
        Assert.True(row.ColumnDefinitions[0].Width.IsStar);
        Assert.Equal(inline ? 340 : 0, row.ColumnDefinitions[1].Width.Value);
        Assert.Equal(inline ? 24 : 0, row.ColumnSpacing);
        Assert.Equal(2, row.RowDefinitions.Count);
        Assert.All(row.RowDefinitions, definition => Assert.True(definition.Height.IsAuto));
        Control input = row.Children[1];
        Assert.Equal(inline ? 1 : 0, Grid.GetColumn(input));
        Assert.Equal(inline ? 0 : 1, Grid.GetRow(input));
        Assert.Equal(inline ? 0 : 8, row.RowSpacing);
        Assert.All(input.GetSelfAndLogicalDescendants().OfType<Control>().Where(control => control is ComboBox or TextBox),
            control => Assert.InRange(control.MaxWidth, 0, inline ? 340 : 400));
        if (row.IsEffectivelyVisible && row.Bounds.Width > 0)
        {
            Control label = row.Children[0];
            Point labelStart = label.TranslatePoint(default, row)!.Value;
            Point inputStart = input.TranslatePoint(default, row)!.Value;
            if (inline)
                Assert.InRange(inputStart.X - (labelStart.X + label.Bounds.Width), 23, 25);
            else
                Assert.InRange(inputStart.Y - (labelStart.Y + label.Bounds.Height), 7, 9);
        }
    }

    [Theory]
    [InlineData(759, false)]
    [InlineData(760, true)]
    [InlineData(761, true)]
    public void RowsUseTheAvailableWidthAndKeepBothRealRows(double width, bool inline)
    {
        Border border = SettingsRowFactory.Create([new TextBlock { Text = "Label" }], new ToggleSwitch());
        var row = Assert.IsType<Grid>(border.Child);
        var layout = new SettingsRowFactory.Layout(row);
        layout.Apply(width);
        AssertCompactRow(row, inline);
        layout.Apply(inline ? 759 : 760);
        AssertCompactRow(row, !inline);
        layout.Apply(width);
        AssertCompactRow(row, inline);
    }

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

            Grid[] rows = editor.GetLogicalDescendants().OfType<Grid>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("settings-row")).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, row => AssertCompactRow(row, row.Bounds.Width >= 760));

            // The three subsection headings use settings-subheading (H3) instead of section-title (H2).
            TextBlock windowMaterialHeading = editor.FindControl<TextBlock>("SettingsWindowMaterialEffectsHeading")!;
            Expander material = windowMaterialHeading.GetLogicalAncestors().OfType<Expander>().First();
            Assert.False(material.IsExpanded);
            material.IsExpanded = true;
            ContextGestures.Settle(window);
            Assert.True(windowMaterialHeading.IsEffectivelyVisible);
            Assert.Equal(editor.WindowMaterialEffectsLabel, windowMaterialHeading.Text);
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
