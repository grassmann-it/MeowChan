using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ListBoxItemThemeQuickWinTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NormalListBoxItemUsesBodyTypographyWorkspaceTextAndTransparentBase(bool dark) =>
        RunItemScenario(dark, (window, item, presenter) =>
        {
            double bodySize = Assert.IsType<double>(window.FindResource(window.ActualThemeVariant, "Workspace.Type.Body.Size"));
            Color textColor = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Text"));

            Assert.Equal(bodySize, item.FontSize);
            Assert.Equal(bodySize, presenter.GetValue(TextElement.FontSizeProperty));
            Assert.Equal(textColor, ColorOf(item.Foreground));
            Assert.Equal(textColor, ColorOf(presenter.Foreground));
            Assert.Equal(Colors.Transparent, ColorOf(item.Background));
            Assert.Equal(Colors.Transparent, ColorOf(presenter.Background));
            Assert.Equal(1.0, item.Opacity);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledListBoxItemKeepsDimmedMutedAppearanceAcrossInteractionAndSelectionStates(bool dark) =>
        RunItemScenario(dark, (window, item, presenter) =>
        {
            Color disabledForeground = ColorOf(window.FindResource(window.ActualThemeVariant, "ListBoxItemDisabledForeground"));
            Color accentSurface = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.AccentSurface"));
            var pseudoClasses = (IPseudoClasses)item.Classes;

            item.IsEnabled = false;
            AssertDisabledLook(item, presenter, disabledForeground, Colors.Transparent);

            pseudoClasses.Set(":pointerover", true);
            AssertDisabledLook(item, presenter, disabledForeground, Colors.Transparent);

            pseudoClasses.Set(":pointerover", false);
            pseudoClasses.Set(":pressed", true);
            AssertDisabledLook(item, presenter, disabledForeground, Colors.Transparent);

            pseudoClasses.Set(":pressed", false);
            item.IsSelected = true;
            AssertDisabledLook(item, presenter, disabledForeground, accentSurface);

            pseudoClasses.Set(":pointerover", true);
            AssertDisabledLook(item, presenter, disabledForeground, accentSurface);
        });

    [Fact]
    public void ListBoxItemThemeDropsUnmappedKeysAndPlacesDisabledRulesAfterActiveStates()
    {
        string path = Root("Desktop/Theming/Controls/ListBoxItem.axaml");
        string source = File.ReadAllText(path);

        foreach (string unmapped in new[]
        {
            "ListBoxItemDefaultBackground",
            "ListBoxItemDisabledBackground",
            "ListBoxItemSelectedDisabledBackground"
        })
        {
            Assert.DoesNotContain(unmapped, source, StringComparison.Ordinal);
        }

        XDocument document = XDocument.Parse(source);
        XElement theme = Assert.Single(document.Root!.Elements(A + "ControlTheme"));
        string[] selectors = theme.Elements(A + "Style")
            .Select(style => (string?)style.Attribute("Selector") ?? string.Empty)
            .ToArray();

        int pointerover = Array.IndexOf(selectors, "^:pointerover:not(:disabled)");
        int pressed = Array.IndexOf(selectors, "^:pressed:not(:disabled)");
        int selected = Array.IndexOf(selectors, "^:selected:not(:disabled)");
        int disabled = Array.IndexOf(selectors, "^:disabled, ^:disabled:pointerover, ^:disabled:pressed");
        int selectedDisabled = Array.IndexOf(selectors, "^:selected:disabled, ^:selected:disabled:pointerover");

        Assert.True(pointerover >= 0);
        Assert.True(pressed > pointerover);
        Assert.True(selected > pressed);
        Assert.True(disabled > selected);
        Assert.True(selectedDisabled > disabled);
    }

    private static void RunItemScenario(bool dark, Action<Window, ListBoxItem, ContentPresenter> verify) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            var item = new ListBoxItem { Content = "Row" };
            var list = new ListBox { Items = { item } };
            var window = new Window
            {
                Width = 360,
                Height = 240,
                RequestedThemeVariant = ThemeRuntime.Variant(theme),
                Classes = { MotionPolicy.OffClass },
                Content = list
            };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                ContentPresenter presenter = Assert.Single(
                    item.GetVisualDescendants().OfType<ContentPresenter>(),
                    part => part.Name == "PART_ContentPresenter");
                verify(window, item, presenter);
            }
            finally
            {
                window.Close();
            }
        });

    private static void AssertDisabledLook(
        ListBoxItem item,
        ContentPresenter presenter,
        Color expectedForeground,
        Color expectedBackground)
    {
        Assert.Equal(0.75, item.Opacity);
        Assert.Equal(expectedForeground, ColorOf(item.Foreground));
        Assert.Equal(expectedForeground, ColorOf(presenter.Foreground));
        Assert.Equal(expectedBackground, ColorOf(item.Background));
        Assert.Equal(expectedBackground, ColorOf(presenter.Background));
    }

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static string Root(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
