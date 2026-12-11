using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MenuItemTemplateQuickWinTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CountShortcutAndSubmenuArrowShareTheRightEdge(bool overlayPopups) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups);
        var count = new CountedPopupOption();
        count.Update("All results", 20);
        var counted = new MenuItem();
        count.BindMenuItem(counted);
        var shortcut = new MenuItem { Header = "Refresh", InputGesture = new KeyGesture(Key.F5) };
        var arrow = new MenuItem { Header = "Options", Items = { new MenuItem { Header = "Choice" } } };
        var both = new MenuItem { Header = "More options", InputGesture = new KeyGesture(Key.K), Items = { new MenuItem { Header = "Choice" } } };
        var menu = new ContextMenu { Items = { counted, shortcut, arrow, both } };
        var anchor = new Button { Content = "Filter", ContextMenu = menu };
        var window = new Window { Width = 480, Height = 400, Content = anchor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            menu.Open(anchor);
            Settle(menu);
            TextBlock number = Part<TextBlock>(counted, "PART_CurrentValue");
            TextBlock key = Part<TextBlock>(shortcut, "PART_InputGestureText");
            IconGlyph chevron = Part<IconGlyph>(arrow, "PART_ExpandIcon");
            IconGlyph combinedChevron = Part<IconGlyph>(both, "PART_ExpandIcon");
            TextBlock combinedKey = Part<TextBlock>(both, "PART_InputGestureText");
            Assert.All(new Control[] { number, key, chevron, combinedChevron, combinedKey }, part => Assert.True(part.IsEffectivelyVisible));
            double edge = Right(key);
            Assert.Equal(edge, Right(number), 0);
            Assert.Equal(edge, Right(chevron), 0);
            Assert.Equal(edge, Right(combinedChevron), 0);
            Assert.True(Right(combinedKey) <= combinedChevron.TranslatePoint(default, menu)!.Value.X);
            Assert.Equal("20", number.Text);
            Assert.Contains(number.FontFeatures!, feature => feature.Tag == "tnum");
            Assert.Equal(ResourceColor(counted, "Workspace.Muted"), ColorOf(number.Foreground));
            count.Update("All results", 1212);
            Settle(menu);
            Assert.Equal(1212.ToString("N0", MeowChan.Desktop.Localization.Texts.Culture), number.Text);
            Assert.Equal(Right(key), Right(number), 0);
            menu.Close();
        }
        finally { window.Close(); }

        double Right(Control part) => part.TranslatePoint(default, menu)!.Value.X + part.Bounds.Width;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContextMenuShortcutsChevronAndDisabledStateMatchDesignTokens(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

        var enabledSub = new MenuItem
        {
            Header = "_Open",
            Icon = CommandBindings.NamedIcon("sliders"),
            InputGesture = new KeyGesture(Key.K, KeyModifiers.Control | KeyModifiers.Shift),
            Items = { new MenuItem { Header = "Sub" } }
        };
        var disabledWithIcon = new MenuItem
        {
            Header = "_Locked",
            Icon = CommandBindings.NamedIcon("tool"),
            InputGesture = new KeyGesture(Key.L, KeyModifiers.Control | KeyModifiers.Shift),
            IsEnabled = false,
            Items = { new MenuItem { Header = "Sub" } }
        };
        var disabledChecked = new MenuItem
        {
            Header = "_Checked",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = true,
            IsEnabled = false
        };
        var menu = new ContextMenu { Items = { enabledSub, disabledWithIcon, disabledChecked } };

        var topEnabled = new MenuItem { Header = "⋯", Items = { new MenuItem { Header = "Settings" } } };
        var topDisabled = new MenuItem { Header = "Disabled", IsEnabled = false };
        var menuBar = new Menu { Items = { topEnabled, topDisabled } };
        var anchor = new Button { ContextMenu = menu };

        var window = new Window
        {
            Width = 480,
            Height = 320,
            RequestedThemeVariant = ThemeRuntime.Variant(theme),
            Classes = { MotionPolicy.OffClass },
            Content = new StackPanel { Children = { menuBar, anchor } }
        };

        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Settle(window);

            // Top-level menu item ("⋯") carries Body size, shared focus adorner, and disabled dimming + cursor reset.
            Assert.True(topEnabled.TryFindResource(DesignTokenKeys.TypeBodySize, topEnabled.ActualThemeVariant, out object? bodySizeObj));
            Assert.Equal(Assert.IsType<double>(bodySizeObj), topEnabled.FontSize);
            Assert.True(topEnabled.TryFindResource("Workspace.FocusAdorner", topEnabled.ActualThemeVariant, out object? focusAdorner));
            Assert.NotNull(focusAdorner);
            Assert.Same(focusAdorner, topEnabled.FocusAdorner);

            ContentPresenter topDisabledHeader = Part<ContentPresenter>(topDisabled, "PART_HeaderPresenter");
            Assert.Equal(0.75, topDisabledHeader.Opacity);
            Assert.Equal(ResourceColor(topDisabled, "MenuItemDisabledForeground"), ColorOf(topDisabledHeader.Foreground));
            Assert.NotNull(topEnabled.Cursor);
            Assert.NotNull(topDisabled.Cursor);
            Assert.NotSame(topEnabled.Cursor, topDisabled.Cursor);

            // Context menu popup items.
            menu.Open(anchor);
            Settle(menu);

            Assert.True(enabledSub.TryFindResource(DesignTokenKeys.TypeSmallSize, enabledSub.ActualThemeVariant, out object? smallSizeObj));
            double smallSize = Assert.IsType<double>(smallSizeObj);
            Assert.Equal(12d, smallSize);

            TextBlock enabledGesture = Part<TextBlock>(enabledSub, "PART_InputGestureText");
            Assert.Equal(smallSize, enabledGesture.FontSize);
            Assert.NotNull(enabledGesture.FontFeatures);
            Assert.Contains(enabledGesture.FontFeatures, feature => feature.Tag == "tnum");
            Assert.Equal(1d, enabledGesture.Opacity);

            // Submenu chevron uses Workspace.Muted at rest and Workspace.Text when selected.
            IconGlyph enabledChevron = Part<IconGlyph>(enabledSub, "PART_ExpandIcon");
            Assert.True(enabledChevron.IsEffectivelyVisible);
            Assert.Equal(ResourceColor(enabledSub, "Workspace.Muted"), ColorOf(enabledChevron.Foreground));

            Assert.True(menu.Focus());
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Settle(menu);
            Assert.Same(enabledSub, menu.SelectedItem);
            Assert.True(enabledSub.IsSelected);
            Color selectedChevron = ResourceColor(enabledSub, "Workspace.Text");
            Assert.Equal(selectedChevron, ColorOf(enabledChevron.Foreground));
            Assert.Equal(selectedChevron, ColorOf(Assert.IsType<Avalonia.Controls.Shapes.Path>(enabledChevron.Child).Stroke));

            menu.SelectedItem = null;
            Settle(enabledSub);
            Assert.False(enabledSub.IsSelected);
            Assert.Equal(ResourceColor(enabledSub, "Workspace.Muted"), ColorOf(enabledChevron.Foreground));

            // Disabled menu items dim icon/check, header, shortcut, and chevron symmetrically and reset cursor to Arrow.
            MenuStateChip disabledIcon = Part<MenuStateChip>(disabledWithIcon, "PART_IconPresenter");
            ContentPresenter disabledHeader = Part<ContentPresenter>(disabledWithIcon, "PART_HeaderPresenter");
            TextBlock disabledGesture = Part<TextBlock>(disabledWithIcon, "PART_InputGestureText");
            IconGlyph disabledChevron = Part<IconGlyph>(disabledWithIcon, "PART_ExpandIcon");

            Assert.Equal(0.75, disabledIcon.Opacity);
            Assert.Equal(ResourceColor(disabledWithIcon, "MenuItemDisabledForeground"), ColorOf(disabledIcon.Foreground));
            Assert.Equal(0.75, disabledHeader.Opacity);
            Assert.Equal(ResourceColor(disabledWithIcon, "MenuItemDisabledForeground"), ColorOf(disabledHeader.Foreground));
            Assert.Equal(0.75, disabledGesture.Opacity);
            Assert.Equal(ResourceColor(disabledWithIcon, "MenuItemDisabledInputGestureTextForeground"), ColorOf(disabledGesture.Foreground));
            Assert.Equal(0.75, disabledChevron.Opacity);
            Assert.Equal(ResourceColor(disabledWithIcon, "Workspace.Muted"), ColorOf(disabledChevron.Foreground));
            Assert.NotNull(enabledSub.Cursor);
            Assert.NotNull(disabledWithIcon.Cursor);
            Assert.NotSame(enabledSub.Cursor, disabledWithIcon.Cursor);

            MenuStateChip disabledCheckChip = Part<MenuStateChip>(disabledChecked, "PART_IconPresenter");
            Assert.True(disabledCheckChip.ShowCheck);
            Assert.Equal(0.75, disabledCheckChip.Opacity);
            Assert.Equal(ResourceColor(disabledChecked, "MenuItemDisabledForeground"), ColorOf(disabledCheckChip.Foreground));
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    });

    [Fact]
    public void LongShortcutsWrapWithinBothMenuLayouts() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string shortcuts = string.Join(" / ", Enumerable.Repeat("Ctrl+Alt+Shift+PageDown", 8));
        TextBlock gesture = new() { FontSize = 18 };
        TextBlock label = new() { Text = "Layout" };
        Grid layoutRow = MenuLayout.CreateFlyoutRow(new MenuStateChip(), label, gesture);
        MenuLayout.SetFlyoutShortcut(gesture, shortcuts);
        var item = new MenuItem { Header = "Settings" };
        MenuShortcutText.SetText(item, shortcuts);
        var owner = new MenuItem { Header = "⋯", Items = { item } };
        MenuLayout.SetIsSubmenuManaged(owner, true);
        Window window = new()
        {
            Width = 340, Height = 620, Classes = { MotionPolicy.OffClass },
            Content = new StackPanel { Children = { new Menu { Items = { owner } }, layoutRow } }
        };
        try
        {
            window.Show();
            Settle(window);
            owner.IsSubMenuOpen = true;
            Settle(item);
            var menuGesture = Part<TextBlock>(item, "PART_InputGestureText");
            menuGesture.FontSize = 18;
            Settle(item);
            foreach (TextBlock block in new[] { gesture, menuGesture })
            {
                Assert.Equal(shortcuts, block.Text);
                Assert.InRange(block.Bounds.Width, 1, block.MaxWidth);
                Assert.True(block.TextLayout.TextLines.Count > 1);
                Assert.DoesNotContain(block.TextLayout.TextLines, line => line.HasCollapsed);
            }
            Assert.True(label.Bounds.Width > 0);
            Assert.True(Part<ContentPresenter>(item, "PART_HeaderPresenter").Bounds.Width > 0);
        }
        finally
        {
            owner.IsSubMenuOpen = false;
            window.Close();
        }
    });

    [Fact]
    public void MenuItemTemplateDefinesArrowCursorOnDisabledAndDropsUnmappedChevronKeys()
    {
        string path = Root("Desktop/MenuItemTemplate.axaml");
        string raw = File.ReadAllText(path);
        Assert.DoesNotContain("MenuItemExpandIconForeground", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("MenuItemDisabledExpandIconForeground", raw, StringComparison.Ordinal);

        XDocument doc = XDocument.Load(path);
        XElement[] disabledStyles = doc.Descendants(A + "ControlTheme")
            .Where(theme => (string?)theme.Attribute("TargetType") == "MenuItem")
            .SelectMany(theme => theme.Elements(A + "Style"))
            .Where(style => (string?)style.Attribute("Selector") == "^:disabled")
            .ToArray();
        Assert.Equal(2, disabledStyles.Length);
        Assert.All(disabledStyles, style =>
        {
            XElement cursorSetter = Assert.Single(style.Elements(A + "Setter"),
                setter => (string?)setter.Attribute("Property") == "Cursor");
            Assert.Equal("Arrow", (string?)cursorSetter.Attribute("Value"));
        });
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static T Part<T>(Control control, string name) where T : Control =>
        Assert.Single(control.GetVisualDescendants().OfType<T>(), part => part.Name == name);

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Color ResourceColor(Control control, string key)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out object? value), key);
        return ColorOf(Assert.IsAssignableFrom<IBrush>(value));
    }

    private static void Settle(Control control)
    {
        Dispatcher.UIThread.RunJobs();
        TopLevel.GetTopLevel(control)?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
