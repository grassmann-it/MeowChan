using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ComboBoxThemeQuickWinTests
{
    [Fact]
    public void F4AndKeyboardScrollOnlyTheListAndScrollingThePageDismissesIt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        string[] choices = Enumerable.Range(1, 60).Select(number => $"Choice {number}").ToArray();
        ComboBox combo = new() { ItemsSource = choices, SelectedIndex = 0, MaxDropDownHeight = 150, Width = 260 };
        ScrollViewer page = new()
        {
            Content = new StackPanel { Children = { new Border { Height = 220 }, combo, new Border { Height = 700 } } }
        };
        Window window = new() { Width = 420, Height = 320, Content = page, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Assert.True(combo.Focus(NavigationMethod.Tab));
            ContextGestures.CommitRender(window);
            Vector initial = page.Offset;
            void Press(PhysicalKey key)
            {
                Control focus = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
                TopLevel root = TopLevel.GetTopLevel(focus)!;
                root.KeyPressQwerty(key, RawInputModifiers.None);
                root.KeyReleaseQwerty(key, RawInputModifiers.None);
                ContextGestures.Settle(root);
                ContextGestures.CommitRender(window);
                Assert.True(combo.IsDropDownOpen);
                Assert.Equal(initial, page.Offset);
            }
            Press(PhysicalKey.F4);
            for (int i = 1; i < choices.Length; i++) Press(PhysicalKey.ArrowDown);
            ComboBoxItem last = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(choices.Length - 1));
            Assert.True(last.IsKeyboardFocusWithin);
            ScrollViewer list = last.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.NotSame(page, list);
            Assert.True(list.Offset.Y > 0);
            page.Offset = new Vector(0, initial.Y + 40);
            ContextGestures.Settle(window);
            ContextGestures.CommitRender(window);
            Assert.True(page.Offset.Y > initial.Y);
            Assert.False(combo.IsDropDownOpen);
        }
        finally { window.Close(); }
    });

    private static readonly PropertyInfo? CursorPlatformImpl =
        typeof(Cursor).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    [Theory, InlineData(false), InlineData(true)]
    public void OpenPopupUsesTheCentralThemeForGeneratedAndExplicitRows(bool dark) =>
        RunWithTheme(dark, (window, variant) =>
        {
            var enabled = new ComboBoxItem { Content = "Custom item" };
            AutomationProperties.SetHelpText(enabled, "Help for an enabled item");
            var unavailable = new SettingsEditor.WindowMaterialChoice(WindowMaterialMode.MicaAlt,
                WindowMaterialUnavailable.Windows11Build22621);
            var combo = new PrefixedComboBox
            {
                Prefix = "Material",
                Items = { "Short item", enabled, unavailable },
                ItemTemplate = new FuncDataTemplate<string>((label, _) => new TextBlock { Text = label }),
                SelectedIndex = 0
            };
            window.Content = combo;
            window.Show();
            Settle(window);
            combo.IsDropDownOpen = true;
            Settle(window);

            var itemTheme = Assert.IsType<ControlTheme>(window.FindResource(variant, "Workspace.ComboBoxItem"));
            var selected = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(0));
            Assert.Same(itemTheme, combo.ItemContainerTheme);
            Assert.All(new[] { selected, enabled, unavailable }, row => Assert.Same(itemTheme, row.Theme));

            double rowHeight = Assert.IsType<double>(window.FindResource(variant, "Workspace.Layout.RowHeight.Active"));
            Assert.True(selected.Bounds.Height >= rowHeight);
            Assert.Equal(new Thickness(8, 4), Part<Border>(selected, "RowBackground").Padding);
            Assert.Equal("Short item", Assert.IsType<TextBlock>(Part<ContentPresenter>(selected, "PART_ContentPresenter").Child).Text);
            Assert.Equal(ColorOf(window.FindResource(variant, "Workspace.AccentSurface")), ColorOf(Part<Border>(selected, "RowBackground").Background));
            Assert.True(Part<ShapePath>(selected, "SelectionCheck").IsVisible);

            SetPseudoClass(enabled, ":pointerover", true);
            SetPseudoClass(unavailable, ":pointerover", true);
            Settle(window);
            Assert.Equal(ColorOf(window.FindResource(variant, "Workspace.Hover")), ColorOf(Part<Border>(enabled, "RowBackground").Background));
            Assert.False(Part<ShapePath>(enabled, "SelectionCheck").IsVisible);
            Assert.False(Part<TextBlock>(enabled, "UnavailableReason").IsVisible);
            Assert.False(unavailable.IsEffectivelyEnabled);
            Assert.Equal(Colors.Transparent, ColorOf(Part<Border>(unavailable, "RowBackground").Background));

            var title = Assert.IsType<TextBlock>(Part<ContentPresenter>(unavailable, "PART_ContentPresenter").Child);
            var caption = Part<TextBlock>(unavailable, "UnavailableReason");
            Assert.Equal(WindowMaterialTexts.Choice(WindowMaterialMode.MicaAlt), title.Text);
            Assert.True(caption.IsVisible);
            Assert.Equal(WindowMaterialTexts.Reason(WindowMaterialUnavailable.Windows11Build22621), caption.Text);
            Assert.True(caption.FontSize < title.FontSize);
            Assert.True(caption.TranslatePoint(default, unavailable)!.Value.Y >=
                        title.TranslatePoint(new Point(0, title.Bounds.Height), unavailable)!.Value.Y);

            combo.SelectedIndex = 1;
            Settle(window);
            Assert.False(Part<ShapePath>(selected, "SelectionCheck").IsVisible);
            Assert.True(Part<ShapePath>(enabled, "SelectionCheck").IsVisible);
        });

    [Theory, InlineData(160, false), InlineData(160, true), InlineData(420, true)]
    public void OpenPopupAlignsLeftAndConstrainsPaddedContent(int controlWidth, bool longLabel) =>
        RunWithTheme(true, (window, _) =>
        {
            string label = longLabel ? string.Concat(Enumerable.Repeat("A long translated option ", 12)).TrimEnd() : "Two";
            var combo = new ComboBox { Width = controlWidth, Items = { "One", label }, SelectedIndex = 0 };
            window.Content = new Border { Padding = new Thickness(24), Child = combo };
            window.Show();
            Settle(window);
            combo.IsDropDownOpen = true;
            Settle(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Settle(window);

            var popup = Part<Popup>(combo, "PART_Popup");
            Assert.True(popup.IsUsingOverlayLayer);
            var frame = Assert.IsType<Border>(PopupContentAssertions.Rendered(popup, "ComboBox template"));
            var layout = Assert.IsType<DockPanel>(frame.Child);
            var footer = Assert.IsType<Border>(layout.Children[0]);
            Assert.Equal("PART_PopupFooter", footer.Name);
            Assert.False(footer.IsVisible);
            var scroll = Assert.IsType<ScrollViewer>(layout.Children[1]);
            var comboOrigin = combo.TranslatePoint(default, window)!.Value;
            var frameOrigin = frame.TranslatePoint(default, window)!.Value;
            Assert.Equal(comboOrigin.X, frameOrigin.X, 1);
            Assert.Equal(comboOrigin.Y + combo.Bounds.Height, frameOrigin.Y, 1);
            Assert.Equal(combo.Bounds.Width, popup.MinWidth, 1);
            if (longLabel && controlWidth < 400)
                Assert.InRange(frame.Bounds.Width, combo.Bounds.Width + 1, 400);
            else
                Assert.Equal(combo.Bounds.Width, frame.Bounds.Width, 1);
            Assert.Equal(new Thickness(4), frame.Padding);
            var scrollOrigin = scroll.TranslatePoint(default, frame)!.Value;
            Assert.Equal(frame.Padding.Left + frame.BorderThickness.Left, scrollOrigin.X, 1);
            Assert.Equal(frame.Padding.Top + frame.BorderThickness.Top, scrollOrigin.Y, 1);

            var first = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(0));
            var second = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(1));
            var firstLabel = Assert.IsType<TextBlock>(Part<ContentPresenter>(first, "PART_ContentPresenter").Child);
            var secondLabel = Assert.IsType<TextBlock>(Part<ContentPresenter>(second, "PART_ContentPresenter").Child);
            Assert.Equal(TextWrapping.Wrap, secondLabel.TextWrapping);
            Assert.Equal(longLabel, secondLabel.Bounds.Height > firstLabel.Bounds.Height);
        });

    [Theory, InlineData(false), InlineData(true)]
    public void OpenPopupFooterAppearsOnceBelowOptionsWhenFooterTextIsSet(bool dark) =>
        RunWithTheme(dark, (window, _) =>
        {
            var combo = new ComboBox
            {
                Items =
                {
                    new ComboBoxItem { Content = "Minimal" },
                    new ComboBoxItem { Content = "Simple" },
                    new ComboBoxItem { Content = "Advanced" }
                },
                SelectedIndex = 1
            };
            const string initialFooter = "Same session, more detail";
            const string updatedFooter = "Dieselbe Sitzung, mehr Details";
            ComboBoxPopup.SetFooterText(combo, initialFooter);
            window.Content = combo;
            window.Show();
            Settle(window);
            combo.IsDropDownOpen = true;
            Settle(window);

            var popup = Part<Popup>(combo, "PART_Popup");
            var frame = Assert.IsType<Border>(PopupContentAssertions.Rendered(popup, "ComboBox template"));
            var layout = Assert.IsType<DockPanel>(frame.Child);
            var footer = Assert.IsType<Border>(layout.Children[0]);
            var footerText = Assert.IsType<TextBlock>(footer.Child);
            var scroll = Assert.IsType<ScrollViewer>(layout.Children[1]);

            Assert.Equal("PART_PopupFooter", footer.Name);
            Assert.Equal("PART_PopupFooterText", footerText.Name);
            Assert.True(footer.IsVisible);
            Assert.False(footer.Focusable);
            Assert.Equal(initialFooter, footerText.Text);
            Assert.True(footer.TranslatePoint(default, frame)!.Value.Y >=
                        scroll.TranslatePoint(new Point(0, scroll.Bounds.Height), frame)!.Value.Y - 1);
            Assert.Equal(1, frame.GetVisualDescendants().OfType<TextBlock>()
                .Count(text => text.IsEffectivelyVisible && text.Text == initialFooter));

            ComboBoxPopup.SetFooterText(combo, updatedFooter);
            Settle(window);
            Assert.Equal(updatedFooter, footerText.Text);
            Assert.Equal(1, frame.GetVisualDescendants().OfType<TextBlock>()
                .Count(text => text.IsEffectivelyVisible && text.Text == updatedFooter));

            ComboBoxPopup.SetFooterText(combo, null);
            Settle(window);
            Assert.False(footer.IsVisible);
        });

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
            Color accent = ColorOf(window.FindResource(variant, "Workspace.Accent"));
            Color muted = ColorOf(window.FindResource(variant, "Workspace.Muted"));

            Assert.Equal(bodySize, combo.FontSize);
            Assert.Equal(bodySize, prefixed.FontSize);
            Assert.Equal(text, ColorOf(combo.Foreground));
            Assert.True(IsHandCursor(combo.Cursor), "Enabled ComboBox must use a Hand cursor.");

            IconGlyph glyph = Part<IconGlyph>(combo, "DropDownGlyph");
            foreach (ComboBox selector in new ComboBox[] { combo, prefixed })
            {
                var chevron = Part<IconGlyph>(selector, "DropDownGlyph");
                Assert.Equal(new Size(14, 14), chevron.Bounds.Size);
            }
            Assert.Equal(muted, ColorOf(glyph.Foreground));
            Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);

            window.MouseMove(Assert.IsType<Point>(combo.TranslatePoint(new Rect(combo.Bounds.Size).Center, window)));
            Settle(window);
            Assert.True(combo.IsPointerOver);
            AssertState("ComboBoxSelectorPointeroverBorderBrush", text);
            window.MouseMove(Assert.IsType<Point>(prefixed.TranslatePoint(new Rect(prefixed.Bounds.Size).Center, window)));
            Settle(window);
            Assert.False(combo.IsPointerOver);
            Assert.Equal(muted, ColorOf(glyph.Foreground));
            Assert.True(prefixed.IsPointerOver);
            Assert.Equal(text, ColorOf(Part<IconGlyph>(prefixed, "DropDownGlyph").Foreground));
            window.MouseMove(new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2));
            Settle(window);

            SetPseudoClass(combo, ":focus-visible", true);
            Settle(window);
            AssertState("ComboBoxSelectorFocusBorderBrush", accent);
            SetPseudoClass(combo, ":focus-visible", false);

            SetPseudoClass(combo, ":pressed", true);
            Settle(window);
            AssertState("ComboBoxSelectorPressedBorderBrush", accent);
            SetPseudoClass(combo, ":pressed", false);

            combo.IsDropDownOpen = true;
            Settle(window);
            AssertState("ComboBoxSelectorPressedBorderBrush", accent);
            Assert.Equal(WorkspaceIcons.ChevronUp, glyph.Role);

            combo.IsDropDownOpen = false;
            Settle(window);
            Assert.Equal(muted, ColorOf(glyph.Foreground));
            Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);
            void AssertState(string borderKey, Color tint)
            {
                Assert.Equal(tint, ColorOf(glyph.Foreground));
                Assert.Equal(tint, ColorOf(Assert.IsType<ShapePath>(glyph.Child).Stroke));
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
                Assert.Equal(1d, box.Opacity);

                Border background = Part<Border>(box, "Background");
                ContentPresenter content = Part<ContentPresenter>(box, "ContentPresenter");
                TextBlock placeholder = Part<TextBlock>(box, "PlaceholderTextBlock");
                IconGlyph glyph = Part<IconGlyph>(box, "DropDownGlyph");

                Assert.Equal(raised, ColorOf(background.Background));
                Assert.Equal(disabledBorder, ColorOf(background.BorderBrush));
                Assert.Equal(muted, ColorOf(content.Foreground));
                Assert.Equal(muted, ColorOf(placeholder.Foreground));
                Assert.Equal(muted, ColorOf(glyph.Foreground));
                Assert.NotEqual(accent, ColorOf(glyph.Foreground));
                Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);

                foreach (string state in new[] { ":pointerover", ":focus", ":pressed", ":dropdownopen" })
                    SetPseudoClass(box, state, true);
                Settle(window);

                Assert.Equal(raised, ColorOf(background.Background));
                Assert.Equal(disabledBorder, ColorOf(background.BorderBrush));
                Assert.Equal(muted, ColorOf(content.Foreground));
                Assert.Equal(muted, ColorOf(placeholder.Foreground));
                Assert.Equal(muted, ColorOf(glyph.Foreground));
                Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);
            }

            Assert.True(IsArrowCursor(editableDisabled.Cursor));
            Assert.Equal(1d, editableDisabled.Opacity);
            Assert.Equal(muted, ColorOf(Part<IconGlyph>(editableDisabled, "DropDownGlyph").Foreground));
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
