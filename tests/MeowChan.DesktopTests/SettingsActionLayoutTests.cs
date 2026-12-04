using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsActionLayoutTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void PairedActionsFillTheirColumnAndKeepBothLabelsVisible(string language) => BooruComponentDispatcher.Run(() =>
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
            Settle();
            Button colors = Button("ThemeColorsButton");
            Button create = Button("CreateThemeButton");
            Button import = Button("ImportThemeButton");
            Button export = Button("ExportThemeButton");
            Button remove = Button("RemoveThemeButton");
            Assert.False(export.IsEffectivelyVisible);
            Assert.False(remove.IsEffectivelyVisible);

            foreach (int width in new[] { 1100, 420 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Rect colorBounds = Box(colors);
                Rect libraryBounds = AssertPair(create, import);
                Assert.Equal(colorBounds.X, libraryBounds.X, precision: 1);
                Assert.Equal(colorBounds.Right, libraryBounds.Right, precision: 1);
                AssertLabel(colors, editor.ThemeColorsOpenLabel);
                AssertLabel(create, editor.CreateThemeLabel);
                AssertLabel(import, editor.ImportThemeLabel);
            }

            editor.FindControl<ComboBox>("ThemeInput")!.SelectedItem =
                editor.ThemeChoices.Single(choice => choice.Value == customTheme!.Preference);
            Settle();
            AssertPair(export, remove);
            AssertLabel(export, editor.ExportThemeLabel);
            AssertLabel(remove, editor.RemoveThemeLabel);

            Assert.True(editor.RevealSetting(nameof(Config.DownloadPath)));
            Settle();
            var path = editor.FindControl<TextBox>("DownloadPathInput")!;
            Button browse = Button("BrowseButton");
            Button check = Button("CheckDestinationButton");
            Rect actions = AssertPair(browse, check);
            Assert.True(Box(path).Bottom <= actions.Y);
            Assert.Equal(Box(path).Right, actions.Right, precision: 1);
            AssertLabel(browse, editor.BrowseLabel);
            AssertLabel(check, editor.CheckDestinationLabel);
            AssertPair(Button("CancelSettingsButton"), Button("SaveSettingsButton"));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }

        Button Button(string name) => editor.FindControl<Button>(name)!;
        Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Rect AssertPair(Button left, Button right)
        {
            Assert.True(left.IsEffectivelyVisible && right.IsEffectivelyVisible);
            Rect first = Box(left), second = Box(right);
            Assert.True(first.Width > 0);
            Assert.Equal(first.Width, second.Width, precision: 1);
            Assert.Equal(first.Y, second.Y, precision: 1);
            Assert.Equal(first.Bottom, second.Bottom, precision: 1);
            Assert.Equal(8d, second.X - first.Right, precision: 1);
            return first.Union(second);
        }

        static void AssertLabel(Button button, string expected)
        {
            TextBlock label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == expected);
            Point origin = label.TranslatePoint(default, button)!.Value;
            Assert.InRange(origin.X + label.TextLayout.Width, 0, button.Bounds.Width + 1);
            Assert.InRange(origin.Y + label.TextLayout.Height, 0, button.Bounds.Height + 1);
        }
    });
}
