using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class NavStepperTests
{
    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1.25, false)]
    [InlineData(1.5, false)]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    [InlineData(1.5, true)]
    public void ItemAndPageShareOneGeometry(double scaling, bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ItemStepper items = new("TestItems", "TestPrevItem", "TestNextItem");
        PageStepper pages = new("Test", "TestPrevPage", "TestNextPage");
        items.Reserve("20/20");
        items.Present(17, 20, "Item 17 of 20", marked: false);
        pages.Reserve("999/999");
        pages.Present("2", "12", "Page number", "Press Enter", "Page 2 of 12");

        StackPanel row = new()
        {
            Orientation = Orientation.Horizontal, Spacing = LayoutHelper.RoundLayoutValue(6, scaling),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children = { items, pages }
        };
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Window window = new() { Content = row, Width = 520, Height = 140, RequestedThemeVariant = theme };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.SetRenderScaling(scaling);
            ContextGestures.Settle(window);
            double center = LayoutHelper.RoundLayoutValueUp(Math.Max(items.NaturalCenter(), pages.NaturalCenter()), scaling);
            items.CenterWidth = pages.CenterWidth = center;
            ContextGestures.Settle(window);
            Assert.Equal(scaling, window.RenderScaling);
            Assert.Equal(theme, window.ActualThemeVariant);

            Assert.InRange(Math.Abs(items.Bounds.Width - pages.Bounds.Width), 0, 0.5);
            Assert.InRange(Math.Abs(items.Bounds.Height - pages.Bounds.Height), 0, 0.5);
            Assert.InRange(Math.Abs(items.Bounds.Height - 32), 0, 0.5);
            Assert.InRange(Math.Abs(items.NaturalWidth(32) - items.Bounds.Width), 0, 0.5);
            Assert.InRange(Math.Abs(pages.NaturalWidth(32) - pages.Bounds.Width), 0, 0.5);

            Rect itemValue = AssertStepper(items, "TestItemsValue", "image");
            Rect pageValue = AssertStepper(pages, "TestPageValue", "file-text");
            Assert.InRange(Math.Abs(itemValue.Center.Y - pageValue.Center.Y), 0, 0.5);
            Assert.InRange(Math.Abs(Bounds(pages.Number).Center.Y - pageValue.Center.Y), 0, 0.5);
            Assert.InRange(Math.Abs(Bounds(pages).Left - Bounds(items).Right - row.Spacing), 0, 0.01);

            // Narrow tier hides both group icons together while keeping identical twin geometry.
            items.ShowGroupIcon = pages.ShowGroupIcon = false;
            ContextGestures.Settle(window);
            Assert.InRange(Math.Abs(items.Bounds.Width - pages.Bounds.Width), 0, 0.5);
            Assert.InRange(Math.Abs(items.Bounds.Width - (2 * 32 + center)), 0, 0.5);

            Rect AssertStepper(NavStepper stepper, string valueName, string groupRole)
            {
                Assert.DoesNotContain(stepper.GetVisualDescendants().OfType<Control>(),
                    control => control.Name?.EndsWith("FirstPage", StringComparison.Ordinal) == true);
                IconGlyph[] glyphs = stepper.GetVisualDescendants().OfType<IconGlyph>().ToArray();
                Assert.Equal(3, glyphs.Length);
                IconGlyph leading = Assert.Single(glyphs, glyph => glyph.Role == groupRole);
                IconGlyph left = Assert.Single(glyphs, glyph => glyph.Role == WorkspaceIcons.ChevronLeft);
                IconGlyph right = Assert.Single(glyphs, glyph => glyph.Role == WorkspaceIcons.ChevronRight);

                Border iconHost = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("nav-stepper-icon"));
                Border divider = Assert.Single(iconHost.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("nav-stepper-divider"));
                Border centerHost = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("nav-stepper-center"));
                Assert.DoesNotContain(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Classes.Contains("nav-stepper-label"));
                TextBlock value = Assert.Single(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Name == valueName);

                Rect stepperRect = Bounds(stepper);
                Rect iconRect = Bounds(iconHost);
                Rect previousRect = Bounds(stepper.Previous);
                Rect centerRect = Bounds(centerHost);
                Rect nextRect = Bounds(stepper.Next);
                Rect valueRect = Bounds(value);

                Assert.InRange(Math.Abs(previousRect.Width - 32), 0, 0.5);
                Assert.InRange(Math.Abs(previousRect.Height - 32), 0, 0.5);
                Assert.InRange(Math.Abs(nextRect.Width - 32), 0, 0.5);
                Assert.InRange(Math.Abs(nextRect.Height - 32), 0, 0.5);
                Assert.InRange(Math.Abs(iconRect.Width - previousRect.Width), 0, 0.5);
                Assert.InRange(Math.Abs(iconRect.Height - previousRect.Height), 0, 0.5);

                Rect[] segments = [iconRect, previousRect, centerRect, nextRect];
                foreach (Rect segment in segments)
                {
                    Assert.InRange(Math.Abs(segment.Height - stepperRect.Height), 0, 0.01);
                    Assert.InRange(Math.Abs(segment.Top - stepperRect.Top), 0, 0.01);
                }
                for (int i = 1; i < segments.Length; i++)
                    Assert.InRange(Math.Abs(segments[i - 1].Right - segments[i].Left), 0, 0.01);
                Assert.InRange(Math.Abs(iconRect.Left - stepperRect.Left), 0, 0.01);
                Assert.InRange(Math.Abs(nextRect.Right - stepperRect.Right), 0, 0.01);
                Assert.InRange(Math.Abs(Bounds(divider).Width * scaling - 1), 0, 0.01);
                Assert.InRange(Math.Abs(Bounds(divider).Right - iconRect.Right), 0, 0.01);
                Assert.True(previousRect.Right <= valueRect.Left + 0.5);
                Assert.True(valueRect.Right <= nextRect.Left + 0.5);

                foreach ((IconGlyph glyph, Rect segment) in new[] { (leading, iconRect), (left, previousRect), (right, nextRect) })
                {
                    Assert.Equal(leading.Bounds.Size, glyph.Bounds.Size);
                    Assert.InRange(Math.Abs(Bounds(glyph).Center.X - segment.Center.X), 0, 0.5);
                    Assert.InRange(Math.Abs(Bounds(glyph).Center.Y - stepperRect.Center.Y), 0, 0.5);
                    var path = Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child);
                    Geometry ink = Assert.IsAssignableFrom<Geometry>(path.RenderedGeometry);
                    Point inkCenter = Assert.IsType<Point>(path.TranslatePoint(ink.Bounds.Center, window));
                    Assert.InRange(Math.Abs(inkCenter.Y - stepperRect.Center.Y), 0, 0.5);
                }

                double stepperCenter = (previousRect.Left + nextRect.Right) / 2;
                Assert.InRange(Math.Abs(valueRect.Center.X - stepperCenter), 0, 0.5);
                Assert.InRange(Math.Abs(valueRect.Center.Y - stepperRect.Center.Y), 0, 0.5);
                Assert.True(valueRect.Top >= stepperRect.Top);
                Assert.True(valueRect.Bottom <= stepperRect.Bottom);

                ContentPresenter arrowFace = Assert.Single(stepper.Previous.GetVisualDescendants().OfType<ContentPresenter>(),
                    presenter => presenter.Name == "PART_ContentPresenter");
                ToolTip.SetShowDelay(iconHost, 0);
                window.MouseMove(iconRect.Center);
                ContextGestures.Settle(window);
                Assert.True(iconHost.IsPointerOver);
                Assert.True(ToolTip.GetIsOpen(iconHost));
                ISolidColorBrush iconHover = Assert.IsAssignableFrom<ISolidColorBrush>(iconHost.Background);
                window.MouseMove(previousRect.Center);
                ContextGestures.Settle(window);
                Assert.True(stepper.Previous.IsPointerOver);
                Assert.False(ToolTip.GetIsOpen(iconHost));
                Assert.Equal(iconHover.Color, Assert.IsAssignableFrom<ISolidColorBrush>(arrowFace.Background).Color);
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(iconHost.Background).Color);
                return valueRect;
            }

            Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en", "Image 1 of 20", "Page 1")]
    [InlineData("de", "Bild 1 von 20", "Seite 1")]
    [InlineData("ru", "Изображение 1 из 20", "Страница 1")]
    public void IconAndValueDescribeThePositionAndArrowsKeepTheirCommandTooltips(string language, string itemName, string pageName) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        try
        {
            ItemStepper items = new("TestItems", "TestPrevItem", "TestNextItem");
            PageStepper pages = new("Test", "TestPrevPage", "TestNextPage");
            items.Present(1, 20, Texts.T("detail.postImage", 1, 20), marked: false);
            pages.Present("1", null, Texts.T("booru.nav.pageField"), Texts.T("booru.toolbar.pageNumberHint"),
                Texts.T("booru.toolbar.page", 1));

            TextBlock itemValue = Assert.Single(items.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "TestItemsValue");
            Assert.Equal(itemName, ToolTip.GetTip(itemValue));
            Assert.StartsWith(pageName, Assert.IsType<string>(ToolTip.GetTip(pages.Number)));
            AssertGroup(items, itemName, "gallery.previous", "gallery.next", CommandCatalog.BooruInlineGallery);
            AssertGroup(pages, pageName, "pagination.previous", "pagination.next", "booru");
        }
        finally { Texts.SetLanguage(previousLanguage); }

        static void AssertGroup(NavStepper stepper, string name, string previous, string next, string context)
        {
            Border icon = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("nav-stepper-icon"));
            Border center = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("nav-stepper-center"));
            Assert.Equal(name, AutomationProperties.GetName(stepper));
            Assert.Equal(name, ToolTip.GetTip(icon));
            Assert.StartsWith(name, Assert.IsType<string>(ToolTip.GetTip(center)));
            NavStepper.PresentArrow(stepper.Previous, false, previous, context);
            NavStepper.PresentArrow(stepper.Next, true, next, context);
            Assert.Equal(CommandBindings.Tooltip(previous, keyContext: context), ToolTip.GetTip(stepper.Previous));
            Assert.Equal(CommandBindings.Tooltip(next, keyContext: context), ToolTip.GetTip(stepper.Next));
        }
    });

    [Fact]
    public void PageValueKeepsItsWidthAndDropsTheTotalWhenItWouldNotFit() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PageStepper pages = new("Test", "TestPrevious", "TestNext")
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        pages.Reserve("999/999");
        Window window = new() { Content = pages, Width = 480, Height = 140 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            pages.CenterWidth = pages.NaturalCenter();
            Present("1", null, "Page 1");
            double width = pages.Bounds.Width;
            Assert.Equal("1", pages.DisplayText);

            foreach ((string number, string? total, string expected, string description) in new (string, string?, string, string)[]
            {
                ("1", "12", "1/12", "Page 1 of 12"),
                ("12", null, "12", "Page 12"),
                ("12", "12", "12/12", "Page 12 of 12"),
                ("999", null, "999", "Page 999"),
                ("999", "999", "999/999", "Page 999 of 999"),
                ("99", "1000", "99/1000", "Page 99 of 1,000"),
                ("100", "1000", "100", "Page 100 of 1,000"),
                ("1000", "1000", "1000", "Page 1,000 of 1,000")
            })
            {
                Present(number, total, description);
                Assert.Equal(expected, pages.DisplayText);
                Assert.Equal(width, pages.Bounds.Width);
            }
            Assert.Contains("1,000", Assert.IsType<string>(ToolTip.GetTip(pages.Number)));

            void Present(string number, string? total, string description)
            {
                pages.Present(number, total, "Page number", "Press Enter", description);
                ContextGestures.Settle(window);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PageFieldEditsInPlace() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PageStepper pages = new("Test", "TestPrevious", "TestNext");
        pages.Reserve("999/999");
        List<int> jumps = [];
        pages.Jump += jumps.Add;
        pages.EvaluateJump = text => text == "7" ? (7, null) : (null, "Enter a whole page number.");
        Button outside = new() { Content = "Other" };
        StackPanel host = new()
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children = { pages, outside }
        };
        Window window = new() { Content = host, Width = 480, Height = 140 };
        try
        {
            window.Show();
            window.Activate();
            pages.Present("1000", "1000", "Page number", "Press Enter", "Page 1,000 of 1,000");
            ContextGestures.Settle(window);
            pages.CenterWidth = pages.NaturalCenter();
            ContextGestures.Settle(window);

            TextBlock display = Assert.Single(pages.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Name == "TestPageValue");
            Rect stepperBounds = pages.Bounds;
            Rect fieldBounds = pages.Number.Bounds;
            Assert.Equal(0d, pages.Number.Opacity);
            Assert.Equal(1d, display.Opacity);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(display));

            Assert.True(pages.Number.Focus(NavigationMethod.Pointer));
            ContextGestures.Settle(window);
            Assert.Equal(stepperBounds, pages.Bounds);
            Assert.Equal(fieldBounds, pages.Number.Bounds);
            Assert.Equal(1d, pages.Number.Opacity);
            Assert.Equal(0d, display.Opacity);
            Assert.Equal("1000", pages.Number.SelectedText);
            Border outline = Assert.Single(pages.Number.GetVisualDescendants().OfType<Border>(),
                border => border.Name == "PART_ContentPresenterBorder");
            Assert.True(pages.Number.TryFindResource("Workspace.Accent", pages.Number.ActualThemeVariant, out object? accent));
            Assert.Same(accent, outline.BorderBrush);

            pages.Number.Text = "abc";
            Send(Key.Enter, PhysicalKey.Enter);
            ContextGestures.Settle(window);
            Assert.Empty(jumps);
            Assert.Equal("Enter a whole page number.", AutomationProperties.GetHelpText(pages.Number));
            Assert.True(pages.Number.Classes.Contains("workspace-invalid"));
            Assert.True(pages.Number.TryFindResource("Workspace.Error", pages.Number.ActualThemeVariant, out object? error));
            Assert.Same(error, outline.BorderBrush);

            Send(Key.Escape, PhysicalKey.Escape);
            ContextGestures.Settle(window);
            Assert.Equal("1000", pages.Number.Text);
            Assert.False(pages.Number.Classes.Contains("workspace-invalid"));

            pages.Number.Text = "7";
            Send(Key.Enter, PhysicalKey.Enter);
            ContextGestures.Settle(window);
            Assert.Equal(7, Assert.Single(jumps));

            Assert.True(outside.Focus());
            ContextGestures.Settle(window);
            Assert.Equal(0d, pages.Number.Opacity);
            Assert.Equal(1d, display.Opacity);
            Assert.Equal(stepperBounds, pages.Bounds);

            void Send(Key key, PhysicalKey physicalKey) => ContextGestures.KeyStroke(pages.Number, key, physicalKey, RawInputModifiers.None);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ItemValueSupportsMoreAndBothValueIconsAreRegistered() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ItemStepper items = new("TestItems", "TestPrevious", "TestNext");
        items.Reserve("40/40+");
        items.Present(3, 40, "Item 3 of 40 or more", marked: true, more: true);
        TextBlock value = Assert.Single(items.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "TestItemsValue");
        Assert.Equal("3/40+", value.Text);
        Assert.True(value.Classes.Contains("nav-stepper-marked"));
        Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(value));
        Assert.Contains("3 of 40", AutomationProperties.GetName(value));
        foreach (string role in new[] { "image", "file-text" })
        {
            Assert.True(IconCatalog.Contains(role));
            Assert.NotNull(IconCatalog.FindGlyph(role));
        }
    });
}
