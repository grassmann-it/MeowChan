using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GlobalChromeStyleQuickWinTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ScrollBarsUseThinSixDipThumbsAndHoverPressedTokensInBothThemes(bool dark, bool highContrast) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ScrollViewer viewer = new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            Content = new Border { Width = 800, Height = 800 }
        };
        Window window = CreateWindow(dark, 300, 200, viewer);
        try
        {
            if (highContrast) ApplyHighContrast(window);
            window.Show();
            Settle(window);

            Assert.Equal(10d, Assert.IsType<double>(window.FindResource(window.ActualThemeVariant, "ScrollBarThickness")));
            Assert.Equal(6d, Assert.IsType<double>(window.FindResource(window.ActualThemeVariant, "ScrollBarThumbThickness")));
            Assert.Equal(new CornerRadius(0), Assert.IsType<CornerRadius>(window.FindResource(window.ActualThemeVariant, "ScrollBarThumbCornerRadius")));

            ScrollBar vertical = Assert.Single(viewer.GetVisualDescendants().OfType<ScrollBar>(),
                bar => bar.Orientation == Orientation.Vertical);
            ScrollBar horizontal = Assert.Single(viewer.GetVisualDescendants().OfType<ScrollBar>(),
                bar => bar.Orientation == Orientation.Horizontal);

            Assert.Equal(10d, vertical.Bounds.Width, 0.5);
            Assert.Equal(10d, horizontal.Bounds.Height, 0.5);

            Color rest = ResourceColor(window, "ScrollBarThumbForeground");
            Color hover = ResourceColor(window, "ScrollBarThumbPointeroverForeground");

            foreach (ScrollBar bar in new[] { vertical, horizontal })
            {
                Assert.Equal(Colors.Transparent, ColorOf(bar.Background));
                Border track = Assert.Single(bar.GetVisualChildren().OfType<Border>());
                Assert.Equal(Colors.Transparent, ColorOf(track.Background));
                foreach (string name in new[] { "PART_LineUpButton", "PART_LineDownButton" })
                    Assert.False(Assert.Single(bar.GetVisualDescendants().OfType<RepeatButton>(), arrow => arrow.Name == name).IsVisible);
                Thumb thumb = Assert.Single(bar.GetVisualDescendants().OfType<Thumb>());
                double thickness = bar.Orientation == Orientation.Vertical ? thumb.Bounds.Width : thumb.Bounds.Height;
                Assert.True(Math.Abs(thickness - 6d) <= 0.5,
                    $"{window.ActualThemeVariant}/{bar.Orientation}/{thumb.Name}: thumb {thumb.Bounds}, bar {bar.Bounds}, clip {bar.ClipToBounds}");
                Assert.Equal(new CornerRadius(0), thumb.CornerRadius);
                Assert.NotNull(thumb.Cursor);
                Border thumbFace = Assert.Single(thumb.GetVisualChildren().OfType<Border>());
                Assert.Equal(new CornerRadius(0), thumbFace.CornerRadius);
                Assert.Equal(rest, ColorOf(thumb.Background));
                Assert.Equal(rest, ColorOf(thumbFace.Background));

                IPseudoClasses state = (IPseudoClasses)thumb.Classes;
                state.Set(":pointerover", true);
                Settle(window);
                Assert.Equal(hover, ColorOf(thumb.Background));
                Assert.Equal(hover, ColorOf(thumbFace.Background));

                state.Set(":pressed", true);
                Settle(window);
                Assert.Equal(hover, ColorOf(thumb.Background));
                Assert.Equal(hover, ColorOf(thumbFace.Background));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void ScrollBarThumbStatesMeetThreeToOneContrastAcrossSurfaces(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        IReadOnlyDictionary<string, string> colors = ThemePalette.Build(ThemePaletteTests.Base(theme)).ToContrastPalette().Values;
        foreach (string surface in new[] { "Workspace.Background", "Workspace.Panel", "Workspace.Card", "Workspace.Overlay" })
        {
            foreach (string stateToken in new[] { "ScrollBarThumbForeground", "ScrollBarThumbPointeroverForeground" })
            {
                double ratio = ContrastRules.Contrast(colors[stateToken], colors[surface]);
                Assert.True(ratio >= 3.0, $"{themeName}: {stateToken} on {surface} is {ratio:0.00}:1");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MenuSeparatorsUseStrongLineAndInsetInContextFlyoutAndAppMenus(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Separator contextSeparator = new();
        ContextMenu contextMenu = new()
        {
            Items = { new MenuItem { Header = "One" }, contextSeparator, new MenuItem { Header = "Two" } }
        };
        Button contextAnchor = new() { Content = "Context", ContextMenu = contextMenu };

        Separator flyoutSeparator = new();
        MenuFlyout flyout = new()
        {
            Items = { new MenuItem { Header = "Alpha" }, flyoutSeparator, new MenuItem { Header = "Beta" } }
        };
        Button flyoutAnchor = new() { Content = "Flyout", Flyout = flyout };

        Separator appSeparator = new();
        MenuItem topMenuItem = new()
        {
            Header = "Workspace",
            Items = { new MenuItem { Header = "First" }, appSeparator, new MenuItem { Header = "Second" } }
        };
        Menu menuBar = new() { Items = { topMenuItem } };

        Window window = CreateWindow(dark, 480, 320, new StackPanel { Children = { menuBar, contextAnchor, flyoutAnchor } });
        try
        {
            window.Show();
            Settle(window);

            Color lineStrong = ResourceColor(window, "Workspace.Line.Strong");
            Thickness inset = new(16, 4);

            contextMenu.Open(contextAnchor);
            Settle(window);
            AssertSeparator(contextSeparator);
            contextMenu.Close();

            flyout.ShowAt(flyoutAnchor);
            Settle(window);
            AssertSeparator(flyoutSeparator);
            flyout.Hide();

            topMenuItem.IsSubMenuOpen = true;
            Settle(window);
            AssertSeparator(appSeparator);
            topMenuItem.IsSubMenuOpen = false;

            void AssertSeparator(Separator separator)
            {
                Assert.Equal(1d, separator.Height, 0.1);
                Assert.Equal(inset, separator.Margin);
                Assert.Equal(lineStrong, ColorOf(separator.Background));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DataGridColumnHeaderRespondsToHoverAndPressInBothThemes(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        DataGrid grid = new()
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            ItemsSource = new[] { "Item" }
        };
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Title",
            CellTemplate = new FuncDataTemplate<string>((value, _) => new TextBlock { Text = value }),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        Window window = CreateWindow(dark, 400, 240, grid);
        try
        {
            window.Show();
            Settle(window);

            DataGridColumnHeader header = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                candidate => Equals(candidate.Content, "Title"));
            Border headerBg = Assert.Single(header.GetVisualDescendants().OfType<Border>(),
                border => border.Name == "HeaderBackground");

            Color raised = ResourceColor(window, "Workspace.Raised");
            Color hover = ResourceColor(window, "Workspace.Hover");
            Color pressed = ResourceColor(window, "Workspace.AccentSurface");
            Color muted = ResourceColor(window, "Workspace.Muted");
            Color text = ResourceColor(window, "Workspace.Text");

            Assert.Equal(raised, ColorOf(header.Background));
            Assert.Equal(muted, ColorOf(header.Foreground));

            IPseudoClasses state = (IPseudoClasses)header.Classes;
            state.Set(":pointerover", true);
            Settle(window);
            Assert.Equal(hover, ColorOf(header.Background));
            Assert.Equal(hover, ColorOf(headerBg.Background));
            Assert.Equal(text, ColorOf(header.Foreground));
            Assert.NotNull(header.Cursor);

            state.Set(":pressed", true);
            Settle(window);
            Assert.Equal(pressed, ColorOf(header.Background));
            Assert.Equal(pressed, ColorOf(headerBg.Background));
            Assert.Equal(text, ColorOf(header.Foreground));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ExpanderHeaderChevronHoverAndDisabledStatesMatchAcrossThemes(bool dark, bool highContrast) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Expander active = new() { Header = "Active section", Content = new TextBlock { Text = "Content" } };
        Expander disabled = new() { Header = "Disabled section", IsEnabled = false };
        Window window = CreateWindow(dark, 420, 280, new StackPanel { Children = { active, disabled } });
        try
        {
            window.Show();
            // The runtime applies the system contrast class when the top level attaches.
            if (highContrast) ApplyHighContrast(window);
            Settle(window);

            Color text = ResourceColor(window, "Workspace.Text");
            Color muted = ResourceColor(window, "Workspace.Muted");
            Color hover = ResourceColor(window, "Workspace.Hover");

            Assert.Equal(text, ColorOf(active.Foreground));
            ToggleButton activeHeader = Assert.Single(active.GetVisualDescendants().OfType<ToggleButton>(),
                toggle => toggle.Name == "ExpanderHeader");
            PathIcon activeChevron = Assert.Single(active.GetVisualDescendants().OfType<PathIcon>(),
                icon => icon.Name == "PART_PathIcon");
            IconGlyph activeGlyph = Assert.Single(activeChevron.GetVisualDescendants().OfType<IconGlyph>(),
                icon => icon.Name == "WorkspaceExpanderChevron");

            Assert.Equal(text, ColorOf(activeHeader.Foreground));
            Assert.Equal("chevron-right", activeGlyph.Role);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(activeGlyph));
            AssertGlyphColor(activeGlyph, muted);
            double slot = Assert.IsType<double>(window.FindResource(window.ActualThemeVariant, "Workspace.Icon.Slot.Chevron"));
            Assert.True(Math.Abs(activeGlyph.Bounds.Width - slot) <= 0.5 && Math.Abs(activeGlyph.Bounds.Height - slot) <= 0.5,
                $"{window.ActualThemeVariant}/{activeGlyph.Role}: glyph {activeGlyph.Bounds}, header {activeHeader.Bounds}, clip {activeHeader.ClipToBounds}");

            ((IPseudoClasses)activeHeader.Classes).Set(":pointerover", true);
            Settle(window);
            Assert.Equal(hover, ColorOf(activeHeader.Background));
            Assert.Equal(text, ColorOf(activeHeader.Foreground));
            AssertGlyphColor(activeGlyph, muted);

            ContextGestures.Click(activeHeader);
            Assert.True(active.IsExpanded);
            Assert.Equal("chevron-down", activeGlyph.Role);
            AssertGlyphColor(activeGlyph, muted);
            Assert.True(Assert.IsType<TextBlock>(active.Content).IsEffectivelyVisible);

            Assert.Equal(highContrast ? 1 : 0.75, disabled.Opacity, 0.001);
            Assert.Equal(muted, ColorOf(disabled.Foreground));
            ToggleButton disabledHeader = Assert.Single(disabled.GetVisualDescendants().OfType<ToggleButton>(),
                toggle => toggle.Name == "ExpanderHeader");
            PathIcon disabledChevron = Assert.Single(disabled.GetVisualDescendants().OfType<PathIcon>(),
                icon => icon.Name == "PART_PathIcon");
            IconGlyph disabledGlyph = Assert.Single(disabledChevron.GetVisualDescendants().OfType<IconGlyph>(),
                icon => icon.Name == "WorkspaceExpanderChevron");
            Assert.Equal(muted, ColorOf(disabledHeader.Foreground));
            AssertGlyphColor(disabledGlyph, muted);

            ((IPseudoClasses)disabled.Classes).Set(":pointerover", true);
            ((IPseudoClasses)disabledHeader.Classes).Set(":pointerover", true);
            Settle(window);
            AssertGlyphColor(disabledGlyph, muted);
            Assert.Equal(Colors.Transparent, ColorOf(disabledHeader.Background));
        }
        finally { window.Close(); }
    });

    private static void AssertGlyphColor(IconGlyph glyph, Color color)
    {
        Assert.Equal(color, ColorOf(glyph.Foreground));
        var path = Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child);
        Assert.Equal(color, ColorOf(path.Stroke));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitButtonAndTopLevelMenuItemReceiveWorkspaceFocusAdorner(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SplitButton split = new() { Content = "Action" };
        MenuItem subItem = new() { Header = "Nested" };
        MenuItem topItem = new() { Header = "Workspace", Items = { subItem } };
        Menu menu = new() { Items = { topItem } };
        Window window = CreateWindow(dark, 360, 200, new StackPanel { Children = { menu, split } });
        try
        {
            window.Show();
            Settle(window);

            object? expectedAdorner = window.FindResource(window.ActualThemeVariant, "Workspace.FocusAdorner");
            Assert.NotNull(expectedAdorner);
            Assert.Same(expectedAdorner, split.FocusAdorner);
            Assert.Same(expectedAdorner, topItem.FocusAdorner);
            Assert.NotSame(expectedAdorner, subItem.FocusAdorner);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FocusAdornerSelectorKeepsExistingTypesAndAppendsSplitButtonAndTopLevelMenuItem()
    {
        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement style = Assert.Single(styles.Elements(A + "Style").Where(element =>
            element.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "FocusAdorner")
            && ((string?)element.Attribute("Selector"))!.Contains("SelectableTextBlock", StringComparison.Ordinal)));
        string[] selectors = ((string)style.Attribute("Selector")!).Split(", ");
        foreach (string expected in new[]
                 {
                     "Button", "ToggleButton", "ToggleSwitch", "TabItem", "TextBox", "ComboBox", "NumericUpDown",
                     "CheckBox", "RadioButton", "Slider", "ListBoxItem", "SelectableTextBlock", "GridSplitter",
                     "SplitButton", "Menu > MenuItem"
                 })
            Assert.Contains(expected, selectors);
    }

    [Fact]
    public void ScrollBarGeometryTokensStayThemeNeutral()
    {
        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement resources = styles.Element(A + "Styles.Resources")!;
        foreach (string key in new[] { "ScrollBarThickness", "ScrollBarThumbThickness", "ScrollBarThumbCornerRadius" })
            Assert.Single(resources.Elements().Where(element => (string?)element.Attribute(X + "Key") == key));
    }

    private static Window CreateWindow(bool dark, double width, double height, Control content) => new()
    {
        Width = width,
        Height = height,
        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        Classes = { MotionPolicy.OffClass },
        Content = content
    };

    private static void ApplyHighContrast(Window window)
    {
        var host = new ThemeRuntimeHost(window.Resources,
            ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            new SystemDesignSignals(HighContrast: true), out _));
        window.Classes.Add(ThemeRuntime.HighContrastClass);
    }

    private static Color ResourceColor(Window window, string key) =>
        ColorOf(window.FindResource(window.ActualThemeVariant, key));

    private static Color ColorOf(object? brush) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
