using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.DesktopTests.Support;
using MeowChan.Gallery;
using MeowChan.Tests.Shared;
using MeowChan.Storage;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ChevronCenteringTests
{
    [Theory, InlineData(1), InlineData(1.5), InlineData(2)]
    public void ReaderThreadAndSettingsCenterTheirMenuChevrons(double scaling) =>
        SavedMediaReaderTests.Run((page, window) =>
        {
            FontManager.Current.AddFontCollection(new Avalonia.Fonts.Inter.InterFontCollection());
            // The ink probe compares white ink with the unpainted button face.
            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.Classes.Add(MotionPolicy.OffClass);
            page.FindControl<TabControl>("ArchiveContentTabs")!.SelectedIndex = 0;
            window.SetRenderScaling(scaling);
            BooruReviewTestPlatform.Resize(window, 1920);
            ContextGestures.Settle(window);
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(scaling, window.RenderScaling);

            Button thread = page.FindControl<Button>("ReaderThreadOpen")!;
            IconGlyph glyph = FindGlyph(thread);
            Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);
            var ink = AssertCentered(window, glyph, WorkspaceMetrics.ChevronNormal);
            Assert.InRange(Math.Abs(ink.Centroid.Y - Bounds(thread, window).Center.Y), 0, 0.75);
            var text = Assert.Single(thread.GetVisualDescendants().OfType<IconLabel>()).Label;
            Assert.True(text.IsEffectivelyVisible);
            double gap = Bounds(glyph, window).Left - Bounds(text, window).Right;
            Assert.InRange(gap, WorkspaceMetrics.IconTextGap - 1 / scaling, WorkspaceMetrics.IconTextGap + 1 / scaling);

            Button gear = page.FindControl<Button>("ReaderSettingsOpen")!;
            IconGlyph gearChevron = FindGlyph(gear);
            Assert.Equal(WorkspaceIcons.ChevronDown, gearChevron.Role);
            AssertCentered(window, gearChevron, WorkspaceMetrics.ChevronNormal);
            StackPanel gearContent = Assert.IsType<StackPanel>(gearChevron.GetVisualParent());
            Grid mark = Assert.IsType<Grid>(gearContent.Children[0]);
            TextBlock label = Assert.IsType<TextBlock>(gearContent.Children[1]);
            Assert.True(label.IsEffectivelyVisible);
            Assert.Equal("ReaderSettingsDot", Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(mark.Children[1]).Name);

            ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
            bar.SetLabelLayout(ToolbarLayout.Default with { Labels = ToolbarLabels.Icons });
            ContextGestures.Settle(window);
            Assert.False(label.IsEffectivelyVisible);
            AssertCentered(window, FindGlyph(gear), WorkspaceMetrics.ChevronCompact);
            Assert.True(Bounds(gearChevron, window).Left >= Bounds(mark, window).Right);
        });

    [Theory, InlineData(1), InlineData(1.5), InlineData(2)]
    public void ControlTemplatesRenderTheSameSlotsAtRestAndOnInteraction(double scaling) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
        FontManager.Current.AddFontCollection(new Avalonia.Fonts.Inter.InterFontCollection());
        ComboBox combo = new() { ItemsSource = new[] { "H", "I" }, SelectedIndex = 0 };
        ComboBox compact = new() { Classes = { "Small", "clearButton" }, ItemsSource = new[] { "H" }, SelectedIndex = 0 };
        SplitButton split = new()
        {
            Content = "Saved searches",
            Flyout = new MenuFlyout { Items = { new MenuItem { Header = "Recent" } } },
            HorizontalAlignment = HorizontalAlignment.Left
        };
        DropDownButton dropdown = new()
        {
            Classes = { "icon-square" }, Content = WorkspaceIcons.Create("edit-2"),
            Flyout = new MenuFlyout { Items = { new MenuItem { Header = "Recent" } } },
            HorizontalAlignment = HorizontalAlignment.Left
        };
        Expander expander = new() { Header = "Sections", Content = "Options" };
        DisclosureButton disclosure = new(opensUp: true) { Content = "Thread" };
        MenuItem submenu = new() { Header = "More", Items = { new MenuItem { Header = "Open" } } };
        ArchivePagerPanel pager = new() { CurrentPage = 3, PageCount = 8 };
        DatePickerCalendarView calendar = new();
        Window window = MakeWindow(new StackPanel
        {
            Children = { combo, compact, split, dropdown, expander, disclosure, submenu, pager, calendar }, Spacing = 8
        });
        try
        {
            Show(window, scaling);
            var comboGlyph = FindGlyph(combo);
            AssertCentered(window, comboGlyph, WorkspaceMetrics.ChevronNormal);
            if (scaling == 2)
            {
                var presenter = Assert.Single(combo.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == "ContentPresenter");
                AssertCapitalAlignment(window, Assert.IsType<TextBlock>(presenter.Child), comboGlyph);
            }
            double comboWidth = combo.Bounds.Width;
            Hover(window, combo);
            Assert.Equal(comboWidth, combo.Bounds.Width);
            AssertCentered(window, comboGlyph, WorkspaceMetrics.ChevronNormal);
            combo.IsDropDownOpen = true;
            ContextGestures.Settle(window);
            Assert.Equal(comboWidth, combo.Bounds.Width);
            Assert.Equal(WorkspaceIcons.ChevronUp, comboGlyph.Role);
            AssertCentered(window, comboGlyph, WorkspaceMetrics.ChevronNormal);
            combo.IsDropDownOpen = false;
            ContextGestures.Settle(window);

            var compactGlyph = FindGlyph(compact);
            AssertCentered(window, compactGlyph, WorkspaceMetrics.ChevronCompact);
            double compactWidth = compact.Bounds.Width;
            Hover(window, compact);
            Assert.False(compactGlyph.IsEffectivelyVisible);
            Assert.Equal(compactWidth, compact.Bounds.Width);

            Button secondary = Assert.Single(split.GetVisualDescendants().OfType<Button>(), part => part.Name == "PART_SecondaryButton");
            double splitWidth = split.Bounds.Width;
            AssertSegment(window, secondary);
            Hover(window, secondary);
            AssertSegment(window, secondary);
            Assert.Equal(splitWidth, split.Bounds.Width);
            split.Flyout!.ShowAt(split);
            ContextGestures.Settle(window);
            Assert.True(split.Flyout.IsOpen);
            AssertSegment(window, secondary);
            Assert.Equal(splitWidth, split.Bounds.Width);
            split.Flyout.Hide();

            split.Classes.Add("icon-square");
            split.Content = WorkspaceIcons.Create("search");
            ContextGestures.Settle(window);
            Button primary = Assert.Single(split.GetVisualDescendants().OfType<Button>(), part => part.Name == "PART_PrimaryButton");
            Assert.InRange(primary.Bounds.Width, WorkspaceMetrics.InputHeight - 0.5, WorkspaceMetrics.InputHeight + 0.5);
            Assert.Equal(secondary.Bounds.Height, primary.Bounds.Height);
            AssertSegment(window, secondary);
            IconGlyph dropdownChevron = FindGlyph(dropdown);
            AssertCentered(window, dropdownChevron, WorkspaceMetrics.ChevronCompact);
            Rect dropdownIcon = Bounds(Assert.IsType<IconGlyph>(dropdown.Content), window);
            Rect dropdownBounds = Bounds(dropdown, window);
            Assert.True(dropdownBounds.Width >= WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact);
            Assert.Equal(WorkspaceMetrics.InputHeight, dropdownBounds.Height);
            Assert.InRange(Bounds(dropdownChevron, window).Left - dropdownIcon.Center.X,
                WorkspaceMetrics.InputHeight / 2 - 0.5, WorkspaceMetrics.InputHeight / 2 + 0.5);

            AssertCentered(window, FindGlyph(expander), WorkspaceMetrics.ChevronNormal);
            AssertCentered(window, FindGlyph(disclosure), WorkspaceMetrics.ChevronNormal);
            AssertCentered(window, FindGlyph(submenu), WorkspaceMetrics.ChevronNormal);
            Assert.Collection(VisibleChevrons(pager), left =>
            {
                Assert.Equal(WorkspaceIcons.ChevronLeft, left.Role);
                AssertCentered(window, left, WorkspaceMetrics.ChevronCompact);
            }, right =>
            {
                Assert.Equal(WorkspaceIcons.ChevronRight, right.Role);
                AssertCentered(window, right, WorkspaceMetrics.ChevronCompact);
            });
            foreach ((string part, string role) in new[]
            {
                (DatePickerCalendarView.PART_PreviousButton, WorkspaceIcons.ChevronLeft),
                (DatePickerCalendarView.PART_NextButton, WorkspaceIcons.ChevronRight),
                (DatePickerCalendarView.PART_FastPreviousButton, WorkspaceIcons.ChevronsLeft),
                (DatePickerCalendarView.PART_FastNextButton, WorkspaceIcons.ChevronsRight)
            })
            {
                Button button = Assert.Single(calendar.GetVisualDescendants().OfType<Button>(), button => button.Name == part);
                var glyph = FindGlyph(button);
                Assert.Equal(role, glyph.Role);
                AssertCentered(window, glyph, WorkspaceMetrics.ChevronCompact);
            }
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(1), InlineData(1.5), InlineData(2)]
    public void GalleryLayoutAndSlideshowKeepTheirWidthsOnHoverAndOpen(double scaling) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
        FontManager.Current.AddFontCollection(new Avalonia.Fonts.Inter.InterFontCollection());
        using TempDirectory files = new();
        byte[] image = BooruUiFixtures.Png(1);
        string path = Path.Combine(files.Path, "image.png");
        File.WriteAllBytes(path, image);
        var asset = new MediaAssetReference("image", "image", "original", "image.png", path, image.Length,
            Convert.ToHexString(SHA256.HashData(image)), "", "image.png", true);
        var manifest = new MediaAssetSnapshot(files.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry entry = new(new(new("fixture", "gallery", "1"), files.Path, asset.AssetId), manifest, asset, null, null, false, false);
        GalleryViewer viewer = new();
        Window window = MakeWindow(viewer, width: 1440);
        try
        {
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow,
                OverlayControls: false, AutoHideControls: false));
            Show(window, scaling);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(entry, CancellationToken.None));
            ContextGestures.Settle(window);

            Button layout = viewer.LayoutButton;
            CheckDropDown(window, layout, WorkspaceMetrics.ChevronCompact,
                () => Assert.True(viewer.SetLayoutMenuOpen(true)), () => viewer.SetLayoutMenuOpen(false));

            Button segment = viewer.SlideshowMenuButton;
            double width = viewer.SlideshowSplit.Bounds.Width;
            AssertSegment(window, segment);
            Hover(window, segment);
            AssertSegment(window, segment);
            Assert.Equal(width, viewer.SlideshowSplit.Bounds.Width);
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            ContextGestures.Settle(window);
            AssertSegment(window, segment);
            Assert.Equal(width, viewer.SlideshowSplit.Bounds.Width);
            viewer.SetSlideshowMenuOpen(false);

            BooruReviewTestPlatform.Resize(window, 1000);
            ContextGestures.Settle(window);
            Button main = Assert.IsAssignableFrom<Button>(viewer.SlideshowSplit.Children[0]);
            Assert.Equal(WorkspaceMetrics.SplitMenuWidth, main.Bounds.Width);
            AssertSegment(window, segment);
        }
        finally
        {
            window.Close();
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
        }
    });

    [Fact]
    public void MediaLayoutAndInfoBarUseCenteredChevronsWithTheSameActionFace() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
        MediaPage page = new(_ => throw new InvalidOperationException("The toolbar fixture needs no library.")) { IsAvailable = true };
        page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        Window window = MakeWindow(page, width: 1440);
        var rating = new GalleryDecisionRow("ChevronFixture", sidebar: true);
        Button edit = new();
        var info = new MediaInfoBar(rating, edit, _ => { }, () => { });
        try
        {
            Show(window, 2);
            CheckDropDown(window, page.LayoutButton, WorkspaceMetrics.ChevronNormal,
                () => page.LayoutFlyout.ShowAt(page.LayoutButton), page.LayoutFlyout.Hide);
            window.Content = info;
            info.SetTags(["clothed", "bikini"], null, canEdit: true);
            info.ShowExpansion(open: false, pinned: false);
            ContextGestures.Settle(window);
            var glyph = Assert.IsType<IconGlyph>(info.Expand.Content);
            AssertCentered(window, glyph, WorkspaceMetrics.ChevronNormal);
            Assert.Equal(WorkspaceMetrics.InputHeight, info.Expand.Bounds.Height);
            Assert.Equal(edit.Bounds.Height, info.Expand.Bounds.Height);
            Assert.Equal(Texts.T("media.sidebar.pin"), ToolTip.GetTip(info.Expand));
            double center = Bounds(info.Expand, window).Center.Y;
            Assert.InRange(Math.Abs(center - Bounds(edit, window).Center.Y), 0, 0.5);
            Assert.InRange(Math.Abs(center - Bounds(rating.StarButtons[0], window).Center.Y), 0, 0.5);
            var tag = Assert.Single(info.GetVisualDescendants().OfType<Button>(), button => button.Content is TextBlock { Text: "clothed" });
            Assert.InRange(Math.Abs(center - Bounds(tag, window).Center.Y), 0, 0.5);

            IBrush? face = Presenter(edit).Background;
            Assert.IsAssignableFrom<ISolidColorBrush>(face);
            Assert.Equal(face, Presenter(info.Expand).Background);
            Hover(window, edit);
            IBrush? hover = Presenter(edit).Background;
            Assert.NotEqual(face, hover);
            Hover(window, info.Expand);
            Assert.Equal(hover, Presenter(info.Expand).Background);

            info.ShowExpansion(open: true, pinned: true);
            Assert.Equal(WorkspaceIcons.ChevronDown, glyph.Role);
            Assert.Equal(Texts.T("media.sidebar.unpin"), ToolTip.GetTip(info.Expand));
            AssertCentered(window, glyph, WorkspaceMetrics.ChevronNormal);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory, InlineData(1.25), InlineData(1.5)]
    public void MediaInfoBarReservesTheRenderedEditLabelWidth(double scaling) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button edit = new();
        var info = new MediaInfoBar(new GalleryDecisionRow("InfoBarFixture", sidebar: true), edit, _ => { }, () => { });
        Window window = MakeWindow(info, width: 1000);
        try
        {
            Show(window, scaling);
            var label = Assert.Single(Assert.IsType<StackPanel>(edit.Content).Children.OfType<TextBlock>());
            Assert.True(label.IsEffectivelyVisible);
            double oldWidth = edit.Width;

            label.LetterSpacing = 6;
            ContextGestures.Settle(window);

            Assert.True(label.IsEffectivelyVisible);
            Assert.True(edit.Width > oldWidth + 10);
            Assert.InRange(label.TextLayout.WidthIncludingTrailingWhitespace, 1, label.Bounds.Width + 1);
        }
        finally { window.Close(); }
    });

    private static void CheckDropDown(Window window, Button button, double chevronSize, Action open, Action close)
    {
        var glyph = FindGlyph(button);
        double width = button.Bounds.Width;
        AssertCentered(window, glyph, chevronSize);
        Hover(window, button);
        Assert.Equal(width, button.Bounds.Width);
        AssertCentered(window, glyph, chevronSize);
        open();
        ContextGestures.Settle(window);
        Assert.Equal(width, button.Bounds.Width);
        AssertCentered(window, glyph, chevronSize);
        close();
        ContextGestures.Settle(window);
        Assert.Equal(width, button.Bounds.Width);
    }

    private static void AssertCapitalAlignment(Window window, TextBlock label, IconGlyph glyph)
    {
        Rect labelBounds = Bounds(label, window);
        Rect glyphBounds = Bounds(glyph, window);
        Assert.InRange(glyphBounds.Left - labelBounds.Right, WorkspaceMetrics.IconTextGap - 0.5, WorkspaceMetrics.IconTextGap + 0.5);
        var labelInk = CaptureInk(window, label, labelBounds);
        var glyphInk = CaptureInk(window, glyph, glyphBounds);
        Assert.InRange(Math.Abs(labelInk.Bounds.Center.Y - glyphInk.OpticalCenter.Y), 0, 0.5);
    }

    private static void AssertSegment(Window window, Button button)
    {
        Assert.Equal(WorkspaceMetrics.SplitMenuWidth, button.Bounds.Width);
        var glyph = FindGlyph(button);
        Point center = Bounds(button, window).Center;
        Rect slot = Bounds(glyph, window);
        Assert.InRange(Math.Abs(center.X - slot.Center.X), 0, 0.5);
        Assert.InRange(Math.Abs(center.Y - slot.Center.Y), 0, 0.5);
        AssertCentered(window, glyph, WorkspaceMetrics.ChevronNormal);
    }

    internal static IconInkProbe.Ink AssertCentered(Window window, IconGlyph glyph, double size)
    {
        Rect slot = Bounds(glyph, window);
        Assert.Equal(new Size(size, size), slot.Size);
        var ink = CaptureInk(window, glyph, slot.Inflate(0.5));
        Assert.True(slot.Contains(ink.Bounds), $"Chevron {glyph.Role} exceeds its slot {slot} with {ink.Bounds}.");
        foreach (Point center in new[] { ink.Centroid, ink.OpticalCenter })
        {
            Assert.InRange(Math.Abs(center.X - slot.Center.X), 0, 0.5);
            Assert.InRange(Math.Abs(center.Y - slot.Center.Y), 0, 0.5);
        }
        return ink;
    }

    private static IconInkProbe.Ink CaptureInk(Window window, Control subject, Rect region)
    {
        // Subtract the same frame with the subject hidden to retain antialiased ink on themed button faces.
        using var white = subject.SetValue(TextElement.ForegroundProperty, Brushes.White, BindingPriority.Animation);
        WriteableBitmap background;
        using (subject.SetValue(Visual.OpacityProperty, 0, BindingPriority.Animation))
            background = Frame(window);
        using (background)
        using (var painted = Frame(window))
        {
            return IconInkProbe.Measure(painted, region, window.RenderScaling, background);
        }
    }

    private static WriteableBitmap Frame(Window window)
    {
        ContextGestures.Settle(window);
        return window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless window did not render.");
    }

    private static ContentPresenter Presenter(Button button) =>
        Assert.Single(button.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == "PART_ContentPresenter");

    private static IEnumerable<IconGlyph> VisibleChevrons(Control control) =>
        control.GetVisualDescendants().OfType<IconGlyph>().Where(icon => icon.IsEffectivelyVisible && WorkspaceIcons.IsChevron(icon.Role));

    private static IconGlyph FindGlyph(Control control) => Assert.Single(VisibleChevrons(control));
    private static Rect Bounds(Control control, Visual root) => new(Assert.IsType<Point>(control.TranslatePoint(default, root)), control.Bounds.Size);

    private static Window MakeWindow(Control content, int width = 620) => new()
    {
        Width = width, Height = 750, Content = content, Background = Brushes.Black,
        RequestedThemeVariant = ThemeVariant.Dark, Classes = { MotionPolicy.OffClass }
    };

    private static void Show(Window window, double scaling)
    {
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        window.SetRenderScaling(scaling);
        ContextGestures.Settle(window);
        Assert.Equal(scaling, window.RenderScaling);
    }

    private static void Hover(Window window, Control control)
    {
        window.MouseMove(Bounds(control, window).Center);
        ContextGestures.Settle(window);
        Assert.True(control.IsPointerOver);
    }
}
