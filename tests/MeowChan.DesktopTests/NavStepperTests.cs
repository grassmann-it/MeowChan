using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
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
        items.PresentLabel("Item");
        items.Reserve("20/20");
        items.Present(17, 20, "Item 17 of 20", marked: false);
        pages.PresentLabel("Page");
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

            Rect itemCaption = AssertStepper(items, "TestItemsValue", "image", out Rect itemValueBox);
            Rect pageCaption = AssertStepper(pages, "TestPageValue", "file-text", out Rect pageValueBox);
            Assert.InRange(Math.Abs(itemCaption.Top - pageCaption.Top), 0, 0.5);
            Assert.InRange(Math.Abs(itemValueBox.Center.Y - pageValueBox.Center.Y), 0, 0.5);
            Assert.InRange(Math.Abs(Bounds(pages).Left - Bounds(items).Right - row.Spacing), 0, 0.01);

            // Narrow tier hides both group icons together while keeping identical twin geometry.
            items.ShowGroupIcon = pages.ShowGroupIcon = false;
            ContextGestures.Settle(window);
            Assert.InRange(Math.Abs(items.Bounds.Width - pages.Bounds.Width), 0, 0.5);
            Assert.InRange(Math.Abs(items.Bounds.Width - (2 * 32 + center)), 0, 0.5);

            Rect AssertStepper(NavStepper stepper, string valueName, string groupRole, out Rect valueBox)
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
                TextBlock caption = Assert.Single(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Classes.Contains("nav-stepper-label"));
                TextBlock value = Assert.Single(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Name == valueName);
                Control valueHost = stepper is PageStepper pageStepper
                    ? pageStepper.Number
                    : Assert.IsType<Border>(value.GetVisualParent()?.GetVisualParent());

                Rect stepperRect = Bounds(stepper);
                Rect iconRect = Bounds(iconHost);
                Rect previousRect = Bounds(stepper.Previous);
                Rect centerRect = Bounds(centerHost);
                Rect nextRect = Bounds(stepper.Next);
                Rect captionRect = Bounds(caption);
                Rect valueRect = Bounds(value);
                valueBox = Bounds(valueHost);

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
                Assert.InRange(Math.Abs(captionRect.Center.X - stepperCenter), 0, 0.5);
                Assert.InRange(Math.Abs(valueRect.Center.X - stepperCenter), 0, 0.5);

                Typeface face = new(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch);
                double capTop = Baseline(caption, captionRect) - TitleBarMonitorPanel.CapHeight(face, caption.FontSize);
                double textCenter = (capTop + Baseline(value, valueRect)) / 2;
                Assert.InRange(Math.Abs(textCenter - stepperRect.Center.Y), 0, 1);
                Assert.True(captionRect.Top >= stepperRect.Top);
                Assert.True(captionRect.Bottom <= valueBox.Top + 0.01);
                Assert.True(valueBox.Bottom <= stepperRect.Bottom + 0.01);

                ContentPresenter arrowFace = Assert.Single(stepper.Previous.GetVisualDescendants().OfType<ContentPresenter>(),
                    presenter => presenter.Name == "PART_ContentPresenter");
                window.MouseMove(iconRect.Center);
                ContextGestures.Settle(window);
                Assert.True(iconHost.IsPointerOver);
                ISolidColorBrush iconHover = Assert.IsAssignableFrom<ISolidColorBrush>(iconHost.Background);
                window.MouseMove(previousRect.Center);
                ContextGestures.Settle(window);
                Assert.True(stepper.Previous.IsPointerOver);
                Assert.Equal(iconHover.Color, Assert.IsAssignableFrom<ISolidColorBrush>(arrowFace.Background).Color);
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(iconHost.Background).Color);
                return captionRect;
            }

            static double Baseline(TextBlock text, Rect bounds) => bounds.Top + text.TextLayout.Baseline
                + Math.Min(0, bounds.Height - text.TextLayout.Height) / 2;
            Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(32, "en", "Page")]
    [InlineData(32, "de", "Seite")]
    [InlineData(32, "ru", "Страница")]
    [InlineData(32, "en", "gpy")]
    [InlineData(32, "ru", "дpy")]
    [InlineData(28, "en", "Page")]
    [InlineData(28, "de", "Seite")]
    [InlineData(28, "ru", "Страница")]
    [InlineData(28, "en", "gpy")]
    public void LabelsNeverClipDescendersAcrossLanguagesAndDensities(int controlHeight, string language, string label) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        PageStepper pages = new("Test", "TestPrevPage", "TestNextPage");
        ItemStepper items = new("TestItems", "TestPrevItem", "TestNextItem");
        pages.PresentLabel(label);
        pages.Reserve("999/999");
        pages.Present("2", "12", "Page number", "Press Enter", "Page 2 of 12");
        items.PresentLabel(label);
        items.Reserve("20/20");
        items.Present(17, 20, "Item 17 of 20", marked: false);

        StackPanel row = new()
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children = { items, pages }
        };
        Window window = new() { Content = row, Width = 520, Height = 140 };
        window.Resources[WorkspaceTokens.SizeControl] = (double)controlHeight;
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            items.SyncCompact(controlHeight);
            pages.SyncCompact(controlHeight);
            double center = Math.Max(items.NaturalCenter(), pages.NaturalCenter());
            items.CenterWidth = pages.CenterWidth = center;
            ContextGestures.Settle(window);

            foreach ((NavStepper stepper, Control value) in new (NavStepper, Control)[]
                     {
                         (pages, pages.Number),
                         (items, Assert.Single(items.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "TestItemsValue"))
                     })
            {
                TextBlock caption = Assert.Single(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Classes.Contains("nav-stepper-label"));
                Typeface typeface = new(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch);
                using TextLayout natural = new(caption.Text!, typeface, caption.FontSize, null);

                Assert.DoesNotContain(caption.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(caption.TextLayout.Height >= natural.Height - 0.1,
                    $"Label '{label}' at {controlHeight} DIP compressed line height: {caption.TextLayout.Height} < {natural.Height}");
                Assert.True(caption.Bounds.Height >= natural.Height - 0.1,
                    $"Label '{label}' at {controlHeight} DIP clipped vertically: {caption.Bounds.Height} < {natural.Height}");
                double naturalDescender = natural.Height - natural.Baseline;
                double actualDescender = caption.TextLayout.Height - caption.TextLayout.Baseline;
                Assert.True(actualDescender >= naturalDescender - 0.1,
                    $"Label '{label}' at {controlHeight} DIP clipped descender: {actualDescender} < {naturalDescender}");

                Rect stepperRect = Bounds(stepper);
                Rect captionRect = Bounds(caption);
                Rect valueRect = Bounds(value);
                Assert.True(captionRect.Top >= stepperRect.Top - 0.1);
                Assert.True(captionRect.Bottom <= valueRect.Top + 0.5);
                Assert.True(valueRect.Bottom <= stepperRect.Bottom + 0.5);
            }

            Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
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
        pages.PresentLabel("Page");
        pages.Reserve("999/999");
        Window window = new() { Content = pages, Width = 480, Height = 140 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            pages.CenterWidth = pages.NaturalCenter();
            Present("1", null);
            double width = pages.Bounds.Width;
            Assert.Equal("1", pages.DisplayText);

            foreach ((string number, string? total, string expected, string? description) in new (string, string?, string, string?)[]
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

            void Present(string number, string? total, string? description = null)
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
        pages.PresentLabel("Page");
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
        items.PresentLabel("Item");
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
