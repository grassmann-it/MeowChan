using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ComboBoxThemeQuickWinTests
{
    private static readonly PropertyInfo? CursorPlatformImpl =
        typeof(Cursor).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    [Theory, InlineData(false), InlineData(true)]
    public void EnabledComboBoxUsesBodyTypographyAndWorkspaceChevronStates(bool dark) =>
        RunWithTheme(dark, (window, variant) =>
        {
            var combo = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0, PlaceholderText = "Choose" };
            var prefixed = new PrefixedComboBox { Prefix = "Sort", ItemsSource = new[] { "Newest", "Oldest" }, SelectedIndex = 0 };
            window.Content = new StackPanel { Children = { combo, prefixed } };
            window.Show();
            Settle(window);

            double bodySize = Assert.IsType<double>(window.FindResource(variant, "Workspace.Type.Body.Size"));
            Color text = ColorOf(window.FindResource(variant, "Workspace.Text"));
            Color muted = ColorOf(window.FindResource(variant, "Workspace.Muted"));

            Assert.Equal(bodySize, combo.FontSize);
            Assert.Equal(bodySize, prefixed.FontSize);
            Assert.Equal(text, ColorOf(combo.Foreground));
            Assert.True(IsHandCursor(combo.Cursor), "Enabled ComboBox must use a Hand cursor.");

            PathIcon glyph = Part<PathIcon>(combo, "DropDownGlyph");
            foreach (ComboBox selector in new ComboBox[] { combo, prefixed })
            {
                var chevron = Assert.Single(Part<PathIcon>(selector, "DropDownGlyph").GetVisualDescendants()
                    .OfType<Avalonia.Controls.Shapes.Path>());
                Assert.Equal(new Size(12, 12), chevron.Bounds.Size);
                Assert.Equal(1.5, chevron.StrokeThickness);
                Assert.Equal(Stretch.None, chevron.Stretch);
            }
            Assert.Equal(muted, ColorOf(glyph.Foreground));
            Assert.Equal(RelativePoint.Center, glyph.RenderTransformOrigin);
            Assert.Null(glyph.RenderTransform);

            SetPseudoClass(combo, ":pointerover", true);
            Settle(window);
            AssertState("ComboBoxSelectorPointeroverBorderBrush");
            SetPseudoClass(combo, ":pointerover", false);

            SetPseudoClass(combo, ":focus", true);
            Settle(window);
            AssertState("ComboBoxSelectorFocusBorderBrush");
            SetPseudoClass(combo, ":focus", false);

            SetPseudoClass(combo, ":pressed", true);
            Settle(window);
            AssertState("ComboBoxSelectorPressedBorderBrush");
            SetPseudoClass(combo, ":pressed", false);

            combo.IsDropDownOpen = true;
            Settle(window);
            AssertState("ComboBoxSelectorPressedBorderBrush");
            AssertRotated180(glyph);

            combo.IsDropDownOpen = false;
            Settle(window);
            Assert.Equal(muted, ColorOf(glyph.Foreground));
            Assert.Null(glyph.RenderTransform);

            void AssertState(string borderKey)
            {
                Assert.Equal(muted, ColorOf(glyph.Foreground));
                Assert.Equal(ColorOf(window.FindResource(variant, borderKey)), ColorOf(Part<Border>(combo, "Background").BorderBrush));
            }
        });

    [Theory, InlineData(false), InlineData(true)]
    public void DisabledComboBoxAndBorderedVariantUseMutedTokensArrowCursorAndSuppressHoverAccent(bool dark) =>
        RunWithTheme(dark, (window, variant) =>
        {
            var selectedDisabled = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0, IsEnabled = false };
            var placeholderDisabled = new ComboBox { ItemsSource = new[] { "One", "Two" }, PlaceholderText = "Choose", IsEnabled = false };
            var borderedDisabled = new ComboBox
            {
                Classes = { "Bordered" },
                ItemsSource = new[] { "One", "Two" },
                SelectedIndex = 0,
                PlaceholderText = "Choose",
                IsEnabled = false
            };
            var editableDisabled = new ComboBox { IsEditable = true, ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0, IsEnabled = false };
            window.Content = new StackPanel { Children = { selectedDisabled, placeholderDisabled, borderedDisabled, editableDisabled } };
            window.Show();
            Settle(window);

            Color muted = ColorOf(window.FindResource(variant, "Workspace.Muted"));
            Color raised = ColorOf(window.FindResource(variant, "Workspace.Raised"));
            Color accent = ColorOf(window.FindResource(variant, "Workspace.Accent"));
            Color disabledBorder = ColorOf(window.FindResource(variant, "ButtonDefaultDisabledBorderBrush"));
            Assert.Equal(byte.MaxValue, muted.A);

            foreach (ComboBox box in new[] { selectedDisabled, placeholderDisabled, borderedDisabled })
            {
                Assert.True(IsArrowCursor(box.Cursor), "Disabled ComboBox must use an Arrow cursor.");
                Assert.Equal(0.75, box.Opacity);

                Border background = Part<Border>(box, "Background");
                ContentPresenter content = Part<ContentPresenter>(box, "ContentPresenter");
                TextBlock placeholder = Part<TextBlock>(box, "PlaceholderTextBlock");
                PathIcon glyph = Part<PathIcon>(box, "DropDownGlyph");

                Assert.Equal(raised, ColorOf(background.Background));
                Assert.Equal(disabledBorder, ColorOf(background.BorderBrush));
                Assert.Equal(muted, ColorOf(content.Foreground));
                Assert.Equal(muted, ColorOf(placeholder.Foreground));
                Assert.Equal(muted, ColorOf(glyph.Foreground));
                Assert.NotEqual(accent, ColorOf(glyph.Foreground));
                Assert.Null(glyph.RenderTransform);

                foreach (string state in new[] { ":pointerover", ":focus", ":pressed", ":dropdownopen" })
                    SetPseudoClass(box, state, true);
                Settle(window);

                Assert.Equal(raised, ColorOf(background.Background));
                Assert.Equal(disabledBorder, ColorOf(background.BorderBrush));
                Assert.Equal(muted, ColorOf(content.Foreground));
                Assert.Equal(muted, ColorOf(placeholder.Foreground));
                Assert.Equal(muted, ColorOf(glyph.Foreground));
                Assert.Null(glyph.RenderTransform);
            }

            Assert.True(IsArrowCursor(editableDisabled.Cursor));
            Assert.Equal(0.75, editableDisabled.Opacity);
            Assert.Equal(muted, ColorOf(Part<PathIcon>(editableDisabled, "DropDownGlyph").Foreground));
        });

    private static void RunWithTheme(bool dark, Action<Window, ThemeVariant> test) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            var comboTheme = (ResourceDictionary)AvaloniaXamlLoader.Load(
                new Uri("avares://MeowChan/Desktop/Theming/Controls/ComboBox.axaml"),
                new Uri("avares://MeowChan/"));

            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            ThemeVariant variant = ThemeRuntime.Variant(theme);
            var window = new Window
            {
                Width = 480,
                Height = 320,
                RequestedThemeVariant = variant,
                Classes = { MotionPolicy.OffClass }
            };
            window.Resources.MergedDictionaries.Add(comboTheme);
            var host = new ThemeRuntimeHost(
                window.Resources,
                ThemePaletteTests.Base(ThemeTokenTheme.Dark),
                ThemePaletteTests.Base(ThemeTokenTheme.Light));
            host.Use(ThemePalette.Build(ThemePaletteTests.Base(theme)));

            try
            {
                test(window, variant);
            }
            finally
            {
                window.Close();
            }
        });

    private static void AssertRotated180(PathIcon glyph)
    {
        Assert.NotNull(glyph.RenderTransform);
        Point rotated = glyph.RenderTransform!.Value.Transform(new Point(1, 0));
        Assert.True(Math.Abs(rotated.X - (-1)) < 1e-6 && Math.Abs(rotated.Y) < 1e-6,
            $"Expected 180-degree rotation of (1, 0) to (-1, 0), got {rotated}.");
    }

    private static bool IsArrowCursor(Cursor? cursor) =>
        ReferenceEquals(cursor, Cursor.Default)
        || CursorPlatformImpl?.GetValue(cursor) is DeadAffordanceGuard.RecordingCursorFactory.Impl { Type: StandardCursorType.Arrow };

    private static bool IsHandCursor(Cursor? cursor) =>
        CursorPlatformImpl?.GetValue(cursor) is DeadAffordanceGuard.RecordingCursorFactory.Impl { Type: StandardCursorType.Hand };

    private static void SetPseudoClass(Control control, string name, bool value) =>
        ((IPseudoClasses)control.Classes).Set(name, value);

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static T Part<T>(Control control, string name) where T : Control =>
        Assert.Single(control.GetVisualDescendants().OfType<T>(), part => part.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
