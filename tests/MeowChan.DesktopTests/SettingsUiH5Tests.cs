using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using Microsoft.Extensions.Time.Testing;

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

            // Collapsed content can remain in the logical tree without an arranged rectangle.
            Grid[] rows = editor.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("settings-row")).ToArray();
            double currentFormWidth = editor.FindControl<Grid>("SettingsContentLayout")!.Bounds.Width;
            Assert.NotEmpty(rows);
            Assert.All(rows, row => AssertCompactRow(row, currentFormWidth >= 560));

            Button colors = editor.FindControl<Button>("ThemeColorsButton")!;
            Button create = editor.FindControl<Button>("CreateThemeButton")!;
            Button import = editor.FindControl<Button>("ImportThemeButton")!;
            Assert.True(colors.IsEffectivelyVisible);
            Assert.True(create.IsEffectivelyVisible);
            Assert.True(import.IsEffectivelyVisible);

            Rect colorsBox = Box(colors, window), createBox = Box(create, window), importBox = Box(import, window);
            Assert.Equal(colorsBox.Left, createBox.Left, precision: 1);
            Assert.Equal(colorsBox.Right, createBox.Right, precision: 1);
            Assert.Equal(createBox.Left, importBox.Left, precision: 1);
            Assert.Equal(createBox.Right, importBox.Right, precision: 1);
            Assert.Equal(8d, importBox.Top - createBox.Bottom, precision: 1);

            // Import label is fully inside the button (no wrap).
            TextBlock importLabel = Assert.Single(import.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == editor.ImportThemeLabel);
            Point importOrigin = importLabel.TranslatePoint(default, import)!.Value;
            Assert.False(Assert.Single(importLabel.TextLayout.TextLines).HasCollapsed);
            Assert.InRange(importOrigin.X + importLabel.TextLayout.Width, 0, import.Bounds.Width + 1);
            Assert.InRange(importOrigin.Y + importLabel.TextLayout.Height, 0, import.Bounds.Height + 1);

            var pages = editor.FindControl<StackPanel>("SettingsContent")!;
            var categoryLinks = editor.FindControl<StackPanel>("SettingsCategoryLinks")!;
            // The headless app has no OS registration service. Check the hidden actions first,
            // then arrange them so the same column and alignment checks cover the registration row.
            WrapPanel browserActions = Assert.Single(editor.SettingsFormControls().OfType<WrapPanel>(),
                panel => panel.Children.OfType<Button>().Any(button => Equals(button.Content, editor.RegisterBrowserLinkLabel)));
            Assert.False(editor.ShowBrowserLinkActions);
            Assert.False(browserActions.IsVisible);
            browserActions.IsVisible = true;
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
                    double formWidth = editor.FindControl<Grid>("SettingsContentLayout")!.Bounds.Width;
                    if (ReferenceEquals(row.Children[1], browserActions))
                        Assert.True(browserActions.IsEffectivelyVisible && browserActions.Bounds.Width > 0);
                    AssertCompactRow(row, formWidth >= 560);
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
        Assert.Equal(inline ? 280 : 0, row.ColumnDefinitions[1].Width.Value);
        Assert.Equal(inline ? 24 : 0, row.ColumnSpacing);
        Assert.Equal(row.Children.Any(child => Grid.GetRow(child) == 2) ? 3 : 2, row.RowDefinitions.Count);
        Assert.All(row.Children, child => Assert.InRange(Grid.GetRow(child), 0, row.RowDefinitions.Count - 1));
        Assert.All(row.RowDefinitions, definition => Assert.True(definition.Height.IsAuto));
        Control input = row.Children[1];
        Assert.Equal(inline ? 1 : 0, Grid.GetColumn(input));
        Assert.Equal(inline ? 0 : 1, Grid.GetRow(input));
        Assert.Equal(inline ? 0 : 8, row.RowSpacing);
        Assert.All(input.GetSelfAndLogicalDescendants().OfType<Control>().Where(control => control is ComboBox or TextBox),
            control => Assert.InRange(control.MaxWidth, 0, inline ? 280 : 400));
        if (row.IsEffectivelyVisible && row.Bounds.Width > 0)
        {
            Control label = row.Children[0];
            Point labelStart = label.TranslatePoint(default, row)!.Value;
            Point inputStart = input.TranslatePoint(default, row)!.Value;
            if (inline)
            {
                Assert.InRange(inputStart.X - (labelStart.X + label.Bounds.Width), 23, 281);
                Assert.InRange(labelStart.Y + label.Bounds.Height / 2 - inputStart.Y - input.Bounds.Height / 2, -1, 1);
                Assert.InRange(inputStart.X + input.Bounds.Width, row.Bounds.Width - 1, row.Bounds.Width + 1);
            }
            else
                Assert.InRange(inputStart.Y - (labelStart.Y + label.Bounds.Height), 7, 9);
        }
    }

    [Theory]
    [InlineData(559, false)]
    [InlineData(560, true)]
    [InlineData(561, true)]
    public void RowsUseTheAvailableWidthAndKeepBothRealRows(double width, bool inline)
    {
        Border border = SettingsRowFactory.Create([new TextBlock { Text = "Label" }], new ToggleSwitch());
        var row = Assert.IsType<Grid>(border.Child);
        var layout = new SettingsRowFactory.Layout(row);
        layout.Apply(width);
        AssertCompactRow(row, inline);
        layout.Apply(inline ? 559 : 560);
        AssertCompactRow(row, !inline);
        layout.Apply(width);
        AssertCompactRow(row, inline);
    }

    [Fact]
    public void DisposingTheEditorCancelsItsPendingSearch() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        FakeTimeProvider clock = new();
        SearchBox search;
        int posted = 0;
        using (SettingsEditor editor = new(new Config()))
        {
            search = Assert.IsType<SearchBox>(editor.FindControl<ContentControl>("SettingsSearchHost")!.Content);
            search.Clock = clock;
            search.Post = _ => posted++;
            search.Text = "downloads";
            Assert.True(search.IsQueryPending);
        }
        Assert.False(search.IsQueryPending);
        clock.Advance(search.Debounce);
        Assert.Equal(0, posted);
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

            // Collapsed content can remain in the logical tree without an arranged rectangle.
            Grid[] rows = editor.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("settings-row")).ToArray();
            double currentFormWidth = editor.FindControl<Grid>("SettingsContentLayout")!.Bounds.Width;
            Assert.NotEmpty(rows);
            Assert.All(rows, row => AssertCompactRow(row, currentFormWidth >= 560));

            // The three subsection headings use settings-subheading (H3) instead of section-title (H2).
            TextBlock windowMaterialHeading = editor.FindControl<TextBlock>("SettingsWindowMaterialEffectsHeading")!;
            Assert.Empty(windowMaterialHeading.GetLogicalAncestors().OfType<Expander>());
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
            Grid backdropGrid = backdropSlider.FindLogicalAncestorOfType<Grid>()!;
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
