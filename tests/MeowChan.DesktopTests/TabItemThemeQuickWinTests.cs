using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class TabItemThemeQuickWinTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void FlushCornersFollowTabStripPlacementAndShapeScaleZero(bool dark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

            TabItem topTab = new() { Header = "Top", Content = "Top page" };
            TabItem bottomTab = new() { Header = "Bottom", Content = "Bottom page" };
            TabItem leftTab = new() { Header = "Left", Content = "Left page" };
            TabItem rightTab = new() { Header = "Right", Content = "Right page" };

            TabControl topTabs = new() { TabStripPlacement = Dock.Top, Items = { topTab }, SelectedIndex = 0 };
            TabControl bottomTabs = new() { TabStripPlacement = Dock.Bottom, Items = { bottomTab }, SelectedIndex = 0 };
            TabControl leftTabs = new() { TabStripPlacement = Dock.Left, Items = { leftTab }, SelectedIndex = 0 };
            TabControl rightTabs = new() { TabStripPlacement = Dock.Right, Items = { rightTab }, SelectedIndex = 0 };

            Window window = new()
            {
                Width = 600,
                Height = 500,
                RequestedThemeVariant = ThemeRuntime.Variant(theme),
                Classes = { MotionPolicy.OffClass },
                Content = new StackPanel { Children = { topTabs, bottomTabs, leftTabs, rightTabs } }
            };
            try
            {
                window.Show();
                Settle(window);

                Border topPart = Part<Border>(topTab, "PART_RootBorder");
                Border bottomPart = Part<Border>(bottomTab, "PART_RootBorder");
                Border leftPart = Part<Border>(leftTab, "PART_RootBorder");
                Border rightPart = Part<Border>(rightTab, "PART_RootBorder");

                Assert.All(new[] { topTab, bottomTab, leftTab, rightTab }, tab => Assert.Equal(default, tab.CornerRadius));
                Assert.All(new[] { topPart, bottomPart, leftPart, rightPart }, part => Assert.Equal(default, part.CornerRadius));
                ApplyShapePercent(window, theme, 100);
                Assert.Equal(new CornerRadius(4, 4, 0, 0), topTab.CornerRadius);
                Assert.Equal(new CornerRadius(4, 4, 0, 0), topPart.CornerRadius);
                Assert.Equal(new Thickness(0, 0, 0, 2), topPart.BorderThickness);

                Assert.Equal(new CornerRadius(0, 0, 4, 4), bottomTab.CornerRadius);
                Assert.Equal(new CornerRadius(0, 0, 4, 4), bottomPart.CornerRadius);
                Assert.Equal(new Thickness(0, 3, 0, 0), bottomPart.BorderThickness);

                Assert.Equal(new CornerRadius(0, 4, 4, 0), leftTab.CornerRadius);
                Assert.Equal(new CornerRadius(0, 4, 4, 0), leftPart.CornerRadius);
                Assert.Equal(new Thickness(3, 0, 0, 0), leftPart.BorderThickness);

                Assert.Equal(new CornerRadius(4, 0, 0, 4), rightTab.CornerRadius);
                Assert.Equal(new CornerRadius(4, 0, 0, 4), rightPart.CornerRadius);
                Assert.Equal(new Thickness(0, 0, 3, 0), rightPart.BorderThickness);

                ApplyShapePercent(window, theme, 0);
                foreach ((TabItem tab, Border part) in new[]
                         {
                             (topTab, topPart), (bottomTab, bottomPart), (leftTab, leftPart), (rightTab, rightPart)
                         })
                {
                    Assert.Equal(default, tab.CornerRadius);
                    Assert.Equal(default, part.CornerRadius);
                    Assert.Same(part, Part<Border>(tab, "PART_RootBorder"));
                }

                ApplyShapePercent(window, theme, 150);
                Assert.Equal(new CornerRadius(6, 6, 0, 0), topTab.CornerRadius);
                Assert.Equal(new CornerRadius(0, 0, 6, 6), bottomTab.CornerRadius);
                Assert.Equal(new CornerRadius(0, 6, 6, 0), leftTab.CornerRadius);
                Assert.Equal(new CornerRadius(6, 0, 0, 6), rightTab.CornerRadius);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory, InlineData(false), InlineData(true)]
    public void HoverPressedAndDisabledStatesPreserveSelectionAndSuppressDisabledHover(bool dark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

            TabItem selectedTab = new() { Header = "Selected", Content = "Selected page" };
            TabItem unselectedTab = new() { Header = "Unselected", Content = "Unselected page" };
            TabItem disabledTab = new() { Header = "Disabled", Content = "Disabled page", IsEnabled = false };
            TabControl tabs = new() { Items = { selectedTab, unselectedTab, disabledTab }, SelectedIndex = 0 };

            Window window = new()
            {
                Width = 480,
                Height = 320,
                RequestedThemeVariant = ThemeRuntime.Variant(theme),
                Classes = { MotionPolicy.OffClass },
                Content = tabs
            };
            try
            {
                window.Show();
                Settle(window);

                Border selectedPart = Part<Border>(selectedTab, "PART_RootBorder");
                Border unselectedPart = Part<Border>(unselectedTab, "PART_RootBorder");
                Border disabledPart = Part<Border>(disabledTab, "PART_RootBorder");
                ContentPresenter selectedHeader = Part<ContentPresenter>(selectedTab, "PART_HeaderPresenter");
                ContentPresenter unselectedHeader = Part<ContentPresenter>(unselectedTab, "PART_HeaderPresenter");
                ContentPresenter disabledHeader = Part<ContentPresenter>(disabledTab, "PART_HeaderPresenter");

                Color accent = TokenColor(window, "Workspace.Accent");
                Color accentSurface = TokenColor(window, "Workspace.AccentSurface");
                Color hover = TokenColor(window, "Workspace.Hover");
                Color segmentPressed = TokenColor(window, "Workspace.SegmentPressed");
                Color text = TokenColor(window, "Workspace.Text");
                Color muted = TokenColor(window, "Workspace.Muted");
                Color pointeroverLine = TokenColor(window, "TabItemLinePipePointeroverBorderBrush");
                Color pressedLine = TokenColor(window, "TabItemLinePipePressedBorderBrush");

                // Rest state
                Assert.Equal(1.0, selectedTab.Opacity);
                Assert.Equal(accent, ColorOf(selectedPart.BorderBrush));
                Assert.Equal(accentSurface, ColorOf(selectedPart.Background));
                Assert.Equal(text, ColorOf(selectedHeader.Foreground));

                Assert.Equal(1.0, unselectedTab.Opacity);
                Assert.Equal(0, ColorOf(unselectedPart.BorderBrush).A);
                Assert.Equal(0, ColorOf(unselectedPart.Background).A);
                Assert.Equal(muted, ColorOf(unselectedHeader.Foreground));

                Assert.Equal(0.75, disabledTab.Opacity);
                Assert.NotNull(unselectedTab.Cursor);
                Assert.NotNull(disabledTab.Cursor);
                Assert.NotSame(unselectedTab.Cursor, disabledTab.Cursor);
                Assert.Equal(0, ColorOf(disabledPart.BorderBrush).A);
                Assert.Equal(0, ColorOf(disabledPart.Background).A);
                Assert.Equal(muted, ColorOf(disabledHeader.Foreground));

                // Pointerover on unselected tab shows preview border & hover surface; selected tab stays on Accent
                var unselectedState = (IPseudoClasses)unselectedTab.Classes;
                var selectedState = (IPseudoClasses)selectedTab.Classes;
                unselectedState.Set(":pointerover", true);
                selectedState.Set(":pointerover", true);
                Settle(window);

                Assert.Equal(hover, ColorOf(unselectedPart.Background));
                Assert.Equal(pointeroverLine, ColorOf(unselectedPart.BorderBrush));
                Assert.Equal(text, ColorOf(unselectedHeader.Foreground));

                Assert.Equal(accentSurface, ColorOf(selectedPart.Background));
                Assert.Equal(accent, ColorOf(selectedPart.BorderBrush));
                Assert.Equal(text, ColorOf(selectedHeader.Foreground));

                // Pressed on unselected tab (while pointerover) uses SegmentPressed + pressed indicator line
                unselectedState.Set(":pressed", true);
                Settle(window);

                Assert.Equal(segmentPressed, ColorOf(unselectedPart.Background));
                Assert.Equal(pressedLine, ColorOf(unselectedPart.BorderBrush));
                Assert.Equal(text, ColorOf(unselectedHeader.Foreground));

                unselectedState.Set(":pressed", false);
                unselectedState.Set(":pointerover", false);
                selectedState.Set(":pointerover", false);
                Settle(window);

                // Disabled tab ignores :pointerover and :pressed
                var disabledState = (IPseudoClasses)disabledTab.Classes;
                disabledState.Set(":pointerover", true);
                Settle(window);

                Assert.Equal(0.75, disabledTab.Opacity);
                Assert.Equal(0, ColorOf(disabledPart.Background).A);
                Assert.Equal(0, ColorOf(disabledPart.BorderBrush).A);
                Assert.Equal(muted, ColorOf(disabledHeader.Foreground));

                disabledState.Set(":pointerover", false);
                disabledState.Set(":pressed", true);
                Settle(window);

                Assert.Equal(0, ColorOf(disabledPart.Background).A);
                Assert.Equal(0, ColorOf(disabledPart.BorderBrush).A);
                Assert.Equal(muted, ColorOf(disabledHeader.Foreground));
                disabledState.Set(":pressed", false);

                // Selected disabled tab retains Accent border + AccentSurface with Muted text and 0.75 opacity even on hover
                selectedTab.IsEnabled = false;
                selectedState.Set(":pointerover", true);
                Settle(window);

                Assert.Equal(0.75, selectedTab.Opacity);
                Assert.NotSame(unselectedTab.Cursor, selectedTab.Cursor);
                Assert.Equal(accentSurface, ColorOf(selectedPart.Background));
                Assert.Equal(accent, ColorOf(selectedPart.BorderBrush));
                Assert.Equal(muted, ColorOf(selectedHeader.Foreground));
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void DisabledStyleSetsArrowCursorInThemeDefinition()
    {
        XDocument doc = XDocument.Load(Root("Desktop/Theming/Controls/TabItem.axaml"));
        XElement disabledStyle = Assert.Single(doc.Descendants(), element =>
            element.Name.LocalName == "Style" && (string?)element.Attribute("Selector") == "^:disabled");
        Assert.Contains(disabledStyle.Elements(), setter =>
            setter.Name.LocalName == "Setter"
            && (string?)setter.Attribute("Property") == "Cursor"
            && (string?)setter.Attribute("Value") == "Arrow");
        Assert.Contains(disabledStyle.Elements(), setter =>
            setter.Name.LocalName == "Setter"
            && (string?)setter.Attribute("Property") == "Opacity"
            && (string?)setter.Attribute("Value") == "0.75");
    }

    private static void ApplyShapePercent(Window window, ThemeTokenTheme theme, int shapePercent)
    {
        var config = new Config { PersonalAppearance = new() { ShapePercent = shapePercent } };
        var resources = new ResourceDictionary();
        var tokens = ThemeTokenResolver.Resolve(null, theme, config.PersonalDesignTokens).Tokens!;
        // The shipping palette is square. A rounded sample makes the directional template binding observable.
        tokens = tokens with { Shape = tokens.Shape with { ControlDip = 4 * tokens.Shape.Scale } };
        DesignTokenRuntime.WriteResources(resources, tokens);
        window.Resources.MergedDictionaries.Add(resources);
        Settle(window);
    }

    private static Color TokenColor(Window window, string key) =>
        ColorOf(window.FindResource(window.ActualThemeVariant, key));

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static T Part<T>(Control control, string name) where T : Control =>
        Assert.Single(control.GetVisualDescendants().OfType<T>(), part => part.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
