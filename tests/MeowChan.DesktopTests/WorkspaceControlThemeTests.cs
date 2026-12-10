using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceControlThemeTests
{
    [Fact]
    public void FramedDialogOpensAndAppliesEveryWorkspaceControlTheme() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var link = new Button { Content = "Open link", Classes = { "link" } };
        var explicitLink = new Button { Content = new TextBlock { Text = "Explicit link" }, Classes = { "link" } };
        var combo = new ComboBox { IsEditable = true, Items = { "One" }, SelectedIndex = 0 };
        var row = new ListBoxItem { Content = "Row" };
        var list = new ListBox { Items = { row }, SelectedIndex = 0 };
        var tab = new TabItem { Header = "_First", Content = "First page" };
        var tabs = new TabControl { Items = { tab }, SelectedIndex = 0 };
        var body = new StackPanel { Children = { link, explicitLink, combo, list, tabs } };
        Window dialog = DialogWindow.Create("Control themes", DialogSize.M, modal: false);
        dialog.Classes.Add(MotionPolicy.OffClass);
        try
        {
            var caption = DialogWindow.Frame(dialog, body, modal: false);
            dialog.Show();
            Settle(dialog);
            Assert.True(dialog.IsVisible);
            Assert.Contains(caption, dialog.GetVisualDescendants());

            var workspace = Assert.Single(Application.Current!.Styles.OfType<StyleInclude>(),
                include => include.Source?.AbsolutePath == "/Desktop/WorkspaceStyles.axaml");
            (TemplatedControl Control, string PartName)[] controls =
            [
                (link, "PART_ContentPresenter"),
                (combo, "PART_EditableTextBox"),
                (row, "PART_ContentPresenter"),
                (tab, "PART_RootBorder")
            ];
            foreach (var (control, _) in controls)
            {
                Type key = control.GetType();
                Assert.True(workspace.TryGetResource(key, dialog.ActualThemeVariant, out object? resource), key.Name);
                control.Theme = Assert.IsType<ControlTheme>(resource);
                Assert.Equal(key, control.Theme.TargetType);
            }
            Settle(dialog);
            foreach (var (control, partName) in controls)
                Part<Control>(control, partName);

            foreach (Button button in new[] { link, explicitLink })
            {
                var label = Assert.IsAssignableFrom<TextBlock>(Part<ContentPresenter>(button, "PART_ContentPresenter").Child);
                var state = (IPseudoClasses)button.Classes;
                state.Set(":pointerover", false);
                Settle(dialog);
                Assert.False(IsUnderlined(label));
                state.Set(":pointerover", true);
                Settle(dialog);
                Assert.True(IsUnderlined(label));
                button.IsEnabled = false;
                Settle(dialog);
                Assert.False(IsUnderlined(label));
            }
        }
        finally { dialog.Close(); }

        static bool IsUnderlined(TextBlock label) =>
            label.TextDecorations?.Any(decoration => decoration.Location == TextDecorationLocation.Underline) == true;
    });

    [Theory, InlineData(false), InlineData(true)]
    public void LiveAppearanceUpdatesControlsWithoutReplacingTemplatesOrMovingSelection(bool dark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            var button = new Button { Content = "Action" };
            var combo = new ComboBox { IsEditable = true, Items = { "One", "Two" }, SelectedIndex = 0 };
            var row = new ListBoxItem { Content = "Row" };
            var list = new ListBox { Items = { row }, SelectedIndex = 0 };
            var first = new TabItem { Header = "_First", Content = "First page" };
            var second = new TabItem { Header = "_Second", Content = "Second page" };
            var tabs = new TabControl { Items = { first, second }, SelectedIndex = 0 };
            var segments = new ThreeWayToggle();
            segments.SetIconItem(0, "list", "List", null);
            var chip = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Content = "Tag" }));
            var window = new Window
            {
                Width = 480,
                Height = 400,
                RequestedThemeVariant = ThemeRuntime.Variant(theme),
                Classes = { MotionPolicy.OffClass },
                Content = new StackPanel { Children = { button, combo, list, tabs, segments, chip } }
            };
            try
            {
                window.Show();
                Settle(window);
                ContentPresenter buttonPart = Part<ContentPresenter>(button, "PART_ContentPresenter");
                TextBox editor = Part<TextBox>(combo, "PART_EditableTextBox");
                ContentPresenter rowPart = Part<ContentPresenter>(row, "PART_ContentPresenter");
                Border firstPart = Part<Border>(first, "PART_RootBorder");
                Border secondPart = Part<Border>(second, "PART_RootBorder");

                Assert.Equal(32, button.MinHeight);
                Assert.Equal(new CornerRadius(4), combo.CornerRadius);
                Assert.Equal(new CornerRadius((chip.Bounds.Height - 1) / 2), chip.CornerRadius);
                Assert.Equal(3, firstPart.BorderThickness.Bottom);
                Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Accent")), ColorOf(firstPart.BorderBrush));
                Assert.Equal(0, ColorOf(secondPart.BorderBrush).A);

                var compactSquare = new Config { CompactDensity = true, PersonalAppearance = new() { DensityPercent = 80, ShapePercent = 0 } };
                var resources = new ResourceDictionary();
                var tokens = ThemeTokenResolver.Resolve(null, theme, compactSquare.PersonalDesignTokens).Tokens!;
                DesignTokenRuntime.WriteResources(resources, tokens);
                window.Resources.MergedDictionaries.Add(resources);
                Settle(window);

                Assert.Equal(0, tokens.Shape.OuterDip);
                Assert.Equal(0, tokens.Shape.BandDip);
                Assert.All(new TemplatedControl[] { button, combo, row, first, segments.First }, control =>
                {
                    Assert.Equal(default, control.CornerRadius);
                    Assert.Equal(28, control.MinHeight);
                });
                // Chips stay full-round pills under default keepPill=true while still following compact density height.
                Assert.Equal(new CornerRadius((chip.Bounds.Height - 1) / 2), chip.CornerRadius);
                Assert.Equal(28, chip.MinHeight);
                Assert.Same(buttonPart, Part<ContentPresenter>(button, "PART_ContentPresenter"));
                Assert.Same(editor, Part<TextBox>(combo, "PART_EditableTextBox"));
                Assert.Same(rowPart, Part<ContentPresenter>(row, "PART_ContentPresenter"));
                Assert.Same(firstPart, Part<Border>(first, "PART_RootBorder"));
                Assert.Same(first, tabs.SelectedItem);
                Assert.Same(row, list.SelectedItem);
                Assert.Equal(0, segments.SelectedIndex);
                tabs.SelectedIndex = 1;
                Settle(window);
                Assert.Equal(0, ColorOf(firstPart.BorderBrush).A);
                Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Accent")), ColorOf(secondPart.BorderBrush));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void PopupMenuKeepsNativeGestureAndDisplaysTheCommandLabel() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        KeyGesture gesture = new(Key.K, KeyModifiers.Meta | KeyModifiers.Shift);
        var item = new MenuItem { Header = "_Open", InputGesture = gesture };
        var menu = new ContextMenu { Items = { item } };
        var anchor = new Button { ContextMenu = menu };
        var window = new Window { Content = anchor };
        try
        {
            window.Show();
            menu.Open(anchor);
            Settle(window);
            var label = Part<TextBlock>(item, "PART_InputGestureText");
            Assert.Equal(MenuShortcutText.Format(gesture, EffectiveShortcutBindings.CurrentPlatform), label.Text);
            Assert.Equal("⇧⌘K", MenuShortcutText.Format(gesture, ShortcutPlatform.MacOS));

            MenuShortcutText.SetText(item, "⌘K");
            Settle(window);
            Assert.Equal("⌘K", label.Text);
            Assert.Same(gesture, item.InputGesture);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    });

    [Theory, InlineData(80, 0, 28, 0), InlineData(100, 100, 32, 4), InlineData(125, 150, 40, 6)]
    public void NormalDensityAndCornerRangeResolveToTheDisplayedBounds(int density, int shape, double height, double radius)
    {
        Config config = new() { PersonalAppearance = new() { DensityPercent = density, ShapePercent = shape } };
        foreach (ThemeTokenTheme theme in Enum.GetValues<ThemeTokenTheme>())
        {
            var tokens = ThemeTokenResolver.Resolve(null, theme, config.PersonalDesignTokens).Tokens!;
            Assert.Equal(height, tokens.Layout.ActiveControlHeight);
            Assert.Equal(height, tokens.Layout.ActiveRowHeight);
            Assert.Equal(radius, tokens.Shape.ControlDip);
            Assert.Equal(0, tokens.Shape.OuterDip);
        }
    }

    [Theory]
    [InlineData("cs"), InlineData("es"), InlineData("fr"), InlineData("it"), InlineData("ja")]
    [InlineData("ko"), InlineData("pl"), InlineData("pt-BR"), InlineData("ru"), InlineData("zh-Hans")]
    public void BundledSettingsLabelsAndBoundsAreTranslated(string language)
    {
        using var stream = Texts.OpenBundledPack(language);
        using var pack = JsonDocument.Parse(stream);
        var strings = pack.RootElement.GetProperty("strings");
        foreach ((string key, int min, int max) in new[] { ("density", 80, 125), ("shape", 0, 150) })
        {
            Assert.False(string.IsNullOrWhiteSpace(strings.GetProperty("settings.designTokens." + key).GetString()));
            string hint = strings.GetProperty("settings.designTokens." + key + "Hint").GetString()!;
            string formatted = string.Format(CultureInfo.InvariantCulture, hint, 100, min, max);
            Assert.Contains("100", formatted);
            Assert.Contains(min.ToString(CultureInfo.InvariantCulture), formatted);
            Assert.Contains(max.ToString(CultureInfo.InvariantCulture), formatted);
        }
    }

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static T Part<T>(Control control, string name) where T : Control =>
        Assert.Single(control.GetVisualDescendants().OfType<T>(), part => part.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
