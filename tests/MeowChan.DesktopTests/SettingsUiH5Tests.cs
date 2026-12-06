using Avalonia;
using Avalonia.Controls;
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

            // The paired theme action buttons fill their column and keep both labels visible.
            Button colors = editor.FindControl<Button>("ThemeColorsButton")!;
            Button create = editor.FindControl<Button>("CreateThemeButton")!;
            Button import = editor.FindControl<Button>("ImportThemeButton")!;
            Assert.True(colors.IsEffectivelyVisible);
            Assert.True(create.IsEffectivelyVisible);
            Assert.True(import.IsEffectivelyVisible);

            Rect colorsBox = Box(colors, window), createBox = Box(create, window), importBox = Box(import, window);
            Assert.Equal(colorsBox.Right, createBox.Right, precision: 1);
            Assert.Equal(colorsBox.Right, importBox.Right, precision: 1);

            // Import label is fully inside the button (no wrap).
            TextBlock importLabel = Assert.Single(import.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == editor.ImportThemeLabel);
            Point importOrigin = importLabel.TranslatePoint(default, import)!.Value;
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
}
